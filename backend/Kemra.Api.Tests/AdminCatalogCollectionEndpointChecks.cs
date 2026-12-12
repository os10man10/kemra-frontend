using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Checks for the admin collections slice. Authorization, CSRF, DTO, validation and query
/// checks never open a connection. SQL-backed checks require the dedicated test connection
/// whose server, database and integrated authentication match the Product P2 gate; no database
/// is created, deleted or modified outside that explicit opt-in, and no connection string is
/// printed.
/// </summary>
public static class AdminCatalogCollectionEndpointChecks
{
    // Explicit opt-in for this slice only. ConnectionStrings__Kemra alone never enables it.
    private const string TestConnectionSetting = "KEMRA_ADMIN_CATALOG_TEST_CONNECTION";
    private const string DocumentedTestDatabase = "Kemra_Phase1_MSSQLSrv_20261211_SEC2605E";

    // Same strict server identity required by the Product P2 SQL gate. The database name alone
    // is never enough to enable SQL-backed checks.
    private const string RequiredDataSource = "DESKTOP-OJ3U2B4";

    private static readonly string[] DtoFields =
    [
        "Description", "HomeEnabled", "Id", "ImageMediaAssetId", "ImageUrl", "Name", "NavigationEnabled", "Position", "Slug"
    ];

    private static readonly string[] JsonFields =
    [
        "description", "homeEnabled", "id", "imageMediaAssetId", "imageUrl", "name", "navigationEnabled", "position", "slug"
    ];

