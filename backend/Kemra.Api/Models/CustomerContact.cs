namespace Kemra.Api.Models;

/// <summary>
/// One email or phone contact channel of a Customer (Batch 1). Verification
/// state is per contact and may only advance through challenge consumption.
/// Phone numbers are never globally unique: families and businesses may share
/// them. Verified Active emails are globally unique (filtered index).
/// </summary>
public sealed class CustomerContact
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public Customer Customer { get; set; } = null!;

    /// <summary><Email|Phone>; database CHECK-constrained.</summary>
    public string Channel { get; set; } = string.Empty;

    /// <summary>Free-text label (for example Personal, Work); not an enum.</summary>
    public string? Label { get; set; }

    /// <summary>Original user-entered value, preserved for display.</summary>
    public string DisplayValue { get; set; } = string.Empty;

    /// <summary>Application-normalized value used for matching and uniqueness.</summary>
    public string NormalizedValue { get; set; } = string.Empty;

    public bool IsPrimary { get; set; }

    /// <summary><Unverified|Verified|Revoked>; database CHECK-constrained.</summary>
    public string VerificationStatus { get; set; } = "Unverified";

    public DateTimeOffset? VerifiedAt { get; set; }

    /// <summary><Active|Revoked>; database CHECK-constrained.</summary>
    public string Status { get; set; } = "Active";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }

    public ICollection<ContactChallenge> Challenges { get; set; } = new List<ContactChallenge>();
}
