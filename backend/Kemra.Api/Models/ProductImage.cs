namespace Kemra.Api.Models;

/// <summary>Ordered product image reference to an external media asset.</summary>
public sealed class ProductImage
{
    public int Id { get; set; }

    public int ProductId { get; set; }

    public Product Product { get; set; } = null!;

    public int MediaAssetId { get; set; }

    public MediaAsset MediaAsset { get; set; } = null!;

    public string? AltText { get; set; }

    public int Position { get; set; }
}
