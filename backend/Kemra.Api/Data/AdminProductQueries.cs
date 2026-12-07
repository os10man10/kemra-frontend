using Kemra.Api.Models;

namespace Kemra.Api.Data;

/// <summary>Builds bounded, read-only product-list queries for admin screens.</summary>
public static class AdminProductQueries
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 50;

    public static (int Page, int PageSize) NormalizePaging(int page, int pageSize)
    {
        var normalizedSize = pageSize <= 0 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);
        var requestedPage = Math.Max(page, 1);
        var maxPage = int.MaxValue / normalizedSize;
        return (Math.Min(requestedPage, maxPage), normalizedSize);
    }

    public static IQueryable<Product> BuildListQuery(
        IQueryable<Product> products,
        string? search,
        string? publicationStatus)
    {
        ArgumentNullException.ThrowIfNull(products);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            products = products.Where(product =>
                product.Title.Contains(term)
                || (product.Brand != null && product.Brand.Contains(term))
                || (product.Category != null && product.Category.Name.Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(publicationStatus))
        {
            var status = publicationStatus.Trim().ToLowerInvariant();
            products = products.Where(product => product.PublicationStatus == status);
        }

        return products.OrderByDescending(product => product.Id);
    }
}
