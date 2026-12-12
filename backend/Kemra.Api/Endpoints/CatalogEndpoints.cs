using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kemra.Api.Endpoints;

/// <summary>Public, read-only catalog endpoints under the versioned API prefix.</summary>
public static class CatalogEndpoints
{
    public const string CategoriesRoute = "/api/v1/catalog/categories";
    public const string CollectionsRoute = "/api/v1/catalog/collections";
    public const string ProductsRoute = "/api/v1/catalog/products";
    public const string ProductDetailRoute = ProductsRoute + "/{id}";
    public const string CreateOrderRoute = "/api/v1/orders";
    public const string ValidateDiscountRoute = "/api/v1/discounts/validate";
    public const string CatalogRateLimitPolicy = "CatalogPublic";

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
                    category.IsComingSoon,
                    category.ShowOnHome,
                    category.ParentId,
                    category.ImageMediaAssetId,
                    category.Image == null ? null : category.Image.Url,
                    category.Description))
                .ToListAsync(cancellationToken);

            return Results.Ok(items);
        })
        .RequireRateLimiting(CatalogRateLimitPolicy)
        .WithName("GetCatalogCategories")
        .WithTags("Catalog")
        .WithSummary("Lists visible categories in display order.")
        .Produces<IReadOnlyList<CategoryListItemDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

        // Marketing collections are independent merchandising groups, NOT categories.
        endpoints.MapGet(CollectionsRoute, async (KemraDbContext db, CancellationToken cancellationToken) =>
        {
            var items = await db.Collections
                .AsNoTracking()
                .Include(collection => collection.Image)
                .OrderBy(collection => collection.Position)
                .ThenBy(collection => collection.Id)
                .Select(collection => new CollectionListItemDto(
                    collection.Id,
                    collection.Slug,
                    collection.Name,
                    collection.Description,
                    collection.Position,
                    collection.HomeEnabled,
                    collection.NavigationEnabled,
                    collection.ImageMediaAssetId,
                    collection.Image == null ? null : collection.Image.Url,
                    collection.ProductCollections.Count))
                .ToListAsync(cancellationToken);

            return Results.Ok(items);
        })
        .RequireRateLimiting(CatalogRateLimitPolicy)
        .WithName("GetCatalogCollections")
        .WithTags("Catalog")
        .WithSummary("Lists marketing collections in display order. Separate from categories.")
        .Produces<IReadOnlyList<CollectionListItemDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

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
            // Reject unbounded public input BEFORE any category lookup, SQL projection or count query.
            var errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            if (search?.Length > CatalogQueries.SearchMaxLength)
            {
                errors["search"] = [$"Search must be at most {CatalogQueries.SearchMaxLength} characters."];
            }
            if (categorySlug?.Length > CatalogQueries.SlugMaxLength)
            {
                errors["categorySlug"] = [$"Category slug must be at most {CatalogQueries.SlugMaxLength} characters."];
            }
            if (collectionSlug?.Length > CatalogQueries.SlugMaxLength)
            {
                errors["collectionSlug"] = [$"Collection slug must be at most {CatalogQueries.SlugMaxLength} characters."];
            }
            if (audienceCode?.Length > CatalogQueries.AudienceCodeMaxLength)
            {
                errors["audienceCode"] = [$"Audience code must be at most {CatalogQueries.AudienceCodeMaxLength} characters."];
            }
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var (currentPage, size) = CatalogQueries.NormalizePaging(page, pageSize);
            var categorySlugs = string.IsNullOrWhiteSpace(categorySlug) ? null : await ResolveCategoryAndDescendantSlugsAsync(db, categorySlug, cancellationToken);
            var filter = new CatalogProductFilter(search, categorySlug, collectionSlug, audienceCode, categorySlugs);
            var query = CatalogQueries.PublishedProducts(db, filter);

            var total = await query.CountAsync(cancellationToken);
            var items = await ProjectProducts(query, (currentPage - 1) * size, size)
                .ToListAsync(cancellationToken);

            var totalPages = size == 0 ? 0 : (int)Math.Ceiling(total / (double)size);
            return Results.Ok(new ProductListResponseDto(items, currentPage, size, total, totalPages));
        })
        .RequireRateLimiting(CatalogRateLimitPolicy)
        .WithName("GetCatalogProducts")
        .WithTags("Catalog")
        .WithSummary("Lists published products with search, filters and paging.")
        .Produces<ProductListResponseDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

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
        .RequireRateLimiting(CatalogRateLimitPolicy)
        .WithName("GetCatalogProductById")
        .WithTags("Catalog")
        .WithSummary("Gets one published product by id.")
        .Produces<ProductDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

        endpoints.MapGet(ValidateDiscountRoute, async (string? code, decimal subtotal, KemraDbContext db, HttpResponse response, CancellationToken cancellationToken) =>
        {
            response.Headers.CacheControl = "no-store";
            var normalizedCode = code?.Trim().ToUpperInvariant() ?? string.Empty;
            var amount = Math.Max(0, subtotal);
            // One generic failure for every invalid state: never reveal whether the code
            // exists, is active, is inside its window, has usage left, or meets its minimum.
            const string invalid = "This discount code is not valid.";
            if (normalizedCode.Length is < 3 or > 20 || subtotal < 0)
                return Results.Ok(new DiscountValidationDto(false, invalid, 0));
            var discount = await db.Discounts.AsNoTracking().FirstOrDefaultAsync(item => item.Code == normalizedCode, cancellationToken);
            if (discount is null) return Results.Ok(new DiscountValidationDto(false, invalid, 0));
            if (!discount.IsActive) return Results.Ok(new DiscountValidationDto(false, invalid, 0));
            var today = StoreLocalToday();
            if ((discount.StartsAt is { } starts && starts > today) || (discount.EndsAt is { } ends && ends < today))
                return Results.Ok(new DiscountValidationDto(false, invalid, 0));
            if (discount.MaxUsageCount is { } maxUsageCount && discount.UsageCount >= maxUsageCount)
                return Results.Ok(new DiscountValidationDto(false, invalid, 0));
            if (amount < discount.MinimumSubtotal)
                return Results.Ok(new DiscountValidationDto(false, invalid, 0));
            var discountAmount = discount.DiscountType == "percentage"
                ? decimal.Round(amount * discount.Value / 100m, 2, MidpointRounding.AwayFromZero)
                : Math.Min(amount, discount.Value);
            return Results.Ok(new DiscountValidationDto(true, $"{normalizedCode} applied successfully.", discountAmount));
        })
        .WithName("ValidateCheckoutDiscount")
        .WithTags("Discounts")
        .WithSummary("Validates one active order discount against the current subtotal.")
        .Produces<DiscountValidationDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .RequireRateLimiting(CatalogRateLimitPolicy)
        .AllowAnonymous();

        endpoints.MapPost(CreateOrderRoute, async (
            CheckoutCreateOrderRequest request,
            HttpRequest httpRequest,
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            var key = httpRequest.Headers["Idempotency-Key"].ToString().Trim();
            var customer = request.Customer;
            var lines = request.Items;
            if (key.Length is < 16 or > 128)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["idempotencyKey"] = ["A valid Idempotency-Key header is required."] });
            if (customer is null || string.IsNullOrWhiteSpace(customer.FullName) || customer.FullName.Trim().Length > 256
                || string.IsNullOrWhiteSpace(customer.Phone) || customer.Phone.Trim().Length > 64
                || (customer.Email?.Length ?? 0) > 256
                || string.IsNullOrWhiteSpace(customer.AddressLine1) || customer.AddressLine1.Trim().Length > 256
                || string.IsNullOrWhiteSpace(customer.City) || customer.City.Trim().Length > 128
                || (customer.Region?.Length ?? 0) > 128 || string.IsNullOrWhiteSpace(customer.Country) || customer.Country.Trim().Length > 128
                || (customer.Notes?.Length ?? 0) > 2000)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["customer"] = ["Complete the required delivery details using valid field lengths."] });
            if (lines is null || lines.Count is < 1 or > 50
                || lines.Any(line => line.ProductId <= 0 || line.VariantId is <= 0 || line.Quantity is < 1 or > 100)
                || lines.Select(line => (line.ProductId, line.VariantId)).Distinct().Count() != lines.Count)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["items"] = ["Provide 1–50 unique sellable items with quantities between 1 and 100."] });
            if (!string.Equals(request.PaymentMethod?.Trim(), "cash-on-delivery", StringComparison.OrdinalIgnoreCase))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["paymentMethod"] = ["Cash on delivery is the only enabled payment method."] });

            var normalizedCustomer = customer with
            {
                FullName = customer.FullName!.Trim(), Phone = customer.Phone!.Trim(), Email = string.IsNullOrWhiteSpace(customer.Email) ? null : customer.Email.Trim(),
                AddressLine1 = customer.AddressLine1!.Trim(), City = customer.City!.Trim(), Region = string.IsNullOrWhiteSpace(customer.Region) ? null : customer.Region.Trim(),
                Country = customer.Country!.Trim(), Notes = string.IsNullOrWhiteSpace(customer.Notes) ? null : customer.Notes.Trim()
            };
            var normalizedCode = string.IsNullOrWhiteSpace(request.DiscountCode) ? null : request.DiscountCode.Trim().ToUpperInvariant();
            var orderedLines = lines.OrderBy(line => line.ProductId).ThenBy(line => line.VariantId).ToArray();
            var requestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { Customer = normalizedCustomer, Items = orderedLines, DiscountCode = normalizedCode, PaymentMethod = "cash-on-delivery" }))));

            var existing = await db.Orders.AsNoTracking().Include(order => order.Items)
                .FirstOrDefaultAsync(order => order.IdempotencyKey == key, cancellationToken);
            if (existing is not null)
                return string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal)
                    ? Results.Json(ToReceipt(existing), statusCode: StatusCodes.Status200OK)
                    : Results.Conflict(new { detail = "This Idempotency-Key was already used for a different checkout request." });

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var productIds = orderedLines.Select(line => line.ProductId).ToArray();
                var products = await CatalogQueries.PublishedProducts(db, new CatalogProductFilter())
                    .Where(product => productIds.Contains(product.Id))
                    .Include(product => product.Variants)
                        .ThenInclude(variant => variant.OptionValues)
                            .ThenInclude(option => option.OptionValue)
                                .ThenInclude(value => value.Group)
                    .Include(product => product.Images)
                        .ThenInclude(image => image.MediaAsset)
                    .ToDictionaryAsync(product => product.Id, cancellationToken);
                if (products.Count != productIds.Distinct().Count())
                    return Results.Conflict(new { detail = "One or more products are no longer available. Refresh the cart." });

                var store = await db.StoreSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
                var currency = string.IsNullOrWhiteSpace(store?.DefaultCurrencyCode) ? "EGP" : store.DefaultCurrencyCode;
                var order = new Order
                {
                    OrderNumber = "KMR-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(),
                    CurrencyCode = currency,
                    OrderStatus = "New",
                    PaymentStatus = "Pending",
                    FulfillmentStatus = "Unfulfilled",
                    IdempotencyKey = key,
                    RequestHash = requestHash,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                    CustomerSnapshot = new OrderCustomerSnapshot
                    {
                        FullName = normalizedCustomer.FullName!, Phone = normalizedCustomer.Phone!, Email = normalizedCustomer.Email,
                        AddressLine1 = normalizedCustomer.AddressLine1!, City = normalizedCustomer.City!, Region = normalizedCustomer.Region,
                        Country = normalizedCustomer.Country!, Notes = normalizedCustomer.Notes
                    }
                };
                var reservationRows = new List<(Inventory Stock, int Quantity)>();
                foreach (var line in orderedLines)
                {
                    var product = products[line.ProductId];
                    Variant? variant = null;
                    if (product.Variants.Count > 0)
                    {
                        variant = product.Variants.FirstOrDefault(candidate => candidate.Id == line.VariantId && candidate.IsActive);
                        if (variant is null) return Results.Conflict(new { detail = $"A selected option for {product.Title} is no longer available." });
                    }
                    else if (line.VariantId is not null)
                    {
                        return Results.ValidationProblem(new Dictionary<string, string[]> { ["items"] = ["A simple product cannot include a variant id."] });
                    }

                    var stock = await db.Inventories.FirstOrDefaultAsync(
                        item => item.ProductId == product.Id && item.VariantId == line.VariantId,
                        cancellationToken);
                    if (stock is null || stock.OnHand - stock.Reserved < line.Quantity)
                        return Results.Conflict(new { detail = $"There is not enough available stock for {product.Title}." });
                    stock.Reserved += line.Quantity;
                    stock.UpdatedAt = DateTimeOffset.UtcNow;
                    reservationRows.Add((stock, line.Quantity));

                    var price = variant?.Price ?? product.Price;
                    var options = variant?.OptionValues
                        .OrderBy(option => option.OptionValue.Group.Position)
                        .ToDictionary(option => option.OptionValue.Group.Key, option => option.OptionValue.Label, StringComparer.OrdinalIgnoreCase)
                        ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var image = product.Images.OrderBy(item => item.Position).Select(item => item.MediaAsset.Url).FirstOrDefault();
                    var lineTotal = decimal.Round(price * line.Quantity, 2, MidpointRounding.AwayFromZero);
                    order.Subtotal += lineTotal;
                    order.Items.Add(new OrderItem
                    {
                        ProductId = product.Id,
                        VariantId = variant?.Id,
                        ProductNameSnapshot = product.Title,
                        BrandSnapshot = product.Brand,
                        SkuSnapshot = variant?.Sku,
                        OptionsSnapshot = JsonSerializer.Serialize(options),
                        ImageUrlSnapshot = image,
                        UnitPriceSnapshot = price,
                        Quantity = line.Quantity,
                        DiscountAmountSnapshot = 0,
                        LineTotalSnapshot = lineTotal
                    });
                }

                if (normalizedCode is not null)
                {
                    var discount = await db.Discounts.FirstOrDefaultAsync(item => item.Code == normalizedCode, cancellationToken);
                    var today = StoreLocalToday();
                    if (discount is null || !discount.IsActive || (discount.StartsAt is { } starts && starts > today) || (discount.EndsAt is { } ends && ends < today))
                        return Results.ValidationProblem(new Dictionary<string, string[]> { ["discountCode"] = ["This discount code is unavailable for this order."] });
                    if (discount.MaxUsageCount is { } maxUsageCount && discount.UsageCount >= maxUsageCount)
                        return Results.ValidationProblem(new Dictionary<string, string[]> { ["discountCode"] = ["This discount code has reached its usage limit."] });
                    if (order.Subtotal < discount.MinimumSubtotal)
                        return Results.ValidationProblem(new Dictionary<string, string[]> { ["discountCode"] = ["This discount code is unavailable for this order."] });

                    // Atomic consumption inside this transaction: the conditional update
                    // serializes on the discount row, so concurrent checkouts cannot both
                    // take the last permitted use. Any later failure in this transaction
                    // (including race replay rollback) undoes the increment with it.
                    var consumed = await db.Discounts
                        .Where(item => item.Id == discount.Id && (item.MaxUsageCount == null || item.UsageCount < item.MaxUsageCount))
                        .ExecuteUpdateAsync(setter => setter.SetProperty(item => item.UsageCount, item => item.UsageCount + 1), cancellationToken);
                    if (consumed == 0)
                        return Results.ValidationProblem(new Dictionary<string, string[]> { ["discountCode"] = ["This discount code has reached its usage limit."] });

                    order.DiscountCodeSnapshot = discount.Code;
                    order.DiscountId = discount.Id;
                    order.DiscountAmount = discount.DiscountType == "percentage"
                        ? decimal.Round(order.Subtotal * discount.Value / 100m, 2, MidpointRounding.AwayFromZero)
                        : Math.Min(order.Subtotal, discount.Value);
                }

                order.ShippingAmount = 0;
                order.TaxAmount = 0;
                order.TotalAmount = Math.Max(0, order.Subtotal - order.DiscountAmount);
                order.Events.Add(new OrderEvent { EventType = "OrderCreated", NewValue = "New", OccurredAt = order.CreatedAt });
                db.Orders.Add(order);
                await db.SaveChangesAsync(cancellationToken);

                foreach (var (stock, quantity) in reservationRows)
                {
                    db.InventoryMovements.Add(new InventoryMovement
                    {
                        InventoryId = stock.Id,
                        OnHandBefore = stock.OnHand,
                        OnHandAfter = stock.OnHand,
                        ReservedBefore = stock.Reserved - quantity,
                        ReservedAfter = stock.Reserved,
                        Reason = "OrderReserved",
                        OrderId = order.Id,
                        CreatedAt = order.CreatedAt
                    });
                }
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Results.Json(ToReceipt(order), statusCode: StatusCodes.Status201Created);
            }
            catch (DbUpdateConcurrencyException)
            {
                return await ReplayCheckoutAfterRaceAsync(
                    () => transaction.RollbackAsync(CancellationToken.None),
                    db.ChangeTracker.Clear,
                    () => db.Orders.AsNoTracking().Include(order => order.Items)
                        .FirstOrDefaultAsync(order => order.IdempotencyKey == key, CancellationToken.None),
                    requestHash)
                    ?? Results.Conflict(new { detail = "Stock changed during checkout. Refresh the cart and try again." });
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))
            {
                // A concurrent request with the same key committed between our read + insert.
                // Roll back this transaction and re-read the committed order; never create a duplicate.
                return await ReplayCheckoutAfterRaceAsync(
                    () => transaction.RollbackAsync(CancellationToken.None),
                    db.ChangeTracker.Clear,
                    () => db.Orders.AsNoTracking().Include(order => order.Items)
                        .FirstOrDefaultAsync(order => order.IdempotencyKey == key, CancellationToken.None),
                    requestHash)
                    ?? Results.Conflict(new { detail = "The order could not be reserved. Please retry checkout." });
            }
        })
        .RequireCsrf()
        .RequireRateLimiting("GuestCheckout")
        .WithName("CreateCheckoutOrder")
        .WithTags("Orders")
        .WithSummary("Creates a COD order using server prices, discounts and reserved stock.")
        .Produces<CheckoutOrderReceiptDto>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

        return endpoints;
    }

    private static bool IsUniqueIndexViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && sql.Number is 2601 or 2627) return true;
        }

        return false;
    }

    private static async Task<IResult?> ReplayCheckoutAfterRaceAsync(
        Func<Task> rollback,
        Action clearTracked,
        Func<Task<Order?>> findExisting,
        string requestHash)
    {
        await rollback();
        clearTracked();
        var existingAfterRace = await findExisting();
        return CheckoutReplayResult(existingAfterRace, requestHash);
    }

    private static IResult? CheckoutReplayResult(Order? existingAfterRace, string requestHash)
    {
        if (existingAfterRace is null) return null;
        return string.Equals(existingAfterRace.RequestHash, requestHash, StringComparison.Ordinal)
            ? Results.Json(ToReceipt(existingAfterRace), statusCode: StatusCodes.Status200OK)
            : Results.Conflict(new { detail = "This Idempotency-Key was already used for a different checkout request." });
    }

    private static CheckoutOrderReceiptDto ToReceipt(Order order) => new(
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
        order.Items.OrderBy(item => item.Id).Select(item => new OrderLineSnapshotDto(
            item.ProductId,
            item.VariantId,
            item.ProductNameSnapshot,
            item.SkuSnapshot,
            JsonSerializer.Deserialize<Dictionary<string, string>>(item.OptionsSnapshot) ?? new(),
            item.ImageUrlSnapshot,
            item.UnitPriceSnapshot,
            item.Quantity,
            item.LineTotalSnapshot)).ToList());

    private static DateOnly StoreLocalToday()
    {
        foreach (var zoneId in new[] { "Egypt Standard Time", "Africa/Cairo" })
        {
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
                return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
            }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return DateOnly.FromDateTime(DateTime.UtcNow);
    }


    /// <summary>Resolve a visible category slug to itself + all visible descendant slugs (BFS over ParentId).</summary>
    public static async Task<IReadOnlyCollection<string>> ResolveCategoryAndDescendantSlugsAsync(
        KemraDbContext db, string categorySlug, CancellationToken cancellationToken)
    {
        var slug = categorySlug.Trim();
        var all = await db.Categories.AsNoTracking()
            .Select(c => new { c.Id, c.Slug, c.ParentId, c.IsVisible })
            .ToListAsync(cancellationToken);

        var root = all.FirstOrDefault(c => string.Equals(c.Slug, slug, StringComparison.OrdinalIgnoreCase));
        if (root is null || !root.IsVisible)
            return new List<string> { slug }; // match nothing visible; preserve single-slug behavior

        var result = new List<string> { root.Slug };
        var queue = new Queue<int>();
        queue.Enqueue(root.Id);
        while (queue.Count > 0)
        {
            var parentId = queue.Dequeue();
            foreach (var child in all.Where(c => c.ParentId == parentId))
            {
                queue.Enqueue(child.Id);
                if (child.IsVisible) result.Add(child.Slug); // hidden divisions stay out publicly
            }
        }
        return result;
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
                    .Select(image => new { image.MediaAsset.Url, AltText = image.AltText ?? image.MediaAsset.AltText })
                    .FirstOrDefault(),
            })
            .Skip(skip)
            .Take(take)
            .Select(entry => new ProductListItemDto(
                entry.Product.Id,
                entry.Product.SeoHandle,
                entry.Product.Title,
                entry.Product.Brand,
                entry.Product.Category == null ? null : entry.Product.Category.Slug,
                entry.Product.Category == null ? null : entry.Product.Category.Name,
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
                product.Category == null ? null : new ProductDetailCategoryDto(product.Category.Slug, product.Category.Name),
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
                        image.AltText ?? image.MediaAsset.AltText))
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