    private static readonly string[] RequestFields =
    [
        "Description", "HomeEnabled", "ImageMediaAssetId", "Name", "NavigationEnabled", "Position", "Slug"
    ];

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync,
        bool runSql = false)
    {
        var generalConnectionPresent = !string.IsNullOrWhiteSpace(
            Environment.GetEnvironmentVariable("ConnectionStrings__Kemra"));
        var plan = runSql
            ? ResolveSqlTestPlan(generalConnectionPresent, Environment.GetEnvironmentVariable(TestConnectionSetting))
            : SqlTestPlan.Skip(generalConnectionPresent, "SQL checks require an explicit SQL-only selector.");

        await checkAsync(
            "ConnectionStrings__Kemra alone does not enable the collection SQL test", () =>
            {
                var generalOnly = ResolveSqlTestPlan(
                    generalConnectionPresent: true, dedicatedConnection: null);
                return Task.FromResult(
                    generalOnly.GeneralConnectionPresent
                    && !generalOnly.ShouldRun
                    && generalOnly.SkipReason.Contains(TestConnectionSetting, StringComparison.Ordinal));
            });

        await checkAsync("collection SQL gate skips an invalid dedicated setting without connecting", () =>
        {
            var invalid = ResolveSqlTestPlan(true, "definitely-not-a-connection-string");
            return Task.FromResult(
                !invalid.ShouldRun
                && invalid.SkipReason.Contains("not a valid SQL connection setting", StringComparison.Ordinal));
        });

        await checkAsync("collection SQL gate skips a missing dedicated setting without connecting", () =>
        {
            var missing = ResolveSqlTestPlan(generalConnectionPresent: false, dedicatedConnection: null);
            return Task.FromResult(
                !missing.ShouldRun
                && missing.SkipReason.Contains(TestConnectionSetting, StringComparison.Ordinal));
        });

        await checkAsync("collection SQL gate skips a non-documented database without connecting", () =>
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = RequiredDataSource,
                InitialCatalog = "NotTheDocumentedTestDatabase",
                IntegratedSecurity = true
            };
            var other = ResolveSqlTestPlan(true, builder.ConnectionString);
            return Task.FromResult(
                !other.ShouldRun
                && other.SkipReason.Contains("approved isolated verification database", StringComparison.Ordinal));
        });

        await checkAsync("collection SQL gate rejects (local) as the SQL Server instance without connecting", () =>
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = "(local)",
                InitialCatalog = DocumentedTestDatabase,
                IntegratedSecurity = true
            };
            var plan = ResolveSqlTestPlan(true, builder.ConnectionString);
            return Task.FromResult(
                !plan.ShouldRun
                && plan.SkipReason.Contains($"DataSource must be {RequiredDataSource}", StringComparison.Ordinal));
        });

        await checkAsync("collection SQL gate rejects an unexpected SQL Server instance without connecting", () =>
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = "UNEXPECTED-SQL-SERVER",
                InitialCatalog = DocumentedTestDatabase,
                IntegratedSecurity = true
            };
            var plan = ResolveSqlTestPlan(true, builder.ConnectionString);
            return Task.FromResult(
                !plan.ShouldRun
                && plan.SkipReason.Contains($"DataSource must be {RequiredDataSource}", StringComparison.Ordinal));
        });

        await checkAsync("collection SQL gate rejects IntegratedSecurity=false without connecting", () =>
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = RequiredDataSource,
                InitialCatalog = DocumentedTestDatabase,
                IntegratedSecurity = false,
                Encrypt = SqlConnectionEncryptOption.Mandatory,
                TrustServerCertificate = false
            };
            var plan = ResolveSqlTestPlan(true, builder.ConnectionString);
            return Task.FromResult(
                !plan.ShouldRun
                && plan.SkipReason.Contains("IntegratedSecurity must be true", StringComparison.Ordinal));
        });

        await checkAsync("collection SQL gate rejects SQL authentication credentials without connecting", () =>
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = RequiredDataSource,
                InitialCatalog = DocumentedTestDatabase,
                IntegratedSecurity = false,
                UserID = "sa",
                Password = "secret",
                Encrypt = SqlConnectionEncryptOption.Mandatory,
                TrustServerCertificate = false
            };
            var plan = ResolveSqlTestPlan(true, builder.ConnectionString);
            return Task.FromResult(
                !plan.ShouldRun
                && (plan.SkipReason.Contains("IntegratedSecurity must be true", StringComparison.Ordinal)
                    || plan.SkipReason.Contains("SQL authentication credentials must not be supplied", StringComparison.Ordinal)));
        });

        await checkAsync("collection SQL gate rejects Encrypt=False without connecting", () =>
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = RequiredDataSource,
                InitialCatalog = DocumentedTestDatabase,
                IntegratedSecurity = true,
                Encrypt = SqlConnectionEncryptOption.Optional,
                TrustServerCertificate = false
            };
            var plan = ResolveSqlTestPlan(true, builder.ConnectionString);
            return Task.FromResult(
                !plan.ShouldRun
                && plan.SkipReason.Contains("Encrypt must be true", StringComparison.Ordinal));
        });

        await checkAsync("collection SQL gate rejects TrustServerCertificate=True without connecting", () =>
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = RequiredDataSource,
                InitialCatalog = DocumentedTestDatabase,
                IntegratedSecurity = true,
                Encrypt = SqlConnectionEncryptOption.Mandatory,
                TrustServerCertificate = true
            };
            var plan = ResolveSqlTestPlan(true, builder.ConnectionString);
            return Task.FromResult(
                !plan.ShouldRun
                && plan.SkipReason.Contains("TrustServerCertificate must be false", StringComparison.Ordinal));
        });

        await checkAsync(
            "collection SQL gate accepts the documented server, database and integrated security without connecting",
            () =>
            {
                var builder = new SqlConnectionStringBuilder
                {
                    DataSource = RequiredDataSource,
                    InitialCatalog = DocumentedTestDatabase,
                    IntegratedSecurity = true,
                    Encrypt = SqlConnectionEncryptOption.Mandatory,
                    TrustServerCertificate = false
                };
                var accepted = ResolveSqlTestPlan(true, builder.ConnectionString);
                return Task.FromResult(accepted.ShouldRun && accepted.ConnectionString is not null);
            });

        await checkAsync("admin collection DTO exposes only the six model fields", () =>
        {
            var actual = typeof(AdminCollectionListItemDto).GetProperties()
                .Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            return Task.FromResult(actual.SequenceEqual(Sorted(DtoFields)));
        });

        await checkAsync("admin collection requests expose only whitelisted writable fields", () =>
        {
            var create = typeof(AdminCreateCollectionRequest).GetProperties()
                .Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            var update = typeof(AdminUpdateCollectionRequest).GetProperties()
                .Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            return Task.FromResult(
                create.SequenceEqual(Sorted(RequestFields))
                && update.SequenceEqual(Sorted(RequestFields))
                && !create.Contains("Id")
                && !update.Contains("Id"));
        });

        await checkAsync("admin collection validation accepts a normalised create payload with defaults", () =>
        {
            var accepted = AdminCatalogEndpoints.TryValidateCollectionCreate(
                new AdminCreateCollectionRequest("  Summer-Sale ", "  Summer Sale  ", 4, null, null),
                out var values,
                out var errors);

            return Task.FromResult(
                accepted
                && errors.Count == 0
                && values == new AdminCollectionValues("summer-sale", "Summer Sale", 4, true, true));
        });

        await checkAsync("admin collection validation rejects invalid create payloads", () =>
        {
            AdminCreateCollectionRequest?[] invalid =
            [
                null,
                new(null, "Name", 0, true, true),
                new("Bad Slug!", "Name", 0, true, true),
                new("-slug", "Name", 0, true, true),
                new("slug", " ", 0, true, true),
                new("slug", new string('x', AdminCatalogEndpoints.CollectionNameMaxLength + 1), 0, true, true),
                new("slug", "Name", -1, true, true)
            ];

            return Task.FromResult(invalid.All(request =>
                !AdminCatalogEndpoints.TryValidateCollectionCreate(request, out var values, out var errors)
                && values is null
                && errors.Count > 0));
        });

        await checkAsync("admin collection validation accepts an explicit PUT payload", () =>
        {
            var accepted = AdminCatalogEndpoints.TryValidateCollectionUpdate(
                new AdminUpdateCollectionRequest(" summer-sale ", " Summer Sale ", 9, false, true),
                out var values,
                out var errors);

            return Task.FromResult(
                accepted
                && errors.Count == 0
                && values == new AdminCollectionValues("summer-sale", "Summer Sale", 9, false, true));
        });

        await checkAsync("admin collection validation rejects invalid PUT payloads and missing flags", () =>
        {
            AdminUpdateCollectionRequest?[] invalid =
            [
                null,
                new(null, "Name", 0, true, true),
                new("Bad Slug!", "Name", 0, true, true),
                new("slug", " ", 0, true, true),
                new("slug", new string('x', AdminCatalogEndpoints.CollectionSlugMaxLength + 1), 0, true, true),
                new("slug", "Name", -1, true, true)
            ];

            var allRejected = invalid.All(request =>
                !AdminCatalogEndpoints.TryValidateCollectionUpdate(request, out var values, out var errors)
                && values is null
                && errors.Count > 0);

            AdminCatalogEndpoints.TryValidateCollectionUpdate(
                new("slug", "Name", 0, null, true), out _, out var missingNavigation);
            AdminCatalogEndpoints.TryValidateCollectionUpdate(
                new("slug", "Name", 0, false, null), out _, out var missingHome);

            return Task.FromResult(
                allRejected
                && missingNavigation.ContainsKey("navigationEnabled")
                && missingHome.ContainsKey("homeEnabled"));
        });

        await checkAsync("admin collection projection is ordered by position then Id and returns DTOs only", () =>
        {
            var options = new DbContextOptionsBuilder<KemraDbContext>().UseSqlServer("Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;").Options;
            using var db = new KemraDbContext(options);
            var query = AdminCatalogEndpoints.ProjectCollections(db.Collections.AsNoTracking());
            var expression = query.Expression.ToString();

            return Task.FromResult(
                query.ElementType == typeof(AdminCollectionListItemDto)
                && expression.Contains("AsNoTracking", StringComparison.Ordinal)
                && expression.Contains("OrderBy", StringComparison.Ordinal)
                && expression.Contains("ThenBy", StringComparison.Ordinal)
                && expression.Contains("Position", StringComparison.Ordinal)
                && expression.Contains("NavigationEnabled", StringComparison.Ordinal)
                && expression.Contains("HomeEnabled", StringComparison.Ordinal));
        });

        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("admin collections routes are GET/POST with Owner policy and CSRF marker", () =>
            {
                var routeEndpoints = GetRouteEndpoints(app)
                    .Where(endpoint => endpoint.RoutePattern.RawText == AdminCatalogEndpoints.CollectionsRoute)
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

            await checkAsync("admin collection by-id routes are PUT/DELETE with Owner policy and CSRF marker", () =>
            {
                var routeEndpoints = GetRouteEndpoints(app)
                    .Where(endpoint => endpoint.RoutePattern.RawText == AdminCatalogEndpoints.CollectionByIdRoute)
                    .ToArray();
                var methods = routeEndpoints
                    .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                    .ToArray();

                return Task.FromResult(
                    routeEndpoints.Length == 2
                    && routeEndpoints.All(endpoint =>
                        endpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy == (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Any(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == true ? AdminPermissions.CatalogRead : AdminPermissions.CatalogWrite)
                        && endpoint.Metadata.GetMetadata<RequireCsrfMetadata>() is not null)
                    && methods.Count(method => string.Equals(method, "PUT", StringComparison.OrdinalIgnoreCase)) == 1
                    && methods.Count(method => string.Equals(method, "DELETE", StringComparison.OrdinalIgnoreCase)) == 1);
            });

            await checkAsync("OpenAPI exposes admin collection routes without changing public catalog paths", async () =>
            {
                var response = await client.GetAsync("/openapi/v1.json");
                if (response.StatusCode != HttpStatusCode.OK) return false;

                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                return document.RootElement.TryGetProperty("paths", out var paths)
                    && paths.TryGetProperty(AdminCatalogEndpoints.CollectionsRoute, out var route)
                    && route.TryGetProperty("get", out _)
                    && route.TryGetProperty("post", out _)
                    && paths.TryGetProperty(AdminCatalogEndpoints.CollectionByIdRoute, out var byIdRoute)
                    && byIdRoute.TryGetProperty("put", out _)
                    && byIdRoute.TryGetProperty("delete", out _)
                    && paths.TryGetProperty("/api/v1/catalog/categories", out _)
                    && paths.TryGetProperty("/api/v1/catalog/products", out _);
            });
        }, null, null);

        // Authorization and CSRF rejections short-circuit before any query or save.
        await withAppAsync("Development", async (app, client) =>
        {
            using var csrfClient = CreateCookieClient(client);
            var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);

            await checkAsync("anonymous admin collections request is rejected with 401 without a database", async () =>
            {
                var response = await client.GetAsync(AdminCatalogEndpoints.CollectionsRoute);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("non-Owner admin collections request is rejected with 403 without a database", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, AdminCatalogEndpoints.CollectionsRoute);
                request.Headers.Add(TestAuthHandler.RoleHeader, "Viewer");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("anonymous admin collection create is rejected with 401 without a database", async () =>
            {
                using var request = CreateCollectionRequest(HttpMethod.Post, null, ValidCollectionCreateRequest());
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("non-Owner admin collection create is rejected with 403 without a database", async () =>
            {
                using var request = CreateCollectionRequest(
                    HttpMethod.Post, null, ValidCollectionCreateRequest(), "Viewer");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("invalid admin collection create input is rejected with 400 before any save", async () =>
            {
                using var request = CreateCollectionRequest(
                    HttpMethod.Post,
                    null,
                    new AdminCreateCollectionRequest("Bad Slug!", "Name", -1, null, null),
                    AdminRoles.Owner,
                    csrfToken);
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();

                return response.StatusCode == HttpStatusCode.BadRequest
                    && !body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("admin collection create without a CSRF token is rejected with 400 before any save", async () =>
            {
                using var request = CreateCollectionRequest(
                    HttpMethod.Post, null, ValidCollectionCreateRequest(), AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("admin collection create with a wrong CSRF token is rejected with 400 before any save", async () =>
            {
                using var request = CreateCollectionRequest(
                    HttpMethod.Post, null, ValidCollectionCreateRequest(), AdminRoles.Owner, "wrong-token");
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("anonymous admin collection update is rejected with 401 without a database", async () =>
            {
                using var request = CreateCollectionRequest(
                    HttpMethod.Put, 1, ValidCollectionUpdateRequest());
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("non-Owner admin collection update is rejected with 403 without a database", async () =>
            {
                using var request = CreateCollectionRequest(
                    HttpMethod.Put, 1, ValidCollectionUpdateRequest(), "Viewer");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("invalid admin collection update input is rejected with 400 before any lookup", async () =>
            {
                using var request = CreateCollectionRequest(
                    HttpMethod.Put,
                    1,
                    new AdminUpdateCollectionRequest("Bad Slug!", "Name", -1, null, null),
                    AdminRoles.Owner,
                    csrfToken);
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();

                return response.StatusCode == HttpStatusCode.BadRequest
                    && !body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("admin collection update without a CSRF token is rejected with 400 before any lookup", async () =>
            {
                using var request = CreateCollectionRequest(
                    HttpMethod.Put, 1, ValidCollectionUpdateRequest(), AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("admin collection update with a wrong CSRF token is rejected with 400 before any lookup", async () =>
            {
                using var request = CreateCollectionRequest(
                    HttpMethod.Put, 1, ValidCollectionUpdateRequest(), AdminRoles.Owner, "wrong-token");
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("anonymous admin collection delete is rejected with 401 without a database", async () =>
            {
                using var request = CreateCollectionRequest(HttpMethod.Delete, 1, null);
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("non-Owner admin collection delete is rejected with 403 without a database", async () =>
            {
                using var request = CreateCollectionRequest(HttpMethod.Delete, 1, null, "Viewer");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("admin collection delete without a CSRF token is rejected with 400 before any lookup", async () =>
            {
                using var request = CreateCollectionRequest(
                    HttpMethod.Delete, 1, null, AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("admin collection delete with a wrong CSRF token is rejected with 400 before any lookup", async () =>
            {
                using var request = CreateCollectionRequest(
                    HttpMethod.Delete, 1, null, AdminRoles.Owner, "wrong-token");
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });
        }, AdminCatalogEndpointChecks.ConfigureTestApp, null);

        if (runSql)
        {
            await RunSqlIntegrationChecksAsync(checkAsync, withAppAsync, plan);
        }
    }

    /// <summary>
    /// Runs only the SQL-backed Collection integration checks. Used by the dedicated
    /// admin-collection-sql suite selector; the default full suite continues to run RunAsync.
    /// </summary>
    public static async Task RunSqlAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        var generalConnectionPresent = !string.IsNullOrWhiteSpace(
            Environment.GetEnvironmentVariable("ConnectionStrings__Kemra"));
        var plan = ResolveSqlTestPlan(
            generalConnectionPresent,
            Environment.GetEnvironmentVariable(TestConnectionSetting));
        await RunSqlIntegrationChecksAsync(checkAsync, withAppAsync, plan);
    }

    private static async Task RunSqlIntegrationChecksAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync,
        SqlTestPlan plan)
    {
        if (plan.ShouldRun)
        {
            string[] appArgs = [$"--ConnectionStrings:Kemra={plan.ConnectionString}"];
            await withAppAsync("Development", async (app, client) =>
            {
                using var csrfClient = CreateCookieClient(client);
                var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);
                int? createdId = null;
                int? otherId = null;
                int? bannerId = null;
                int? mediaAssetId = null;

                try
                {
                    await checkAsync("Owner admin collections request returns whitelisted DTOs in order on SQL", async () =>
                    {
                        using var request = new HttpRequestMessage(
                            HttpMethod.Get, AdminCatalogEndpoints.CollectionsRoute);
                        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        var response = await client.SendAsync(request);
                        if (response.StatusCode != HttpStatusCode.OK) return false;

                        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                        if (document.RootElement.ValueKind != JsonValueKind.Array) return false;

                        var ordered = new List<(int Position, int Id)>();
                        foreach (var item in document.RootElement.EnumerateArray())
                        {
                            var names = item.EnumerateObject()
                                .Select(property => property.Name)
                                .OrderBy(name => name, StringComparer.Ordinal)
                                .ToArray();
                            if (!names.SequenceEqual(Sorted(JsonFields))) return false;
                            if (!item.TryGetProperty("id", out var id) || !id.TryGetInt32(out _)) return false;
                            if (!TryGetNonEmptyString(item, "slug") || !TryGetNonEmptyString(item, "name")) return false;
                            if (!item.TryGetProperty("position", out var position)
                                || !position.TryGetInt32(out var value)
                                || value < 0) return false;

                            foreach (var flag in new[] { "navigationEnabled", "homeEnabled" })
                            {
                                if (!item.TryGetProperty(flag, out var toggle)
                                    || (toggle.ValueKind != JsonValueKind.True && toggle.ValueKind != JsonValueKind.False))
                                {
                                    return false;
                                }
                            }

                            ordered.Add((value, id.GetInt32()));
                        }

                        return ordered.SequenceEqual(
                            ordered.OrderBy(item => item.Position).ThenBy(item => item.Id));
                    });

                    var slug = $"smoke-collection-{Guid.NewGuid():N}";
                    var createBody = new AdminCreateCollectionRequest(slug, "Smoke collection", 0, null, null);

                    await checkAsync("Owner admin collection create returns 201 with whitelisted fields on SQL", async () =>
                    {
                        using var request = CreateCollectionRequest(
                            HttpMethod.Post, null, createBody, AdminRoles.Owner, csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                        if (response.StatusCode != HttpStatusCode.Created) return false;

                        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                        var payload = document.RootElement;
                        if (payload.ValueKind != JsonValueKind.Object) return false;

                        var names = payload.EnumerateObject()
                            .Select(property => property.Name)
                            .OrderBy(name => name, StringComparer.Ordinal)
                            .ToArray();
                        if (!names.SequenceEqual(Sorted(JsonFields))
                            || !payload.TryGetProperty("id", out var id)
                            || !id.TryGetInt32(out var value)
                            || value <= 0
                            || !TryGetNonEmptyString(payload, "slug")
                            || !string.Equals(payload.GetProperty("slug").GetString(), slug, StringComparison.Ordinal)
                            || payload.GetProperty("navigationEnabled").ValueKind != JsonValueKind.True
                            || payload.GetProperty("homeEnabled").ValueKind != JsonValueKind.True)
                        {
                            return false;
                        }

                        createdId = value;
                        return true;
                    });

                    await checkAsync("duplicate admin collection slug returns a generic 409 on SQL", async () =>
                    {
                        using var request = CreateCollectionRequest(
                            HttpMethod.Post, null, createBody, AdminRoles.Owner, csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        var body = await response.Content.ReadAsStringAsync();
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                        return response.StatusCode == HttpStatusCode.Conflict
                            && body.Contains("409", StringComparison.Ordinal)
                            && !ContainsServerDetails(body);
                    });

                    if (createdId is null) return;

                    var updatedSlug = $"smoke-updated-{Guid.NewGuid():N}";
                    await checkAsync("Owner admin collection PUT returns 200 with whitelisted fields on SQL", async () =>
                    {
                        using var request = CreateCollectionRequest(
                            HttpMethod.Put,
                            createdId.Value,
                            new AdminUpdateCollectionRequest(updatedSlug, "Updated smoke collection", 7, false, true),
                            AdminRoles.Owner,
                            csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                        if (response.StatusCode != HttpStatusCode.OK) return false;

                        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                        var payload = document.RootElement;
                        if (payload.ValueKind != JsonValueKind.Object) return false;

                        var names = payload.EnumerateObject()
                            .Select(property => property.Name)
                            .OrderBy(name => name, StringComparer.Ordinal)
                            .ToArray();
                        return names.SequenceEqual(Sorted(JsonFields))
                            && payload.TryGetProperty("id", out var id)
                            && id.TryGetInt32(out var value)
                            && value == createdId.Value
                            && string.Equals(payload.GetProperty("slug").GetString(), updatedSlug, StringComparison.Ordinal)
                            && payload.GetProperty("position").GetInt32() == 7
                            && payload.GetProperty("navigationEnabled").ValueKind == JsonValueKind.False
                            && payload.GetProperty("homeEnabled").ValueKind == JsonValueKind.True;
                    });

                    var otherSlug = $"smoke-other-{Guid.NewGuid():N}";
                    await checkAsync("Owner creates a second collection for the PUT conflict check on SQL", async () =>
                    {
                        using var request = CreateCollectionRequest(
                            HttpMethod.Post,
                            null,
                            new AdminCreateCollectionRequest(otherSlug, "Other smoke collection", 1, true, true),
                            AdminRoles.Owner,
                            csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        if (response.StatusCode != HttpStatusCode.Created) return false;

                        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                        if (!document.RootElement.TryGetProperty("id", out var id)
                            || !id.TryGetInt32(out var value)
                            || value <= 0)
                        {
                            return false;
                        }

                        otherId = value;
                        return true;
                    });

                    if (otherId is null) return;

                    await checkAsync("duplicate slug on collection PUT returns a generic 409 on SQL", async () =>
                    {
                        using var request = CreateCollectionRequest(
                            HttpMethod.Put,
                            createdId.Value,
                            new AdminUpdateCollectionRequest(otherSlug, "Conflict", 2, true, true),
                            AdminRoles.Owner,
                            csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        var body = await response.Content.ReadAsStringAsync();
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                        return response.StatusCode == HttpStatusCode.Conflict
                            && body.Contains("409", StringComparison.Ordinal)
                            && !ContainsServerDetails(body);
                    });

                    await checkAsync("PUT a missing collection returns a generic 404 on SQL", async () =>
                    {
                        using var request = CreateCollectionRequest(
                            HttpMethod.Put, int.MaxValue, ValidCollectionUpdateRequest(), AdminRoles.Owner, csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        var body = await response.Content.ReadAsStringAsync();
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                        return response.StatusCode == HttpStatusCode.NotFound
                            && body.Contains("404", StringComparison.Ordinal)
                            && !ContainsServerDetails(body);
                    });

                    await checkAsync("DELETE a collection linked by a banner returns a generic 409 on SQL", async () =>
                    {
                        using (var scope = app.Services.CreateScope())
                        {
                            var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                            var assetKey = $"smoke-collection-banner-{Guid.NewGuid():N}";
                            var media = new MediaAsset
                            {
                                StorageProvider = "Smoke",
                                StorageKey = assetKey,
                                Url = $"https://example.invalid/{assetKey}",
                                Kind = "Image",
                                MimeType = "image/png",
                                Bytes = 1,
                                Checksum = assetKey,
                                CreatedAt = DateTimeOffset.UtcNow
                            };
                            db.MediaAssets.Add(media);
                            await db.SaveChangesAsync();
                            mediaAssetId = media.Id;

                            var banner = new Banner
                            {
                                Title = "Smoke collection banner",
                                CtaLabel = "Smoke",
                                MediaAssetId = media.Id,
                                CollectionId = createdId.Value,
                                Position = 0,
                                IsVisible = false
                            };
                            db.Banners.Add(banner);
                            await db.SaveChangesAsync();
                            bannerId = banner.Id;
                        }

                        using var request = CreateCollectionRequest(
                            HttpMethod.Delete, createdId.Value, null, AdminRoles.Owner, csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        var body = await response.Content.ReadAsStringAsync();
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                        return response.StatusCode == HttpStatusCode.Conflict
                            && body.Contains("409", StringComparison.Ordinal)
                            && !ContainsServerDetails(body);
                    });

                    await checkAsync("DELETE an unlinked collection returns 204 on SQL", async () =>
                    {
                        if (bannerId is not null)
                        {
                            using var scope = app.Services.CreateScope();
                            var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                            var banner = await db.Banners.FindAsync(new object[] { bannerId.Value });
                            if (banner is not null)
                            {
                                db.Banners.Remove(banner);
                                await db.SaveChangesAsync();
                            }

                            bannerId = null;
                        }

                        using var request = CreateCollectionRequest(
                            HttpMethod.Delete, createdId.Value, null, AdminRoles.Owner, csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                        if (response.StatusCode != HttpStatusCode.NoContent) return false;

                        createdId = null;
                        return true;
                    });

                    await checkAsync("DELETE a missing collection returns a generic 404 on SQL", async () =>
                    {
                        using var request = CreateCollectionRequest(
                            HttpMethod.Delete, int.MaxValue, null, AdminRoles.Owner, csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        var body = await response.Content.ReadAsStringAsync();
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                        return response.StatusCode == HttpStatusCode.NotFound
                            && body.Contains("404", StringComparison.Ordinal)
                            && !ContainsServerDetails(body);
                    });
                }
                finally
                {
                    Exception? cleanupException = null;
                    try
                    {
                        if (bannerId is not null || mediaAssetId is not null
                            || createdId is not null || otherId is not null)
                        {
                            using var scope = app.Services.CreateScope();
                            var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();

                            if (bannerId is not null)
                            {
                                var banner = await db.Banners.FindAsync(new object[] { bannerId.Value });
                                if (banner is not null) db.Banners.Remove(banner);
                            }

                            var ids = new[] { createdId, otherId }
                                .Where(id => id.HasValue)
                                .Select(id => id!.Value)
                                .ToArray();
                            if (ids.Length > 0)
                            {
                                var leftovers = await db.Collections
                                    .Where(collection => ids.Contains(collection.Id))
                                    .ToListAsync();
                                if (leftovers.Count > 0) db.Collections.RemoveRange(leftovers);
                            }

                            if (mediaAssetId is not null)
                            {
                                var media = await db.MediaAssets.FindAsync(new object[] { mediaAssetId.Value });
                                if (media is not null) db.MediaAssets.Remove(media);
                            }

                            await db.SaveChangesAsync();
                        }
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }

                    if (cleanupException is not null)
                    {
                        // Product P2 convention: keep the cleanup failure visible without
                        // replacing the check failures that already ran above.
                        await checkAsync("test-owned collection cleanup does not fail after SQL checks", () =>
                            Task.FromException<bool>(new InvalidOperationException(
                                "Test-owned cleanup failed after collection SQL checks." +
                                Environment.NewLine + "Cleanup exception: " + cleanupException,
                                cleanupException)));
                    }
                }
            }, AdminCatalogEndpointChecks.ConfigureTestApp, appArgs);
        }
        else
        {
            Console.WriteLine(
                $"SKIP  Owner admin collection SQL 200/201/204/409/404 checks: {plan.SkipReason}. " +
                "Successful save, update, delete, duplicate-slug 409, in-use 409 and 404 are not verified.");
        }
    }

    /// <summary>
    /// Decides whether the SQL-backed collection checks may run. Presence of the general
    /// connection string is recorded but never used to enable them. The dedicated setting must
    /// name the documented test database on the required server with integrated security; these
    /// values are parsed without opening a connection.
    /// </summary>
    private static SqlTestPlan ResolveSqlTestPlan(
        bool generalConnectionPresent,
        string? dedicatedConnection)
    {
        var result = SqlTestConnectionGate.Evaluate(dedicatedConnection);
        return result.IsAccepted
            ? SqlTestPlan.Run(generalConnectionPresent, result.ConnectionString!)
            : SqlTestPlan.Skip(generalConnectionPresent, result.Reason);
    }

    private sealed record SqlTestPlan(
        bool GeneralConnectionPresent,
        bool ShouldRun,
        string? ConnectionString,
        string SkipReason)
    {
        public static SqlTestPlan Run(bool generalConnectionPresent, string connectionString) =>
            new(generalConnectionPresent, true, connectionString, string.Empty);

        public static SqlTestPlan Skip(bool generalConnectionPresent, string reason) =>
            new(generalConnectionPresent, false, null, reason);
    }

    private static AdminCreateCollectionRequest ValidCollectionCreateRequest() =>
        new("valid-collection", "Valid collection", 0, null, null);

    private static AdminUpdateCollectionRequest ValidCollectionUpdateRequest() =>
        new("valid-collection", "Valid collection", 0, false, true);

    private static HttpRequestMessage CreateCollectionRequest(
        HttpMethod method,
        int? id,
        object? body,
        string? role = null,
        string? csrfToken = null)
    {
        var path = id.HasValue
            ? $"{AdminCatalogEndpoints.CollectionsRoute}/{id.Value}"
            : AdminCatalogEndpoints.CollectionsRoute;
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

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

    private static bool ContainsServerDetails(string body) =>
        body.Contains("SqlException", StringComparison.OrdinalIgnoreCase)
        || body.Contains("ConnectionString", StringComparison.OrdinalIgnoreCase)
        || body.Contains("stack trace", StringComparison.OrdinalIgnoreCase)
        || body.Contains("password", StringComparison.OrdinalIgnoreCase);

    private static RouteEndpoint[] GetRouteEndpoints(WebApplication app) =>
        app.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToArray();

    private static string[] Sorted(string[] values) =>
        values.OrderBy(value => value, StringComparer.Ordinal).ToArray();

    private static bool TryGetNonEmptyString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString());
}
