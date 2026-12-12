using System.Text.Json;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kemra.Api.Tests;

/// <summary>
/// Dependency-free checks for the Discounts schema slice. They inspect EF Core model
/// metadata and generated migration/snapshot source only; no connection is opened and
/// no migration is applied.
/// </summary>
public static class DiscountModelChecks
{
    private const string CodeLengthSql = "LEN([Code]) BETWEEN 3 AND 20";
    private const string TypeSql = "[DiscountType] IN ('percentage', 'fixed')";
    private const string ValuePositiveSql = "[Value] > 0";
    private const string PercentageMaxSql = "[DiscountType] <> 'percentage' OR [Value] <= 100";
    private const string MinimumSubtotalSql = "[MinimumSubtotal] >= 0";
    private const string DateOrderSql = "[EndsAt] IS NULL OR [StartsAt] IS NULL OR [EndsAt] >= [StartsAt]";
    private const string UsageCountSql = "[UsageCount] >= 0";
    private const string MaxUsageCountSql = "[MaxUsageCount] IS NULL OR [MaxUsageCount] >= 1";

    private static readonly string[] ForbiddenFields =
    [
        "ProductId", "CollectionId", "CategoryId", "AudienceId", "CustomerId",
        "UsageLimit", "MaxUses", "MaxRedemptions", "PerCustomerLimit",
        "FreeShipping", "BuyXGetY", "Automatic", "StartTime", "EndTime",
        "TimeZoneId", "StartsAtUtc", "EndsAtUtc", "CurrencyCode",
        "CreatedAt", "UpdatedAt", "PaymentGateway", "PaymentProvider",
        "ApiKey", "Secret", "Secrets"
    ];

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        var options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;")
            .Options;

        using var context = new KemraDbContext(options);
        var model = context.GetService<IDesignTimeModel>().Model;
        var discount = model.FindEntityType(typeof(Discount))!;
        var order = model.FindEntityType(typeof(Order))!;

        await checkAsync("Discounts has an int identity key, one unique code index and no relationships", () =>
        {
            var id = discount.FindProperty(nameof(Discount.Id))!;

            return Task.FromResult(
                IsSimpleKey(discount, "Id")
                && id.ClrType == typeof(int)
                && id.ValueGenerated == ValueGenerated.OnAdd
                && HasIndex(discount, "IX_Discounts_Code", ["Code"], unique: true)
                && discount.GetIndexes().Count() == 1
                && !discount.GetForeignKeys().Any()
                && !discount.GetNavigations().Any()
                && !discount.GetSkipNavigations().Any()
                && model.GetEntityTypes().SelectMany(entity => entity.GetNavigations())
                    .Count(navigation => navigation.TargetEntityType == discount) == 1
                && order.GetNavigations().Any(navigation => navigation.Name == "Discount" && navigation.TargetEntityType == discount));
        });

        await checkAsync("Discounts uses the documented types, lengths and nullability", () =>
        {
            bool HasProperty(string name, Type type, bool nullable) =>
                discount.FindProperty(name) is { } property
                && property.ClrType == type
                && property.IsNullable == nullable;

            return Task.FromResult(
                HasProperty("Code", typeof(string), false)
                && discount.FindProperty("Code")!.GetMaxLength() == 20
                && discount.FindProperty("Code")!.GetColumnType() == "nvarchar(20)"
                && HasProperty("DiscountType", typeof(string), false)
                && discount.FindProperty("DiscountType")!.GetMaxLength() == 16
                && discount.FindProperty("DiscountType")!.GetColumnType() == "nvarchar(16)"
                && HasProperty("Value", typeof(decimal), false)
                && discount.FindProperty("Value")!.GetColumnType() == "decimal(18,2)"
                && HasProperty("MinimumSubtotal", typeof(decimal), false)
                && discount.FindProperty("MinimumSubtotal")!.GetColumnType() == "decimal(18,2)"
                && HasProperty("StartsAt", typeof(DateOnly?), true)
                && discount.FindProperty("StartsAt")!.GetColumnType() == "date"
                && HasProperty("EndsAt", typeof(DateOnly?), true)
                && discount.FindProperty("EndsAt")!.GetColumnType() == "date"
                && HasProperty("IsActive", typeof(bool), false)
                && HasProperty("UsageCount", typeof(int), false)
                && HasProperty("MaxUsageCount", typeof(int?), true));
        });

