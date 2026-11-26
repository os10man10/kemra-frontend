namespace Kemra.Api.Models;

/// <summary>
/// Stock for one sellable unit: either the product itself or one of its variants.
/// Available quantity is computed as OnHand - Reserved and is never stored.
/// </summary>
public sealed class Inventory
{
    public int Id { get; set; }

    public int ProductId { get; set; }

    public Product Product { get; set; } = null!;

    /// <summary>NULL means product-level stock; a value means variant-level stock.</summary>
    public int? VariantId { get; set; }

    public Variant? Variant { get; set; }

    public int OnHand { get; set; }

    public int Reserved { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }

    public ICollection<InventoryMovement> Movements { get; set; } = new List<InventoryMovement>();
}
