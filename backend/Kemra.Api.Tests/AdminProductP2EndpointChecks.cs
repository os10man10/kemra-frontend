using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// No-DB checks for Admin Catalog P2. These tests prove DTO shape, pure validation, route
/// metadata, authorization, CSRF and ETag syntax/matching. They do not prove SQL saving,
/// deletion safety against live rows, or EF concurrency against a real SQL Server.
/// </summary>
public static class AdminProductP2EndpointChecks
{
    private static readonly string[] DetailFields =
    [
        "AudienceId", "Brand", "CategoryId", "CompareAtPrice", "CostPerItem", "Description",
        "Id", "Price", "PublicationStatus", "SeoDescription", "SeoHandle", "SeoTitle", "Tags",
        "Title"
    ];

    private static readonly string[] UpdateRequestFields =
    [
        "AudienceId", "Brand", "CategoryId", "CompareAtPrice", "CostPerItem", "Description",
        "Price", "PublicationStatus", "SeoDescription", "SeoHandle", "SeoTitle", "Tags", "Title"
    ];

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        await checkAsync("P2 product detail DTO has no RowVersion, Source, SourceKey or EF navigation", () =>
            Task.FromResult(FieldNames<AdminProductDetailDto>().SequenceEqual(DetailFields, StringComparer.Ordinal)));

        await checkAsync("P2 update DTO is full replacement and cannot bind Id, Source, SourceKey or RowVersion", () =>
            Task.FromResult(FieldNames<AdminUpdateProductRequest>().SequenceEqual(UpdateRequestFields, StringComparer.Ordinal)));

        await checkAsync("P2 update reuses P1 validation and normalization", () =>
        {
            var ok = AdminCatalogEndpoints.TryValidateProductUpdate(ValidUpdate(), out var values, out var errors);
            return Task.FromResult(
                ok && errors.Count == 0 && values is not null
                && values.Title == "Updated product"
                && values.AudienceId == AudienceIds.NotSpecified
                && values.PublicationStatus == "draft");
        });

        await checkAsync("P2 update rejects invalid payload and unlisted publication status", () =>
        {
            var invalid = AdminCatalogEndpoints.TryValidateProductUpdate(
                ValidUpdate() with { Title = " ", Price = -1m }, out _, out var invalidErrors);
            var unlisted = AdminCatalogEndpoints.TryValidateProductUpdate(
                ValidUpdate() with { PublicationStatus = "unlisted" }, out _, out var unlistedErrors);

            return Task.FromResult(
                !invalid && invalidErrors.ContainsKey("title") && invalidErrors.ContainsKey("price")
                && !unlisted && unlistedErrors.ContainsKey("publicationStatus"));
        });

        await checkAsync("P2 update rejects missing payload", () =>
        {
            var missing = AdminCatalogEndpoints.TryValidateProductUpdate(null, out _, out var errors);
            return Task.FromResult(!missing && errors.ContainsKey("request"));
        });

        await checkAsync("P2 ETag is strong quoted base64 SQL Server rowversion", () =>
        {
            var rowVersion = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
            var etag = AdminCatalogEndpoints.FormatProductTag(rowVersion);
            return Task.FromResult(
                etag == "\"" + Convert.ToBase64String(rowVersion) + "\""
                && !etag.StartsWith("W/", StringComparison.Ordinal)
                && etag.StartsWith('"') && etag.EndsWith('"'));
        });

