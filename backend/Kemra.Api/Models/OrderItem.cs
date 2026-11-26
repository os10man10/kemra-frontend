namespace Kemra.Api.Models;

/// <summary>
/// Historical order line. Catalog identifiers are kept for referential checks, while all
/// displayed values are stored here so later catalog edits never rewrite old orders.
/// </summary>
public sealed class OrderItem
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public Order Order { get; set; } = null!;

    public int ProductId { get; set; }

    public Product Product { get; set; } = null!;

    /// <summary>NULL means the product was sold without options.</summary>
    public int? VariantId { get; set; }

    public Variant? Variant { get; set; }

    public string ProductNameSnapshot { get; set; } = string.Empty;

    public string? BrandSnapshot { get; set; }

    public string? SkuSnapshot { get; set; }

    /// <summary>Canonical option selection at purchase time; empty for products without options.</summary>
    public string OptionsSnapshot { get; set; } = string.Empty;

    public string? ImageUrlSnapshot { get; set; }

    public string? ImageAltTextSnapshot { get; set; }

    public decimal UnitPriceSnapshot { get; set; }

    public int Quantity { get; set; }

    public decimal DiscountAmountSnapshot { get; set; }

    public decimal LineTotalSnapshot { get; set; }
}