        await checkAsync("Discounts defaults are IsActive true, MinimumSubtotal zero and open dates", () =>
        {
            var defaults = new Discount();
            var minimum = discount.FindProperty(nameof(Discount.MinimumSubtotal))!;
            var active = discount.FindProperty(nameof(Discount.IsActive))!;
            var usage = discount.FindProperty(nameof(Discount.UsageCount))!;

            return Task.FromResult(
                defaults.IsActive
                && defaults.MinimumSubtotal == 0m
                && defaults.Code == string.Empty
                && defaults.DiscountType == string.Empty
                && defaults.Value == 0m
                && defaults.StartsAt is null
                && defaults.EndsAt is null
                && Equals(minimum.GetDefaultValue(), 0m)
                && Equals(active.GetDefaultValue(), true)
                && defaults.UsageCount == 0
                && defaults.MaxUsageCount is null
                && Equals(usage.GetDefaultValue(), 0));
        });

        await checkAsync("CK_Discounts_Code_Length restricts the normalized code to 3-20 characters", () =>
            Task.FromResult(HasCheck(discount, "CK_Discounts_Code_Length", CodeLengthSql)));

        await checkAsync("CK_Discounts_Type allows only percentage and fixed discounts", () =>
            Task.FromResult(HasCheck(discount, "CK_Discounts_Type", TypeSql)));

        await checkAsync("CK_Discounts_Value_Positive requires a value greater than zero", () =>
            Task.FromResult(HasCheck(discount, "CK_Discounts_Value_Positive", ValuePositiveSql)));

        await checkAsync("CK_Discounts_Percentage_Max caps percentages at 100", () =>
            Task.FromResult(HasCheck(discount, "CK_Discounts_Percentage_Max", PercentageMaxSql)));

        await checkAsync("CK_Discounts_MinimumSubtotal_NonNegative forbids a negative minimum", () =>
            Task.FromResult(HasCheck(discount, "CK_Discounts_MinimumSubtotal_NonNegative", MinimumSubtotalSql)));

        await checkAsync("CK_Discounts_Date_Order keeps an inclusive end date on or after the start date", () =>
            Task.FromResult(HasCheck(discount, "CK_Discounts_Date_Order", DateOrderSql)));

        await checkAsync("CK_Discounts_UsageCount_NonNegative forbids a negative counter", () =>
            Task.FromResult(HasCheck(discount, "CK_Discounts_UsageCount_NonNegative", UsageCountSql)));

        await checkAsync("CK_Discounts_MaxUsageCount_Positive requires null or at least one", () =>
            Task.FromResult(HasCheck(discount, "CK_Discounts_MaxUsageCount_Positive", MaxUsageCountSql)));

        await checkAsync("Discounts has exactly the eight documented CHECK constraints", () =>
        {
            var checks = discount.GetCheckConstraints().ToArray();
            string[] expected =
            [
                "CK_Discounts_Code_Length", "CK_Discounts_Type", "CK_Discounts_Value_Positive",
                "CK_Discounts_Percentage_Max", "CK_Discounts_MinimumSubtotal_NonNegative",
                "CK_Discounts_Date_Order", "CK_Discounts_UsageCount_NonNegative",
                "CK_Discounts_MaxUsageCount_Positive"
            ];

            return Task.FromResult(
                checks.Length == 8
                && expected.All(name => HasCheck(discount, name, CheckSql(name))));
        });

