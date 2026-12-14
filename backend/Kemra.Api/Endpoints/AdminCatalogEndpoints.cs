using System.Data;
using System.Data.Common;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kemra.Api.Catalog;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Kemra.Api.Endpoints;

/// <summary>Admin catalog endpoints guarded by per-module permission policies (Owner bypasses centrally) plus CSRF.</summary>
public static class AdminCatalogEndpoints
{
    public const string AdminCatalogGroupRoute = "/api/v1/admin/catalog";
    public const string CategoriesRoute = "/api/v1/admin/catalog/categories";
    public const string CategoryByIdRoute = "/api/v1/admin/catalog/categories/{id}";
    public const string CollectionsRoute = "/api/v1/admin/catalog/collections";
    public const string CollectionByIdRoute = "/api/v1/admin/catalog/collections/{id}";
    public const string ProductsRoute = "/api/v1/admin/catalog/products";
    public const string ProductByIdRoute = ProductsRoute + "/{id}";
    private const string CategoriesRelativeRoute = "/categories";
    private const string CategoryByIdRelativeRoute = "/categories/{id}";
    private const string CollectionsRelativeRoute = "/collections";
    private const string CollectionByIdRelativeRoute = "/collections/{id}";
    private const string CollectionProductsRelativeRoute = "/collections/{id}/products";
    private const string ProductsRelativeRoute = "/products";
    private const string ProductByIdRelativeRoute = "/products/{id}";

    // Mirrors Category.Slug/Name nvarchar(128) and the unique IX_Categories_Slug index.
    public const int CategorySlugMaxLength = 128;
    public const int CategoryNameMaxLength = 128;

    // Mirrors Collection.Slug/Name nvarchar(128) and the unique IX_Collections_Slug index.
    public const int CollectionSlugMaxLength = 128;
    public const int CollectionNameMaxLength = 128;

    // Mirrors the Product column lengths configured in KemraDbContext.
    public const int ProductTitleMaxLength = 256;
    public const int ProductBrandMaxLength = 128;
    public const int ProductDescriptionMaxLength = 4000;
    public const int ProductSeoTitleMaxLength = 256;
    public const int ProductSeoDescriptionMaxLength = 4000;
    public const int ProductSeoHandleMaxLength = 256;
    public const int ProductTagsMaxLength = 2000;
    public const int ProductImageMaxCount = 6;
    public const string MaxProductImagesConfigKey = "Catalog:MaxProductImages";
    public const int ProductImageUrlMaxLength = 2048;

    /// <summary>Stable reason codes for admin-originated inventory movements.</summary>
    public const string AdminAdjustmentMovementReason = "AdminAdjustment";

    /// <summary>Opening stock recorded when a product or variant is created with an initial quantity.</summary>
    public const string InitialStockMovementReason = "InitialStock";

    // Known SQL Server unique index names. Unique violations are only mapped to a specific
    // business conflict when the failing index can be identified from the provider error.
    public const string ProductSeoHandleIndex = "IX_Products_SeoHandle";
    public const string VariantSkuIndex = "IX_Variants_Sku";
    public const string VariantBarcodeIndex = "IX_Variants_Barcode";
    public const string VariantOptionsHashIndex = "IX_Variants_ProductId_OptionsHash";
    public const string InventoryProductLevelIndex = "IX_Inventory_ProductId_ProductLevel";
    public const string InventoryVariantLevelIndex = "IX_Inventory_ProductId_VariantId_VariantLevel";
    public const string InventoryMovementBatchInventoryIndex = "IX_InventoryMovements_BatchId_InventoryId";

    /// <summary>
    /// External URL associations use the existing MediaAssets metadata table. No bytes are
    /// uploaded or stored; this provider key only identifies a reusable external reference.
    /// </summary>
    public const string ExternalMediaStorageProvider = "external-url";

    /// <summary>Canonical backend values. unlisted is intentionally not accepted.</summary>
    public static readonly string[] AllowedPublicationStatuses = ["draft", "published", "archived"];

    private static readonly Regex SlugPattern = new(
        "^[a-z0-9]+(?:-[a-z0-9]+)*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ProductOptionKeyPattern = new(
        "^[a-z][a-z0-9_-]{0,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex HtmlTagPattern = new(
        @"<\s*/?\s*([a-zA-Z][a-zA-Z0-9]*)\b[^>]*>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> AllowedDescriptionTags =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "p", "br", "strong", "b", "em", "i", "u", "ul", "ol", "li", "h2", "h3", "blockquote"
        };

    public static IEndpointRouteBuilder MapAdminCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // MapAdminGroup applies the module permission policy plus the marked CSRF filter once. The final
        // route remains /api/v1/admin/catalog/categories for both GET and POST.
        var catalog = endpoints.MapAdminGroup(
            AdminCatalogGroupRoute[AdminEndpointGroups.AdminPrefix.Length..], AdminPermissions.CatalogRead, AdminPermissions.CatalogWrite);
        var orders = endpoints.MapAdminGroup("/orders", AdminPermissions.OrdersRead, AdminPermissions.OrdersUpdate);
        var discounts = endpoints.MapAdminGroup("/discounts", AdminPermissions.DiscountsRead, AdminPermissions.DiscountsWrite);

