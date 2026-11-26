using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Endpoints;

/// <summary>Public, read-only catalog endpoints under the versioned API prefix.</summary>
public static class CatalogEndpoints
{
    public const string CategoriesRoute = "/api/v1/catalog/categories";
    public const string ProductsRoute = "/api/v1/catalog/products";
    public const string ProductDetailRoute = ProductsRoute + "/{id}";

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

        endpoints.MapGet(ProductDetailRoute, async (
            int id,
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            var query = CatalogQueries.PublishedProducts(db, new CatalogProductFilter());
            var product = await ProjectProductDetails(query, id)
                .FirstOrDefaultAsync(cancellationToken);

            return product is null ? Results.NotFound() : Results.Ok(product);
        })
        .WithName("GetCatalogProductById")
        .WithTags("Catalog")
        .WithSummary("Gets one published product by id.")
        .Produces<ProductDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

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

    /// <summary>
    /// Projects one product to the public detail DTO. Only active variants are returned;
    /// a product without variants keeps its own price. Exposed so SQL can be reviewed in
    /// tests without inserting catalog rows.
    /// </summary>
    public static IQueryable<ProductDetailDto> ProjectProductDetails(
        IQueryable<Product> query,
        int id) =>
        query
            .Where(product => product.Id == id)
            .Select(product => new ProductDetailDto(
                product.Id,
                product.SeoHandle,
                product.Title,
                product.Description,
                product.Brand,
                new ProductDetailCategoryDto(product.Category.Slug, product.Category.Name),
                new ProductDetailAudienceDto(product.Audience.Code, product.Audience.Label),
                new ProductPriceRangeDto(
                    product.Variants.Any(variant => variant.IsActive)
                        ? product.Variants
                            .Where(variant => variant.IsActive)
                            .Min(variant => variant.Price)
                        : product.Price,
                    product.Variants.Any(variant => variant.IsActive)
                        ? product.Variants
                            .Where(variant => variant.IsActive)
                            .Max(variant => variant.Price)
                        : product.Price),
                product.CompareAtPrice,
                product.Images
                    .OrderBy(image => image.Position)
                    .ThenBy(image => image.Id)
                    .Select(image => new ProductImageDto(
                        image.MediaAsset.Url,
                        image.AltText))
                    .ToList(),
                product.Variants
                    .Where(variant => variant.IsActive)
                    .OrderBy(variant => variant.Id)
                    .Select(variant => new ProductVariantDto(
                        variant.Id,
                        variant.Sku,
                        variant.Price,
                        variant.CompareAtPrice,
                        variant.OptionValues
                            .OrderBy(selection => selection.OptionValue.Group.Position)
                            .ThenBy(selection => selection.GroupId)
                            .ThenBy(selection => selection.OptionValue.Position)
                            .ThenBy(selection => selection.OptionValueId)
                            .Select(selection => new ProductVariantOptionDto(
                                selection.GroupId,
                                selection.OptionValue.Group.Key,
                                selection.OptionValue.Group.Label,
                                selection.OptionValueId,
                                selection.OptionValue.Value,
                                selection.OptionValue.Label,
                                selection.OptionValue.Swatch))
                            .ToList()))
                    .ToList()));
}
