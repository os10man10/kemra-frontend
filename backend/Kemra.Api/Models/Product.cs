namespace Kemra.Api.Models;

/// <summary>Catalog product. Prices are store-currency amounts, currently EGP by convention.</summary>
public sealed class Product
{
    public int Id { get; set; }

    /// <summary>
    /// Optional classification. A simple product is sellable without a category; when set,
    /// the value must reference an existing category and foreign-key integrity is preserved.
    /// </summary>
    public int? CategoryId { get; set; }

    public Category? Category { get; set; }

    /// <summary>Products default to NotSpecified until a product service sets it explicitly.</summary>
    public int AudienceId { get; set; } = AudienceIds.NotSpecified;

    public Audience Audience { get; set; } = null!;

    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string? Brand { get; set; }

    public decimal Price { get; set; }

    public decimal? CompareAtPrice { get; set; }

    public decimal? CostPerItem { get; set; }

    public string? SeoTitle { get; set; }

    public string? SeoDescription { get; set; }

    public string? SeoHandle { get; set; }

    public string PublicationStatus { get; set; } = "draft";

    public string? Tags { get; set; }

    public string? Source { get; set; }

    public string? SourceKey { get; set; }

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }

    public ICollection<ProductCollection> ProductCollections { get; set; } = new List<ProductCollection>();

    public ICollection<ProductOptionGroup> OptionGroups { get; set; } = new List<ProductOptionGroup>();

    public ICollection<Variant> Variants { get; set; } = new List<Variant>();

    public ICollection<ProductImage> Images { get; set; } = new List<ProductImage>();
}
