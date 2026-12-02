using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kemra.Api.Tests;

/// <summary>
/// Dependency-free checks for the Inventory schema slice. They inspect EF Core model
/// metadata and the generated migration/snapshot source only; no connection is opened.
/// </summary>
public static class InventoryModelChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        var options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;")
            .Options;

        using var context = new KemraDbContext(options);
        var model = context.GetService<IDesignTimeModel>().Model;
        var stock = model.FindEntityType(typeof(Inventory))!;
        var movement = model.FindEntityType(typeof(InventoryMovement))!;

        await checkAsync("Inventory has int keys, int quantities, DateTimeOffset and rowversion", () =>
        {
            bool HasProperty(string name, Type type, bool nullable) =>
                stock.FindProperty(name) is { } property
                && property.ClrType == type
                && property.IsNullable == nullable;

            var id = stock.FindProperty(nameof(Inventory.Id))!;
            var rowVersion = stock.FindProperty(nameof(Inventory.RowVersion))!;

            return Task.FromResult(
                IsSimpleKey(stock, "Id")
                && id.ValueGenerated == ValueGenerated.OnAdd
                && HasProperty("Id", typeof(int), false)
                && HasProperty("ProductId", typeof(int), false)
                && HasProperty("VariantId", typeof(int?), true)
                && HasProperty("OnHand", typeof(int), false)
                && HasProperty("Reserved", typeof(int), false)
                && HasProperty("UpdatedAt", typeof(DateTimeOffset), false)
                && HasProperty("RowVersion", typeof(byte[]), true)
                && rowVersion.IsConcurrencyToken
                && rowVersion.GetColumnType() == "rowversion"
                && stock.FindProperty("Available") is null);
        });

        await checkAsync("InventoryMovement stores int snapshots, reason, note, batch and timestamp", () =>
        {
            bool HasProperty(string name, Type type, bool nullable) =>
                movement.FindProperty(name) is { } property
                && property.ClrType == type
                && property.IsNullable == nullable;

            var id = movement.FindProperty(nameof(InventoryMovement.Id))!;
            var reason = movement.FindProperty(nameof(InventoryMovement.Reason))!;
            var note = movement.FindProperty(nameof(InventoryMovement.Note))!;

            return Task.FromResult(
                IsSimpleKey(movement, "Id")
                && id.ValueGenerated == ValueGenerated.OnAdd
                && HasProperty("Id", typeof(int), false)
                && HasProperty("InventoryId", typeof(int), false)
                && HasProperty("OnHandBefore", typeof(int), false)
                && HasProperty("OnHandAfter", typeof(int), false)
                && HasProperty("ReservedBefore", typeof(int), false)
                && HasProperty("ReservedAfter", typeof(int), false)
                && HasProperty("Reason", typeof(string), false)
                && reason.GetMaxLength() == 32
                && HasProperty("Note", typeof(string), true)
                && note.GetMaxLength() == 2000
                && HasProperty("BatchId", typeof(Guid?), true)
                && HasProperty("CreatedAt", typeof(DateTimeOffset), false));
        });

        await checkAsync("Inventory FKs require Product and keep Variant on the same product", () =>
        {
            return Task.FromResult(
                HasForeignKey(stock, typeof(Product), ["ProductId"], ["Id"], required: true)
                && HasForeignKey(
                    stock,
                    typeof(Variant),
                    ["ProductId", "VariantId"],
                    ["ProductId", "Id"],
                    required: false));
        });

        await checkAsync("InventoryMovement FK points to Inventory", () =>
        {
            return Task.FromResult(
                HasForeignKey(movement, typeof(Inventory), ["InventoryId"], ["Id"], required: true));
        });

        await checkAsync("InventoryMovement has optional int order and admin-user references", () =>
        {
            bool HasProperty(string name, Type type, bool nullable) =>
                movement.FindProperty(name) is { } property
                && property.ClrType == type
                && property.IsNullable == nullable;

            return Task.FromResult(
                HasProperty("OrderId", typeof(int?), true)
                && HasProperty("UserId", typeof(int?), true));
        });

        await checkAsync("InventoryMovement keeps history with Restrict order/user FKs and lookup indexes", () =>
        {
            return Task.FromResult(
                HasForeignKey(movement, typeof(Order), ["OrderId"], ["Id"], required: false)
                && HasForeignKey(movement, typeof(ApplicationUser), ["UserId"], ["Id"], required: false)
                && HasIndex(movement, "IX_InventoryMovements_OrderId", ["OrderId"], unique: false)
                && HasIndex(movement, "IX_InventoryMovements_UserId", ["UserId"], unique: false));
        });

        await checkAsync("Inventory rejects negative quantities and Reserved greater than OnHand", () =>
        {
            return Task.FromResult(
                HasCheck(stock, "CK_Inventory_OnHand_NonNegative", "[OnHand] >= 0")
                && HasCheck(stock, "CK_Inventory_Reserved_NonNegative", "[Reserved] >= 0")
                && HasCheck(stock, "CK_Inventory_Reserved_NotExceedOnHand", "[Reserved] <= [OnHand]"));
        });

        await checkAsync("Inventory has filtered unique product-level and variant-level indexes", () =>
        {
            return Task.FromResult(
                HasFilteredUniqueIndex(
                    stock,
                    "IX_Inventory_ProductId_ProductLevel",
                    ["ProductId"],
                    "[VariantId] IS NULL")
                && HasFilteredUniqueIndex(
                    stock,
                    "IX_Inventory_ProductId_VariantId_VariantLevel",
                    ["ProductId", "VariantId"],
                    "[VariantId] IS NOT NULL"));
        });

        await checkAsync("InventoryMovements has a filtered unique (BatchId, InventoryId) index", () =>
        {
            return Task.FromResult(
                HasFilteredUniqueIndex(
                    movement,
                    "IX_InventoryMovements_BatchId_InventoryId",
                    ["BatchId", "InventoryId"],
                    "[BatchId] IS NOT NULL"));
        });

        await checkAsync("relational model has no duplicate unique column tuples after adding inventory", () =>
        {
            var duplicates = model.GetRelationalModel().Tables
                .SelectMany(table =>
                    table.Indexes
                        .Where(index => index.IsUnique)
                        .Select(index => (Table: table.Name, Columns: string.Join(",", index.Columns.Select(column => column.Name))))
                        .Concat(table.UniqueConstraints.Select(constraint =>
                            (Table: table.Name, Columns: string.Join(",", constraint.Columns.Select(column => column.Name))))))
                .GroupBy(entry => (entry.Table, entry.Columns))
                .Where(group => group.Count() > 1)
                .Select(group => $"{group.Key.Table}({group.Key.Columns})")
                .ToArray();

            return Task.FromResult(duplicates.Length == 0);
        });

        await checkAsync("AddInventory migration and snapshot reflect the EF model", () =>
        {
            var migrationsDirectory = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api", "Data", "Migrations"));

            var migrationPath = Directory.GetFiles(migrationsDirectory, "*_AddInventory.cs").SingleOrDefault();
            var snapshotPath = Path.Combine(migrationsDirectory, "KemraDbContextModelSnapshot.cs");
            if (migrationPath is null || !File.Exists(snapshotPath))
            {
                return Task.FromResult(false);
            }

            var migration = File.ReadAllText(migrationPath);
            var snapshot = File.ReadAllText(snapshotPath);

            string[] migrationTokens =
            [
                "name: \"Inventory\"",
                "name: \"InventoryMovements\"",
                "CK_Inventory_OnHand_NonNegative",
                "CK_Inventory_Reserved_NonNegative",
                "CK_Inventory_Reserved_NotExceedOnHand",
                "IX_Inventory_ProductId_ProductLevel",
                "IX_Inventory_ProductId_VariantId_VariantLevel",
                "IX_InventoryMovements_BatchId_InventoryId",
                "principalColumns: new[] { \"ProductId\", \"Id\" }",
                "filter: \"[BatchId] IS NOT NULL\"",
            ];

            string[] snapshotTokens =
            [
                "Kemra.Api.Models.Inventory",
                "Kemra.Api.Models.InventoryMovement",
                "b.ToTable(\"Inventory\"",
                "b.ToTable(\"InventoryMovements\"",
                "CK_Inventory_OnHand_NonNegative",
                "CK_Inventory_Reserved_NonNegative",
                "CK_Inventory_Reserved_NotExceedOnHand",
                "IX_Inventory_ProductId_ProductLevel",
                "IX_Inventory_ProductId_VariantId_VariantLevel",
                "IX_InventoryMovements_BatchId_InventoryId",
                "HasPrincipalKey(\"ProductId\", \"Id\")",
                "HasFilter(\"[BatchId] IS NOT NULL\")",
            ];

            return Task.FromResult(
                migrationTokens.All(token => migration.Contains(token, StringComparison.Ordinal))
                && snapshotTokens.All(token => snapshot.Contains(token, StringComparison.Ordinal))
                && !migration.Contains("OrderId", StringComparison.Ordinal)
                && !migration.Contains("UserId", StringComparison.Ordinal));
        });
    }

    private static bool IsSimpleKey(IEntityType entity, string propertyName) =>
        entity.FindPrimaryKey() is { } key
        && key.Properties.Select(property => property.Name).SequenceEqual([propertyName]);

    private static bool HasCheck(IEntityType entity, string name, string sql) =>
        entity.FindCheckConstraint(name)?.Sql == sql;

    private static bool HasForeignKey(
        IEntityType entity,
        Type principalClrType,
        string[] dependentProperties,
        string[] principalProperties,
        bool required)
    {
        var foreignKey = entity.GetForeignKeys().SingleOrDefault(foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == principalClrType
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(dependentProperties)
            && foreignKey.PrincipalKey.Properties.Select(property => property.Name).SequenceEqual(principalProperties));

        return foreignKey is not null
            && foreignKey.IsRequired == required
            && foreignKey.DeleteBehavior == DeleteBehavior.Restrict;
    }

    private static bool HasFilteredUniqueIndex(
        IEntityType entity,
        string databaseName,
        string[] propertyNames,
        string filter)
    {
        var index = entity.GetIndexes().SingleOrDefault(index =>
            index.GetDatabaseName() == databaseName
            && index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(propertyNames)
            && index.FindAnnotation("Relational:Filter")?.Value as string == filter);

        return index is not null;
    }

    private static bool HasIndex(
        IEntityType entity,
        string databaseName,
        string[] propertyNames,
        bool unique)
    {
        var index = entity.GetIndexes().SingleOrDefault(index =>
            index.GetDatabaseName() == databaseName
            && index.IsUnique == unique
            && index.Properties.Select(property => property.Name).SequenceEqual(propertyNames));

        return index is not null;
    }
}
