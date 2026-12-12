namespace Kemra.Api.Models;

/// <summary>Product type such as perfumes, shoes, watches, makeup or accessories.</summary>
public sealed class Category
{
    public int Id { get; set; }

    public string Slug { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public bool IsVisible { get; set; } = true;

    /// <summary>When true, this department is eligible for home-page display; ordering uses Position.</summary>
    public bool ShowOnHome { get; set; } = true;

    public bool IsComingSoon { get; set; }

    public int Position { get; set; }

    /// <summary>Optional department image referencing a reusable media asset. No bytes stored here.</summary>
    public int? ImageMediaAssetId { get; set; }

    public MediaAsset? Image { get; set; }

    public int? ParentId { get; set; }

    public Category? Parent { get; set; }

    public ICollection<Category> Children { get; set; } = new List<Category>();

    public ICollection<Product> Products { get; set; } = new List<Product>();

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }
}
