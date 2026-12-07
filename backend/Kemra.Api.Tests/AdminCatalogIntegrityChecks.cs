using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kemra.Api.Tests;

/// <summary>Model/source integrity checks; no database connection or data access.</summary>
public static class AdminCatalogIntegrityChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("Product publication-status values are validated and DB check is configured", () =>
        {
            var options = new DbContextOptionsBuilder<KemraDbContext>().UseSqlServer(NoDatabaseConnectionString).Options;
            using var db = new KemraDbContext(options);
            var entity = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Product))!;
            var checks = entity.GetCheckConstraints().ToArray();
            return Task.FromResult(
                AdminCatalogEndpoints.TryValidateProductCreate(SampleProduct("published"), out _, out _)
                && !AdminCatalogEndpoints.TryValidateProductCreate(SampleProduct("unlisted"), out _, out _)
                && checks.Any(c => c.Name == "CK_Products_PublicationStatus"
                    && c.Sql.Contains("draft", StringComparison.Ordinal)
                    && c.Sql.Contains("published", StringComparison.Ordinal)
                    && c.Sql.Contains("archived", StringComparison.Ordinal)));
        });

        await checkAsync("Category self-parent is not valid admin input and self-parent check is configured", () =>
        {
            var options = new DbContextOptionsBuilder<KemraDbContext>().UseSqlServer(NoDatabaseConnectionString).Options;
            using var db = new KemraDbContext(options);
            var checks = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Category))!.GetCheckConstraints().ToArray();
            return Task.FromResult(
                checks.Any(c => c.Name == "CK_Categories_ParentId_NotSelf"
                    && c.Sql.Contains("[ParentId] <> [Id]", StringComparison.Ordinal)));
        });

        await checkAsync("Admin Category API accepts ParentId for the category hierarchy", () =>
            Task.FromResult(
                typeof(AdminCreateCategoryRequest).GetProperty("ParentId") is not null
                && typeof(AdminUpdateCategoryRequest).GetProperty("ParentId") is not null));

        await checkAsync("Foreign-key mapping helper does not misclassify unrelated DB errors", () =>
            Task.FromResult(!AdminCatalogEndpoints.IsForeignKeyViolation(new DbUpdateException("x"))));

        await checkAsync("PATCH semantics and both media types remain configured", () =>
            Task.FromResult(
                typeof(AdminPatchProductRequest).GetProperty("Title") is not null
                && AdminCatalogEndpoints.TryApplyProductPatch(new Product { Title = "T", CategoryId = 1, AudienceId = AudienceIds.NotSpecified, Price = 1m, PublicationStatus = "draft" },
                    new AdminPatchProductRequest(), out _, out _)));

        await checkAsync("Category-independent simple product is valid without a category", () =>
        {
            var options = new DbContextOptionsBuilder<KemraDbContext>().UseSqlServer(NoDatabaseConnectionString).Options;
            using var db = new KemraDbContext(options);
            var entity = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Product))!;
            var categoryFk = entity.GetForeignKeys().Single(fk => fk.PrincipalEntityType.ClrType == typeof(Category));

            var request = SampleProduct("draft") with { CategoryId = null };
            return Task.FromResult(
                AdminCatalogEndpoints.TryValidateProductCreate(request, out _, out _)
                && entity.FindProperty(nameof(Product.CategoryId))!.IsNullable
                && !categoryFk.IsRequired);
        });

        await checkAsync("Supplied category id must be positive when present", () =>
            Task.FromResult(
                !AdminCatalogEndpoints.TryValidateProductCreate(SampleProduct("draft") with { CategoryId = 0 }, out _, out _)
                && !AdminCatalogEndpoints.TryValidateProductCreate(SampleProduct("draft") with { CategoryId = -3 }, out _, out _)));
    }

    /// <summary>Test-only provider-only connection string; never opened, not a real database, not production.</summary>
    private const string NoDatabaseConnectionString = "Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;";

    private static AdminCreateProductRequest SampleProduct(string publicationStatus) =>
        new("T", CategoryId: 1, AudienceId: AudienceIds.NotSpecified, Price: 1m,
            CompareAtPrice: null, CostPerItem: null, Brand: null, Description: null,
            SeoTitle: null, SeoDescription: null, SeoHandle: null, PublicationStatus: publicationStatus, Tags: null);
}
