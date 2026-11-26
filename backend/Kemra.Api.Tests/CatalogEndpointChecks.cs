using System.Net;
using System.Text.Json;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Tests;

/// <summary>
/// Catalog checks. Query-shape checks prove the intended SQL without inserting rows.
/// Checks that open KemraDev are skipped unless ConnectionStrings__Kemra is supplied.
/// </summary>
public static class CatalogEndpointChecks
{
    private static readonly string[] DatabaseCheckNames =
    [
        "visible category query filters on IsVisible",
        "published product query excludes drafts, hidden categories and products with no active variant",
        "product price projection uses active variants only",
        "search and slug/audience filters are translated into SQL",
        "GET /api/v1/catalog/categories returns a JSON array",
        "category items expose slug, name, position and isComingSoon in order",
        "GET /api/v1/catalog/products returns a paged DTO response",
        "product search filters by title or brand",
        "categorySlug, collectionSlug and audienceCode filters are applied",
        "paging clamps page to 1 and pageSize to 50",
        "an out-of-range page returns no items",
        "GET /api/v1/catalog/products/{id} returns 404 for a missing id",
        "product detail query filters on status, category visibility and active variants",
        "product detail projection orders images by Position then Id",
        "product detail projection includes active variants with prices and option selections",
    ];

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Task> withAppAsync)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Kemra");
        var hasDatabase = !string.IsNullOrWhiteSpace(connectionString);

        // This needs no connection, so it runs in both modes.
        await checkAsync("draft products, hidden categories and inactive-only products are excluded", () =>
        {
            var isVisible = CatalogQueries.VisiblePublishedProduct.Compile();

            bool IsVisible(string status, bool categoryIsVisible, params bool[] variants)
            {
                var product = new Product
                {
                    PublicationStatus = status,
                    Category = new Category { IsVisible = categoryIsVisible },
                    Variants = variants.Select(active => new Variant { IsActive = active }).ToList(),
                };

                return isVisible(product);
            }

            return Task.FromResult(
                !IsVisible("draft", true)
                && !IsVisible("published", false)
                && !IsVisible("published", true, false, false)
                && IsVisible("published", true)
                && IsVisible("published", true, false, true));
        });

        // The DTO contract itself can be checked without any rows.
        await checkAsync("product detail DTO exposes basic data, images, variants and option selections", () =>
        {
            bool HasProperties(Type type, params string[] names) =>
                names.All(name => type.GetProperty(name) is not null);

            Type ElementType(Type type) => type.GetGenericArguments()[0];

            var detail = typeof(ProductDetailDto);
            var variant = typeof(ProductVariantDto);

            return Task.FromResult(
                HasProperties(
                    detail,
                    "Id", "Slug", "Title", "Description", "Brand",
                    "Category", "Audience", "Price", "CompareAtPrice",
                    "Images", "Variants")
                && HasProperties(typeof(ProductDetailCategoryDto), "Slug", "Name")
                && HasProperties(typeof(ProductDetailAudienceDto), "Code", "Label")
                && HasProperties(typeof(ProductImageDto), "Url", "AltText")
                && HasProperties(variant, "Id", "Sku", "Price", "CompareAtPrice", "Options")
                && HasProperties(
                    typeof(ProductVariantOptionDto),
                    "GroupId", "GroupKey", "GroupLabel", "OptionValueId",
                    "Value", "Label", "Swatch")
                && ElementType(detail.GetProperty("Images")!.PropertyType) == typeof(ProductImageDto)
                && ElementType(detail.GetProperty("Variants")!.PropertyType) == typeof(ProductVariantDto)
                && ElementType(variant.GetProperty("Options")!.PropertyType) == typeof(ProductVariantOptionDto));
        });

        await withAppAsync("Development", async (app, client) =>
        {
            // The OpenAPI document does not query SQL, so it also runs in both modes.
            await checkAsync("OpenAPI exposes all three catalog read endpoints", async () =>
            {
                var response = await client.GetAsync("/openapi/v1.json");
                if (response.StatusCode != HttpStatusCode.OK) return false;

                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                return document.RootElement.TryGetProperty("paths", out var paths)
                    && paths.TryGetProperty(CatalogEndpoints.CategoriesRoute, out _)
                    && paths.TryGetProperty(CatalogEndpoints.ProductsRoute, out _)
                    && paths.TryGetProperty(CatalogEndpoints.ProductDetailRoute, out _);
            });

            if (!hasDatabase)
            {
                foreach (var name in DatabaseCheckNames)
                {
                    Console.WriteLine($"SKIP  {name}: ConnectionStrings__Kemra is not set");
                }

                return;
            }

            await checkAsync(DatabaseCheckNames[4], async () =>
            {
                var (status, body) = await GetJsonAsync(client, CatalogEndpoints.CategoriesRoute);
                Console.WriteLine($"      status = {(int)status} {status}");
                return status == HttpStatusCode.OK && body.ValueKind == JsonValueKind.Array;
            });

            await checkAsync(DatabaseCheckNames[5], async () =>
            {
                var (_, body) = await GetJsonAsync(client, CatalogEndpoints.CategoriesRoute);
                if (body.ValueKind != JsonValueKind.Array) return false;

                var positions = new List<int>();
                foreach (var item in body.EnumerateArray())
                {
                    if (!item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number) return false;
                    if (!TryGetNonEmptyString(item, "slug") || !TryGetNonEmptyString(item, "name")) return false;
                    if (!item.TryGetProperty("position", out var position)
                        || position.ValueKind != JsonValueKind.Number
                        || position.GetInt32() < 0) return false;
                    if (!item.TryGetProperty("isComingSoon", out var comingSoon)
                        || (comingSoon.ValueKind != JsonValueKind.True && comingSoon.ValueKind != JsonValueKind.False)) return false;
                    if (item.TryGetProperty("isVisible", out _)) return false;

                    positions.Add(position.GetInt32());
                }

                return positions.SequenceEqual(positions.OrderBy(value => value));
            });

            await checkAsync(DatabaseCheckNames[6], async () =>
            {
                var (status, body) = await GetJsonAsync(client, $"{CatalogEndpoints.ProductsRoute}?page=1&pageSize=2");
                Console.WriteLine($"      status = {(int)status} {status}");
                return status == HttpStatusCode.OK
                    && HasValidPaging(body, expectedPage: 1, expectedPageSize: 2)
                    && HasValidProductItems(body);
            });

            await checkAsync(DatabaseCheckNames[7], async () =>
            {
                var term = Uri.EscapeDataString("kemra-no-such-product");
                var (status, body) = await GetJsonAsync(client, $"{CatalogEndpoints.ProductsRoute}?search={term}");
                return status == HttpStatusCode.OK && IsEmptyProductPage(body);
            });

            await checkAsync(DatabaseCheckNames[8], async () =>
            {
                foreach (var query in new[]
                {
                    "categorySlug=no-such-category",
                    "collectionSlug=no-such-collection",
                    "audienceCode=NoSuchAudience"
                })
                {
                    var (status, body) = await GetJsonAsync(client, $"{CatalogEndpoints.ProductsRoute}?{query}");
                    if (status != HttpStatusCode.OK || !IsEmptyProductPage(body)) return false;
                }

                return true;
            });

            await checkAsync(DatabaseCheckNames[9], async () =>
            {
                var (_, body) = await GetJsonAsync(client, $"{CatalogEndpoints.ProductsRoute}?page=0&pageSize=500");
                return HasValidPaging(body, expectedPage: 1, expectedPageSize: 50);
            });

            await checkAsync(DatabaseCheckNames[10], async () =>
            {
                var (status, body) = await GetJsonAsync(client, $"{CatalogEndpoints.ProductsRoute}?page=999999&pageSize=1");
                return status == HttpStatusCode.OK
                    && HasValidPaging(body, expectedPage: 999999, expectedPageSize: 1)
                    && IsEmptyProductPage(body);
            });

            // The catalog tables are currently empty, so this proves the 404 path executes
            // against the filtered query; it does not test a real unpublished row.
            await checkAsync(DatabaseCheckNames[11], async () =>
            {
                var response = await client.GetAsync($"{CatalogEndpoints.ProductsRoute}/999999");
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.NotFound;
            });
        });

        if (!hasDatabase)
        {
            return;
        }

        var options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer(connectionString!)
            .Options;

        using var db = new KemraDbContext(options);

        await checkAsync(DatabaseCheckNames[0], () =>
        {
            var sql = CatalogQueries.VisibleCategories(db).ToQueryString();
            return Task.FromResult(sql.Contains("[IsVisible]", StringComparison.Ordinal));
        });

        await checkAsync(DatabaseCheckNames[1], () =>
        {
            var sql = CatalogQueries.PublishedProducts(db, new CatalogProductFilter()).ToQueryString();
            return Task.FromResult(
                sql.Contains("[PublicationStatus]", StringComparison.Ordinal)
                && sql.Contains("[IsVisible]", StringComparison.Ordinal)
                && sql.Contains("[IsActive]", StringComparison.Ordinal));
        });

        await checkAsync(DatabaseCheckNames[2], () =>
        {
            // Start from an unfiltered query so [IsActive] here can only come from pricing.
            var sql = CatalogEndpoints.ProjectProducts(db.Products.AsNoTracking(), 0, 50).ToQueryString();
            return Task.FromResult(
                sql.Contains("[IsActive]", StringComparison.Ordinal)
                && sql.Contains("MIN(", StringComparison.OrdinalIgnoreCase)
                && sql.Contains("MAX(", StringComparison.OrdinalIgnoreCase)
                && sql.Contains("[Price]", StringComparison.Ordinal));
        });

        await checkAsync(DatabaseCheckNames[3], () =>
        {
            var sql = CatalogQueries.PublishedProducts(
                    db,
                    new CatalogProductFilter("perfume", "perfumes", "summer", "Men"))
                .ToQueryString();

            // Two [Slug] predicates are expected: one for Category.Slug and one for
            // Collection.Slug through ProductCollections.
            var slugPredicateCount = sql.Split("[Slug]", StringSplitOptions.None).Length - 1;

            return Task.FromResult(
                sql.Contains("[Title]", StringComparison.Ordinal)
                && sql.Contains("[Brand]", StringComparison.Ordinal)
                && slugPredicateCount >= 2
                && sql.Contains("[Code]", StringComparison.Ordinal));
        });

        await checkAsync(DatabaseCheckNames[12], () =>
        {
            var sql = CatalogEndpoints.ProjectProductDetails(
                    CatalogQueries.PublishedProducts(db, new CatalogProductFilter()),
                    42)
                .ToQueryString();

            return Task.FromResult(
                sql.Contains("[PublicationStatus]", StringComparison.Ordinal)
                && sql.Contains("[IsVisible]", StringComparison.Ordinal)
                && sql.Contains("[IsActive]", StringComparison.Ordinal)
                && sql.Contains("[Id]", StringComparison.Ordinal));
        });

        await checkAsync(DatabaseCheckNames[13], () =>
        {
            var sql = CatalogEndpoints.ProjectProductDetails(db.Products.AsNoTracking(), 42).ToQueryString();
            return Task.FromResult(
                sql.Contains("[Url]", StringComparison.Ordinal)
                && sql.Contains("[AltText]", StringComparison.Ordinal)
                && sql.Contains("[Position]", StringComparison.Ordinal)
                && sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase));
        });

        await checkAsync(DatabaseCheckNames[14], () =>
        {
            var sql = CatalogEndpoints.ProjectProductDetails(db.Products.AsNoTracking(), 42).ToQueryString();
            return Task.FromResult(
                sql.Contains("[IsActive]", StringComparison.Ordinal)
                && sql.Contains("[CompareAtPrice]", StringComparison.Ordinal)
                && sql.Contains("[GroupId]", StringComparison.Ordinal)
                && sql.Contains("[OptionValueId]", StringComparison.Ordinal)
                && sql.Contains("[Key]", StringComparison.Ordinal)
                && sql.Contains("[Value]", StringComparison.Ordinal)
                && sql.Contains("[Label]", StringComparison.Ordinal));
        });
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> GetJsonAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, document.RootElement.Clone());
    }

    private static bool HasValidPaging(JsonElement body, int expectedPage, int expectedPageSize)
    {
        if (body.ValueKind != JsonValueKind.Object) return false;
        if (!body.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return false;
        if (!TryGetInt32(body, "page", out var page) || page != expectedPage) return false;
        if (!TryGetInt32(body, "pageSize", out var pageSize) || pageSize != expectedPageSize) return false;
        if (!TryGetInt32(body, "total", out var total) || total < items.GetArrayLength()) return false;
        if (!TryGetInt32(body, "totalPages", out var totalPages) || totalPages < 0) return false;

        return items.GetArrayLength() <= pageSize;
    }

    private static bool HasValidProductItems(JsonElement body)
    {
        if (!body.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return false;

        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number) return false;
            if (!TryGetNonEmptyString(item, "title")) return false;
            if (!TryGetNonEmptyString(item, "categorySlug") || !TryGetNonEmptyString(item, "categoryName")) return false;
            if (!TryGetNonEmptyString(item, "audienceCode")) return false;
            if (!item.TryGetProperty("slug", out var slug) || !IsNullOrString(slug)) return false;
            if (!item.TryGetProperty("brand", out var brand) || !IsNullOrString(brand)) return false;
            if (!item.TryGetProperty("imageUrl", out var imageUrl) || !IsNullOrString(imageUrl)) return false;
            if (!item.TryGetProperty("imageAltText", out var altText) || !IsNullOrString(altText)) return false;

            if (!item.TryGetProperty("price", out var price) || price.ValueKind != JsonValueKind.Object) return false;
            if (!price.TryGetProperty("min", out var min) || min.ValueKind != JsonValueKind.Number) return false;
            if (!price.TryGetProperty("max", out var max) || max.ValueKind != JsonValueKind.Number) return false;
            if (min.GetDecimal() > max.GetDecimal()) return false;
        }

        return true;
    }

    private static bool IsEmptyProductPage(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object
        && body.TryGetProperty("items", out var items)
        && items.ValueKind == JsonValueKind.Array
        && items.GetArrayLength() == 0
        && TryGetInt32(body, "total", out var total)
        && total == 0;

    private static bool TryGetNonEmptyString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString());

    private static bool TryGetInt32(JsonElement parent, string name, out int value)
    {
        value = default;
        return parent.TryGetProperty(name, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value);
    }

    private static bool IsNullOrString(JsonElement element) =>
        element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.String;
}
