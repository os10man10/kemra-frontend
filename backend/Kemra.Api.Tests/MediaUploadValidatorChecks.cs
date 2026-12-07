using Kemra.Api.Media;

namespace Kemra.Api.Tests;

/// <summary>Non-database unit checks for real-content image validation + safe storage keys.</summary>
public static class MediaUploadValidatorChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        // minimal valid 1x1 PNG
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        // 1x1 GIF89a
        var gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        // smallest JPEG (2x1) + EOI
        var jpeg = Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////2wBDAf//////////////////////////////////////////////////////////////////////////////////////wAARCAABAAIDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAX/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIQAxAAAAH/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAEFAqf/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAgB//8QABQBAQAAAAAAAAAAAAAAAAAAABD/2gAIAQEAAT8R/9oACAEBAAoBKf/Z");

        await checkAsync("Media accepts a real PNG", () => Task.FromResult(MediaUploadValidator.Validate(png, 1_000_000).Ok));
        await checkAsync("Media accepts a real GIF", () => Task.FromResult(MediaUploadValidator.Validate(gif, 1_000_000).Ok));
        await checkAsync("Media rejects empty file", () => Task.FromResult(!MediaUploadValidator.Validate(Array.Empty<byte>(), 1_000_000).Ok));
        await checkAsync("Media rejects oversized file", () => Task.FromResult(!MediaUploadValidator.Validate(png, 1).Ok));
        await checkAsync("Media rejects spoofed MIME / non-image bytes", () =>
        {
            var fake = System.Text.Encoding.ASCII.GetBytes("GIF89a not really an image");
            return Task.FromResult(!MediaUploadValidator.Validate(fake, 1_000_000).Ok);
        });
        await checkAsync("Media rejects executable (MZ) even named .png", () =>
        {
            var exe = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
            return Task.FromResult(!MediaUploadValidator.Validate(exe, 1_000_000).Ok);
        });
        await checkAsync("Media rejects active content (script/svg)", () =>
        {
            var svg = System.Text.Encoding.ASCII.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");
            return Task.FromResult(!MediaUploadValidator.Validate(svg, 1_000_000).Ok);
        });
        await checkAsync("Media rejects truncated PNG", () =>
        {
            var truncated = png[..(png.Length / 2)];
            return Task.FromResult(!MediaUploadValidator.Validate(truncated, 1_000_000).Ok);
        });
        await checkAsync("Safe key has no traversal and is server-generated", () =>
        {
            var k = MediaUploadValidator.SafeKey(".png");
            return Task.FromResult(!k.Contains("..", StringComparison.Ordinal) && !k.Contains('/') && !k.Contains('\\') && k.EndsWith(".png", StringComparison.Ordinal));
        });
        await checkAsync("Real JPEG signature recognized", () =>
        {
            var r = MediaUploadValidator.Validate(jpeg, 1_000_000);
            return Task.FromResult(r.Ok && r.Info!.MimeType == "image/jpeg");
        });
    }
}

/// <summary>Local provider persistence + traversal tests in a disposable temp root (no DB).</summary>
public static class LocalMediaStorageChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        var root = Path.Combine(Path.GetTempPath(), "kemra-media-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var p = new LocalFileMediaStorageProvider(root);
            var data = new byte[] { 1, 2, 3, 4, 5 };

            await checkAsync("Local storage persists bytes and retrieves them", async () =>
            {
                var stored = await p.SaveAsync("a1b2c3.png", data, "image/png", default);
                await using var s = await p.OpenReadAsync(stored.StorageKey, default);
                using var ms = new MemoryStream(); await s!.CopyToAsync(ms);
                return ms.ToArray().SequenceEqual(data) && stored.ChecksumSha256.Length == 64;
            });

            await checkAsync("Local storage blocks path traversal keys", async () =>
            {
                try { await p.SaveAsync("../evil.png", data, "image/png", default); return false; }
                catch { return true; }
            });

            await checkAsync("Local storage blocks rooted keys", async () =>
            {
                try { await p.SaveAsync("/etc/passwd", data, "image/png", default); return false; }
                catch { return true; }
            });

            await checkAsync("Local storage read of traversal key returns null", async () =>
                await p.OpenReadAsync("../../secret", default) is null);

            await checkAsync("Local storage safe delete", async () =>
            {
                await p.SaveAsync("delme.png", data, "image/png", default);
                var ok = await p.DeleteAsync("delme.png", default);
                return ok && await p.OpenReadAsync("delme.png", default) is null;
            });
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
