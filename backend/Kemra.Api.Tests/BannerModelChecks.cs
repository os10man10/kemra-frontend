using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kemra.Api.Tests;

/// <summary>
/// Dependency-free checks for the Banners schema slice. They inspect EF Core model
/// metadata and generated migration/snapshot source only; no connection is opened.
/// </summary>
public static class BannerModelChecks
{
    private const string PositionCheckSql = "[Position] >= 0";
    private const string DestinationNotBothCheckSql =
        "[CategoryId] IS NULL OR [CollectionId] IS NULL";
    private const string PosterCheckSql =
        "[PosterMediaAssetId] IS NULL OR [PosterMediaAssetId] <> [MediaAssetId]";
    private const string AlignmentCheckSql =
        "[ContentAlignment] IN ('left', 'center', 'right')";
    private const string OverlayCheckSql = "[OverlayOpacity] BETWEEN 0 AND 100";
    private const string ScheduleCheckSql =
        "[EndsAt] IS NULL OR [StartsAt] IS NULL OR [EndsAt] >= [StartsAt]";

    private static readonly string[] ForbiddenFields =
    [
        "TargetType", "TargetId", "PublishedAt",
        "IsPublished", "Placement"
    ];

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        var options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;")
            .Options;

        using var context = new KemraDbContext(options);
        var model = context.GetService<IDesignTimeModel>().Model;
        var banner = model.FindEntityType(typeof(Banner))!;
        var mediaAsset = model.FindEntityType(typeof(MediaAsset))!;
        var category = model.FindEntityType(typeof(Category))!;
        var collection = model.FindEntityType(typeof(Collection))!;

        await checkAsync("Banner uses an int identity key and the documented field types and lengths", () =>
        {
            bool HasProperty(string name, Type type, bool nullable) =>
                banner.FindProperty(name) is { } property
                && property.ClrType == type
                && property.IsNullable == nullable;

            var id = banner.FindProperty(nameof(Banner.Id))!;

            return Task.FromResult(
                IsSimpleKey(banner, "Id")
                && id.ValueGenerated == ValueGenerated.OnAdd
                && HasProperty("Id", typeof(int), false)
                && HasProperty("Title", typeof(string), true)
                && banner.FindProperty("Title")!.GetMaxLength() == 256
                && HasProperty("Subtitle", typeof(string), true)
                && banner.FindProperty("Subtitle")!.GetMaxLength() == 1000
                && HasProperty("Eyebrow", typeof(string), true)
                && banner.FindProperty("Eyebrow")!.GetMaxLength() == 60
                && HasProperty("CtaLabel", typeof(string), true)
                && banner.FindProperty("CtaLabel")!.GetMaxLength() == 64
                && HasProperty("CtaLink", typeof(string), true)
                && banner.FindProperty("CtaLink")!.GetMaxLength() == 256
                && HasProperty("AltText", typeof(string), true)
                && banner.FindProperty("AltText")!.GetMaxLength() == 160
                && HasProperty("MediaAssetId", typeof(int), false)
                && HasProperty("PosterMediaAssetId", typeof(int?), true)
                && HasProperty("CategoryId", typeof(int?), true)
                && HasProperty("CollectionId", typeof(int?), true)
                && HasProperty("Position", typeof(int), false)
                && HasProperty("IsVisible", typeof(bool), false)
                && HasProperty("ShowEyebrow", typeof(bool), false)
                && HasProperty("ShowTitle", typeof(bool), false)
                && HasProperty("ShowDescription", typeof(bool), false)
                && HasProperty("ShowButton", typeof(bool), false)
                && HasProperty("ContentAlignment", typeof(string), false)
                && banner.FindProperty("ContentAlignment")!.GetMaxLength() == 16
                && HasProperty("OverlayOpacity", typeof(int), false)
                && HasProperty("StartsAt", typeof(DateTimeOffset?), true)
                && HasProperty("EndsAt", typeof(DateTimeOffset?), true)
                && HasProperty("RowVersion", typeof(byte[]), true)
                && HasProperty("CreatedAt", typeof(DateTimeOffset), false)
                && HasProperty("UpdatedAt", typeof(DateTimeOffset), false));
        });

        await checkAsync("Banner stores no file bytes (RowVersion excepted) or undocumented target or placement fields", () =>
        {
            var propertyNames = banner.GetProperties()
                .Select(property => property.Name)
                .ToArray();

            return Task.FromResult(
                banner.GetProperties()
                    .Where(property => property.ClrType == typeof(byte[]))
                    .All(property => property.Name == nameof(Banner.RowVersion))
                && ForbiddenFields.All(name => !propertyNames.Contains(name, StringComparer.Ordinal)));
        });

