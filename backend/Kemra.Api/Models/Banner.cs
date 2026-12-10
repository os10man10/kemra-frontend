namespace Kemra.Api.Models;

/// <summary>Home-page banner referencing external media and one destination.</summary>
public sealed class Banner
{
    public int Id { get; set; }

    public string? Title { get; set; }

    public string? Subtitle { get; set; }

    public string? Eyebrow { get; set; }

    public string? CtaLabel { get; set; }

    public string? CtaLink { get; set; }

    public string? AltText { get; set; }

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

    public bool ShowEyebrow { get; set; } = true;

    public bool ShowTitle { get; set; } = true;

    public bool ShowDescription { get; set; } = true;

    public bool ShowButton { get; set; } = true;

    public string ContentAlignment { get; set; } = "left";

    public int OverlayOpacity { get; set; } = 48;

    public DateTimeOffset? StartsAt { get; set; }

    public DateTimeOffset? EndsAt { get; set; }

    public byte[]? RowVersion { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