        await checkAsync("Discounts stores no scope, usage-limit, advanced-type, currency or secret field", () =>
        {
            var propertyNames = discount.GetProperties()
                .Select(property => property.Name)
                .ToArray();

            return Task.FromResult(ForbiddenFields.All(name => !propertyNames.Contains(name, StringComparer.Ordinal))
                && propertyNames.Contains("RowVersion", StringComparer.Ordinal));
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

        await checkAsync("AddDiscounts migration adds only Discounts and the Orders snapshot column, with Down in reverse order", () =>
        {
            var migrationsDirectory = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api", "Data", "Migrations"));

            var migrationPath = Directory.GetFiles(migrationsDirectory, "*_AddDiscounts.cs").SingleOrDefault();
            var snapshotPath = Path.Combine(migrationsDirectory, "KemraDbContextModelSnapshot.cs");
            if (migrationPath is null || !File.Exists(snapshotPath))
            {
                return Task.FromResult(false);
            }

            var migration = File.ReadAllText(migrationPath);
            var snapshot = File.ReadAllText(snapshotPath);

            string[] migrationTokens =
            [
                "migrationBuilder.AddColumn<string>(",
                "name: \"DiscountCodeSnapshot\"",
                "table: \"Orders\"",
                "type: \"nvarchar(20)\"",
                "maxLength: 20",
                "nullable: true",
                "migrationBuilder.CreateTable(",
                "name: \"Discounts\"",
                "Id = table.Column<int>(type: \"int\", nullable: false)",
                "Code = table.Column<string>(type: \"nvarchar(20)\", maxLength: 20, nullable: false)",
                "DiscountType = table.Column<string>(type: \"nvarchar(16)\", maxLength: 16, nullable: false)",
                "Value = table.Column<decimal>(type: \"decimal(18,2)\", nullable: false)",
                "MinimumSubtotal = table.Column<decimal>(type: \"decimal(18,2)\", nullable: false, defaultValue: 0m)",
                "StartsAt = table.Column<DateOnly>(type: \"date\", nullable: true)",
                "EndsAt = table.Column<DateOnly>(type: \"date\", nullable: true)",
                "IsActive = table.Column<bool>(type: \"bit\", nullable: false, defaultValue: true)",
                "table.PrimaryKey(\"PK_Discounts\", x => x.Id)",
                $"table.CheckConstraint(\"CK_Discounts_Code_Length\", \"{CodeLengthSql}\")",
                $"table.CheckConstraint(\"CK_Discounts_Type\", \"{TypeSql}\")",
                $"table.CheckConstraint(\"CK_Discounts_Value_Positive\", \"{ValuePositiveSql}\")",
                $"table.CheckConstraint(\"CK_Discounts_Percentage_Max\", \"{PercentageMaxSql}\")",
                $"table.CheckConstraint(\"CK_Discounts_MinimumSubtotal_NonNegative\", \"{MinimumSubtotalSql}\")",
                $"table.CheckConstraint(\"CK_Discounts_Date_Order\", \"{DateOrderSql}\")",
                "migrationBuilder.CreateIndex(",
                "name: \"IX_Discounts_Code\"",
                "column: \"Code\"",
                "unique: true"
            ];

            string[] snapshotTokens =
            [
                "Kemra.Api.Models.Discount",
                "b.ToTable(\"Discounts\"",
                "b.HasKey(\"Id\")",
                "SqlServerPropertyBuilderExtensions.UseIdentityColumn",
                "b.Property<string>(\"DiscountCodeSnapshot\")",
                "b.Property<DateOnly?>(\"StartsAt\")",
                "b.Property<DateOnly?>(\"EndsAt\")",
                ".HasColumnType(\"date\")",
                ".HasDefaultValue(true)",
                ".HasDefaultValue(0m)",
                ".HasMaxLength(20)",
                ".HasMaxLength(16)",
                "b.HasIndex(\"Code\")",
                ".IsUnique()",
                "HasDatabaseName(\"IX_Discounts_Code\")",
                "CK_Discounts_Code_Length", "CK_Discounts_Type", "CK_Discounts_Value_Positive",
                "CK_Discounts_Percentage_Max", "CK_Discounts_MinimumSubtotal_NonNegative",
                "CK_Discounts_Date_Order",
                "b.Property<byte[]>(\"RowVersion\")"
            ];

            string[] forbiddenMigrationTokens =
            [
                "migrationBuilder.AlterColumn",
                "migrationBuilder.Rename",
                "migrationBuilder.InsertData",
                "migrationBuilder.UpdateData",
                "migrationBuilder.DeleteData",
                "onDelete: ReferentialAction.Cascade",
                .. ForbiddenFields
            ];

            var discountSnapshot = ExtractEntityModelSource(snapshot, "Kemra.Api.Models.Discount");
            var ordersSnapshot = ExtractEntityModelSource(snapshot, "Kemra.Api.Models.Order");
            var downStart = migration.IndexOf("protected override void Down", StringComparison.Ordinal);
            var downBody = downStart < 0 ? string.Empty : migration[downStart..];
            var dropColumnAt = downBody.IndexOf("migrationBuilder.DropColumn(", StringComparison.Ordinal);
            var dropTableAt = downBody.IndexOf("migrationBuilder.DropTable(", StringComparison.Ordinal);

            return Task.FromResult(
                migrationTokens.All(token => migration.Contains(token, StringComparison.Ordinal))
                && snapshotTokens.All(token =>
                    discountSnapshot.Contains(token, StringComparison.Ordinal)
                    || ordersSnapshot.Contains(token, StringComparison.Ordinal))
                && discountSnapshot.Contains("Kemra.Api.Models.Discount", StringComparison.Ordinal)
                && ordersSnapshot.Contains("b.Property<string>(\"DiscountCodeSnapshot\")", StringComparison.Ordinal)
                && ordersSnapshot.Contains(".HasMaxLength(20)", StringComparison.Ordinal)
                && !ordersSnapshot.Contains("HasOne(\"Kemra.Api.Models.Discount\"", StringComparison.Ordinal)
                && !ordersSnapshot.Contains("HasForeignKey(\"DiscountCodeSnapshot\"", StringComparison.Ordinal)
                && CountToken(migration, "migrationBuilder.AddColumn") == 1
                && CountToken(migration, "migrationBuilder.CreateTable(") == 1
                && CountToken(migration, "migrationBuilder.CreateIndex(") == 1
                && CountToken(migration, "migrationBuilder.DropColumn(") == 1
                && CountToken(migration, "migrationBuilder.DropTable(") == 1
                && dropColumnAt >= 0
                && dropTableAt > dropColumnAt
                && downBody.Contains("name: \"DiscountCodeSnapshot\"", StringComparison.Ordinal)
                && downBody.Contains("table: \"Orders\"", StringComparison.Ordinal)
                && downBody.Contains("name: \"Discounts\"", StringComparison.Ordinal)
                && forbiddenMigrationTokens.All(token => !migration.Contains(token, StringComparison.Ordinal))
                && ForbiddenFields.All(name => !discountSnapshot.Contains(name, StringComparison.Ordinal)));
        });

        await checkAsync("Discount usage-limit validation accepts null and positive caps and rejects zero or negative", () =>
        {
            AdminSaveDiscountRequest RequestWithMax(int? max) =>
                new("SAVE10", "percentage", 10m, 0m, null, null, true,
                    max is null ? Optional<int?>.PresentNull : Optional<int?>.Present(max));

            return Task.FromResult(
                AdminCatalogEndpoints.TryValidateDiscount(RequestWithMax(null), out _, out _, out _)
                && AdminCatalogEndpoints.TryValidateDiscount(RequestWithMax(1), out _, out _, out _)
                && AdminCatalogEndpoints.TryValidateDiscount(RequestWithMax(int.MaxValue), out _, out _, out _)
                && !AdminCatalogEndpoints.TryValidateDiscount(RequestWithMax(0), out _, out _, out var zeroErrors)
                && zeroErrors.ContainsKey("maxUsageCount")
                && !AdminCatalogEndpoints.TryValidateDiscount(RequestWithMax(-3), out _, out _, out _));
        });

        await checkAsync("Discount write DTO cannot set UsageCount while read DTO exposes usage fields", () =>
            Task.FromResult(
                typeof(AdminSaveDiscountRequest).GetProperty("UsageCount") is null
                && typeof(AdminSaveDiscountRequest).GetProperty("MaxUsageCount") is not null
                && typeof(AdminDiscountDto).GetProperty("UsageCount") is not null
                && typeof(AdminDiscountDto).GetProperty("MaxUsageCount") is not null));

        await checkAsync("Discount MaxUsageCount binding distinguishes omitted, explicit null and value, and ignores UsageCount", () =>
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            options.Converters.Add(new OptionalJsonConverterFactory());
            AdminSaveDiscountRequest Deserialize(string json) =>
                JsonSerializer.Deserialize<AdminSaveDiscountRequest>(json, options)!;

            var omitted = Deserialize("""{"code":"SAVE10","discountType":"percentage","value":10,"minimumSubtotal":0,"isActive":true}""");
            var explicitNull = Deserialize("""{"code":"SAVE10","discountType":"percentage","value":10,"minimumSubtotal":0,"isActive":true,"maxUsageCount":null}""");
            var positive = Deserialize("""{"code":"SAVE10","discountType":"percentage","value":10,"minimumSubtotal":0,"isActive":true,"maxUsageCount":5,"usageCount":999}""");
            var zero = Deserialize("""{"code":"SAVE10","discountType":"percentage","value":10,"minimumSubtotal":0,"isActive":true,"maxUsageCount":0}""");
            var endpointsPath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "Kemra.Api", "Endpoints", "AdminCatalogEndpoints.cs"));
            var source = File.ReadAllText(endpointsPath);

            return Task.FromResult(
                !omitted.MaxUsageCount.IsPresent
                && explicitNull.MaxUsageCount.IsPresent
                && explicitNull.MaxUsageCount.IsNull
                && positive.MaxUsageCount.IsPresent
                && !positive.MaxUsageCount.IsNull
                && positive.MaxUsageCount.Value == 5
                && AdminCatalogEndpoints.TryValidateDiscount(omitted, out _, out _, out _)
                && AdminCatalogEndpoints.TryValidateDiscount(explicitNull, out _, out _, out _)
                && AdminCatalogEndpoints.TryValidateDiscount(positive, out _, out _, out _)
                && !AdminCatalogEndpoints.TryValidateDiscount(zero, out _, out _, out var zeroErrors)
                && zeroErrors.ContainsKey("maxUsageCount")
                && source.Contains("if (request.MaxUsageCount.IsPresent)", StringComparison.Ordinal));
        });

        await checkAsync("Latest migration target model matches the EF Core model snapshot", () =>
        {
            var migrationsDirectory = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api", "Data", "Migrations"));

            // The AddDiscounts migration must still exist (its content is checked separately),
            // but the invariant is: the LATEST migration's target model equals the snapshot.
            // Requiring AddDiscounts to be the latest migration is a stale assumption that
            // breaks every time a later migration is added; do not reintroduce it.
            var addDiscountsPath = Directory.GetFiles(migrationsDirectory, "*_AddDiscounts.Designer.cs").SingleOrDefault();
            var latestDesignerPath = Directory.GetFiles(migrationsDirectory, "*.Designer.cs")
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .LastOrDefault();
            var snapshotPath = Path.Combine(migrationsDirectory, "KemraDbContextModelSnapshot.cs");
            if (addDiscountsPath is null || latestDesignerPath is null || !File.Exists(snapshotPath))
            {
                return Task.FromResult(false);
            }

            var latestDesignerBody = ExtractModelBody(File.ReadAllText(latestDesignerPath));
            var snapshotBody = ExtractModelBody(File.ReadAllText(snapshotPath));

            return Task.FromResult(
                latestDesignerBody is not null
                && snapshotBody is not null
                && latestDesignerBody == snapshotBody);
        });
    }

    private static string CheckSql(string name) => name switch
    {
        "CK_Discounts_Code_Length" => CodeLengthSql,
        "CK_Discounts_Type" => TypeSql,
        "CK_Discounts_Value_Positive" => ValuePositiveSql,
        "CK_Discounts_Percentage_Max" => PercentageMaxSql,
        "CK_Discounts_MinimumSubtotal_NonNegative" => MinimumSubtotalSql,
        "CK_Discounts_Date_Order" => DateOrderSql,
        "CK_Discounts_UsageCount_NonNegative" => UsageCountSql,
        "CK_Discounts_MaxUsageCount_Positive" => MaxUsageCountSql,
        _ => string.Empty
    };

    private static int CountToken(string source, string token) =>
        source.Split(token, StringSplitOptions.None).Length - 1;

    private static string ExtractEntityModelSource(string snapshot, string entityName)
    {
        var marker = $"modelBuilder.Entity(\"{entityName}\", b =>";
        var start = snapshot.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return string.Empty;
        }

        var next = snapshot.IndexOf("modelBuilder.Entity(", start + marker.Length, StringComparison.Ordinal);
        return next < 0 ? snapshot[start..] : snapshot[start..next];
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