        await checkAsync("Banner IsVisible defaults to false and presentation defaults match the schema", () =>
        {
            return Task.FromResult(
                Equals(banner.FindProperty(nameof(Banner.IsVisible))!.GetDefaultValue(), false)
                && Equals(banner.FindProperty(nameof(Banner.ShowEyebrow))!.GetDefaultValue(), true)
                && Equals(banner.FindProperty(nameof(Banner.ShowTitle))!.GetDefaultValue(), true)
                && Equals(banner.FindProperty(nameof(Banner.ShowDescription))!.GetDefaultValue(), true)
                && Equals(banner.FindProperty(nameof(Banner.ShowButton))!.GetDefaultValue(), true)
                && Equals(banner.FindProperty(nameof(Banner.ContentAlignment))!.GetDefaultValue(), "left")
                && Equals(banner.FindProperty(nameof(Banner.OverlayOpacity))!.GetDefaultValue(), 48));
        });

        await checkAsync("Banner RowVersion is a generated-on-add-or-update concurrency token and timestamps default in SQL", () =>
        {
            var rowVersion = banner.FindProperty(nameof(Banner.RowVersion))!;
            var createdAt = banner.FindProperty(nameof(Banner.CreatedAt))!;
            var updatedAt = banner.FindProperty(nameof(Banner.UpdatedAt))!;

            return Task.FromResult(
                rowVersion.IsConcurrencyToken
                && rowVersion.ValueGenerated == ValueGenerated.OnAddOrUpdate
                && rowVersion.GetColumnType() == "rowversion"
                && createdAt.GetDefaultValueSql() == "SYSUTCDATETIME()"
                && updatedAt.GetDefaultValueSql() == "SYSUTCDATETIME()");
        });

        await checkAsync("Banners CHECKs enforce non-negative Position and forbid setting both destinations", () =>
        {
            return Task.FromResult(
                HasCheck(banner, "CK_Banners_Position", PositionCheckSql)
                && HasCheck(banner, "CK_Banners_Destination_NotBoth", DestinationNotBothCheckSql)
                && banner.FindCheckConstraint("CK_Banners_Destination_ExactlyOne") is null);
        });

        await checkAsync("Banners CHECK forbids a poster equal to the primary media", () =>
        {
            return Task.FromResult(HasCheck(banner, "CK_Banners_Poster_NotPrimary", PosterCheckSql));
        });

        await checkAsync("Banners CHECKs bound ContentAlignment values and OverlayOpacity range", () =>
        {
            return Task.FromResult(
                HasCheck(banner, "CK_Banners_ContentAlignment", AlignmentCheckSql)
                && HasCheck(banner, "CK_Banners_OverlayOpacity", OverlayCheckSql));
        });

        await checkAsync("Banners CHECK forbids EndsAt earlier than StartsAt", () =>
        {
            return Task.FromResult(HasCheck(banner, "CK_Banners_Schedule_Window", ScheduleCheckSql));
        });

        await checkAsync("Banner media FKs restrict deletes and only the poster FK is optional", () =>
        {
            var mediaForeignKeys = banner.GetForeignKeys()
                .Where(foreignKey => foreignKey.PrincipalEntityType == mediaAsset)
                .ToArray();

            return Task.FromResult(
                mediaForeignKeys.Length == 2
                && HasForeignKey(banner, typeof(MediaAsset), ["MediaAssetId"], ["Id"], required: true)
                && HasForeignKey(banner, typeof(MediaAsset), ["PosterMediaAssetId"], ["Id"], required: false));
        });

        await checkAsync("Banner destination FKs restrict deletes and reference only Category or Collection", () =>
        {
            var destinationForeignKeys = banner.GetForeignKeys()
                .Where(foreignKey => foreignKey.PrincipalEntityType == category
                    || foreignKey.PrincipalEntityType == collection)
                .ToArray();

            return Task.FromResult(
                destinationForeignKeys.Length == 2
                && HasForeignKey(banner, typeof(Category), ["CategoryId"], ["Id"], required: false)
                && HasForeignKey(banner, typeof(Collection), ["CollectionId"], ["Id"], required: false));
        });

        await checkAsync("Banners has exactly six non-unique indexes besides the primary key", () =>
        {
            var indexes = banner.GetIndexes().ToArray();

            return Task.FromResult(
                indexes.Length == 6
                && indexes.All(index => !index.IsUnique)
                && HasIndex(banner, "IX_Banners_MediaAssetId", ["MediaAssetId"], unique: false)
                && HasIndex(banner, "IX_Banners_PosterMediaAssetId", ["PosterMediaAssetId"], unique: false)
                && HasIndex(banner, "IX_Banners_CategoryId", ["CategoryId"], unique: false)
                && HasIndex(banner, "IX_Banners_CollectionId", ["CollectionId"], unique: false)
                && HasIndex(
                    banner,
                    "IX_Banners_IsVisible_Position",
                    ["IsVisible", "Position"],
                    unique: false)
                && HasIndex(
                    banner,
                    "IX_Banners_Visibility_Window",
                    ["IsVisible", "StartsAt", "EndsAt"],
                    unique: false));
        });

