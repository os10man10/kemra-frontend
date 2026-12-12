using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kemra.Api.Tests;

/// <summary>
/// Dependency-free checks for the single-row StoreSettings schema slice. They inspect
/// EF Core model metadata and generated migration/snapshot source only; no connection
/// is opened and no migration is applied.
/// </summary>
public static class StoreSettingsModelChecks
{
    private const string SingletonCheckSql = "[Id] = 1";
    private const string ThresholdCheckSql = "[LowStockThreshold] BETWEEN 1 AND 999";

    private static readonly string[] ForbiddenFields =
    [
        "TenantId", "StoreId", "MultiStore", "IsMultiStore",
        "PaymentGateway", "PaymentProvider", "PaymentMethod",
        "ApiKey", "Secret", "Secrets", "EnvironmentSecret",
        "CreatedAt", "UpdatedAt", "Available", "SocialLinks"
    ];

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        var options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;")
            .Options;

        using var context = new KemraDbContext(options);
        var model = context.GetService<IDesignTimeModel>().Model;
        var storeSettings = model.FindEntityType(typeof(StoreSettings))!;

        await checkAsync("StoreSettings uses a fixed int key with ValueGeneratedNever and the singleton CHECK", () =>
        {
            var id = storeSettings.FindProperty(nameof(StoreSettings.Id))!;

            return Task.FromResult(
                IsSimpleKey(storeSettings, "Id")
                && id.ClrType == typeof(int)
                && !id.IsNullable
                && id.ValueGenerated == ValueGenerated.Never
                && new StoreSettings().Id == 1
                && HasCheck(storeSettings, "CK_StoreSettings_Singleton", SingletonCheckSql));
        });

        await checkAsync("StoreSettings uses the documented types, lengths and nullability", () =>
        {
            bool HasProperty(string name, Type type, bool nullable) =>
                storeSettings.FindProperty(name) is { } property
                && property.ClrType == type
                && property.IsNullable == nullable;

            var currency = storeSettings.FindProperty(nameof(StoreSettings.DefaultCurrencyCode))!;

            return Task.FromResult(
                HasProperty("DefaultCurrencyCode", typeof(string), false)
                && currency.GetMaxLength() == 3
                && currency.GetColumnType() == "nchar(3)"
                && HasProperty("LowStockThreshold", typeof(int), false)
                && HasProperty("SupportEmail", typeof(string), false)
                && storeSettings.FindProperty("SupportEmail")!.GetMaxLength() == 256
                && HasProperty("FooterDescription", typeof(string), true)
                && storeSettings.FindProperty("FooterDescription")!.GetMaxLength() == 220
                && HasProperty("InstagramUrl", typeof(string), true)
                && HasProperty("FacebookUrl", typeof(string), true)
                && HasProperty("WhatsAppUrl", typeof(string), true)
                && HasProperty("TikTokUrl", typeof(string), true)
                && new[] { "InstagramUrl", "FacebookUrl", "WhatsAppUrl", "TikTokUrl" }
                    .All(name => storeSettings.FindProperty(name)!.GetMaxLength() == 2048));
        });

        await checkAsync("StoreSettings CLR and database defaults match the documented values", () =>
        {
            var defaults = new StoreSettings();
            var currency = storeSettings.FindProperty(nameof(StoreSettings.DefaultCurrencyCode))!;
            var threshold = storeSettings.FindProperty(nameof(StoreSettings.LowStockThreshold))!;

            return Task.FromResult(
                defaults.DefaultCurrencyCode == "EGP"
                && defaults.LowStockThreshold == 4
                && defaults.SupportEmail == string.Empty
                && defaults.FooterDescription is null
                && defaults.InstagramUrl is null
                && defaults.FacebookUrl is null
                && defaults.WhatsAppUrl is null
                && defaults.TikTokUrl is null
                && Equals(currency.GetDefaultValue(), "EGP")
                && Equals(threshold.GetDefaultValue(), 4));
        });

        await checkAsync("StoreSettings CHECKs cover the singleton and threshold only, with no currency restriction", () =>
        {
            var checks = storeSettings.GetCheckConstraints().ToArray();

            return Task.FromResult(
                HasCheck(storeSettings, "CK_StoreSettings_LowStockThreshold", ThresholdCheckSql)
                && checks.Length == 2
                && checks.All(check =>
                    !check.Sql.Contains("EGP", StringComparison.OrdinalIgnoreCase)
                    && !check.Sql.Contains("Currency", StringComparison.OrdinalIgnoreCase)));
        });

        await checkAsync("StoreSettings has no foreign keys, navigations or indexes besides the primary key", () =>
        {
            bool HasStoreSettingsNavigation(IEntityType entity) =>
                entity.GetNavigations().Any(navigation => navigation.TargetEntityType == storeSettings)
                || entity.GetSkipNavigations().Any(navigation => navigation.TargetEntityType == storeSettings);

            return Task.FromResult(
                !storeSettings.GetForeignKeys().Any()
                && !storeSettings.GetNavigations().Any()
                && !storeSettings.GetSkipNavigations().Any()
                && !model.GetEntityTypes().Any(HasStoreSettingsNavigation)
                && !storeSettings.GetIndexes().Any());
        });

        await checkAsync("StoreSettings stores no payment, secret, multi-store or computed-stock fields", () =>
        {
            var propertyNames = storeSettings.GetProperties()
                .Select(property => property.Name)
                .ToArray();

            return Task.FromResult(ForbiddenFields.All(name => !propertyNames.Contains(name, StringComparer.Ordinal))
                && propertyNames.Contains("RowVersion", StringComparer.Ordinal));
        });

