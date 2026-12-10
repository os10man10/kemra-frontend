using System.Text.Json.Serialization;

namespace Kemra.Api.Endpoints;

/// <summary>
/// Admin category list item with explicit hierarchy and media fields. Unrelated columns
/// and EF entities are never returned.
/// </summary>
public sealed record AdminCategoryListItemDto(
    int Id,
    string Slug,
    string Name,
    int Position,
    bool IsVisible,
    bool IsComingSoon,
    bool ShowOnHome,
    int? ParentId,
    int? ImageMediaAssetId,
    string? ImageUrl,
    string? Description = null);

/// <summary>
/// Create payload for an admin category. Only explicitly supported fields are exposed.
/// Id is assigned by the server; parent and image references are validated before saving.
/// Nullable booleans let the server apply the model defaults instead of treating an omitted
/// flag as an explicit false.
/// </summary>
public sealed record AdminCreateCategoryRequest(
    string? Slug,
    string? Name,
    int Position,
    bool? IsVisible,
    bool? IsComingSoon,
    bool? ShowOnHome = null,
    int? ParentId = null,
    int? ImageMediaAssetId = null,
    string? Description = null);

/// <summary>
/// Full-replacement payload for PUT. Only whitelisted writable fields are exposed, with no
/// Id or EF entity. Nullable booleans force the client to state both flags; a missing
/// flag is a validation error rather than an implicit false.
/// </summary>
public sealed record AdminUpdateCategoryRequest(
    string? Slug,
    string? Name,
    int Position,
    bool? IsVisible,
    bool? IsComingSoon,
    bool? ShowOnHome = null,
    int? ParentId = null,
    int? ImageMediaAssetId = null,
    string? Description = null);

/// <summary>Validated, normalised values passed to the EF entity. Never bound from JSON.</summary>
public sealed record AdminCategoryCreateValues(
    string Slug,
    string Name,
    int Position,
    bool IsVisible,
    bool IsComingSoon,
    bool ShowOnHome = true,
    int? ParentId = null,
    int? ImageMediaAssetId = null,
    string? Description = null);

/// <summary>
/// Admin collection list item. Limited to the fields of the current flat collection model;
/// no EF entity, product links or server-only state is returned.
/// </summary>
public sealed record AdminCollectionListItemDto(
    int Id,
    string Slug,
    string Name,
    string? Description,
    bool NavigationEnabled,
    bool HomeEnabled,
    int Position,
    int? ImageMediaAssetId,
    string? ImageUrl);

/// <summary>
/// Create payload for an admin collection. Id is assigned by the server. Nullable flags let
/// the server apply the model defaults (both true) instead of treating an omitted flag as false.
/// </summary>
public sealed record AdminCreateCollectionRequest(
    string? Slug,
    string? Name,
    int Position,
    bool? NavigationEnabled,
    bool? HomeEnabled,
    string? Description = null,
    int? ImageMediaAssetId = null);

/// <summary>
/// Full-replacement payload for PUT. Both flags must be present so a missing JSON property is
/// a validation error rather than an implicit false. No Id or EF entity is accepted.
/// </summary>
public sealed record AdminUpdateCollectionRequest(
    string? Slug,
    string? Name,
    int Position,
    bool? NavigationEnabled,
    bool? HomeEnabled,
    string? Description = null,
    int? ImageMediaAssetId = null);

/// <summary>Validated, normalised collection values. Never bound from JSON.</summary>
public sealed record AdminCollectionValues(
    string Slug,
    string Name,
    int Position,
    bool NavigationEnabled,
    bool HomeEnabled,
    string? Description = null,
    int? ImageMediaAssetId = null);

/// <summary>
/// Admin product list item. Flat product columns plus the simple-product read fields the
/// admin list needs: category/audience labels, primary image and product-level inventory.
/// RowVersion, import keys, EF navigations and option groups are never returned.
/// </summary>
public sealed record AdminProductListItemDto(
    int Id,
    string Title,
    string? Brand,
    int? CategoryId,
    string? CategorySlug,
    string? CategoryName,
    int AudienceId,
    string? AudienceCode,
    decimal Price,
    decimal? CompareAtPrice,
    decimal? CostPerItem,
    string PublicationStatus,
    string? SeoHandle,
    string? Tags,
    string? PrimaryImageUrl,
    int? InventoryQuantity,
    int? ReservedQuantity,
    bool HasVariants,
    IReadOnlyList<AdminProductVariantInventoryDto>? Variants = null,
    string? InventoryETag = null);

