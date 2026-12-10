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

        // ---- Video sniffing (Phase 2B): MP4 / WebM recognized from real bytes only ----
        // Minimal playable-shaped MP4: ftyp box (major isom, compatible isom/iso2) + empty mdat box.
        var mp4 = new byte[]
        {
            0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p',
            (byte)'i', (byte)'s', (byte)'o', (byte)'m', 0, 0, 0, 0,
            (byte)'i', (byte)'s', (byte)'o', (byte)'m', (byte)'i', (byte)'s', (byte)'o', (byte)'2',
            0, 0, 0, 8, (byte)'m', (byte)'d', (byte)'a', (byte)'t'
        };
        // Minimal WebM header: EBML magic + DocType "webm" (42 82 84) + Segment element.
        var webm = new byte[]
        {
            0x1A, 0x45, 0xDF, 0xA3, 0x42, 0x82, 0x84, (byte)'w', (byte)'e', (byte)'b', (byte)'m',
            0x18, 0x53, 0x80, 0x67, 0xFF, 0xFF, 0xFF, 0xFF
        };

        await checkAsync("Media accepts a real MP4 as Video with null dimensions", () =>
        {
            var r = MediaUploadValidator.Validate(mp4, 1_000_000);
            return Task.FromResult(r.Ok && r.Info is { Kind: "Video", MimeType: "video/mp4", Width: null, Height: null });
        });
        await checkAsync("Media accepts a real WebM as Video with null dimensions", () =>
        {
            var r = MediaUploadValidator.Validate(webm, 1_000_000);
            return Task.FromResult(r.Ok && r.Info is { Kind: "Video", MimeType: "video/webm", Width: null, Height: null });
        });
        await checkAsync("Media classifies PNG bytes as Image regardless of any claimed video name", () =>
        {
            var r = MediaUploadValidator.Validate(png, 1_000_000);
            return Task.FromResult(r.Ok && r.Info is { Kind: "Image", MimeType: "image/png" });
        });
        await checkAsync("Media rejects fake video bytes (text named like a video)", () =>
        {
            var fake = System.Text.Encoding.ASCII.GetBytes("this is definitely not an mp4 file at all");
            return Task.FromResult(!MediaUploadValidator.Validate(fake, 1_000_000).Ok);
        });
        await checkAsync("Media rejects executable bytes even when they claim to be video", () =>
        {
            var exe = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p' };
            return Task.FromResult(!MediaUploadValidator.Validate(exe, 1_000_000).Ok);
        });
        await checkAsync("Media rejects truncated MP4 (ftyp only, no mdat/moov)", () =>
        {
            var truncated = mp4[..24];
            return Task.FromResult(!MediaUploadValidator.Validate(truncated, 1_000_000).Ok);
        });
        await checkAsync("Media rejects EBML with non-WebM DocType (matroska)", () =>
        {
            var matroska = new byte[]
            {
                0x1A, 0x45, 0xDF, 0xA3, 0x42, 0x82, 0x88,
                (byte)'m', (byte)'a', (byte)'t', (byte)'r', (byte)'o', (byte)'s', (byte)'k', (byte)'a',
                0x18, 0x53, 0x80, 0x67
            };
            return Task.FromResult(!MediaUploadValidator.Validate(matroska, 1_000_000).Ok);
        });
        await checkAsync("Media rejects truncated WebM (EBML magic only)", () =>
        {
            var truncated = new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x01, 0x02 };
            return Task.FromResult(!MediaUploadValidator.Validate(truncated, 1_000_000).Ok);
        });
        await checkAsync("Media rejects an image exceeding the current image size limit", () =>
            Task.FromResult(!MediaUploadValidator.Validate(png, png.Length - 1).Ok));
        await checkAsync("Media rejects a video exceeding the caller-supplied size limit", () =>
            Task.FromResult(!MediaUploadValidator.Validate(mp4, mp4.Length - 1).Ok));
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