        await checkAsync("Banner relationships add no inverse navigation to existing entities", () =>
        {
            bool HasBannerNavigation(IEntityType entity) =>
                entity.GetNavigations().Any(navigation => navigation.TargetEntityType.ClrType == typeof(Banner))
                || entity.GetSkipNavigations().Any(navigation => navigation.TargetEntityType.ClrType == typeof(Banner));

            return Task.FromResult(
                !HasBannerNavigation(mediaAsset)
                && !HasBannerNavigation(category)
                && !HasBannerNavigation(collection));
        });

        await checkAsync("relational model has no duplicate unique column tuples after adding banners", () =>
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

        await checkAsync("AddBanners migration creates and drops only Banners with the expected schema and no data", () =>
        {
            var migrationsDirectory = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api", "Data", "Migrations"));

            var migrationPath = Directory.GetFiles(migrationsDirectory, "*_AddBanners.cs").SingleOrDefault();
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
                "name: \"Banners\"",
                "Id = table.Column<int>(type: \"int\", nullable: false)",
                "Title = table.Column<string>(type: \"nvarchar(256)\", maxLength: 256, nullable: false)",
                "Subtitle = table.Column<string>(type: \"nvarchar(1000)\", maxLength: 1000, nullable: true)",
                "CtaLabel = table.Column<string>(type: \"nvarchar(64)\", maxLength: 64, nullable: false)",
                "MediaAssetId = table.Column<int>(type: \"int\", nullable: false)",
                "PosterMediaAssetId = table.Column<int>(type: \"int\", nullable: true)",
                "CategoryId = table.Column<int>(type: \"int\", nullable: true)",
                "CollectionId = table.Column<int>(type: \"int\", nullable: true)",
                "Position = table.Column<int>(type: \"int\", nullable: false)",
                "IsVisible = table.Column<bool>(type: \"bit\", nullable: false, defaultValue: false)",
                "table.PrimaryKey(\"PK_Banners\", x => x.Id)",
                $"table.CheckConstraint(\"CK_Banners_Position\", \"{PositionCheckSql}\")",
                "table.CheckConstraint(\"CK_Banners_Destination_ExactlyOne\", \"([CategoryId] IS NOT NULL AND [CollectionId] IS NULL) OR ([CategoryId] IS NULL AND [CollectionId] IS NOT NULL)\")",
                $"table.CheckConstraint(\"CK_Banners_Poster_NotPrimary\", \"{PosterCheckSql}\")",
                "name: \"FK_Banners_MediaAssets_MediaAssetId\"",
                "name: \"FK_Banners_MediaAssets_PosterMediaAssetId\"",
                "name: \"FK_Banners_Categories_CategoryId\"",
                "name: \"FK_Banners_Collections_CollectionId\"",
                "onDelete: ReferentialAction.Restrict",
                "name: \"IX_Banners_MediaAssetId\"",
                "name: \"IX_Banners_PosterMediaAssetId\"",
                "name: \"IX_Banners_CategoryId\"",
                "name: \"IX_Banners_CollectionId\"",
                "name: \"IX_Banners_IsVisible_Position\"",
                "migrationBuilder.DropTable(",
            ];

            string[] snapshotTokens =
            [
                "Kemra.Api.Models.Banner",
                "b.ToTable(\"Banners\"",
                "b.HasKey(\"Id\")",
                "HasMaxLength(256)",
                "HasMaxLength(1000)",
                "HasMaxLength(64)",
                "HasDefaultValue(false)",
                "CK_Banners_Position",
                "CK_Banners_Destination_NotBoth",
                "CK_Banners_Poster_NotPrimary",
                "CK_Banners_ContentAlignment",
                "CK_Banners_OverlayOpacity",
                "CK_Banners_Schedule_Window",
                "IX_Banners_MediaAssetId",
                "IX_Banners_PosterMediaAssetId",
                "IX_Banners_CategoryId",
                "IX_Banners_CollectionId",
                "IX_Banners_IsVisible_Position",
                "IX_Banners_Visibility_Window",
                "b.HasOne(\"Kemra.Api.Models.MediaAsset\", \"MediaAsset\")",
                "b.HasOne(\"Kemra.Api.Models.MediaAsset\", \"PosterMediaAsset\")",
                "b.HasOne(\"Kemra.Api.Models.Category\", \"Category\")",
                "b.HasOne(\"Kemra.Api.Models.Collection\", \"Collection\")",
            ];

            string[] forbiddenMigrationTokens =
            [
                "migrationBuilder.AddColumn",
                "migrationBuilder.AlterColumn",
                "migrationBuilder.DropColumn",
                "migrationBuilder.Rename",
                "onDelete: ReferentialAction.Cascade",
                "InsertData",
                "UpdateData",
                "DeleteData",
                .. ForbiddenFields,
            ];

            var bannerSnapshot = ExtractBannerModelSource(snapshot);
            var downStart = migration.IndexOf("protected override void Down", StringComparison.Ordinal);
            var downBody = downStart < 0 ? string.Empty : migration[downStart..];

            return Task.FromResult(
                migrationTokens.All(token => migration.Contains(token, StringComparison.Ordinal))
                && snapshotTokens.All(token => snapshot.Contains(token, StringComparison.Ordinal))
                && CountToken(migration, "migrationBuilder.CreateTable(") == 1
                && CountToken(migration, "migrationBuilder.CreateIndex(") == 5
                && CountToken(migration, "migrationBuilder.DropTable(") == 1
                && CountToken(migration, "onDelete: ReferentialAction.Restrict") == 4
                && downBody.Contains("migrationBuilder.DropTable(", StringComparison.Ordinal)
                && downBody.Contains("name: \"Banners\"", StringComparison.Ordinal)
                && !downBody.Contains("migrationBuilder.CreateTable", StringComparison.Ordinal)
                && !downBody.Contains("migrationBuilder.CreateIndex", StringComparison.Ordinal)
                && forbiddenMigrationTokens.All(token => !migration.Contains(token, StringComparison.Ordinal))
                && ForbiddenFields.All(name => !bannerSnapshot.Contains(name, StringComparison.Ordinal)));
        });

