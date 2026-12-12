namespace Kemra.Api.Models;

/// <summary>A sellable unit with real options. Products without options have no Variant rows.</summary>
public sealed class Variant
{
    public int Id { get; set; }

    public int ProductId { get; set; }

    public Product Product { get; set; } = null!;

    public string? Sku { get; set; }

    public string? Barcode { get; set; }

    public decimal Price { get; set; }

    public decimal? CompareAtPrice { get; set; }

    public decimal? CostPerItem { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Canonical representation of selected group/value ids, for debugging only.</summary>
    public string OptionsKey { get; set; } = string.Empty;

    /// <summary>SHA-256 of the canonical id-based selection; unique per product.</summary>
    public string OptionsHash { get; set; } = string.Empty;

    public ICollection<VariantOptionValue> OptionValues { get; set; } = new List<VariantOptionValue>();

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }
}
