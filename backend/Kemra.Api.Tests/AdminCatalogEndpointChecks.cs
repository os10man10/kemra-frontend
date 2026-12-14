using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Kemra.Api.Tests;

/// <summary>
/// Checks for the admin catalog read, create, update and delete slices. Authorization, CSRF,
/// DTO, validation and query-shape checks never open a connection. The SQL-backed checks require a
/// dedicated test connection whose server, database and integrated authentication match the
/// Product P2 gate; the shared ConnectionStrings__Kemra setting alone never enables them. No
/// database is created, deleted or modified here.
/// </summary>
public static class AdminCatalogEndpointChecks
{
    private const string OwnerProbeRoute = "/__smoke/admin-catalog-owner-probe";

    // Explicit opt-in for this slice only. It is not the general ConnectionStrings__Kemra
    // setting, and it is never written to a file or printed.
    private const string TestConnectionSetting = "KEMRA_ADMIN_CATALOG_TEST_CONNECTION";

    // Documented in docs/BACKEND_ROADMAP.md and backend/README.md as the only separate test
    // database used for schema verification. If it is not configured, the SQL check skips.
    private const string DocumentedTestDatabase = "Kemra_Phase1_MSSQLSrv_20261211_SEC2605E";

    // Same strict server identity required by the Product P2 SQL gate. The database name alone
    // is never enough to enable SQL-backed checks.
    private const string RequiredDataSource = "DESKTOP-OJ3U2B4";

    private static readonly string[] DtoFields =
    [
        "Description", "Id", "ImageMediaAssetId", "ImageUrl", "IsComingSoon", "IsVisible", "Name", "ParentId", "Position", "ShowOnHome", "Slug"
    ];

    private static readonly string[] JsonFields =
    [
        "description", "id", "imageMediaAssetId", "imageUrl", "isComingSoon", "isVisible", "name", "parentId", "position", "showOnHome", "slug"
    ];

    private static readonly string[] CreateRequestFields =
    [
        "Description", "ImageMediaAssetId", "IsComingSoon", "IsVisible", "Name", "ParentId", "Position", "ShowOnHome", "Slug"
    ];

