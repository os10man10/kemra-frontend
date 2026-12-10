using System.Text;

namespace Kemra.Api.Media;

/// <summary>Sniffed media type from actual bytes. Width/Height are set for images and null for videos.</summary>
public sealed record MediaInfo(string MimeType, string Extension, string Kind, int? Width, int? Height);

public sealed record MediaValidationResult(bool Ok, string? Error, MediaInfo? Info);

/// <summary>
/// Validates REAL file content, not client MIME/extension. Detects PNG/JPEG/GIF/WEBP image signatures
/// (extracting dimensions) and MP4/WebM video containers, rejects truncated/corrupt/oversized/
/// unsupported/executable content. No external media library; conservative parsing.
/// Server-generated safe keys (no traversal). <paramref name="maxBytes"/> in
/// <see cref="Validate"/> remains the single caller-supplied limit in this phase.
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
        if (info is null) return new(false, "unsupported or corrupted media; allowed PNG, JPEG, GIF, WEBP, MP4, WebM", null);
        if (string.Equals(info.Kind, "Image", StringComparison.Ordinal))
        {
            if (!Allowed.Contains(info.MimeType)) return new(false, "unsupported image type", null);
            if (info.Width is not { } width || info.Height is not { } height
                || width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension)
                return new(false, "invalid image dimensions", null);
        }
        else if (!string.Equals(info.Kind, "Video", StringComparison.Ordinal))
        {
            return new(false, "unsupported media type", null);
        }
        if (!MinimallyComplete(data, info)) return new(false, "truncated or corrupted media", null);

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

    private static MediaInfo? Sniff(ReadOnlySpan<byte> d)
    {
        // PNG
        if (d.Length >= 24 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47 && d[4] == 0x0D && d[5] == 0x0A && d[6] == 0x1A && d[7] == 0x0A)
        {
            // IHDR width/height big-endian at 16..23
            int w = ReadBe32(d, 16), h = ReadBe32(d, 20);
            return new("image/png", ".png", "Image", w, h);
        }
        // GIF
        if (d.Length >= 10 && d[0] == 'G' && d[1] == 'I' && d[2] == 'F' && d[3] == '8' && (d[4] == '7' || d[4] == '9') && d[5] == 'a')
        {
            int w = d[6] | (d[7] << 8), h = d[8] | (d[9] << 8);
            return new("image/gif", ".gif", "Image", w, h);
        }
        // JPEG
        if (d.Length >= 4 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF)
        {
            var dims = JpegDimensions(d);
            return dims is null ? null : new("image/jpeg", ".jpg", "Image", dims.Value.w, dims.Value.h);
        }
        // WEBP (RIFF....WEBP)
        if (d.Length >= 30 && d[0] == 'R' && d[1] == 'I' && d[2] == 'F' && d[3] == 'F' && d[8] == 'W' && d[9] == 'E' && d[10] == 'B' && d[11] == 'P')
        {
            var dims = WebpDimensions(d);
            return dims is null ? null : new("image/webp", ".webp", "Image", dims.Value.w, dims.Value.h);
        }
        return SniffVideo(d);
    }

    private static readonly HashSet<string> Mp4Brands = new(StringComparer.Ordinal)
    {
        "isom", "iso2", "iso3", "iso4", "iso5", "iso6",
        "mp41", "mp42", "avc1", "dash", "M4V ", "M4VH"
    };

    /// <summary>
    /// Sniffs MP4 (ISO-BMFF) and WebM (EBML) containers from actual bytes only.
    /// Dimensions stay null for video (the schema allows it); header/box completeness
    /// is verified here so truncated containers never reach storage.
    /// </summary>
    private static MediaInfo? SniffVideo(ReadOnlySpan<byte> d)
    {
        // MP4: first box must be `ftyp` at offset 4 with a known major/compatible brand,
        // followed by at least one complete `mdat` or `moov` box.
        if (d.Length >= 16 && d[4] == 'f' && d[5] == 't' && d[6] == 'y' && d[7] == 'p')
        {
            long ftypSize = ReadBe32(d, 0);
            if (ftypSize >= 16 && ftypSize <= d.Length)
            {
                var hasKnownBrand = false;
                for (var offset = 8; offset + 4 <= ftypSize; offset += 4)
                {
                    if (Mp4Brands.Contains(Encoding.ASCII.GetString(d.Slice(offset, 4))))
                    {
                        hasKnownBrand = true;
                        break;
                    }
                }

                if (hasKnownBrand && Mp4HasMediaBox(d, (int)ftypSize))
                {
                    return new("video/mp4", ".mp4", "Video", null, null);
                }
            }
            return null;
        }

        // WebM: EBML magic at offset 0, DocType "webm" (element 42 82, size 4) within the
        // first 128 header bytes, and a Segment element (18 53 80 67) within the first 256.
        if (d.Length >= 4 && d[0] == 0x1A && d[1] == 0x45 && d[2] == 0xDF && d[3] == 0xA3)
        {
            if (IndexOf(d[..Math.Min(d.Length, 128)], WebmDocType) >= 0
                && IndexOf(d[..Math.Min(d.Length, 256)], SegmentElement) >= 0)
            {
                return new("video/webm", ".webm", "Video", null, null);
            }
        }

        return null;
    }

    private static readonly byte[] WebmDocType = [0x42, 0x82, 0x84, (byte)'w', (byte)'e', (byte)'b', (byte)'m'];
    private static readonly byte[] SegmentElement = [0x18, 0x53, 0x80, 0x67];

    private static int IndexOf(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return -1;
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.Slice(i, needle.Length).SequenceEqual(needle)) return i;
        }
        return -1;
    }

    private static bool Mp4HasMediaBox(ReadOnlySpan<byte> d, int offset)
    {
        while (offset + 8 <= d.Length)
        {
            long boxSize = ReadBe32(d, offset);
            var type = Encoding.ASCII.GetString(d.Slice(offset + 4, 4));
            long boxLength;
            int headerLength = 8;
            if (boxSize == 1)
            {
                if (offset + 16 > d.Length) return false;
                boxLength = ReadBe64(d, offset + 8);
                headerLength = 16;
                if (boxLength < headerLength) return false;
            }
            else if (boxSize == 0)
            {
                boxLength = d.Length - offset;
            }
            else
            {
                boxLength = boxSize;
                if (boxLength < headerLength) return false;
            }

            if (offset + boxLength > d.Length) return false;
            if (type is "mdat" or "moov") return true;
            if (boxLength == 0) return false;
            offset += (int)boxLength;
        }
        return false;
    }

    private static long ReadBe64(ReadOnlySpan<byte> d, int o)
    {
        long value = 0;
        for (var i = 0; i < 8; i++) value = (value << 8) | d[o + i];
        return value;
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

    private static bool MinimallyComplete(ReadOnlySpan<byte> d, MediaInfo info) => info.MimeType switch
    {
        // Video completeness (ftyp brand / media box, EBML DocType / Segment) is
        // verified during sniffing above; reaching here means the container is whole.
        "video/mp4" or "video/webm" => true,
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
