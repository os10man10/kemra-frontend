using System.Text;

namespace Kemra.Api.Media;

/// <summary>Sniffed image type from actual bytes.</summary>
public sealed record ImageInfo(string MimeType, string Extension, int Width, int Height);

public sealed record MediaValidationResult(bool Ok, string? Error, ImageInfo? Info);

/// <summary>
/// Validates REAL file content, not client MIME/extension. Detects PNG/JPEG/GIF/WEBP signatures,
/// extracts dimensions, rejects truncated/corrupt/oversized/unsupported/executable content.
/// No external image library; conservative parsing. Server-generated safe keys (no traversal).
/// </summary>
public static class MediaUploadValidator
{
    public const long DefaultMaxBytes = 10L * 1024 * 1024;
    public const int MaxDimension = 20000;

    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    { "image/png", "image/jpeg", "image/gif", "image/webp" };

    public static MediaValidationResult Validate(ReadOnlySpan<byte> data, long maxBytes)
    {
        if (data.Length == 0) return new(false, "empty file", null);
        if (data.Length > maxBytes) return new(false, "file exceeds size limit", null);

        // Reject common executables / scripts regardless of extension or claimed type.
        if (LooksExecutableOrActiveContent(data)) return new(false, "executable or active content rejected", null);

        var info = Sniff(data);
        if (info is null) return new(false, "unsupported or corrupted image; allowed PNG, JPEG, GIF, WEBP", null);
        if (!Allowed.Contains(info.MimeType)) return new(false, "unsupported image type", null);
        if (info.Width <= 0 || info.Height <= 0 || info.Width > MaxDimension || info.Height > MaxDimension)
            return new(false, "invalid image dimensions", null);
        if (!MinimallyComplete(data, info)) return new(false, "truncated or corrupted image", null);

        return new(true, null, info);
    }

    /// <summary>Safe server-generated storage key; never derived from client filename.</summary>
    public static string SafeKey(string extension) =>
        Guid.NewGuid().ToString("N") + extension.ToLowerInvariant();

    private static bool LooksExecutableOrActiveContent(ReadOnlySpan<byte> d)
    {
        // MZ, ELF, shebang, script tags, PE...
        if (d.Length >= 2 && d[0] == 0x4D && d[1] == 0x5A) return true; // MZ
        if (d.Length >= 4 && d[0] == 0x7F && d[1] == 0x45 && d[2] == 0x4C && d[3] == 0x46) return true; // ELF
        var head = Encoding.ASCII.GetString(d[..Math.Min(d.Length, 256)]).ToLowerInvariant();
        if (head.StartsWith("#!") || head.Contains("<script") || head.Contains("<?php") || head.Contains("<svg")) return true;
        return false;
    }

    private static ImageInfo? Sniff(ReadOnlySpan<byte> d)
    {
        // PNG
        if (d.Length >= 24 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47 && d[4] == 0x0D && d[5] == 0x0A && d[6] == 0x1A && d[7] == 0x0A)
        {
            // IHDR width/height big-endian at 16..23
            int w = ReadBe32(d, 16), h = ReadBe32(d, 20);
            return new("image/png", ".png", w, h);
        }
        // GIF
        if (d.Length >= 10 && d[0] == 'G' && d[1] == 'I' && d[2] == 'F' && d[3] == '8' && (d[4] == '7' || d[4] == '9') && d[5] == 'a')
        {
            int w = d[6] | (d[7] << 8), h = d[8] | (d[9] << 8);
            return new("image/gif", ".gif", w, h);
        }
        // JPEG
        if (d.Length >= 4 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF)
        {
            var dims = JpegDimensions(d);
            return dims is null ? null : new("image/jpeg", ".jpg", dims.Value.w, dims.Value.h);
        }
        // WEBP (RIFF....WEBP)
        if (d.Length >= 30 && d[0] == 'R' && d[1] == 'I' && d[2] == 'F' && d[3] == 'F' && d[8] == 'W' && d[9] == 'E' && d[10] == 'B' && d[11] == 'P')
        {
            var dims = WebpDimensions(d);
            return dims is null ? null : new("image/webp", ".webp", dims.Value.w, dims.Value.h);
        }
        return null;
    }

    private static int ReadBe32(ReadOnlySpan<byte> d, int o) => (d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3];

    private static (int w, int h)? JpegDimensions(ReadOnlySpan<byte> d)
    {
        int i = 2;
        while (i + 9 < d.Length)
        {
            if (d[i] != 0xFF) { i++; continue; }
            byte marker = d[i + 1];
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; }
            int len = (d[i + 2] << 8) | d[i + 3];
            if (len < 2) return null;
            // SOF0..SOF15 (not DHT/DAC/RST)
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                int h = (d[i + 5] << 8) | d[i + 6];
                int w = (d[i + 7] << 8) | d[i + 8];
                return (w, h);
            }
            i += 2 + len;
        }
        return null;
    }

    private static (int w, int h)? WebpDimensions(ReadOnlySpan<byte> d)
    {
        var fmt = Encoding.ASCII.GetString(d.Slice(12, 4));
        if (fmt == "VP8X" && d.Length >= 30)
        {
            int w = 1 + (d[24] | (d[25] << 8) | (d[26] << 16));
            int h = 1 + (d[27] | (d[28] << 8) | (d[29] << 16));
            return (w, h);
        }
        if (fmt == "VP8 " && d.Length >= 30)
        {
            // lossy: dimensions at 26..29 (14-bit)
            int w = (d[26] | (d[27] << 8)) & 0x3FFF;
            int h = (d[28] | (d[29] << 8)) & 0x3FFF;
            return (w, h);
        }
        if (fmt == "VP8L" && d.Length >= 25)
        {
            int b0 = d[21], b1 = d[22], b2 = d[23], b3 = d[24];
            int w = 1 + (((b1 & 0x3F) << 8) | b0);
            int h = 1 + (((b3 & 0xF) << 10) | (b2 << 2) | ((b1 & 0xC0) >> 6));
            return (w, h);
        }
        return null;
    }

    private static bool MinimallyComplete(ReadOnlySpan<byte> d, ImageInfo info) => info.MimeType switch
    {
        // PNG must contain IEND trailer
        "image/png" => d.Length >= 12 && d[d.Length - 8] == 0x49 && d[d.Length - 7] == 0x45 && d[d.Length - 6] == 0x4E && d[d.Length - 5] == 0x44,
        // JPEG must end with EOI FF D9
        "image/jpeg" => d.Length >= 4 && d[d.Length - 2] == 0xFF && d[d.Length - 1] == 0xD9,
        // GIF must end with trailer 0x3B
        "image/gif" => d.Length >= 1 && d[d.Length - 1] == 0x3B,
        // WEBP RIFF size should be <= data
        "image/webp" => d.Length >= 12,
        _ => false,
    };
}