    private static readonly string[] UpdateRequestFields =
    [
        "Description", "ImageMediaAssetId", "IsComingSoon", "IsVisible", "Name", "ParentId", "Position", "ShowOnHome", "Slug"
    ];

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Action<IServiceCollection>?, Task> withAppAsync,
        bool runSql = false)
    {
        // The general connection string is read only to prove it is not an enable flag.
        var generalConnectionPresent = !string.IsNullOrWhiteSpace(
            Environment.GetEnvironmentVariable("ConnectionStrings__Kemra"));
        var plan = runSql
            ? ResolveSqlTestPlan(generalConnectionPresent, Environment.GetEnvironmentVariable(TestConnectionSetting))
            : SqlTestPlan.Skip(generalConnectionPresent, "SQL checks require an explicit SQL-only selector.");

        await checkAsync(
            "ConnectionStrings__Kemra alone does not enable the admin catalog SQL test; missing test setting skips it", () =>
            {
                var generalOnly = ResolveSqlTestPlan(generalConnectionPresent: true, dedicatedConnection: null);
                return Task.FromResult(
                    generalOnly.GeneralConnectionPresent
                    && !generalOnly.ShouldRun
                    && generalOnly.SkipReason.Contains(TestConnectionSetting, StringComparison.Ordinal));
            });

        await checkAsync("SQL gate skips an invalid dedicated connection setting without connecting", () =>
        {
            var plan = ResolveSqlTestPlan(
                generalConnectionPresent: true,
                dedicatedConnection: "definitely-not-a-connection-string");
            return Task.FromResult(
                !plan.ShouldRun
                && plan.SkipReason.Contains("not a valid SQL connection setting", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate skips a missing dedicated connection setting without connecting", () =>
        {
            var plan = ResolveSqlTestPlan(generalConnectionPresent: false, dedicatedConnection: null);
            return Task.FromResult(
                !plan.ShouldRun
                && plan.SkipReason.Contains(TestConnectionSetting, StringComparison.Ordinal));
        });

        await checkAsync("SQL gate skips a dedicated connection naming a non-documented database", () =>
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = RequiredDataSource,
                InitialCatalog = "NotTheDocumentedTestDatabase",
                IntegratedSecurity = true
            };
            var plan = ResolveSqlTestPlan(true, builder.ConnectionString);
            return Task.FromResult(
                !plan.ShouldRun
                && plan.SkipReason.Contains("approved isolated verification database", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects (local) as the SQL Server instance without connecting", () =>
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

        await checkAsync("SQL gate rejects an unexpected SQL Server instance without connecting", () =>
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

        await checkAsync("SQL gate rejects IntegratedSecurity=false without connecting", () =>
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

        await checkAsync("SQL gate rejects SQL authentication credentials without connecting", () =>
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

        await checkAsync("SQL gate rejects Encrypt=False without connecting", () =>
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

        await checkAsync("SQL gate rejects TrustServerCertificate=True without connecting", () =>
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
            "SQL gate accepts the documented server, database and integrated security without connecting",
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
                var plan = ResolveSqlTestPlan(true, builder.ConnectionString);
                return Task.FromResult(plan.ShouldRun && plan.ConnectionString is not null);
            });

        await checkAsync("category DELETE keeps shared DbContext operations sequential (no Task.WhenAll)", () =>
        {
            var source = File.ReadAllText(AdminCatalogEndpointsSourcePath());
            var handler = ExtractCategoryDeleteHandler(source);
            return Task.FromResult(
                handler.Length > 0
                && !handler.Contains("Task.WhenAll", StringComparison.Ordinal)
                && handler.Contains("if (hasBanners)", StringComparison.Ordinal)
                && handler.Contains("if (hasProducts && !reassignProducts)", StringComparison.Ordinal)
                && handler.Contains("if (hasCollections && !reassignProducts)", StringComparison.Ordinal));
        });

        await checkAsync("category DELETE maps SQL foreign-key violation 547 to CategoryInUse", () =>
        {
            var source = File.ReadAllText(AdminCatalogEndpointsSourcePath());
            var handler = ExtractCategoryDeleteHandler(source);
            return Task.FromResult(
                AdminCatalogEndpoints.ForeignKeyViolationErrorNumber == 547
                && handler.Contains("catch (DbUpdateException exception) when (IsForeignKeyViolation(exception))", StringComparison.Ordinal)
                && handler.Contains("return CategoryInUse();", StringComparison.Ordinal)
                && handler.Contains("catch (SqlException sqlException) when (sqlException.Number == ForeignKeyViolationErrorNumber)", StringComparison.Ordinal)
                && handler.Contains("catch (DbUpdateException)", StringComparison.Ordinal));
        });

        await checkAsync("K-2: every category and collection mutation adds exactly one audit row in its handler", () =>
        {
            var source = File.ReadAllText(AdminCatalogEndpointsSourcePath());
            string[] actions =
            [
                "\"category.created\"", "\"category.updated\"", "\"category.deleted\"",
                "\"collection.created\"", "\"collection.updated\"", "\"collection.deleted\"",
                "\"collection.products_updated\""
            ];
            return Task.FromResult(actions.All(action =>
                source.Split(action).Length == 2));
        });

        await checkAsync("K-2: AddAdminAudit requires a non-null actor (int) and attributes resolved actors without CustomerId", () =>
        {
            var actorParameter = typeof(AdminCatalogEndpoints)
                .GetMethod(nameof(AdminCatalogEndpoints.AddAdminAudit))!
                .GetParameters().Single(parameter => parameter.Name == "actorId");
            var options = new DbContextOptionsBuilder<KemraDbContext>()
                .UseSqlServer("Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;")
                .Options;
            using var db = new KemraDbContext(options);
            AdminCatalogEndpoints.AddAdminAudit(db, 42, Guid.NewGuid().ToString(),
                "category.created", "Category", "7", null, new { Slug = "x" }, null, DateTimeOffset.UtcNow);
            var row = db.AuditLogs.Local.SingleOrDefault();
            return Task.FromResult(actorParameter.ParameterType == typeof(int) && row is not null
                && row.ActorKind == "Admin" && row.AdminUserId == 42 && row.CustomerId is null
                && row.Action == "category.created" && row.EntityType == "Category" && row.EntityId == "7");
        });

        await checkAsync("K-2: verified actor resolution returns the seeded user id and null for unknown actors (in-memory, no connection)", async () =>
        {
            var options = new DbContextOptionsBuilder<KemraDbContext>()
                .UseInMemoryDatabase("k2-actor-resolution-" + Guid.NewGuid().ToString("N"))
                .Options;
            await using var db = new KemraDbContext(options);
            var seeded = new ApplicationUser
            {
                UserName = $"k2-resolve-{Guid.NewGuid():N}@example.test",
                Email = $"k2-resolve-{Guid.NewGuid():N}@example.test",
                EmailConfirmed = true
            };
            db.Users.Add(seeded);
            await db.SaveChangesAsync();
            HttpContext ContextFor(int userId) => new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "TestAdmin"))
            };
            var resolved = await AdminCatalogEndpoints.ResolveExistingActorIdAsync(db, ContextFor(seeded.Id), CancellationToken.None);
            var unknown = await AdminCatalogEndpoints.ResolveExistingActorIdAsync(db, ContextFor(seeded.Id + 999), CancellationToken.None);
            var anonymous = await AdminCatalogEndpoints.ResolveExistingActorIdAsync(db, new DefaultHttpContext(), CancellationToken.None);
            return resolved == seeded.Id && unknown is null && anonymous is null;
        });

        await checkAsync("K-2/L3: verified actor resolution returns null (no throw) when verification fails with a non-DbException", async () =>
        {
            var options = new DbContextOptionsBuilder<KemraDbContext>()
                .UseInMemoryDatabase("k2-verified-resolution-failure-" + Guid.NewGuid().ToString("N"))
                .Options;
            var db = new KemraDbContext(options);
            await db.DisposeAsync();
            var method = typeof(AdminCatalogEndpoints).GetMethod(
                "ResolveVerifiedActorIdAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var task = (Task<int?>)method.Invoke(null, [db, new DefaultHttpContext(), CancellationToken.None])!;
            return await task is null;
        });

        await checkAsync("K-2: audit persistence failure in the same SaveChanges prevents the mutation from committing (in-memory interceptor)", async () =>
        {
            var databaseName = "k2-audit-failure-" + Guid.NewGuid().ToString("N");
            var options = new DbContextOptionsBuilder<KemraDbContext>()
                .UseInMemoryDatabase(databaseName)
                .AddInterceptors(new ThrowOnAuditSaveInterceptor())
                .Options;
            await using (var db = new KemraDbContext(options))
            {
                db.Discounts.Add(new Discount
                {
                    Code = "K2FAIL", DiscountType = "percentage", Value = 10m,
                    MinimumSubtotal = 0m, IsActive = true
                });
                AdminCatalogEndpoints.AddAdminAudit(db, 42, Guid.NewGuid().ToString(),
                    "discount.created", "Discount", "K2FAIL", null, new { Code = "K2FAIL" }, null, DateTimeOffset.UtcNow);
                var threw = false;
                try { await db.SaveChangesAsync(); }
                catch (DbUpdateException) { threw = true; }
                if (!threw) return false;
            }
            var verifyOptions = new DbContextOptionsBuilder<KemraDbContext>()
                .UseInMemoryDatabase(databaseName)
                .Options;
            await using var verify = new KemraDbContext(verifyOptions);
            return await verify.Discounts.CountAsync() == 0 && await verify.AuditLogs.CountAsync() == 0;
        });

        await checkAsync("K-2: all 15 catalog mutation handlers resolve a verified actor and fail closed (503) when it is null, with 404 lookups first", () =>
        {
            var source = File.ReadAllText(AdminCatalogEndpointsSourcePath());
            var handlerSource = source[..source.IndexOf("private static IResult SaveUnavailable()", StringComparison.Ordinal)];
            return Task.FromResult(
                handlerSource.Split("await ResolveVerifiedActorIdAsync").Length == 16
                && handlerSource.Split("if (actorId is null)").Length == 16
                && !source.Contains("if (actorId is null) { return; }", StringComparison.Ordinal));
        });

        await checkAsync("K-2: category and collection audit snapshots are allow-listed merchandising fields", () =>
        {
            var category = new Category { Id = 3, Slug = "s", Name = "n", Position = 1, IsVisible = true, IsComingSoon = false, ShowOnHome = true, ParentId = null, ImageMediaAssetId = 9, Description = "d" };
            var collection = new Collection { Id = 4, Slug = "c", Name = "n", Description = "d", Position = 2, NavigationEnabled = true, HomeEnabled = false, ImageMediaAssetId = 10 };
            var categoryJson = System.Text.Json.JsonSerializer.Serialize(AdminCatalogEndpoints.CategoryAuditSnapshot(category));
            var collectionJson = System.Text.Json.JsonSerializer.Serialize(AdminCatalogEndpoints.CollectionAuditSnapshot(collection));
            return Task.FromResult(
                categoryJson.Contains("\"Slug\":\"s\"", StringComparison.Ordinal)
                && categoryJson.Contains("\"ParentId\":null", StringComparison.Ordinal)
                && collectionJson.Contains("\"NavigationEnabled\":true", StringComparison.Ordinal)
                && !categoryJson.Contains("Password", StringComparison.OrdinalIgnoreCase)
                && !collectionJson.Contains("Password", StringComparison.OrdinalIgnoreCase));
        });
        await checkAsync("admin category DTO exposes only the hierarchy and media fields the admin needs", () =>
        {
            var actual = typeof(AdminCategoryListItemDto).GetProperties()
                .Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            return Task.FromResult(actual.SequenceEqual(Sorted(DtoFields)));
        });

        await checkAsync("admin category create request exposes only whitelisted writable fields", () =>
        {
            var actual = typeof(AdminCreateCategoryRequest).GetProperties()
                .Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            return Task.FromResult(
                actual.SequenceEqual(CreateRequestFields)
                && !actual.Contains("Id")
                && actual.Contains("ParentId"));
        });

        await checkAsync("admin category validation accepts a normalised valid request with model defaults", () =>
        {
            var accepted = AdminCatalogEndpoints.TryValidateCategoryCreate(
                new AdminCreateCategoryRequest("  Fragrances  ", "  Fragrances  ", 3, null, null),
                out var values,
                out var errors);

            return Task.FromResult(
                accepted
                && errors.Count == 0
                && values == new AdminCategoryCreateValues("fragrances", "Fragrances", 3, true, false));
        });

        await checkAsync("admin category validation rejects invalid input without a database", () =>
        {
            AdminCreateCategoryRequest[] invalid =
            [
                new(null, "Name", 0, null, null),
                new(" ", "Name", 0, null, null),
                new("Bad Slug!", "Name", 0, null, null),
                new("-slug", "Name", 0, null, null),
                new("slug--name", "Name", 0, null, null),
                new("slug", null, 0, null, null),
                new("slug", " ", 0, null, null),
                new("slug", new string('x', AdminCatalogEndpoints.CategoryNameMaxLength + 1), 0, null, null),
                new(new string('a', AdminCatalogEndpoints.CategorySlugMaxLength + 1), "Name", 0, null, null),
                new("slug", "Name", -1, null, null)
            ];

            return Task.FromResult(invalid.All(request =>
                !AdminCatalogEndpoints.TryValidateCategoryCreate(request, out var values, out var errors)
                && values is null
                && errors.Count > 0));
        });

        await checkAsync("admin category update request exposes only whitelisted writable fields", () =>
        {
            var actual = typeof(AdminUpdateCategoryRequest).GetProperties()
                .Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            return Task.FromResult(
                actual.SequenceEqual(UpdateRequestFields)
                && !actual.Contains("Id")
                && actual.Contains("ParentId"));
        });

        await checkAsync("admin category validation accepts a normalised PUT payload with explicit flags", () =>
        {
            var accepted = AdminCatalogEndpoints.TryValidateCategoryUpdate(
                new AdminUpdateCategoryRequest("  Fragrances  ", "  Fragrances  ", 3, false, true),
                out var values,
                out var errors);

            return Task.FromResult(
                accepted
                && errors.Count == 0
                && values == new AdminCategoryCreateValues("fragrances", "Fragrances", 3, false, true));
        });

        await checkAsync("admin category validation rejects invalid PUT payloads and missing flags", () =>
        {
            AdminUpdateCategoryRequest?[] invalid =
            [
                null,
                new(null, "Name", 0, true, false),
                new("Bad Slug!", "Name", 0, true, false),
                new("-slug", "Name", 0, true, false),
                new("slug", " ", 0, true, false),
                new("slug", new string('x', AdminCatalogEndpoints.CategoryNameMaxLength + 1), 0, true, false),
                new("slug", "Name", -1, true, false)
            ];

            var allRejected = invalid.All(request =>
                !AdminCatalogEndpoints.TryValidateCategoryUpdate(request, out var values, out var errors)
                && values is null
                && errors.Count > 0);

            AdminCatalogEndpoints.TryValidateCategoryUpdate(
                new("slug", "Name", 0, null, false), out _, out var missingVisible);
            AdminCatalogEndpoints.TryValidateCategoryUpdate(
                new("slug", "Name", 0, true, null), out _, out var missingComingSoon);

            return Task.FromResult(
                allRejected
                && missingVisible.ContainsKey("isVisible")
                && missingComingSoon.ContainsKey("isComingSoon"));
        });

        await checkAsync("admin category projection is no-tracking, ordered and returns hierarchy DTOs only", () =>
        {
            var options = new DbContextOptionsBuilder<KemraDbContext>().UseSqlServer("Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;").Options;
            using var db = new KemraDbContext(options);
            var query = AdminCatalogEndpoints.ProjectCategories(db.Categories.AsNoTracking());
            var expression = query.Expression.ToString();

            return Task.FromResult(
                query.ElementType == typeof(AdminCategoryListItemDto)
                && expression.Contains("AsNoTracking", StringComparison.Ordinal)
                && expression.Contains("OrderBy", StringComparison.Ordinal)
                && expression.Contains("ThenBy", StringComparison.Ordinal)
                && expression.Contains("Position", StringComparison.Ordinal)
                && expression.Contains("IsVisible", StringComparison.Ordinal)
                && expression.Contains("IsComingSoon", StringComparison.Ordinal)
                && expression.Contains("ParentId", StringComparison.Ordinal)
                && expression.Contains("ImageMediaAssetId", StringComparison.Ordinal));
        });

        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("admin categories routes are GET/POST and require AdminOwnerOnly", () =>
            {
                var routeEndpoints = GetRouteEndpoints(app)
                    .Where(endpoint => endpoint.RoutePattern.RawText == AdminCatalogEndpoints.CategoriesRoute)
                    .ToArray();
                var methods = routeEndpoints
                    .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                    .ToArray();

                return Task.FromResult(
                    routeEndpoints.Length == 2
                    && routeEndpoints.All(endpoint =>
                        endpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy == (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Any(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == true ? AdminPermissions.CatalogRead : AdminPermissions.CatalogWrite))
                    && methods.Count(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == 1
                    && methods.Count(method => string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase)) == 1);
            });

            await checkAsync("admin category by-id routes are GET/PUT/DELETE with Owner policy and CSRF marker", () =>
            {
                var routeEndpoints = GetRouteEndpoints(app)
                    .Where(endpoint => endpoint.RoutePattern.RawText == AdminCatalogEndpoints.CategoryByIdRoute)
                    .ToArray();
                var methods = routeEndpoints
                    .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                    .ToArray();

                return Task.FromResult(
                    routeEndpoints.Length == 3
                    && routeEndpoints.All(endpoint =>
                        endpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy == (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Any(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == true ? AdminPermissions.CatalogRead : AdminPermissions.CatalogWrite)
                        && endpoint.Metadata.GetMetadata<RequireCsrfMetadata>() is not null)
                    && methods.Count(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == 1
                    && methods.Count(method => string.Equals(method, "PUT", StringComparison.OrdinalIgnoreCase)) == 1
                    && methods.Count(method => string.Equals(method, "DELETE", StringComparison.OrdinalIgnoreCase)) == 1);
            });

            await checkAsync("OpenAPI exposes the admin categories routes without changing public catalog paths", async () =>
            {
                var response = await client.GetAsync("/openapi/v1.json");
                if (response.StatusCode != HttpStatusCode.OK) return false;

                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                return document.RootElement.TryGetProperty("paths", out var paths)
                    && paths.TryGetProperty(AdminCatalogEndpoints.CategoriesRoute, out var route)
                    && route.TryGetProperty("get", out _)
                    && route.TryGetProperty("post", out _)
                    && paths.TryGetProperty(AdminCatalogEndpoints.CategoryByIdRoute, out var byIdRoute)
                    && byIdRoute.TryGetProperty("get", out _)
                    && byIdRoute.TryGetProperty("put", out _)
                    && byIdRoute.TryGetProperty("delete", out _)
                    && paths.TryGetProperty("/api/v1/catalog/categories", out _)
                    && paths.TryGetProperty("/api/v1/catalog/products", out _);
            });
        }, null, null, null);

        // The default scheme is replaced by a harness scheme. Authorization and CSRF
        // rejections short-circuit before any query or save, so no database is needed.
        await withAppAsync("Development", async (app, client) =>
        {
            using var csrfClient = CreateCookieClient(client);
            var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);

            await checkAsync("anonymous admin category request is rejected with 401 without a database", async () =>
            {
                var response = await client.GetAsync(AdminCatalogEndpoints.CategoriesRoute);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("non-Owner admin category request is rejected with 403 without a database", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, AdminCatalogEndpoints.CategoriesRoute);
                request.Headers.Add(TestAuthHandler.RoleHeader, "Viewer");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("anonymous admin category get-by-id is rejected with 401 without a database", async () =>
            {
                using var request = CreateByIdRequest(HttpMethod.Get, 1, null);
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("non-Owner admin category get-by-id is rejected with 403 without a database", async () =>
            {
                using var request = CreateByIdRequest(HttpMethod.Get, 1, null, "Viewer");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("Owner passes AdminOwnerOnly on a no-database probe", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, OwnerProbeRoute);
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.OK;
            });

            await checkAsync("anonymous admin category create is rejected with 401 without a database", async () =>
            {
                using var request = CreatePostRequest(ValidCategoryCreateRequest());
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("non-Owner admin category create is rejected with 403 without a database", async () =>
            {
                using var request = CreatePostRequest(ValidCategoryCreateRequest(), "Viewer");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("invalid admin category create input is rejected with 400 without a database", async () =>
            {
                using var request = CreatePostRequest(
                    new AdminCreateCategoryRequest("Bad Slug!", "Name", -1, null, null),
                    AdminRoles.Owner,
                    csrfToken);
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();

                return response.StatusCode == HttpStatusCode.BadRequest
                    && !body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("admin category create without a CSRF token is rejected with 400 before any save", async () =>
            {
                using var request = CreatePostRequest(ValidCategoryCreateRequest(), AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("admin category create with a wrong CSRF token is rejected with 400 before any save", async () =>
            {
                using var request = CreatePostRequest(
                    ValidCategoryCreateRequest(),
                    AdminRoles.Owner,
                    "wrong-token");
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("K-2: valid category create with an unverifiable actor fails closed with 503 and no mutation", async () =>
            {
                // The placeholder NoDatabase store cannot verify the synthetic test principal
                // (user id 1 is not a stored user), so the handler must abort before adding
                // the category: 503, and the response carries no store details.
                using var request = CreatePostRequest(ValidCategoryCreateRequest(), AdminRoles.Owner, csrfToken);
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.ServiceUnavailable
                    && !ContainsServerDetails(body);
            });

            await checkAsync("anonymous admin category update is rejected with 401 without a database", async () =>
            {
                using var request = CreateByIdRequest(HttpMethod.Put, 1, ValidCategoryUpdateRequest());
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("non-Owner admin category update is rejected with 403 without a database", async () =>
            {
                using var request = CreateByIdRequest(HttpMethod.Put, 1, ValidCategoryUpdateRequest(), "Viewer");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("invalid admin category update input is rejected with 400 before any lookup", async () =>
            {
                using var request = CreateByIdRequest(
                    HttpMethod.Put,
                    1,
                    new AdminUpdateCategoryRequest("Bad Slug!", "Name", -1, null, null),
                    AdminRoles.Owner,
                    csrfToken);
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();

                return response.StatusCode == HttpStatusCode.BadRequest
                    && !body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("admin category update without a CSRF token is rejected with 400 before any lookup", async () =>
            {
                using var request = CreateByIdRequest(
                    HttpMethod.Put, 1, ValidCategoryUpdateRequest(), AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("admin category update with a wrong CSRF token is rejected with 400 before any lookup", async () =>
            {
                using var request = CreateByIdRequest(
                    HttpMethod.Put, 1, ValidCategoryUpdateRequest(), AdminRoles.Owner, "wrong-token");
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("anonymous admin category delete is rejected with 401 without a database", async () =>
            {
                using var request = CreateByIdRequest(HttpMethod.Delete, 1, null);
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("non-Owner admin category delete is rejected with 403 without a database", async () =>
            {
                using var request = CreateByIdRequest(HttpMethod.Delete, 1, null, "Viewer");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("admin category delete without a CSRF token is rejected with 400 before any lookup", async () =>
            {
                using var request = CreateByIdRequest(
                    HttpMethod.Delete, 1, null, AdminRoles.Owner);
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });

            await checkAsync("admin category delete with a wrong CSRF token is rejected with 400 before any lookup", async () =>
            {
                using var request = CreateByIdRequest(
                    HttpMethod.Delete, 1, null, AdminRoles.Owner, "wrong-token");
                var response = await csrfClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                return response.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("CSRF", StringComparison.OrdinalIgnoreCase)
                    && !ContainsServerDetails(body);
            });
        }, ConfigureTestApp, null, null);

        // K-2 follow-up (in-memory store, no database): persisted-state assertions for
        // missing-actor fail-closed, 404 precedence, valid-actor audit/movement attribution.
        var k2DatabaseName = "k2-http-" + Guid.NewGuid().ToString("N");
        await withAppAsync("Development", async (app, client) =>
        {
            using var csrfClient = CreateCookieClient(client);
            var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);

            await checkAsync("K-2: category create with an unverifiable actor fails closed (503) and persists nothing", async () =>
            {
                using var request = CreatePostRequest(ValidCategoryCreateRequest(), AdminRoles.Owner, csrfToken);
                var response = await csrfClient.SendAsync(request);
                if (response.StatusCode != HttpStatusCode.ServiceUnavailable) return false;
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                return await db.Categories.CountAsync() == 0 && await db.AuditLogs.CountAsync() == 0;
            });

            await checkAsync("K-2: category update of a missing category returns 404 before the 503 actor check", async () =>
            {
                using var request = CreateByIdRequest(HttpMethod.Put, 999999, ValidCategoryUpdateRequest(), AdminRoles.Owner, csrfToken);
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.NotFound;
            });

            int actorId;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var actor = new ApplicationUser
                {
                    UserName = $"k2-actor-{Guid.NewGuid():N}@example.test",
                    Email = $"k2-actor-{Guid.NewGuid():N}@example.test",
                    EmailConfirmed = true
                };
                db.Users.Add(actor);
                await db.SaveChangesAsync();
                actorId = actor.Id;
            }

            await checkAsync("K-2: category create with a valid actor persists the category and exactly one audit row", async () =>
            {
                using var request = CreatePostRequest(ValidCategoryCreateRequest(), AdminRoles.Owner, csrfToken);
                request.Headers.Add(TestAuthHandler.UserIdHeader, actorId.ToString());
                var response = await csrfClient.SendAsync(request);
                if (response.StatusCode != HttpStatusCode.Created) return false;
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                return await db.Categories.CountAsync() == 1
                    && await db.AuditLogs.CountAsync(row => row.Action == "category.created" && row.AdminUserId == actorId) == 1;
            });

            int productId;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var product = new Product { Title = "K-2 inventory product" };
                db.Products.Add(product);
                await db.SaveChangesAsync();
                productId = product.Id;
            }

            HttpRequestMessage InventoryRequest(int userId, string token)
            {
                var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/admin/catalog/inventory/adjustments")
                {
                    Content = JsonContent.Create(new AdminInventoryAdjustmentRequest(
                        [new AdminInventoryAdjustmentInput(productId, null, 15, "Restock", null, null)]))
                };
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, token);
                request.Headers.Add(TestAuthHandler.UserIdHeader, userId.ToString());
                return request;
            }

            await checkAsync("K-2: inventory adjustment with an unverifiable actor fails closed (503) with no stock, movement or audit", async () =>
            {
                // Antiforgery tokens are bound to the principal name: fetch this actor's own
                // token so the request reaches the handler (and its 503) instead of CSRF 400.
                using var tokenRequest = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.CsrfRoute);
                tokenRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                tokenRequest.Headers.Add(TestAuthHandler.UserIdHeader, (actorId + 999).ToString());
                var tokenResponse = await csrfClient.SendAsync(tokenRequest);
                var payload = await tokenResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>();
                using var request = InventoryRequest(actorId + 999, payload?.Token ?? string.Empty);
                var response = await csrfClient.SendAsync(request);
                if (response.StatusCode != HttpStatusCode.ServiceUnavailable) return false;
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                return await db.Inventories.CountAsync() == 0
                    && await db.InventoryMovements.CountAsync() == 0
                    && await db.AuditLogs.CountAsync(row => row.Action == "inventory.adjustments") == 0;
            });

            await checkAsync("K-2: inventory adjustment with a valid actor persists stock, one movement (actor-attributed) and one audit", async () =>
            {
                using var request = InventoryRequest(actorId, csrfToken);
                var response = await csrfClient.SendAsync(request);
                if (response.StatusCode != HttpStatusCode.OK) return false;
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var inventory = await db.Inventories.SingleOrDefaultAsync();
                return inventory is not null && inventory.OnHand == 15
                    && await db.InventoryMovements.CountAsync(movement => movement.UserId == actorId) == 1
                    && await db.AuditLogs.CountAsync(row => row.Action == "inventory.adjustments" && row.AdminUserId == actorId) == 1;
            });
        }, ConfigureTestApp, null, services => RegisterInMemoryCatalogStore(services, k2DatabaseName, false));

        // K-2/L2 follow-up (in-memory store + audit-save interceptor, no database): an audit
        // persistence failure in the shared SaveChanges surfaces as 503 and commits nothing.
        // The two-save category pattern asserts status only — the InMemory provider ignores
        // transactions, so first-save rollback is not assertable without a real database.
        var k2FailureDatabaseName = "k2-http-audit-failure-" + Guid.NewGuid().ToString("N");
        await withAppAsync("Development", async (app, client) =>
        {
            using var csrfClient = CreateCookieClient(client);
            var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);
            int actorId;
            int discountId;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var actor = new ApplicationUser
                {
                    UserName = $"k2-fail-actor-{Guid.NewGuid():N}@example.test",
                    Email = $"k2-fail-actor-{Guid.NewGuid():N}@example.test",
                    EmailConfirmed = true
                };
                db.Users.Add(actor);
                db.Discounts.Add(new Discount { Code = "K2SEED", DiscountType = "percentage", Value = 5m, MinimumSubtotal = 0m, IsActive = true });
                await db.SaveChangesAsync();
                actorId = actor.Id;
                discountId = await db.Discounts.Where(item => item.Code == "K2SEED").Select(item => item.Id).SingleAsync();
            }

            HttpRequestMessage DiscountRequest(HttpMethod method, string route, string code, decimal value, bool isActive)
            {
                // Raw JSON without MaxUsageCount: serializing the Optional<T> property via
                // JsonContent breaks server binding (known converter asymmetry in test client).
                var json = JsonSerializer.Serialize(new { code, discountType = "percentage", value, minimumSubtotal = 0m, isActive });
                var request = new HttpRequestMessage(method, route) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                request.Headers.Add(TestAuthHandler.UserIdHeader, actorId.ToString());
                return request;
            }

            await checkAsync("K-2/L2: discount create with an audit persistence failure returns 503 and commits nothing", async () =>
            {
                using var request = DiscountRequest(HttpMethod.Post, "/api/v1/admin/discounts", "K2FAILA", 10m, true);
                var response = await csrfClient.SendAsync(request);
                if (response.StatusCode != HttpStatusCode.ServiceUnavailable) return false;
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                return await db.Discounts.CountAsync() == 1 && await db.AuditLogs.CountAsync() == 0;
            });

            await checkAsync("K-2/L2: discount update with an audit persistence failure returns 503 and changes nothing", async () =>
            {
                using var request = DiscountRequest(HttpMethod.Put, $"/api/v1/admin/discounts/{discountId}", "K2SEED", 99m, false);
                var response = await csrfClient.SendAsync(request);
                if (response.StatusCode != HttpStatusCode.ServiceUnavailable) return false;
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var seeded = await db.Discounts.SingleAsync(item => item.Id == discountId);
                return seeded.Value == 5m && seeded.IsActive && await db.AuditLogs.CountAsync() == 0;
            });

            await checkAsync("K-2: category create with an audit persistence failure surfaces 503 (two-save pattern; InMemory rollback not assertable)", async () =>
            {
                using var request = CreatePostRequest(ValidCategoryCreateRequest(), AdminRoles.Owner, csrfToken);
                request.Headers.Add(TestAuthHandler.UserIdHeader, actorId.ToString());
                var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.ServiceUnavailable;
            });
        }, ConfigureTestApp, null, services => RegisterInMemoryCatalogStore(services, k2FailureDatabaseName, true));

        if (runSql)
        {
            await RunSqlIntegrationChecksAsync(checkAsync, withAppAsync, plan);
        }
    }


    /// <summary>
    /// Runs only the SQL-backed Category integration checks. Used by the dedicated
    /// admin-category-sql suite selector; the default full suite continues to run RunAsync.
    /// </summary>
    public static async Task RunSqlAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Action<IServiceCollection>?, Task> withAppAsync)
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
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Action<IServiceCollection>?, Task> withAppAsync,
        SqlTestPlan plan)
    {
        if (plan.ShouldRun)
        {
            // The dedicated connection reaches only this test app instance. The process-level
            // ConnectionStrings__Kemra setting is left untouched.
            string[] appArgs = [$"--ConnectionStrings:Kemra={plan.ConnectionString}"];
            await withAppAsync("Development", async (app, client) =>
            {
                using var csrfClient = CreateCookieClient(client);
                var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);
                // K-2: catalog mutations fail closed without a stored actor. Seed one
                // test-owned admin user and send its generated id on every mutation
                // request (TestAuthHandler default user 1 is not a stored user here).
                int actorId;
                using (var scope = app.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var actor = new ApplicationUser
                    {
                        UserName = $"k2-actor-{Guid.NewGuid():N}@example.test",
                        Email = $"k2-actor-{Guid.NewGuid():N}@example.test",
                        EmailConfirmed = true
                    };
                    db.Users.Add(actor);
                    await db.SaveChangesAsync();
                    actorId = actor.Id;
                }
                csrfClient.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, actorId.ToString());
                int? createdId = null;
                int? otherId = null;
                int? childId = null;
                // Track test vs cleanup failures separately so a cleanup failure cannot
                // hide the original test exception (established PreserveExceptions pattern).
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    await checkAsync("Owner admin category request returns whitelisted DTOs in stable order", async () =>
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get, AdminCatalogEndpoints.CategoriesRoute);
                        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        var response = await client.SendAsync(request);
                        if (response.StatusCode != HttpStatusCode.OK) return false;

                        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                        if (document.RootElement.ValueKind != JsonValueKind.Array) return false;

                        var positions = new List<int>();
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

                            foreach (var flag in new[] { "isVisible", "isComingSoon" })
                            {
                                if (!item.TryGetProperty(flag, out var toggle)
                                    || (toggle.ValueKind != JsonValueKind.True && toggle.ValueKind != JsonValueKind.False))
                                {
                                    return false;
                                }
                            }

                            positions.Add(value);
                        }

                        return positions.SequenceEqual(positions.OrderBy(value => value));
                    });

                    var slug = $"smoke-created-{Guid.NewGuid():N}";
                    var requestBody = new AdminCreateCategoryRequest(slug, "Smoke category", 0, true, false);

                    await checkAsync("Owner admin category create returns 201 with whitelisted fields on SQL", async () =>
                    {
                        using var request = CreatePostRequest(requestBody, AdminRoles.Owner, csrfToken);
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
                            || !string.Equals(payload.GetProperty("slug").GetString(), slug, StringComparison.Ordinal))
                        {
                            return false;
                        }

                        createdId = value;
                        return true;
                    });

                    await checkAsync("duplicate admin category slug returns a generic 409 on SQL", async () =>
                    {
                        using var request = CreatePostRequest(requestBody, AdminRoles.Owner, csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        var body = await response.Content.ReadAsStringAsync();
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                        return response.StatusCode == HttpStatusCode.Conflict
                            && body.Contains("409", StringComparison.Ordinal)
                            && !ContainsServerDetails(body);
                    });

                    if (createdId is null) return;

                    var updatedSlug = $"smoke-updated-{Guid.NewGuid():N}";
                    await checkAsync("Owner admin category PUT returns 200 with whitelisted fields on SQL", async () =>
                    {
                        using var request = CreateByIdRequest(
                            HttpMethod.Put,
                            createdId.Value,
                            new AdminUpdateCategoryRequest(updatedSlug, "Updated smoke category", 7, false, true),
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
                            && payload.GetProperty("isVisible").ValueKind == JsonValueKind.False
                            && payload.GetProperty("isComingSoon").ValueKind == JsonValueKind.True;
                    });

                    var otherSlug = $"smoke-other-{Guid.NewGuid():N}";
                    await checkAsync("Owner creates a second category for the PUT conflict check on SQL", async () =>
                    {
                        using var request = CreatePostRequest(
                            new AdminCreateCategoryRequest(otherSlug, "Other smoke category", 1, true, false),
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

                    await checkAsync("duplicate slug on PUT returns a generic 409 on SQL", async () =>
                    {
                        using var request = CreateByIdRequest(
                            HttpMethod.Put,
                            createdId.Value,
                            new AdminUpdateCategoryRequest(otherSlug, "Conflict", 2, true, false),
                            AdminRoles.Owner,
                            csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        var body = await response.Content.ReadAsStringAsync();
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                        return response.StatusCode == HttpStatusCode.Conflict
                            && body.Contains("409", StringComparison.Ordinal)
                            && !ContainsServerDetails(body);
                    });

                    await checkAsync("PUT a missing category returns a generic 404 on SQL", async () =>
                    {
                        using var request = CreateByIdRequest(
                            HttpMethod.Put,
                            int.MaxValue,
                            ValidCategoryUpdateRequest(),
                            AdminRoles.Owner,
                            csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        var body = await response.Content.ReadAsStringAsync();
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                        return response.StatusCode == HttpStatusCode.NotFound
                            && body.Contains("404", StringComparison.Ordinal)
                            && !ContainsServerDetails(body);
                    });

                    await checkAsync("DELETE a section with subcategories deletes its category tree on SQL", async () =>
                    {
                        var childSlug = $"smoke-child-{Guid.NewGuid():N}";
                        using (var scope = app.Services.CreateScope())
                        {
                            var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                            var child = new Category
                            {
                                Slug = childSlug,
                                Name = "Smoke child",
                                Position = 0,
                                IsVisible = true,
                                IsComingSoon = false,
                                ParentId = createdId.Value
                            };
                            db.Categories.Add(child);
                            await db.SaveChangesAsync();
                            childId = child.Id;
                        }
                        if (childId is null || createdId is null) return false;

                        using var request = CreateByIdRequest(
                            HttpMethod.Delete, createdId.Value, null, AdminRoles.Owner, csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                        if (response.StatusCode != HttpStatusCode.NoContent) return false;

                        using var verificationScope = app.Services.CreateScope();
                        var verificationDb = verificationScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var remainingIds = await verificationDb.Categories.AsNoTracking()
                            .Where(category => category.Id == createdId.Value || category.Id == childId.Value)
                            .Select(category => category.Id)
                            .ToListAsync();
                        if (remainingIds.Count != 0) return false;
                        childId = null;
                        createdId = null;
                        return true;
                    });

                    await checkAsync("DELETE an unused category returns 204 on SQL", async () =>
                    {
                        if (otherId is null) return false;
                        using var request = CreateByIdRequest(
                            HttpMethod.Delete, otherId.Value, null, AdminRoles.Owner, csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                        if (response.StatusCode != HttpStatusCode.NoContent) return false;

                        otherId = null;
                        return true;
                    });

                    await checkAsync("DELETE a missing category returns a generic 404 on SQL", async () =>
                    {
                        using var request = CreateByIdRequest(
                            HttpMethod.Delete, int.MaxValue, null, AdminRoles.Owner, csrfToken);
                        var response = await csrfClient.SendAsync(request);
                        var body = await response.Content.ReadAsStringAsync();
                        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");

                        return response.StatusCode == HttpStatusCode.NotFound
                            && body.Contains("404", StringComparison.Ordinal)
                            && !ContainsServerDetails(body);
                    });
                }
                catch (Exception exception)
                {
                    testException = exception;
                }
                finally
                {
                    // Cleanup is best-effort but its failure is PRESERVED, never suppressed;
                    // it cannot replace a test exception (PreserveExceptions). Limited to
                    // test-owned ids + test-created children; shared records untouched;
                    // Restrict-safe order (children first, then parents); runs on partial
                    // setup failure and early return.
                    try
                    {
                        var ids = new[] { childId, otherId, createdId }
                            .Where(id => id.HasValue)
                            .Select(id => id!.Value)
                            .ToArray();
                        if (ids.Length > 0)
                        {
                            using var scope = app.Services.CreateScope();
                            var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                            var leftovers = await db.Categories
                                .Where(category => ids.Contains(category.Id)
                                    || (category.ParentId.HasValue && ids.Contains(category.ParentId.Value)))
                                .ToListAsync();
                            if (leftovers.Count > 0)
                            {
                                // Restrict-safe: remove test-created children first, then parents.
                                db.Categories.RemoveRange(leftovers.OrderBy(c => c.ParentId.HasValue ? 0 : 1).ThenBy(c => c.Id).ToList());
                                await db.SaveChangesAsync();
                            }
                        }

                        // K-2 seeded actor: remove its audit rows first (FK), then the user.
                        using (var scope = app.Services.CreateScope())
                        {
                            var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                            var actorAudits = await db.AuditLogs
                                .Where(audit => audit.AdminUserId == actorId)
                                .ToListAsync();
                            db.AuditLogs.RemoveRange(actorAudits);
                            var actor = await db.Users.FindAsync(new object[] { actorId });
                            if (actor is not null) db.Users.Remove(actor);
                            await db.SaveChangesAsync();
                        }
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }

                    // Runs even on early `return` / partial setup failure; cannot be bypassed.
                    PreserveExceptions("admin-category-sql", testException, cleanupException);
                }
            }, ConfigureTestApp, appArgs, null);
        }
        else
        {
            Console.WriteLine(
                $"SKIP  Owner admin category SQL 200/201/204/409/404 checks: {plan.SkipReason}. " +
                "Successful save, update, delete, duplicate-slug 409, in-use 409 and 404 are not verified.");
        }
    }

    /// <summary>
    /// Decides whether the SQL-backed 200 check may run. Presence of the general connection
    /// string is recorded but never used to enable the check. The dedicated setting must name
    /// the documented test database on the required server with integrated security; these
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

    /// <summary>K-2 test double: fails any SaveChanges that includes an AuditLog row.</summary>
    private sealed class ThrowOnAuditSaveInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries().Any(entry => entry.Entity is AuditLog)
                ? throw new DbUpdateException("Simulated audit persistence failure (K-2 test).")
                : base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    /// <summary>K-2 follow-up: swaps the placeholder store for a shared InMemory store so HTTP
    /// checks can seed actors/products and assert persisted counts without any database.</summary>
    private static void RegisterInMemoryCatalogStore(IServiceCollection services, string databaseName, bool throwOnAuditSave)
    {
        services.RemoveAll<DbContextOptions<KemraDbContext>>();
        services.RemoveAll<IDbContextOptionsConfiguration<KemraDbContext>>();
        services.AddDbContext<KemraDbContext>(options =>
        {
            options.UseInMemoryDatabase(databaseName);
            options.ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning));
            if (throwOnAuditSave)
            {
                options.AddInterceptors(new ThrowOnAuditSaveInterceptor());
            }
        });
    }

    /// <summary>Adds a no-store identity for the harness and reuses the real Owner policy.</summary>
    public static void ConfigureTestApp(WebApplication app)
    {
        // Mutate the built app's options before resolving the scheme provider so the policy
        // evaluator sees TestAdmin as the default scheme when it first reads them.
        var authOptions = app.Services.GetRequiredService<IOptions<AuthenticationOptions>>()
            .Value;
        authOptions.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
        authOptions.DefaultChallengeScheme = TestAuthHandler.SchemeName;
        authOptions.DefaultForbidScheme = TestAuthHandler.SchemeName;

        app.Services.GetRequiredService<IAuthenticationSchemeProvider>()
            .AddScheme(new AuthenticationScheme(
                TestAuthHandler.SchemeName,
                TestAuthHandler.SchemeName,
                typeof(TestAuthHandler)));

        app.MapGet(OwnerProbeRoute, () => Results.Ok(new { authenticated = true }))
            .RequireAuthorization(AdminPolicies.OwnerOnly);
    }

    private static AdminCreateCategoryRequest ValidCategoryCreateRequest() =>
        new("valid-category", "Valid category", 0, null, null);

    private static AdminUpdateCategoryRequest ValidCategoryUpdateRequest() =>
        new("valid-category", "Valid category", 0, true, false);

    private static HttpRequestMessage CreateByIdRequest(
        HttpMethod method,
        int id,
        object? body,
        string? role = null,
        string? csrfToken = null)
    {
        var request = new HttpRequestMessage(method, $"{AdminCatalogEndpoints.CategoriesRoute}/{id}");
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

    private static HttpRequestMessage CreatePostRequest(
        AdminCreateCategoryRequest body,
        string? role = null,
        string? csrfToken = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, AdminCatalogEndpoints.CategoriesRoute)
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
            // Test-only: accept the local development certificate used by the smoke app.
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

    /// <summary>
    /// Preserve the original test exception when cleanup also fails; surface cleanup
    /// failure instead of suppressing it. Same pattern as Product P2 / Phase 1.4C / Collection.
    /// </summary>
    private static void PreserveExceptions(string testName, Exception? testException, Exception? cleanupException)
    {
        if (testException is not null && cleanupException is not null)
        {
            throw new AggregateException(
                $"{testName} failed and test-owned cleanup also failed.\nOriginal: {testException}\nCleanup: {cleanupException}",
                testException,
                cleanupException);
        }

        if (cleanupException is not null)
        {
            throw new InvalidOperationException($"{testName} test-owned cleanup failed.", cleanupException);
        }

        if (testException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(testException).Throw();
        }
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

    private static string AdminCatalogEndpointsSourcePath() =>
        Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..",
            "Kemra.Api", "Endpoints", "AdminCatalogEndpoints.cs"));

    private static string ExtractCategoryDeleteHandler(string source)
    {
        const string startMarker = "catalog.MapDelete(CategoryByIdRelativeRoute";
        const string endMarker = ".WithName(\"DeleteAdminCatalogCategory\")";
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        if (start < 0) return string.Empty;
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        return end < 0 ? string.Empty : source[start..end];
    }

    private static string[] Sorted(string[] values) =>
        values.OrderBy(value => value, StringComparer.Ordinal).ToArray();

    private static bool TryGetNonEmptyString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString());
}
