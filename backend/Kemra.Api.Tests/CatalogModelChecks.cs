using Kemra.Api.Catalog;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kemra.Api.Tests;

/// <summary>
/// Dependency-free checks for the catalog slice. They inspect EF Core design-time model
/// metadata and the fingerprint helper only; no database connection is opened. The checks
/// describe the model and do not prove that constraints are enforced in a database.
/// </summary>
public static class CatalogModelChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("OptionsHash is identical when the same selections arrive in a different order", () =>
        {
            var first = VariantOptionsFingerprintCalculator.Compute(
                new[]
                {
                    new VariantOptionSelection(2, 20),
                    new VariantOptionSelection(1, 10),
                });
            var second = VariantOptionsFingerprintCalculator.Compute(
                new[]
                {
                    new VariantOptionSelection(1, 10),
                    new VariantOptionSelection(2, 20),
                });

            return Task.FromResult(first.OptionsHash == second.OptionsHash
                && first.OptionsKey == second.OptionsKey
                && first.OptionsHash.Length == 64);
        });

        await checkAsync("OptionsHash changes when a selected value id changes", () =>
        {
            var first = VariantOptionsFingerprintCalculator.Compute(
                new[] { new VariantOptionSelection(1, 10), new VariantOptionSelection(2, 20) });
            var second = VariantOptionsFingerprintCalculator.Compute(
                new[] { new VariantOptionSelection(1, 10), new VariantOptionSelection(2, 21) });

            return Task.FromResult(first.OptionsHash != second.OptionsHash);
        });

        await checkAsync("OptionsHash changes when a group id changes", () =>
        {
            var first = VariantOptionsFingerprintCalculator.Compute(
                new[] { new VariantOptionSelection(1, 10) });
            var second = VariantOptionsFingerprintCalculator.Compute(
                new[] { new VariantOptionSelection(2, 10) });

            return Task.FromResult(first.OptionsHash != second.OptionsHash);
        });

        await checkAsync("two values from the same group are rejected by the fingerprint calculator", () =>
        {
            try
            {
                VariantOptionsFingerprintCalculator.Compute(
                    new[] { new VariantOptionSelection(1, 10), new VariantOptionSelection(1, 11) });
                return Task.FromResult(false);
            }
            catch (ArgumentException)
            {
                return Task.FromResult(true);
            }
        });

        await checkAsync("an empty option selection is rejected by the fingerprint calculator", () =>
        {
            try
            {
                VariantOptionsFingerprintCalculator.Compute(Array.Empty<VariantOptionSelection>());
                return Task.FromResult(false);
            }
            catch (ArgumentException)
            {
                return Task.FromResult(true);
            }
        });

        using var context = CreateContext();
        var designTimeModel = context.GetService<IDesignTimeModel>().Model;

        await checkAsync("KemraDbContext uses the SQL Server provider", () =>
            Task.FromResult(context.Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer"));

        await checkAsync("Categories and Collections have the expected position CHECK", () =>
        {
            var category = designTimeModel.FindEntityType(typeof(Category))!;
            var collection = designTimeModel.FindEntityType(typeof(Collection))!;
            return Task.FromResult(
                HasChecks(category, ("CK_Categories_Position", "[Position] >= 0"))
                && HasChecks(collection, ("CK_Collections_Position", "[Position] >= 0")));
        });

        await checkAsync("Products have price and optional amount CHECK constraints", () =>
        {
            var product = designTimeModel.FindEntityType(typeof(Product))!;
            return Task.FromResult(HasChecks(product,
                ("CK_Products_Price", "[Price] >= 0"),
                ("CK_Products_CompareAtPrice", "[CompareAtPrice] IS NULL OR [CompareAtPrice] >= 0"),
                ("CK_Products_CostPerItem", "[CostPerItem] IS NULL OR [CostPerItem] >= 0")));
        });

        await checkAsync("Option groups and values reject negative positions", () =>
        {
            var group = designTimeModel.FindEntityType(typeof(ProductOptionGroup))!;
            var value = designTimeModel.FindEntityType(typeof(ProductOptionValue))!;
            return Task.FromResult(
                HasChecks(group, ("CK_ProductOptionGroups_Position", "[Position] >= 0"))
                && HasChecks(value, ("CK_ProductOptionValues_Position", "[Position] >= 0")));
        });

        await checkAsync("Variant CHECK constraints cover amounts and a non-empty OptionsKey", () =>
        {
            var variant = designTimeModel.FindEntityType(typeof(Variant))!;
            return Task.FromResult(HasChecks(variant,
                ("CK_Variants_Price", "[Price] >= 0"),
                ("CK_Variants_CompareAtPrice", "[CompareAtPrice] IS NULL OR [CompareAtPrice] >= 0"),
                ("CK_Variants_CostPerItem", "[CostPerItem] IS NULL OR [CostPerItem] >= 0"),
                ("CK_Variants_OptionsKey_NotEmpty", "[OptionsKey] <> ''")));
        });

        await checkAsync("MediaAssets CHECK constraints cover bytes, kind and dimensions", () =>
        {
            var media = designTimeModel.FindEntityType(typeof(MediaAsset))!;
            return Task.FromResult(HasChecks(media,
                ("CK_MediaAssets_Bytes", "[Bytes] >= 0"),
                ("CK_MediaAssets_Kind", "[Kind] IN ('Image', 'Video')"),
                ("CK_MediaAssets_Width", "[Width] IS NULL OR [Width] > 0"),
                ("CK_MediaAssets_Height", "[Height] IS NULL OR [Height] > 0")));
        });

        await checkAsync("ProductImages reject negative positions", () =>
        {
            var image = designTimeModel.FindEntityType(typeof(ProductImage))!;
            return Task.FromResult(HasChecks(image, ("CK_ProductImages_Position", "[Position] >= 0")));
        });

        await checkAsync("Audience, Category and Collection indexes have the expected names and uniqueness", () =>
        {
            var audience = designTimeModel.FindEntityType(typeof(Audience))!;
            var category = designTimeModel.FindEntityType(typeof(Category))!;
            var collection = designTimeModel.FindEntityType(typeof(Collection))!;
            return Task.FromResult(
                HasIndex(audience, "IX_Audiences_Code", ["Code"], unique: true)
                && HasIndex(category, "IX_Categories_Slug", ["Slug"], unique: true)
                && HasIndex(category, "IX_Categories_ParentId", ["ParentId"], unique: false)
                && HasIndex(collection, "IX_Collections_Slug", ["Slug"], unique: true));
        });

        await checkAsync("Product indexes include filtered SEO/source uniqueness and FK lookups", () =>
        {
            var product = designTimeModel.FindEntityType(typeof(Product))!;
            return Task.FromResult(
                HasIndex(product, "IX_Products_SeoHandle", ["SeoHandle"], unique: true,
                    filter: "[SeoHandle] IS NOT NULL AND [SeoHandle] <> ''")
                && HasIndex(product, "IX_Products_Source_SourceKey", ["Source", "SourceKey"], unique: true,
                    filter: "[Source] IS NOT NULL AND [SourceKey] IS NOT NULL")
                && HasIndex(product, "IX_Products_CategoryId", ["CategoryId"], unique: false)
                && HasIndex(product, "IX_Products_AudienceId", ["AudienceId"], unique: false)
                && HasIndex(product, "IX_Products_PublicationStatus", ["PublicationStatus"], unique: false));
        });

        await checkAsync("Join and option tables have the expected lookup indexes", () =>
        {
            var link = designTimeModel.FindEntityType(typeof(ProductCollection))!;
            var group = designTimeModel.FindEntityType(typeof(ProductOptionGroup))!;
            var value = designTimeModel.FindEntityType(typeof(ProductOptionValue))!;
            var selection = designTimeModel.FindEntityType(typeof(VariantOptionValue))!;
            return Task.FromResult(
                HasIndex(link, "IX_ProductCollections_CollectionId", ["CollectionId"], unique: false)
                && HasIndex(group, "IX_ProductOptionGroups_ProductId_Key", ["ProductId", "Key"], unique: true)
                && HasIndex(value, "IX_ProductOptionValues_ProductId_GroupId_Value", ["ProductId", "GroupId", "Value"], unique: true)
                && HasIndex(selection, "IX_VariantOptionValues_ProductId_VariantId", ["ProductId", "VariantId"], unique: false)
                && HasIndex(selection, "IX_VariantOptionValues_ProductId_GroupId_OptionValueId", ["ProductId", "GroupId", "OptionValueId"], unique: false));
        });

        await checkAsync("Variant has a unique (ProductId, OptionsHash) index", () =>
        {
            var variant = designTimeModel.FindEntityType(typeof(Variant))!;
            return Task.FromResult(HasIndex(
                variant,
                "IX_Variants_ProductId_OptionsHash",
                ["ProductId", "OptionsHash"],
                unique: true));
        });

        await checkAsync("Variant has filtered unique SKU/barcode indexes and a ProductId lookup", () =>
        {
            var variant = designTimeModel.FindEntityType(typeof(Variant))!;
            return Task.FromResult(
                HasIndex(variant, "IX_Variants_Sku", ["Sku"], unique: true,
                    filter: "[Sku] IS NOT NULL AND [Sku] <> ''")
                && HasIndex(variant, "IX_Variants_Barcode", ["Barcode"], unique: true,
                    filter: "[Barcode] IS NOT NULL AND [Barcode] <> ''")
                && HasIndex(variant, "IX_Variants_ProductId", ["ProductId"], unique: false));
        });

        await checkAsync("MediaAssets and ProductImages have the expected indexes", () =>
        {
            var media = designTimeModel.FindEntityType(typeof(MediaAsset))!;
            var image = designTimeModel.FindEntityType(typeof(ProductImage))!;
            return Task.FromResult(
                HasIndex(media, "IX_MediaAssets_StorageProvider_StorageKey", ["StorageProvider", "StorageKey"], unique: true)
                && HasIndex(image, "IX_ProductImages_ProductId_Position", ["ProductId", "Position"], unique: true)
                && HasIndex(image, "IX_ProductImages_ProductId_MediaAssetId", ["ProductId", "MediaAssetId"], unique: true)
                && HasIndex(image, "IX_ProductImages_MediaAssetId", ["MediaAssetId"], unique: false));
        });

        await checkAsync("VariantOptionValue primary key prevents two values from one group", () =>
        {
            var selection = context.Model.FindEntityType(typeof(VariantOptionValue))!;
            var keyProperties = selection.FindPrimaryKey()!.Properties.Select(property => property.Name).ToArray();
            return Task.FromResult(keyProperties.SequenceEqual(new[] { "VariantId", "GroupId" }));
        });

        await checkAsync("Category parent reference is optional and restricts deletes", () =>
        {
            var category = designTimeModel.FindEntityType(typeof(Category))!;
            return Task.FromResult(HasForeignKey(
                category,
                typeof(Category),
                new[] { "ParentId" },
                new[] { "Id" },
                required: false,
                deleteBehavior: DeleteBehavior.Restrict));
        });

        await checkAsync("Products restrict Category and Audience deletes", () =>
        {
            var product = designTimeModel.FindEntityType(typeof(Product))!;
            return Task.FromResult(
                HasForeignKey(
                    product,
                    typeof(Category),
                    new[] { "CategoryId" },
                    new[] { "Id" },
                    // Category is optional; when set, the FK still restricts category deletion.
                    required: false,
                    deleteBehavior: DeleteBehavior.Restrict)
                && HasForeignKey(
                    product,
                    typeof(Audience),
                    new[] { "AudienceId" },
                    new[] { "Id" },
                    required: true,
                    deleteBehavior: DeleteBehavior.Restrict));
        });

        await checkAsync("ProductCollections cascade from Product and Collection", () =>
        {
            var link = designTimeModel.FindEntityType(typeof(ProductCollection))!;
            return Task.FromResult(
                HasForeignKey(
                    link,
                    typeof(Product),
                    new[] { "ProductId" },
                    new[] { "Id" },
                    required: true,
                    deleteBehavior: DeleteBehavior.Cascade)
                && HasForeignKey(
                    link,
                    typeof(Collection),
                    new[] { "CollectionId" },
                    new[] { "Id" },
                    required: true,
                    deleteBehavior: DeleteBehavior.Cascade));
        });

        await checkAsync("ProductOptionValue is tied to a group of the same product", () =>
        {
            var value = designTimeModel.FindEntityType(typeof(ProductOptionValue))!;
            return Task.FromResult(HasForeignKey(
                value,
                typeof(ProductOptionGroup),
                new[] { "ProductId", "GroupId" },
                new[] { "ProductId", "Id" },
                required: true,
                deleteBehavior: DeleteBehavior.Cascade));
        });

        await checkAsync("ProductOptionGroups cascade from Product", () =>
        {
            var group = designTimeModel.FindEntityType(typeof(ProductOptionGroup))!;
            return Task.FromResult(HasForeignKey(
                group,
                typeof(Product),
                new[] { "ProductId" },
                new[] { "Id" },
                required: true,
                deleteBehavior: DeleteBehavior.Cascade));
        });

        await checkAsync("Variants cascade from Product", () =>
        {
            var variant = designTimeModel.FindEntityType(typeof(Variant))!;
            return Task.FromResult(HasForeignKey(
                variant,
                typeof(Product),
                new[] { "ProductId" },
                new[] { "Id" },
                required: true,
                deleteBehavior: DeleteBehavior.Cascade));
        });

        await checkAsync("VariantOptionValue cannot reference a Variant from another product", () =>
        {
            var selection = designTimeModel.FindEntityType(typeof(VariantOptionValue))!;
            return Task.FromResult(HasForeignKey(
                selection,
                typeof(Variant),
                new[] { "ProductId", "VariantId" },
                new[] { "ProductId", "Id" },
                required: true,
                deleteBehavior: DeleteBehavior.Cascade));
        });

        await checkAsync("VariantOptionValue cannot reference a value from another group or product", () =>
        {
            var selection = designTimeModel.FindEntityType(typeof(VariantOptionValue))!;
            return Task.FromResult(HasForeignKey(
                selection,
                typeof(ProductOptionValue),
                new[] { "ProductId", "GroupId", "OptionValueId" },
                new[] { "ProductId", "GroupId", "Id" },
                required: true,
                deleteBehavior: DeleteBehavior.Restrict));
        });

        await checkAsync("ProductImages cascade from Product but restrict MediaAsset", () =>
        {
            var image = designTimeModel.FindEntityType(typeof(ProductImage))!;
            return Task.FromResult(
                HasForeignKey(
                    image,
                    typeof(Product),
                    new[] { "ProductId" },
                    new[] { "Id" },
                    required: true,
                    deleteBehavior: DeleteBehavior.Cascade)
                && HasForeignKey(
                    image,
                    typeof(MediaAsset),
                    new[] { "MediaAssetId" },
                    new[] { "Id" },
                    required: true,
                    deleteBehavior: DeleteBehavior.Restrict));
        });

        await checkAsync("HasPrincipalKey creates the required alternate keys", () =>
        {
            return Task.FromResult(
                HasAlternateKey(designTimeModel, typeof(ProductOptionGroup), "ProductId", "Id")
                && HasAlternateKey(designTimeModel, typeof(ProductOptionValue), "ProductId", "GroupId", "Id")
                && HasAlternateKey(designTimeModel, typeof(Variant), "ProductId", "Id"));
        });

        await checkAsync("relational model has no duplicate unique column tuples", () =>
        {
            var relational = designTimeModel.GetRelationalModel();
            var duplicates = relational.Tables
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

        await checkAsync("money columns use decimal(18,2)", () =>
        {
            var productPrice = context.Model.FindEntityType(typeof(Product))!.FindProperty(nameof(Product.Price))!;
            var variantPrice = context.Model.FindEntityType(typeof(Variant))!.FindProperty(nameof(Variant.Price))!;
            return Task.FromResult(productPrice.GetColumnType() == "decimal(18,2)"
                && variantPrice.GetColumnType() == "decimal(18,2)");
        });

        await checkAsync("MediaAssets store metadata only, no file bytes", () =>
        {
            var media = context.Model.FindEntityType(typeof(MediaAsset))!;
            return Task.FromResult(!media.GetProperties().Any(property => property.ClrType == typeof(byte[])));
        });

        await checkAsync("new Product defaults to the NotSpecified audience", () =>
        {
            var modelDefault = context.Model.FindEntityType(typeof(Product))!
                .FindProperty(nameof(Product.AudienceId))!
                .GetDefaultValue();

            return Task.FromResult(new Product().AudienceId == AudienceIds.NotSpecified
                && Convert.ToInt32(modelDefault) == AudienceIds.NotSpecified);
        });

        await checkAsync("the five audience codes map to their declared AudienceIds", () =>
        {
            var audience = designTimeModel.FindEntityType(typeof(Audience))!;
            var seedRows = audience.GetSeedData().ToArray();
            var codes = seedRows
                .Select(row => row["Code"]?.ToString())
                .OrderBy(code => code, StringComparer.Ordinal)
                .ToArray();
            var idsByCode = seedRows.ToDictionary(
                row => row["Code"]?.ToString() ?? string.Empty,
                row => Convert.ToInt32(row["Id"]));

            return Task.FromResult(
                codes.SequenceEqual(new[] { "Children", "Men", "NotSpecified", "Unisex", "Women" })
                && idsByCode.Count == 5
                && idsByCode["Children"] == AudienceIds.Children
                && idsByCode["Men"] == AudienceIds.Men
                && idsByCode["NotSpecified"] == AudienceIds.NotSpecified
                && idsByCode["Unisex"] == AudienceIds.Unisex
                && idsByCode["Women"] == AudienceIds.Women);
        });
    }

    /// <summary>Department hierarchy: products in descendants appear on main; division-only listing; visibility inheritance.</summary>
    public static async Task RunHierarchyAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("PublishedProducts applies CategorySlugs for descendant matching", () =>
        {
            using var ctx = CreateContext();
            var sql = CatalogQueries.PublishedProducts(ctx, new CatalogProductFilter(CategorySlugs: new[] { "main", "child" })).ToQueryString();
            return Task.FromResult(sql.Contains("child", StringComparison.OrdinalIgnoreCase));
        });
        await checkAsync("hierarchy-aware category filter does not intersect descendants with the root slug", () =>
        {
            using var ctx = CreateContext();
            var sql = CatalogQueries.PublishedProducts(ctx, new CatalogProductFilter(
                CategorySlug: "main",
                CategorySlugs: new[] { "main", "child" })).ToQueryString();
            var whereClause = sql.Split("WHERE", StringSplitOptions.None).Last();
            return Task.FromResult(
                sql.Contains("child", StringComparison.OrdinalIgnoreCase)
                && !whereClause.Contains("= N'main'", StringComparison.OrdinalIgnoreCase));
        });
        await checkAsync("VisiblePublishedProduct checks parent visibility", () =>
        {
            var expr = CatalogQueries.VisiblePublishedProduct.ToString();
            return Task.FromResult(expr.Contains("Parent", StringComparison.Ordinal) && expr.Contains("IsVisible", StringComparison.Ordinal));
        });
    }
    private static KemraDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;")
            .Options;

        return new KemraDbContext(options);
    }

    private static bool HasChecks(IEntityType entity, params (string Name, string Sql)[] expected)
    {
        var actual = entity.GetCheckConstraints()
            .Select(constraint => CheckSignature(constraint.Name ?? string.Empty, constraint.Sql))
            .OrderBy(signature => signature, StringComparer.Ordinal)
            .ToArray();
        var wanted = expected
            .Select(constraint => CheckSignature(constraint.Name ?? string.Empty, constraint.Sql))
            .OrderBy(signature => signature, StringComparer.Ordinal)
            .ToArray();

        // Required checks must ALL be present with exact name + expression, but the entity may
        // legitimately carry additional checks (e.g. CK_Categories_ParentId_NotSelf,
        // CK_Products_PublicationStatus). Assert precise subset/containment, not exact-set equality;
        // do not weaken to "some check exists". No production model/migration change.
        return wanted.All(expectedCheck => actual.Contains(expectedCheck, StringComparer.Ordinal));
    }

    private static string CheckSignature(string name, string sql) => $"{name}|{sql}";

    private static bool HasIndex(
        IEntityType entity,
        string databaseName,
        string[] propertyNames,
        bool unique,
        string? filter = null)
    {
        var index = entity.GetIndexes().SingleOrDefault(index =>
            index.GetDatabaseName() == databaseName
            && index.IsUnique == unique
            && index.Properties.Select(property => property.Name).SequenceEqual(propertyNames)
            && (index.FindAnnotation("Relational:Filter")?.Value as string) == filter);

        return index is not null;
    }

    private static bool HasAlternateKey(IModel model, Type clrType, params string[] propertyNames)
    {
        var entity = model.FindEntityType(clrType)!;
        return entity.GetKeys().SingleOrDefault(key =>
            !key.IsPrimaryKey()
            && key.Properties.Select(property => property.Name).SequenceEqual(propertyNames)) is not null;
    }

    private static bool HasForeignKey(
        IEntityType entity,
        Type principalClrType,
        string[] dependentProperties,
        string[] principalProperties,
        bool required,
        DeleteBehavior deleteBehavior)
    {
        var foreignKey = entity.GetForeignKeys().SingleOrDefault(foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == principalClrType
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(dependentProperties)
            && foreignKey.PrincipalKey.Properties.Select(property => property.Name).SequenceEqual(principalProperties));

        return foreignKey is not null
            && foreignKey.IsRequired == required
            && foreignKey.DeleteBehavior == deleteBehavior;
    }
}
