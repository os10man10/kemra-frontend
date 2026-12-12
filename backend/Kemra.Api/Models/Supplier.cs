namespace Kemra.Api.Models;

/// <summary>
/// Supplier party master (Batch 1). Code is manually entered, normalized to
/// uppercase, and unique. TaxReference is opaque text only (no tax rules in
/// this slice, ADR-O6). No procurement or financial documents yet.
/// </summary>
public sealed class Supplier
{
    public int Id { get; set; }

    public string Code { get; set; } = string.Empty;

    public string LegalName { get; set; } = string.Empty;

    public string? DisplayName { get; set; }

    public string? TaxReference { get; set; }

    public int? PaymentTermsDays { get; set; }

    public string? PaymentTermsText { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }

    public ICollection<SupplierContact> Contacts { get; set; } = new List<SupplierContact>();

    public ICollection<SupplierAddress> Addresses { get; set; } = new List<SupplierAddress>();
}
