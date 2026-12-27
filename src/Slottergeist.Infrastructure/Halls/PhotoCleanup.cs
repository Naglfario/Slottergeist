using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Slottergeist.Application;

namespace Slottergeist.Infrastructure;

public sealed class PhotoCleanup(IServiceScopeFactory scopes, ILogger<PhotoCleanup> log) : BackgroundService
{
    internal static async Task Sweep(RentalDb db, IPhotos files, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var cutoff = DateTime.UtcNow.AddDays(-1);
        var unused = await db.Photos.FromSqlInterpolated($"""
            SELECT p.* FROM "Photos" p WHERE p."Uploaded" < {cutoff}
            AND NOT EXISTS (SELECT 1 FROM "Halls" h WHERE h."PhotoId"=p."Id" AND h."CompanyId"=p."CompanyId")
            ORDER BY p."Uploaded" LIMIT 100 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        foreach (var photo in unused)
        {
            // Recheck after acquiring the lock, including references in legacy shared images.
            if (await db.Halls.AnyAsync(h => h.PhotoId == photo.Id && h.CompanyId == photo.CompanyId, ct)) continue;
            if (!await db.Photos.AnyAsync(p => p.Id == photo.Id && p.CompanyId != photo.CompanyId, ct)) files.Delete(photo.Id);
            db.Photos.Remove(photo);
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await Sweep(scope.ServiceProvider.GetRequiredService<RentalDb>(), scope.ServiceProvider.GetRequiredService<IPhotos>(), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Ошибка очистки загруженных фотографий"); }
            await Task.Delay(TimeSpan.FromHours(1), ct);
        }
    }
}
