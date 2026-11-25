using Kemra.Api.Catalog;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kemra.Api.Tests;

/// <summary>
/// Dependency-free checks for the catalog slice. They inspect EF Core model metadata and
/// the fingerprint helper only; no database connection is opened.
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

        await checkAsync("KemraDbContext uses the SQL Server provider", () =>
            Task.FromResult(context.Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer"));

        await checkAsync("Variant has a unique (ProductId, OptionsHash) index", () =>
        {
            var variant = context.Model.FindEntityType(typeof(Variant))!;
            return Task.FromResult(HasUniqueIndex(variant, "ProductId", "OptionsHash"));
        });

        await checkAsync("Variant rejects an empty OptionsKey", () =>
        {
            var variant = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Variant))!;
            var constraint = variant.FindCheckConstraint("CK_Variants_OptionsKey_NotEmpty");
            return Task.FromResult(constraint?.Sql == "[OptionsKey] <> ''");
        });

        await checkAsync("VariantOptionValue primary key prevents two values from one group", () =>
        {
            var selection = context.Model.FindEntityType(typeof(VariantOptionValue))!;
            var keyProperties = selection.FindPrimaryKey()!.Properties.Select(property => property.Name).ToArray();
            return Task.FromResult(keyProperties.SequenceEqual(new[] { "VariantId", "GroupId" }));
        });

        await checkAsync("ProductOptionValue is tied to a group of the same product", () =>
        {
            var value = context.Model.FindEntityType(typeof(ProductOptionValue))!;
            return Task.FromResult(HasForeignKey(
                value,
                typeof(ProductOptionGroup),
                new[] { "ProductId", "GroupId" },
                new[] { "ProductId", "Id" }));
        });

        await checkAsync("VariantOptionValue cannot reference a Variant from another product", () =>
        {
            var selection = context.Model.FindEntityType(typeof(VariantOptionValue))!;
            return Task.FromResult(HasForeignKey(
                selection,
                typeof(Variant),
                new[] { "ProductId", "VariantId" },
                new[] { "ProductId", "Id" }));
        });

        await checkAsync("VariantOptionValue cannot reference a value from another group or product", () =>
        {
            var selection = context.Model.FindEntityType(typeof(VariantOptionValue))!;
            return Task.FromResult(HasForeignKey(
                selection,
                typeof(ProductOptionValue),
                new[] { "ProductId", "GroupId", "OptionValueId" },
                new[] { "ProductId", "GroupId", "Id" }));
        });

        await checkAsync("HasPrincipalKey creates the required alternate keys", () =>
        {
            var model = context.GetService<IDesignTimeModel>().Model;
            return Task.FromResult(
                HasAlternateKey(model, typeof(ProductOptionGroup), "ProductId", "Id")
                && HasAlternateKey(model, typeof(ProductOptionValue), "ProductId", "GroupId", "Id")
                && HasAlternateKey(model, typeof(Variant), "ProductId", "Id"));
        });

        await checkAsync("relational model has no duplicate unique column tuples", () =>
        {
            var relational = context.GetService<IDesignTimeModel>().Model.GetRelationalModel();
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

        await checkAsync("the five audience codes are present in model seed data", () =>
        {
            var audience = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Audience))!;
            var seedRows = audience.GetSeedData().ToArray();
            var codes = seedRows
                .Select(row => row["Code"]?.ToString())
                .OrderBy(code => code, StringComparer.Ordinal)
                .ToArray();
            var idsByCode = seedRows.ToDictionary(
                row => row["Code"]?.ToString() ?? string.Empty,
                row => Convert.ToInt32(row["Id"]));

            return Task.FromResult(codes.SequenceEqual(new[] { "Children", "Men", "NotSpecified", "Unisex", "Women" })
                && idsByCode["Men"] == AudienceIds.Men
                && idsByCode["NotSpecified"] == AudienceIds.NotSpecified);
        });
    }

    private static KemraDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer()
            .Options;

        return new KemraDbContext(options);
    }

    private static bool HasUniqueIndex(IEntityType entity, params string[] propertyNames)
    {
        return entity.GetIndexes().Any(index =>
            index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(propertyNames));
    }

    private static bool HasAlternateKey(IModel model, Type clrType, params string[] propertyNames)
    {
        var entity = model.FindEntityType(clrType)!;
        return entity.GetKeys().Any(key =>
            !key.IsPrimaryKey()
            && key.Properties.Select(property => property.Name).SequenceEqual(propertyNames));
    }

    private static bool HasForeignKey(
        IEntityType entity,
        Type principalClrType,
        string[] dependentProperties,
        string[] principalProperties)
    {
        return entity.GetForeignKeys().Any(foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == principalClrType
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(dependentProperties)
            && foreignKey.PrincipalKey.Properties.Select(property => property.Name).SequenceEqual(principalProperties));
    }
}
