using System.Data;
using System.Text.RegularExpressions;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace Kemra.Api.Endpoints;

/// <summary>Admin catalog endpoints guarded by the Owner-only policy.</summary>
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

    /// <summary>Canonical backend values. unlisted is intentionally not accepted.</summary>
    public static readonly string[] AllowedPublicationStatuses = ["draft", "published", "archived"];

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

        // Products: the admin list includes every publication status. Only whitelisted flat
        // columns are accepted; import identity and EF navigations never enter the payload.
        catalog.MapGet(ProductsRelativeRoute, async (
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            var items = await ProjectAdminProducts(db.Products.AsNoTracking())
                .ToListAsync(cancellationToken);

            return Results.Ok(items);
        })
        .WithName("GetAdminCatalogProducts")
        .WithTags("AdminCatalog")
        .WithSummary("Lists all admin products, including drafts and archived ones, by Id.")
        .Produces<IReadOnlyList<AdminProductListItemDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        catalog.MapPost(ProductsRelativeRoute, async (
            AdminCreateProductRequest request,
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateProductCreate(request, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var productValues = values!;

            if (!await db.Categories.AnyAsync(category => category.Id == productValues.CategoryId, cancellationToken))
            {
                return ProductReferenceInvalid("categoryId", "Category does not exist.");
            }

            if (!await db.Audiences.AnyAsync(audience => audience.Id == productValues.AudienceId, cancellationToken))
            {
                return ProductReferenceInvalid("audienceId", "Audience does not exist.");
            }

            var product = new Product
            {
                Title = productValues.Title,
                CategoryId = productValues.CategoryId,
                AudienceId = productValues.AudienceId,
                Price = productValues.Price,
                CompareAtPrice = productValues.CompareAtPrice,
                CostPerItem = productValues.CostPerItem,
                Brand = productValues.Brand,
                Description = productValues.Description,
                SeoTitle = productValues.SeoTitle,
                SeoDescription = productValues.SeoDescription,
                SeoHandle = productValues.SeoHandle,
                PublicationStatus = productValues.PublicationStatus,
                Tags = productValues.Tags
            };

            db.Products.Add(product);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))
            {
                return ProductSeoHandleConflict();
            }
            catch (DbUpdateException)
            {
                return ProductSaveUnavailable();
            }

            return Results.Created(ProductsRoute, ToProductListItem(product));
        })
        .WithName("CreateAdminCatalogProduct")
        .WithTags("AdminCatalog")
        .WithSummary("Creates one admin product from a whitelisted payload with a canonical publication status.")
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
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);

            if (product is null)
            {
                return ProductNotFound();
            }

            SetProductTag(httpResponse, product.RowVersion);
            httpResponse.Headers.CacheControl = "no-store";
            return Results.Ok(ToProductDetail(product));
        })
        .WithName("GetAdminCatalogProductById")
        .WithTags("AdminCatalog")
        .WithSummary("Gets one admin product by id with a strong ETag.")
        .Produces<AdminProductDetailDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // Full replacement. If-Match is checked before any database access, then against the
        // tracked current rowversion, and SaveChanges performs EF concurrency validation.
        catalog.MapPut(ProductByIdRelativeRoute, async (
            int id,
            AdminUpdateProductRequest request,
            HttpRequest httpRequest,
            HttpResponse httpResponse,
            KemraDbContext db,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateProductUpdate(request, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var ifMatch = ValidateIfMatchSyntax(httpRequest);
            if (ifMatch != IfMatchResult.Match)
            {
                return IfMatchFailure(ifMatch);
            }

            var product = await db.Products.FindAsync(new object[] { id }, cancellationToken);
            if (product is null)
            {
                return ProductNotFound();
            }

            if (CheckIfMatch(httpRequest, product.RowVersion) != IfMatchResult.Match)
            {
                return IfMatchFailure(CheckIfMatch(httpRequest, product.RowVersion));
            }

            var productValues = values!;
            if (!await db.Categories.AnyAsync(category => category.Id == productValues.CategoryId, cancellationToken))
            {
                return ProductReferenceInvalid("categoryId", "Category does not exist.");
            }

            if (!await db.Audiences.AnyAsync(audience => audience.Id == productValues.AudienceId, cancellationToken))
            {
                return ProductReferenceInvalid("audienceId", "Audience does not exist.");
            }

            // The current token is retained; SaveChanges emits a concurrency predicate.
            product.Title = productValues.Title;
            product.CategoryId = productValues.CategoryId;
            product.AudienceId = productValues.AudienceId;
            product.Price = productValues.Price;
            product.CompareAtPrice = productValues.CompareAtPrice;
            product.CostPerItem = productValues.CostPerItem;
            product.Brand = productValues.Brand;
            product.Description = productValues.Description;
            product.SeoTitle = productValues.SeoTitle;
            product.SeoDescription = productValues.SeoDescription;
            product.SeoHandle = productValues.SeoHandle;
            product.PublicationStatus = productValues.PublicationStatus;
            product.Tags = productValues.Tags;

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ProductConcurrencyConflict();
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))
            {
                return ProductSeoHandleConflict();
            }
            catch (DbUpdateException)
            {
                return ProductUpdateUnavailable();
            }

            SetProductTag(httpResponse, product.RowVersion);
            httpResponse.Headers.CacheControl = "no-store";
            return Results.Ok(ToProductDetail(product));
        })
        .WithName("UpdateAdminCatalogProduct")
        .WithTags("AdminCatalog")
        .WithSummary("Replaces one admin product with optimistic concurrency and CSRF protection.")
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

            var product = await db.Products.FindAsync(new object[] { id }, cancellationToken);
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

            if (!TryApplyProductPatch(product, patch, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var productValues = values!;

            // Validate Category/Audience references when those fields change, reusing existing rules.
            if (patch.CategoryId.IsPresent
                && !await db.Categories.AnyAsync(category => category.Id == productValues.CategoryId, cancellationToken))
            {
                return ProductReferenceInvalid("categoryId", "Category does not exist.");
            }

            if (patch.AudienceId.IsPresent
                && !await db.Audiences.AnyAsync(audience => audience.Id == productValues.AudienceId, cancellationToken))
            {
                return ProductReferenceInvalid("audienceId", "Audience does not exist.");
            }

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

            try
            {
                // Single SaveChanges; EF re-applies RowVersion concurrency predicate. No added transaction.
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ProductConcurrencyConflict();
            }
            catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))
            {
                return ProductSeoHandleConflict();
            }
            catch (DbUpdateException)
            {
                return ProductUpdateUnavailable();
            }

            SetProductTag(httpResponse, product.RowVersion);
            httpResponse.Headers.CacheControl = "no-store";
            return Results.Ok(ToProductDetail(product));
        })
        .WithName("PatchAdminCatalogProduct")
        .WithTags("AdminCatalog")
        .WithSummary("Applies a JSON Merge Patch partial update with optimistic concurrency and CSRF protection.")
        .Accepts<AdminPatchProductRequest>("application/json")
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
            // Its Inventory FK is Restrict, so no movement history can be removed with a product.
            var hasMovements = await db.InventoryMovements.AnyAsync(
                movement => db.Inventories.Any(stock =>
                    stock.Id == movement.InventoryId && stock.ProductId == id),
                cancellationToken);
            if (hasMovements)
            {
                return ProductDeleteConflict();
            }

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
                // One SaveChanges + Commit makes owned cleanup and product removal atomic.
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

    /// <summary>
    /// Pure validation and normalisation for product POST. No database access, no EF entity and
    /// no import identity. PublicationStatus defaults to draft and only the three canonical
    /// backend values are accepted; unlisted is rejected.
    /// </summary>
    public static bool TryValidateProductCreate(
        AdminCreateProductRequest? request,
        out AdminProductCreateValues? values,
        out Dictionary<string, string[]> errors)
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

        if (request.CategoryId <= 0)
        {
            errors["categoryId"] = ["CategoryId is required."];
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

        var description = TrimToNull(request.Description);
        if (description?.Length > ProductDescriptionMaxLength)
        {
            errors["description"] = [$"Description must be at most {ProductDescriptionMaxLength} characters."];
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
            tags);
        return true;
    }

    /// <summary>P2 full replacement uses the same pure P1 normalization and validation rules.</summary>
    public static bool TryValidateProductUpdate(
        AdminUpdateProductRequest? request,
        out AdminProductCreateValues? values,
        out Dictionary<string, string[]> errors)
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
                request.Tags),
            out values,
            out errors);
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
            patch.Tags.IsPresent ? (patch.Tags.IsNull ? null : patch.Tags.Value) : current.Tags);

        return TryValidateProductCreate(merged, out values, out errors);
    }

    private static string? TrimToNull(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static AdminProductListItemDto ToProductListItem(Product product) =>
        new(
            product.Id,
            product.Title,
            product.Brand,
            product.CategoryId,
            product.AudienceId,
            product.Price,
            product.CompareAtPrice,
            product.CostPerItem,
            product.PublicationStatus,
            product.SeoHandle);

    private static AdminProductDetailDto ToProductDetail(Product product) =>
        new(
            product.Id,
            product.Title,
            product.CategoryId,
            product.AudienceId,
            product.Price,
            product.CompareAtPrice,
            product.CostPerItem,
            product.Brand,
            product.Description,
            product.SeoTitle,
            product.SeoDescription,
            product.SeoHandle,
            product.PublicationStatus,
            product.Tags);

    /// <summary>
    /// Stable admin projection: all products by Id, including drafts and archived ones.
    /// Exposed so tests can inspect the query shape without opening a connection.
    /// </summary>
    public static IQueryable<AdminProductListItemDto> ProjectAdminProducts(IQueryable<Product> products) =>
        products
            .OrderBy(product => product.Id)
            .Select(product => new AdminProductListItemDto(
                product.Id,
                product.Title,
                product.Brand,
                product.CategoryId,
                product.AudienceId,
                product.Price,
                product.CompareAtPrice,
                product.CostPerItem,
                product.PublicationStatus,
                product.SeoHandle));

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

    /// <summary>Maps a SQL Server foreign-key violation without exposing SQL details.</summary>
    private static bool IsForeignKeyViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && sql.Number == 547)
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
}
