using System.Text.RegularExpressions;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Endpoints;

/// <summary>Admin catalog endpoints guarded by the Owner-only policy.</summary>
public static class AdminCatalogEndpoints
{
    public const string AdminCatalogGroupRoute = "/api/v1/admin/catalog";
    public const string CategoriesRoute = "/api/v1/admin/catalog/categories";
    public const string CategoryByIdRoute = "/api/v1/admin/catalog/categories/{id}";
    public const string CollectionsRoute = "/api/v1/admin/catalog/collections";
    public const string CollectionByIdRoute = "/api/v1/admin/catalog/collections/{id}";
    private const string CategoriesRelativeRoute = "/categories";
    private const string CategoryByIdRelativeRoute = "/categories/{id}";
    private const string CollectionsRelativeRoute = "/collections";
    private const string CollectionByIdRelativeRoute = "/collections/{id}";

    // Mirrors Category.Slug/Name nvarchar(128) and the unique IX_Categories_Slug index.
    public const int CategorySlugMaxLength = 128;
    public const int CategoryNameMaxLength = 128;

    // Mirrors Collection.Slug/Name nvarchar(128) and the unique IX_Collections_Slug index.
    public const int CollectionSlugMaxLength = 128;
    public const int CollectionNameMaxLength = 128;

    private static readonly Regex SlugPattern = new(
        "^[a-z0-9]+(?:-[a-z0-9]+)*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IEndpointRouteBuilder MapAdminCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // MapAdminGroup applies AdminOwnerOnly plus the marked CSRF filter once. The final
        // route remains /api/v1/admin/catalog/categories for both GET and POST.
        var catalog = endpoints.MapAdminGroup(
            AdminCatalogGroupRoute[AdminEndpointGroups.AdminPrefix.Length..]);

        catalog.MapGet(CategoriesRelativeRoute, async (
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            var items = await ProjectCategories(db.Categories.AsNoTracking())
                .ToListAsync(cancellationToken);

            return Results.Ok(items);
        })
        .WithName("GetAdminCatalogCategories")
        .WithTags("AdminCatalog")
        .WithSummary("Lists all categories for admin, including hidden ones, in display order.")
        .Produces<IReadOnlyList<AdminCategoryListItemDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        catalog.MapPost(CategoriesRelativeRoute, async (
            AdminCreateCategoryRequest request,
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateCategoryCreate(request, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var category = new Category
            {
                Slug = values!.Slug,
                Name = values.Name,
                Position = values.Position,
                IsVisible = values.IsVisible,
                IsComingSoon = values.IsComingSoon
            };

            db.Categories.Add(category);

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

            category.Slug = values!.Slug;
            category.Name = values.Name;
            category.Position = values.Position;
            category.IsVisible = values.IsVisible;
            category.IsComingSoon = values.IsComingSoon;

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
        // allowed when nothing references the category. Any reference becomes a generic 409.
        catalog.MapDelete(CategoryByIdRelativeRoute, async (
            int id,
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            var category = await db.Categories.FindAsync(new object[] { id }, cancellationToken);
            if (category is null)
            {
                return CategoryNotFound();
            }

            var hasProducts = db.Products.AnyAsync(product => product.CategoryId == id, cancellationToken);
            var hasBanners = db.Banners.AnyAsync(banner => banner.CategoryId == id, cancellationToken);
            var hasChildren = db.Categories.AnyAsync(child => child.ParentId == id, cancellationToken);
            // There is no direct Category-Collection FK; a collection link always goes through
            // a product, but the check is explicit so the rule survives model changes.
            var hasCollections = db.ProductCollections.AnyAsync(
                link => link.Product.CategoryId == id, cancellationToken);

            var usage = await Task.WhenAll(hasProducts, hasBanners, hasChildren, hasCollections);
            if (usage.Any(inUse => inUse))
            {
                return CategoryInUse();
            }

            db.Categories.Remove(category);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                return SaveUnavailable();
            }

            return Results.NoContent();
        })
        .WithName("DeleteAdminCatalogCategory")
        .WithTags("AdminCatalog")
        .WithSummary("Deletes one unused admin category; linked categories stay archived instead.")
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
            var items = await ProjectCollections(db.Collections.AsNoTracking())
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
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateCollectionCreate(request, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var collection = new Collection
            {
                Slug = values!.Slug,
                Name = values.Name,
                Position = values.Position,
                NavigationEnabled = values.NavigationEnabled,
                HomeEnabled = values.HomeEnabled
            };

            db.Collections.Add(collection);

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

            collection.Slug = values!.Slug;
            collection.Name = values.Name;
            collection.Position = values.Position;
            collection.NavigationEnabled = values.NavigationEnabled;
            collection.HomeEnabled = values.HomeEnabled;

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
            CancellationToken cancellationToken) =>
        {
            var collection = await db.Collections.FindAsync(new object[] { id }, cancellationToken);
            if (collection is null)
            {
                return CollectionNotFound();
            }

            var hasProducts = db.ProductCollections.AnyAsync(
                link => link.CollectionId == id, cancellationToken);
            var hasBanners = db.Banners.AnyAsync(banner => banner.CollectionId == id, cancellationToken);

            var usage = await Task.WhenAll(hasProducts, hasBanners);
            if (usage.Any(inUse => inUse))
            {
                return CollectionInUse();
            }

            db.Collections.Remove(collection);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                return CollectionSaveUnavailable();
            }

            return Results.NoContent();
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

        values = new AdminCategoryCreateValues(
            slug,
            name,
            request.Position,
            request.IsVisible ?? true,
            request.IsComingSoon ?? false);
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

        if (errors.Count > 0)
        {
            return false;
        }

        values = new AdminCategoryCreateValues(
            slug,
            name,
            request.Position,
            request.IsVisible!.Value,
            request.IsComingSoon!.Value);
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
        new(category.Id, category.Slug, category.Name, category.Position, category.IsVisible, category.IsComingSoon);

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

    private static IResult CategoryNotFound() =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Category not found.",
            detail: "The category does not exist.");

    private static IResult CategoryInUse() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Category is in use.",
            detail: "The category is referenced by other records and cannot be deleted.");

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
                category.IsComingSoon));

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

        values = new AdminCollectionValues(
            slug,
            name,
            request.Position,
            request.NavigationEnabled ?? true,
            request.HomeEnabled ?? true);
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

        if (errors.Count > 0)
        {
            return false;
        }

        values = new AdminCollectionValues(
            slug,
            name,
            request.Position,
            request.NavigationEnabled!.Value,
            request.HomeEnabled!.Value);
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
        new(collection.Id, collection.Slug, collection.Name, collection.NavigationEnabled,
            collection.HomeEnabled, collection.Position);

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
                collection.NavigationEnabled,
                collection.HomeEnabled,
                collection.Position));
}
