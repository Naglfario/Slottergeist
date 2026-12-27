using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Slottergeist.Domain;
using Slottergeist.Application;
using SkiaSharp;

using static Slottergeist.Domain.RuleError;

namespace Slottergeist.Infrastructure;

public sealed class TestCodes : IPhoneCodes
{
    public Task Send(string phone) => Task.CompletedTask;
    public bool Valid(string phone, string code) => code == "0000";
}

public class Accounts(RentalDb db, UserManager<User> manager)
{
    public async Task<User> Ensure(string phone, string name, bool verified)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({phone}, 1))");
        var user = await db.Users.SingleOrDefaultAsync(u => u.PhoneNumber == phone);
        if (user == null)
        {
            user = new User { Id = Guid.NewGuid(), UserName = phone, NeedsName = !verified, FullName = verified ? Account.Name(name) : "", PhoneNumber = phone, PhoneNumberConfirmed = verified };
            Require((await manager.CreateAsync(user)).Succeeded, "Не удалось создать пользователя.");
        }
        else if (verified)
        {
            if (user.NeedsName) { user.FullName = Account.Name(name); user.NeedsName = false; }
            user.PhoneNumberConfirmed = true;
        }
        return user;
    }

    public async Task<string> FreeSlug(string slug, Guid? except = null)
    {
        var s = slug;
        while (await db.Companies.AnyAsync(x => x.Slug == s && x.Id != except))
            s = slug[..Math.Min(52, slug.Length)].TrimEnd('-') + "-" + RandomNumberGenerator.GetInt32(100000, 1000000);
        return s;
    }

    public async Task<User> Register(string phone, string fullName, string company)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var user = await Ensure(phone, fullName, true);
        Require(!await db.Members.AnyAsync(x => x.UserId == user.Id), "У вас уже есть компания. Войдите в кабинет.");
        var c = new Company { OwnerName = Account.Name(fullName), Name = company.Trim() };
        Require(c.Name.Length <= 100, "Сократите название компании до 100 символов.");
        c.Slug = await FreeSlug(Account.Slug(c.DisplayName));
        db.Members.Add(new CompanyMember { Company = c, UserId = user.Id });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return user;
    }
}

public class Photos(string root) : IPhotos
{
    string FilePath(Guid id) => Path.Combine(root, $"{id:N}.jpg");
    public bool Exists(Guid id) => File.Exists(FilePath(id));
    public void Delete(Guid id) => File.Delete(FilePath(id));

    public async Task<Guid> Save(Stream stream, long length, string mime)
    {
        Require(length is > 0 and <= 5242880 && mime is "image/png" or "image/jpeg" or "image/webp", "Загрузите JPEG, PNG или WebP до 5 МБ.");
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        using var bytes = SKData.CreateCopy(buffer.ToArray());
        using var codec = SKCodec.Create(bytes) ?? throw new RuleError("Файл изображения повреждён.");
        var actual = codec.EncodedFormat switch
        {
            SKEncodedImageFormat.Jpeg => "image/jpeg",
            SKEncodedImageFormat.Png => "image/png",
            SKEncodedImageFormat.Webp => "image/webp",
            _ => ""
        };
        var info = codec.Info;
        Require(actual == mime && info.Width is > 0 and <= 12000 && info.Height is > 0 and <= 12000 &&
            (long)info.Width * info.Height <= 20000000, "Проверьте тип и размер изображения.");
        using var image = new SKBitmap(info.Width, info.Height);
        Require(codec.GetPixels(image.Info, image.GetPixels()) == SKCodecResult.Success, "Повреждённое изображение.");
        var scale = Math.Min(1d, Math.Min(1600d / info.Width, 1200d / info.Height));
        using var preview = new SKBitmap(Math.Max(1, (int)(info.Width * scale)), Math.Max(1, (int)(info.Height * scale)));
        using (var canvas = new SKCanvas(preview))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(image, new SKRect(0, 0, preview.Width, preview.Height));
        }
        using var data = preview.Encode(SKEncodedImageFormat.Jpeg, 88);
        var id = Guid.NewGuid();
        try { await File.WriteAllBytesAsync(FilePath(id), data.ToArray()); }
        catch { Delete(id); throw; }
        return id;
    }
}
