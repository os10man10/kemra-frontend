using System.Net;
using System.Net.Http.Json;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Phase 1.4C SQL integration checks: Category GET by ID, Product POST, Product List.
/// Uses only the shared SQL gate and the documented disposable test database.
/// </summary>
public static class AdminCatalogPhase14cSqlEndpointChecks
{
    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        var connection = Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting);
        var gate = SqlTestConnectionGate.Evaluate(connection);
        if (!gate.IsAccepted)
        {
            Console.WriteLine($"SKIP  Phase 1.4C SQL Server checks: {gate.Reason}.");
            return;
        }

        var appArgs = new[] { $"--ConnectionStrings:Kemra={gate.ConnectionString}" };
        await withAppAsync("Development", async (app, client) =>
        {
            using var csrfClient = CreateCookieClient(client);
            var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);
            // K-2: seed a stored actor and send its generated id on mutation requests.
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

            // --- Category GET by ID ---
            await checkAsync("SQL Server GET admin category by id returns 200 DTO with no-store and matches persisted row", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    Category persisted;
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category
                        {
                            Slug = "p14c-" + marker,
                            Name = "P14C " + marker[..8],
                            Position = 3,
                            IsVisible = false,
                            IsComingSoon = true
                        };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;
                        persisted = await db.Categories.AsNoTracking().SingleAsync(c => c.Id == categoryId.Value);
                    }

                    using var request = new HttpRequestMessage(
                        HttpMethod.Get,
                        AdminCatalogEndpoints.CategoriesRoute + "/" + categoryId.Value);
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    using var response = await client.SendAsync(request);

                    testPassed = response.StatusCode == HttpStatusCode.OK
                        && response.Headers.CacheControl?.NoStore == true;
                    if (testPassed)
                    {
                        var dto = await response.Content.ReadFromJsonAsync<AdminCategoryListItemDto>();
                        testPassed = dto is not null
                            && dto.Id == persisted.Id
                            && dto.Slug == persisted.Slug
                            && dto.Name == persisted.Name
                            && dto.Position == persisted.Position
                            && dto.IsVisible == persisted.IsVisible
                            && dto.IsComingSoon == persisted.IsComingSoon;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupCategoriesAsync(app.Services, categoryId); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("GET category by id", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL Server GET admin missing category by id returns 404 ProblemDetails", async () =>
            {
                var missingId = int.MaxValue;
                using (var scope = app.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var probe = await db.Categories.AsNoTracking().Select(c => c.Id).OrderByDescending(id => id).FirstOrDefaultAsync();
                    missingId = probe == int.MaxValue ? int.MaxValue - 1 : probe + 1;
                    while (await db.Categories.AsNoTracking().AnyAsync(c => c.Id == missingId))
                    {
                        missingId--;
                    }
                }

                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    AdminCatalogEndpoints.CategoriesRoute + "/" + missingId);
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                using var response = await client.SendAsync(request);

                if (response.StatusCode != HttpStatusCode.NotFound)
                {
                    return false;
                }

                var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                return body.TryGetProperty("status", out var status) && status.GetInt32() == 404;
            });

            // --- Product POST ---
            await checkAsync("SQL Server POST admin product returns 201, persists row, and returns DTO", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? categoryId = null;
                int? productId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p14c-" + marker, Name = "P14C", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;
                    }

                    var payload = new
                    {
                        title = "P14C " + marker,
                        categoryId = categoryId.Value,
                        audienceId = AudienceIds.NotSpecified,
                        price = 12.50m,
                        compareAtPrice = 15.00m,
                        costPerItem = 8.00m,
                        brand = "P14CBrand",
                        description = "P14C desc",
                        seoTitle = "P14C SEO",
                        seoDescription = "P14C SEO desc",
                        seoHandle = "p14c-" + marker,
                        publicationStatus = "draft",
                        tags = "p14c,test"
                    };

                    using var request = new HttpRequestMessage(HttpMethod.Post, AdminCatalogEndpoints.ProductsRoute);
                    request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    request.Content = JsonContent.Create(payload);
                    using var response = await csrfClient.SendAsync(request);

                    testPassed = response.StatusCode == HttpStatusCode.Created;
                    if (testPassed)
                    {
                        var dto = await response.Content.ReadFromJsonAsync<AdminProductListItemDto>();
                        using var verifyScope = app.Services.CreateScope();
                        var db = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var persisted = dto is null
                            ? null
                            : await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == dto.Id);
                        productId = persisted?.Id;

                        testPassed = dto is not null
                            && persisted is not null
                            && dto.Id == persisted.Id
                            && dto.Title == "P14C " + marker
                            && dto.Brand == "P14CBrand"
                            && dto.CategoryId == categoryId.Value
                            && dto.AudienceId == AudienceIds.NotSpecified
                            && dto.Price == 12.50m
                            && dto.CompareAtPrice == 15.00m
                            && dto.CostPerItem == 8.00m
                            && dto.PublicationStatus == "draft"
                            && dto.SeoHandle == "p14c-" + marker
                            && persisted.Description == "P14C desc"
                            && persisted.SeoTitle == "P14C SEO"
                            && persisted.SeoDescription == "P14C SEO desc"
                            && persisted.Tags == "p14c,test";
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupProductsAndCategoriesAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("POST product", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL Server POST admin product duplicate SeoHandle returns 409 and does not create extra row", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? categoryId = null;
                int? firstProductId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p14c-" + marker, Name = "P14C", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P14C " + marker,
                            Price = 1m,
                            PublicationStatus = "draft",
                            SeoHandle = "p14c-" + marker
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();
                        firstProductId = product.Id;
                    }

                    var payload = new
                    {
                        title = "P14C other " + marker[..8],
                        categoryId = categoryId!.Value,
                        audienceId = AudienceIds.NotSpecified,
                        price = 2m,
                        publicationStatus = "draft",
                        seoHandle = "p14c-" + marker
                    };

                    using var request = new HttpRequestMessage(HttpMethod.Post, AdminCatalogEndpoints.ProductsRoute);
                    request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    request.Content = JsonContent.Create(payload);
                    using var response = await csrfClient.SendAsync(request);

                    testPassed = response.StatusCode == HttpStatusCode.Conflict;
                    if (testPassed)
                    {
                        using var verifyScope = app.Services.CreateScope();
                        var db = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var count = await db.Products.AsNoTracking()
                            .CountAsync(p => p.SeoHandle == "p14c-" + marker);
                        testPassed = count == 1;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupProductsAndCategoriesAsync(app.Services, [firstProductId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("POST product duplicate SeoHandle", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL Server POST admin product invalid category reference returns 400 validation problem", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                var missingCategoryId = int.MaxValue;
                using (var scope = app.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var probe = await db.Categories.AsNoTracking().Select(c => c.Id).OrderByDescending(id => id).FirstOrDefaultAsync();
                    missingCategoryId = probe == int.MaxValue ? int.MaxValue - 1 : probe + 1;
                    while (await db.Categories.AsNoTracking().AnyAsync(c => c.Id == missingCategoryId))
                    {
                        missingCategoryId--;
                    }
                }

                var payload = new
                {
                    title = "P14C " + marker,
                    categoryId = missingCategoryId,
                    audienceId = AudienceIds.NotSpecified,
                    price = 1m,
                    publicationStatus = "draft"
                };

                using var request = new HttpRequestMessage(HttpMethod.Post, AdminCatalogEndpoints.ProductsRoute);
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                request.Content = JsonContent.Create(payload);
                using var response = await csrfClient.SendAsync(request);

                if (response.StatusCode != HttpStatusCode.BadRequest)
                {
                    return false;
                }

                var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                return body.TryGetProperty("errors", out var errors)
                    && errors.TryGetProperty("categoryId", out _);
            });

            // --- Product List ---
            await checkAsync("SQL Server GET admin products returns 200 list including draft/archived with DTO contract and Id ordering", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? categoryId = null;
                var productIds = new List<int>();
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p14c-" + marker, Name = "P14C", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var p1 = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P14C A " + marker,
                            Price = 10m,
                            PublicationStatus = "draft",
                            SeoHandle = "p14c-a-" + marker
                        };
                        var p2 = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P14C B " + marker,
                            Price = 20m,
                            PublicationStatus = "archived",
                            SeoHandle = "p14c-b-" + marker
                        };
                        db.Products.AddRange(p1, p2);
                        await db.SaveChangesAsync();
                        productIds.Add(p1.Id);
                        productIds.Add(p2.Id);
                    }

                    using var request = new HttpRequestMessage(
                        HttpMethod.Get,
                        AdminCatalogEndpoints.ProductsRoute + "?page=1&pageSize=50");
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    using var response = await client.SendAsync(request);

                    testPassed = response.StatusCode == HttpStatusCode.OK;
                    if (testPassed)
                    {
                        var page = await response.Content.ReadFromJsonAsync<AdminProductListPageDto>();
                        if (page is null)
                        {
                            testPassed = false;
                        }
                        else
                        {
                            var list = page.Items;
                            var ours = list.Where(p => productIds.Contains(p.Id)).OrderByDescending(p => p.Id).ToList();
                            testPassed = ours.Count == 2
                                && ours[0].Id == productIds.Max()
                                && ours[1].Id == productIds.Min()
                                && ours.Any(p => p.PublicationStatus == "draft")
                                && ours.Any(p => p.PublicationStatus == "archived")
                                && ours.All(p => p.CategoryId == categoryId!.Value)
                                && ours.All(p => p.AudienceId == AudienceIds.NotSpecified)
                                && page.Page == 1
                                && page.PageSize == 50
                                && page.Total >= ours.Count;

                            // Verify the returned page is stable, newest-first.
                            var ids = list.Select(p => p.Id).ToList();
                            testPassed = testPassed && ids.SequenceEqual(ids.OrderByDescending(i => i));
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupProductsAndCategoriesAsync(app.Services, productIds.Select(id => (int?)id), [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("GET admin products list", testException, cleanupException);
                return testPassed;
            });

            // K-2 seeded actor cleanup: audit rows first (FK), then the user.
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
        }, AdminCatalogEndpointChecks.ConfigureTestApp, appArgs);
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

    private static async Task<string> GetCsrfTokenAsync(HttpClient client, string role)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.CsrfRoute);
        request.Headers.Add(TestAuthHandler.RoleHeader, role);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        return payload?.Token ?? string.Empty;
    }

    private static async Task CleanupCategoriesAsync(IServiceProvider services, params int?[] categoryIds)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        foreach (var id in categoryIds.Where(id => id.HasValue).Select(id => id!.Value).Distinct())
        {
            var category = await db.Categories.FirstOrDefaultAsync(c => c.Id == id);
            if (category is not null)
            {
                db.Categories.Remove(category);
                await db.SaveChangesAsync();
            }
        }
    }

    private static async Task CleanupProductsAndCategoriesAsync(
        IServiceProvider services,
        IEnumerable<int?> productIds,
        IEnumerable<int?> categoryIds)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        foreach (var id in productIds.Where(id => id.HasValue).Select(id => id!.Value).Distinct())
        {
            var product = await db.Products.FirstOrDefaultAsync(p => p.Id == id);
            if (product is not null)
            {
                db.Products.Remove(product);
                await db.SaveChangesAsync();
            }
        }

        foreach (var id in categoryIds.Where(id => id.HasValue).Select(id => id!.Value).Distinct())
        {
            var category = await db.Categories.FirstOrDefaultAsync(c => c.Id == id);
            if (category is not null)
            {
                db.Categories.Remove(category);
                await db.SaveChangesAsync();
            }
        }
    }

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
            ExceptionDispatchInfo.Capture(testException).Throw();
        }
    }
}