/// <summary>A bounded page of admin products plus catalog-wide publication counts.</summary>
public sealed record AdminProductListPageDto(
    IReadOnlyList<AdminProductListItemDto> Items,
    int Page,
    int PageSize,
    int Total,
    int TotalPages,
    AdminProductStatusCountsDto StatusCounts);

public sealed record AdminProductStatusCountsDto(
    int Published,
    int Draft,
    int Archived);

/// <summary>Variant and authoritative stock values used by inventory administration.</summary>
public sealed record AdminProductVariantInventoryDto(
    int Id,
    string? Sku,
    decimal Price,
    IReadOnlyDictionary<string, string> Options,
    int? InventoryQuantity,
    int? ReservedQuantity,
    string? InventoryETag,
    decimal? CompareAtPrice = null,
    decimal? CostPerItem = null,
    bool IsActive = true);

public sealed record AdminInventoryAdjustmentInput(
    int ProductId,
    int? VariantId,
    int OnHand,
    string? Reason,
    string? Note,
    string? InventoryETag = null);

public sealed record AdminInventoryAdjustmentRequest(
    IReadOnlyList<AdminInventoryAdjustmentInput>? Changes);

public sealed record AdminInventoryAdjustmentResult(
    int ProductId,
    int? VariantId,
    int OnHand,
    int Reserved,
    string InventoryETag);

public sealed record AdminInventoryMovementDto(
    int Id,
    int ProductId,
    int? VariantId,
    string ProductTitle,
    string? Sku,
    int OnHandBefore,
    int OnHandAfter,
    int ReservedBefore,
    int ReservedAfter,
    string Reason,
    string? Note,
    Guid? BatchId,
    DateTimeOffset CreatedAt);

public sealed record CheckoutCustomerInput(
    string? FullName,
    string? Phone,
    string? Email,
    string? AddressLine1,
    string? City,
    string? Region,
    string? Country = "Egypt",
    string? Notes = null);

public sealed record CheckoutOrderItemInput(int ProductId, int? VariantId, int Quantity);

public sealed record CheckoutCreateOrderRequest(
    CheckoutCustomerInput? Customer,
    IReadOnlyList<CheckoutOrderItemInput>? Items,
    string? DiscountCode,
    string? PaymentMethod);

public sealed record OrderLineSnapshotDto(
    int ProductId,
    int? VariantId,
    string ProductName,
    string? Sku,
    IReadOnlyDictionary<string, string> Options,
    string? ImageUrl,
    decimal UnitPrice,
    int Quantity,
    decimal LineTotal);

public sealed record OrderCustomerSnapshotDto(
    string FullName,
    string Phone,
    string? Email,
    string AddressLine1,
    string City,
    string? Region,
    string Country,
    string? Notes);

public sealed record AdminOrderDto(
    int Id,
    string OrderNumber,
    string CurrencyCode,
    decimal Subtotal,
    decimal DiscountAmount,
    string? DiscountCode,
    decimal ShippingAmount,
    decimal TaxAmount,
    decimal TotalAmount,
    string OrderStatus,
    string PaymentStatus,
    string FulfillmentStatus,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string ETag,
    OrderCustomerSnapshotDto Customer,
    IReadOnlyList<OrderLineSnapshotDto> Items);

public sealed record CheckoutOrderReceiptDto(
    string OrderNumber,
    string CurrencyCode,
    decimal Subtotal,
    decimal DiscountAmount,
    string? DiscountCode,
    decimal ShippingAmount,
    decimal TaxAmount,
    decimal TotalAmount,
    string OrderStatus,
    string PaymentStatus,
    IReadOnlyList<OrderLineSnapshotDto> Items);

public sealed record AdminUpdateOrderStatusRequest(
    string? OrderStatus,
    string? PaymentStatus,
    string? FulfillmentStatus,
    string? Reason,
    string? Note);

public sealed record AdminDiscountDto(
    int Id,
    string Code,
    string DiscountType,
    decimal Value,
    decimal MinimumSubtotal,
    DateOnly? StartsAt,
    DateOnly? EndsAt,
    bool IsActive,
    int? MaxUsageCount,
    int UsageCount);

