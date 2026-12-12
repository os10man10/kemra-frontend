using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kemra.Api.Tests;

/// <summary>
/// Dependency-free checks for the PH01 FoundationPrep schema slice (Batch 1 prep tables,
/// RowVersion additions, order CreatedAt index). They inspect EF Core design-time model
/// metadata only; no connection is opened.
/// </summary>
public static class FoundationPrepModelChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        var options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;")
            .Options;

        using var context = new KemraDbContext(options);
        var model = context.GetService<IDesignTimeModel>().Model;
        var auditLog = model.FindEntityType(typeof(AuditLog))!;
        var outbox = model.FindEntityType(typeof(OutboxMessage))!;
        var journalSource = model.FindEntityType(typeof(JournalSourceEvent))!;
        var order = model.FindEntityType(typeof(Order))!;

        await checkAsync("Foundation prep tables exist with expected keys and key properties", () =>
        {
            bool HasProperty(IEntityType entity, string name, Type type, bool nullable) =>
                entity.FindProperty(name) is { } property
                && property.ClrType == type
                && property.IsNullable == nullable;

            return Task.FromResult(
                auditLog.GetTableName() == "AuditLogs"
                && outbox.GetTableName() == "OutboxMessages"
                && journalSource.GetTableName() == "JournalSourceEvents"
                && auditLog.FindPrimaryKey()!.Properties.Single().Name == nameof(AuditLog.Id)
                && outbox.FindPrimaryKey()!.Properties.Single().Name == nameof(OutboxMessage.Id)
                && journalSource.FindPrimaryKey()!.Properties.Single().Name == nameof(JournalSourceEvent.Id)
                && HasProperty(auditLog, nameof(AuditLog.ActorKind), typeof(string), false)
                && HasProperty(auditLog, nameof(AuditLog.CustomerId), typeof(int?), true)
                && HasProperty(auditLog, nameof(AuditLog.CorrelationId), typeof(Guid), false)
                && HasProperty(outbox, nameof(OutboxMessage.PayloadJson), typeof(string), false)
                && HasProperty(outbox, nameof(OutboxMessage.AggregateSequence), typeof(long?), true)
                && HasProperty(journalSource, nameof(JournalSourceEvent.SequenceNo), typeof(long), false)
                && HasProperty(journalSource, nameof(JournalSourceEvent.JournalId), typeof(int?), true));
        });

        await checkAsync("AuditLog actor compatibility checks and Restrict FKs exist; CustomerId has no FK yet", () =>
        {
            var checks = auditLog.GetCheckConstraints().Select(c => c.Name).ToHashSet();
            var fks = auditLog.GetForeignKeys().ToList();
            return Task.FromResult(
                checks.Contains("CK_AuditLogs_ActorKind")
                && checks.Contains("CK_AuditLogs_ActorCompatibility")
                && fks.Any(fk => fk.Properties.Single().Name == nameof(AuditLog.AdminUserId) && fk.DeleteBehavior == DeleteBehavior.Restrict)
                && fks.Any(fk => fk.Properties.Single().Name == nameof(AuditLog.SourceOutboxMessageId) && fk.DeleteBehavior == DeleteBehavior.Restrict)
                && !fks.Any(fk => fk.Properties.Any(p => p.Name == nameof(AuditLog.CustomerId))));
        });

        await checkAsync("OutboxMessages has global idempotency uniqueness, aggregate-sequence uniqueness, polling index and attempts check", () =>
        {
            var indexes = outbox.GetIndexes().ToList();
            var checks = outbox.GetCheckConstraints().Select(c => c.Name).ToHashSet();
            return Task.FromResult(
                checks.Contains("CK_OutboxMessages_Attempts_NonNegative")
                && indexes.Any(ix => ix.GetDatabaseName() == "IX_OutboxMessages_IdempotencyKey"
                    && ix.IsUnique
                    && ix.Properties.Select(p => p.GetColumnName()).SequenceEqual(new[] { "IdempotencyKey" }))
                && indexes.Any(ix => ix.GetDatabaseName() == "IX_OutboxMessages_Aggregate_Sequence"
                    && ix.IsUnique
                    && ix.GetFilter() == "[AggregateSequence] IS NOT NULL"
                    && ix.Properties.Select(p => p.GetColumnName()).SequenceEqual(new[] { "AggregateType", "AggregateId", "AggregateSequence" }))
                && indexes.Any(ix => ix.GetDatabaseName() == "IX_OutboxMessages_Polling"
                    && !ix.IsUnique
                    && ix.Properties.Select(p => p.GetColumnName()).SequenceEqual(new[] { "Status", "NextRetryAt", "LeaseExpiresAt" })));
        });

        await checkAsync("JournalSourceEvents has permanent five-part source uniqueness and filtered JournalId uniqueness without FK", () =>
        {
            var indexes = journalSource.GetIndexes().ToList();
            var checks = journalSource.GetCheckConstraints().Select(c => c.Name).ToHashSet();
            return Task.FromResult(
                checks.Contains("CK_JournalSourceEvents_Attempts_NonNegative")
                && indexes.Any(ix => ix.GetDatabaseName() == "IX_JournalSourceEvents_SourceIdentity"
                    && ix.IsUnique
                    && ix.Properties.Select(p => p.GetColumnName()).SequenceEqual(
                        new[] { "SourceType", "SourceId", "EventType", "PostingRuleCode", "SequenceNo" }))
                && indexes.Any(ix => ix.GetDatabaseName() == "IX_JournalSourceEvents_JournalId"
                    && ix.IsUnique
                    && ix.GetFilter() == "[JournalId] IS NOT NULL"
                    && ix.Properties.Select(p => p.GetColumnName()).SequenceEqual(new[] { "JournalId" }))
                && !journalSource.GetForeignKeys().Any(fk => fk.Properties.Any(p => p.Name == nameof(JournalSourceEvent.JournalId))));
        });

        await checkAsync("RowVersion concurrency tokens exist on the five PH01 entities and the four pre-existing ones", () =>
        {
            bool HasRowVersion(Type entityType)
            {
                var entity = model.FindEntityType(entityType)!;
                var rowVersion = entity.FindProperty("RowVersion");
                return rowVersion is not null
                    && rowVersion.ClrType == typeof(byte[])
                    && rowVersion.IsConcurrencyToken
                    && rowVersion.GetColumnType() == "rowversion";
            }

            return Task.FromResult(
                HasRowVersion(typeof(Category))
                && HasRowVersion(typeof(Collection))
                && HasRowVersion(typeof(Discount))
                && HasRowVersion(typeof(StoreSettings))
                && HasRowVersion(typeof(Variant))
                && HasRowVersion(typeof(Product))
                && HasRowVersion(typeof(Banner))
                && HasRowVersion(typeof(Inventory))
                && HasRowVersion(typeof(Order)));
        });

        await checkAsync("Orders has the non-unique IX_Orders_CreatedAt index", () =>
        {
            var index = order.GetIndexes().SingleOrDefault(ix => ix.GetDatabaseName() == "IX_Orders_CreatedAt");
            return Task.FromResult(index is not null
                && !index.IsUnique
                && index.Properties.Select(p => p.GetColumnName()).SequenceEqual(new[] { "CreatedAt" }));
        });

        await checkAsync("OutboxMessages and JournalSourceEvents carry RowVersion concurrency tokens", () =>
        {
            bool HasRowVersion(IEntityType entity)
            {
                var rowVersion = entity.FindProperty("RowVersion");
                return rowVersion is not null
                    && rowVersion.ClrType == typeof(byte[])
                    && rowVersion.IsConcurrencyToken
                    && rowVersion.GetColumnType() == "rowversion";
            }

            return Task.FromResult(HasRowVersion(outbox) && HasRowVersion(journalSource));
        });

        await checkAsync("AuditLogs carries all five named indexes with expected columns, uniqueness and filter", () =>
        {
            var indexes = auditLog.GetIndexes().GroupBy(ix => ix.GetDatabaseName()).ToDictionary(g => g.Key!, g => g.First());
            string[] Cols(string name) => indexes[name].Properties.Select(p => p.GetColumnName()).ToArray();
            return Task.FromResult(
                indexes.ContainsKey("IX_AuditLogs_Entity")
                && Cols("IX_AuditLogs_Entity").SequenceEqual(new[] { "EntityType", "EntityId", "OccurredAt" })
                && indexes.ContainsKey("IX_AuditLogs_CorrelationId")
                && Cols("IX_AuditLogs_CorrelationId").SequenceEqual(new[] { "CorrelationId" })
                && indexes.ContainsKey("IX_AuditLogs_Actor")
                && Cols("IX_AuditLogs_Actor").SequenceEqual(new[] { "ActorKind", "AdminUserId", "OccurredAt" })
                && indexes.ContainsKey("IX_AuditLogs_Customer")
                && Cols("IX_AuditLogs_Customer").SequenceEqual(new[] { "CustomerId", "OccurredAt" })
                && indexes.ContainsKey("IX_AuditLogs_SourceOutboxMessageId")
                && indexes["IX_AuditLogs_SourceOutboxMessageId"].IsUnique
                && indexes["IX_AuditLogs_SourceOutboxMessageId"].GetFilter() == "[SourceOutboxMessageId] IS NOT NULL"
                && Cols("IX_AuditLogs_SourceOutboxMessageId").SequenceEqual(new[] { "SourceOutboxMessageId" }));
        });

        await checkAsync("Attempts defaults to 0 and ProcessedAt is nullable on OutboxMessages and JournalSourceEvents", () =>
        {
            var outboxAttempts = outbox.FindProperty(nameof(OutboxMessage.Attempts))!;
            var journalAttempts = journalSource.FindProperty(nameof(JournalSourceEvent.Attempts))!;
            return Task.FromResult(
                Equals(outboxAttempts.GetDefaultValue(), 0)
                && Equals(journalAttempts.GetDefaultValue(), 0)
                && outbox.FindProperty(nameof(OutboxMessage.ProcessedAt))!.IsNullable
                && journalSource.FindProperty(nameof(JournalSourceEvent.ProcessedAt))!.IsNullable);
        });

        await checkAsync("C12 snapshot consistency: working snapshot body equals Designer#16 model; Designer#15 has lifecycle, Designer#14 prep without lifecycle", () =>
        {
            string ReadMigration(string name)
            {
                var path = Path.GetFullPath(Path.Combine(
                    AppContext.BaseDirectory, "..", "..", "..", "..",
                    "Kemra.Api", "Data", "Migrations", name));
                return File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n") : string.Empty;
            }
            static string ModelBody(string text)
            {
                var marker = text.IndexOf("modelBuilder.Entity", StringComparison.Ordinal);
                return marker >= 0 ? text[marker..] : string.Empty;
            }

            var snapshot = ReadMigration("KemraDbContextModelSnapshot.cs");
            var designer16 = ReadMigration("20261212104727_AddBatch1PartyMasterData.Designer.cs");
            var designer15 = ReadMigration("20261211104709_AddAdminAccountLifecycle.Designer.cs");
            var designer14 = ReadMigration("20261211084158_PH01FoundationPrep.Designer.cs");
            return Task.FromResult(
                snapshot.Length > 0 && designer16.Length > 0 && designer15.Length > 0 && designer14.Length > 0
                && ModelBody(snapshot) == ModelBody(designer16)
                && designer16.Contains("Customers", StringComparison.Ordinal)
                && designer14.Contains("AuditLogs", StringComparison.Ordinal)
                && designer14.Contains("OutboxMessages", StringComparison.Ordinal)
                && designer14.Contains("JournalSourceEvents", StringComparison.Ordinal)
                && !designer14.Contains("IsEnabled", StringComparison.Ordinal)
                && !designer14.Contains("CreatedByAdminUserId", StringComparison.Ordinal)
                && designer15.Contains("IsEnabled", StringComparison.Ordinal)
                && snapshot.Contains("IX_Orders_CreatedAt", StringComparison.Ordinal));
        });
    }
}
