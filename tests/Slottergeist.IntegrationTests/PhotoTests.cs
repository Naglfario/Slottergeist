using SkiaSharp;
using Slottergeist.Infrastructure;
using Slottergeist.Domain;

namespace Slottergeist.IntegrationTests;

public class PhotoTests
{
    [Fact]
    public async Task ReencodesAndRejectsMimeMismatch()
    {
        var path = Directory.CreateTempSubdirectory("slotter_photo_");
        try
        {
            var photos = new Photos(path.FullName);
            using var bitmap = new SKBitmap(32, 32);
            using var raw = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var input = new MemoryStream(raw.ToArray());
            await Should.ThrowAsync<RuleError>(() => photos.Save(input, input.Length, "image/jpeg"));
            input.Position = 0;
            var id = await photos.Save(input, input.Length, "image/png");
            using var decoded = SKCodec.Create(Path.Combine(path.FullName, $"{id:N}.jpg"));
            decoded.EncodedFormat.ShouldBe(SKEncodedImageFormat.Jpeg);
            await Should.ThrowAsync<RuleError>(() => photos.Save(input, 6000000, "image/png"));
        }
        finally { path.Delete(true); }
    }
}
