namespace Kemra.Api.Models;

/// <summary>
/// Append-only audit record for consequential actions. Before/after payloads are redacted
/// application-side (no secrets). CustomerId is a plain logical reference until the future
/// Customers table exists; it intentionally has no foreign key yet.
/// </summary>
public sealed class AuditLog
{
    public int Id { get; set; }

    /// <summary>Admin, System, Worker, Guest or Customer.</summary>
    public string ActorKind { get; set; } = string.Empty;

    public int? AdminUserId { get; set; }

    public ApplicationUser? AdminUser { get; set; }

    public int? CustomerId { get; set; }

    public string Action { get; set; } = string.Empty;

    public string EntityType { get; set; } = string.Empty;

    public string EntityId { get; set; } = string.Empty;

    public string? BeforeJson { get; set; }

    public string? AfterJson { get; set; }

    public string? Reason { get; set; }

    public Guid CorrelationId { get; set; }

    public int? SourceOutboxMessageId { get; set; }

    public OutboxMessage? SourceOutboxMessage { get; set; }

    public DateTimeOffset OccurredAt { get; set; }
}