        discounts.MapGet("", async (KemraDbContext db, CancellationToken cancellationToken) =>
        {
            var items = await db.Discounts.AsNoTracking().OrderBy(item => item.Code)
                .Select(item => new AdminDiscountDto(item.Id, item.Code, item.DiscountType, item.Value, item.MinimumSubtotal, item.StartsAt, item.EndsAt, item.IsActive, item.MaxUsageCount, item.UsageCount))
                .ToListAsync(cancellationToken);
            return Results.Ok(items);
        })
        .WithName("ListAdminDiscounts")
        .WithTags("AdminDiscounts")
        .Produces<IReadOnlyList<AdminDiscountDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        discounts.MapPost("", async (AdminSaveDiscountRequest request, KemraDbContext db, HttpContext httpContext, CancellationToken cancellationToken) =>
        {
            if (!TryValidateDiscount(request, out var code, out var type, out var errors)) return Results.ValidationProblem(errors);
            var actorId = await ResolveVerifiedActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return DiscountSaveUnavailable();
            var discount = new Discount { Code = code, DiscountType = type, Value = request.Value, MinimumSubtotal = request.MinimumSubtotal, StartsAt = request.StartsAt, EndsAt = request.EndsAt, IsActive = request.IsActive, MaxUsageCount = request.MaxUsageCount.IsPresent ? request.MaxUsageCount.Value : null };
            db.Discounts.Add(discount);
            AddAdminAudit(db, actorId.Value, httpContext.TraceIdentifier, "discount.created", "Discount", code,
                null, new { discount.Code, discount.DiscountType, discount.Value, discount.MinimumSubtotal, discount.MaxUsageCount, discount.IsActive }, null, DateTimeOffset.UtcNow);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception)) { return Results.Conflict(new { detail = "A discount with this code already exists." }); }
            // K-2/L2: any other persistence failure (including the audit write in this same
            // SaveChanges) surfaces as 503; the single SaveChanges rolls the mutation back.
            catch (DbUpdateException) { return DiscountSaveUnavailable(); }
            return Results.Created($"/api/v1/admin/discounts/{discount.Id}", ToAdminDiscountDto(discount));
        })
        .WithName("CreateAdminDiscount")
        .WithTags("AdminDiscounts")
        .Produces<AdminDiscountDto>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        discounts.MapPut("/{id:int}", async (int id, AdminSaveDiscountRequest request, KemraDbContext db, HttpContext httpContext, CancellationToken cancellationToken) =>
        {
            if (!TryValidateDiscount(request, out var code, out var type, out var errors)) return Results.ValidationProblem(errors);
            var discount = await db.Discounts.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (discount is null) return Results.NotFound();
            var actorId = await ResolveVerifiedActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return DiscountSaveUnavailable();
            var auditBefore = new { discount.Code, discount.DiscountType, discount.Value, discount.MinimumSubtotal, discount.MaxUsageCount, discount.IsActive };
            discount.Code = code;
            discount.DiscountType = type;
            discount.Value = request.Value;
            discount.MinimumSubtotal = request.MinimumSubtotal;
            discount.StartsAt = request.StartsAt;
            discount.EndsAt = request.EndsAt;
            discount.IsActive = request.IsActive;
            // Presence-aware full replacement: omitted preserves the stored limit,
            // explicit null clears it to unlimited, a value replaces it.
            if (request.MaxUsageCount.IsPresent)
            {
                discount.MaxUsageCount = request.MaxUsageCount.Value;
            }
            AddAdminAudit(db, actorId.Value, httpContext.TraceIdentifier, "discount.updated", "Discount", discount.Id.ToString(),
                auditBefore, new { discount.Code, discount.DiscountType, discount.Value, discount.MinimumSubtotal, discount.MaxUsageCount, discount.IsActive }, null, DateTimeOffset.UtcNow);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { detail = "The discount changed. Reload and retry." }); }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception)) { return Results.Conflict(new { detail = "A discount with this code already exists." }); }
            // K-2/L2: any other persistence failure (including the audit write in this same
            // SaveChanges) surfaces as 503; the single SaveChanges rolls the mutation back.
            catch (DbUpdateException) { return DiscountSaveUnavailable(); }
            return Results.Ok(ToAdminDiscountDto(discount));
        })
        .WithName("UpdateAdminDiscount")
        .WithTags("AdminDiscounts")
        .Produces<AdminDiscountDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        orders.MapGet("", async (KemraDbContext db, CancellationToken cancellationToken) =>
        {
            var items = await db.Orders.AsNoTracking()
                .Include(order => order.CustomerSnapshot)
                .Include(order => order.Items)
                .OrderByDescending(order => order.CreatedAt)
                .Take(200)
                .ToListAsync(cancellationToken);
            return Results.Ok(items.Select(ToAdminOrderDto).ToList());
        })
        .WithName("ListAdminOrders")
        .WithTags("AdminOrders")
        .WithSummary("Lists recent server-persisted orders for the owner dashboard.")
        .Produces<IReadOnlyList<AdminOrderDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        orders.MapPatch("/{id:int}", async (
            int id,
            AdminUpdateOrderStatusRequest request,
            HttpRequest httpRequest,
            HttpResponse httpResponse,
            KemraDbContext db,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var ifMatch = ValidateIfMatchSyntax(httpRequest);
            if (ifMatch != IfMatchResult.Match)
                return Results.Problem(statusCode: ifMatch == IfMatchResult.Missing ? 428 : 400, title: "A current order ETag is required.");
            if ((request.Reason?.Length ?? 0) > 128 || (request.Note?.Length ?? 0) > 2000)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = ["Reason is limited to 128 characters and note to 2000 characters."] });

            var order = await db.Orders.Include(item => item.CustomerSnapshot).Include(item => item.Items)
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (order is null) return Results.NotFound();
            if (CheckIfMatch(httpRequest, order.RowVersion) != IfMatchResult.Match)
                return Results.Problem(statusCode: 412, title: "The order changed. Reload and retry.");

            var orderStatus = request.OrderStatus?.Trim();
            var paymentStatus = request.PaymentStatus?.Trim();
            var fulfillmentStatus = request.FulfillmentStatus?.Trim();
            if ((orderStatus is not null && orderStatus is not ("New" or "Confirmed" or "Cancelled"))
                || (paymentStatus is not null && paymentStatus is not ("Pending" or "Paid"))
                || (fulfillmentStatus is not null && fulfillmentStatus is not ("Unfulfilled" or "Preparing" or "Shipped" or "Delivered")))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["The requested status is not supported."] });

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var now = DateTimeOffset.UtcNow;
            var previousOrderStatus = order.OrderStatus;
            var previousPaymentStatus = order.PaymentStatus;
            var previousFulfillmentStatus = order.FulfillmentStatus;
            var nextOrderStatus = orderStatus ?? order.OrderStatus;
            var nextPaymentStatus = paymentStatus ?? order.PaymentStatus;
            var nextFulfillmentStatus = fulfillmentStatus ?? order.FulfillmentStatus;
            var actorId = await ResolveExistingActorIdAsync(db, httpRequest.HttpContext, cancellationToken);
            var isPaymentReversal = previousPaymentStatus == "Paid" && nextPaymentStatus == "Pending";
            if (isPaymentReversal && string.IsNullOrWhiteSpace(request.Reason))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["A reason is required to reverse a paid status."] });

            var validOrderTransition = nextOrderStatus == previousOrderStatus
                || (previousOrderStatus == "New" && nextOrderStatus is "Confirmed" or "Cancelled")
                || (previousOrderStatus == "Confirmed" && nextOrderStatus == "Cancelled");
            var validFulfillmentTransition = nextFulfillmentStatus == previousFulfillmentStatus
                || (previousFulfillmentStatus == "Unfulfilled" && nextFulfillmentStatus == "Preparing")
                || (previousFulfillmentStatus == "Preparing" && nextFulfillmentStatus == "Shipped")
                || (previousFulfillmentStatus == "Shipped" && nextFulfillmentStatus == "Delivered");
            if (!validOrderTransition || !validFulfillmentTransition)
                return Results.Conflict(new { detail = "This order status transition is not allowed." });
            if (nextPaymentStatus == "Paid" && nextFulfillmentStatus != "Delivered")
                return Results.Conflict(new { detail = "Cash-on-delivery orders can only be marked paid after delivery." });
            if (nextOrderStatus == "Cancelled" && (nextPaymentStatus == "Paid" || nextFulfillmentStatus != "Unfulfilled"))
                return Results.Conflict(new { detail = "A paid or prepared order cannot be cancelled here; resolve its fulfillment or refund first." });

            if (previousFulfillmentStatus != "Shipped" && nextFulfillmentStatus == "Shipped")
            {
                nextOrderStatus = "Confirmed";
                foreach (var line in order.Items)
                {
                    var stock = await db.Inventories.FirstOrDefaultAsync(item => item.ProductId == line.ProductId && item.VariantId == line.VariantId, cancellationToken);
                    if (stock is null || stock.Reserved < line.Quantity || stock.OnHand < line.Quantity)
                        return Results.Conflict(new { detail = "Reserved stock is incomplete. Reload the order and contact support before shipping." });
                    var onHandBefore = stock.OnHand;
                    var reservedBefore = stock.Reserved;
                    stock.OnHand -= line.Quantity;
                    stock.Reserved -= line.Quantity;
                    stock.UpdatedAt = now;
                    db.InventoryMovements.Add(new InventoryMovement
                    {
                        Inventory = stock, OnHandBefore = onHandBefore, OnHandAfter = stock.OnHand,
                        ReservedBefore = reservedBefore, ReservedAfter = stock.Reserved,
                        Reason = "OrderShipped", OrderId = order.Id, UserId = actorId, Note = request.Note, CreatedAt = now
                    });
                }
            }
            if (previousOrderStatus != "Cancelled" && nextOrderStatus == "Cancelled")
            {
                foreach (var line in order.Items)
                {
                    var stock = await db.Inventories.FirstOrDefaultAsync(item => item.ProductId == line.ProductId && item.VariantId == line.VariantId, cancellationToken);
                    if (stock is null || stock.Reserved < line.Quantity)
                        return Results.Conflict(new { detail = "Reserved stock is incomplete. Reload the order before cancelling." });
                    var reservedBefore = stock.Reserved;
                    stock.Reserved -= line.Quantity;
                    stock.UpdatedAt = now;
                    db.InventoryMovements.Add(new InventoryMovement
                    {
                        Inventory = stock, OnHandBefore = stock.OnHand, OnHandAfter = stock.OnHand,
                        ReservedBefore = reservedBefore, ReservedAfter = stock.Reserved,
                        Reason = "OrderCancelled", OrderId = order.Id, UserId = actorId, Note = request.Note, CreatedAt = now
                    });
                }

                if (order.DiscountId is { } discountId)
                {
                    // Restore the consumed use exactly once, inside this same transaction
                    // and keyed by the discount id (never the snapshot text). Zero rows
                    // means the counter drifted: roll the whole cancellation back and
                    // surface a safe, logged 503 instead of losing the restoration.
                    var restored = await db.Discounts
                        .Where(item => item.Id == discountId && item.UsageCount > 0)
                        .ExecuteUpdateAsync(setter => setter.SetProperty(item => item.UsageCount, item => item.UsageCount - 1), cancellationToken);
                    if (restored == 0)
                    {
                        loggerFactory.CreateLogger("DiscountUsageRestoration")
                            .LogError("Discount usage restoration failed for order {OrderId} discount {DiscountId}", order.Id, discountId);
                        await transaction.RollbackAsync(CancellationToken.None);
                        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The order could not be updated.", detail: "The order store is unavailable.");
                    }
                }
            }

            order.OrderStatus = nextOrderStatus;
            order.PaymentStatus = nextPaymentStatus;
            order.FulfillmentStatus = nextFulfillmentStatus;
            order.UpdatedAt = now;
            if (previousOrderStatus != order.OrderStatus)
                db.OrderEvents.Add(new OrderEvent { OrderId = order.Id, EventType = "OrderStatusChanged", PreviousValue = previousOrderStatus, NewValue = order.OrderStatus, Reason = request.Reason, Note = request.Note, OccurredAt = now });
            if (previousPaymentStatus != order.PaymentStatus)
                db.OrderEvents.Add(new OrderEvent { OrderId = order.Id, EventType = "PaymentStatusChanged", PreviousValue = previousPaymentStatus, NewValue = order.PaymentStatus, Reason = request.Reason, Note = request.Note, OccurredAt = now });
            // K-2 scope excludes this order handler: keep its pre-K-2 audit behavior
            // (attribute only when an existing actor resolved) behind the non-null guard.
            if (previousPaymentStatus != order.PaymentStatus && actorId is not null)
                AddAdminAudit(db, actorId.Value, httpRequest.HttpContext.TraceIdentifier,
                    isPaymentReversal ? "order.payment_status.reversed" : "order.payment_status_changed",
                    "Order", order.Id.ToString(),
                    new { PaymentStatus = previousPaymentStatus }, new { PaymentStatus = order.PaymentStatus },
                    request.Reason, now);
            if ((previousOrderStatus != order.OrderStatus || previousFulfillmentStatus != order.FulfillmentStatus) && actorId is not null)
                AddAdminAudit(db, actorId.Value, httpRequest.HttpContext.TraceIdentifier,
                    "order.status_changed",
                    "Order", order.Id.ToString(),
                    new { OrderStatus = previousOrderStatus, FulfillmentStatus = previousFulfillmentStatus },
                    new { OrderStatus = order.OrderStatus, FulfillmentStatus = order.FulfillmentStatus },
                    request.Reason, now);
            if (previousFulfillmentStatus != order.FulfillmentStatus)
                db.OrderEvents.Add(new OrderEvent { OrderId = order.Id, EventType = "FulfillmentStatusChanged", PreviousValue = previousFulfillmentStatus, NewValue = order.FulfillmentStatus, Reason = request.Reason, Note = request.Note, OccurredAt = now });

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Problem(statusCode: 412, title: "The order or stock changed. Reload and retry.");
            }
            catch (DbUpdateException)
            {
                // This path writes InventoryMovements (ship/cancel). Report other store
                // failures as unavailable instead of leaking SQL or claiming a version conflict.
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The order could not be updated.", detail: "The order store is unavailable.");
            }
            SetProductTag(httpResponse, order.RowVersion);
            return Results.Ok(ToAdminOrderDto(order));
        })
        .WithName("UpdateAdminOrderStatus")
        .WithTags("AdminOrders")
        .WithSummary("Updates payment and fulfillment with version checks, history and stock release/fulfillment.")
        .Produces<AdminOrderDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status412PreconditionFailed)
        .ProducesProblem(StatusCodes.Status428PreconditionRequired)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        catalog.MapGet(CategoriesRelativeRoute, async (
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            var items = await ProjectCategories(db.Categories.AsNoTracking().Include(category => category.Image))
                .ToListAsync(cancellationToken);

            return Results.Ok(items);
        })
        .WithName("GetAdminCatalogCategories")
        .WithTags("AdminCatalog")
        .WithSummary("Lists all categories for admin, including hidden ones, in display order.")
        .Produces<IReadOnlyList<AdminCategoryListItemDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        // One no-tracking lookup projects straight to the existing response DTO. Categories
        // have no rowversion, so this read needs no ETag and only the no-store cache header.
        catalog.MapGet(CategoryByIdRelativeRoute, async (
            int id,
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            var category = await db.Categories
                .AsNoTracking()
                .Include(item => item.Image)
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);

            if (category is null)
            {
                return CategoryNotFound();
            }

            return Results.Ok(ToListItem(category));
        })
        .WithName("GetAdminCatalogCategoryById")
        .WithTags("AdminCatalog")
        .WithSummary("Gets one admin category by id without exposing EF entities or navigation properties.")
        .Produces<AdminCategoryListItemDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        catalog.MapPost(CategoriesRelativeRoute, async (
            AdminCreateCategoryRequest request,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateCategoryCreate(request, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            if (values!.ImageMediaAssetId is { } createImageId)
            {
                var createImageKind = await db.MediaAssets
                    .Where(m => m.Id == createImageId)
                    .Select(m => m.Kind)
                    .FirstOrDefaultAsync(cancellationToken);
                if (createImageKind is null)
                {
                    return CategoryReferenceInvalid("imageMediaAssetId", "Image media asset does not exist.");
                }

                if (!string.Equals(createImageKind, "Image", StringComparison.OrdinalIgnoreCase))
                {
                    return CategoryReferenceInvalid("imageMediaAssetId", "Image media asset must be an image.");
                }
            }

            if (values.ParentId is { } createParentId
                && !await db.Categories.AnyAsync(c => c.Id == createParentId, cancellationToken))
            {
                return CategoryReferenceInvalid("parentId", "Parent category does not exist.");
            }

            var actorId = await ResolveVerifiedActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return SaveUnavailable();

            var category = new Category
            {
                Slug = values.Slug,
                Name = values.Name,
                Position = values.Position,
                IsVisible = values.IsVisible,
                IsComingSoon = values.IsComingSoon,
                ShowOnHome = values.ShowOnHome,
                ParentId = values.ParentId,
                ImageMediaAssetId = values.ImageMediaAssetId,
                Description = values.Description
            };

            db.Categories.Add(category);

            // Create needs the identity value for the audit entity id, so the mutation and
            // the audit row are committed as one explicit unit (id assigned by SaveChanges).
            await using var createTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                AddAdminAudit(db, actorId.Value,
                    httpContext.TraceIdentifier, "category.created", "Category", category.Id.ToString(),
                    null, CategoryAuditSnapshot(category), null, DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(cancellationToken);
                await createTransaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueSlugViolation(exception))
            {
                return SlugConflict();
            }
            catch (DbUpdateException)
            {
                return SaveUnavailable();
            }

            return Results.Created(CategoriesRoute, ToListItem(category));
        })
        .WithName("CreateAdminCatalogCategory")
        .WithTags("AdminCatalog")
        .WithSummary("Creates one flat admin category from a whitelisted payload.")
        .Produces<AdminCategoryListItemDto>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Full replacement. Validation runs before FindAsync so an invalid payload never
        // reaches SQL; CSRF is enforced by the group filter before this handler runs.
        catalog.MapPut(CategoryByIdRelativeRoute, async (
            int id,
            AdminUpdateCategoryRequest request,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateCategoryUpdate(request, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var category = await db.Categories.FindAsync(new object[] { id }, cancellationToken);
            if (category is null)
            {
                return CategoryNotFound();
            }

            if (values!.ImageMediaAssetId is { } updateImageId)
            {
                var updateImageKind = await db.MediaAssets
                    .Where(m => m.Id == updateImageId)
                    .Select(m => m.Kind)
                    .FirstOrDefaultAsync(cancellationToken);
                if (updateImageKind is null)
                {
                    return CategoryReferenceInvalid("imageMediaAssetId", "Image media asset does not exist.");
                }

                if (!string.Equals(updateImageKind, "Image", StringComparison.OrdinalIgnoreCase))
                {
                    return CategoryReferenceInvalid("imageMediaAssetId", "Image media asset must be an image.");
                }
            }

            if (values.ParentId is { } updateParentId && updateParentId == id)
            {
                return CategoryReferenceInvalid("parentId", "A category cannot be its own parent.");
            }

            if (values.ParentId is { } updateParentCheck
                && !await db.Categories.AnyAsync(c => c.Id == updateParentCheck && c.Id != id, cancellationToken))
            {
                return CategoryReferenceInvalid("parentId", "Parent category does not exist.");
            }

            if (values.ParentId is { } cycleCheck && await WouldCreateCategoryCycleAsync(db, id, cycleCheck, cancellationToken))
            {
                return CategoryReferenceInvalid("parentId", "Invalid parent; a category cannot be its own ancestor.");
            }

            var actorId = await ResolveVerifiedActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return SaveUnavailable();

            var beforeCategory = CategoryAuditSnapshot(category);
            category.Slug = values.Slug;
            category.Name = values.Name;
            category.Position = values.Position;
            category.IsVisible = values.IsVisible;
            category.IsComingSoon = values.IsComingSoon;
            category.ShowOnHome = values.ShowOnHome;
            category.ParentId = values.ParentId;
            category.ImageMediaAssetId = values.ImageMediaAssetId;
            category.Description = values.Description;

            AddAdminAudit(db, actorId.Value,
                httpContext.TraceIdentifier, "category.updated", "Category", category.Id.ToString(),
                beforeCategory, CategoryAuditSnapshot(category), null, DateTimeOffset.UtcNow);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueSlugViolation(exception))
            {
                return SlugConflict();
            }
            catch (DbUpdateException)
            {
                return SaveUnavailable();
            }

            return Results.Ok(ToListItem(category));
        })
        .WithName("UpdateAdminCatalogCategory")
        .WithTags("AdminCatalog")
        .WithSummary("Replaces one flat admin category, including visibility and position.")
        .Produces<AdminCategoryListItemDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // The data model archives/hides instead of deleting linked records. Deletion is only
        // allowed when nothing references the category; any reference becomes a generic 409.
        // When reassignProducts=true, products in this category are first moved to uncategorized
        // (CategoryId = null) in the same transaction, preserving all product data and links.
        catalog.MapDelete(CategoryByIdRelativeRoute, async (
            int id,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken,
            bool reassignProducts = false) =>
        {
            // Preserve Serializable + cancellation; dispose/rollback in finally. Any DB failure
            // during transaction creation, lookup, reference checks, SaveChanges or commit is
            // mapped to safe responses; SQL details are never exposed.
            IDbContextTransaction? transaction = null;
            var committed = false;
            try
            {
                transaction = await db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);

                var category = await db.Categories.FindAsync(new object[] { id }, cancellationToken);
                if (category is null)
                {
                    return CategoryNotFound();
                }

                var allCategories = await db.Categories.AsNoTracking()
                    .Select(item => new { item.Id, item.ParentId })
                    .ToListAsync(cancellationToken);
                var categoryTreeIds = new HashSet<int> { id };
                var foundDescendant = true;
                while (foundDescendant)
                {
                    foundDescendant = false;
                    foreach (var item in allCategories)
                    {
                        if (item.ParentId is { } parentId
                            && categoryTreeIds.Contains(parentId)
                            && categoryTreeIds.Add(item.Id))
                        {
                            foundDescendant = true;
                        }
                    }
                }

                // The scoped DbContext must not run overlapping operations. Keep every check
                // sequentially awaited + short-circuit on blocking results; no concurrent fan-out.
                var hasBanners = await db.Banners.AnyAsync(banner => banner.CategoryId.HasValue && categoryTreeIds.Contains(banner.CategoryId.Value), cancellationToken);
                if (hasBanners)
                {
                    return CategoryInUse("This section or one of its subcategories is linked to a hero banner. Remove that banner link first.");
                }

                var hasProducts = await db.Products.AnyAsync(product => product.CategoryId.HasValue && categoryTreeIds.Contains(product.CategoryId.Value), cancellationToken);
                if (hasProducts && !reassignProducts)
                {
                    return CategoryInUse("This section or one of its subcategories still has products. Retry and confirm moving them to Uncategorized before deleting the section.");
                }

                // There is no direct Category-Collection FK; a collection link always goes through
                // a product, but the check is explicit so the rule survives model changes.
                var hasCollections = await db.ProductCollections.AnyAsync(
                    link => link.Product.CategoryId.HasValue && categoryTreeIds.Contains(link.Product.CategoryId.Value), cancellationToken);

                // A category with products can only be removed after reassigning those products to
                // uncategorized (no data loss, no broken FK, no lost collection links).
                if (hasCollections && !reassignProducts)
                {
                    return CategoryInUse("This section or one of its subcategories still has products. Retry and confirm moving them to Uncategorized before deleting the section.");
                }

                var actorId = await ResolveVerifiedActorIdAsync(db, httpContext, cancellationToken);
                if (actorId is null)
                {
                    return SaveUnavailable();
                }

                if ((hasProducts || hasCollections) && reassignProducts)
                {
                    var productsInTree = await db.Products
                        .Where(product => product.CategoryId.HasValue && categoryTreeIds.Contains(product.CategoryId.Value))
                        .ToListAsync(cancellationToken);
                    foreach (var product in productsInTree)
                    {
                        product.CategoryId = null;
                    }
                }

                var childCategories = await db.Categories
                    .Where(item => item.Id != id && categoryTreeIds.Contains(item.Id))
                    .ToListAsync(cancellationToken);
                AddAdminAudit(db, actorId.Value,
                    httpContext.TraceIdentifier, "category.deleted", "Category", category.Id.ToString(),
                    CategoryAuditSnapshot(category), null,
                    reassignProducts ? "Products in the deleted tree were reassigned to uncategorized." : null,
                    DateTimeOffset.UtcNow);
                db.Categories.RemoveRange(childCategories);
                db.Categories.Remove(category);

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                committed = true;

                return Results.NoContent();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DbUpdateConcurrencyException)
            {
                return CategoryConcurrencyConflict();
            }
            catch (DbUpdateException exception) when (IsForeignKeyViolation(exception))
            {
                return CategoryInUse();
            }
            catch (DbUpdateException exception) when (IsDeadlock(exception))
            {
                return SaveUnavailable();
            }
            catch (DbUpdateException)
            {
                return SaveUnavailable();
            }
            catch (SqlException sqlException) when (sqlException.Number == ForeignKeyViolationErrorNumber)
            {
                return CategoryInUse();
            }
            catch (SqlException sqlException) when (IsDeadlock(sqlException))
            {
                return SaveUnavailable();
            }
            catch (SqlException)
            {
                return SaveUnavailable();
            }
            catch (DbException)
            {
                return SaveUnavailable();
            }
            finally
            {
                // Explicitly roll back when not committed, then dispose. Rollback/disposal errors
                // never leak SQL; original outcome preserved. Rollback COMPLETION IS NOT GUARANTEED
                // without SQL Server verification (a failed rollback can leave DB state uncertain).
                if (transaction is not null)
                {
                    if (!committed)
                    {
                        try
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                        }
                        catch
                        {
                            // Best-effort rollback; original outcome preserved; no detail exposed.
                        }
                    }

                    try
                    {
                        await transaction.DisposeAsync();
                    }
                    catch
                    {
                        // Best-effort disposal; primary outcome already determined; no detail exposed.
                    }
                }
            }
        })
        .WithName("DeleteAdminCatalogCategory")
        .WithTags("AdminCatalog")
        .WithSummary("Deletes an admin category and its subcategories; linked products are reassigned only after confirmation.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Collections are independent merchandising groups. The same protected group supplies
        // AdminOwnerOnly and the CSRF marker for all four routes below.
        catalog.MapGet(CollectionsRelativeRoute, async (
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            var items = await ProjectCollections(db.Collections.AsNoTracking().Include(collection => collection.Image))
                .ToListAsync(cancellationToken);

            return Results.Ok(items);
        })
        .WithName("GetAdminCatalogCollections")
        .WithTags("AdminCatalog")
        .WithSummary("Lists all admin collections, including hidden ones, in display order.")
        .Produces<IReadOnlyList<AdminCollectionListItemDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        catalog.MapPost(CollectionsRelativeRoute, async (
            AdminCreateCollectionRequest request,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateCollectionCreate(request, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            if (values!.ImageMediaAssetId is { } createCollectionImageId)
            {
                var createCollectionImageKind = await db.MediaAssets
                    .Where(m => m.Id == createCollectionImageId)
                    .Select(m => m.Kind)
                    .FirstOrDefaultAsync(cancellationToken);
                if (createCollectionImageKind is null)
                {
                    return CollectionReferenceInvalid("imageMediaAssetId", "Image media asset does not exist.");
                }

                if (!string.Equals(createCollectionImageKind, "Image", StringComparison.OrdinalIgnoreCase))
                {
                    return CollectionReferenceInvalid("imageMediaAssetId", "Image media asset must be an image.");
                }
            }

            var actorId = await ResolveVerifiedActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return CollectionSaveUnavailable();

            var collection = new Collection
            {
                Slug = values.Slug,
                Name = values.Name,
                Description = values.Description,
                Position = values.Position,
                NavigationEnabled = values.NavigationEnabled,
                HomeEnabled = values.HomeEnabled,
                ImageMediaAssetId = values.ImageMediaAssetId
            };

            db.Collections.Add(collection);

            // Create needs the identity value for the audit entity id, so the mutation and
            // the audit row are committed as one explicit unit (id assigned by SaveChanges).
            await using var createTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                AddAdminAudit(db, actorId.Value,
                    httpContext.TraceIdentifier, "collection.created", "Collection", collection.Id.ToString(),
                    null, CollectionAuditSnapshot(collection), null, DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(cancellationToken);
                await createTransaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueSlugViolation(exception))
            {
                return CollectionSlugConflict();
            }
            catch (DbUpdateException)
            {
                return CollectionSaveUnavailable();
            }

            return Results.Created(CollectionsRoute, ToListItem(collection));
        })
        .WithName("CreateAdminCatalogCollection")
        .WithTags("AdminCatalog")
        .WithSummary("Creates one admin collection from a whitelisted payload.")
        .Produces<AdminCollectionListItemDto>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Full replacement. Validation runs before FindAsync so an invalid payload never
        // reaches SQL; CSRF is enforced by the group filter before this handler runs.
        catalog.MapPut(CollectionByIdRelativeRoute, async (
            int id,
            AdminUpdateCollectionRequest request,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateCollectionUpdate(request, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var collection = await db.Collections.FindAsync(new object[] { id }, cancellationToken);
            if (collection is null)
            {
                return CollectionNotFound();
            }

            if (values!.ImageMediaAssetId is { } updateCollectionImageId)
            {
                var updateCollectionImageKind = await db.MediaAssets
                    .Where(m => m.Id == updateCollectionImageId)
                    .Select(m => m.Kind)
                    .FirstOrDefaultAsync(cancellationToken);
                if (updateCollectionImageKind is null)
                {
                    return CollectionReferenceInvalid("imageMediaAssetId", "Image media asset does not exist.");
                }

                if (!string.Equals(updateCollectionImageKind, "Image", StringComparison.OrdinalIgnoreCase))
                {
                    return CollectionReferenceInvalid("imageMediaAssetId", "Image media asset must be an image.");
                }
            }

            var actorId = await ResolveVerifiedActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return CollectionSaveUnavailable();

            var beforeCollection = CollectionAuditSnapshot(collection);
            collection.Slug = values.Slug;
            collection.Name = values.Name;
            collection.Description = values.Description;
            collection.Position = values.Position;
            collection.NavigationEnabled = values.NavigationEnabled;
            collection.HomeEnabled = values.HomeEnabled;
            collection.ImageMediaAssetId = values.ImageMediaAssetId;

            AddAdminAudit(db, actorId.Value,
                httpContext.TraceIdentifier, "collection.updated", "Collection", collection.Id.ToString(),
                beforeCollection, CollectionAuditSnapshot(collection), null, DateTimeOffset.UtcNow);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueSlugViolation(exception))
            {
                return CollectionSlugConflict();
            }
            catch (DbUpdateException)
            {
                return CollectionSaveUnavailable();
            }

            return Results.Ok(ToListItem(collection));
        })
        .WithName("UpdateAdminCatalogCollection")
        .WithTags("AdminCatalog")
        .WithSummary("Replaces one admin collection, including navigation and home flags.")
        .Produces<AdminCollectionListItemDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Product links are checked directly and banners point to collections with Restrict.
        // Any reference becomes a generic 409; an unlinked collection can be deleted.
        catalog.MapDelete(CollectionByIdRelativeRoute, async (
            int id,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            // Preserve Serializable + cancellation; dispose/rollback in finally. Any DB failure
            // during transaction creation, lookup, reference checks, SaveChanges or commit is
            // mapped to safe responses; SQL details are never exposed.
            IDbContextTransaction? transaction = null;
            var committed = false;
            try
            {
                transaction = await db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);

                var collection = await db.Collections.FindAsync(new object[] { id }, cancellationToken);
                if (collection is null)
                {
                    return CollectionNotFound();
                }

                var hasProducts = await db.ProductCollections.AnyAsync(
                    link => link.CollectionId == id, cancellationToken);
                var hasBanners = await db.Banners.AnyAsync(banner => banner.CollectionId == id, cancellationToken);

                if (hasProducts || hasBanners)
                {
                    return CollectionInUse();
                }

                var actorId = await ResolveVerifiedActorIdAsync(db, httpContext, cancellationToken);
                if (actorId is null)
                {
                    return CollectionSaveUnavailable();
                }

                AddAdminAudit(db, actorId.Value,
                    httpContext.TraceIdentifier, "collection.deleted", "Collection", collection.Id.ToString(),
                    CollectionAuditSnapshot(collection), null, null, DateTimeOffset.UtcNow);
                db.Collections.Remove(collection);

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                committed = true;

                return Results.NoContent();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DbUpdateConcurrencyException)
            {
                return CollectionConcurrencyConflict();
            }
            catch (DbUpdateException exception) when (IsForeignKeyViolation(exception))
            {
                return CollectionInUse();
            }
            catch (DbUpdateException exception) when (IsDeadlock(exception))
            {
                return CollectionSaveUnavailable();
            }
            catch (DbUpdateException)
            {
                return CollectionSaveUnavailable();
            }
            catch (SqlException sqlException) when (sqlException.Number == ForeignKeyViolationErrorNumber)
            {
                return CollectionInUse();
            }
            catch (SqlException sqlException) when (IsDeadlock(sqlException))
            {
                return CollectionSaveUnavailable();
            }
            catch (SqlException)
            {
                return CollectionSaveUnavailable();
            }
            catch (DbException)
            {
                return CollectionSaveUnavailable();
            }
            finally
            {
                // Explicitly roll back when not committed, then dispose. Rollback/disposal errors
                // never leak SQL; original outcome preserved. Rollback COMPLETION IS NOT GUARANTEED
                // without SQL Server verification (a failed rollback can leave DB state uncertain).
                if (transaction is not null)
                {
                    if (!committed)
                    {
                        try
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                        }
                        catch
                        {
                            // Best-effort rollback; original outcome preserved; no detail exposed.
                        }
                    }

                    try
                    {
                        await transaction.DisposeAsync();
                    }
                    catch
                    {
                        // Best-effort disposal; primary outcome already determined; no detail exposed.
                    }
                }
            }
        })
        .WithName("DeleteAdminCatalogCollection")
        .WithTags("AdminCatalog")
        .WithSummary("Deletes one unlinked admin collection; linked ones stay available.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Product links for a marketing collection. Read + replace-set; independent of categories.
        catalog.MapGet(CollectionProductsRelativeRoute, async (
            int id,
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            if (!await db.Collections.AnyAsync(collection => collection.Id == id, cancellationToken))
            {
                return CollectionNotFound();
            }

            var linked = await db.ProductCollections
                .AsNoTracking()
                .Where(link => link.CollectionId == id)
                .OrderBy(link => link.Product.Title)
                .ThenBy(link => link.ProductId)
                .Select(link => new AdminCollectionProductDto(
                    link.ProductId,
                    link.Product.Title,
                    link.Product.PublicationStatus))
                .ToListAsync(cancellationToken);

            return Results.Ok(linked);
        })
        .WithName("GetAdminCatalogCollectionProducts")
        .WithTags("AdminCatalog")
        .WithSummary("Lists products linked to a marketing collection.")
        .Produces<IReadOnlyList<AdminCollectionProductDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        catalog.MapPut(CollectionProductsRelativeRoute, async (
            int id,
            AdminSetCollectionProductsRequest request,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!await db.Collections.AnyAsync(collection => collection.Id == id, cancellationToken))
            {
                return CollectionNotFound();
            }

            var requested = (request?.ProductIds ?? [])
                .Where(productId => productId > 0)
                .Distinct()
                .ToList();

            // Validate every referenced product exists before mutating links.
            var existingProductIds = await db.Products
                .Where(product => requested.Contains(product.Id))
                .Select(product => product.Id)
                .ToListAsync(cancellationToken);
            if (existingProductIds.Count != requested.Count)
            {
                var missing = requested.Except(existingProductIds).OrderBy(productId => productId).ToList();
                return Results.ValidationProblem(new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["productIds"] = [$"Products do not exist: {string.Join(", ", missing)}."]
                });
            }

            var actorId = await ResolveVerifiedActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return CollectionSaveUnavailable();

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var current = await db.ProductCollections.Where(link => link.CollectionId == id).ToListAsync(cancellationToken);
            var keep = requested.ToHashSet();
            db.ProductCollections.RemoveRange(current.Where(link => !keep.Contains(link.ProductId)));
            var present = current.Select(link => link.ProductId).ToHashSet();
            foreach (var productId in requested.Where(productId => !present.Contains(productId)))
            {
                db.ProductCollections.Add(new ProductCollection { CollectionId = id, ProductId = productId });
            }

            AddAdminAudit(db, actorId.Value,
                httpContext.TraceIdentifier, "collection.products_updated", "Collection", id.ToString(),
                new { ProductIds = current.Select(link => link.ProductId).OrderBy(productId => productId).ToArray() },
                new { ProductIds = requested.OrderBy(productId => productId).ToArray() }, null, DateTimeOffset.UtcNow);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                await transaction.RollbackAsync(cancellationToken);
                return CollectionSaveUnavailable();
            }

            var linked = await db.ProductCollections
                .AsNoTracking()
                .Where(link => link.CollectionId == id)
                .OrderBy(link => link.Product.Title)
                .ThenBy(link => link.ProductId)
                .Select(link => new AdminCollectionProductDto(link.ProductId, link.Product.Title, link.Product.PublicationStatus))
                .ToListAsync(cancellationToken);
            return Results.Ok(linked);
        })
        .WithName("SetAdminCatalogCollectionProducts")
        .WithTags("AdminCatalog")
        .WithSummary("Replaces the set of products linked to a marketing collection (link/unlink).")
        .Produces<IReadOnlyList<AdminCollectionProductDto>>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // The admin list is server-paged and ordered newest-first. Only the requested page
        // receives inventory and variant details; product details remain on the single-item route.
        catalog.MapGet(ProductsRelativeRoute, async (
            KemraDbContext db,
            CancellationToken cancellationToken,
            int page = 1,
            int pageSize = AdminProductQueries.DefaultPageSize,
            string? search = null,
            string? status = null) =>
        {
            if (!string.IsNullOrWhiteSpace(status)
                && !AllowedPublicationStatuses.Contains(status.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["status"] = ["Status must be draft, published, or archived."]
                });
            }

            var (currentPage, size) = AdminProductQueries.NormalizePaging(page, pageSize);
            var allProducts = db.Products.AsNoTracking();
            var query = AdminProductQueries.BuildListQuery(allProducts, search, status);
            var total = await query.CountAsync(cancellationToken);

            var statusCounts = await allProducts
                .GroupBy(product => product.PublicationStatus)
                .Select(group => new { Status = group.Key, Count = group.Count() })
                .ToListAsync(cancellationToken);
            var countsByStatus = statusCounts.ToDictionary(
                item => item.Status,
                item => item.Count,
                StringComparer.OrdinalIgnoreCase);
            var counts = new AdminProductStatusCountsDto(
                countsByStatus.GetValueOrDefault("published"),
                countsByStatus.GetValueOrDefault("draft"),
                countsByStatus.GetValueOrDefault("archived"));

            var projected = await ProjectAdminProducts(query)
                .Skip((currentPage - 1) * size)
                .Take(size)
                .ToListAsync(cancellationToken);

            // Inventory is a separate row (VariantId = null) and has no Product navigation in
            // the model. Read only product-level rows for this page.
            var productIds = projected.Select(item => item.Id).ToArray();
            if (productIds.Length == 0)
            {
                return Results.Ok(new AdminProductListPageDto(
                    [], currentPage, size, total, (int)Math.Ceiling(total / (double)size), counts));
            }

            var stockByProduct = await db.Inventories
                .AsNoTracking()
                .Where(stock => stock.VariantId == null && productIds.Contains(stock.ProductId))
                .ToDictionaryAsync(
                    stock => stock.ProductId,
                    stock => new { stock.OnHand, stock.Reserved, stock.RowVersion },
                    cancellationToken);

            var variants = await db.Variants
                .AsNoTracking()
                .Where(variant => productIds.Contains(variant.ProductId))
                .Include(variant => variant.OptionValues)
                    .ThenInclude(option => option.OptionValue)
                        .ThenInclude(value => value.Group)
                .ToListAsync(cancellationToken);
            var variantStock = await db.Inventories.AsNoTracking()
                .Where(stock => stock.VariantId != null && productIds.Contains(stock.ProductId))
                .ToDictionaryAsync(stock => stock.VariantId!.Value, cancellationToken);
            var variantsByProduct = variants.GroupBy(variant => variant.ProductId)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<AdminProductVariantInventoryDto>)group
                    .OrderBy(variant => variant.Id)
                    .Select(variant =>
                    {
                        variantStock.TryGetValue(variant.Id, out var stock);
                        return new AdminProductVariantInventoryDto(
                            variant.Id,
                            variant.Sku,
                            variant.Price,
                            variant.OptionValues.ToDictionary(
                                option => option.OptionValue.Group.Key,
                                option => option.OptionValue.Label,
                                StringComparer.OrdinalIgnoreCase),
                            stock?.OnHand,
                            stock?.Reserved,
                            stock?.RowVersion is { Length: > 0 } rowVersion ? Convert.ToBase64String(rowVersion) : null,
                            variant.CompareAtPrice,
                            variant.CostPerItem,
                            variant.IsActive);
                    })
                    .ToList());

            var items = projected
                .Select(item =>
                {
                    stockByProduct.TryGetValue(item.Id, out var productStock);
                    return item with
                    {
                        InventoryQuantity = productStock?.OnHand ?? item.InventoryQuantity,
                        ReservedQuantity = productStock?.Reserved ?? item.ReservedQuantity,
                        Variants = variantsByProduct.GetValueOrDefault(item.Id, []),
                        InventoryETag = productStock?.RowVersion is { Length: > 0 } rowVersion
                            ? Convert.ToBase64String(rowVersion)
                            : null
                    };
                })
                .ToList();

            return Results.Ok(new AdminProductListPageDto(
                items,
                currentPage,
                size,
                total,
                (int)Math.Ceiling(total / (double)size),
                counts));
        })
        .WithName("GetAdminCatalogProducts")
        .WithTags("AdminCatalog")
        .WithSummary("Lists admin products in bounded, filterable pages, including drafts and archived ones.")
        .Produces<AdminProductListPageDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        catalog.MapGet("/inventory/movements", async (KemraDbContext db, CancellationToken cancellationToken) =>
        {
            var movements = await db.InventoryMovements.AsNoTracking()
                .OrderByDescending(movement => movement.CreatedAt)
                .ThenByDescending(movement => movement.Id)
                .Take(100)
                .Select(movement => new AdminInventoryMovementDto(
                    movement.Id,
                    movement.Inventory.ProductId,
                    movement.Inventory.VariantId,
                    movement.Inventory.Product.Title,
                    movement.Inventory.Variant == null ? null : movement.Inventory.Variant.Sku,
                    movement.OnHandBefore,
                    movement.OnHandAfter,
                    movement.ReservedBefore,
                    movement.ReservedAfter,
                    movement.Reason,
                    movement.Note,
                    movement.BatchId,
                    movement.CreatedAt))
                .ToListAsync(cancellationToken);
            return Results.Ok(movements);
        })
        .WithName("GetAdminInventoryMovements")
        .WithTags("AdminCatalog")
        .WithSummary("Lists the latest server-persisted inventory movements.")
        .Produces<IReadOnlyList<AdminInventoryMovementDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        catalog.MapPut("/inventory/adjustments", async (
            AdminInventoryAdjustmentRequest request,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var changes = request.Changes;
            if (changes is null || changes.Count == 0 || changes.Count > 100)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["changes"] = ["Provide between 1 and 100 inventory changes."] });
            if (changes.Any(change => change.ProductId <= 0 || change.VariantId is <= 0 || change.OnHand < 0))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["changes"] = ["Product and variant ids must be positive and stock cannot be negative."] });
            if (changes.Select(change => (change.ProductId, change.VariantId)).Distinct().Count() != changes.Count)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["changes"] = ["A product inventory row can only appear once in a batch."] });
            if (changes.Any(change => (change.Reason?.Trim().Length ?? 0) is 0 or > 32 || (change.Note?.Length ?? 0) > 2000))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["changes"] = ["Each change needs a reason of up to 32 characters and a note of up to 2000 characters."] });
            if (changes.Any(change => string.Equals(change.Reason?.Trim(), "Other", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(change.Note)))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["changes"] = ["Add a note when the reason is Other."] });

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var batchId = Guid.NewGuid();
            var actorId = await ResolveVerifiedActorIdAsync(db, httpContext, cancellationToken);

            // Validate the whole batch before mutating any tracked row. This keeps early
            // validation returns free of partial inventory or movement changes.
            var prepared = new List<(AdminInventoryAdjustmentInput Change, Inventory? Inventory, int PreviousOnHand, int PreviousReserved)>(changes.Count);
            foreach (var change in changes)
            {
                var product = await db.Products.AsNoTracking()
                    .Where(item => item.Id == change.ProductId)
                    .Select(item => new { item.Id, HasVariants = item.Variants.Any() })
                    .FirstOrDefaultAsync(cancellationToken);
                if (product is null) return Results.NotFound(new { detail = $"Product {change.ProductId} was not found." });
                if (change.VariantId is null && product.HasVariants)
                    return Results.Conflict(new { detail = "Variant products must be adjusted one option at a time." });
                if (change.VariantId is { } variantId && !await db.Variants.AnyAsync(item => item.Id == variantId && item.ProductId == change.ProductId, cancellationToken))
                    return Results.NotFound(new { detail = $"Variant {variantId} does not belong to product {change.ProductId}." });

                var inventory = await db.Inventories.FirstOrDefaultAsync(
                    item => item.ProductId == change.ProductId && item.VariantId == change.VariantId,
                    cancellationToken);
                if (inventory is not null)
                {
                    if (string.IsNullOrWhiteSpace(change.InventoryETag))
                        return Results.Conflict(new { detail = "Inventory ETag is required for an existing row. Reload and retry." });
                    if (!string.Equals(Convert.ToBase64String(inventory.RowVersion ?? []), change.InventoryETag, StringComparison.Ordinal))
                        return Results.Conflict(new { detail = "Inventory changed in another session. Reload and retry." });
                }

                var previousOnHand = inventory?.OnHand ?? 0;
                var previousReserved = inventory?.Reserved ?? 0;
                if (!IsOnHandAtLeastReserved(change.OnHand, previousReserved))
                    return Results.Conflict(new { detail = "On-hand stock cannot be lower than reserved stock." });
                prepared.Add((change, inventory, previousOnHand, previousReserved));
            }

            // K-2 fail-closed: checked after whole-batch validation (404/409 precedence
            // above) but before any inventory row, movement or audit row is created.
            if (actorId is null) return InventorySaveUnavailable();

            var results = new List<AdminInventoryAdjustmentResult>(prepared.Count);
            foreach (var item in prepared)
            {
                var change = item.Change;
                var inventory = item.Inventory;
                if (inventory is null)
                {
                    inventory = new Inventory
                    {
                        ProductId = change.ProductId,
                        VariantId = change.VariantId,
                        OnHand = change.OnHand,
                        Reserved = 0,
                        UpdatedAt = DateTimeOffset.UtcNow
                    };
                    db.Inventories.Add(inventory);
                }
                else
                {
                    inventory.OnHand = change.OnHand;
                    inventory.UpdatedAt = DateTimeOffset.UtcNow;
                }

                if (TryCreateInventoryMovement(
                        inventory,
                        item.PreviousOnHand,
                        change.OnHand,
                        item.PreviousReserved,
                        item.PreviousReserved,
                        AdminAdjustmentMovementReason,
                        batchId,
                        out var movement))
                {
                    movement!.Note = string.IsNullOrWhiteSpace(change.Note) ? null : change.Note.Trim();
                    movement.UserId = actorId;
                    db.InventoryMovements.Add(movement);
                }

                results.Add(new AdminInventoryAdjustmentResult(change.ProductId, change.VariantId, change.OnHand, item.PreviousReserved, ""));
            }

            AddAdminAudit(db, actorId.Value, httpContext.TraceIdentifier, "inventory.adjustments", "InventoryAdjustment", batchId.ToString(),
                prepared.Select(item => new { item.Change.ProductId, item.Change.VariantId, OnHand = item.PreviousOnHand }).ToList(),
                changes.Select(change => new { change.ProductId, change.VariantId, change.OnHand }).ToList(),
                null, DateTimeOffset.UtcNow);

            try
            {
                // One SaveChanges covers every inventory row, movement and audit row in the batch.
                await db.SaveChangesAsync(cancellationToken);
                for (var index = 0; index < results.Count; index++)
                {
                    var result = results[index];
                    var inventory = await db.Inventories.AsNoTracking().SingleAsync(
                        item => item.ProductId == result.ProductId && item.VariantId == result.VariantId,
                        cancellationToken);
                    results[index] = result with { InventoryETag = Convert.ToBase64String(inventory.RowVersion ?? []) };
                }
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.Conflict(new { detail = "Inventory changed in another session. Reload and retry." });
            }
            catch (DbUpdateException exception) when (IsInventoryUniqueIndexViolation(exception))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.Conflict(new { detail = "Inventory for this product or option was created in another session. Reload and retry." });
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.Conflict(new { detail = "Inventory conflicts with an existing unique value. Reload and retry." });
            }
            catch (DbUpdateException)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return InventorySaveUnavailable();
            }

            return Results.Ok(results);
        })
        .WithName("AdjustAdminInventoryBatch")
        .WithTags("AdminCatalog")
        .WithSummary("Adjusts product or variant stock in one transaction and records each movement.")
        .Produces<IReadOnlyList<AdminInventoryAdjustmentResult>>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        catalog.MapPost(ProductsRelativeRoute, async (
            AdminCreateProductRequest request,
            KemraDbContext db,
            IConfiguration configuration,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateProductCreate(request, out var values, out var errors, MaxProductImages(configuration)))
            {
                return Results.ValidationProblem(errors);
            }

            var productValues = values!;
            var optionErrors = NewErrors();
            if (!TryNormalizeProductOptions(request.OptionGroups, request.Variants, optionErrors, out var optionValues))
            {
                return Results.ValidationProblem(optionErrors);
            }
            var variantConfiguration = optionValues;
            var hasVariants = variantConfiguration is not null;
            if (hasVariants && string.Equals(productValues.PublicationStatus, "published", StringComparison.Ordinal)
                && (!variantConfiguration!.Variants.Any(variant => variant.IsActive)
                    || variantConfiguration.Variants.Any(variant => variant.IsActive && variant.Price <= 0)))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["variants"] = ["A published product needs at least one available combination, and every available combination needs a price greater than zero."] });
            }
            var variantStockTotal = hasVariants
                ? variantConfiguration!.Variants.Where(variant => variant.IsActive).Sum(variant => (long)variant.InventoryQuantity)
                : (long?)null;
            if (variantStockTotal > int.MaxValue)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["variants"] = ["Combined variant inventory exceeds the supported quantity."] });
            }

            // Category is optional; only validate reference integrity when a category is supplied.
            Category? category = null;
            if (productValues.CategoryId is { } createCategoryId)
            {
                category = await db.Categories.FindAsync(new object[] { createCategoryId }, cancellationToken);
                if (category is null)
                {
                    return ProductReferenceInvalid("categoryId", "Category does not exist.");
                }
            }

            var audience = await db.Audiences.FindAsync(new object[] { productValues.AudienceId }, cancellationToken);
            if (audience is null)
            {
                return ProductReferenceInvalid("audienceId", "Audience does not exist.");
            }

            var effectiveImages = EffectiveProductImages(productValues) ?? [];
            var saleValidationValues = hasVariants
                ? productValues with
                {
                    Price = variantConfiguration!.Variants.Where(variant => variant.IsActive)
                        .Select(variant => variant.Price)
                        .DefaultIfEmpty(variantConfiguration.Variants.Min(variant => variant.Price))
                        .Min()
                }
                : productValues;
            if (!TryValidateProductSaleReadiness(
                    saleValidationValues,
                    EffectiveImageUrls(effectiveImages),
                    hasVariants ? (int)variantStockTotal!.Value : productValues.InventoryQuantity,
                    0,
                    out var saleErrors))
            {
                return Results.ValidationProblem(saleErrors);
            }

            List<ResolvedProductImage> resolvedImages;
            try
            {
                resolvedImages = await ResolveProductImagesAsync(db, effectiveImages, cancellationToken);
            }
            catch (ProductImageReferenceException exception)
            {
                return ProductReferenceInvalid(exception.Field, exception.Message);
            }

            var actorId = await ResolveVerifiedActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ProductSaveUnavailable();

            var product = new Product
            {
                Title = productValues.Title,
                CategoryId = productValues.CategoryId,
                Category = category,
                AudienceId = productValues.AudienceId,
                Audience = audience,
                Price = hasVariants
                    ? variantConfiguration!.Variants.Where(variant => variant.IsActive).Select(variant => variant.Price).DefaultIfEmpty(variantConfiguration.Variants.Min(variant => variant.Price)).Min()
                    : productValues.Price,
                CompareAtPrice = productValues.CompareAtPrice,
                CostPerItem = productValues.CostPerItem,
                Brand = productValues.Brand,
                Description = productValues.Description,
                SeoTitle = productValues.SeoTitle,
                SeoDescription = productValues.SeoDescription,
                SeoHandle = productValues.SeoHandle,
                PublicationStatus = productValues.PublicationStatus,
                Tags = productValues.Tags,
                Images = BuildProductImages(resolvedImages)
            };

            Inventory? inventory = null;
            if (!hasVariants && productValues.InventoryQuantity is { } quantity)
            {
                inventory = new Inventory
                {
                    Product = product,
                    VariantId = null,
                    OnHand = quantity,
                    Reserved = 0,
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                db.Inventories.Add(inventory);
                if (TryCreateInventoryMovement(inventory, 0, quantity, 0, 0, InitialStockMovementReason, null, out var openingMovement))
                {
                    openingMovement!.UserId = actorId;
                    db.InventoryMovements.Add(openingMovement!);
                }
            }

            db.Products.Add(product);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                AddAdminAudit(db, actorId.Value, httpContext.TraceIdentifier, "product.created", "Product", product.Id.ToString(),
                    null, new { product.Price, product.CompareAtPrice }, null, DateTimeOffset.UtcNow);

                if (variantConfiguration is not null)
                {
                    var groups = variantConfiguration.Groups.Select(group => new ProductOptionGroup
                    {
                        ProductId = product.Id,
                        Key = group.Key!,
                        Label = group.Label!,
                        Position = group.Position
                    }).ToList();
                    db.ProductOptionGroups.AddRange(groups);
                    await db.SaveChangesAsync(cancellationToken);

                    var optionValuesByKey = new Dictionary<string, ProductOptionValue>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (group, inputGroup) in groups.Zip(variantConfiguration.Groups))
                    {
                        foreach (var inputValue in inputGroup.Values!)
                        {
                            var optionValue = new ProductOptionValue
                            {
                                ProductId = product.Id,
                                GroupId = group.Id,
                                Value = inputValue.Value!,
                                Label = inputValue.Label!,
                                Swatch = inputValue.Swatch,
                                Position = inputValue.Position
                            };
                            group.Values.Add(optionValue);
                            optionValuesByKey[$"{group.Key}:{optionValue.Value}"] = optionValue;
                        }
                    }
                    await db.SaveChangesAsync(cancellationToken);

                    var createdVariants = new List<(Variant Variant, AdminProductVariantInput Input)>();
                    foreach (var variantInput in variantConfiguration.Variants)
                    {
                        var selections = new List<VariantOptionValue>();
                        var fingerprintSelections = new List<VariantOptionSelection>();
                        foreach (var group in groups)
                        {
                            var selectedValue = variantInput.Options![group.Key!];
                            var optionValue = optionValuesByKey[$"{group.Key}:{selectedValue}"];
                            selections.Add(new VariantOptionValue
                            {
                                ProductId = product.Id,
                                GroupId = group.Id,
                                OptionValueId = optionValue.Id
                            });
                            fingerprintSelections.Add(new VariantOptionSelection(group.Id, optionValue.Id));
                        }

                        var fingerprint = VariantOptionsFingerprintCalculator.Compute(fingerprintSelections);
                        var variant = new Variant
                        {
                            ProductId = product.Id,
                            Sku = variantInput.Sku,
                            Barcode = variantInput.Barcode,
                            Price = variantInput.Price,
                            CompareAtPrice = variantInput.CompareAtPrice,
                            CostPerItem = variantInput.CostPerItem,
                            IsActive = variantInput.IsActive,
                            OptionsKey = fingerprint.OptionsKey,
                            OptionsHash = fingerprint.OptionsHash,
                            OptionValues = selections
                        };
                        product.Variants.Add(variant);
                        createdVariants.Add((variant, variantInput));
                    }
                    await db.SaveChangesAsync(cancellationToken);

                    foreach (var (variant, variantInput) in createdVariants)
                    {
                        var variantInventory = new Inventory
                        {
                            ProductId = product.Id,
                            VariantId = variant.Id,
                            OnHand = variantInput.InventoryQuantity,
                            Reserved = 0,
                            UpdatedAt = DateTimeOffset.UtcNow
                        };
                        db.Inventories.Add(variantInventory);
                        if (TryCreateInventoryMovement(
                                variantInventory,
                                0,
                                variantInput.InventoryQuantity,
                                0,
                                0,
                                InitialStockMovementReason,
                                null,
                                out var openingMovement))
                        {
                            openingMovement!.UserId = actorId;
                            db.InventoryMovements.Add(openingMovement!);
                        }
                    }
                }

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Create takes no client-supplied product version, so there is no precondition
                // to fail with 412; a rowversion failure on new rows stays store-unavailable
                // (unchanged semantics, pinned by the H-01 unit checks).
                await transaction.RollbackAsync(CancellationToken.None);
                return ProductSaveUnavailable();
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception, ProductSeoHandleIndex))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return ProductSeoHandleConflict();
            }
            catch (DbUpdateException exception) when (IsVariantUniqueIndexViolation(exception))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.Conflict(new { detail = "An option SKU, barcode, or combination conflicts with existing catalog data." });
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return ProductUniqueConflict();
            }
            catch (DbUpdateException)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return ProductSaveUnavailable();
            }

            return Results.Created(ProductsRoute, ToProductListItem(product, inventory));
        })
        .WithName("CreateAdminCatalogProduct")
        .WithTags("AdminCatalog")
        .WithSummary("Creates a simple product or a product with real option combinations and per-variant stock.")
        .Produces<AdminProductListItemDto>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // P2 reads one tracked product for editing. The strong ETag is a quoted base64
        // SQL Server rowversion; no concurrency token or import identity enters the DTO.
        catalog.MapGet(ProductByIdRelativeRoute, async (
            int id,
            KemraDbContext db,
            HttpResponse httpResponse,
            CancellationToken cancellationToken) =>
        {
            var product = await db.Products
                .AsNoTracking()
                .Include(item => item.Category)
                .Include(item => item.Audience)
                .Include(item => item.Images)
                    .ThenInclude(image => image.MediaAsset)
                .Include(item => item.OptionGroups)
                    .ThenInclude(group => group.Values)
                .Include(item => item.Variants)
                    .ThenInclude(variant => variant.OptionValues)
                        .ThenInclude(option => option.OptionValue)
                            .ThenInclude(value => value.Group)
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);

            if (product is null)
            {
                return ProductNotFound();
            }

            var inventory = await db.Inventories
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    stock => stock.ProductId == id && stock.VariantId == null,
                    cancellationToken);
            var variantStock = await db.Inventories.AsNoTracking()
                .Where(stock => stock.ProductId == id && stock.VariantId != null)
                .ToDictionaryAsync(stock => stock.VariantId!.Value, cancellationToken);
            var variantDtos = product.Variants.OrderBy(variant => variant.Id).Select(variant =>
            {
                variantStock.TryGetValue(variant.Id, out var stock);
                return new AdminProductVariantInventoryDto(
                    variant.Id,
                    variant.Sku,
                    variant.Price,
                    variant.OptionValues.ToDictionary(option => option.OptionValue.Group.Key, option => option.OptionValue.Value, StringComparer.OrdinalIgnoreCase),
                    stock?.OnHand,
                    stock?.Reserved,
                    stock?.RowVersion is { Length: > 0 } rowVersion ? Convert.ToBase64String(rowVersion) : null,
                    variant.CompareAtPrice,
                    variant.CostPerItem,
                    variant.IsActive);
            }).ToList();

            SetProductTag(httpResponse, product.RowVersion);
            return Results.Ok(ToProductDetail(product, inventory, variantDtos));
        })
        .WithName("GetAdminCatalogProductById")
        .WithTags("AdminCatalog")
        .WithSummary("Gets one admin product by id with a strong ETag.")
        .Produces<AdminProductDetailDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        catalog.MapPut(ProductsRelativeRoute + "/{id:int}/variants", async (
            int id,
            AdminUpdateProductVariantsRequest request,
            HttpRequest httpRequest,
            HttpResponse httpResponse,
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            var syntax = ValidateIfMatchSyntax(httpRequest);
            if (syntax != IfMatchResult.Match) return IfMatchFailure(syntax);
            var updates = request.Variants;
            if (updates is null || updates.Count is < 1 or > 500
                || updates.Any(item => item.Id <= 0 || item.Price < 0 || item.InventoryQuantity < 0
                    || (item.Sku?.Trim().Length ?? 0) > 128
                    || item.CompareAtPrice is < 0 || item.CostPerItem is < 0
                    || (item.CompareAtPrice is { } compareAt && compareAt < item.Price)))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["variants"] = ["Each option needs valid non-negative prices, stock and a SKU of up to 128 characters."] });
            if (updates.Select(item => item.Id).Distinct().Count() != updates.Count)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["variants"] = ["A variant can only appear once in the update."] });

            var product = await db.Products.Include(item => item.Variants)
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (product is null) return ProductNotFound();
            var match = CheckIfMatch(httpRequest, product.RowVersion);
            if (match != IfMatchResult.Match) return IfMatchFailure(match);
            if (product.Variants.Count == 0 || updates.Count != product.Variants.Count
                || updates.Any(update => product.Variants.All(variant => variant.Id != update.Id)))
                return Results.Conflict(new { detail = "Reload this product; its option list changed." });
            var auditBefore = new { product.Price, product.CompareAtPrice };

            var activePrices = updates.Where(item => item.IsActive).Select(item => item.Price).ToList();
            if (product.PublicationStatus == "published"
                && (activePrices.Count == 0 || updates.Any(item => item.IsActive && !item.InventoryQuantity.HasValue)))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["variants"] = ["A published product must keep an active option with an explicit inventory quantity."] });
            var actorId = await ResolveVerifiedActorIdAsync(db, httpRequest.HttpContext, cancellationToken);
            if (actorId is null) return ProductUpdateUnavailable();

            var batchId = Guid.NewGuid();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            foreach (var update in updates)
            {
                var variant = product.Variants.Single(item => item.Id == update.Id);
                var inventory = await db.Inventories.FirstOrDefaultAsync(item => item.ProductId == id && item.VariantId == variant.Id, cancellationToken);
                if (inventory is not null && update.InventoryQuantity.HasValue && (string.IsNullOrWhiteSpace(update.InventoryETag)
                    || !string.Equals(Convert.ToBase64String(inventory.RowVersion ?? []), update.InventoryETag, StringComparison.Ordinal)))
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Results.Conflict(new { detail = "An option's inventory changed in another session. Reload and retry." });
                }
                if (inventory is not null && update.InventoryQuantity is { } requestedQuantity
                    && !IsOnHandAtLeastReserved(requestedQuantity, inventory.Reserved))
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Results.Conflict(new { detail = "On-hand stock cannot be lower than reserved stock." });
                }

                variant.Sku = string.IsNullOrWhiteSpace(update.Sku) ? null : update.Sku.Trim();
                variant.Price = update.Price;
                variant.CompareAtPrice = update.CompareAtPrice;
                variant.CostPerItem = update.CostPerItem;
                variant.IsActive = update.IsActive;
                if (update.InventoryQuantity is not { } quantity)
                    continue;

                var before = inventory?.OnHand ?? 0;
                var reserved = inventory?.Reserved ?? 0;
                if (inventory is null)
                {
                    inventory = new Inventory { ProductId = id, VariantId = variant.Id, OnHand = quantity, Reserved = 0, UpdatedAt = DateTimeOffset.UtcNow };
                    db.Inventories.Add(inventory);
                }
                else
                {
                    inventory.OnHand = quantity;
                    inventory.UpdatedAt = DateTimeOffset.UtcNow;
                }
                if (TryCreateInventoryMovement(inventory, before, quantity, reserved, reserved, AdminAdjustmentMovementReason, batchId, out var movement))
                {
                    movement!.UserId = actorId;
                    db.InventoryMovements.Add(movement!);
                }
            }
            product.Price = activePrices.Count > 0 ? activePrices.Min() : updates.Min(item => item.Price);
            db.Entry(product).Property(item => item.Price).IsModified = true;
            AddAdminAudit(db, actorId.Value, httpRequest.HttpContext.TraceIdentifier, "product.variants_updated", "Product", product.Id.ToString(),
                auditBefore, new { product.Price, product.CompareAtPrice }, null, DateTimeOffset.UtcNow);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.Problem(statusCode: StatusCodes.Status412PreconditionFailed, title: "The product or inventory changed. Reload and retry.");
            }
            catch (DbUpdateException exception) when (IsVariantUniqueIndexViolation(exception))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.Conflict(new { detail = "An option SKU, barcode, or combination conflicts with existing data. Reload and retry." });
            }
            catch (DbUpdateException exception) when (IsInventoryUniqueIndexViolation(exception))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.Conflict(new { detail = "An option inventory row conflicts with existing data. Reload and retry." });
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return ProductUniqueConflict();
            }
            catch (DbUpdateException)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return ProductUpdateUnavailable();
            }
            SetProductTag(httpResponse, product.RowVersion);
            return Results.NoContent();
        })
        .WithName("UpdateAdminProductVariants")
        .WithTags("AdminCatalog")
        .WithSummary("Updates prices, SKUs, availability and inventory for the product's existing options.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status412PreconditionFailed)
        .ProducesProblem(StatusCodes.Status428PreconditionRequired)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Full replacement. If-Match is checked before any database access, then against the
        // tracked current rowversion, and SaveChanges performs EF concurrency validation.
        catalog.MapPut(ProductByIdRelativeRoute, async (
            int id,
            AdminUpdateProductRequest request,
            HttpRequest httpRequest,
            HttpResponse httpResponse,
            KemraDbContext db,
            IConfiguration configuration,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateProductUpdate(request, out var values, out var errors, MaxProductImages(configuration)))
            {
                return Results.ValidationProblem(errors);
            }

            var ifMatch = ValidateIfMatchSyntax(httpRequest);
            if (ifMatch != IfMatchResult.Match)
            {
                return IfMatchFailure(ifMatch);
            }

            var product = await db.Products
                .Include(item => item.Category)
                .Include(item => item.Audience)
                .Include(item => item.Images)
                    .ThenInclude(image => image.MediaAsset)
                .Include(item => item.OptionGroups)
                    .ThenInclude(group => group.Values)
                .Include(item => item.Variants)
                    .ThenInclude(variant => variant.OptionValues)
                        .ThenInclude(option => option.OptionValue)
                            .ThenInclude(value => value.Group)
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (product is null)
            {
                return ProductNotFound();
            }

            if (CheckIfMatch(httpRequest, product.RowVersion) != IfMatchResult.Match)
            {
                return IfMatchFailure(CheckIfMatch(httpRequest, product.RowVersion));
            }

            var auditBefore = new { product.Price, product.CompareAtPrice };
            var productValues = values!;
            var productVariants = product.Variants.ToList();
            var optionSchemaEdit = request.OptionGroups is not null || request.Variants?.Any(item => item.Options is not null) == true;
            var variantUpdates = request.Variants;
            if (optionSchemaEdit && (productVariants.Count == 0 || request.OptionGroups is null || variantUpdates is null
                || variantUpdates.Count is < 1 or > 500 || variantUpdates.Any(item => item.Options is null)))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["variants"] = ["For a product with options, submit its option groups and every combination together. Products without options cannot be converted while preserving their inventory history."]
                });
            }

            if (!optionSchemaEdit && ((productVariants.Count == 0 && variantUpdates is { Count: > 0 })
                || (productVariants.Count > 0 && variantUpdates is not null && variantUpdates.Count != productVariants.Count)))
            {
                return Results.Conflict(new { detail = "Reload this product; its option list changed." });
            }

            if (productVariants.Count > 0 && productValues.InventoryQuantity is not null)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["inventoryQuantity"] = ["Products with options must use the stock quantity on each option."]
                });
            }

            ValidatedProductOptions? normalizedOptionEdit = null;
            if (optionSchemaEdit)
            {
                var schemaVariantUpdates = variantUpdates!;
                var optionErrors = NewErrors();
                var inputsForValidation = schemaVariantUpdates.Select(item => new AdminProductVariantInput(
                    item.Options,
                    item.Sku,
                    item.Barcode,
                    item.Price,
                    item.CompareAtPrice,
                    item.CostPerItem,
                    item.IsActive,
                    item.InventoryQuantity ?? 0)).ToList();
                if (!TryNormalizeProductOptions(request.OptionGroups, inputsForValidation, optionErrors, out normalizedOptionEdit))
                {
                    return Results.ValidationProblem(optionErrors);
                }

                if (schemaVariantUpdates.Any(item => item.Id is <= 0 || item.Price < 0 || item.InventoryQuantity < 0
                    || (item.Sku?.Trim().Length ?? 0) > 128 || (item.Barcode?.Trim().Length ?? 0) > 128
                    || item.CompareAtPrice is < 0 || item.CostPerItem is < 0
                    || (item.CompareAtPrice is { } compareAt && compareAt < item.Price))
                    || schemaVariantUpdates.Where(item => item.Id.HasValue).Select(item => item.Id).Distinct().Count() != schemaVariantUpdates.Count(item => item.Id.HasValue)
                    || schemaVariantUpdates.Any(item => item.Id.HasValue && productVariants.All(variant => variant.Id != item.Id.Value)))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["variants"] = ["Each option needs valid pricing, stock, and a unique SKU/barcode. Existing option IDs must belong to this product."]
                    });
                }
            }

            if (variantUpdates is not null)
            {
                if (!optionSchemaEdit && (variantUpdates.Any(item => item.Id is null or <= 0 || item.Price < 0 || item.InventoryQuantity < 0
                    || (item.Sku?.Trim().Length ?? 0) > 128
                    || item.CompareAtPrice is < 0 || item.CostPerItem is < 0
                    || (item.CompareAtPrice is { } compareAt && compareAt < item.Price))
                    || variantUpdates.Select(item => item.Id).Distinct().Count() != variantUpdates.Count
                    || variantUpdates.Any(update => productVariants.All(variant => variant.Id != update.Id))))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["variants"] = ["Each saved option needs a valid price, stock quantity and SKU."]
                    });
                }

                var nonEmptySkus = variantUpdates.Select(item => item.Sku?.Trim())
                    .Where(sku => !string.IsNullOrEmpty(sku)).ToList();
                var nonEmptyBarcodes = variantUpdates.Select(item => item.Barcode?.Trim())
                    .Where(barcode => !string.IsNullOrEmpty(barcode)).ToList();
                if (nonEmptySkus.Distinct(StringComparer.OrdinalIgnoreCase).Count() != nonEmptySkus.Count
                    || nonEmptyBarcodes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != nonEmptyBarcodes.Count)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["variants"] = ["SKU values must be unique across the product's options."]
                    });
                }
            }

            // Category is optional; only validate reference integrity when a category is supplied.
            Category? category = null;
            if (productValues.CategoryId is { } updateCategoryId)
            {
                category = await db.Categories.FindAsync(new object[] { updateCategoryId }, cancellationToken);
                if (category is null)
                {
                    return ProductReferenceInvalid("categoryId", "Category does not exist.");
                }
            }

            var audience = await db.Audiences.FindAsync(new object[] { productValues.AudienceId }, cancellationToken);
            if (audience is null)
            {
                return ProductReferenceInvalid("audienceId", "Audience does not exist.");
            }

            var inventory = await db.Inventories.FirstOrDefaultAsync(
                stock => stock.ProductId == id && stock.VariantId == null,
                cancellationToken);

            // Simple-product stock can only be lowered to at least the reserved quantity,
            // regardless of publication status. Products with options are rejected above, so
            // this check covers the draft/archived paths that sale-readiness skips.
            if (productValues.InventoryQuantity is { } requestedSimpleQuantity
                && inventory is not null
                && !IsOnHandAtLeastReserved(requestedSimpleQuantity, inventory.Reserved))
            {
                return Results.Conflict(new { detail = "On-hand stock cannot be lower than reserved stock." });
            }

            var variantInventory = productVariants.Count == 0
                ? new Dictionary<int, Inventory>()
                : await db.Inventories
                    .Where(stock => stock.ProductId == id && stock.VariantId != null)
                    .ToDictionaryAsync(stock => stock.VariantId!.Value, cancellationToken);

            Dictionary<int, AdminProductVariantEditInput>? updatesByVariantId = variantUpdates?
                .Where(item => item.Id.HasValue)
                .ToDictionary(item => item.Id!.Value);
            if (variantUpdates is not null)
            {
                foreach (var update in variantUpdates)
                {
                    if (!update.Id.HasValue) continue;
                    variantInventory.TryGetValue(update.Id.Value, out var currentInventory);
                    if (currentInventory is not null && update.InventoryQuantity.HasValue
                        && (string.IsNullOrWhiteSpace(update.InventoryETag)
                            || !string.Equals(Convert.ToBase64String(currentInventory.RowVersion ?? []), update.InventoryETag, StringComparison.Ordinal)))
                    {
                        return Results.Conflict(new { detail = "An option's inventory changed in another session. Reload and retry." });
                    }

                    if (currentInventory is not null && update.InventoryQuantity is { } requestedQuantity
                        && !IsOnHandAtLeastReserved(requestedQuantity, currentInventory.Reserved))
                    {
                        return Results.Conflict(new { detail = "On-hand stock cannot be lower than reserved stock." });
                    }
                }
            }

            var currentImageUrls = product.Images
                .OrderBy(image => image.Position)
                .Select(image => image.MediaAsset.Url)
                .ToList();
            var effectiveImages = EffectiveProductImages(productValues);
            List<ResolvedProductImage>? resolvedImages = null;
            if (effectiveImages is not null)
            {
                try
                {
                    resolvedImages = await ResolveProductImagesAsync(db, effectiveImages, cancellationToken);
                }
                catch (ProductImageReferenceException exception)
                {
                    return ProductReferenceInvalid(exception.Field, exception.Message);
                }
            }
            var effectiveImageUrls = resolvedImages is not null
                ? resolvedImages.Select(image => image.Asset.Url).ToList()
                : effectiveImages is not null ? EffectiveImageUrls(effectiveImages) : currentImageUrls;

            var actorId = await ResolveVerifiedActorIdAsync(db, httpRequest.HttpContext, cancellationToken);
            if (actorId is null) return ProductUpdateUnavailable();

            IDbContextTransaction? optionTransaction = null;
            if (optionSchemaEdit)
            {
                optionTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
                try
                {
                    variantUpdates = await ReconcileProductOptionsAsync(
                        db,
                        product,
                        normalizedOptionEdit!,
                        variantUpdates!,
                        cancellationToken);
                }
                catch (InvalidOperationException exception)
                {
                    await optionTransaction.RollbackAsync(CancellationToken.None);
                    await optionTransaction.DisposeAsync();
                    optionTransaction = null;
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["variants"] = [exception.Message] });
                }
                catch (DbUpdateConcurrencyException)
                {
                    await optionTransaction.RollbackAsync(CancellationToken.None);
                    await optionTransaction.DisposeAsync();
                    optionTransaction = null;
                    return ProductConcurrencyConflict();
                }
                catch (DbUpdateException exception) when (IsVariantUniqueIndexViolation(exception))
                {
                    await optionTransaction.RollbackAsync(CancellationToken.None);
                    await optionTransaction.DisposeAsync();
                    optionTransaction = null;
                    return Results.Conflict(new { detail = "The option set conflicts with a saved product record. Reload and review its SKU values." });
                }
                catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))
                {
                    await optionTransaction.RollbackAsync(CancellationToken.None);
                    await optionTransaction.DisposeAsync();
                    optionTransaction = null;
                    return ProductUniqueConflict();
                }
                catch (DbUpdateException)
                {
                    await optionTransaction.RollbackAsync(CancellationToken.None);
                    await optionTransaction.DisposeAsync();
                    optionTransaction = null;
                    return ProductSaveUnavailable();
                }

                productVariants = product.Variants.ToList();
                variantInventory = await db.Inventories
                    .Where(stock => stock.ProductId == id && stock.VariantId != null)
                    .ToDictionaryAsync(stock => stock.VariantId!.Value, cancellationToken);
                updatesByVariantId = variantUpdates.ToDictionary(item => item.Id!.Value);
            }

            var activeVariants = productVariants.Where(variant =>
                updatesByVariantId is null
                    ? variant.IsActive
                    : updatesByVariantId.TryGetValue(variant.Id, out var proposedUpdate)
                        ? proposedUpdate.IsActive
                        : variant.IsActive).ToList();
            if (productVariants.Count > 0 && variantUpdates is not null
                && string.Equals(productValues.PublicationStatus, "published", StringComparison.Ordinal)
                && (activeVariants.Count == 0 || activeVariants.Any(variant =>
                    (updatesByVariantId!.TryGetValue(variant.Id, out var proposedUpdate) ? proposedUpdate.Price : variant.Price) <= 0)))
            {
                if (optionTransaction is not null)
                {
                    await optionTransaction.RollbackAsync(CancellationToken.None);
                    await optionTransaction.DisposeAsync();
                    optionTransaction = null;
                }
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["variants"] = ["A published product needs at least one available option, and every available option needs a selling price greater than zero."]
                });
            }

            var activeStockRows = activeVariants.Select(variant =>
            {
                variantInventory.TryGetValue(variant.Id, out var currentInventory);
                var targetQuantity = updatesByVariantId is null
                    ? currentInventory?.OnHand
                    : updatesByVariantId.TryGetValue(variant.Id, out var proposedUpdate)
                        ? proposedUpdate.InventoryQuantity
                        : currentInventory?.OnHand;
                if (updatesByVariantId is not null && !targetQuantity.HasValue)
                    targetQuantity = currentInventory?.OnHand;
                return (Inventory: currentInventory, Quantity: targetQuantity);
            }).ToList();
            var effectiveInventoryQuantity = productVariants.Count > 0
                ? activeStockRows.All(row => row.Quantity.HasValue) ? activeStockRows.Sum(row => row.Quantity!.Value) : null
                : productValues.InventoryQuantity ?? inventory?.OnHand;
            var reservedQuantity = productVariants.Count > 0
                ? activeStockRows.Sum(row => row.Inventory?.Reserved ?? 0)
                : inventory?.Reserved ?? 0;

            if (!TryValidateProductSaleReadiness(
                    productValues,
                    effectiveImageUrls,
                    effectiveInventoryQuantity,
                    reservedQuantity,
                    out var saleErrors))
            {
                if (optionTransaction is not null)
                {
                    await optionTransaction.RollbackAsync(CancellationToken.None);
                    await optionTransaction.DisposeAsync();
                    optionTransaction = null;
                }
                return Results.ValidationProblem(saleErrors);
            }

            // The current token is retained; SaveChanges emits a concurrency predicate.
            product.Title = productValues.Title;
            product.CategoryId = productValues.CategoryId;
            product.Category = category;
            product.AudienceId = productValues.AudienceId;
            product.Audience = audience;
            var activePrices = variantUpdates?.Where(item => item.IsActive).Select(item => item.Price).ToList();
            product.Price = activePrices is { Count: > 0 }
                ? activePrices.Min()
                : productVariants.Count > 0
                    ? (variantUpdates?.Select(item => item.Price).DefaultIfEmpty(productValues.Price).Min()
                        ?? productVariants.Select(item => item.Price).DefaultIfEmpty(productValues.Price).Min())
                    : productValues.Price;
            product.CompareAtPrice = productValues.CompareAtPrice;
            product.CostPerItem = productValues.CostPerItem;
            product.Brand = productValues.Brand;
            product.Description = productValues.Description;
            product.SeoTitle = productValues.SeoTitle;
            product.SeoDescription = productValues.SeoDescription;
            product.SeoHandle = productValues.SeoHandle;
            product.PublicationStatus = productValues.PublicationStatus;
            product.Tags = productValues.Tags;
            if (optionSchemaEdit)
            {
                // Variant and option changes must invalidate the product ETag even when its
                // scalar fields happen to remain byte-for-byte identical.
                db.Entry(product).Property(item => item.Title).IsModified = true;
            }

            if (effectiveImages is not null)
            {
                ReplaceProductImages(db, product, resolvedImages ?? []);
            }

            if (variantUpdates is not null)
            {
                var batchId = Guid.NewGuid();
                foreach (var update in variantUpdates)
                {
                    var variant = productVariants.Single(item => item.Id == update.Id);
                    variant.Sku = string.IsNullOrWhiteSpace(update.Sku) ? null : update.Sku.Trim();
                    variant.Price = update.Price;
                    variant.CompareAtPrice = update.CompareAtPrice;
                    variant.CostPerItem = update.CostPerItem;
                    variant.IsActive = update.IsActive;

                    variantInventory.TryGetValue(variant.Id, out var currentInventory);
                    if (update.InventoryQuantity is not { } requestedQuantity)
                    {
                        continue;
                    }

                    var before = currentInventory?.OnHand ?? 0;
                    var reserved = currentInventory?.Reserved ?? 0;
                    if (currentInventory is null)
                    {
                        currentInventory = new Inventory
                        {
                            ProductId = id,
                            VariantId = variant.Id,
                            OnHand = requestedQuantity,
                            Reserved = 0,
                            UpdatedAt = DateTimeOffset.UtcNow
                        };
                        db.Inventories.Add(currentInventory);
                        variantInventory[variant.Id] = currentInventory;
                    }
                    else
                    {
                        currentInventory.OnHand = requestedQuantity;
                        currentInventory.UpdatedAt = DateTimeOffset.UtcNow;
                    }

                    if (TryCreateInventoryMovement(
                            currentInventory,
                            before,
                            requestedQuantity,
                            reserved,
                            reserved,
                            AdminAdjustmentMovementReason,
                            batchId,
                            out var movement))
                    {
                        movement!.UserId = actorId;
                        db.InventoryMovements.Add(movement!);
                    }
                }
            }

            if (productValues.InventoryQuantity is { } quantity)
            {
                var before = inventory?.OnHand ?? 0;
                var reserved = inventory?.Reserved ?? 0;
                if (inventory is null)
                {
                    inventory = new Inventory
                    {
                        ProductId = product.Id,
                        VariantId = null,
                        OnHand = quantity,
                        Reserved = 0,
                        UpdatedAt = DateTimeOffset.UtcNow
                    };
                    db.Inventories.Add(inventory);
                }
                else
                {
                    inventory.OnHand = quantity;
                    inventory.UpdatedAt = DateTimeOffset.UtcNow;
                }

                if (TryCreateInventoryMovement(
                        inventory,
                        before,
                        quantity,
                        reserved,
                        reserved,
                        AdminAdjustmentMovementReason,
                        Guid.NewGuid(),
                        out var movement))
                {
                    movement!.UserId = actorId;
                    db.InventoryMovements.Add(movement!);
                }
            }

            AddAdminAudit(db, actorId.Value, httpRequest.HttpContext.TraceIdentifier, "product.updated", "Product", product.Id.ToString(),
                auditBefore, new { product.Price, product.CompareAtPrice }, null, DateTimeOffset.UtcNow);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                if (optionTransaction is not null)
                {
                    await optionTransaction.CommitAsync(cancellationToken);
                    await optionTransaction.DisposeAsync();
                    optionTransaction = null;
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                if (optionTransaction is not null) await optionTransaction.RollbackAsync(CancellationToken.None);
                return ProductConcurrencyConflict();
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception, ProductSeoHandleIndex))
            {
                if (optionTransaction is not null) await optionTransaction.RollbackAsync(CancellationToken.None);
                return ProductSeoHandleConflict();
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))
            {
                if (optionTransaction is not null) await optionTransaction.RollbackAsync(CancellationToken.None);
                return ProductUniqueConflict();
            }
            catch (DbUpdateException)
            {
                if (optionTransaction is not null) await optionTransaction.RollbackAsync(CancellationToken.None);
                return ProductUpdateUnavailable();
            }

            SetProductTag(httpResponse, product.RowVersion);
            return Results.Ok(ToProductDetail(product, inventory));
        })
        .WithName("UpdateAdminCatalogProduct")
        .WithTags("AdminCatalog")
        .WithSummary("Updates an admin product and atomically reconciles its option groups, combinations, and inventory without deleting historical variants.")
        .Produces<AdminProductDetailDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status412PreconditionFailed)
        .ProducesProblem(StatusCodes.Status428PreconditionRequired)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // JSON Merge Patch partial update. Presence-aware Optional<T> distinguishes omitted
        // (preserve) vs explicit null (clear nullable; reject required) vs value (apply).
        // If-Match is required and checked before any change; one SaveChanges; no explicit transaction.
        catalog.MapPatch(ProductByIdRelativeRoute, async (
            int id,
            AdminPatchProductRequest patch,
            HttpRequest httpRequest,
            HttpResponse httpResponse,
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            var ifMatch = ValidateIfMatchSyntax(httpRequest);
            if (ifMatch != IfMatchResult.Match)
            {
                return IfMatchFailure(ifMatch);
            }

            var product = await db.Products
                .Include(item => item.Category)
                .Include(item => item.Audience)
                .Include(item => item.Images)
                    .ThenInclude(image => image.MediaAsset)
                .Include(item => item.Variants)
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (product is null)
            {
                return ProductNotFound();
            }

            if (CheckIfMatch(httpRequest, product.RowVersion) != IfMatchResult.Match)
            {
                return IfMatchFailure(CheckIfMatch(httpRequest, product.RowVersion));
            }

            if (patch is null)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["request"] = ["A product patch payload is required."]
                    });
            }

            var auditBefore = new { product.Price, product.CompareAtPrice };

            if (!TryApplyProductPatch(product, patch, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var productValues = values!;

            // Validate Category/Audience references when those fields change, reusing existing rules.
            if (patch.CategoryId.IsPresent
                && productValues.CategoryId is { } patchCategoryId
                && !await db.Categories.AnyAsync(category => category.Id == patchCategoryId, cancellationToken))
            {
                return ProductReferenceInvalid("categoryId", "Category does not exist.");
            }

            if (patch.AudienceId.IsPresent
                && !await db.Audiences.AnyAsync(audience => audience.Id == productValues.AudienceId, cancellationToken))
            {
                return ProductReferenceInvalid("audienceId", "Audience does not exist.");
            }

            var inventory = await db.Inventories.FirstOrDefaultAsync(
                stock => stock.ProductId == id && stock.VariantId == null,
                cancellationToken);

            var currentImageUrls = product.Images
                .OrderBy(image => image.Position)
                .Select(image => image.MediaAsset.Url)
                .ToList();

            int? readinessInventoryQuantity = inventory?.OnHand;
            var readinessReservedQuantity = inventory?.Reserved ?? 0;
            if (product.Variants.Count > 0)
            {
                var activeVariants = product.Variants.Where(variant => variant.IsActive).ToList();
                if (string.Equals(productValues.PublicationStatus, "published", StringComparison.Ordinal)
                    && (activeVariants.Count == 0 || activeVariants.Any(variant => variant.Price <= 0)))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["variants"] = ["A published product needs at least one available option, and every available option needs a selling price greater than zero."]
                    });
                }

                var activeVariantIds = activeVariants.Select(variant => variant.Id).ToList();
                var activeStock = await db.Inventories
                    .Where(stock => stock.ProductId == id && stock.VariantId != null && activeVariantIds.Contains(stock.VariantId.Value))
                    .ToListAsync(cancellationToken);
                readinessInventoryQuantity = activeVariants.Count > 0 && activeStock.Count == activeVariants.Count
                    ? activeStock.Sum(stock => stock.OnHand)
                    : null;
                readinessReservedQuantity = activeStock.Sum(stock => stock.Reserved);
            }

            // PATCH does not edit images or inventory. Sale-readiness for a published product is
            // checked against the current rows, so archiving and draft edits keep working.
            if (!TryValidateProductSaleReadiness(
                    productValues,
                    currentImageUrls,
                    readinessInventoryQuantity,
                    readinessReservedQuantity,
                    out var saleErrors))
            {
                return Results.ValidationProblem(saleErrors);
            }

            var actorId = await ResolveVerifiedActorIdAsync(db, httpRequest.HttpContext, cancellationToken);
            if (actorId is null) return ProductUpdateUnavailable();

            // Apply only supplied patch properties; server-managed Id/RowVersion/Source/SourceKey are never touched.
            if (patch.Title.IsPresent) product.Title = productValues.Title;
            if (patch.CategoryId.IsPresent) product.CategoryId = productValues.CategoryId;
            if (patch.AudienceId.IsPresent) product.AudienceId = productValues.AudienceId;
            if (patch.Price.IsPresent) product.Price = productValues.Price;
            if (patch.CompareAtPrice.IsPresent) product.CompareAtPrice = productValues.CompareAtPrice;
            if (patch.CostPerItem.IsPresent) product.CostPerItem = productValues.CostPerItem;
            if (patch.Brand.IsPresent) product.Brand = productValues.Brand;
            if (patch.Description.IsPresent) product.Description = productValues.Description;
            if (patch.SeoTitle.IsPresent) product.SeoTitle = productValues.SeoTitle;
            if (patch.SeoDescription.IsPresent) product.SeoDescription = productValues.SeoDescription;
            if (patch.SeoHandle.IsPresent) product.SeoHandle = productValues.SeoHandle;
            if (patch.PublicationStatus.IsPresent) product.PublicationStatus = productValues.PublicationStatus;
            if (patch.Tags.IsPresent) product.Tags = productValues.Tags;

            AddAdminAudit(db, actorId.Value, httpRequest.HttpContext.TraceIdentifier, "product.patched", "Product", product.Id.ToString(),
                auditBefore, new { product.Price, product.CompareAtPrice }, null, DateTimeOffset.UtcNow);

            try
            {
                // Single SaveChanges; EF re-applies RowVersion concurrency predicate. No added transaction.
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ProductConcurrencyConflict();
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception, ProductSeoHandleIndex))
            {
                return ProductSeoHandleConflict();
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))
            {
                return ProductUniqueConflict();
            }
            catch (DbUpdateException)
            {
                return ProductUpdateUnavailable();
            }

            SetProductTag(httpResponse, product.RowVersion);
            return Results.Ok(ToProductDetail(product, inventory));
        })
        .WithName("PatchAdminCatalogProduct")
        .WithTags("AdminCatalog")
        .WithSummary("Applies a JSON Merge Patch partial update with optimistic concurrency and CSRF protection. Accepts application/json (backward compatible) and application/merge-patch+json.")
        .Accepts<AdminPatchProductRequest>("application/json", "application/merge-patch+json")
        .Produces<AdminProductDetailDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status412PreconditionFailed)
        .ProducesProblem(StatusCodes.Status428PreconditionRequired)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Permanent deletion is allowed only when no historical order or inventory row exists.
        // Product-owned links are cleaned explicitly in one transaction; shared records are untouched.
        // SERIALIZABLE makes SQL Server take range locks and reject phantom inserts racing the checks.
        catalog.MapDelete(ProductByIdRelativeRoute, async (
            int id,
            HttpRequest httpRequest,
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            var ifMatch = ValidateIfMatchSyntax(httpRequest);
            if (ifMatch != IfMatchResult.Match)
            {
                return IfMatchFailure(ifMatch);
            }

            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken);

            var product = await db.Products.FindAsync(new object[] { id }, cancellationToken);
            if (product is null)
            {
                return ProductNotFound();
            }

            if (CheckIfMatch(httpRequest, product.RowVersion) != IfMatchResult.Match)
            {
                return IfMatchFailure(CheckIfMatch(httpRequest, product.RowVersion));
            }

            // Any order item, in any order state and regardless of order age, is historical.
            // OrderItem.Product is Restrict; OrderItem.Variant is also Restrict and uses
            // (ProductId, VariantId) against Variant.(ProductId, Id).
            var hasOrders = await db.OrderItems.AnyAsync(item => item.ProductId == id, cancellationToken);
            var hasOrderItemVariants = await db.OrderItems.AnyAsync(
                item => item.Variant != null && item.Variant.ProductId == id,
                cancellationToken);
            if (hasOrders || hasOrderItemVariants)
            {
                return ProductDeleteConflict();
            }

            // Every inventory row is retained, including zero-quantity and variant-level stock.
            // Inventory.Product is Restrict; Inventory.Variant is Restrict on the same product.
            var hasInventory = await db.Inventories.AnyAsync(stock => stock.ProductId == id, cancellationToken);
            var hasInventoryVariants = await db.Inventories.AnyAsync(
                stock => stock.Variant != null && stock.Variant.ProductId == id,
                cancellationToken);
            if (hasInventory || hasInventoryVariants)
            {
                return ProductDeleteConflict();
            }

            // InventoryMovement has no direct ProductId; it is blocked through retained Inventory.
            // Any movement requires an Inventory row (InventoryMovement.Inventory Restrict), and any
            // Inventory row for this product (Inventory.Product Restrict) already conflicts above,
            // so a separate InventoryMovements existence query cannot change the result. It is not run.

            var actorId = await ResolveVerifiedActorIdAsync(db, httpRequest.HttpContext, cancellationToken);
            if (actorId is null) return ProductDeleteUnavailable();

            // Only rows owned by this product are eligible for cleanup. Shared Collection,
            // Category, Audience, MediaAsset, Order*, Inventory* and ApplicationUser are never removed.
            var productCollections = await db.ProductCollections
                .Where(link => link.ProductId == id)
                .ToListAsync(cancellationToken);
            var optionGroups = await db.ProductOptionGroups
                .Where(group => group.ProductId == id)
                .ToListAsync(cancellationToken);
            var optionValues = await db.ProductOptionValues
                .Where(value => value.ProductId == id)
                .ToListAsync(cancellationToken);
            var variants = await db.Variants
                .Where(variant => variant.ProductId == id)
                .ToListAsync(cancellationToken);
            var variantOptionValues = await db.VariantOptionValues
                .Where(selection => selection.ProductId == id)
                .ToListAsync(cancellationToken);
            var images = await db.ProductImages
                .Where(image => image.ProductId == id)
                .ToListAsync(cancellationToken);

            // Load every safe-owned row before any mutation. No SaveChanges occurs before this point.
            db.VariantOptionValues.RemoveRange(variantOptionValues);
            db.ProductOptionValues.RemoveRange(optionValues);
            db.Variants.RemoveRange(variants);
            db.ProductOptionGroups.RemoveRange(optionGroups);
            db.ProductImages.RemoveRange(images);
            db.ProductCollections.RemoveRange(productCollections);
            db.Products.Remove(product);

            try
            {
                AddAdminAudit(db, actorId.Value, httpRequest.HttpContext.TraceIdentifier, "product.deleted", "Product", product.Id.ToString(),
                    new { product.Price, product.CompareAtPrice }, null, null, DateTimeOffset.UtcNow);

                // One SaveChanges + Commit makes owned cleanup, audit and product removal atomic.
                // SaveChanges retains the original Product.RowVersion concurrency predicate.
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ProductConcurrencyConflict();
            }
            catch (DbUpdateException exception) when (IsForeignKeyViolation(exception))
            {
                return ProductDeleteConflict();
            }
            catch (DbUpdateException)
            {
                return ProductDeleteUnavailable();
            }

            return Results.NoContent();
        })
        .WithName("DeleteAdminCatalogProduct")
        .WithTags("AdminCatalog")
        .WithSummary("Deletes a product and safe-owned links atomically; order, inventory and shared records are retained.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status412PreconditionFailed)
        .ProducesProblem(StatusCodes.Status428PreconditionRequired)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    /// <summary>
    /// Pure validation and normalisation for POST. Exposed so tests can prove input rules
    /// without a database connection. The returned value contains no EF entity or server Id.
    /// </summary>
    public static bool TryValidateCategoryCreate(
        AdminCreateCategoryRequest? request,
        out AdminCategoryCreateValues? values,
        out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = NewErrors();

        if (request is null)
        {
            errors["request"] = ["A category payload is required."];
            return false;
        }

        if (!TryValidateCategoryFields(
                request.Slug, request.Name, request.Position,
                out var slug, out var name, errors))
        {
            return false;
        }

        if (request.ImageMediaAssetId is <= 0)
        {
            errors["imageMediaAssetId"] = ["ImageMediaAssetId, when supplied, must be a positive id."];
            return false;
        }

        var description = request.Description?.Trim();
        if (description?.Length > KemraDbContext.CategoryDescriptionMaxLength)
        {
            errors["description"] = [$"Description must be at most {KemraDbContext.CategoryDescriptionMaxLength} characters."];
        }

        if (errors.Count > 0)
        {
            return false;
        }

        values = new AdminCategoryCreateValues(
            slug,
            name,
            request.Position,
            request.IsVisible ?? true,
            request.IsComingSoon ?? false,
            request.ShowOnHome ?? true,
            request.ParentId,
            request.ImageMediaAssetId,
            string.IsNullOrWhiteSpace(description) ? null : description);
        return true;
    }

    /// <summary>
    /// Pure validation and normalisation for PUT. Both flags must be present explicitly so a
    /// missing JSON property is reported instead of silently becoming false.
    /// </summary>
    public static bool TryValidateCategoryUpdate(
        AdminUpdateCategoryRequest? request,
        out AdminCategoryCreateValues? values,
        out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = NewErrors();

        if (request is null)
        {
            errors["request"] = ["A category payload is required."];
            return false;
        }

        if (!TryValidateCategoryFields(
                request.Slug, request.Name, request.Position,
                out var slug, out var name, errors))
        {
            return false;
        }

        if (request.IsVisible is null)
        {
            errors["isVisible"] = ["IsVisible is required."];
        }

        if (request.IsComingSoon is null)
        {
            errors["isComingSoon"] = ["IsComingSoon is required."];
        }

        if (request.ImageMediaAssetId is <= 0)
        {
            errors["imageMediaAssetId"] = ["ImageMediaAssetId, when supplied, must be a positive id."];
        }

        var description = request.Description?.Trim();
        if (description?.Length > KemraDbContext.CategoryDescriptionMaxLength)
        {
            errors["description"] = [$"Description must be at most {KemraDbContext.CategoryDescriptionMaxLength} characters."];
        }

        if (errors.Count > 0)
        {
            return false;
        }

        values = new AdminCategoryCreateValues(
            slug,
            name,
            request.Position,
            request.IsVisible!.Value,
            request.IsComingSoon!.Value,
            request.ShowOnHome ?? true,
            request.ParentId,
            request.ImageMediaAssetId,
            string.IsNullOrWhiteSpace(description) ? null : description);
        return true;
    }

    private static Dictionary<string, string[]> NewErrors() =>
        new(StringComparer.OrdinalIgnoreCase);

    private static bool TryValidateCategoryFields(
        string? slugInput,
        string? nameInput,
        int position,
        out string slug,
        out string name,
        Dictionary<string, string[]> errors)
    {
        slug = slugInput?.Trim().ToLowerInvariant() ?? string.Empty;
        name = nameInput?.Trim() ?? string.Empty;

        if (slug.Length == 0)
        {
            errors["slug"] = ["Slug is required."];
        }
        else if (slug.Length > CategorySlugMaxLength)
        {
            errors["slug"] = [$"Slug must be at most {CategorySlugMaxLength} characters."];
        }
        else if (!SlugPattern.IsMatch(slug))
        {
            errors["slug"] = ["Slug must use lowercase letters, digits and single hyphens between them."];
        }

        if (name.Length == 0)
        {
            errors["name"] = ["Name is required."];
        }
        else if (name.Length > CategoryNameMaxLength)
        {
            errors["name"] = [$"Name must be at most {CategoryNameMaxLength} characters."];
        }

        if (position < 0)
        {
            errors["position"] = ["Position must not be negative."];
        }

        return errors.Count == 0;
    }

    private static AdminCategoryListItemDto ToListItem(Category category) =>
        new(category.Id, category.Slug, category.Name, category.Position, category.IsVisible, category.IsComingSoon,
            category.ShowOnHome, category.ParentId, category.ImageMediaAssetId, category.Image?.Url, category.Description);

    private static IResult SlugConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Category slug already exists.",
            detail: "A category with this slug already exists.");

    private static IResult SaveUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Category could not be saved.",
            detail: "The category store is unavailable.");

    /// <summary>True if assigning parentId to categoryId would create a cycle.</summary>
    private static async Task<bool> WouldCreateCategoryCycleAsync(KemraDbContext db, int categoryId, int parentId, CancellationToken cancellationToken)
    {
        var all = await db.Categories.AsNoTracking().Select(c => new { c.Id, c.ParentId }).ToListAsync(cancellationToken);
        var current = (int?)parentId;
        var guard = 0;
        while (current is { } cur && guard++ < all.Count + 1)
        {
            if (cur == categoryId) return true;
            current = all.FirstOrDefault(c => c.Id == cur)?.ParentId;
        }
        return false;
    }

    private static IResult CategoryReferenceInvalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { [field] = [message] });

    private static IResult CategoryNotFound() =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Category not found.",
            detail: "The category does not exist.");

    private static IResult CategoryInUse(string? detail = null) =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Category is in use.",
            detail: detail ?? "The category is referenced by other records and cannot be deleted.");

    private static IResult CategoryConcurrencyConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Category was changed.",
            detail: "The category has changed. Reload and retry.");

    /// <summary>
    /// Maps the unique IX_Categories_Slug violation to 409. No SQL message is ever returned.
    /// </summary>
    private static bool IsUniqueSlugViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && sql.Number is 2601 or 2627)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Stable admin projection. Exposed so tests can inspect the query shape without opening
    /// a connection, inserting rows or changing any data.
    /// </summary>
    public static IQueryable<AdminCategoryListItemDto> ProjectCategories(IQueryable<Category> categories) =>
        categories
            .OrderBy(category => category.Position)
            .ThenBy(category => category.Id)
            .Select(category => new AdminCategoryListItemDto(
                category.Id,
                category.Slug,
                category.Name,
                category.Position,
                category.IsVisible,
                category.IsComingSoon,
                category.ShowOnHome,
                category.ParentId,
                category.ImageMediaAssetId,
                category.Image == null ? null : category.Image.Url,
                category.Description));

    /// <summary>
    /// Pure validation and normalisation for collection POST. No database access and no EF entity.
    /// </summary>
    public static bool TryValidateCollectionCreate(
        AdminCreateCollectionRequest? request,
        out AdminCollectionValues? values,
        out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = NewErrors();

        if (request is null)
        {
            errors["request"] = ["A collection payload is required."];
            return false;
        }

        if (!TryValidateCollectionFields(
                request.Slug, request.Name, request.Position,
                out var slug, out var name, errors))
        {
            return false;
        }

        if (request.ImageMediaAssetId is <= 0)
        {
            errors["imageMediaAssetId"] = ["ImageMediaAssetId, when supplied, must be a positive id."];
            return false;
        }

        var description = TrimToNull(request.Description);
        if (description is { Length: > KemraDbContext.CollectionDescriptionMaxLength })
        {
            errors["description"] = [$"Description must be at most {KemraDbContext.CollectionDescriptionMaxLength} characters."];
            return false;
        }

        values = new AdminCollectionValues(
            slug,
            name,
            request.Position,
            request.NavigationEnabled ?? true,
            request.HomeEnabled ?? true,
            description,
            request.ImageMediaAssetId);
        return true;
    }

    /// <summary>
    /// Pure validation and normalisation for collection PUT. Both flags must be present so a
    /// missing JSON property is reported instead of silently becoming false.
    /// </summary>
    public static bool TryValidateCollectionUpdate(
        AdminUpdateCollectionRequest? request,
        out AdminCollectionValues? values,
        out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = NewErrors();

        if (request is null)
        {
            errors["request"] = ["A collection payload is required."];
            return false;
        }

        if (!TryValidateCollectionFields(
                request.Slug, request.Name, request.Position,
                out var slug, out var name, errors))
        {
            return false;
        }

        if (request.NavigationEnabled is null)
        {
            errors["navigationEnabled"] = ["NavigationEnabled is required."];
        }

        if (request.HomeEnabled is null)
        {
            errors["homeEnabled"] = ["HomeEnabled is required."];
        }

        if (request.ImageMediaAssetId is <= 0)
        {
            errors["imageMediaAssetId"] = ["ImageMediaAssetId, when supplied, must be a positive id."];
        }

        var description = TrimToNull(request.Description);
        if (description is { Length: > KemraDbContext.CollectionDescriptionMaxLength })
        {
            errors["description"] = [$"Description must be at most {KemraDbContext.CollectionDescriptionMaxLength} characters."];
        }

        if (errors.Count > 0)
        {
            return false;
        }

        values = new AdminCollectionValues(
            slug,
            name,
            request.Position,
            request.NavigationEnabled!.Value,
            request.HomeEnabled!.Value,
            description,
            request.ImageMediaAssetId);
        return true;
    }

    private static bool TryValidateCollectionFields(
        string? slugInput,
        string? nameInput,
        int position,
        out string slug,
        out string name,
        Dictionary<string, string[]> errors)
    {
        slug = slugInput?.Trim().ToLowerInvariant() ?? string.Empty;
        name = nameInput?.Trim() ?? string.Empty;

        if (slug.Length == 0)
        {
            errors["slug"] = ["Slug is required."];
        }
        else if (slug.Length > CollectionSlugMaxLength)
        {
            errors["slug"] = [$"Slug must be at most {CollectionSlugMaxLength} characters."];
        }
        else if (!SlugPattern.IsMatch(slug))
        {
            errors["slug"] = ["Slug must use lowercase letters, digits and single hyphens between them."];
        }

        if (name.Length == 0)
        {
            errors["name"] = ["Name is required."];
        }
        else if (name.Length > CollectionNameMaxLength)
        {
            errors["name"] = [$"Name must be at most {CollectionNameMaxLength} characters."];
        }

        if (position < 0)
        {
            errors["position"] = ["Position must not be negative."];
        }

        return errors.Count == 0;
    }

    private static AdminCollectionListItemDto ToListItem(Collection collection) =>
        new(collection.Id, collection.Slug, collection.Name, collection.Description,
            collection.NavigationEnabled, collection.HomeEnabled, collection.Position,
            collection.ImageMediaAssetId, collection.Image?.Url);

    private static IResult CollectionSlugConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Collection slug already exists.",
            detail: "A collection with this slug already exists.");

    private static IResult CollectionSaveUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Collection could not be saved.",
            detail: "The collection store is unavailable.");

    private static IResult CollectionReferenceInvalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { [field] = [message] });

    private static IResult CollectionNotFound() =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Collection not found.",
            detail: "The collection does not exist.");

    private static IResult CollectionInUse() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Collection is in use.",
            detail: "The collection is referenced by other records and cannot be deleted.");

    private static IResult CollectionConcurrencyConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Collection was changed.",
            detail: "The collection has changed. Reload and retry.");

    /// <summary>
    /// Stable admin projection: all collections, including hidden ones, ordered by position
    /// and then Id. Exposed so tests can inspect the query shape without opening a connection.
    /// </summary>
    public static IQueryable<AdminCollectionListItemDto> ProjectCollections(IQueryable<Collection> collections) =>
        collections
            .OrderBy(collection => collection.Position)
            .ThenBy(collection => collection.Id)
            .Select(collection => new AdminCollectionListItemDto(
                collection.Id,
                collection.Slug,
                collection.Name,
                collection.Description,
                collection.NavigationEnabled,
                collection.HomeEnabled,
                collection.Position,
                collection.ImageMediaAssetId,
                collection.Image == null ? null : collection.Image.Url));

    /// <summary>
    /// Pure validation and normalisation for product POST. No database access, no EF entity and
    /// no import identity. PublicationStatus defaults to draft and only the three canonical
    /// backend values are accepted; unlisted is rejected.
    /// </summary>
    public static bool TryValidateProductCreate(
        AdminCreateProductRequest? request,
        out AdminProductCreateValues? values,
        out Dictionary<string, string[]> errors,
        int maxProductImages = ProductImageMaxCount)
    {
        values = null;
        errors = NewErrors();

        if (request is null)
        {
            errors["request"] = ["A product payload is required."];
            return false;
        }

        var title = request.Title?.Trim() ?? string.Empty;
        if (title.Length == 0)
        {
            errors["title"] = ["Title is required."];
        }
        else if (title.Length > ProductTitleMaxLength)
        {
            errors["title"] = [$"Title must be at most {ProductTitleMaxLength} characters."];
        }

        // Category is optional: a simple product is valid without a category.
        // When a CategoryId is supplied it must be a positive reference to an existing category.
        if (request.CategoryId is <= 0)
        {
            errors["categoryId"] = ["CategoryId, when supplied, must be a positive category id."];
        }

        var audienceId = request.AudienceId ?? AudienceIds.NotSpecified;
        if (audienceId <= 0)
        {
            errors["audienceId"] = ["AudienceId must be positive."];
        }

        if (request.Price < 0)
        {
            errors["price"] = ["Price must not be negative."];
        }

        if (request.CompareAtPrice is < 0)
        {
            errors["compareAtPrice"] = ["CompareAtPrice must not be negative."];
        }

        if (request.CostPerItem is < 0)
        {
            errors["costPerItem"] = ["CostPerItem must not be negative."];
        }

        var brand = TrimToNull(request.Brand);
        if (brand?.Length > ProductBrandMaxLength)
        {
            errors["brand"] = [$"Brand must be at most {ProductBrandMaxLength} characters."];
        }

        var description = SanitizeProductDescription(request.Description);
        if (request.Description is not null && description is null)
        {
            errors["description"] = ["Description must contain non-empty text."];
        }
        else if (description?.Length > ProductDescriptionMaxLength)
        {
            errors["description"] = [$"Description must be at most {ProductDescriptionMaxLength} characters."];
        }

        if (!TryNormalizeProductImages(request.Images, errors, out var images, maxProductImages))
        {
            // Individual image errors are already recorded by the helper.
        }

        if (!TryNormalizeProductImageObjects(request.ProductImages, errors, out var productImages, maxProductImages))
        {
            // Individual image errors are already recorded by the helper.
        }

        if (request.InventoryQuantity is < 0)
        {
            errors["inventoryQuantity"] = ["InventoryQuantity must not be negative."];
        }

        var seoTitle = TrimToNull(request.SeoTitle);
        if (seoTitle?.Length > ProductSeoTitleMaxLength)
        {
            errors["seoTitle"] = [$"SeoTitle must be at most {ProductSeoTitleMaxLength} characters."];
        }

        var seoDescription = TrimToNull(request.SeoDescription);
        if (seoDescription?.Length > ProductSeoDescriptionMaxLength)
        {
            errors["seoDescription"] = [$"SeoDescription must be at most {ProductSeoDescriptionMaxLength} characters."];
        }

        var seoHandle = TrimToNull(request.SeoHandle)?.ToLowerInvariant();
        if (seoHandle?.Length > ProductSeoHandleMaxLength)
        {
            errors["seoHandle"] = [$"SeoHandle must be at most {ProductSeoHandleMaxLength} characters."];
        }
        else if (seoHandle is not null && !SlugPattern.IsMatch(seoHandle))
        {
            errors["seoHandle"] = ["SeoHandle must use lowercase letters, digits and single hyphens between them."];
        }

        var publicationStatus = TrimToNull(request.PublicationStatus)?.ToLowerInvariant() ?? "draft";
        if (!AllowedPublicationStatuses.Contains(publicationStatus, StringComparer.Ordinal))
        {
            errors["publicationStatus"] =
                [$"PublicationStatus must be one of: {string.Join(", ", AllowedPublicationStatuses)}."];
        }

        var tags = TrimToNull(request.Tags);
        if (tags?.Length > ProductTagsMaxLength)
        {
            errors["tags"] = [$"Tags must be at most {ProductTagsMaxLength} characters."];
        }

        if (errors.Count > 0)
        {
            return false;
        }

        values = new AdminProductCreateValues(
            title,
            request.CategoryId,
            audienceId,
            request.Price,
            request.CompareAtPrice,
            request.CostPerItem,
            brand,
            description,
            seoTitle,
            seoDescription,
            seoHandle,
            publicationStatus,
            tags,
            images,
            request.InventoryQuantity,
            productImages);
        return true;
    }

    /// <summary>P2 full replacement uses the same pure P1 normalization and validation rules.</summary>
    public static bool TryValidateProductUpdate(
        AdminUpdateProductRequest? request,
        out AdminProductCreateValues? values,
        out Dictionary<string, string[]> errors,
        int maxProductImages = ProductImageMaxCount)
    {
        values = null;
        errors = NewErrors();

        if (request is null)
        {
            errors["request"] = ["A product payload is required."];
            return false;
        }

        return TryValidateProductCreate(
            new AdminCreateProductRequest(
                request.Title,
                request.CategoryId,
                request.AudienceId,
                request.Price,
                request.CompareAtPrice,
                request.CostPerItem,
                request.Brand,
                request.Description,
                request.SeoTitle,
                request.SeoDescription,
                request.SeoHandle,
                request.PublicationStatus,
                request.Tags,
                request.Images,
                request.InventoryQuantity,
                request.ProductImages),
            out values,
            out errors,
            maxProductImages);
    }

    /// <summary>
    /// JSON Merge Patch merge + validation. Builds the final merged product from current DB
    /// values plus only present patch properties, rejects explicit null on required fields,
    /// then reuses <see cref="TryValidateProductCreate"/> on the merged state. Server-managed
    /// Id/RowVersion/Source/SourceKey are never considered. Nullable fields clear on explicit
    /// null. Pure; no database access.
    /// </summary>
    public static bool TryApplyProductPatch(
        Product current,
        AdminPatchProductRequest patch,
        out AdminProductCreateValues? values,
        out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = NewErrors();

        // Required fields cannot be cleared with explicit JSON null.
        if (patch.Title.IsPresent && patch.Title.IsNull)
        {
            errors["title"] = ["Title cannot be null."];
        }

        if (patch.Price.IsPresent && patch.Price.IsNull)
        {
            errors["price"] = ["Price cannot be null."];
        }

        if (patch.CategoryId.IsPresent && patch.CategoryId.IsNull)
        {
            errors["categoryId"] = ["CategoryId cannot be null."];
        }

        if (patch.AudienceId.IsPresent && patch.AudienceId.IsNull)
        {
            errors["audienceId"] = ["AudienceId cannot be null."];
        }

        if (patch.PublicationStatus.IsPresent && patch.PublicationStatus.IsNull)
        {
            errors["publicationStatus"] = ["PublicationStatus cannot be null."];
        }

        if (errors.Count > 0)
        {
            return false;
        }

        var merged = new AdminCreateProductRequest(
            patch.Title.IsPresent ? patch.Title.Value : current.Title,
            patch.CategoryId.IsPresent ? patch.CategoryId.Value : current.CategoryId,
            patch.AudienceId.IsPresent ? patch.AudienceId.Value : current.AudienceId,
            patch.Price.IsPresent ? patch.Price.Value : current.Price,
            patch.CompareAtPrice.IsPresent ? (patch.CompareAtPrice.IsNull ? null : patch.CompareAtPrice.Value) : current.CompareAtPrice,
            patch.CostPerItem.IsPresent ? (patch.CostPerItem.IsNull ? null : patch.CostPerItem.Value) : current.CostPerItem,
            patch.Brand.IsPresent ? (patch.Brand.IsNull ? null : patch.Brand.Value) : current.Brand,
            patch.Description.IsPresent ? (patch.Description.IsNull ? null : patch.Description.Value) : current.Description,
            patch.SeoTitle.IsPresent ? (patch.SeoTitle.IsNull ? null : patch.SeoTitle.Value) : current.SeoTitle,
            patch.SeoDescription.IsPresent ? (patch.SeoDescription.IsNull ? null : patch.SeoDescription.Value) : current.SeoDescription,
            patch.SeoHandle.IsPresent ? (patch.SeoHandle.IsNull ? null : patch.SeoHandle.Value) : current.SeoHandle,
            patch.PublicationStatus.IsPresent ? patch.PublicationStatus.Value : current.PublicationStatus,
            patch.Tags.IsPresent ? (patch.Tags.IsNull ? null : patch.Tags.Value) : current.Tags,
            Images: null,
            InventoryQuantity: null);

        return TryValidateProductCreate(merged, out values, out errors);
    }

    /// <summary>
    /// Sale-readiness rules are authoritative on the server and apply only when a product is
    /// published. Drafts may stay incomplete, while archived products are not sale-eligible.
    /// Images and inventory are supplied by the caller because they live in separate tables.
    /// </summary>
    public static bool TryValidateProductSaleReadiness(
        AdminProductCreateValues values,
        IReadOnlyList<string> imageUrls,
        int? inventoryQuantity,
        int reservedQuantity,
        out Dictionary<string, string[]> errors)
    {
        errors = NewErrors();

        if (!string.Equals(values.PublicationStatus, "published", StringComparison.Ordinal))
        {
            return true;
        }

        if (!HasMeaningfulDescription(values.Description))
        {
            errors["description"] = ["A published product needs a non-empty description."];
        }

        if (values.Price <= 0)
        {
            errors["price"] = ["A published product needs a selling price greater than zero."];
        }

        if (imageUrls.Count == 0)
        {
            errors["images"] = ["A published product needs at least one primary image."];
        }

        if (inventoryQuantity is null)
        {
            errors["inventoryQuantity"] = ["A published product needs an explicit inventory quantity."];
        }
        else if (inventoryQuantity < 0)
        {
            errors["inventoryQuantity"] = ["InventoryQuantity must not be negative."];
        }
        else if (reservedQuantity > inventoryQuantity)
        {
            errors["inventoryQuantity"] = ["InventoryQuantity cannot be lower than the reserved quantity."];
        }

        return errors.Count == 0;
    }

    /// <summary>
    /// Allows a small safe subset of rich-text markup. All attributes, scripts, styles and
    /// unsupported tags are removed. Plain text is HTML-encoded so it cannot become markup.
    /// </summary>
    public static string? SanitizeProductDescription(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        var decoded = WebUtility.HtmlDecode(trimmed) ?? string.Empty;
        var builder = new StringBuilder(decoded.Length);
        var cursor = 0;

        foreach (Match match in HtmlTagPattern.Matches(decoded))
        {
            if (match.Index > cursor)
            {
                builder.Append(WebUtility.HtmlEncode(decoded[cursor..match.Index]));
            }

            var tag = match.Groups[1].Value.ToLowerInvariant();
            var isClosing = match.Value.TrimStart().StartsWith("</", StringComparison.Ordinal);
            if (AllowedDescriptionTags.Contains(tag))
            {
                var canonical = tag switch
                {
                    "b" => "strong",
                    "i" => "em",
                    _ => tag
                };

                if (canonical == "br")
                {
                    if (!isClosing)
                    {
                        builder.Append("<br />");
                    }
                }
                else
                {
                    builder.Append(isClosing ? $"</{canonical}>" : $"<{canonical}>");
                }
            }

            cursor = match.Index + match.Length;
        }

        if (cursor < decoded.Length)
        {
            builder.Append(WebUtility.HtmlEncode(decoded[cursor..]));
        }

        var result = builder.ToString().Trim();
        return HasMeaningfulDescription(result) ? result : null;
    }

    public static bool HasMeaningfulDescription(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = HtmlTagPattern.Replace(value, " ");
        text = WebUtility.HtmlDecode(text) ?? string.Empty;
        return Regex.IsMatch(text, @"\S", RegexOptions.CultureInvariant);
    }

    private static bool TryNormalizeProductImages(
        IReadOnlyList<string>? input,
        Dictionary<string, string[]> errors,
        out IReadOnlyList<string>? images,
        int maxProductImages = ProductImageMaxCount)
    {
        images = null;
        if (input is null)
        {
            return true;
        }

        if (input.Count > maxProductImages)
        {
            errors["images"] = [$"A product can have at most {maxProductImages} images."];
            return false;
        }

        var normalized = new List<string>(input.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < input.Count; index++)
        {
            var url = input[index]?.Trim();
            if (string.IsNullOrEmpty(url))
            {
                errors["images"] = ["Image URLs cannot be empty."];
                continue;
            }

            if (url.Length > ProductImageUrlMaxLength)
            {
                errors["images"] = [$"Each image URL must be at most {ProductImageUrlMaxLength} characters."];
                continue;
            }

            // Internally managed media allowed: safe server-generated /api/v1/media/content/{key}
            // (no external http(s) required). External images remain absolute http(s).
            var isInternalMedia = url.StartsWith("/api/v1/media/content/", StringComparison.Ordinal)
                && !url.Contains("..", StringComparison.Ordinal)
                && !url.Contains('\\', StringComparison.Ordinal);
            Uri? uri = null;
            if (!isInternalMedia
                && (!Uri.TryCreate(url, UriKind.Absolute, out uri)
                    || (uri!.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
            {
                errors["images"] = ["Each image must be an absolute http(s) URL or an internal /api/v1/media/content/{key} reference."];
                continue;
            }

            if (uri is not null && !string.IsNullOrEmpty(uri.UserInfo))
            {
                errors["images"] = ["Image URLs cannot contain credentials."];
                continue;
            }

            if (!seen.Add(url))
            {
                errors["images"] = ["The same image URL cannot be added more than once."];
                continue;
            }

            normalized.Add(url);
        }

        images = normalized;
        return errors.Count == 0;
    }

    private static int MaxProductImages(IConfiguration configuration)
    {
        var configured = configuration[MaxProductImagesConfigKey];
        return int.TryParse(configured, out var value) && value > 0 ? value : ProductImageMaxCount;
    }

    /// <summary>Per-image alternative text maximum length (matches ProductImage.AltText).</summary>
    public const int ProductImageAltMaxLength = 256;

    private sealed record ValidatedProductOptions(
        IReadOnlyList<AdminProductOptionGroupInput> Groups,
        IReadOnlyList<AdminProductVariantInput> Variants);

    private static async Task<IReadOnlyList<AdminProductVariantEditInput>> ReconcileProductOptionsAsync(
        KemraDbContext db,
        Product product,
        ValidatedProductOptions normalized,
        IReadOnlyList<AdminProductVariantEditInput> requested,
        CancellationToken cancellationToken)
    {
        var groupsByKey = product.OptionGroups.ToDictionary(group => group.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var inputGroup in normalized.Groups)
        {
            if (!groupsByKey.TryGetValue(inputGroup.Key!, out var group))
            {
                group = new ProductOptionGroup { ProductId = product.Id, Product = product, Key = inputGroup.Key! };
                product.OptionGroups.Add(group);
                db.ProductOptionGroups.Add(group);
                groupsByKey.Add(group.Key, group);
            }

            group.Label = inputGroup.Label!;
            group.Position = inputGroup.Position;
        }

        await db.SaveChangesAsync(cancellationToken);

        foreach (var inputGroup in normalized.Groups)
        {
            var group = groupsByKey[inputGroup.Key!];
            var valuesByKey = group.Values.ToDictionary(value => value.Value, StringComparer.OrdinalIgnoreCase);
            foreach (var inputValue in inputGroup.Values!)
            {
                if (!valuesByKey.TryGetValue(inputValue.Value!, out var value))
                {
                    value = new ProductOptionValue
                    {
                        ProductId = product.Id,
                        GroupId = group.Id,
                        Group = group,
                        Value = inputValue.Value!
                    };
                    group.Values.Add(value);
                    db.ProductOptionValues.Add(value);
                    valuesByKey.Add(value.Value, value);
                }

                value.Label = inputValue.Label!;
                value.Swatch = inputValue.Swatch;
                value.Position = inputValue.Position;
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        var oldVariantsByHash = product.Variants.ToDictionary(variant => variant.OptionsHash, StringComparer.OrdinalIgnoreCase);
        var oldVariantsById = product.Variants.ToDictionary(variant => variant.Id);
        var selectedHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolved = new List<AdminProductVariantEditInput>(requested.Count);
        foreach (var (request, normalizedVariant) in requested.Zip(normalized.Variants))
        {
            var selections = normalized.Groups.Select(inputGroup =>
            {
                var group = groupsByKey[inputGroup.Key!];
                var selectedValue = normalizedVariant.Options![inputGroup.Key!];
                var value = group.Values.Single(item => string.Equals(item.Value, selectedValue, StringComparison.OrdinalIgnoreCase));
                return (Group: group, Value: value);
            }).ToList();
            var fingerprint = VariantOptionsFingerprintCalculator.Compute(selections.Select(item =>
                new VariantOptionSelection(item.Group.Id, item.Value.Id)));

            Variant variant;
            if (request.Id is { } explicitId)
            {
                if (!oldVariantsById.TryGetValue(explicitId, out var existingVariant)
                    || !string.Equals(existingVariant.OptionsHash, fingerprint.OptionsHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("An existing combination cannot be reassigned to different option values. Remove its ID and save it as a new combination.");
                }
                variant = existingVariant;
            }
            else if (!oldVariantsByHash.TryGetValue(fingerprint.OptionsHash, out var existingVariant))
            {
                variant = new Variant
                {
                    ProductId = product.Id,
                    Product = product,
                    OptionsKey = fingerprint.OptionsKey,
                    OptionsHash = fingerprint.OptionsHash
                };
                foreach (var selection in selections)
                {
                    variant.OptionValues.Add(new VariantOptionValue
                    {
                        ProductId = product.Id,
                        Variant = variant,
                        GroupId = selection.Group.Id,
                        OptionValueId = selection.Value.Id,
                        OptionValue = selection.Value
                    });
                }
                db.Variants.Add(variant);
                product.Variants.Add(variant);
            }
            else
            {
                variant = existingVariant;
            }

            if (!selectedHashes.Add(fingerprint.OptionsHash))
            {
                throw new InvalidOperationException("Each option combination may appear only once.");
            }

            variant.OptionsKey = fingerprint.OptionsKey;
            variant.OptionsHash = fingerprint.OptionsHash;
            variant.Sku = string.IsNullOrWhiteSpace(request.Sku) ? null : request.Sku.Trim();
            if (!string.IsNullOrWhiteSpace(request.Barcode)) variant.Barcode = request.Barcode.Trim();
            variant.Price = request.Price;
            variant.CompareAtPrice = request.CompareAtPrice;
            variant.CostPerItem = request.CostPerItem;
            variant.IsActive = request.IsActive;
            resolved.Add(request with { Id = variant.Id == 0 ? null : variant.Id, Options = normalizedVariant.Options });
        }

        await db.SaveChangesAsync(cancellationToken);

        // New rows now have IDs; re-resolve each result from the stored canonical hash.
        var requestedHashes = resolved.Select((input, index) =>
        {
            var fingerprint = VariantOptionsFingerprintCalculator.Compute(normalized.Groups.Select(group =>
            {
                var optionValue = normalized.Variants[index].Options![group.Key!];
                var entityGroup = groupsByKey[group.Key!];
                var entityValue = entityGroup.Values.Single(value => string.Equals(value.Value, optionValue, StringComparison.OrdinalIgnoreCase));
                return new VariantOptionSelection(entityGroup.Id, entityValue.Id);
            }));
            return (input, fingerprint);
        }).ToList();
        for (var index = 0; index < resolved.Count; index++)
        {
            var hash = requestedHashes[index].fingerprint.OptionsHash;
            var variant = product.Variants.Single(item => string.Equals(item.OptionsHash, hash, StringComparison.OrdinalIgnoreCase));
            resolved[index] = resolved[index] with { Id = variant.Id };
        }

        foreach (var variant in product.Variants.Where(variant => !selectedHashes.Contains(variant.OptionsHash)))
        {
            variant.IsActive = false;
        }

        return resolved;
    }

    private static bool TryNormalizeProductOptions(
        IReadOnlyList<AdminProductOptionGroupInput>? groups,
        IReadOnlyList<AdminProductVariantInput>? variants,
        Dictionary<string, string[]> errors,
        out ValidatedProductOptions? normalized)
    {
        normalized = null;
        if (groups is null && variants is null) return true;
        if (groups is null || variants is null || groups.Count is < 1 or > 3 || variants.Count is < 1 or > 500)
        {
            errors["variants"] = ["Choose 1–3 option groups and provide between 1 and 500 sellable combinations."];
            return false;
        }

        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleanGroups = new List<AdminProductOptionGroupInput>(groups.Count);
        foreach (var group in groups.OrderBy(group => group.Position))
        {
            var key = group.Key?.Trim() ?? string.Empty;
            var label = group.Label?.Trim() ?? string.Empty;
            if (!ProductOptionKeyPattern.IsMatch(key) || !seenKeys.Add(key)
                || label.Length is < 1 or > 64 || group.Position < 0
                || group.Values is null || group.Values.Count is < 1 or > 100)
            {
                errors["optionGroups"] = ["Each option needs a unique stable key, a label, and 1–100 values."];
                continue;
            }

            var seenValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cleanValues = new List<AdminProductOptionValueInput>(group.Values.Count);
            foreach (var value in group.Values.OrderBy(value => value.Position))
            {
                var stableValue = value.Value?.Trim() ?? string.Empty;
                var valueLabel = value.Label?.Trim() ?? string.Empty;
                var swatch = string.IsNullOrWhiteSpace(value.Swatch) ? null : value.Swatch.Trim();
                if (stableValue.Length is < 1 or > 128 || valueLabel.Length is < 1 or > 128
                    || !seenValues.Add(stableValue) || value.Position < 0
                    || (swatch is not null && !Regex.IsMatch(swatch, "^#[0-9a-fA-F]{3,8}$", RegexOptions.CultureInvariant)))
                {
                    errors["optionGroups"] = ["Option values need unique labels and stable values; color swatches must be hex colors."];
                    continue;
                }
                cleanValues.Add(new AdminProductOptionValueInput(stableValue, valueLabel, swatch, cleanValues.Count));
            }
            cleanGroups.Add(new AdminProductOptionGroupInput(key, label, cleanValues, cleanGroups.Count));
        }

        if (errors.ContainsKey("optionGroups")) return false;

        var groupsByKey = cleanGroups.ToDictionary(group => group.Key!, StringComparer.OrdinalIgnoreCase);
        var seenCombinations = new HashSet<string>(StringComparer.Ordinal);
        var cleanVariants = new List<AdminProductVariantInput>(variants.Count);
        foreach (var variant in variants)
        {
            var options = variant.Options;
            if (options is null || options.Count != cleanGroups.Count
                || options.Keys.Any(key => !groupsByKey.ContainsKey(key)))
            {
                errors["variants"] = ["Every combination must select exactly one value from each option group."];
                continue;
            }

            var optionsByKey = options.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            var selected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in cleanGroups)
            {
                if (!optionsByKey.TryGetValue(group.Key!, out var rawValue))
                {
                    errors["variants"] = ["Every combination must select exactly one value from each option group."];
                    break;
                }
                var value = rawValue?.Trim() ?? string.Empty;
                if (group.Values!.All(item => !string.Equals(item.Value, value, StringComparison.OrdinalIgnoreCase)))
                {
                    errors["variants"] = ["A combination refers to a value that is not in its option group."];
                    break;
                }
                selected[group.Key!] = value;
            }
            if (errors.ContainsKey("variants")) continue;

            var combination = string.Concat(cleanGroups.Select(group => $"{group.Key!.Length}:{group.Key}{selected[group.Key!].Length}:{selected[group.Key!]}"));
            if (!seenCombinations.Add(combination))
            {
                errors["variants"] = ["Each option combination may appear only once."];
                continue;
            }
            if (variant.Price < 0 || variant.CompareAtPrice is < 0 || variant.CostPerItem is < 0
                || variant.InventoryQuantity < 0
                || (variant.CompareAtPrice is { } compareAt && compareAt <= variant.Price)
                || (variant.Sku?.Trim().Length ?? 0) > 128
                || (variant.Barcode?.Trim().Length ?? 0) > 128)
            {
                errors["variants"] = ["Each combination needs non-negative price and stock values, valid compare-at/cost values, and a SKU/barcode up to 128 characters."];
                continue;
            }
            cleanVariants.Add(variant with
            {
                Options = selected,
                Sku = TrimToNull(variant.Sku),
                Barcode = TrimToNull(variant.Barcode)
            });
        }

        if (cleanVariants.Sum(variant => (long)variant.InventoryQuantity) > int.MaxValue)
        {
            errors["variants"] = ["Combined variant inventory exceeds the supported quantity."];
        }
        if (cleanVariants.Where(variant => variant.Sku is not null).GroupBy(variant => variant.Sku, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1)
            || cleanVariants.Where(variant => variant.Barcode is not null).GroupBy(variant => variant.Barcode, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
        {
            errors["variants"] = ["SKU and barcode values must be unique across this product's combinations."];
        }

        if (errors.Count > 0) return false;
        normalized = new ValidatedProductOptions(cleanGroups, cleanVariants);
        return true;
    }

    /// <summary>
    /// Normalize the rich product-image contract. Ordering uses explicit Position then original
    /// order; at most one IsPrimary is honored and placed first; duplicate media assets / URLs and
    /// empty entries are rejected; alt text is trimmed and length-limited.
    /// </summary>
    private static bool TryNormalizeProductImageObjects(
        IReadOnlyList<AdminProductImageInput>? input,
        Dictionary<string, string[]> errors,
        out IReadOnlyList<AdminProductImageValue>? images,
        int maxProductImages = ProductImageMaxCount)
    {
        images = null;
        if (input is null)
        {
            return true;
        }

        if (input.Count > maxProductImages)
        {
            errors["productImages"] = [$"A product can have at most {maxProductImages} images."];
            return false;
        }

        var key = "productImages";
        var ordered = input
            .Select((item, index) => (item, index))
            .OrderBy(entry => entry.item?.Position ?? entry.index)
            .ThenBy(entry => entry.index)
            .ToList();

        var primaryCount = ordered.Count(entry => entry.item?.IsPrimary == true);
        if (primaryCount > 1)
        {
            errors[key] = ["Only one image can be marked primary."];
            return false;
        }

        var seenAssets = new HashSet<int>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<AdminProductImageValue>(ordered.Count);
        foreach (var (item, _) in ordered)
        {
            if (item is null)
            {
                errors[key] = ["Image entries cannot be null."];
                continue;
            }

            var url = item.Url?.Trim();
            var hasAsset = item.MediaAssetId is > 0;
            var hasUrl = !string.IsNullOrEmpty(url);

            if (item.MediaAssetId is <= 0)
            {
                errors[key] = ["MediaAssetId, when supplied, must be a positive id."];
                continue;
            }

            if (!hasAsset && !hasUrl)
            {
                errors[key] = ["Each image needs a MediaAssetId or an http(s) URL."];
                continue;
            }

            if (hasAsset && !seenAssets.Add(item.MediaAssetId!.Value))
            {
                errors[key] = ["The same media asset cannot be added more than once."];
                continue;
            }

            if (hasUrl)
            {
                if (url!.Length > ProductImageUrlMaxLength)
                {
                    errors[key] = [$"Each image URL must be at most {ProductImageUrlMaxLength} characters."];
                    continue;
                }

                var isInternalMedia = url.StartsWith("/api/v1/media/content/", StringComparison.Ordinal)
                    && !url.Contains("..", StringComparison.Ordinal)
                    && !url.Contains('\\', StringComparison.Ordinal);
                Uri? uri = null;
                if (!isInternalMedia
                    && (!Uri.TryCreate(url, UriKind.Absolute, out uri)
                        || (uri!.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
                {
                    errors[key] = ["Each image must be an absolute http(s) URL or an internal /api/v1/media/content/{key} reference."];
                    continue;
                }

                if (uri is not null && !string.IsNullOrEmpty(uri.UserInfo))
                {
                    errors[key] = ["Image URLs cannot contain credentials."];
                    continue;
                }

                if (!seenUrls.Add(url))
                {
                    errors[key] = ["The same image URL cannot be added more than once."];
                    continue;
                }
            }

            var alt = item.AltText?.Trim();
            if (alt is { Length: > ProductImageAltMaxLength })
            {
                errors[key] = [$"Alt text must be at most {ProductImageAltMaxLength} characters."];
                continue;
            }

            normalized.Add(new AdminProductImageValue(
                hasAsset ? item.MediaAssetId : null,
                hasUrl ? url : null,
                string.IsNullOrEmpty(alt) ? null : alt,
                normalized.Count,
                item.IsPrimary == true));
        }

        // Stable ordering: a single explicit primary first, then resolved order.
        var orderedFinal = normalized
            .OrderByDescending(value => value.IsPrimary)
            .ToList();

        images = orderedFinal
            .Select((value, index) => value with { Position = index, IsPrimary = index == 0 })
            .ToList();
        return errors.Count == 0;
    }

    /// <summary>Effective ordered image set: rich productImages wins; otherwise legacy images strings.</summary>
    private static IReadOnlyList<AdminProductImageValue>? EffectiveProductImages(AdminProductCreateValues values)
    {
        if (values.ProductImages is not null)
        {
            return values.ProductImages;
        }

        if (values.Images is not null)
        {
            return values.Images
                .Select((url, index) => new AdminProductImageValue(null, url, null, index, index == 0))
                .ToList();
        }

        return null;
    }

    /// <summary>One resolved gallery image: reusable asset plus per-image alt text.</summary>
    public sealed record ResolvedProductImage(MediaAsset Asset, string? AltText);

    /// <summary>
    /// Resolve ordered image references to reusable MediaAssets. mediaAssetId references must
    /// exist and be an image; internal /api/v1/media/content keys reuse the exact asset (never
    /// duplicated); bare external http(s) URLs reuse or create an external-url asset. Unknown
    /// media ids and unknown internal keys are rejected. No asset is ever duplicated.
    /// </summary>
    public sealed class ProductImageReferenceException : Exception
    {
        public string Field { get; }
        public ProductImageReferenceException(string field, string message) : base(message) => Field = field;
    }

    private static async Task<List<ResolvedProductImage>> ResolveProductImagesAsync(
        KemraDbContext db,
        IReadOnlyList<AdminProductImageValue> images,
        CancellationToken cancellationToken)
    {
        var resolved = new List<ResolvedProductImage>(images.Count);
        if (images.Count == 0)
        {
            return resolved;
        }

        // Preload referenced asset ids + internal keys + external keys in minimal queries.
        var assetIds = images.Where(i => i.MediaAssetId is > 0).Select(i => i.MediaAssetId!.Value).Distinct().ToList();
        var assetsById = assetIds.Count == 0
            ? new Dictionary<int, MediaAsset>()
            : await db.MediaAssets.Where(m => assetIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, cancellationToken);

        var internalKeys = images
            .Where(i => i.Url is not null && i.Url.StartsWith("/api/v1/media/content/", StringComparison.Ordinal))
            .Select(i => i.Url!["/api/v1/media/content/".Length..]).Distinct(StringComparer.Ordinal).ToList();
        var assetsByKey = internalKeys.Count == 0
            ? new Dictionary<string, MediaAsset>(StringComparer.Ordinal)
            : await db.MediaAssets.Where(m => internalKeys.Contains(m.StorageKey)).ToDictionaryAsync(m => m.StorageKey, StringComparer.Ordinal, cancellationToken);

        var externalUrls = images
            .Where(i => i.MediaAssetId is null && i.Url is not null && !i.Url.StartsWith("/api/v1/media/content/", StringComparison.Ordinal))
            .Select(i => i.Url!).ToList();
        var externalKeys = externalUrls.Select(HashExternalMediaKey).Distinct(StringComparer.Ordinal).ToList();
        var existingExternal = externalKeys.Count == 0
            ? new List<MediaAsset>()
            : await db.MediaAssets.Where(m => m.StorageProvider == ExternalMediaStorageProvider && externalKeys.Contains(m.StorageKey)).ToListAsync(cancellationToken);
        var externalByKey = existingExternal.ToDictionary(m => m.StorageKey, StringComparer.Ordinal);

        foreach (var image in images)
        {
            string? alt = image.AltText;

            if (image.MediaAssetId is { } assetId)
            {
                if (!assetsById.TryGetValue(assetId, out var asset))
                    throw new ProductImageReferenceException("productImages", $"Media asset {assetId} does not exist.");
                if (!string.Equals(asset.Kind, "Image", StringComparison.OrdinalIgnoreCase))
                    throw new ProductImageReferenceException("productImages", $"Media asset {assetId} is not an image.");
                resolved.Add(new ResolvedProductImage(asset, alt));
                continue;
            }

            var url = image.Url!;
            if (url.StartsWith("/api/v1/media/content/", StringComparison.Ordinal))
            {
                var mediaKey = url["/api/v1/media/content/".Length..];
                if (!assetsByKey.TryGetValue(mediaKey, out var internalAsset))
                    throw new ProductImageReferenceException("productImages", "Internal media reference does not exist.");
                resolved.Add(new ResolvedProductImage(internalAsset, alt));
                continue;
            }

            var key = HashExternalMediaKey(url);
            if (!externalByKey.TryGetValue(key, out var externalAsset))
            {
                externalAsset = new MediaAsset
                {
                    StorageProvider = ExternalMediaStorageProvider,
                    StorageKey = key,
                    Url = url,
                    Kind = "Image",
                    MimeType = InferImageMimeType(url),
                    Bytes = 0,
                    Checksum = key,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.MediaAssets.Add(externalAsset);
                externalByKey[key] = externalAsset;
            }

            resolved.Add(new ResolvedProductImage(externalAsset, alt));
        }

        return resolved;
    }

    /// <summary>Ordered effective image URLs for sale-readiness; media-id-only entries count as images.</summary>
    private static List<string> EffectiveImageUrls(IReadOnlyList<AdminProductImageValue>? images) =>
        images is null ? [] : images.Select(image => image.Url ?? string.Empty).ToList();

    private static List<ProductImage> BuildProductImages(IReadOnlyList<ResolvedProductImage> images) =>
        images
            .Select((image, index) => new ProductImage
            {
                MediaAsset = image.Asset,
                AltText = image.AltText,
                Position = index
            })
            .ToList();

    private static void ReplaceProductImages(
        KemraDbContext db,
        Product product,
        IReadOnlyList<ResolvedProductImage> images)
    {
        var existing = product.Images.OrderBy(image => image.Position).ToList();
        var existingByAsset = new Dictionary<int, ProductImage>();
        foreach (var image in existing)
        {
            existingByAsset.TryAdd(image.MediaAssetId, image);
        }

        // New positions start after every existing position so inserts/updates cannot collide
        // with the unique (ProductId, Position) index while the old rows are being removed.
        var nextPosition = existing.Count == 0 ? 0 : existing.Max(image => image.Position) + 1;
        var retained = new List<ProductImage>(images.Count);

        for (var index = 0; index < images.Count; index++)
        {
            var image = images[index];
            if (image.Asset.Id != 0 && existingByAsset.Remove(image.Asset.Id, out var existingImage))
            {
                existingImage.Position = nextPosition + index;
                existingImage.AltText = image.AltText;
                retained.Add(existingImage);
            }
            else
            {
                retained.Add(new ProductImage
                {
                    Product = product,
                    MediaAsset = image.Asset,
                    AltText = image.AltText,
                    Position = nextPosition + index
                });
            }
        }

        if (existingByAsset.Count > 0)
        {
            db.ProductImages.RemoveRange(existingByAsset.Values);
        }

        product.Images = retained;
    }

    private static string HashExternalMediaKey(string url) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant();

    private static string InferImageMimeType(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return "image/*";
        }

        return Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch
        {
            ".avif" => "image/avif",
            ".gif" => "image/gif",
            ".jpeg" or ".jpg" => "image/jpeg",
            ".png" => "image/png",
            ".svg" => "image/svg+xml",
            ".webp" => "image/webp",
            _ => "image/*"
        };
    }

    private static string? TrimToNull(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static AdminProductListItemDto ToProductListItem(Product product, Inventory? inventory) =>
        new(
            product.Id,
            product.Title,
            product.Brand,
            product.CategoryId,
            product.Category?.Slug,
            product.Category?.Name,
            product.AudienceId,
            product.Audience?.Code,
            product.Price,
            product.CompareAtPrice,
            product.CostPerItem,
            product.PublicationStatus,
            product.SeoHandle,
            product.Tags,
            product.Images
                .OrderBy(image => image.Position)
                .Select(image => image.MediaAsset.Url)
                .FirstOrDefault(),
            inventory?.OnHand,
            inventory?.Reserved,
            product.Variants.Count > 0);

    private static AdminProductDetailDto ToProductDetail(Product product, Inventory? inventory, IReadOnlyList<AdminProductVariantInventoryDto>? variants = null)
    {
        var ordered = product.Images.OrderBy(image => image.Position).ThenBy(image => image.Id).ToList();
        var images = ordered.Select(image => image.MediaAsset.Url).ToList();
        var productImages = ordered
            .Select((image, index) => new AdminProductImageDto(
                image.Id,
                image.ProductId,
                image.MediaAssetId,
                image.MediaAsset.Url,
                image.AltText ?? image.MediaAsset.AltText,
                image.Position,
                index == 0))
            .ToList();

        var activeVariants = product.Variants.Where(variant => variant.IsActive).ToList();
        var activeValueIds = activeVariants
            .SelectMany(variant => variant.OptionValues)
            .GroupBy(option => option.GroupId)
            .ToDictionary(group => group.Key, group => group.Select(option => option.OptionValueId).ToHashSet());
        var hasActiveVariants = activeVariants.Count > 0;
        var latestVariant = product.Variants.OrderByDescending(variant => variant.Id).FirstOrDefault();
        var currentOptionGroupIds = hasActiveVariants
            ? activeValueIds.Keys.ToHashSet()
            : latestVariant?.OptionValues.Select(option => option.GroupId).ToHashSet() ?? new HashSet<int>();

        return new(
            product.Id,
            product.Title,
            product.CategoryId,
            product.Category?.Slug,
            product.Category?.Name,
            product.AudienceId,
            product.Audience?.Code,
            product.Price,
            product.CompareAtPrice,
            product.CostPerItem,
            product.Brand,
            product.Description,
            product.SeoTitle,
            product.SeoDescription,
            product.SeoHandle,
            product.PublicationStatus,
            product.Tags,
            images,
            images.FirstOrDefault(),
            inventory?.OnHand,
            inventory?.Reserved,
            product.Variants.Count > 0,
            productImages,
            variants,
            product.OptionGroups
                .Where(group => product.Variants.Count == 0 || currentOptionGroupIds.Contains(group.Id))
                .OrderBy(group => group.Position)
                .Select(group => new AdminProductOptionGroupDto(
                    group.Key,
                    group.Label,
                    group.Position,
                    group.Values
                        .Where(value => !hasActiveVariants
                            || !activeValueIds.TryGetValue(group.Id, out var usedValues)
                            || usedValues.Contains(value.Id))
                        .OrderBy(value => value.Position)
                        .Select(value => new AdminProductOptionValueDto(value.Value, value.Label, value.Swatch, value.Position))
                        .ToList()))
                .ToList());
    }

    private static AdminOrderDto ToAdminOrderDto(Order order)
    {
        var customer = order.CustomerSnapshot;
        return new AdminOrderDto(
            order.Id,
            order.OrderNumber,
            order.CurrencyCode,
            order.Subtotal,
            order.DiscountAmount,
            order.DiscountCodeSnapshot,
            order.ShippingAmount,
            order.TaxAmount,
            order.TotalAmount,
            order.OrderStatus,
            order.PaymentStatus,
            order.FulfillmentStatus,
            order.CreatedAt,
            order.UpdatedAt,
            order.RowVersion is { Length: > 0 } rowVersion ? FormatProductTag(rowVersion) : "",
            new OrderCustomerSnapshotDto(
                customer?.FullName ?? "Guest",
                customer?.Phone ?? "",
                customer?.Email,
                customer?.AddressLine1 ?? "",
                customer?.City ?? "",
                customer?.Region,
                customer?.Country ?? "Egypt",
                customer?.Notes),
            order.Items.OrderBy(item => item.Id).Select(item => new OrderLineSnapshotDto(
                item.ProductId,
                item.VariantId,
                item.ProductNameSnapshot,
                item.SkuSnapshot,
                System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(item.OptionsSnapshot) ?? new(),
                item.ImageUrlSnapshot,
                item.UnitPriceSnapshot,
                item.Quantity,
                item.LineTotalSnapshot)).ToList());
    }

    private static AdminDiscountDto ToAdminDiscountDto(Discount discount) =>
        new(discount.Id, discount.Code, discount.DiscountType, discount.Value, discount.MinimumSubtotal, discount.StartsAt, discount.EndsAt, discount.IsActive, discount.MaxUsageCount, discount.UsageCount);

    private static IResult DiscountSaveUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Discount could not be saved.",
            detail: "The acting administrator could not be verified.");

    public static bool TryValidateDiscount(
        AdminSaveDiscountRequest request,
        out string code,
        out string type,
        out Dictionary<string, string[]> errors)
    {
        errors = new Dictionary<string, string[]>();
        code = (request.Code ?? string.Empty).Trim().ToUpperInvariant();
        type = (request.DiscountType ?? string.Empty).Trim().ToLowerInvariant();
        if (code.Length is < 3 or > 20 || !Regex.IsMatch(code, "^[A-Z0-9_-]+$", RegexOptions.CultureInvariant))
            errors["code"] = ["Use 3–20 letters, numbers, hyphens or underscores for a discount code."];
        if (type is not ("percentage" or "fixed"))
            errors["discountType"] = ["Choose percentage or fixed amount."];
        if (request.Value <= 0 || (type == "percentage" && request.Value > 100))
            errors["value"] = ["Enter a positive amount; percentage discounts cannot exceed 100."];
        if (request.MinimumSubtotal < 0)
            errors["minimumSubtotal"] = ["Minimum subtotal cannot be negative."];
        if (request.StartsAt is { } starts && request.EndsAt is { } ends && ends < starts)
            errors["endsAt"] = ["The end date must be on or after the start date."];
        if (request.MaxUsageCount.IsPresent && !request.MaxUsageCount.IsNull && request.MaxUsageCount.Value is < 1)
            errors["maxUsageCount"] = ["Maximum uses must be at least 1, or leave it empty for unlimited use."];
        return errors.Count == 0;
    }

    /// <summary>
    /// Flat admin product projection. Callers control ordering and paging before executing it.
    /// Product-level inventory is attached by the list handler because Inventory has no
    /// inverse Product navigation in the current model. Exposed so tests can inspect the
    /// query shape without opening a connection.
    /// </summary>
    public static IQueryable<AdminProductListItemDto> ProjectAdminProducts(IQueryable<Product> products) =>
        products
            .Select(product => new AdminProductListItemDto(
                product.Id,
                product.Title,
                product.Brand,
                product.CategoryId,
                product.Category == null ? null : product.Category.Slug,
                product.Category == null ? null : product.Category.Name,
                product.AudienceId,
                product.Audience.Code,
                product.Price,
                product.CompareAtPrice,
                product.CostPerItem,
                product.PublicationStatus,
                product.SeoHandle,
                product.Tags,
                product.Images
                    .OrderBy(image => image.Position)
                    .Select(image => image.MediaAsset.Url)
                    .FirstOrDefault(),
                null,
                null,
                product.Variants.Any()));

    private static IResult ProductReferenceInvalid(string field, string message) =>
        Results.ValidationProblem(
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                [field] = [message]
            });

    private static IResult ProductSeoHandleConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Product SEO handle already exists.",
            detail: "Another product already uses this SEO handle.");

    private static IResult ProductSaveUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Product could not be saved.",
            detail: "The product store is unavailable.");

    public enum IfMatchResult
    {
        Missing,
        Invalid,
        Mismatch,
        Match
    }

    /// <summary>Checks If-Match syntax and rejects wildcard before any database access.</summary>
    public static IfMatchResult ValidateIfMatchSyntax(HttpRequest request)
    {
        if (!request.Headers.TryGetValue(HeaderNames.IfMatch, out var headerValues) ||
            headerValues.Count == 0 ||
            headerValues.All(value => string.IsNullOrWhiteSpace(value)))
        {
            return IfMatchResult.Missing;
        }

        var raw = headerValues.ToString().Trim();
        if (raw.Length == 0 || raw.Contains("*", StringComparison.Ordinal))
        {
            return IfMatchResult.Invalid;
        }

        try
        {
            var tags = EntityTagHeaderValue.ParseList(new List<string> { raw });
            if (tags.Count == 0 || tags.Any(tag => string.Equals(tag.Tag.ToString(), "*", StringComparison.Ordinal)))
            {
                return IfMatchResult.Invalid;
            }

            // Wildcard is rejected above. Weak tags cannot satisfy strong If-Match matching.
            return tags.Any(tag => !tag.IsWeak) ? IfMatchResult.Match : IfMatchResult.Invalid;
        }
        catch (FormatException)
        {
            return IfMatchResult.Invalid;
        }
    }

    /// <summary>Checks syntax and strong match against the currently tracked SQL Server rowversion.</summary>
    public static IfMatchResult CheckIfMatch(HttpRequest request, byte[]? rowVersion)
    {
        var syntax = ValidateIfMatchSyntax(request);
        if (syntax != IfMatchResult.Match)
        {
            return syntax;
        }

        if (rowVersion is null || rowVersion.Length == 0)
        {
            return IfMatchResult.Mismatch;
        }

        var currentTag = FormatProductTag(rowVersion);
        var raw = request.Headers.IfMatch.ToString();
        try
        {
            return EntityTagHeaderValue.ParseList(new List<string> { raw }).Any(tag =>
                !tag.IsWeak && string.Equals(tag.Tag.ToString(), currentTag, StringComparison.Ordinal))
                ? IfMatchResult.Match
                : IfMatchResult.Mismatch;
        }
        catch (FormatException)
        {
            return IfMatchResult.Invalid;
        }
    }

    /// <summary>Strong quoted base64 ETag for one SQL Server rowversion.</summary>
    public static string FormatProductTag(byte[] rowVersion) =>
        "\"" + Convert.ToBase64String(rowVersion) + "\"";

    /// <summary>On-hand stock must always cover the quantity already reserved for orders.</summary>
    public static bool IsOnHandAtLeastReserved(int onHand, int reserved) => onHand >= reserved;

    /// <summary>
    /// Builds an inventory movement for a real OnHand change. Returns false for a no-op so
    /// callers never persist phantom history. Reserved values are copied unchanged; only
    /// order/release flows are allowed to change them.
    /// </summary>
    public static bool TryCreateInventoryMovement(
        Inventory inventory,
        int onHandBefore,
        int onHandAfter,
        int reservedBefore,
        int reservedAfter,
        string reason,
        Guid? batchId,
        out InventoryMovement? movement)
    {
        movement = null;
        if (onHandBefore == onHandAfter)
        {
            return false;
        }

        movement = new InventoryMovement
        {
            Inventory = inventory,
            OnHandBefore = onHandBefore,
            OnHandAfter = onHandAfter,
            ReservedBefore = reservedBefore,
            ReservedAfter = reservedAfter,
            Reason = reason,
            BatchId = batchId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        return true;
    }

    /// <summary>Session actor id for audit attribution; never taken from request payloads.</summary>
    public static int? ResolveActorId(HttpContext httpContext) =>
        int.TryParse(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) ? actorId : null;

    /// <summary>
    /// Actor id only when the claimed user actually exists in the store: production
    /// Identity sessions always satisfy this, while non-persistent test principals
    /// (fake auth handlers with synthetic ids) resolve to null. Catalog mutation
    /// handlers treat null as fail-closed (503, see ResolveVerifiedActorIdAsync)
    /// instead of committing unattributed work.
    /// </summary>
    public static async Task<int?> ResolveExistingActorIdAsync(KemraDbContext db, HttpContext httpContext, CancellationToken cancellationToken)
    {
        var actorId = ResolveActorId(httpContext);
        if (actorId is null) { return null; }
        return await db.Users.AnyAsync(user => user.Id == actorId.Value, cancellationToken) ? actorId : null;
    }

    /// <summary>
    /// Fail-closed actor resolution for catalog mutations (K-2): returns the actor id only
    /// when a stored admin user resolves from the current principal. A missing/unparseable
    /// claim, an unknown user, or a store that cannot be queried all yield null, and catalog
    /// mutation handlers must abort with 503 before mutating rather than commit unattributed.
    /// </summary>
    private static async Task<int?> ResolveVerifiedActorIdAsync(KemraDbContext db, HttpContext httpContext, CancellationToken cancellationToken)
    {
        try
        {
            return await ResolveExistingActorIdAsync(db, httpContext, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // K-2/L3: any failure while verifying the actor (unreachable store, provider
            // failure, disposed context) means the actor cannot be verified, so handlers
            // abort with 503 before mutating. Cancellation still propagates.
            return null;
        }
    }

    /// <summary>
    /// Adds an append-only audit row inside the caller's transaction/SaveChanges, so an audit
    /// persistence failure rolls the mutation back with it in the same unit of work. K-2: the
    /// actor id is required (<see cref="int"/>, never null); catalog mutation callers must
    /// resolve and verify the actor first (see <see cref="ResolveVerifiedActorIdAsync"/>) and
    /// abort with 503 when it cannot be verified. There is no silent null-actor skip.
    /// Payloads are caller-built allow-lists only — no secrets or unnecessary PII.
    /// </summary>
    public static void AddAdminAudit(
        KemraDbContext db, int actorId, string? correlationId, string action, string entityType,
        string entityId, object? before, object? after, string? reason, DateTimeOffset now)
    {
        db.AuditLogs.Add(new AuditLog
        {
            ActorKind = "Admin",
            AdminUserId = actorId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            BeforeJson = before is null ? null : JsonSerializer.Serialize(before),
            AfterJson = after is null ? null : JsonSerializer.Serialize(after),
            Reason = reason,
            CorrelationId = Guid.TryParse(correlationId, out var correlation) ? correlation : Guid.NewGuid(),
            OccurredAt = now,
        });
    }

    // Allow-listed audit snapshots for category/collection mutations (no secrets/PII beyond
    // the merchandising fields the admin already sees).
    public static object CategoryAuditSnapshot(Category category) => new
    {
        category.Id,
        category.Slug,
        category.Name,
        category.Position,
        category.IsVisible,
        category.IsComingSoon,
        category.ShowOnHome,
        category.ParentId,
        category.ImageMediaAssetId,
        category.Description
    };

    public static object CollectionAuditSnapshot(Collection collection) => new
    {
        collection.Id,
        collection.Slug,
        collection.Name,
        collection.Description,
        collection.Position,
        collection.NavigationEnabled,
        collection.HomeEnabled,
        collection.ImageMediaAssetId
    };
    private static void SetProductTag(HttpResponse response, byte[]? rowVersion)
    {
        if (rowVersion is { Length: > 0 })
        {
            response.Headers.ETag = FormatProductTag(rowVersion);
        }
    }

    private static IResult IfMatchFailure(IfMatchResult result) =>
        result switch
        {
            IfMatchResult.Missing => Results.Problem(
                statusCode: StatusCodes.Status428PreconditionRequired,
                title: "If-Match is required.",
                detail: "Send the current strong ETag in If-Match."),
            IfMatchResult.Invalid => Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid If-Match.",
                detail: "If-Match must contain a current strong ETag; wildcard and weak tags are not accepted."),
            IfMatchResult.Mismatch => ProductConcurrencyConflict(),
            _ => Results.Problem(statusCode: StatusCodes.Status500InternalServerError)
        };

    private static IResult ProductNotFound() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Product not found.");

    private static IResult ProductConcurrencyConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status412PreconditionFailed,
            title: "Product version conflict.",
            detail: "The product has changed. Reload its current ETag and retry.");

    private static IResult ProductUpdateUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Product could not be updated.",
            detail: "The product store is unavailable.");

    /// <summary>A unique value conflicts with an existing record, without claiming a specific field.</summary>
    private static IResult ProductUniqueConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Product conflicts with an existing unique value.",
            detail: "Another record already uses one of this product's unique values.");

    private static IResult InventorySaveUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Inventory could not be saved.",
            detail: "The inventory store is unavailable.");

    private static IResult ProductVariantEditConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Variant products are not supported here.",
            detail: "This product has variants. Use the variant workflow instead of the simple-product editor.");

    private static IResult ProductDeleteConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Product has references.",
            detail: "Remove no records automatically; the product cannot be deleted while referenced.");

    private static IResult ProductDeleteUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Product could not be deleted.",
            detail: "The product store is unavailable.");

    /// <summary>SQL Server foreign-key constraint violation.</summary>
    public const int ForeignKeyViolationErrorNumber = 547;

    /// <summary>SQL Server deadlock victim.</summary>
    public const int DeadlockVictimErrorNumber = 1205;

    /// <summary>Maps a SQL Server foreign-key violation without exposing SQL details.</summary>
    public static bool IsForeignKeyViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && sql.Number == ForeignKeyViolationErrorNumber)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>SQL Server deadlock victim (1205); safe to surface as retryable unavailable, never raw SQL.</summary>
    public static bool IsDeadlock(SqlException exception) =>
        exception.Number == DeadlockVictimErrorNumber;

    /// <summary>SQL Server deadlock victim nested inside a <see cref="DbUpdateException"/>.</summary>
    public static bool IsDeadlock(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && sql.Number == DeadlockVictimErrorNumber)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Maps any unique-index violation to 409 without exposing SQL details.</summary>
    private static bool IsUniqueIndexViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && sql.Number is 2601 or 2627)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True only when the provider reports a unique violation for the named index/constraint.
    /// Used before mapping a failure to a specific business conflict.
    /// </summary>
    public static bool IsUniqueIndexViolation(int sqlErrorNumber, string? sqlMessage, string indexName) =>
        sqlErrorNumber is 2601 or 2627
        && sqlMessage?.Contains(indexName, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>True only when a unique violation names the expected index/constraint.</summary>
    public static bool IsUniqueIndexViolation(DbUpdateException exception, string indexName)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && IsUniqueIndexViolation(sql.Number, sql.Message, indexName))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True only when a unique violation names a known variant option index.</summary>
    public static bool IsVariantUniqueIndexViolation(int sqlErrorNumber, string? sqlMessage) =>
        IsUniqueIndexViolation(sqlErrorNumber, sqlMessage, VariantSkuIndex)
        || IsUniqueIndexViolation(sqlErrorNumber, sqlMessage, VariantBarcodeIndex)
        || IsUniqueIndexViolation(sqlErrorNumber, sqlMessage, VariantOptionsHashIndex);

    /// <summary>True only when a unique violation names a known inventory index.</summary>
    public static bool IsInventoryUniqueIndexViolation(int sqlErrorNumber, string? sqlMessage) =>
        IsUniqueIndexViolation(sqlErrorNumber, sqlMessage, InventoryProductLevelIndex)
        || IsUniqueIndexViolation(sqlErrorNumber, sqlMessage, InventoryVariantLevelIndex)
        || IsUniqueIndexViolation(sqlErrorNumber, sqlMessage, InventoryMovementBatchInventoryIndex);

    /// <summary>True only when a unique violation names a known variant option index.</summary>
    public static bool IsVariantUniqueIndexViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && IsVariantUniqueIndexViolation(sql.Number, sql.Message))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True only when a unique violation names a known inventory index.</summary>
    public static bool IsInventoryUniqueIndexViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && IsInventoryUniqueIndexViolation(sql.Number, sql.Message))
            {
                return true;
            }
        }

        return false;
    }
}
