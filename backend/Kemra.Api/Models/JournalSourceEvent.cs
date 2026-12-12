namespace Kemra.Api.Models;

/// <summary>
/// Posting source-event registry: the permanent five-part source identity is unique for the
/// life of the row, even after its journal is reversed. JournalId is a plain logical reference
/// until the future JournalEntries table exists; it intentionally has no foreign key yet.
/// </summary>
public sealed class JournalSourceEvent
{
    public int Id { get; set; }

    public string SourceType { get; set; } = string.Empty;

    public string SourceId { get; set; } = string.Empty;

    public string EventType { get; set; } = string.Empty;

    public string PostingRuleCode { get; set; } = string.Empty;

    public long SequenceNo { get; set; }

    public int? JournalId { get; set; }

    /// <summary>Received, Processed or Failed.</summary>
    public string Status { get; set; } = string.Empty;

    public int Attempts { get; set; }

    public string? LastErrorCode { get; set; }

    public Guid CorrelationId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }
}
