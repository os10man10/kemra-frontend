using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Media;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Phase 2 final-closure backend integration tests on a genuinely isolated disposable SQL Server
/// LocalDB instance. REAL app pipeline + REAL ASP.NET Core Identity + REAL antiforgery + REAL EF
/// SQL store + REAL local persistent media storage. No mocks, no fake auth. Migrations are applied
/// ONLY to the disposable database. Gated by SqlTestConnectionGate.EvaluateDisposableLocalDb.
/// </summary>
public static class Phase2FinalChecks
{
    private const string CsrfHeader = Kemra.Api.Endpoints.AuthEndpoints.CsrfHeaderName;
    private const string SignInRoute = "/__p2test/sign-in";

    public static Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync, string disposableConnection)
        => RunPhase2Async(checkAsync, disposableConnection, mediaOnly: false);

    /// <summary>Media-only entry: same gate and real setup, only the pure-media checks.</summary>
    public static Task RunMediaOnlyAsync(Func<string, Func<Task<bool>>, Task> checkAsync, string disposableConnection)
        => RunPhase2Async(checkAsync, disposableConnection, mediaOnly: true);

    private static async Task RunPhase2Async(Func<string, Func<Task<bool>>, Task> checkAsync, string disposableConnection, bool mediaOnly)
    {
        if (!SqlTestConnectionGate.EvaluateDisposableLocalDb(disposableConnection).IsAccepted)
        {
            await checkAsync("Phase2 disposable setup rejected by strict gate", () => Task.FromResult(false));
            return;
        }

        string unique = "";
        string mediaRoot = "";
        string dp = "";
        WebApplication app = null!;
        int audienceId = 0;
        HttpClient owner = null!;
        HttpClient anonymous = null!;
        HttpClient viewer = null!;
        try
        {
            (unique, mediaRoot, dp, app, audienceId, owner, anonymous, viewer)
                = await StartPhase2ContextAsync(disposableConnection);

            // ---- Security regression: unauthenticated + non-Owner cannot do admin ops ----
            if (!mediaOnly)
            {
            await checkAsync("Unauthenticated cannot access admin catalog", async () =>
                (await anonymous.GetAsync("/api/v1/admin/catalog/products")).StatusCode == HttpStatusCode.Unauthorized);
            await checkAsync("Non-Owner cannot create products", async () =>
            {
                var resp = await viewer.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/products", new { title = "x", price = 1, audienceId }, await Csrf(viewer)));
                return resp.StatusCode == HttpStatusCode.Forbidden;
            });
            }
            await checkAsync("Non-Owner cannot manage media", async () =>
                (await viewer.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/media", null, await Csrf(viewer)))).StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest);
            if (!mediaOnly)
            {
            await checkAsync("Admin operation without CSRF is rejected", async () =>
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/catalog/categories");
                req.Content = JsonContent.Create(new { slug = "nocsrf", name = "No CSRF", position = 0 });
                var resp = await owner.SendAsync(req); // no X-CSRF-TOKEN
                return resp.StatusCode == HttpStatusCode.BadRequest;
            });
            }

            var (mediaId1, mediaId2, mediaKey1) = await RunMediaChecksAsync(checkAsync, app, owner, anonymous, mediaRoot);

            if (!mediaOnly)
            {
            // ---- Product Images: create product + gallery + order + primary + alt + persistence ----
            int productId;
            {
                var payload = new
                {
                    title = "P2 Image Product " + unique,
                    price = 25m,
                    audienceId,
                    publicationStatus = "published",
                    description = "Has a description",
                    inventoryQuantity = 10,
                    productImages = new object[]
                    {
                        new { mediaAssetId = mediaId1, altText = "front view", position = 1 },
                        new { mediaAssetId = mediaId2, altText = "back view", position = 0, isPrimary = true },
                    }
                };
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/products", payload, await Csrf(owner)));
                if (resp.StatusCode != HttpStatusCode.Created) { await checkAsync("Create product with images", () => Task.FromResult(false)); return; }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                productId = doc.RootElement.GetProperty("id").GetInt32();
            }

            await checkAsync("Product with images created", () => Task.FromResult(productId > 0));

            // ---- Guest COD checkout, server discount, idempotency and fulfillment ----
            var discountCode = "P2-" + unique.ToUpperInvariant();
            var discountResponse = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/discounts", new
            {
                code = discountCode,
                discountType = "percentage",
                value = 10m,
                minimumSubtotal = 0m,
                startsAt = (DateOnly?)null,
                endsAt = (DateOnly?)null,
                isActive = true
            }, await Csrf(owner)));
            await checkAsync("Owner creates a server-backed checkout discount", () => Task.FromResult(discountResponse.StatusCode == HttpStatusCode.Created));

            await checkAsync("Public discount validation uses the saved server rule", async () =>
            {
                var response = await anonymous.GetAsync($"/api/v1/discounts/validate?code={discountCode}&subtotal=50");
                if (response.StatusCode != HttpStatusCode.OK) return false;
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                return doc.RootElement.GetProperty("valid").GetBoolean()
                    && doc.RootElement.GetProperty("discountAmount").GetDecimal() == 5m;
            });

            var checkoutKey = Guid.NewGuid().ToString("N");
            var checkoutBody = new
            {
                customer = new { fullName = "P2 Checkout Test", phone = "01000000000", email = "checkout@example.test", addressLine1 = "1 Test Street", city = "Cairo", region = "Cairo", country = "Egypt", notes = "Disposable SQL test" },
                items = new[] { new { productId, variantId = (int?)null, quantity = 2 } },
                discountCode,
                paymentMethod = "cash-on-delivery"
            };
            using var checkoutRequest = Auth(HttpMethod.Post, "/api/v1/orders", checkoutBody, await Csrf(anonymous));
            checkoutRequest.Headers.Add("Idempotency-Key", checkoutKey);
            var checkoutResponse = await anonymous.SendAsync(checkoutRequest);
            string? createdOrderNumber = null;
            await checkAsync("COD checkout snapshots server prices and excludes deferred shipping", async () =>
            {
                if (checkoutResponse.StatusCode != HttpStatusCode.Created) return false;
                using var doc = JsonDocument.Parse(await checkoutResponse.Content.ReadAsStringAsync());
                var root = doc.RootElement;
                createdOrderNumber = root.GetProperty("orderNumber").GetString();
                return root.GetProperty("subtotal").GetDecimal() == 50m
                    && root.GetProperty("discountAmount").GetDecimal() == 5m
                    && root.GetProperty("shippingAmount").GetDecimal() == 0m
                    && root.GetProperty("taxAmount").GetDecimal() == 0m
                    && root.GetProperty("totalAmount").GetDecimal() == 45m
                    && root.GetProperty("items")[0].GetProperty("unitPrice").GetDecimal() == 25m
                    && root.GetProperty("items")[0].GetProperty("lineTotal").GetDecimal() == 50m;
            });

            await checkAsync("Checkout idempotency replays once and rejects changed payload", async () =>
            {
                using var replayRequest = Auth(HttpMethod.Post, "/api/v1/orders", checkoutBody, await Csrf(anonymous));
                replayRequest.Headers.Add("Idempotency-Key", checkoutKey);
                var replay = await anonymous.SendAsync(replayRequest);
                if (replay.StatusCode != HttpStatusCode.OK) return false;
                using var replayDoc = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
                if (replayDoc.RootElement.GetProperty("orderNumber").GetString() != createdOrderNumber) return false;

                var changedBody = new
                {
                    customer = checkoutBody.customer,
                    items = new[] { new { productId, variantId = (int?)null, quantity = 1 } },
                    discountCode,
                    paymentMethod = "cash-on-delivery"
                };
                using var changedRequest = Auth(HttpMethod.Post, "/api/v1/orders", changedBody, await Csrf(anonymous));
                changedRequest.Headers.Add("Idempotency-Key", checkoutKey);
                var changed = await anonymous.SendAsync(changedRequest);
                return changed.StatusCode == HttpStatusCode.Conflict;
            });

            await checkAsync("Checkout reserves stock and records one linked movement", async () =>
            {
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var order = await db.Orders.Include(item => item.Items).SingleOrDefaultAsync(item => item.OrderNumber == createdOrderNumber);
                if (order is null) return false;
                var stock = await db.Inventories.SingleAsync(item => item.ProductId == productId && item.VariantId == null);
                return await db.Orders.CountAsync(item => item.IdempotencyKey == checkoutKey) == 1
                    && stock.OnHand == 10 && stock.Reserved == 2
                    && order.DiscountCodeSnapshot == discountCode
                    && await db.InventoryMovements.CountAsync(item => item.OrderId == order.Id && item.Reason == "OrderReserved") == 1;
            });

            await checkAsync("Order lifecycle enforces ETags, consumes reserved stock on shipment, and pays after delivery", async () =>
            {
                if (createdOrderNumber is null) return false;
                var listResponse = await owner.GetAsync("/api/v1/admin/orders");
                if (listResponse.StatusCode != HttpStatusCode.OK) return false;
                using var listDoc = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
                var orderElement = listDoc.RootElement.EnumerateArray().FirstOrDefault(item => item.GetProperty("orderNumber").GetString() == createdOrderNumber);
                if (orderElement.ValueKind == JsonValueKind.Undefined) return false;
                var orderId = orderElement.GetProperty("id").GetInt32();
                var etag = JsonStringPropertyIgnoreCase(orderElement, "ETag");
                if (string.IsNullOrWhiteSpace(etag)) return false;

                using var preparingRequest = Auth(HttpMethod.Patch, $"/api/v1/admin/orders/{orderId}", new { fulfillmentStatus = "Preparing", reason = "Test" }, await Csrf(owner));
                preparingRequest.Headers.TryAddWithoutValidation("If-Match", etag);
                var preparing = await owner.SendAsync(preparingRequest);
                if (preparing.StatusCode != HttpStatusCode.OK) return false;
                using var preparingDoc = JsonDocument.Parse(await preparing.Content.ReadAsStringAsync());
                etag = JsonStringPropertyIgnoreCase(preparingDoc.RootElement, "ETag");
                if (string.IsNullOrWhiteSpace(etag)) return false;

                using var shippedRequest = Auth(HttpMethod.Patch, $"/api/v1/admin/orders/{orderId}", new { fulfillmentStatus = "Shipped", note = "Test shipment" }, await Csrf(owner));
                shippedRequest.Headers.TryAddWithoutValidation("If-Match", etag);
                var shipped = await owner.SendAsync(shippedRequest);
                if (shipped.StatusCode != HttpStatusCode.OK) return false;
                using var shippedDoc = JsonDocument.Parse(await shipped.Content.ReadAsStringAsync());
                etag = JsonStringPropertyIgnoreCase(shippedDoc.RootElement, "ETag");
                if (string.IsNullOrWhiteSpace(etag) || shippedDoc.RootElement.GetProperty("orderStatus").GetString() != "Confirmed") return false;

                using var earlyPaymentRequest = Auth(HttpMethod.Patch, $"/api/v1/admin/orders/{orderId}", new { paymentStatus = "Paid" }, await Csrf(owner));
                earlyPaymentRequest.Headers.TryAddWithoutValidation("If-Match", etag);
                if ((await owner.SendAsync(earlyPaymentRequest)).StatusCode != HttpStatusCode.Conflict) return false;

                using var deliveredRequest = Auth(HttpMethod.Patch, $"/api/v1/admin/orders/{orderId}", new { fulfillmentStatus = "Delivered" }, await Csrf(owner));
                deliveredRequest.Headers.TryAddWithoutValidation("If-Match", etag);
                var delivered = await owner.SendAsync(deliveredRequest);
                if (delivered.StatusCode != HttpStatusCode.OK) return false;
                using var deliveredDoc = JsonDocument.Parse(await delivered.Content.ReadAsStringAsync());
                etag = JsonStringPropertyIgnoreCase(deliveredDoc.RootElement, "ETag");
                if (string.IsNullOrWhiteSpace(etag)) return false;

                using var paidRequest = Auth(HttpMethod.Patch, $"/api/v1/admin/orders/{orderId}", new { paymentStatus = "Paid" }, await Csrf(owner));
                paidRequest.Headers.TryAddWithoutValidation("If-Match", etag);
                if ((await owner.SendAsync(paidRequest)).StatusCode != HttpStatusCode.OK) return false;

                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var stock = await db.Inventories.SingleAsync(item => item.ProductId == productId && item.VariantId == null);
                return stock.OnHand == 8 && stock.Reserved == 0
                    && await db.InventoryMovements.CountAsync(item => item.OrderId == orderId && item.Reason == "OrderShipped") == 1
                    && await db.OrderEvents.CountAsync(item => item.OrderId == orderId) >= 4;
            });

            // Reopen (save + retrieve); order + primary + alt preserved.
            await checkAsync("Gallery order + primary + alt persisted and retrieved", async () =>
            {
                var resp = await owner.GetAsync($"/api/v1/admin/catalog/products/{productId}");
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var imgs = doc.RootElement.GetProperty("productImages").EnumerateArray().ToList();
                if (imgs.Count != 2) return false;
                var first = imgs.OrderBy(i => i.GetProperty("position").GetInt32()).First();
                var pm = imgs.FirstOrDefault(i => i.GetProperty("isPrimary").GetBoolean());
                return first.GetProperty("mediaAssetId").GetInt32() == mediaId2 // primary ordered first
                    && pm.ValueKind != JsonValueKind.Undefined && pm.GetProperty("mediaAssetId").GetInt32() == mediaId2
                    && imgs.Any(i => i.GetProperty("altText").GetString() == "front view")
                    && imgs.Count(i => i.GetProperty("isPrimary").GetBoolean()) == 1;
            });

            // No duplicate MediaAsset reuse.
            await checkAsync("No duplicate MediaAsset when reused in product", async () =>
            {
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var assetCount = await db.MediaAssets.CountAsync(m => m.Id == mediaId1);
                var linkCount = await db.ProductImages.CountAsync(p => p.MediaAssetId == mediaId1 && p.ProductId == productId);
                return assetCount == 1 && linkCount == 1;
            });

            // Edit images + alt text (full replacement), reorder + change primary.
            await checkAsync("Edit images + alt text + reorder + set primary", async () =>
            {
                var get = await owner.GetAsync($"/api/v1/admin/catalog/products/{productId}");
                var etag = get.Headers.ETag?.Tag.ToString();
                var body = new
                {
                    title = "P2 Image Product " + unique,
                    price = 25m,
                    audienceId,
                    publicationStatus = "published",
                    description = "Has a description",
                    productImages = new object[]
                    {
                        new { mediaAssetId = mediaId1, altText = "updated front", position = 0, isPrimary = true },
                        new { mediaAssetId = mediaId2, altText = "updated back", position = 1 },
                    }
                };
                var req = Auth(HttpMethod.Put, $"/api/v1/admin/catalog/products/{productId}", body, await Csrf(owner));
                req.Headers.TryAddWithoutValidation("If-Match", etag);
                var resp = await owner.SendAsync(req);
                if (resp.StatusCode != HttpStatusCode.OK) return false;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var imgs = doc.RootElement.GetProperty("productImages").EnumerateArray().OrderBy(i => i.GetProperty("position").GetInt32()).ToList();
                return imgs.First().GetProperty("mediaAssetId").GetInt32() == mediaId1
                    && imgs.First().GetProperty("altText").GetString() == "updated front"
                    && imgs.First().GetProperty("isPrimary").GetBoolean();
            });

            // Storefront: product card primary only + product detail full ordered gallery.
            await checkAsync("Storefront product card uses primary image only", async () =>
            {
                var resp = await anonymous.GetAsync("/api/v1/catalog/products?pageSize=50");
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var item = doc.RootElement.GetProperty("items").EnumerateArray().FirstOrDefault(p => p.GetProperty("id").GetInt32() == productId);
                if (item.ValueKind == JsonValueKind.Undefined) return false;
                var imageUrl = item.GetProperty("imageUrl").GetString();
                return imageUrl != null && imageUrl.EndsWith(mediaKey1, StringComparison.Ordinal); // primary == mediaId1 -> key1
            });
            await checkAsync("Storefront product detail full ordered gallery", async () =>
            {
                var resp = await anonymous.GetAsync($"/api/v1/catalog/products/{productId}");
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var imgs = doc.RootElement.GetProperty("images").EnumerateArray().ToList();
                return imgs.Count == 2 && imgs.Any(i => (i.GetProperty("altText").GetString() ?? "").Contains("updated", StringComparison.Ordinal));
            });

            // Blocked media delete + safe delete of unreferenced.
            await checkAsync("Cannot delete MediaAsset used in a product", async () =>
            {
                var resp = await owner.SendAsync(Auth(HttpMethod.Delete, $"/api/v1/admin/media/{mediaId1}", null, await Csrf(owner)));
                return resp.StatusCode == HttpStatusCode.Conflict;
            });
            await checkAsync("Reuse image in more than one product without duplicate upload", async () =>
            {
                var payload = new { title = "P2 Reuse " + unique, price = 5m, audienceId, publicationStatus = "draft", productImages = new object[] { new { mediaAssetId = mediaId2, altText = "reuse" } } };
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/products", payload, await Csrf(owner)));
                if (resp.StatusCode != HttpStatusCode.Created) return false;
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                return await db.MediaAssets.CountAsync(m => m.Id == mediaId2) == 1;
            });

            // ---- Dynamic Departments ----
            int deptId;
            {
                var payload = new { slug = "p2-accessories-" + unique, name = "Accessories", position = 3, isVisible = true, isComingSoon = false, showOnHome = true, imageMediaAssetId = mediaId1 };
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/categories", payload, await Csrf(owner)));
                if (resp.StatusCode != HttpStatusCode.Created) { await checkAsync("Create department", () => Task.FromResult(false)); return; }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                deptId = doc.RootElement.GetProperty("id").GetInt32();
            }
            int childDeptId;
            {
                var payload = new { slug = "p2-accessories-child-" + unique, name = "Accessories child", position = 0, isVisible = true, isComingSoon = false, showOnHome = false, parentId = deptId };
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/categories", payload, await Csrf(owner)));
                if (resp.StatusCode != HttpStatusCode.Created) { await checkAsync("Create child department", () => Task.FromResult(false)); return; }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                childDeptId = doc.RootElement.GetProperty("id").GetInt32();
            }
            await checkAsync("Create department with image + order + home flag", async () =>
            {
                var resp = await anonymous.GetAsync("/api/v1/catalog/categories");
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var c = doc.RootElement.EnumerateArray().FirstOrDefault(x => x.GetProperty("id").GetInt32() == deptId);
                return c.ValueKind != JsonValueKind.Undefined
                    && c.GetProperty("name").GetString() == "Accessories"
                    && c.GetProperty("showOnHome").GetBoolean()
                    && (c.GetProperty("imageUrl").GetString() ?? "").Contains(mediaKey1, StringComparison.Ordinal);
            });
            await checkAsync("Department order + visibility + home toggle persisted", async () =>
            {
                var put = new { slug = "p2-accessories-" + unique, name = "Accessories!", position = 1, isVisible = true, isComingSoon = false, showOnHome = false, imageMediaAssetId = mediaId1 };
                var resp = await owner.SendAsync(Auth(HttpMethod.Put, $"/api/v1/admin/catalog/categories/{deptId}", put, await Csrf(owner)));
                if (resp.StatusCode != HttpStatusCode.OK) return false;
                var pub = await anonymous.GetAsync("/api/v1/catalog/categories");
                using var doc = JsonDocument.Parse(await pub.Content.ReadAsStringAsync());
                var c = doc.RootElement.EnumerateArray().FirstOrDefault(x => x.GetProperty("id").GetInt32() == deptId);
                return c.GetProperty("name").GetString() == "Accessories!" && !c.GetProperty("showOnHome").GetBoolean() && c.GetProperty("position").GetInt32() == 1;
            });
            // Link product to department.
            await checkAsync("Link product to department + appears in category listing", async () =>
            {
                var get = await owner.GetAsync($"/api/v1/admin/catalog/products/{productId}");
                var etag = get.Headers.ETag?.Tag.ToString();
                using var cur = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
                var body = new
                {
                    title = cur.RootElement.GetProperty("title").GetString(),
                    price = cur.RootElement.GetProperty("price").GetDecimal(),
                    audienceId = cur.RootElement.GetProperty("audienceId").GetInt32(),
                    publicationStatus = "published",
                    description = cur.RootElement.GetProperty("description").GetString(),
                    categoryId = childDeptId,
                };
                var req = Auth(HttpMethod.Patch, $"/api/v1/admin/catalog/products/{productId}", new { categoryId = childDeptId }, await Csrf(owner));
                req.Headers.TryAddWithoutValidation("If-Match", etag);
                var patchResp = await owner.SendAsync(req);
                if (patchResp.StatusCode != HttpStatusCode.OK) return false;
                var list = await anonymous.GetAsync($"/api/v1/catalog/products?categorySlug=p2-accessories-{unique}&pageSize=50");
                using var doc = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
                return doc.RootElement.GetProperty("items").EnumerateArray().Any(p => p.GetProperty("id").GetInt32() == productId);
            });
            // Uncategorized support + safe delete reassign.
            await checkAsync("Uncategorized products remain sellable", async () =>
            {
                var payload = new { title = "P2 Uncat " + unique, price = 3m, audienceId, publicationStatus = "published", description = "x", inventoryQuantity = 1, productImages = new object[] { new { mediaAssetId = mediaId1, altText = "a" } } };
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/products", payload, await Csrf(owner)));
                if (resp.StatusCode != HttpStatusCode.Created) return false;
                var list = await anonymous.GetAsync("/api/v1/catalog/products?pageSize=50");
                using var doc = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
                return doc.RootElement.GetProperty("items").EnumerateArray().Any(p => p.GetProperty("title").GetString()!.Contains("P2 Uncat"));
            });
            await checkAsync("Delete department tree reassigns descendant products without data loss", async () =>
            {
                var resp = await owner.SendAsync(Auth(HttpMethod.Delete, $"/api/v1/admin/catalog/categories/{deptId}?reassignProducts=true", null, await Csrf(owner)));
                if (resp.StatusCode != HttpStatusCode.NoContent) return false;
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var stillThere = await db.Products.AnyAsync(p => p.Id == productId);
                var uncategorized = !await db.Products.AnyAsync(p => p.Id == productId && p.CategoryId != null);
                var categoriesRemoved = !await db.Categories.AnyAsync(c => c.Id == deptId || c.Id == childDeptId);
                return stillThere && uncategorized && categoriesRemoved;
            });

            // ---- Marketing Collections (separate from departments) ----
            int collectionId;
            {
                var payload = new { slug = "p2-best-sellers-" + unique, name = "Best Sellers", description = "Top picks", position = 1, navigationEnabled = true, homeEnabled = true, imageMediaAssetId = mediaId1 };
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/collections", payload, await Csrf(owner)));
                if (resp.StatusCode != HttpStatusCode.Created) { await checkAsync("Create collection", () => Task.FromResult(false)); return; }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                collectionId = doc.RootElement.GetProperty("id").GetInt32();
            }
            await checkAsync("Create marketing collection with name+desc+image+order+visibility", async () =>
            {
                var resp = await anonymous.GetAsync("/api/v1/catalog/collections");
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var c = doc.RootElement.EnumerateArray().FirstOrDefault(x => x.GetProperty("id").GetInt32() == collectionId);
                return c.ValueKind != JsonValueKind.Undefined && c.GetProperty("name").GetString() == "Best Sellers"
                    && c.GetProperty("description").GetString() == "Top picks" && c.GetProperty("homeEnabled").GetBoolean();
            });
            await checkAsync("Link products to collection + unlink", async () =>
            {
                var link = await owner.SendAsync(Auth(HttpMethod.Put, $"/api/v1/admin/catalog/collections/{collectionId}/products", new { productIds = new[] { productId } }, await Csrf(owner)));
                if (link.StatusCode != HttpStatusCode.OK) return false;
                var filtered = await anonymous.GetAsync($"/api/v1/catalog/products?collectionSlug=p2-best-sellers-{unique}&pageSize=50");
                using (var doc = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync()))
                {
                    if (!doc.RootElement.GetProperty("items").EnumerateArray().Any(p => p.GetProperty("id").GetInt32() == productId)) return false;
                }
                var unlink = await owner.SendAsync(Auth(HttpMethod.Put, $"/api/v1/admin/catalog/collections/{collectionId}/products", new { productIds = Array.Empty<int>() }, await Csrf(owner)));
                if (unlink.StatusCode != HttpStatusCode.OK) return false;
                var after = await anonymous.GetAsync($"/api/v1/catalog/products?collectionSlug=p2-best-sellers-{unique}&pageSize=50");
                using var doc2 = JsonDocument.Parse(await after.Content.ReadAsStringAsync());
                return !doc2.RootElement.GetProperty("items").EnumerateArray().Any(p => p.GetProperty("id").GetInt32() == productId);
            });
            await checkAsync("Marketing collections are separate from departments", async () =>
            {
                var cats = await anonymous.GetAsync("/api/v1/catalog/categories");
                var cols = await anonymous.GetAsync("/api/v1/catalog/collections");
                var catSlugs = JsonDocument.Parse(await cats.Content.ReadAsStringAsync()).RootElement.EnumerateArray().Select(x => x.GetProperty("slug").GetString()).ToHashSet();
                var colSlugs = JsonDocument.Parse(await cols.Content.ReadAsStringAsync()).RootElement.EnumerateArray().Select(x => x.GetProperty("slug").GetString()).ToHashSet();
                return colSlugs.Contains("p2-best-sellers-" + unique) && !catSlugs.Contains("p2-best-sellers-" + unique);
            });
            await checkAsync("Delete marketing collection", async () =>
            {
                var resp = await owner.SendAsync(Auth(HttpMethod.Delete, $"/api/v1/admin/catalog/collections/{collectionId}", null, await Csrf(owner)));
                return resp.StatusCode == HttpStatusCode.NoContent;
            });
            await checkAsync("Hide department removes it from public categories", async () =>
            {
                var payload = new { slug = "p2-hidden-" + unique, name = "Hidden", position = 9, isVisible = false, isComingSoon = false, showOnHome = true };
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/categories", payload, await Csrf(owner)));
                if (resp.StatusCode != HttpStatusCode.Created) return false;
                var pub = await anonymous.GetAsync("/api/v1/catalog/categories");
                using var doc = JsonDocument.Parse(await pub.Content.ReadAsStringAsync());
                return !doc.RootElement.EnumerateArray().Any(x => (x.GetProperty("slug").GetString() ?? "").Contains("p2-hidden"));
            });
            }
        }
        finally
        {
            await StopPhase2ContextAsync(app, mediaRoot, dp);
        }
    }

    private static async Task<(string Unique, string MediaRoot, string Dp, WebApplication App, int AudienceId, HttpClient Owner, HttpClient Anonymous, HttpClient Viewer)> StartPhase2ContextAsync(string disposableConnection)
    {
        var unique = Guid.NewGuid().ToString("N")[..8];
        var mediaRoot = Path.Combine(Path.GetTempPath(), "kemra-p2-media-" + unique);
        var dp = Path.Combine(Path.GetTempPath(), "kemra-p2-dp-" + unique);
        WebApplication app = null!;
        try
        {
        Directory.CreateDirectory(mediaRoot);
        Directory.CreateDirectory(dp);
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Development");
        Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", disposableConnection);
        Environment.SetEnvironmentVariable("DataProtection__KeyStoragePath", dp);
        Environment.SetEnvironmentVariable("Media__StorageProvider", "local");
        Environment.SetEnvironmentVariable("Media__LocalRoot", mediaRoot);
        // Small configurable ceilings for the video checks below (production: 10MiB image / 50MiB video).
        Environment.SetEnvironmentVariable("Media__MaxUploadBytes", "4096");
        Environment.SetEnvironmentVariable("Media__MaxVideoBytes", "8192");

        app = KemraApi.CreateApp(Array.Empty<string>());
        app.MapPost(SignInRoute, async (string email, SignInManager<ApplicationUser> sm, UserManager<ApplicationUser> um) =>
        {
            var user = await um.FindByEmailAsync(email);
            if (user is null) return Results.NotFound();
            await sm.SignInAsync(user, isPersistent: false);
            return Results.Ok();
        }).AllowAnonymous();

        await app.StartAsync();
        var baseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.FirstOrDefault() ?? "http://127.0.0.1");
        string ownerEmail, viewerEmail;
            int audienceId;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                await db.Database.MigrateAsync(); // disposable DB only
                audienceId = await db.Audiences.Select(a => a.Id).FirstAsync();

                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                if (!await roles.RoleExistsAsync(AdminRoles.Owner)) await roles.CreateAsync(new ApplicationRole { Name = AdminRoles.Owner });
                if (!await roles.RoleExistsAsync("Viewer")) await roles.CreateAsync(new ApplicationRole { Name = "Viewer" });
                // Viewer is authenticated WITH catalog.read but WITHOUT catalog.write, so
                // write attempts must reach authorization and fail 403 (not session 401).
                var viewerRole = await roles.FindByNameAsync("Viewer");
                if (!(await roles.GetClaimsAsync(viewerRole!)).Any(c => c.Type == AdminPermissions.ClaimType && c.Value == AdminPermissions.CatalogRead))
                    await roles.AddClaimAsync(viewerRole!, new Claim(AdminPermissions.ClaimType, AdminPermissions.CatalogRead));
                ownerEmail = await ProvisionAsync(users, "p2-owner-" + unique + "@example.test", AdminRoles.Owner);
                viewerEmail = await ProvisionAsync(users, "p2-viewer-" + unique + "@example.test", "Viewer");
            }

            var owner = await SignedInAsync(baseAddress, ownerEmail);
            var anonymous = NewClient(baseAddress);
            var viewer = await SignedInAsync(baseAddress, viewerEmail);

        return (unique, mediaRoot, dp, app, audienceId, owner, anonymous, viewer);
        }
        catch
        {
            try { await StopPhase2ContextAsync(app, mediaRoot, dp); } catch { }
            throw;
        }
    }

    private static async Task StopPhase2ContextAsync(WebApplication? app, string mediaRoot, string dp)
    {
        if (app is not null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
        try { Directory.Delete(mediaRoot, recursive: true); } catch { }
        try { Directory.Delete(dp, recursive: true); } catch { }
    }

    private static async Task<(int MediaId1, int MediaId2, string MediaKey1)> RunMediaChecksAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync, WebApplication app, HttpClient owner, HttpClient anonymous, string mediaRoot)
    {
            // ---- Media upload (real PNG bytes, real content sniffing, real local storage) ----
            int mediaId1, mediaId2;
            string mediaKey1;
            var png = MinimalPng();
            mediaId1 = await UploadAsync(owner, png, "a.png", "First uploaded image");
            mediaKey1 = await StorageKeyAsync(app, mediaId1);
            await checkAsync("Media upload persists real bytes to local storage (not DB)", async () =>
            {
                var file = Path.Combine(mediaRoot, mediaKey1);
                if (!File.Exists(file)) return false;
                var bytes = await File.ReadAllBytesAsync(file);
                return bytes.SequenceEqual(png); // exact bytes persisted on disk
            });
            await checkAsync("Uploaded media content is served by secure content endpoint", async () =>
            {
                var resp = await anonymous.GetAsync($"/api/v1/media/content/{mediaKey1}");
                var body = await resp.Content.ReadAsByteArrayAsync();
                return resp.StatusCode == HttpStatusCode.OK && body.SequenceEqual(png);
            });
            await checkAsync("Path traversal on media content is rejected", async () =>
                (await anonymous.GetAsync("/api/v1/media/content/..%2F..%2Fetc")).StatusCode == HttpStatusCode.NotFound);
            await checkAsync("Non-image upload is rejected (real content sniffing)", async () =>
            {
                using var form = new MultipartFormDataContent();
                form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("<?php echo 1; ?>")), "file", "x.png");
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/media", null, await Csrf(owner), form));
                return resp.StatusCode == HttpStatusCode.BadRequest;
            });

            // ---- Video upload (Phase 2C): MP4/WebM sniffed as Video; ceilings above are 4096 image / 8192 video ----
            var mp4Bytes = MinimalMp4Padded(5000); // between the image and video ceilings
            var webmBytes = MinimalWebm();
            var mp4MediaId = await UploadAsync(owner, mp4Bytes, "clip.mp4", null);
            var mp4Key = await StorageKeyAsync(app, mp4MediaId);

            await checkAsync("MP4 upload stored as Video with null dimensions", async () =>
            {
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var asset = await db.MediaAssets.AsNoTracking().FirstAsync(m => m.Id == mp4MediaId);
                return asset.Kind == "Video" && asset.MimeType == "video/mp4"
                    && asset.Width is null && asset.Height is null && asset.Bytes == mp4Bytes.LongLength;
            });
            await checkAsync("Uploaded MP4 content is served by the public content endpoint", async () =>
            {
                var resp = await anonymous.GetAsync($"/api/v1/media/content/{mp4Key}");
                var body = await resp.Content.ReadAsByteArrayAsync();
                return resp.StatusCode == HttpStatusCode.OK && body.SequenceEqual(mp4Bytes);
            });
            await checkAsync("PNG bytes named .mp4 are classified as Image by content", async () =>
            {
                var id = await UploadAsync(owner, png, "fake.mp4", null);
                string kind;
                using (var scope = app.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    kind = await db.MediaAssets.AsNoTracking().Where(m => m.Id == id).Select(m => m.Kind).FirstAsync();
                }
                var del = await owner.SendAsync(Auth(HttpMethod.Delete, $"/api/v1/admin/media/{id}", null, await Csrf(owner)));
                return kind == "Image" && del.StatusCode == HttpStatusCode.NoContent;
            });
            await checkAsync("WebM upload stored as Video with null dimensions", async () =>
            {
                var id = await UploadAsync(owner, webmBytes, "clip.webm", null);
                string? kind = null, mime = null;
                int? width = -1;
                using (var scope = app.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var asset = await db.MediaAssets.AsNoTracking().FirstAsync(m => m.Id == id);
                    kind = asset.Kind; mime = asset.MimeType; width = asset.Width;
                }
                var del = await owner.SendAsync(Auth(HttpMethod.Delete, $"/api/v1/admin/media/{id}", null, await Csrf(owner)));
                return kind == "Video" && mime == "video/webm" && width is null && del.StatusCode == HttpStatusCode.NoContent;
            });
            await checkAsync("Image over the image ceiling is rejected even under the video ceiling", async () =>
            {
                using var form = new MultipartFormDataContent();
                form.Add(new ByteArrayContent(OversizedGif(5000)), "file", "big.gif");
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/media", null, await Csrf(owner), form));
                return resp.StatusCode == HttpStatusCode.BadRequest;
            });
            await checkAsync("File over the shared hard ceiling is rejected before sniffing", async () =>
            {
                using var form = new MultipartFormDataContent();
                form.Add(new ByteArrayContent(MinimalMp4Padded(9000)), "file", "huge.mp4");
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/media", null, await Csrf(owner), form));
                return resp.StatusCode == HttpStatusCode.BadRequest;
            });
            await checkAsync("Media upload endpoint carries scoped request and multipart limits", () =>
            {
                var dataSource = app.Services.GetRequiredService<EndpointDataSource>();
                var endpoint = dataSource.Endpoints.OfType<RouteEndpoint>()
                    .FirstOrDefault(e => e.Metadata.GetMetadata<RequestSizeLimitAttribute>() is not null);
                return Task.FromResult(endpoint is not null
                    && endpoint.Metadata.GetMetadata<RequestFormLimitsAttribute>()?.MultipartBodyLengthLimit
                        == Kemra.Api.Endpoints.MediaEndpoints.MediaRequestBodyLimitBytes);
            });
            await checkAsync("B1: global 2 MiB Kestrel limit rejects oversized JSON at the server layer (413)", async () =>
            {
                var huge = new { title = new string('x', 2_600_000), price = 1m, audienceId = 1 };
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/products", huge, await Csrf(owner)));
                return resp.StatusCode == HttpStatusCode.RequestEntityTooLarge;
            });
            await checkAsync("B1: 3 MiB media upload is NOT cut at the global limit (400 from handler ceilings, never 413)", async () =>
            {
                var bytes = new byte[3 * 1024 * 1024];
                MinimalPng().CopyTo(bytes, 0);
                using var form = new MultipartFormDataContent();
                form.Add(new ByteArrayContent(bytes), "file", "huge.png");
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/media", null, await Csrf(owner), form));
                var body = await resp.Content.ReadAsStringAsync();
                return resp.StatusCode == HttpStatusCode.BadRequest
                    && body.Contains("file exceeds size limit", StringComparison.OrdinalIgnoreCase);
            });
            await checkAsync("Safe delete of unreferenced video removes its file", async () =>
            {
                var resp = await owner.SendAsync(Auth(HttpMethod.Delete, $"/api/v1/admin/media/{mp4MediaId}", null, await Csrf(owner)));
                return resp.StatusCode == HttpStatusCode.NoContent && !File.Exists(Path.Combine(mediaRoot, mp4Key));
            });

            mediaId2 = await UploadAsync(owner, MinimalPng(0x40, 0x80, 0xC0), "b.png", "Second image");

            await checkAsync("Safe delete of unreferenced media removes file", async () =>
            {
                var extra = await UploadAsync(owner, MinimalPng(0x10, 0x10, 0x10), "extra.png", null);
                var key = await StorageKeyAsync(app, extra);
                var file = Path.Combine(mediaRoot, key);
                var resp = await owner.SendAsync(Auth(HttpMethod.Delete, $"/api/v1/admin/media/{extra}", null, await Csrf(owner)));
                return resp.StatusCode == HttpStatusCode.NoContent && !File.Exists(file);
            });
            await checkAsync("Update media metadata (alt text)", async () =>
            {
                var resp = await owner.SendAsync(Auth(HttpMethod.Put, $"/api/v1/admin/media/{mediaId2}", new { altText = "library alt" }, await Csrf(owner)));
                if (resp.StatusCode != HttpStatusCode.OK) return false;
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                return await db.MediaAssets.Where(m => m.Id == mediaId2).Select(m => m.AltText).FirstAsync() == "library alt";
            });

            // ---- Phase 2D: kind filter, banner usage counts/delete guard, range+nosniff, image-only category/collection images ----
            var twoDVideoBytes = MinimalMp4Padded(5000); // between image/video test ceilings
            var twoDVideoId = await UploadAsync(owner, twoDVideoBytes, "p2d.mp4", null);
            var twoDVideoKey = await StorageKeyAsync(app, twoDVideoId);
            var twoDUnique = Guid.NewGuid().ToString("N")[..8];
            var twoDCategoryId = 0;
            var twoDCollectionId = 0;

            await checkAsync("Phase 2D default media list excludes video (Image default)", async () =>
            {
                var items = await MediaListItemsAsync(owner, "");
                return items.Any(i => i.GetProperty("id").GetInt32() == mediaId1)
                    && !items.Any(i => i.GetProperty("id").GetInt32() == twoDVideoId)
                    && items.All(i => i.GetProperty("kind").GetString() == "Image");
            });
            await checkAsync("Phase 2D media list kind=Video returns only videos", async () =>
            {
                var items = await MediaListItemsAsync(owner, "?kind=Video");
                return items.Any(i => i.GetProperty("id").GetInt32() == twoDVideoId)
                    && !items.Any(i => i.GetProperty("id").GetInt32() == mediaId1)
                    && items.All(i => i.GetProperty("kind").GetString() == "Video");
            });
            await checkAsync("Phase 2D media list kind=All returns images and videos", async () =>
            {
                var items = await MediaListItemsAsync(owner, "?kind=All");
                return items.Any(i => i.GetProperty("id").GetInt32() == mediaId1 && i.GetProperty("kind").GetString() == "Image")
                    && items.Any(i => i.GetProperty("id").GetInt32() == twoDVideoId && i.GetProperty("kind").GetString() == "Video");
            });
            await checkAsync("Phase 2D media list rejects unknown kind", async () =>
                (await owner.GetAsync("/api/v1/admin/media?kind=Audio")).StatusCode == HttpStatusCode.BadRequest);

            await checkAsync("Phase 2D public video content supports Range with HTTP 206", async () =>
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/media/content/{twoDVideoKey}");
                req.Headers.TryAddWithoutValidation("Range", "bytes=0-9");
                var resp = await anonymous.SendAsync(req);
                var body = await resp.Content.ReadAsByteArrayAsync();
                var range = resp.Content.Headers.ContentRange;
                return resp.StatusCode == HttpStatusCode.PartialContent
                    && range is not null && range.From == 0 && range.To == 9 && range.Length == twoDVideoBytes.LongLength
                    && body.SequenceEqual(twoDVideoBytes.Take(10).ToArray());
            });
            await checkAsync("Phase 2D public media content sends X-Content-Type-Options nosniff", async () =>
            {
                var resp = await anonymous.GetAsync($"/api/v1/media/content/{twoDVideoKey}");
                return resp.StatusCode == HttpStatusCode.OK
                    && resp.Headers.TryGetValues("X-Content-Type-Options", out var values)
                    && values.Any(v => string.Equals(v, "nosniff", StringComparison.OrdinalIgnoreCase));
            });

            // Banner referencing the video as primary media and mediaId1 as poster, inserted
            // directly (no Banner API change in this phase).
            await checkAsync("Phase 2D banner fixture inserted via DbContext", async () =>
            {
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                db.Banners.Add(new Banner
                {
                    MediaAssetId = twoDVideoId,
                    PosterMediaAssetId = mediaId1,
                    Position = 0,
                    IsVisible = false,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                });
                await db.SaveChangesAsync();
                return await db.Banners.AnyAsync(b => b.MediaAssetId == twoDVideoId && b.PosterMediaAssetId == mediaId1);
            });
            await checkAsync("Phase 2D banner counts include primary media in DTO and usageCount", async () =>
            {
                var dto = await MediaByIdAsync(owner, twoDVideoId);
                return dto.GetProperty("bannerMediaCount").GetInt32() == 1
                    && dto.GetProperty("bannerPosterCount").GetInt32() == 0
                    && dto.GetProperty("usageCount").GetInt32() == 1;
            });
            await checkAsync("Phase 2D banner counts include poster media in DTO and usageCount", async () =>
            {
                var dto = await MediaByIdAsync(owner, mediaId1);
                return dto.GetProperty("bannerPosterCount").GetInt32() == 1
                    && dto.GetProperty("bannerMediaCount").GetInt32() == 0;
            });
            await checkAsync("Phase 2D banner counts appear in media list projection", async () =>
            {
                var items = await MediaListItemsAsync(owner, "?kind=All");
                var item = items.FirstOrDefault(i => i.GetProperty("id").GetInt32() == twoDVideoId);
                return item.ValueKind != JsonValueKind.Undefined
                    && item.GetProperty("bannerMediaCount").GetInt32() == 1;
            });
            await checkAsync("Phase 2D deleting banner primary media is blocked with HTTP 409 banner detail", async () =>
            {
                var resp = await owner.SendAsync(Auth(HttpMethod.Delete, $"/api/v1/admin/media/{twoDVideoId}", null, await Csrf(owner)));
                var body = await resp.Content.ReadAsStringAsync();
                return resp.StatusCode == HttpStatusCode.Conflict
                    && body.Contains("banner", StringComparison.OrdinalIgnoreCase);
            });
            await checkAsync("Phase 2D deleting banner poster media is blocked with HTTP 409", async () =>
            {
                var resp = await owner.SendAsync(Auth(HttpMethod.Delete, $"/api/v1/admin/media/{mediaId1}", null, await Csrf(owner)));
                return resp.StatusCode == HttpStatusCode.Conflict;
            });

            await checkAsync("Phase 2D category create rejects video as image", async () =>
            {
                var payload = new { slug = "p2d-cat-" + twoDUnique, name = "P2D Cat", position = 0, isVisible = true, isComingSoon = false, showOnHome = false, imageMediaAssetId = twoDVideoId };
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/categories", payload, await Csrf(owner)));
                return resp.StatusCode == HttpStatusCode.BadRequest;
            });
            await checkAsync("Phase 2D collection create rejects video as image", async () =>
            {
                var payload = new { slug = "p2d-col-" + twoDUnique, name = "P2D Col", description = "x", position = 0, navigationEnabled = true, homeEnabled = false, imageMediaAssetId = twoDVideoId };
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/collections", payload, await Csrf(owner)));
                return resp.StatusCode == HttpStatusCode.BadRequest;
            });
            await checkAsync("Phase 2D category update rejects video as image", async () =>
            {
                var createPayload = new { slug = "p2d-catupd-" + twoDUnique, name = "P2D CatUpd", position = 0, isVisible = true, isComingSoon = false, showOnHome = false, imageMediaAssetId = mediaId1 };
                var create = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/categories", createPayload, await Csrf(owner)));
                if (create.StatusCode != HttpStatusCode.Created) return false;
                using (var doc = JsonDocument.Parse(await create.Content.ReadAsStringAsync()))
                    twoDCategoryId = doc.RootElement.GetProperty("id").GetInt32();
                var updatePayload = new { slug = "p2d-catupd-" + twoDUnique, name = "P2D CatUpd", position = 0, isVisible = true, isComingSoon = false, showOnHome = false, imageMediaAssetId = twoDVideoId };
                var resp = await owner.SendAsync(Auth(HttpMethod.Put, $"/api/v1/admin/catalog/categories/{twoDCategoryId}", updatePayload, await Csrf(owner)));
                return resp.StatusCode == HttpStatusCode.BadRequest;
            });
            await checkAsync("Phase 2D collection update rejects video as image", async () =>
            {
                var createPayload = new { slug = "p2d-colupd-" + twoDUnique, name = "P2D ColUpd", description = "x", position = 0, navigationEnabled = true, homeEnabled = false, imageMediaAssetId = mediaId1 };
                var create = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/catalog/collections", createPayload, await Csrf(owner)));
                if (create.StatusCode != HttpStatusCode.Created) return false;
                using (var doc = JsonDocument.Parse(await create.Content.ReadAsStringAsync()))
                    twoDCollectionId = doc.RootElement.GetProperty("id").GetInt32();
                var updatePayload = new { slug = "p2d-colupd-" + twoDUnique, name = "P2D ColUpd", description = "x", position = 0, navigationEnabled = true, homeEnabled = false, imageMediaAssetId = twoDVideoId };
                var resp = await owner.SendAsync(Auth(HttpMethod.Put, $"/api/v1/admin/catalog/collections/{twoDCollectionId}", updatePayload, await Csrf(owner)));
                return resp.StatusCode == HttpStatusCode.BadRequest;
            });
            await checkAsync("Phase 2D cleanup removes banner, category, collection and video", async () =>
            {
                using (var scope = app.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    db.Banners.RemoveRange(db.Banners.Where(b => b.MediaAssetId == twoDVideoId || b.PosterMediaAssetId == mediaId1));
                    if (twoDCategoryId > 0)
                    {
                        var category = await db.Categories.FirstOrDefaultAsync(c => c.Id == twoDCategoryId);
                        if (category is not null) db.Categories.Remove(category);
                    }
                    if (twoDCollectionId > 0)
                    {
                        var collection = await db.Collections.FirstOrDefaultAsync(c => c.Id == twoDCollectionId);
                        if (collection is not null) db.Collections.Remove(collection);
                    }
                    await db.SaveChangesAsync();
                }
                var del = await owner.SendAsync(Auth(HttpMethod.Delete, $"/api/v1/admin/media/{twoDVideoId}", null, await Csrf(owner)));
                return del.StatusCode == HttpStatusCode.NoContent
                    && !File.Exists(Path.Combine(mediaRoot, twoDVideoKey));
            });

        return (mediaId1, mediaId2, mediaKey1);
    }

    // ---------- helpers ----------
    private static HttpRequestMessage Auth(HttpMethod method, string path, object? body, string csrf, HttpContent? content = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add(CsrfHeader, csrf);
        req.Content = content ?? (body is not null ? JsonContent.Create(body) : null);
        return req;
    }

    private static async Task<string> Csrf(HttpClient client)
    {
        var resp = await client.GetAsync(Kemra.Api.Endpoints.AuthEndpoints.CsrfRoute);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("token").GetString()!;
    }

    private static string? JsonStringPropertyIgnoreCase(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
        }
        return null;
    }

    private static async Task<int> UploadAsync(HttpClient owner, byte[] png, string name, string? alt)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(png), "file", name);
        var resp = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/media", null, await Csrf(owner), form));
        if (resp.StatusCode != HttpStatusCode.Created) throw new InvalidOperationException("upload failed " + resp.StatusCode + " " + await resp.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var id = doc.RootElement.GetProperty("id").GetInt32();
        if (!string.IsNullOrEmpty(alt))
        {
            await owner.SendAsync(Auth(HttpMethod.Put, $"/api/v1/admin/media/{id}", new { altText = alt }, await Csrf(owner)));
        }
        return id;
    }

    private static async Task<string> StorageKeyAsync(WebApplication app, int mediaId)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return await db.MediaAssets.Where(m => m.Id == mediaId).Select(m => m.StorageKey).FirstAsync();
    }

    private static async Task<List<JsonElement>> MediaListItemsAsync(HttpClient owner, string query)
    {
        var resp = await owner.GetAsync("/api/v1/admin/media" + query);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("items").EnumerateArray().Select(item => item.Clone()).ToList();
    }

    private static async Task<JsonElement> MediaByIdAsync(HttpClient owner, int mediaId)
    {
        var resp = await owner.GetAsync($"/api/v1/admin/media/{mediaId}");
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    // Minimal valid 1x1 PNG. Real bytes, real sniffing.
    private static byte[] MinimalPng(byte r = 0xFF, byte g = 0x00, byte b = 0x00)
    {
        // 1x1 PNG generated by constructing a valid IDAT. Use a known-good 1x1 PNG template + color tweak via CRC recompute is complex;
        // use a fixed known-good 1x1 transparent PNG.
        return KnownPng;
    }

    // Minimal MP4-shaped bytes: ftyp box (isom) + mdat box, zero-padded to the requested length.
    private static byte[] MinimalMp4Padded(int totalLength)
    {
        var head = new byte[]
        {
            0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p',
            (byte)'i', (byte)'s', (byte)'o', (byte)'m', 0, 0, 0, 0,
            (byte)'i', (byte)'s', (byte)'o', (byte)'m', (byte)'i', (byte)'s', (byte)'o', (byte)'2',
            0, 0, 0, 8, (byte)'m', (byte)'d', (byte)'a', (byte)'t'
        };
        var bytes = new byte[Math.Max(totalLength, head.Length)];
        Array.Copy(head, bytes, head.Length);
        return bytes;
    }

    // Minimal WebM-shaped bytes: EBML magic + DocType "webm" + Segment element.
    private static byte[] MinimalWebm() =>
    [
        0x1A, 0x45, 0xDF, 0xA3, 0x42, 0x82, 0x84, (byte)'w', (byte)'e', (byte)'b', (byte)'m',
        0x18, 0x53, 0x80, 0x67, 0xFF, 0xFF, 0xFF, 0xFF
    ];

    // GIF89a 1x1 header/trailer padded to the requested length (validator-complete GIF).
    private static byte[] OversizedGif(int totalLength)
    {
        var bytes = new byte[totalLength];
        var head = Encoding.ASCII.GetBytes("GIF89a");
        Array.Copy(head, bytes, head.Length);
        bytes[6] = 1; // width 1
        bytes[8] = 1; // height 1
        bytes[^1] = 0x3B; // GIF trailer
        return bytes;
    }

    // Known-good 1x1 PNG (89 50 4E 47 ...), real signature + IHDR + IDAT + IEND with valid CRCs.
    private static readonly byte[] KnownPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static HttpClient NewClient(Uri baseAddress) => new(new HttpClientHandler
    {
        UseCookies = true,
        ServerCertificateCustomValidationCallback = (_, _, _, _) => true
    })
    { BaseAddress = baseAddress };

    private static async Task<HttpClient> SignedInAsync(Uri baseAddress, string email)
    {
        var client = NewClient(baseAddress);
        await client.PostAsync(SignInRoute + "?email=" + Uri.EscapeDataString(email), null);
        return client;
    }

    private static async Task<string> ProvisionAsync(UserManager<ApplicationUser> users, string email, string role)
    {
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, SecurityStamp = Guid.NewGuid().ToString("N") };
        var created = await users.CreateAsync(user, "P2-Test-Password-9!");
        if (!created.Succeeded) throw new InvalidOperationException("user create failed");
        await users.AddToRoleAsync(user, role);
        return email;
    }
}
