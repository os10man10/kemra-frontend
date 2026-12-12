namespace Kemra.Api.Models;

/// <summary>
/// Customer party master (Batch 1), deliberately separate from administrative
/// Identity (ADR-A3). Contact details live exclusively in CustomerContacts.
/// No credentials, balances, or notes exist in this slice.
/// </summary>
public sealed class Customer
{
    public int Id { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    /// <summary><Active|Disabled>; database CHECK-constrained.</summary>
    public string Status { get; set; } = "Active";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }

    public ICollection<CustomerContact> Contacts { get; set; } = new List<CustomerContact>();

    public ICollection<CustomerAddress> Addresses { get; set; } = new List<CustomerAddress>();

    public ICollection<ContactChallenge> Challenges { get; set; } = new List<ContactChallenge>();

    public ICollection<Order> Orders { get; set; } = new List<Order>();
}