        await checkAsync("P2 If-Match requires a specific current strong ETag and rejects missing wildcard weak and stale", () =>
        {
            var rowVersion = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
            var current = AdminCatalogEndpoints.FormatProductTag(rowVersion);

            var missing = Context();
            var wildcard = Context("*");
            var wildcardQuoted = Context("\"*\"");
            var weak = Context("W/" + current);
            var stale = Context("\"AAAAAAAAAAA=\"");
            var match = Context(current);
            var list = Context("\"AAAAAAAAAAA=\", " + current);

            return Task.FromResult(
                AdminCatalogEndpoints.ValidateIfMatchSyntax(missing) == AdminCatalogEndpoints.IfMatchResult.Missing
                && AdminCatalogEndpoints.ValidateIfMatchSyntax(wildcard) == AdminCatalogEndpoints.IfMatchResult.Invalid
                && AdminCatalogEndpoints.ValidateIfMatchSyntax(wildcardQuoted) == AdminCatalogEndpoints.IfMatchResult.Invalid
                && AdminCatalogEndpoints.ValidateIfMatchSyntax(weak) == AdminCatalogEndpoints.IfMatchResult.Invalid
                && AdminCatalogEndpoints.CheckIfMatch(stale, rowVersion) == AdminCatalogEndpoints.IfMatchResult.Mismatch
                && AdminCatalogEndpoints.CheckIfMatch(match, rowVersion) == AdminCatalogEndpoints.IfMatchResult.Match
                && AdminCatalogEndpoints.CheckIfMatch(list, rowVersion) == AdminCatalogEndpoints.IfMatchResult.Match
                && AdminCatalogEndpoints.CheckIfMatch(match, null) == AdminCatalogEndpoints.IfMatchResult.Mismatch);
        });

