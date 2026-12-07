namespace Kemra.Api.Models;

/// <summary>Metadata and external storage reference only. No file bytes are stored in SQL.</summary>
public sealed class MediaAsset
{
    public int Id { get; set; }

    public string StorageProvider { get; set; } = string.Empty;

    public string StorageKey { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    /// <summary>Image or Video.</summary>
    public string Kind { get; set; } = string.Empty;

    public string MimeType { get; set; } = string.Empty;

    public long Bytes { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    public string Checksum { get; set; } = string.Empty;

    /// <summary>Optional default alternative text; per-product-image alt text may override it.</summary>
    public string? AltText { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<ProductImage> ProductImages { get; set; } = new List<ProductImage>();
}