/// <summary>
/// Create/update payload for an admin discount. <see cref="MaxUsageCount"/> is
/// presence-aware: omitted preserves the server value, explicit null clears the cap
/// (unlimited), and a value replaces it. UsageCount is server-owned and never accepted.
/// </summary>
public sealed record AdminSaveDiscountRequest
{
    public string? Code { get; init; }
    public string? DiscountType { get; init; }
    public decimal Value { get; init; }
    public decimal MinimumSubtotal { get; init; }
    public DateOnly? StartsAt { get; init; }
    public DateOnly? EndsAt { get; init; }
    public bool IsActive { get; init; }
    public Optional<int?> MaxUsageCount { get; init; }

    /// <summary>
    /// Binding constructor. A parameterless constructor is intentionally selected for both
    /// System.Text.Json and OpenAPI so that an absent property remains
    /// <see cref="Optional{T}.None"/> without the schema exporter serializing a constructor
    /// default through the custom converter (which breaks /openapi/v1.json generation).
    /// Mirrors <see cref="AdminPatchProductRequest"/>.
    /// </summary>
    [JsonConstructor]
    public AdminSaveDiscountRequest()
    {
    }

    /// <summary>Convenience constructor for callers that supply every field explicitly.</summary>
    public AdminSaveDiscountRequest(
        string? Code,
        string? DiscountType,
        decimal Value,
        decimal MinimumSubtotal,
        DateOnly? StartsAt,
        DateOnly? EndsAt,
        bool IsActive,
        Optional<int?> MaxUsageCount = default)
    {
        this.Code = Code;
        this.DiscountType = DiscountType;
        this.Value = Value;
        this.MinimumSubtotal = MinimumSubtotal;
        this.StartsAt = StartsAt;
        this.EndsAt = EndsAt;
        this.IsActive = IsActive;
        this.MaxUsageCount = MaxUsageCount;
    }
}

public sealed record DiscountValidationDto(bool Valid, string Message, decimal DiscountAmount);

/// <summary>
/// Create payload for an admin product. Source and SourceKey are server-owned import identity
/// and are intentionally not accepted. PublicationStatus defaults to draft when omitted.
/// Images are ordered external http(s) URLs; the first one is the primary image.
/// InventoryQuantity is the product-level OnHand value for a simple product.
/// </summary>
public sealed record AdminCreateProductRequest(
    string? Title,
    int? CategoryId,
    int? AudienceId,
    decimal Price,
    decimal? CompareAtPrice,
    decimal? CostPerItem,
    string? Brand,
    string? Description,
    string? SeoTitle,
    string? SeoDescription,
    string? SeoHandle,
    string? PublicationStatus,
    string? Tags,
    IReadOnlyList<string>? Images = null,
    int? InventoryQuantity = null,
    IReadOnlyList<AdminProductImageInput>? ProductImages = null,
    IReadOnlyList<AdminProductOptionGroupInput>? OptionGroups = null,
    IReadOnlyList<AdminProductVariantInput>? Variants = null);

/// <summary>A product option such as color, size or volume.</summary>
public sealed record AdminProductOptionGroupInput(
    string? Key,
    string? Label,
    IReadOnlyList<AdminProductOptionValueInput>? Values,
    int Position = 0);

public sealed record AdminProductOptionValueInput(
    string? Value,
    string? Label,
    string? Swatch = null,
    int Position = 0);

/// <summary>One sellable option combination with its own price and stock.</summary>
public sealed record AdminProductVariantInput(
    IReadOnlyDictionary<string, string>? Options,
    string? Sku,
    string? Barcode,
    decimal Price,
    decimal? CompareAtPrice,
    decimal? CostPerItem,
    bool IsActive,
    int InventoryQuantity);

/// <summary>Validated, normalised product values. Never bound from JSON.</summary>
public sealed record AdminProductCreateValues(
    string Title,
    int? CategoryId,
    int AudienceId,
    decimal Price,
    decimal? CompareAtPrice,
    decimal? CostPerItem,
    string? Brand,
    string? Description,
    string? SeoTitle,
    string? SeoDescription,
    string? SeoHandle,
    string PublicationStatus,
    string? Tags,
    IReadOnlyList<string>? Images,
    int? InventoryQuantity,
    IReadOnlyList<AdminProductImageValue>? ProductImages = null);

