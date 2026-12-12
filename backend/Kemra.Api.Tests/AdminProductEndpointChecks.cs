using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Checks for the admin product list/create slice. DTO, validation, route metadata,
/// authorization and CSRF checks never open a connection. No SQL-backed happy-path check is
/// enabled here: migrations are not applied and no test database is created or modified.
/// </summary>
public static class AdminProductEndpointChecks
{
    private static readonly string[] ListItemFields =
    [
        "AudienceCode", "AudienceId", "Brand", "CategoryId", "CategoryName", "CategorySlug",
        "CompareAtPrice", "CostPerItem", "HasVariants", "Id", "InventoryETag", "InventoryQuantity", "Price",
        "PrimaryImageUrl", "PublicationStatus", "ReservedQuantity", "SeoHandle", "Tags", "Title", "Variants"
    ];

    private static readonly string[] RequestFields =
    [
        "AudienceId", "Brand", "CategoryId", "CompareAtPrice", "CostPerItem", "Description",
        "Images", "InventoryQuantity", "OptionGroups", "Price", "ProductImages", "PublicationStatus", "SeoDescription",
        "SeoHandle", "SeoTitle", "Tags", "Title", "Variants"
    ];

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        await checkAsync("admin product list DTO exposes only flat whitelisted fields", () =>
            Task.FromResult(FieldNames<AdminProductListItemDto>().SequenceEqual(ListItemFields, StringComparer.Ordinal)));

        await checkAsync("admin product paging enforces a bounded default and maximum", () =>
        {
            var defaults = AdminProductQueries.NormalizePaging(0, 0);
            var maximum = AdminProductQueries.NormalizePaging(int.MaxValue, int.MaxValue);
            return Task.FromResult(
                defaults == (1, AdminProductQueries.DefaultPageSize)
                && maximum.PageSize == AdminProductQueries.MaxPageSize
                && maximum.Page <= int.MaxValue / AdminProductQueries.MaxPageSize);
        });

        await checkAsync("admin product create request exposes only whitelisted writable fields", () =>
            Task.FromResult(FieldNames<AdminCreateProductRequest>().SequenceEqual(RequestFields, StringComparer.Ordinal)));

        await checkAsync("admin product query orders newest-first and projection returns DTOs only", () =>
        {
            var expression = AdminCatalogEndpoints
                .ProjectAdminProducts(AdminProductQueries.BuildListQuery(
                    new List<Kemra.Api.Models.Product>().AsQueryable(), null, null))
                .Expression
                .ToString();

            return Task.FromResult(
                expression.Contains("OrderByDescending", StringComparison.Ordinal)
                && expression.Contains("PublicationStatus", StringComparison.Ordinal)
                && !expression.Contains("RowVersion", StringComparison.Ordinal)
                && !expression.Contains("SourceKey", StringComparison.Ordinal));
        });

        await checkAsync("admin product validation accepts a normalised create payload with the draft default", () =>
        {
            var ok = AdminCatalogEndpoints.TryValidateProductCreate(ValidRequest(), out var values, out var errors);
            return Task.FromResult(
                ok && errors.Count == 0 && values is not null
                && values.PublicationStatus == "draft"
                && values.AudienceId == Kemra.Api.Models.AudienceIds.NotSpecified
                && values.Title == "Valid product");
        });