        await checkAsync("ExpandBannersForHeroContent migration widens and extends Banners without dropping data", () =>
        {
            var migrationsDirectory = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api", "Data", "Migrations"));

            var migrationPath = Directory.GetFiles(migrationsDirectory, "*_ExpandBannersForHeroContent.cs")
                .SingleOrDefault(path => !path.EndsWith(".Designer.cs", StringComparison.Ordinal));
            if (migrationPath is null)
            {
                return Task.FromResult(false);
            }

            var migration = File.ReadAllText(migrationPath);
            var downStart = migration.IndexOf("protected override void Down", StringComparison.Ordinal);
            if (downStart < 0)
            {
                return Task.FromResult(false);
            }

            var upBody = migration[..downStart];
            var downBody = migration[downStart..];

            string[] upTokens =
            [
                "DropCheckConstraint",
                "CK_Banners_Destination_ExactlyOne",
                "AlterColumn<string>",
                "name: \"Title\"",
                "name: \"CtaLabel\"",
                "name: \"Eyebrow\"",
                "name: \"CtaLink\"",
                "name: \"AltText\"",
                "name: \"ShowEyebrow\"",
                "name: \"ShowTitle\"",
                "name: \"ShowDescription\"",
                "name: \"ShowButton\"",
                "name: \"ContentAlignment\"",
                "defaultValue: \"left\"",
                "name: \"OverlayOpacity\"",
                "defaultValue: 48",
                "name: \"StartsAt\"",
                "name: \"EndsAt\"",
                "name: \"RowVersion\"",
                "rowVersion: true",
                "name: \"CreatedAt\"",
                "name: \"UpdatedAt\"",
                "SYSUTCDATETIME()",
                "CK_Banners_Destination_NotBoth",
                "CK_Banners_ContentAlignment",
                "CK_Banners_OverlayOpacity",
                "CK_Banners_Schedule_Window",
                "IX_Banners_Visibility_Window",
            ];

            return Task.FromResult(
                upTokens.All(token => upBody.Contains(token, StringComparison.Ordinal))
                && !upBody.Contains("DropTable", StringComparison.Ordinal)
                && !upBody.Contains("DropColumn", StringComparison.Ordinal)
                && !upBody.Contains("CreateTable", StringComparison.Ordinal)
                && downBody.Contains("DropColumn", StringComparison.Ordinal)
                && downBody.Contains("oldNullable: true", StringComparison.Ordinal)
                && downBody.Contains("CK_Banners_Destination_ExactlyOne", StringComparison.Ordinal));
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

    private static string ExtractBannerModelSource(string snapshot)
    {
        const string marker = "modelBuilder.Entity(\"Kemra.Api.Models.Banner\", b =>";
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
