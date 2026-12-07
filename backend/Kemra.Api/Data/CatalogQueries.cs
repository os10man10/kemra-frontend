using System.Linq.Expressions;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Data;

/// <summary>Read-only catalog query options supplied by the public products endpoint.</summary>
public sealed record CatalogProductFilter(
    string? Search = null,
    string? CategorySlug = null,
    string? CollectionSlug = null,
    string? AudienceCode = null,
    IReadOnlyCollection<string>? CategorySlugs = null);

/// <summary>
/// Shared no-tracking queries for the public catalog. These methods only build queries;
/// endpoints execute them with async EF Core operators.
/// </summary>
public static class CatalogQueries
{
    public const string PublishedStatus = "published";
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int SearchMaxLength = 100;
    public const int SlugMaxLength = 128;
    public const int AudienceCodeMaxLength = 128;

    /// <summary>
    /// Public products must be published, have no category or a visible category, and either
    /// have no variants or have at least one active variant. Products whose only variants are
    /// inactive are not sellable. Uncategorized (category-independent) products remain
    /// eligible. The expression is exposed so tests can verify the rule without writing rows.
    /// </summary>
    public static readonly Expression<Func<Product, bool>> VisiblePublishedProduct =
        product => product.PublicationStatus == PublishedStatus
            && (product.Category == null
                || (product.Category.IsVisible && (product.Category.Parent == null || product.Category.Parent.IsVisible)))
            && (!product.Variants.Any() || product.Variants.Any(variant => variant.IsActive));

    public static IQueryable<Category> VisibleCategories(KemraDbContext db) =>
        db.Categories
            .AsNoTracking()
            .Include(category => category.Image)
            .Where(category => category.IsVisible);

    public static IQueryable<Product> PublishedProducts(KemraDbContext db, CatalogProductFilter filter)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Products
            .AsNoTracking()
            .Where(VisiblePublishedProduct);

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim();
            query = query.Where(product =>
                product.Title.Contains(term)
                || (product.Brand != null && product.Brand.Contains(term)));
        }

        // When a hierarchy-aware slug set is supplied, it already contains the selected
        // category and descendants. Applying the root slug as well would exclude children.
        if (filter.CategorySlugs is not { Count: > 0 } && !string.IsNullOrWhiteSpace(filter.CategorySlug))
        {
            var slug = filter.CategorySlug.Trim();
            query = query.Where(product => product.Category != null && product.Category.Slug == slug);
        }

        // Department listing: products assigned to the department itself OR any of its descendants.
        if (filter.CategorySlugs is { Count: > 0 } categorySlugs)
        {
            var slugs = categorySlugs.Select(s => s.Trim()).ToList();
            query = query.Where(product => product.Category != null && slugs.Contains(product.Category.Slug));
        }

        if (!string.IsNullOrWhiteSpace(filter.CollectionSlug))
        {
            var slug = filter.CollectionSlug.Trim();
            query = query.Where(product =>
                product.ProductCollections.Any(link => link.Collection.Slug == slug));
        }

        if (!string.IsNullOrWhiteSpace(filter.AudienceCode))
        {
            var code = filter.AudienceCode.Trim();
            query = query.Where(product => product.Audience.Code == code);
        }

        return query;
    }

    /// <summary>Clamps invalid or oversized paging values before they reach SQL.</summary>
    public static (int Page, int PageSize) NormalizePaging(int page, int pageSize)
    {
        var size = pageSize <= 0 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);
        var requestedPage = page < 1 ? 1 : page;

        // Keep the multiplication used by Skip inside the int range.
        var maxPage = int.MaxValue / size;
        return (Math.Min(requestedPage, maxPage), size);
    }
}
