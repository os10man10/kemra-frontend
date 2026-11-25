namespace Kemra.Api.Endpoints;

/// <summary>Public category response. Internal visibility flags are not returned.</summary>
public sealed record CategoryListItemDto(
    int Id,
    string Slug,
    string Name,
    int Position,
    bool IsComingSoon);

/// <summary>Lowest and highest sellable price for one catalog product.</summary>
public sealed record ProductPriceRangeDto(decimal Min, decimal Max);

/// <summary>One product in the public list. EF Core entities are never returned directly.</summary>
public sealed record ProductListItemDto(
    int Id,
    string? Slug,
    string Title,
    string? Brand,
    string CategorySlug,
    string CategoryName,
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
