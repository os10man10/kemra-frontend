namespace Kemra.Api.Endpoints;

/// <summary>Public category response. Internal visibility flags are not returned.</summary>
public sealed record CategoryListItemDto(
    int Id,
    string Slug,
    string Name,
    int Position,
    bool IsComingSoon,
    bool ShowOnHome,
    int? ParentId,
    int? ImageMediaAssetId,
    string? ImageUrl,
    string? Description = null);

/// <summary>Lowest and highest sellable price for one catalog product.</summary>
public sealed record ProductPriceRangeDto(decimal Min, decimal Max);

/// <summary>One product in the public list. EF Core entities are never returned directly.</summary>
public sealed record ProductListItemDto(
    int Id,
    string? Slug,
    string Title,
    string? Brand,
    string? CategorySlug,
    string? CategoryName,
    string AudienceCode,
    ProductPriceRangeDto Price,
    string? ImageUrl,
    string? ImageAltText);

/// <summary>Page of public catalog products with paging metadata.</summary>
public sealed record ProductListResponseDto(
    IReadOnlyList<ProductListItemDto> Items,
    int Page,
    int PageSize,
    int Total,
    int TotalPages);

/// <summary>Category summary embedded in the public product detail response.</summary>
public sealed record ProductDetailCategoryDto(string Slug, string Name);

/// <summary>Audience summary embedded in the public product detail response.</summary>
public sealed record ProductDetailAudienceDto(string Code, string Label);

/// <summary>Ordered product image reference. File bytes stay outside SQL Server.</summary>
public sealed record ProductImageDto(string Url, string? AltText);

/// <summary>Public marketing collection. Independent merchandising group; not a category.</summary>
public sealed record CollectionListItemDto(
    int Id,
    string Slug,
    string Name,
    string? Description,
    int Position,
    bool HomeEnabled,
    bool NavigationEnabled,
    int? ImageMediaAssetId,
    string? ImageUrl,
    int ProductCount);

/// <summary>
/// One selected option in a variant. Stable keys/values and display labels are both returned
/// so the UI can render selectable combinations without exposing EF entities.
/// </summary>
public sealed record ProductVariantOptionDto(
    int GroupId,
    string GroupKey,
    string GroupLabel,
    int OptionValueId,
    string Value,
    string Label,
    string? Swatch);

/// <summary>One active, sellable variant with its real option selections.</summary>
public sealed record ProductVariantDto(
    int Id,
    string? Sku,
    decimal Price,
    decimal? CompareAtPrice,
    IReadOnlyList<ProductVariantOptionDto> Options);

/// <summary>Full public product detail. EF Core entities are never returned directly.</summary>
public sealed record ProductDetailDto(
    int Id,
    string? Slug,
    string Title,
    string? Description,
    string? Brand,
    ProductDetailCategoryDto? Category,
    ProductDetailAudienceDto Audience,
    ProductPriceRangeDto Price,
    decimal? CompareAtPrice,
    IReadOnlyList<ProductImageDto> Images,
    IReadOnlyList<ProductVariantDto> Variants);