        await checkAsync("AddStoreSettings migration creates and drops only StoreSettings with the expected schema and no data", () =>
        {
            var migrationsDirectory = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api", "Data", "Migrations"));

            var migrationPath = Directory.GetFiles(migrationsDirectory, "*_AddStoreSettings.cs").SingleOrDefault();
            var snapshotPath = Path.Combine(migrationsDirectory, "KemraDbContextModelSnapshot.cs");
            if (migrationPath is null || !File.Exists(snapshotPath))
            {
                return Task.FromResult(false);
            }

            var migration = File.ReadAllText(migrationPath);
            var snapshot = File.ReadAllText(snapshotPath);

            string[] migrationTokens =
            [
                "migrationBuilder.CreateTable(",
                "name: \"StoreSettings\"",
                "Id = table.Column<int>(type: \"int\", nullable: false)",
                "DefaultCurrencyCode = table.Column<string>(type: \"nchar(3)\", fixedLength: true, maxLength: 3, nullable: false, defaultValue: \"EGP\")",
                "LowStockThreshold = table.Column<int>(type: \"int\", nullable: false, defaultValue: 4)",
                "SupportEmail = table.Column<string>(type: \"nvarchar(256)\", maxLength: 256, nullable: false)",
                "FooterDescription = table.Column<string>(type: \"nvarchar(220)\", maxLength: 220, nullable: true)",
                "InstagramUrl = table.Column<string>(type: \"nvarchar(2048)\", maxLength: 2048, nullable: true)",
                "FacebookUrl = table.Column<string>(type: \"nvarchar(2048)\", maxLength: 2048, nullable: true)",
                "WhatsAppUrl = table.Column<string>(type: \"nvarchar(2048)\", maxLength: 2048, nullable: true)",
                "TikTokUrl = table.Column<string>(type: \"nvarchar(2048)\", maxLength: 2048, nullable: true)",
                "table.PrimaryKey(\"PK_StoreSettings\", x => x.Id)",
                $"table.CheckConstraint(\"CK_StoreSettings_Singleton\", \"{SingletonCheckSql}\")",
                $"table.CheckConstraint(\"CK_StoreSettings_LowStockThreshold\", \"{ThresholdCheckSql}\")",
                "migrationBuilder.DropTable("
            ];

            string[] snapshotTokens =
            [
                "Kemra.Api.Models.StoreSettings",
                "b.ToTable(\"StoreSettings\"",
                "b.HasKey(\"Id\")",
                ".HasDefaultValue(\"EGP\")",
                ".HasDefaultValue(4)",
                ".HasMaxLength(256)",
                ".HasMaxLength(220)",
                ".HasMaxLength(2048)",
                "CK_StoreSettings_Singleton",
                "CK_StoreSettings_LowStockThreshold",
                "b.Property<byte[]>(\"RowVersion\")"
            ];

            string[] forbiddenMigrationTokens =
            [
                "migrationBuilder.AddColumn",
                "migrationBuilder.AlterColumn",
                "migrationBuilder.DropColumn",
                "migrationBuilder.Rename",
                "migrationBuilder.CreateIndex",
                "migrationBuilder.InsertData",
                "migrationBuilder.UpdateData",
                "migrationBuilder.DeleteData",
                "onDelete: ReferentialAction.Cascade",
                .. ForbiddenFields
            ];

            var storeSettingsSnapshot = ExtractStoreSettingsModelSource(snapshot);
            var downStart = migration.IndexOf("protected override void Down", StringComparison.Ordinal);
            var downBody = downStart < 0 ? string.Empty : migration[downStart..];

            return Task.FromResult(
                migrationTokens.All(token => migration.Contains(token, StringComparison.Ordinal))
                && snapshotTokens.All(token => storeSettingsSnapshot.Contains(token, StringComparison.Ordinal))
                && CountToken(migration, "migrationBuilder.CreateTable(") == 1
                && CountToken(migration, "migrationBuilder.DropTable(") == 1
                && downBody.Contains("migrationBuilder.DropTable(", StringComparison.Ordinal)
                && downBody.Contains("name: \"StoreSettings\"", StringComparison.Ordinal)
                && !downBody.Contains("migrationBuilder.CreateTable", StringComparison.Ordinal)
                && forbiddenMigrationTokens.All(token => !migration.Contains(token, StringComparison.Ordinal))
                && ForbiddenFields.All(name => !storeSettingsSnapshot.Contains(name, StringComparison.Ordinal)));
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

    private static int CountToken(string source, string token) =>
        source.Split(token, StringSplitOptions.None).Length - 1;

    private static string ExtractStoreSettingsModelSource(string snapshot)
    {
        const string marker = "modelBuilder.Entity(\"Kemra.Api.Models.StoreSettings\", b =>";
        var blocks = new List<string>();
        var searchFrom = 0;
        var start = snapshot.IndexOf(marker, searchFrom, StringComparison.Ordinal);

        while (start >= 0)
        {
            var next = snapshot.IndexOf("modelBuilder.Entity(", start + marker.Length, StringComparison.Ordinal);
            var end = next < 0 ? snapshot.Length : next;
            blocks.Add(snapshot[start..end]);
            searchFrom = end;
            start = snapshot.IndexOf(marker, searchFrom, StringComparison.Ordinal);
        }

        return string.Join(Environment.NewLine, blocks);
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
}
