using System.Text.Json;
using Kemra.Api.Data;
using Kemra.Api.Models;

namespace Kemra.Api.Endpoints;

/// <summary>
/// Fail-closed audit for party (Batch 1) mutations. Unlike the catalog audit
/// helper, a missing/unresolvable actor is an error: party handlers must
/// resolve the actor first and abort (503) rather than silently skip the
/// audit row. Rows are added inside the caller's transaction, so an audit
/// failure rolls the mutation back. Admin-actor rows always keep
/// <c>AuditLog.CustomerId = NULL</c> (existing CHECK constraint compatibility);
/// payloads are allow-listed and masked — never full contacts, codes, or secrets.
/// </summary>
public static class PartyAudit
{
    public static async Task<int?> ResolveRequiredActorIdAsync(
        KemraDbContext db, HttpContext httpContext, CancellationToken cancellationToken)
    {
        return await AdminCatalogEndpoints.ResolveExistingActorIdAsync(db, httpContext, cancellationToken).ConfigureAwait(false);
    }

    public static void Add(
        KemraDbContext db, int actorId, string? correlationId, string action,
        string entityType, string entityId, object? before, object? after,
        string? reason, DateTimeOffset now)
    {
        db.AuditLogs.Add(new AuditLog
        {
            ActorKind = "Admin",
            AdminUserId = actorId,
            CustomerId = null,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            BeforeJson = before is null ? null : JsonSerializer.Serialize(before),
            AfterJson = after is null ? null : JsonSerializer.Serialize(after),
            Reason = reason,
            CorrelationId = Guid.TryParse(correlationId, out var correlation) ? correlation : Guid.NewGuid(),
            OccurredAt = now,
        });
    }

    /// <summary>Masks an email for audit payloads: first local char + domain only.</summary>
    public static string MaskEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var at = value.IndexOf('@');
        if (at < 1) return "***";
        return $"{value[0]}***@{value[(at + 1)..]}";
    }

    /// <summary>Masks a phone for audit payloads: last four digits only.</summary>
    public static string MaskPhone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var digits = new string(value.Where(char.IsDigit).ToArray());
        return digits.Length <= 4 ? "***" : $"***{digits[^4..]}";
    }

    public static string MaskDestination(string channel, string? normalizedValue) =>
        string.Equals(channel, "Email", StringComparison.OrdinalIgnoreCase)
            ? MaskEmail(normalizedValue)
            : MaskPhone(normalizedValue);
}
