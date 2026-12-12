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
        "AudienceCode", "AudienceId", "Brand", "CategoryId", "CategoryName", "CategorySlug",
        "CompareAtPrice", "CostPerItem", "Description", "HasVariants", "Id", "Images",
        "InventoryQuantity", "OptionGroups", "Price", "PrimaryImageUrl", "ProductImages", "PublicationStatus", "ReservedQuantity",
        "SeoDescription", "SeoHandle", "SeoTitle", "Tags", "Title", "Variants"
    ];

    private static readonly string[] UpdateRequestFields =
    [
        "AudienceId", "Brand", "CategoryId", "CompareAtPrice", "CostPerItem", "Description",
        "Images", "InventoryQuantity", "OptionGroups", "Price", "ProductImages", "PublicationStatus", "SeoDescription",
        "SeoHandle", "SeoTitle", "Tags", "Title", "Variants"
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

        // PATCH presence-aware merge + validation: pure, no database.
        await checkAsync("PATCH price-only preserves all omitted properties", () =>
        {
            var ok = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(),
                new AdminPatchProductRequest(Price: Optional<decimal>.Present(19.99m)),
                out var values,
                out var errors);

            return Task.FromResult(
                ok && errors.Count == 0 && values is not null
                && values.Price == 19.99m
                && values.Title == "Original"
                && values.CategoryId == 1
                && values.AudienceId == Kemra.Api.Models.AudienceIds.NotSpecified
                && values.CompareAtPrice == 11.00m
                && values.CostPerItem == 5.00m
                && values.Brand == "Original brand"
                && values.Description == "Original description"
                && values.SeoTitle == "Original SEO title"
                && values.SeoDescription == "Original SEO description"
                && values.SeoHandle == "original"
                && values.PublicationStatus == "draft"
                && values.Tags == "original");
        });

        await checkAsync("PATCH empty patch preserves all existing values", () =>
        {
            var ok = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(),
                new AdminPatchProductRequest(),
                out var values,
                out var errors);

            return Task.FromResult(
                ok && errors.Count == 0 && values is not null
                && values.Price == 10.00m && values.Title == "Original" && values.PublicationStatus == "draft"
                && values.CompareAtPrice == 11.00m && values.Brand == "Original brand" && values.SeoHandle == "original");
        });

        await checkAsync("PATCH omitted nullable field remains unchanged", () =>
        {
            var ok = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(),
                new AdminPatchProductRequest(Price: Optional<decimal>.Present(19.99m)),
                out var values,
                out _);

            return Task.FromResult(
                ok && values is not null
                && values.CompareAtPrice == 11.00m
                && values.CostPerItem == 5.00m
                && values.Brand == "Original brand"
                && values.SeoTitle == "Original SEO title"
                && values.SeoDescription == "Original SEO description"
                && values.SeoHandle == "original"
                && values.Tags == "original");
        });

        await checkAsync("PATCH explicit null clears every supported nullable field", () =>
        {
            var ok = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(),
                new AdminPatchProductRequest(
                    CompareAtPrice: Optional<decimal?>.PresentNull,
                    CostPerItem: Optional<decimal?>.PresentNull,
                    Brand: Optional<string>.PresentNull,
                    Description: Optional<string>.PresentNull,
                    SeoTitle: Optional<string>.PresentNull,
                    SeoDescription: Optional<string>.PresentNull,
                    SeoHandle: Optional<string>.PresentNull,
                    Tags: Optional<string>.PresentNull),
                out var values,
                out var errors);

            return Task.FromResult(
                ok && errors.Count == 0 && values is not null
                && values.CompareAtPrice is null
                && values.CostPerItem is null
                && values.Brand is null
                && values.Description is null
                && values.SeoTitle is null
                && values.SeoDescription is null
                && values.SeoHandle is null
                && values.Tags is null
                && values.Title == "Original" && values.Price == 10.00m); // required untouched
        });

        await checkAsync("PATCH explicit null on required Title is rejected", () =>
        {
            var ok = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(),
                new AdminPatchProductRequest(Title: Optional<string>.PresentNull),
                out _,
                out var errors);

            return Task.FromResult(!ok && errors.ContainsKey("title"));
        });

        await checkAsync("PATCH explicit null on required Price is rejected", () =>
        {
            var ok = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(),
                new AdminPatchProductRequest(Price: Optional<decimal>.PresentNull),
                out _,
                out var errors);

            return Task.FromResult(!ok && errors.ContainsKey("price"));
        });

        await checkAsync("PATCH explicit null on required CategoryId/AudienceId/PublicationStatus is rejected", () =>
        {
            var category = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(), new AdminPatchProductRequest(CategoryId: Optional<int>.PresentNull), out _, out var categoryErrors);
            var audience = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(), new AdminPatchProductRequest(AudienceId: Optional<int>.PresentNull), out _, out var audienceErrors);
            var status = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(), new AdminPatchProductRequest(PublicationStatus: Optional<string>.PresentNull), out _, out var statusErrors);

            return Task.FromResult(
                !category && categoryErrors.ContainsKey("categoryId")
                && !audience && audienceErrors.ContainsKey("audienceId")
                && !status && statusErrors.ContainsKey("publicationStatus"));
        });

        await checkAsync("PATCH invalid merged state is rejected", () =>
        {
            var negativePrice = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(), new AdminPatchProductRequest(Price: Optional<decimal>.Present(-1m)), out _, out var priceErrors);
            var blankTitle = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(), new AdminPatchProductRequest(Title: Optional<string>.Present(" ")), out _, out var titleErrors);

            return Task.FromResult(
                !negativePrice && priceErrors.ContainsKey("price")
                && !blankTitle && titleErrors.ContainsKey("title"));
        });

        await checkAsync("PATCH invalid CategoryId/AudienceId rejected at validation", () =>
        {
            var category = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(), new AdminPatchProductRequest(CategoryId: Optional<int>.Present(0)), out _, out var categoryErrors);
            var audience = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(), new AdminPatchProductRequest(AudienceId: Optional<int>.Present(-3)), out _, out var audienceErrors);

            return Task.FromResult(
                !category && categoryErrors.ContainsKey("categoryId")
                && !audience && audienceErrors.ContainsKey("audienceId"));
        });

        await checkAsync("PATCH invalid PublicationStatus is rejected", () =>
        {
            var ok = AdminCatalogEndpoints.TryApplyProductPatch(
                PatchBaseline(),
                new AdminPatchProductRequest(PublicationStatus: Optional<string>.Present("unlisted")),
                out _,
                out var errors);

            return Task.FromResult(!ok && errors.ContainsKey("publicationStatus"));
        });

        await checkAsync("PATCH request exposes only patchable fields; no Id/RowVersion/Source/SourceKey", () =>
        {
            var fields = FieldNames<AdminPatchProductRequest>();
            return Task.FromResult(
                !fields.Contains("Id") && !fields.Contains("RowVersion")
                && !fields.Contains("Source") && !fields.Contains("SourceKey")
                && fields.Contains("Title") && fields.Contains("Price") && fields.Contains("PublicationStatus"));
        });

        // Real System.Text.Json deserialization of Optional<T>: missing vs explicit null vs non-null.
        await checkAsync("Optional<T> STJ converter: missing->None, explicit null->PresentNull, value->Present", () =>
        {
            var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            jsonOptions.Converters.Add(new OptionalJsonConverterFactory());

            var empty = JsonSerializer.Deserialize<AdminPatchProductRequest>("{}", jsonOptions)!;

            var explicitNull = JsonSerializer.Deserialize<AdminPatchProductRequest>(
                "{\"categoryId\":null,\"price\":null,\"compareAtPrice\":null,\"brand\":null,\"publicationStatus\":null}",
                jsonOptions)!;

            var withValues = JsonSerializer.Deserialize<AdminPatchProductRequest>(
                "{\"categoryId\":3,\"price\":19.99,\"compareAtPrice\":1.5,\"brand\":\"b\",\"publicationStatus\":\"published\"}",
                jsonOptions)!;

            var intNull = JsonSerializer.Deserialize<Optional<int>>("null", jsonOptions);
            var intValue = JsonSerializer.Deserialize<Optional<int>>("7", jsonOptions);
            var nullableIntNull = JsonSerializer.Deserialize<Optional<int?>>("null", jsonOptions);
            var nullableIntValue = JsonSerializer.Deserialize<Optional<int?>>("7", jsonOptions);
            var decimalNull = JsonSerializer.Deserialize<Optional<decimal>>("null", jsonOptions);
            var decimalValue = JsonSerializer.Deserialize<Optional<decimal>>("7.5", jsonOptions);
            var nullableDecimalNull = JsonSerializer.Deserialize<Optional<decimal?>>("null", jsonOptions);
            var nullableDecimalValue = JsonSerializer.Deserialize<Optional<decimal?>>("7.5", jsonOptions);
            var stringNull = JsonSerializer.Deserialize<Optional<string>>("null", jsonOptions);
            var stringValue = JsonSerializer.Deserialize<Optional<string>>("\"x\"", jsonOptions);

            return Task.FromResult(
                // missing -> None
                !empty.CategoryId.IsPresent && !empty.Price.IsPresent && !empty.CompareAtPrice.IsPresent
                && !empty.Brand.IsPresent && !empty.PublicationStatus.IsPresent && !empty.Title.IsPresent
                // explicit null -> present-null (NOT 0/default), not "present value"
                && explicitNull.CategoryId.IsPresent && explicitNull.CategoryId.IsNull
                && explicitNull.Price.IsPresent && explicitNull.Price.IsNull
                && explicitNull.CompareAtPrice.IsPresent && explicitNull.CompareAtPrice.IsNull
                && explicitNull.Brand.IsPresent && explicitNull.Brand.IsNull
                && explicitNull.PublicationStatus.IsPresent && explicitNull.PublicationStatus.IsNull
                // non-null -> present-value
                && withValues.CategoryId.IsPresent && !withValues.CategoryId.IsNull && withValues.CategoryId.Value == 3
                && withValues.Price.IsPresent && !withValues.Price.IsNull && withValues.Price.Value == 19.99m
                && withValues.CompareAtPrice.IsPresent && !withValues.CompareAtPrice.IsNull && withValues.CompareAtPrice.Value == 1.5m
                && withValues.Brand.IsPresent && !withValues.Brand.IsNull && withValues.Brand.Value == "b"
                && withValues.PublicationStatus.IsPresent && !withValues.PublicationStatus.IsNull && withValues.PublicationStatus.Value == "published"
                // individual Optional<int> / <int?> / <decimal> / <decimal?> / <string>
                && intNull.IsPresent && intNull.IsNull && intValue.IsPresent && !intValue.IsNull && intValue.Value == 7
                && nullableIntNull.IsPresent && nullableIntNull.IsNull && nullableIntValue.IsPresent && !nullableIntValue.IsNull && nullableIntValue.Value == 7
                && decimalNull.IsPresent && decimalNull.IsNull && decimalValue.IsPresent && !decimalValue.IsNull && decimalValue.Value == 7.5m
                && nullableDecimalNull.IsPresent && nullableDecimalNull.IsNull && nullableDecimalValue.IsPresent && !nullableDecimalValue.IsNull && nullableDecimalValue.Value == 7.5m
                && stringNull.IsPresent && stringNull.IsNull && stringValue.IsPresent && !stringValue.IsNull && stringValue.Value == "x");
        });

        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("P2 routes are GET/PUT/PATCH/DELETE by id, Owner-guarded, CSRF-marked", () =>
            {
                var routeEndpoints = GetRouteEndpoints(app)
                    .Where(endpoint => endpoint.RoutePattern.RawText == AdminCatalogEndpoints.ProductByIdRoute)
                    .ToArray();
                var methods = routeEndpoints
                    .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                    .ToArray();

                return Task.FromResult(
                    routeEndpoints.Length == 4
                    && routeEndpoints.All(endpoint =>
                        endpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy == (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Any(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == true ? AdminPermissions.CatalogRead : AdminPermissions.CatalogWrite)
                        && endpoint.Metadata.GetMetadata<RequireCsrfMetadata>() is not null)
                    && methods.Count(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == 1
                    && methods.Count(method => string.Equals(method, "PUT", StringComparison.OrdinalIgnoreCase)) == 1
                    && methods.Count(method => string.Equals(method, "PATCH", StringComparison.OrdinalIgnoreCase)) == 1
                    && methods.Count(method => string.Equals(method, "DELETE", StringComparison.OrdinalIgnoreCase)) == 1);
            });

            await checkAsync("P2 OpenAPI exposes GET/PUT/PATCH/DELETE while preserving P1 and public catalog", async () =>
            {
                var response = await client.GetAsync("/openapi/v1.json");
                if (response.StatusCode != HttpStatusCode.OK) return false;

                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var root = document.RootElement;
                var paths = root.GetProperty("paths");
                var route = paths.GetProperty(AdminCatalogEndpoints.ProductByIdRoute);
                if (!route.TryGetProperty("get", out _)
                    || !route.TryGetProperty("put", out _)
                    || !route.TryGetProperty("patch", out var patchOperation)
                    || !route.TryGetProperty("delete", out _)
                    || !patchOperation.TryGetProperty("responses", out var patchResponses)
                    || !patchResponses.TryGetProperty("200", out _)
                    || !paths.TryGetProperty(AdminCatalogEndpoints.ProductsRoute, out _)
                    || !paths.TryGetProperty("/api/v1/catalog/products", out _)
                    || !paths.TryGetProperty("/api/v1/catalog/products/{id}", out _))
                {
                    return false;
                }

                if (!patchOperation.TryGetProperty("requestBody", out var requestBody)
                    || !requestBody.TryGetProperty("content", out var content)
                    || !content.TryGetProperty("application/json", out var jsonContent)
                    || !jsonContent.TryGetProperty("schema", out var schema))
                {
                    return false;
                }

                schema = ResolveOpenApiSchema(root, schema);
                if (!schema.TryGetProperty("type", out var schemaType)
                    || schemaType.ValueKind != JsonValueKind.String
                    || schemaType.GetString() != "object"
                    || !schema.TryGetProperty("properties", out var properties)
                    || properties.ValueKind != JsonValueKind.Object
                    || properties.EnumerateObject().Count() != 13)
                {
                    return false;
                }

                if (schema.TryGetProperty("required", out var required)
                    && required.ValueKind == JsonValueKind.Array
                    && required.GetArrayLength() != 0)
                {
                    return false;
                }

                var expectedTypes = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["title"] = "string",
                    ["price"] = "number",
                    ["categoryId"] = "integer",
                    ["audienceId"] = "integer",
                    ["publicationStatus"] = "string",
                    ["compareAtPrice"] = "number",
                    ["costPerItem"] = "number",
                    ["brand"] = "string",
                    ["description"] = "string",
                    ["seoTitle"] = "string",
                    ["seoDescription"] = "string",
                    ["seoHandle"] = "string",
                    ["tags"] = "string"
                };
                var clearableNames = new HashSet<string>(StringComparer.Ordinal)
                {
                    "compareAtPrice",
                    "costPerItem",
                    "brand",
                    "description",
                    "seoTitle",
                    "seoDescription",
                    "seoHandle",
                    "tags"
                };

                foreach (var (name, expectedType) in expectedTypes)
                {
                    if (!properties.TryGetProperty(name, out var property)
                        || !HasExpectedSchemaType(property, expectedType, clearableNames.Contains(name)))
                    {
                        return false;
                    }
                }

                return true;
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

            // PATCH security: short-circuit before any product query or save; no SQL.
            await checkAsync("PATCH anonymous request is rejected with 401", async () =>
            {
                using var request = CreatePatchRequest(route, new { price = 19.99m }, etag, csrfToken: null, role: null);
                var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("PATCH non-Owner request is rejected with 403", async () =>
            {
                using var request = CreatePatchRequest(route, new { price = 19.99m }, etag, csrfToken, "Viewer");
                var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("PATCH missing CSRF token is rejected with 400", async () =>
            {
                using var request = CreatePatchRequest(route, new { price = 19.99m }, etag, csrfToken: null, AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("PATCH invalid CSRF token is rejected with 400", async () =>
            {
                using var request = CreatePatchRequest(route, new { price = 19.99m }, etag, "not-the-token", AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("PATCH missing If-Match returns 428 before any query", async () =>
            {
                using var request = CreatePatchRequest(route, new { price = 19.99m }, ifMatch: null, csrfToken, AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == (HttpStatusCode)428;
            });

            await checkAsync("PATCH malformed If-Match returns 400 before any query", async () =>
            {
                using var request = CreatePatchRequest(route, new { price = 19.99m }, "not-an-etag", csrfToken, AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("PATCH weak If-Match is rejected with 400", async () =>
            {
                using var request = CreatePatchRequest(route, new { price = 19.99m }, "W/" + etag, csrfToken, AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("PATCH wildcard If-Match is rejected with 400", async () =>
            {
                using var request = CreatePatchRequest(route, new { price = 19.99m }, "*", csrfToken, AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });
        }, AdminCatalogEndpointChecks.ConfigureTestApp, null);
    }

    private static Kemra.Api.Models.Product PatchBaseline() =>
        new()
        {
            Id = 1,
            Title = "Original",
            CategoryId = 1,
            AudienceId = Kemra.Api.Models.AudienceIds.NotSpecified,
            Price = 10.00m,
            CompareAtPrice = 11.00m,
            CostPerItem = 5.00m,
            Brand = "Original brand",
            Description = "Original description",
            SeoTitle = "Original SEO title",
            SeoDescription = "Original SEO description",
            SeoHandle = "original",
            PublicationStatus = "draft",
            Tags = "original"
        };

    private static HttpRequestMessage CreatePatchRequest(
        string route,
        object body,
        string? ifMatch,
        string? csrfToken,
        string? role)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, route)
        {
            Content = JsonContent.Create(body)
        };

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

        return request;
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
            "fragrance",
            ["https://cdn.example.test/updated.jpg"],
            7);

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

    private static bool HasExpectedSchemaType(JsonElement property, string expectedType, bool allowsNull)
    {
        if (!property.TryGetProperty("type", out var type))
        {
            return false;
        }

        if (type.ValueKind == JsonValueKind.String)
        {
            if (!string.Equals(type.GetString(), expectedType, StringComparison.Ordinal))
            {
                return false;
            }

            var nullableFlag = property.TryGetProperty("nullable", out var nullable)
                && nullable.ValueKind == JsonValueKind.True;
            return nullableFlag == allowsNull;
        }

        if (type.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var hasExpectedType = false;
        var hasNullType = false;
        foreach (var item in type.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var value = item.GetString();
            if (string.Equals(value, expectedType, StringComparison.Ordinal))
            {
                hasExpectedType = true;
            }
            else if (string.Equals(value, "null", StringComparison.Ordinal))
            {
                hasNullType = true;
            }
            else
            {
                return false;
            }
        }

        return hasExpectedType && hasNullType == allowsNull;
    }

    private static JsonElement ResolveOpenApiSchema(JsonElement root, JsonElement schema)
    {
        const string referencePrefix = "#/components/schemas/";
        while (schema.ValueKind == JsonValueKind.Object
            && schema.TryGetProperty("$ref", out var reference)
            && reference.ValueKind == JsonValueKind.String)
        {
            var referencePath = reference.GetString();
            if (referencePath is null || !referencePath.StartsWith(referencePrefix, StringComparison.Ordinal))
            {
                return schema;
            }

            if (!root.TryGetProperty("components", out var components)
                || !components.TryGetProperty("schemas", out var schemas)
                || !schemas.TryGetProperty(referencePath[referencePrefix.Length..], out var resolved))
            {
                return schema;
            }

            schema = resolved;
        }

        return schema;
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
