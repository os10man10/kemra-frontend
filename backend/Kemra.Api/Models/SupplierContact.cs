namespace Kemra.Api.Models;

/// <summary>One contact person/channel of a Supplier (Batch 1).</summary>
public sealed class SupplierContact
{
    public int Id { get; set; }

    public int SupplierId { get; set; }

    public Supplier Supplier { get; set; } = null!;

    /// <summary><Primary|Finance|Operations> or null; database CHECK-constrained when present.</summary>
    public string? Kind { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
