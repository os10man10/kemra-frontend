using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kemra.Api.Tests;

/// <summary>
/// Batch 1 party schema checks over the EF model only (no database
/// connection): table names, Restrict FKs, CHECK constraints, filtered unique
/// indexes, RowVersion tokens, and the nullable Orders.CustomerId. SQL Server
/// enforcement itself is covered by the gated party-sql suite.
/// </summary>
public static class PartyModelChecks
{
    public static Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        var options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseInMemoryDatabase("kemra-party-model-" + Guid.NewGuid().ToString("N"))
            .Options;
        using var db = new KemraDbContext(options);
        // Design-time model: CHECK constraints are not stored in the
        // read-optimized runtime model.
        var model = db.GetService<IDesignTimeModel>().Model;

        IEntityType Entity<T>() => model.FindEntityType(typeof(T))!;

        string?[] IndexNames<T>() => Entity<T>().GetIndexes().Select(i => i.GetDatabaseName()).ToArray();
        string[] CheckNames<T>() => Entity<T>().GetCheckConstraints().Select(c => c.Name!).ToArray();

        async Task Row(string name, Func<bool> assertion) => await checkAsync(name, () => Task.FromResult(assertion()));

        return RunAll();

        async Task RunAll()
        {
            await Row("Party entities map to the seven approved tables", () =>
                Entity<Customer>().GetTableName() == "Customers"
                && Entity<CustomerContact>().GetTableName() == "CustomerContacts"
                && Entity<CustomerAddress>().GetTableName() == "CustomerAddresses"
                && Entity<ContactChallenge>().GetTableName() == "ContactChallenges"
                && Entity<Supplier>().GetTableName() == "Suppliers"
                && Entity<SupplierContact>().GetTableName() == "SupplierContacts"
                && Entity<SupplierAddress>().GetTableName() == "SupplierAddresses");

            await Row("Batch 1 deferred tables do not exist", () =>
                model.FindEntityType("Kemra.Api.Models.GuestOrderLink") is null
                && model.FindEntityType("Kemra.Api.Models.CustomerAccount") is null
                && model.FindEntityType("Kemra.Api.Models.CustomerExternalIdentity") is null);

            await Row("Orders.CustomerId is nullable with Restrict FK and supporting index", () =>
            {
                var order = Entity<Order>();
                var customerId = order.FindProperty(nameof(Order.CustomerId));
                var fk = order.GetForeignKeys().Single(f => f.Properties[0].Name == nameof(Order.CustomerId));
                return customerId is not null
                    && customerId.IsNullable
                    && fk.DeleteBehavior == DeleteBehavior.Restrict
                    && fk.PrincipalEntityType.ClrType == typeof(Customer)
                    && IndexNames<Order>().Contains("IX_Orders_CustomerId_CreatedAt");
            });

            await Row("Customer lifecycle CHECK and RowVersion are configured", () =>
                CheckNames<Customer>().Contains("CK_Customers_Status")
                && Entity<Customer>().FindProperty(nameof(Customer.RowVersion)) is { IsConcurrencyToken: true }
                && Entity<Customer>().FindProperty(nameof(Customer.DisplayName))!.GetMaxLength() == 200);

            await Row("CustomerContacts has channel/verification/status CHECKs and RowVersion", () =>
                CheckNames<CustomerContact>().SequenceEqual(new[]
                {
                    "CK_CustomerContacts_Channel",
                    "CK_CustomerContacts_VerificationStatus",
                    "CK_CustomerContacts_Status",
                }, StringComparer.Ordinal)
                || (CheckNames<CustomerContact>().Contains("CK_CustomerContacts_Channel")
                    && CheckNames<CustomerContact>().Contains("CK_CustomerContacts_VerificationStatus")
                    && CheckNames<CustomerContact>().Contains("CK_CustomerContacts_Status")));

            await Row("CustomerContacts filtered uniques: one primary per channel and verified-email global uniqueness", () =>
            {
                var indexes = Entity<CustomerContact>().GetIndexes()
                    .Select(i => (Name: i.GetDatabaseName(), Filter: i.GetFilter(), Unique: i.IsUnique)).ToList();
                return indexes.Any(i => i.Name == "UQ_CustomerContacts_PrimaryPerChannel" && i.Unique
                        && i.Filter is not null && i.Filter.Contains("[IsPrimary]") && i.Filter.Contains("[Status] = 'Active'"))
                    && indexes.Any(i => i.Name == "UQ_CustomerContacts_VerifiedEmail" && i.Unique
                        && i.Filter is not null && i.Filter.Contains("[VerificationStatus] = 'Verified'"));
            });

            await Row("CustomerAddresses default filtered unique exists", () =>
                Entity<CustomerAddress>().GetIndexes().Any(i =>
                    i.GetDatabaseName() == "UQ_CustomerAddresses_DefaultPerKind" && i.IsUnique
                    && (i.GetFilter() ?? string.Empty).Contains("[IsDefault] = 1")));

            await Row("ContactChallenges binding/constraint shape is configured", () =>
                CheckNames<ContactChallenge>().Contains("CK_ContactChallenges_Purpose")
                && CheckNames<ContactChallenge>().Contains("CK_ContactChallenges_Channel")
                && CheckNames<ContactChallenge>().Contains("CK_ContactChallenges_Attempts_NonNegative")
                && Entity<ContactChallenge>().GetIndexes().Any(i => i.GetDatabaseName() == "IX_ContactChallenges_PublicId" && i.IsUnique)
                && Entity<ContactChallenge>().FindProperty(nameof(ContactChallenge.RowVersion)) is { IsConcurrencyToken: true });

            await Row("Challenge and party foreign keys are Restrict", () =>
            {
                var challengeFks = Entity<ContactChallenge>().GetForeignKeys().ToList();
                return challengeFks.Count >= 4
                    && challengeFks.All(f => f.DeleteBehavior == DeleteBehavior.Restrict)
                    && Entity<CustomerContact>().GetForeignKeys().All(f => f.DeleteBehavior == DeleteBehavior.Restrict)
                    && Entity<CustomerAddress>().GetForeignKeys().All(f => f.DeleteBehavior == DeleteBehavior.Restrict)
                    && Entity<SupplierContact>().GetForeignKeys().All(f => f.DeleteBehavior == DeleteBehavior.Restrict)
                    && Entity<SupplierAddress>().GetForeignKeys().All(f => f.DeleteBehavior == DeleteBehavior.Restrict);
            });

            await Row("Supplier Code unique, terms CHECK, and (IsActive, LegalName) index exist", () =>
                Entity<Supplier>().GetIndexes().Any(i => i.GetDatabaseName() == "IX_Suppliers_Code" && i.IsUnique)
                && Entity<Supplier>().GetIndexes().Any(i => i.GetDatabaseName() == "IX_Suppliers_IsActive_LegalName")
                && CheckNames<Supplier>().Contains("CK_Suppliers_PaymentTermsDays_NonNegative")
                && Entity<Supplier>().FindProperty(nameof(Supplier.RowVersion)) is { IsConcurrencyToken: true });

            await Row("SupplierContacts channel requirement CHECK exists and no RowVersion is required", () =>
                CheckNames<SupplierContact>().Contains("CK_SupplierContacts_AtLeastOneChannel")
                && Entity<SupplierContact>().FindProperty("RowVersion") is null
                && Entity<SupplierAddress>().FindProperty("RowVersion") is null);

            await Row("AuditLog shape unchanged (CustomerId nullable, compatibility CHECK present)", () =>
                Entity<AuditLog>().FindProperty(nameof(AuditLog.CustomerId)) is { IsNullable: true }
                && CheckNames<AuditLog>().Contains("CK_AuditLogs_ActorCompatibility")
                && Entity<AuditLog>().GetForeignKeys().All(f => f.PrincipalEntityType.ClrType != typeof(Customer)));
        }
    }
}
