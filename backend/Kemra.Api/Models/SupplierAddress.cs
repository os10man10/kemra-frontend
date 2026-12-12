namespace Kemra.Api.Models;

/// <summary>One address of a Supplier (Batch 1); no default concept in this slice.</summary>
public sealed class SupplierAddress
{
    public int Id { get; set; }

    public int SupplierId { get; set; }

    public Supplier Supplier { get; set; } = null!;

    /// <summary><Billing|Shipping|Registered>; database CHECK-constrained.</summary>
    public string Kind { get; set; } = string.Empty;

    public string AddressLine1 { get; set; } = string.Empty;

    public string? AddressLine2 { get; set; }

    public string City { get; set; } = string.Empty;

    public string? Region { get; set; }

    public string? PostalCode { get; set; }

    public string Country { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
