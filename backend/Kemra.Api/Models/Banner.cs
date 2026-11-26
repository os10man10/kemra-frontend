namespace Kemra.Api.Models;

/// <summary>Home-page banner referencing external media and one destination.</summary>
public sealed class Banner
{
    public int Id { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? Subtitle { get; set; }

    public string CtaLabel { get; set; } = string.Empty;

    public int MediaAssetId { get; set; }

    public MediaAsset MediaAsset { get; set; } = null!;

    public int? PosterMediaAssetId { get; set; }

    public MediaAsset? PosterMediaAsset { get; set; }

    public int? CategoryId { get; set; }

    public Category? Category { get; set; }

    public int? CollectionId { get; set; }

    public Collection? Collection { get; set; }

    public int Position { get; set; }

    public bool IsVisible { get; set; }
}
