using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kemra.Api.Tests;

/// <summary>
/// Dependency-free checks for the Orders schema slice. They inspect EF Core model
/// metadata and the generated migration/snapshot source only; no connection is opened.
/// </summary>
public static class OrderModelChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        var options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;")
            .Options;

        using var context = new KemraDbContext(options);
        var model = context.GetService<IDesignTimeModel>().Model;
        var order = model.FindEntityType(typeof(Order))!;
        var snapshot = model.FindEntityType(typeof(OrderCustomerSnapshot))!;
        var item = model.FindEntityType(typeof(OrderItem))!;
        var orderEvent = model.FindEntityType(typeof(OrderEvent))!;
        var movement = model.FindEntityType(typeof(InventoryMovement))!;

        await checkAsync("Orders has int identity key, fixed identifiers and rowversion", () =>
        {
            bool HasProperty(string name, Type type, bool nullable) =>
                order.FindProperty(name) is { } property
                && property.ClrType == type
                && property.IsNullable == nullable;

            var id = order.FindProperty(nameof(Order.Id))!;
            var currency = order.FindProperty(nameof(Order.CurrencyCode))!;
            var requestHash = order.FindProperty(nameof(Order.RequestHash))!;
            var rowVersion = order.FindProperty(nameof(Order.RowVersion))!;

            return Task.FromResult(
                IsSimpleKey(order, "Id")
                && id.ValueGenerated == ValueGenerated.OnAdd
                && HasProperty("OrderNumber", typeof(string), false)
                && order.FindProperty("OrderNumber")!.GetMaxLength() == 32
                && HasProperty("CurrencyCode", typeof(string), false)
                && currency.GetMaxLength() == 3
                && currency.GetColumnType() == "nchar(3)"
                && HasProperty("IdempotencyKey", typeof(string), false)
                && order.FindProperty("IdempotencyKey")!.GetMaxLength() == 128
                && HasProperty("RequestHash", typeof(string), false)
                && requestHash.GetMaxLength() == 64
                && requestHash.GetColumnType() == "nchar(64)"
                && HasProperty("CreatedAt", typeof(DateTimeOffset), false)
                && HasProperty("UpdatedAt", typeof(DateTimeOffset), false)
                && HasProperty("RowVersion", typeof(byte[]), true)
                && rowVersion.IsConcurrencyToken
                && rowVersion.GetColumnType() == "rowversion");
        });

        await checkAsync("Orders stores five decimal(18,2) amounts with non-negative CHECK constraints", () =>
        {
            string[] amounts =
            [
                "Subtotal", "DiscountAmount", "ShippingAmount", "TaxAmount", "TotalAmount"
            ];

            return Task.FromResult(amounts.All(name =>
                order.FindProperty(name) is { } property
                && property.ClrType == typeof(decimal)
                && !property.IsNullable
                && property.GetColumnType() == "decimal(18,2)"
                && HasCheck(order, $"CK_Orders_{name}_NonNegative", $"[{name}] >= 0")));
        });

        await checkAsync("Orders keeps three independent initial status values with CHECK constraints", () =>
        {
            return Task.FromResult(
                order.FindProperty("OrderStatus")!.ClrType == typeof(string)
                && order.FindProperty("PaymentStatus")!.ClrType == typeof(string)
                && order.FindProperty("FulfillmentStatus")!.ClrType == typeof(string)
                && HasCheck(order, "CK_Orders_OrderStatus", "[OrderStatus] IN ('New', 'Confirmed', 'Cancelled')")
                && HasCheck(order, "CK_Orders_PaymentStatus", "[PaymentStatus] IN ('Pending', 'Paid')")
                && HasCheck(
                    order,
                    "CK_Orders_FulfillmentStatus",
                    "[FulfillmentStatus] IN ('Unfulfilled', 'Preparing', 'Shipped', 'Delivered')"));
        });

        await checkAsync("Orders stores DiscountCodeSnapshot plus a nullable DiscountId FK (Restrict) with its index", () =>
        {
            var code = order.FindProperty("DiscountCodeSnapshot");
            var discountId = order.FindProperty("DiscountId");
            var discountFk = order.GetForeignKeys()
                .SingleOrDefault(foreignKey => foreignKey.Properties.Any(property => property.Name == "DiscountId"));

            return Task.FromResult(
                code is not null
                && code.ClrType == typeof(string)
                && code.IsNullable
                && code.GetMaxLength() == 20
                && code.GetColumnType() == "nvarchar(20)"
                && discountId is not null
                && discountId.ClrType == typeof(int?)
                && discountId.IsNullable
                && discountFk is not null
                && discountFk.PrincipalEntityType.ClrType == typeof(Discount)
                && discountFk.DeleteBehavior == DeleteBehavior.Restrict
                && order.GetIndexes().Any(index => index.Properties.Any(property => property.Name == "DiscountId")
                    && !index.IsUnique
                    && index.GetDatabaseName() == "IX_Orders_DiscountId")
                && !order.GetIndexes().Any(index => index.Properties.Any(property => property.Name == "DiscountCodeSnapshot")));
        });

        await checkAsync("Orders has unique OrderNumber and IdempotencyKey indexes", () =>
        {
            return Task.FromResult(
                HasIndex(order, "IX_Orders_OrderNumber", ["OrderNumber"], unique: true)
                && HasIndex(order, "IX_Orders_IdempotencyKey", ["IdempotencyKey"], unique: true));
        });

        await checkAsync("OrderCustomerSnapshot uses OrderId as non-generated PK and required FK", () =>
        {
            bool HasProperty(string name, Type type, bool nullable) =>
                snapshot.FindProperty(name) is { } property
                && property.ClrType == type
                && property.IsNullable == nullable;

            var orderId = snapshot.FindProperty("OrderId")!;
            var foreignKey = snapshot.GetForeignKeys().SingleOrDefault(foreignKey =>
                foreignKey.PrincipalEntityType.ClrType == typeof(Order)
                && foreignKey.Properties.Select(property => property.Name).SequenceEqual(["OrderId"])
                && foreignKey.PrincipalKey.Properties.Select(property => property.Name).SequenceEqual(["Id"]));

            return Task.FromResult(
                IsSimpleKey(snapshot, "OrderId")
                && orderId.ValueGenerated == ValueGenerated.Never
                && foreignKey is { IsRequired: true, IsUnique: true, DeleteBehavior: DeleteBehavior.Restrict }
                && HasProperty("FullName", typeof(string), false)
                && HasProperty("Phone", typeof(string), false)
                && HasProperty("AddressLine1", typeof(string), false)
                && HasProperty("City", typeof(string), false)
                && HasProperty("Country", typeof(string), false)
                && HasProperty("Email", typeof(string), true)
                && HasProperty("AddressLine2", typeof(string), true)
                && HasProperty("Region", typeof(string), true)
                && HasProperty("PostalCode", typeof(string), true)
                && HasProperty("Notes", typeof(string), true));
        });

        await checkAsync("OrderItem keeps independent snapshot columns and positive quantity", () =>
        {
            bool HasProperty(string name, Type type, bool nullable) =>
                item.FindProperty(name) is { } property
                && property.ClrType == type
                && property.IsNullable == nullable;

            string[] amounts =
            [
                "UnitPriceSnapshot", "DiscountAmountSnapshot", "LineTotalSnapshot"
            ];

            return Task.FromResult(
                HasProperty("ProductNameSnapshot", typeof(string), false)
                && HasProperty("OptionsSnapshot", typeof(string), false)
                && HasProperty("BrandSnapshot", typeof(string), true)
                && HasProperty("SkuSnapshot", typeof(string), true)
                && HasProperty("ImageUrlSnapshot", typeof(string), true)
                && HasProperty("ImageAltTextSnapshot", typeof(string), true)
                && HasProperty("Quantity", typeof(int), false)
                && amounts.All(name =>
                    item.FindProperty(name) is { } property
                    && property.ClrType == typeof(decimal)
                    && !property.IsNullable
                    && property.GetColumnType() == "decimal(18,2)")
                && HasCheck(item, "CK_OrderItems_Quantity_Positive", "[Quantity] > 0")
                && HasCheck(item, "CK_OrderItems_UnitPriceSnapshot_NonNegative", "[UnitPriceSnapshot] >= 0")
                && HasCheck(item, "CK_OrderItems_DiscountAmountSnapshot_NonNegative", "[DiscountAmountSnapshot] >= 0")
                && HasCheck(item, "CK_OrderItems_LineTotalSnapshot_NonNegative", "[LineTotalSnapshot] >= 0"));
        });

        await checkAsync("OrderItem FKs restrict deletes and keep Variant on the same product", () =>
        {
            return Task.FromResult(
                HasForeignKey(item, typeof(Order), ["OrderId"], ["Id"], required: true)
                && HasForeignKey(item, typeof(Product), ["ProductId"], ["Id"], required: true)
                && HasForeignKey(
                    item,
                    typeof(Variant),
                    ["ProductId", "VariantId"],
                    ["ProductId", "Id"],
                    required: false)
                && HasIndex(item, "IX_OrderItems_OrderId", ["OrderId"], unique: false)
                && HasIndex(item, "IX_OrderItems_ProductId_VariantId", ["ProductId", "VariantId"], unique: false));
        });

        await checkAsync("OrderEvent stores transition metadata and restricts deletes", () =>
        {
            bool HasProperty(string name, Type type, bool nullable) =>
                orderEvent.FindProperty(name) is { } property
                && property.ClrType == type
                && property.IsNullable == nullable;

            return Task.FromResult(
                HasProperty("EventType", typeof(string), false)
                && HasProperty("PreviousValue", typeof(string), true)
                && HasProperty("NewValue", typeof(string), true)
                && HasProperty("Reason", typeof(string), true)
                && HasProperty("Note", typeof(string), true)
                && HasProperty("OccurredAt", typeof(DateTimeOffset), false)
                && HasForeignKey(orderEvent, typeof(Order), ["OrderId"], ["Id"], required: true)
                && HasIndex(orderEvent, "IX_OrderEvents_OrderId", ["OrderId"], unique: false));
        });

        await checkAsync("InventoryMovements references Orders and admin users after the Identity slice", () =>
        {
            return Task.FromResult(
                movement.FindProperty("OrderId")?.ClrType == typeof(int?)
                && movement.FindProperty("OrderId")!.IsNullable
                && movement.FindProperty("UserId")?.ClrType == typeof(int?)
                && movement.FindProperty("UserId")!.IsNullable
                && HasForeignKey(movement, typeof(Order), ["OrderId"], ["Id"], required: false)
                && HasForeignKey(movement, typeof(ApplicationUser), ["UserId"], ["Id"], required: false));
        });

        await checkAsync("relational model has no duplicate unique column tuples after adding orders", () =>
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

        await checkAsync("AddOrders migration and snapshot contain expected Orders schema elements", () =>
        {
            var migrationsDirectory = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api", "Data", "Migrations"));

            var migrationPath = Directory.GetFiles(migrationsDirectory, "*_AddOrders.cs").SingleOrDefault();
            var snapshotPath = Path.Combine(migrationsDirectory, "KemraDbContextModelSnapshot.cs");
            if (migrationPath is null || !File.Exists(snapshotPath))
            {
                return Task.FromResult(false);
            }

            var migration = File.ReadAllText(migrationPath);
            var snapshot = File.ReadAllText(snapshotPath);

            string[] migrationTokens =
            [
                "name: \"Orders\"",
                "name: \"OrderCustomerSnapshots\"",
                "name: \"OrderItems\"",
                "name: \"OrderEvents\"",
                "CK_Orders_OrderStatus",
                "CK_Orders_PaymentStatus",
                "CK_Orders_FulfillmentStatus",
                "CK_Orders_Subtotal_NonNegative",
                "CK_Orders_DiscountAmount_NonNegative",
                "CK_Orders_ShippingAmount_NonNegative",
                "CK_Orders_TaxAmount_NonNegative",
                "CK_Orders_TotalAmount_NonNegative",
                "CK_OrderItems_Quantity_Positive",
                "CK_OrderItems_UnitPriceSnapshot_NonNegative",
                "CK_OrderItems_DiscountAmountSnapshot_NonNegative",
                "CK_OrderItems_LineTotalSnapshot_NonNegative",
                "IX_Orders_OrderNumber",
                "IX_Orders_IdempotencyKey",
                "IX_OrderItems_OrderId",
                "IX_OrderItems_ProductId_VariantId",
                "IX_OrderEvents_OrderId",
                "principalColumns: new[] { \"ProductId\", \"Id\" }",
                "onDelete: ReferentialAction.Restrict",
                "type: \"decimal(18,2)\"",
                "type: \"nchar(64)\"",
                "type: \"rowversion\"",
            ];

            string[] snapshotTokens =
            [
                "Kemra.Api.Models.Order",
                "Kemra.Api.Models.OrderCustomerSnapshot",
                "Kemra.Api.Models.OrderItem",
                "Kemra.Api.Models.OrderEvent",
                "b.ToTable(\"Orders\"",
                "b.ToTable(\"OrderCustomerSnapshots\"",
                "b.ToTable(\"OrderItems\"",
                "b.ToTable(\"OrderEvents\"",
                "b.HasKey(\"OrderId\")",
                "CK_Orders_OrderStatus",
                "CK_Orders_PaymentStatus",
                "CK_Orders_FulfillmentStatus",
                "CK_OrderItems_Quantity_Positive",
                "IX_Orders_OrderNumber",
                "IX_Orders_IdempotencyKey",
                "IX_OrderItems_OrderId",
                // EF emits the default name for the composite index in the snapshot.
                "b.HasIndex(\"ProductId\", \"VariantId\")",
                "IX_OrderEvents_OrderId",
                "HasPrincipalKey(\"ProductId\", \"Id\")",
                "HasColumnType(\"decimal(18,2)\")",
                "HasColumnType(\"nchar(64)\")",
                "HasColumnType(\"rowversion\")",
            ];

            return Task.FromResult(
                migrationTokens.All(token => migration.Contains(token, StringComparison.Ordinal))
                && snapshotTokens.All(token => snapshot.Contains(token, StringComparison.Ordinal))
                && !migration.Contains("table: \"InventoryMovements\"", StringComparison.Ordinal));
        });

        await checkAsync("Latest migration target model matches the EF Core model snapshot", () =>
        {
            var migrationsDirectory = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api", "Data", "Migrations"));

            var designerPath = Directory.GetFiles(migrationsDirectory, "*.Designer.cs")
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .LastOrDefault();
            var snapshotPath = Path.Combine(migrationsDirectory, "KemraDbContextModelSnapshot.cs");
            if (designerPath is null || !File.Exists(snapshotPath))
            {
                return Task.FromResult(false);
            }

            var designerBody = ExtractModelBody(File.ReadAllText(designerPath));
            var snapshotBody = ExtractModelBody(File.ReadAllText(snapshotPath));

            return Task.FromResult(
                designerBody is not null
                && snapshotBody is not null
                && designerBody == snapshotBody);
        });
    }

    private static string? ExtractModelBody(string source)
    {
        const string marker = "modelBuilder.Entity(\"Kemra.Api.Models.";
        var start = source.IndexOf(marker, StringComparison.Ordinal);
        var end = source.LastIndexOf("});", StringComparison.Ordinal);
        if (start < 0 || end < start)
        {
            return null;
        }

        return new string(source
            .Substring(start, end - start + 3)
            .Where(character => !char.IsWhiteSpace(character))
            .ToArray());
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