/// <summary>
/// Full product details for an administrator. Concurrency state travels in ETag headers;
/// import identity, RowVersion, EF navigations and unrelated entities are not exposed.
/// </summary>
public sealed record AdminProductDetailDto(
    int Id,
    string Title,
    int? CategoryId,
    string? CategorySlug,
    string? CategoryName,
    int AudienceId,
    string? AudienceCode,
    decimal Price,
    decimal? CompareAtPrice,
    decimal? CostPerItem,
    string? Brand,
    string? Description,
    string? SeoTitle,
    string? SeoDescription,
    string? SeoHandle,
    string PublicationStatus,
    string? Tags,
    IReadOnlyList<string> Images,
    string? PrimaryImageUrl,
    int? InventoryQuantity,
    int? ReservedQuantity,
    bool HasVariants,
    IReadOnlyList<AdminProductImageDto> ProductImages,
    IReadOnlyList<AdminProductVariantInventoryDto>? Variants = null,
    IReadOnlyList<AdminProductOptionGroupDto>? OptionGroups = null);

public sealed record AdminProductOptionGroupDto(
    string Key,
    string Label,
    int Position,
    IReadOnlyList<AdminProductOptionValueDto> Values);

public sealed record AdminProductOptionValueDto(
    string Value,
    string Label,
    string? Swatch,
    int Position);

public sealed record AdminVariantUpdateInput(
    int Id,
    string? Sku,
    decimal Price,
    decimal? CompareAtPrice,
    decimal? CostPerItem,
    bool IsActive,
    int? InventoryQuantity,
    string? InventoryETag);

public sealed record AdminProductVariantEditInput(
    int? Id,
    IReadOnlyDictionary<string, string>? Options,
    string? Sku,
    string? Barcode,
    decimal Price,
    decimal? CompareAtPrice,
    decimal? CostPerItem,
    bool IsActive,
    int? InventoryQuantity,
    string? InventoryETag);

public sealed record AdminUpdateProductVariantsRequest(
    IReadOnlyList<AdminVariantUpdateInput>? Variants);

/// <summary>
/// Full-replacement PUT payload. No Id, Source, SourceKey or RowVersion can be bound from JSON.
/// The same normalised product fields used by P1 are accepted; unlisted is not.
/// Images null preserves the existing gallery; an empty array clears it. InventoryQuantity null
/// preserves existing stock; a value creates or replaces the product-level OnHand quantity.
/// </summary>
public sealed record AdminUpdateProductRequest(
    string? Title,
    int? CategoryId,
    int? AudienceId,
    decimal Price,
    decimal? CompareAtPrice,
    decimal? CostPerItem,
    string? Brand,
    string? Description,
    string? SeoTitle,
    string? SeoDescription,
    string? SeoHandle,
    string? PublicationStatus,
    string? Tags,
    IReadOnlyList<string>? Images = null,
    int? InventoryQuantity = null,
    IReadOnlyList<AdminProductImageInput>? ProductImages = null,
    IReadOnlyList<AdminProductOptionGroupInput>? OptionGroups = null,
    IReadOnlyList<AdminProductVariantEditInput>? Variants = null);

/// <summary>
/// One ordered product-image reference in a product payload. Either MediaAssetId
/// (preferred; references an existing reusable MediaAsset without duplicating it) or
/// Url (absolute http(s) or internal /api/v1/media/content/{key}) must be supplied.
/// Position orders the gallery; IsPrimary marks the single primary image (reordered to first);
/// AltText is per-image alternative text.
/// </summary>
public sealed record AdminProductImageInput(
    int? MediaAssetId = null,
    string? Url = null,
    string? AltText = null,
    int? Position = null,
    bool? IsPrimary = null);

/// <summary>Validated product-image reference. Never bound from JSON.</summary>
public sealed record AdminProductImageValue(
    int? MediaAssetId,
    string? Url,
    string? AltText,
    int Position,
    bool IsPrimary);

/// <summary>Ordered admin product-image read model. Primary is the single first/primary image.</summary>
public sealed record AdminProductImageDto(
    int Id,
    int ProductId,
    int MediaAssetId,
    string Url,
    string? AltText,
    int Position,
    bool IsPrimary);

/// <summary>Product linked to a marketing collection.</summary>
public sealed record AdminCollectionProductDto(int ProductId, string Title, string PublicationStatus);

/// <summary>Replace-set payload for collection product links. Empty array unlinks all.</summary>
public sealed record AdminSetCollectionProductsRequest(IReadOnlyList<int>? ProductIds);