        await checkAsync("admin product validation accepts published and archived and rejects unlisted", () =>
        {
            var published = AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { PublicationStatus = "published" }, out _, out var publishedErrors);
            var archived = AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { PublicationStatus = "archived" }, out _, out var archivedErrors);
            var unlisted = AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { PublicationStatus = "unlisted" }, out _, out var unlistedErrors);

            return Task.FromResult(
                published && publishedErrors.Count == 0
                && archived && archivedErrors.Count == 0
                && !unlisted && unlistedErrors.ContainsKey("publicationStatus"));
        });

        await checkAsync("published sale readiness rejects missing image, missing inventory and non-positive price", () =>
        {
            AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { PublicationStatus = "published" }, out var values, out _);
            if (values is null) return Task.FromResult(false);

            var missingImage = AdminCatalogEndpoints.TryValidateProductSaleReadiness(
                values, [], values.InventoryQuantity, 0, out var imageErrors);
            var missingInventory = AdminCatalogEndpoints.TryValidateProductSaleReadiness(
                values, values.Images ?? [], null, 0, out var inventoryErrors);
            var zeroPrice = AdminCatalogEndpoints.TryValidateProductSaleReadiness(
                values with { Price = 0m }, values.Images ?? [], values.InventoryQuantity, 0, out var priceErrors);
            var valid = AdminCatalogEndpoints.TryValidateProductSaleReadiness(
                values, values.Images ?? [], values.InventoryQuantity, 0, out var validErrors);

            return Task.FromResult(
                !missingImage && imageErrors.ContainsKey("images")
                && !missingInventory && inventoryErrors.ContainsKey("inventoryQuantity")
                && !zeroPrice && priceErrors.ContainsKey("price")
                && valid && validErrors.Count == 0);
        });

        await checkAsync("draft sale readiness allows an incomplete product", () =>
        {
            AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { PublicationStatus = "draft", Description = null, Price = 0m },
                out var values,
                out _);
            return Task.FromResult(values is not null
                && AdminCatalogEndpoints.TryValidateProductSaleReadiness(values, [], null, 0, out var errors)
                && errors.Count == 0);
        });

        await checkAsync("admin product validation rejects unsafe image URLs and negative inventory", () =>
        {
            var dataUrl = AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { Images = ["data:image/png;base64,AAAA"] }, out _, out var dataErrors);
            var negativeInventory = AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { InventoryQuantity = -1 }, out _, out var inventoryErrors);

            return Task.FromResult(
                !dataUrl && dataErrors.ContainsKey("images")
                && !negativeInventory && inventoryErrors.ContainsKey("inventoryQuantity"));
        });

        await checkAsync("admin product validation sanitizes rich text and rejects markup-only descriptions", () =>
        {
            var sanitized = AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { Description = "<p>Hello <strong>world</strong><script>alert(1)</script></p>" },
                out var values,
                out _);
            var empty = AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { Description = "<p><br /></p>" }, out _, out var emptyErrors);

            return Task.FromResult(
                sanitized && values?.Description == "<p>Hello <strong>world</strong>alert(1)</p>"
                && !empty && emptyErrors.ContainsKey("description"));
        });

        await checkAsync("admin product validation rejects empty title, negative price and long SEO handle", () =>
        {
            var emptyTitle = AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { Title = "   " }, out _, out var titleErrors);
            var negativePrice = AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { Price = -1m }, out _, out var priceErrors);
            var longHandle = AdminCatalogEndpoints.TryValidateProductCreate(
                ValidRequest() with { SeoHandle = new string('x', 257) }, out _, out var handleErrors);

            return Task.FromResult(
                !emptyTitle && titleErrors.ContainsKey("title")
                && !negativePrice && priceErrors.ContainsKey("price")
                && !longHandle && handleErrors.ContainsKey("seoHandle"));
        });

        await checkAsync("admin product validation rejects a missing payload", () =>
        {
            var missing = AdminCatalogEndpoints.TryValidateProductCreate(null, out _, out var errors);
            return Task.FromResult(!missing && errors.ContainsKey("request"));
        });

        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("admin product routes are GET/POST with Owner policy and CSRF marker", () =>
            {
                var routeEndpoints = GetRouteEndpoints(app)
                    .Where(endpoint => endpoint.RoutePattern.RawText == AdminCatalogEndpoints.ProductsRoute)
                    .ToArray();
                var methods = routeEndpoints
                    .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                    .ToArray();

                return Task.FromResult(
                    routeEndpoints.Length == 2
                    && routeEndpoints.All(endpoint =>
                        endpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy == (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Any(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == true ? AdminPermissions.CatalogRead : AdminPermissions.CatalogWrite)
                        && endpoint.Metadata.GetMetadata<RequireCsrfMetadata>() is not null)
                    && methods.Count(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == 1
                    && methods.Count(method => string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase)) == 1);
            });

            await checkAsync("OpenAPI exposes the admin product routes without changing public catalog paths", async () =>
            {
                var response = await client.GetAsync("/openapi/v1.json");
                if (response.StatusCode != HttpStatusCode.OK) return false;

                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                return document.RootElement.TryGetProperty("paths", out var paths)
                    && paths.TryGetProperty(AdminCatalogEndpoints.ProductsRoute, out var route)
                    && route.TryGetProperty("get", out _)
                    && route.TryGetProperty("post", out _)
                    && paths.TryGetProperty("/api/v1/catalog/products", out _)
                    && paths.TryGetProperty("/api/v1/catalog/categories", out _);
            });
        }, null, null);

        // Authorization and CSRF rejections short-circuit before any query or save, so these
        // checks need no connection string and never touch a database.
        await withAppAsync("Development", async (app, client) =>
        {
            using var csrfClient = CreateCookieClient(client);
            var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);

            await checkAsync("anonymous admin product list is rejected with 401 without a database", async () =>
            {
                var response = await client.GetAsync(AdminCatalogEndpoints.ProductsRoute);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("non-Owner admin product list is rejected with 403 without a database", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, AdminCatalogEndpoints.ProductsRoute);
                request.Headers.Add(TestAuthHandler.RoleHeader, "Viewer");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("anonymous admin product create is rejected with 401 without a database", async () =>
            {
                using var request = CreatePostRequest(ValidRequest());
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("non-Owner admin product create is rejected with 403 without a database", async () =>
            {
                using var request = CreatePostRequest(ValidRequest(), "Viewer", csrfToken);
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("admin product create without a CSRF token is rejected with 400 before any save", async () =>
            {
                using var request = CreatePostRequest(ValidRequest(), AdminRoles.Owner);
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("admin product create with a wrong CSRF token is rejected with 400 before any save", async () =>
            {
                using var request = CreatePostRequest(ValidRequest(), AdminRoles.Owner, "not-the-token");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("invalid admin product create input is rejected with 400 before any save", async () =>
            {
                using var request = CreatePostRequest(
                    ValidRequest() with { Title = string.Empty, PublicationStatus = "unlisted" },
                    AdminRoles.Owner,
                    csrfToken);
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.BadRequest;
            });
        }, AdminCatalogEndpointChecks.ConfigureTestApp, null);
    }

    private static AdminCreateProductRequest ValidRequest() =>
        new("Valid product", 1, null, 10m, null, null, "Valid brand", "Valid description",
            null, null, "valid-product", null, "fragrance",
            ["https://cdn.example.test/product.jpg"], 5);

    private static string[] FieldNames<T>() =>
        typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    private static HttpRequestMessage CreatePostRequest(
        AdminCreateProductRequest body,
        string? role = null,
        string? csrfToken = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, AdminCatalogEndpoints.ProductsRoute)
        {
            Content = JsonContent.Create(body)
        };

        if (!string.IsNullOrWhiteSpace(role))
        {
            request.Headers.Add(TestAuthHandler.RoleHeader, role);
        }

        if (!string.IsNullOrWhiteSpace(csrfToken))
        {
            request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        }

        return request;
    }

    private static HttpClient CreateCookieClient(HttpClient client) =>
        new(new HttpClientHandler
        {
            UseCookies = true,
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        })
        {
            BaseAddress = client.BaseAddress
        };

    private static async Task<string> GetCsrfTokenAsync(HttpClient client, string? role = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.CsrfRoute);
        if (!string.IsNullOrWhiteSpace(role))
        {
            request.Headers.Add(TestAuthHandler.RoleHeader, role);
        }

        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        return payload?.Token ?? string.Empty;
    }

    private static RouteEndpoint[] GetRouteEndpoints(WebApplication app) =>
        app.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToArray();
}
