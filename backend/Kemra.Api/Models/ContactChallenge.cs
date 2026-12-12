namespace Kemra.Api.Models;

/// <summary>
/// Mutable security state of one contact-verification challenge (Batch 1,
/// Option C): this row holds current state only (Attempts/ConsumedAt/
/// InvalidatedAt/CompletedBy); append-only evidence lives in AuditLog rows
/// written in the same transaction. Binding fields are immutable after
/// issuance. Only <c>VerifyContact</c> is executable in Batch 1;
/// <c>GuestOrderLink</c> is reserved for the future linking batch.
/// </summary>
public sealed class ContactChallenge
{
    public int Id { get; set; }

    public Guid PublicId { get; set; }

    /// <summary><VerifyContact> in Batch 1; <GuestOrderLink> reserved.</summary>
    public string Purpose { get; set; } = "VerifyContact";

    public int CustomerId { get; set; }

    public Customer Customer { get; set; } = null!;

    public int CustomerContactId { get; set; }

    public CustomerContact CustomerContact { get; set; } = null!;

    /// <summary>Unused by VerifyContact; reserved for GuestOrderLink binding.</summary>
    public int? OrderId { get; set; }

    public Order? Order { get; set; }

    /// <summary><Email|Phone>; matches the bound contact channel.</summary>
    public string Channel { get; set; } = string.Empty;

    /// <summary>Normalized destination the code was issued for (contact value).</summary>
    public string DestinationNormalized { get; set; } = string.Empty;

    /// <summary>Random per-challenge salt (hex). Never exposed via APIs.</summary>
    public string CodeSalt { get; set; } = string.Empty;

    /// <summary>SHA-256(salt || code), hex. Plaintext codes are never stored.</summary>
    public string CodeHash { get; set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? ConsumedAt { get; set; }

    public DateTimeOffset? InvalidatedAt { get; set; }

    public int Attempts { get; set; }

    public int IssuedByAdminUserId { get; set; }

    public ApplicationUser IssuedByAdminUser { get; set; } = null!;

    public int? CompletedByAdminUserId { get; set; }

    public ApplicationUser? CompletedByAdminUser { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }
}
