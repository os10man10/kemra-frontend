using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Endpoints;

/// <summary>Public, read-only catalog endpoints under the versioned API prefix.</summary>
public static class CatalogEndpoints
{
    public const string CategoriesRoute = "/api/v1/catalog/categories";
    public const string ProductsRoute = "/api/v1/catalog/products";

    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(CategoriesRoute, async (KemraDbContext db, CancellationToken cancellationToken) =>
        {
            var items = await CatalogQueries.VisibleCategories(db)
                .OrderBy(category => category.Position)
                .ThenBy(category => category.Id)
                .Select(category => new CategoryListItemDto(
                    category.Id,
                    category.Slug,
                    category.Name,
                    category.Position,
                    category.IsComingSoon))
                .ToListAsync(cancellationToken);

            return Results.Ok(items);
        })
        .WithName("GetCatalogCategories")
        .WithTags("Catalog")
        .WithSummary("Lists visible categories in display order.")
        .Produces<IReadOnlyList<CategoryListItemDto>>(StatusCodes.Status200OK);

        endpoints.MapGet(ProductsRoute, async (
            KemraDbContext db,
            CancellationToken cancellationToken,
            string? search = null,
            string? categorySlug = null,
            string? collectionSlug = null,
            string? audienceCode = null,
            int page = 1,
            int pageSize = CatalogQueries.DefaultPageSize) =>
        {
            var (currentPage, size) = CatalogQueries.NormalizePaging(page, pageSize);
            var filter = new CatalogProductFilter(search, categorySlug, collectionSlug, audienceCode);
            var query = CatalogQueries.PublishedProducts(db, filter);

            var total = await query.CountAsync(cancellationToken);
            var items = await ProjectProducts(query, (currentPage - 1) * size, size)
                .ToListAsync(cancellationToken);

            var totalPages = size == 0 ? 0 : (int)Math.Ceiling(total / (double)size);
            return Results.Ok(new ProductListResponseDto(items, currentPage, size, total, totalPages));
        })
        .WithName("GetCatalogProducts")
        .WithTags("Catalog")
        .WithSummary("Lists published products with search, filters and paging.")
        .Produces<ProductListResponseDto>(StatusCodes.Status200OK);

        return endpoints;
    }

    /// <summary>
    /// Projects products to the public DTO. Prices come from active variants only; a product
    /// with no variants keeps its own price. Exposed so SQL can be reviewed in tests without
    /// inserting catalog rows.
    /// </summary>
    public static IQueryable<ProductListItemDto> ProjectProducts(
        IQueryable<Product> query,
        int skip,
        int take) =>
        query
            .OrderBy(product => product.Id)
            .Select(product => new
            {
                Product = product,
                FirstImage = product.Images
                    .OrderBy(image => image.Position)
                    .ThenBy(image => image.Id)
                    .Select(image => new { image.MediaAsset.Url, image.AltText })
                    .FirstOrDefault(),
            })
            .Skip(skip)
            .Take(take)
            .Select(entry => new ProductListItemDto(
                entry.Product.Id,
                entry.Product.SeoHandle,
                entry.Product.Title,
                entry.Product.Brand,
                entry.Product.Category.Slug,
                entry.Product.Category.Name,
                entry.Product.Audience.Code,
                new ProductPriceRangeDto(
                    entry.Product.Variants.Any(variant => variant.IsActive)
                        ? entry.Product.Variants
                            .Where(variant => variant.IsActive)
                            .Min(variant => variant.Price)
                        : entry.Product.Price,
                    entry.Product.Variants.Any(variant => variant.IsActive)
                        ? entry.Product.Variants
                            .Where(variant => variant.IsActive)
                            .Max(variant => variant.Price)
                        : entry.Product.Price),
                entry.FirstImage == null ? null : entry.FirstImage.Url,
                entry.FirstImage == null ? null : entry.FirstImage.AltText));
}