        await checkAsync("P2 If-Match rejects malformed header", () =>
        {
            var malformed = Context("not-an-etag");
            return Task.FromResult(
                AdminCatalogEndpoints.ValidateIfMatchSyntax(malformed) == AdminCatalogEndpoints.IfMatchResult.Invalid);
        });

        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("P2 routes are GET/PUT/DELETE by id, Owner-guarded, CSRF-marked, no PATCH", () =>
            {
                var routeEndpoints = GetRouteEndpoints(app)
                    .Where(endpoint => endpoint.RoutePattern.RawText == AdminCatalogEndpoints.ProductByIdRoute)
                    .ToArray();
                var methods = routeEndpoints
                    .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                    .ToArray();

                return Task.FromResult(
                    routeEndpoints.Length == 3
                    && routeEndpoints.All(endpoint =>
                        endpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy == AdminPolicies.OwnerOnly
                        && endpoint.Metadata.GetMetadata<RequireCsrfMetadata>() is not null)
                    && methods.Count(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == 1
                    && methods.Count(method => string.Equals(method, "PUT", StringComparison.OrdinalIgnoreCase)) == 1
                    && methods.Count(method => string.Equals(method, "DELETE", StringComparison.OrdinalIgnoreCase)) == 1
                    && !methods.Contains("PATCH", StringComparer.OrdinalIgnoreCase));
            });

            await checkAsync("P2 OpenAPI exposes GET/PUT/DELETE and no PATCH while preserving P1 and public catalog", async () =>
            {
                var response = await client.GetAsync("/openapi/v1.json");
                if (response.StatusCode != HttpStatusCode.OK) return false;

                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var paths = document.RootElement.GetProperty("paths");
                var route = paths.GetProperty(AdminCatalogEndpoints.ProductByIdRoute);
                return route.TryGetProperty("get", out _)
                    && route.TryGetProperty("put", out _)
                    && route.TryGetProperty("delete", out _)
                    && !route.TryGetProperty("patch", out _)
                    && paths.TryGetProperty(AdminCatalogEndpoints.ProductsRoute, out _)
                    && paths.TryGetProperty("/api/v1/catalog/products", out _)
                    && paths.TryGetProperty("/api/v1/catalog/products/{id}", out _);
            });
        }, null, null);

        // These short-circuit before any product query or save and therefore require no SQL.
        await withAppAsync("Development", async (app, client) =>
        {
            using var csrfClient = CreateCookieClient(client);
            var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);
            var etag = AdminCatalogEndpoints.FormatProductTag(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            var route = AdminCatalogEndpoints.ProductsRoute + "/1";

            await checkAsync("P2 anonymous GET is rejected with 401 without a database", async () =>
                (await client.GetAsync(route)).StatusCode == HttpStatusCode.Unauthorized);

            await checkAsync("P2 non-Owner GET is rejected with 403 without a database", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, route);
                request.Headers.Add(TestAuthHandler.RoleHeader, "Viewer");
                var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("P2 anonymous PUT is rejected with 401 without a database", async () =>
            {
                using var request = CreatePutRequest(route, ValidUpdate(), etag, csrfToken: null, role: null);
                var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("P2 non-Owner PUT is rejected with 403 without a database", async () =>
            {
                using var request = CreatePutRequest(route, ValidUpdate(), etag, csrfToken, "Viewer");
                var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("P2 anonymous DELETE is rejected with 401 without a database", async () =>
            {
                using var request = CreateDeleteRequest(route, etag, csrfToken: null, role: null);
                var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("P2 non-Owner DELETE is rejected with 403 without a database", async () =>
            {
                using var request = CreateDeleteRequest(route, etag, csrfToken, "Viewer");
                var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("P2 PUT without CSRF is rejected with 400 before any query or save", async () =>
            {
                using var request = CreatePutRequest(route, ValidUpdate(), etag, csrfToken: null, role: AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("P2 PUT with wrong CSRF is rejected with 400 before any query or save", async () =>
            {
                using var request = CreatePutRequest(route, ValidUpdate(), etag, "not-the-token", AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("P2 DELETE without CSRF is rejected with 400 before any query or delete", async () =>
            {
                using var request = CreateDeleteRequest(route, etag, csrfToken: null, role: AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("P2 DELETE with wrong CSRF is rejected with 400 before any query or delete", async () =>
            {
                using var request = CreateDeleteRequest(route, etag, "not-the-token", AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("P2 PUT missing If-Match is rejected with 428 before any query", async () =>
            {
                using var request = CreatePutRequest(route, ValidUpdate(), ifMatch: null, csrfToken, AdminRoles.Owner);
                // CSRF requires the antiforgery cookie from csrfClient; otherwise 400 short-circuits first.
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == (HttpStatusCode)428;
            });

            await checkAsync("P2 PUT wildcard If-Match is rejected with 400 before any query", async () =>
            {
                using var request = CreatePutRequest(route, ValidUpdate(), "*", csrfToken, AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("P2 PUT invalid product is rejected with 400 before If-Match database use", async () =>
            {
                using var request = CreatePutRequest(
                    route, ValidUpdate() with { PublicationStatus = "unlisted" }, etag, csrfToken, AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("P2 DELETE missing If-Match is rejected with 428 before any query", async () =>
            {
                using var request = CreateDeleteRequest(route, ifMatch: null, csrfToken, AdminRoles.Owner);
                // CSRF requires the antiforgery cookie from csrfClient; otherwise 400 short-circuits first.
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == (HttpStatusCode)428;
            });

            await checkAsync("P2 DELETE wildcard If-Match is rejected with 400 before any query", async () =>
            {
                using var request = CreateDeleteRequest(route, "*", csrfToken, AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });
        }, AdminCatalogEndpointChecks.ConfigureTestApp, null);
    }

    private static AdminUpdateProductRequest ValidUpdate() =>
        new(
            "Updated product",
            1,
            null,
            12.50m,
            null,
            null,
            "Brand",
            "Description",
            null,
            null,
            "updated-product",
            null,
            "fragrance");

    private static HttpRequest Context(string? ifMatch = null)
    {
        var context = new DefaultHttpContext();
        if (ifMatch is not null)
        {
            context.Request.Headers.IfMatch = ifMatch;
        }

        return context.Request;
    }

    private static HttpRequestMessage CreatePutRequest(
        string route,
        AdminUpdateProductRequest body,
        string? ifMatch,
        string? csrfToken,
        string? role)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, route) { Content = JsonContent.Create(body) };
        AddHeaders(request, ifMatch, csrfToken, role);
        return request;
    }

    private static HttpRequestMessage CreateDeleteRequest(
        string route,
        string? ifMatch,
        string? csrfToken,
        string? role)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, route);
        AddHeaders(request, ifMatch, csrfToken, role);
        return request;
    }

    private static void AddHeaders(HttpRequestMessage request, string? ifMatch, string? csrfToken, string? role)
    {
        if (!string.IsNullOrWhiteSpace(ifMatch))
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (!string.IsNullOrWhiteSpace(csrfToken))
        {
            request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        }

        if (!string.IsNullOrWhiteSpace(role))
        {
            request.Headers.Add(TestAuthHandler.RoleHeader, role);
        }
    }

    private static string[] FieldNames<T>() =>
        typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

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
