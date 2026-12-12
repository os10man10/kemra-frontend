namespace Kemra.Api.Models;

/// <summary>
/// One address of a Customer (Batch 1), typed Shipping or Billing. Editing an
/// address never rewrites historical OrderCustomerSnapshot values.
/// </summary>
public sealed class CustomerAddress
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public Customer Customer { get; set; } = null!;

    /// <summary><Shipping|Billing>; database CHECK-constrained.</summary>
    public string Kind { get; set; } = "Shipping";

    public string AddressLine1 { get; set; } = string.Empty;

    public string? AddressLine2 { get; set; }

    public string City { get; set; } = string.Empty;

    public string? Region { get; set; }

    public string? PostalCode { get; set; }

    public string Country { get; set; } = string.Empty;

    /// <summary>At most one default per (Customer, Kind); filtered-unique enforced.</summary>
    public bool IsDefault { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }
}
