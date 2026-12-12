using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Endpoints;

/// <summary>
/// Admin banner read model. Resolved media/poster/destination display fields are
/// included for the admin UI; storage internals (provider, key, checksum) and EF
/// entities are never exposed. The opaque RowVersion travels as a quoted ETag
/// (also returned in the ETag response header); If-Match is not enforced in v1.
/// </summary>
public sealed record AdminBannerDto(
    int Id,
    string? Eyebrow,
    string? Title,
    string? Subtitle,
    string? CtaLabel,
    string? CtaLink,
    string? AltText,
    int MediaAssetId,
    string? MediaUrl,
    string? MediaMimeType,
    string? MediaKind,
    int? PosterMediaAssetId,
    string? PosterUrl,
    int? CategoryId,
    string? CategorySlug,
    string? CategoryName,
    int? CollectionId,
    string? CollectionSlug,
    string? CollectionName,
    int Position,
    bool IsVisible,
    bool ShowEyebrow,
    bool ShowTitle,
    bool ShowDescription,
    bool ShowButton,
    string ContentAlignment,
    int OverlayOpacity,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    string ETag,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>One bounded page of admin banners plus paging totals.</summary>
public sealed record AdminBannerListDto(IReadOnlyList<AdminBannerDto> Items, int Page, int PageSize, int Total, int TotalPages);

/// <summary>
/// Public banner read model (Phase 2E-2b). Only banners that are visible and inside
/// their schedule window are ever returned, so no visibility/schedule flags are
/// exposed. RowVersion/ETag, storage internals (provider, key, checksum) and admin
/// auditing fields are never included.
/// </summary>
public sealed record PublicBannerDto(
    int Id,
    string? Eyebrow,
    string? Title,
    string? Subtitle,
    string? CtaLabel,
    string? CtaLink,
    string? AltText,
    int MediaAssetId,
    string? MediaUrl,
    string? MediaMimeType,
    string? MediaKind,
    int? PosterMediaAssetId,
    string? PosterUrl,
    int? CategoryId,
    string? CategorySlug,
    int? CollectionId,
    string? CollectionSlug,
    int Position,
    bool ShowEyebrow,
    bool ShowTitle,
    bool ShowDescription,
    bool ShowButton,
    string ContentAlignment,
    int OverlayOpacity);

/// <summary>
/// Create/update payload for an admin banner (full replacement on PUT, including
/// Position). Only whitelisted writable fields are exposed; no Id, RowVersion or EF
/// entity can be bound from JSON. Nullable flags let omitted values fall back to the
/// model defaults (hidden, all content shown, overlay 48, alignment left).
/// </summary>
public sealed record AdminBannerSaveRequest(
    string? Eyebrow,
    string? Title,
    string? Subtitle,
    string? CtaLabel,
    string? CtaLink,
    string? AltText,
    int? MediaAssetId,
    int? PosterMediaAssetId,
    int? CategoryId,
    int? CollectionId,
    int Position,
    bool? IsVisible,
    bool? ShowEyebrow,
    bool? ShowTitle,
    bool? ShowDescription,
    bool? ShowButton,
    string? ContentAlignment,
    int? OverlayOpacity,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt);

/// <summary>Validated, normalised banner values. Never bound from JSON.</summary>
public sealed record AdminBannerValues(
    string? Eyebrow,
    string? Title,
    string? Subtitle,
    string? CtaLabel,
    string? CtaLink,
    string? AltText,
    int MediaAssetId,
    int? PosterMediaAssetId,
    int? CategoryId,
    int? CollectionId,
    int Position,
    bool IsVisible,
    bool ShowEyebrow,
    bool ShowTitle,
    bool ShowDescription,
    bool ShowButton,
    string ContentAlignment,
    int OverlayOpacity,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt);

/// <summary>
/// Admin banners API (Phase 2E-2a). The whole group uses the shared banners permission policy
/// policy + CSRF marker via <see cref="AdminEndpointGroups.MapAdminGroup"/>.
/// Validation mirrors the Banner model exactly (text lengths from KemraDbContext,
/// destination Category XOR Collection, CtaLink never combined with a structured
/// destination, poster only for video primaries); the database check constraints are
/// a second line of defence, never the primary error surface. The public read
/// route is registered separately by <see cref="MapPublicBannerEndpoints"/>.
/// </summary>
public static class BannerEndpoints
{
    public const string AdminBannersRoute = "/api/v1/admin/banners";
    public const string BannerByIdRoute = AdminBannersRoute + "/{id}";
    public const string PublicBannersRoute = "/api/v1/catalog/banners";
    private const string BannersRelativeRoute = "/banners";
    private const string BannerByIdRelativeRoute = "/{id}";

    // Mirrors the Banner column lengths configured in KemraDbContext.ConfigureBanners.
    public const int EyebrowMaxLength = 60;
    public const int TitleMaxLength = 256;
    public const int SubtitleMaxLength = 1000;
    public const int CtaLabelMaxLength = 64;
    public const int CtaLinkMaxLength = 256;
    public const int AltTextMaxLength = 160;

    private static readonly string[] AllowedAlignments = ["left", "center", "right"];

    public static IEndpointRouteBuilder MapBannerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var banners = endpoints.MapAdminGroup(BannersRelativeRoute, AdminPermissions.BannersRead, AdminPermissions.BannersWrite);

        banners.MapGet("", async (
            KemraDbContext db,
            CancellationToken cancellationToken,
            string? search = null,
            int page = 1,
            int pageSize = 24) =>
        {
            IQueryable<Banner> query = db.Banners
                .AsNoTracking()
                .Include(banner => banner.MediaAsset)
                .Include(banner => banner.PosterMediaAsset)
                .Include(banner => banner.Category)
                .Include(banner => banner.Collection);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                query = query.Where(banner =>
                    (banner.Title != null && banner.Title.Contains(term))
                    || (banner.Eyebrow != null && banner.Eyebrow.Contains(term))
                    || (banner.Subtitle != null && banner.Subtitle.Contains(term))
                    || (banner.CtaLabel != null && banner.CtaLabel.Contains(term))
                    || (banner.CtaLink != null && banner.CtaLink.Contains(term)));
            }

            var total = await query.CountAsync(cancellationToken);
            var size = pageSize <= 0 ? 24 : Math.Min(pageSize, 100);
            var current = Math.Min(Math.Max(page, 1), int.MaxValue / size);
            var rows = await query
                .OrderBy(banner => banner.Position)
                .ThenBy(banner => banner.Id)
                .Skip((current - 1) * size)
                .Take(size)
                .ToListAsync(cancellationToken);
            return Results.Ok(new AdminBannerListDto(
                rows.Select(ToDto).ToList(), current, size, total,
                (int)Math.Ceiling(total / (double)size)));
        })
        .WithName("ListAdminBanners")
        .WithTags("AdminBanners")
        .WithSummary("Lists admin banners in display order with paging and optional text search.")
        .Produces<AdminBannerListDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        banners.MapGet(BannerByIdRelativeRoute, async (
            int id,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var banner = await FindBannerAsync(db, id, cancellationToken);
            if (banner is null) return BannerNotFound();
            SetETag(httpContext, banner);
            return Results.Ok(ToDto(banner));
        })
        .WithName("GetAdminBannerById")
        .WithTags("AdminBanners")
        .WithSummary("Gets one admin banner by id with its RowVersion as a strong ETag.")
        .Produces<AdminBannerDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        banners.MapPost("", async (
            AdminBannerSaveRequest request,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidate(request, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            if (await ValidateReferencesAsync(db, values!, cancellationToken) is { } referenceError)
            {
                return referenceError;
            }

            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) { return ActorUnavailable(); }

            var banner = new Banner
            {
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            ApplyValues(banner, values!);
            db.Banners.Add(banner);
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "banner.created", "Banner", banner.Id.ToString(),
                    null, new { banner.IsVisible }, null, DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                return SaveUnavailable();
            }

            var savedBanner = await FindBannerAsync(db, banner.Id, cancellationToken) ?? banner;
            SetETag(httpContext, savedBanner);
            return Results.Created($"{AdminBannersRoute}/{savedBanner.Id}", ToDto(savedBanner));
        })
        .WithName("CreateAdminBanner")
        .WithTags("AdminBanners")
        .WithSummary("Creates one admin banner after reference and destination validation.")
        .Produces<AdminBannerDto>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        banners.MapPut(BannerByIdRelativeRoute, async (
            int id,
            AdminBannerSaveRequest request,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidate(request, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var banner = await db.Banners.FindAsync(new object[] { id }, cancellationToken);
            if (banner is null) return BannerNotFound();

            if (await ValidateReferencesAsync(db, values!, cancellationToken) is { } referenceError)
            {
                return referenceError;
            }

            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) { return ActorUnavailable(); }
            var beforeVisible = banner.IsVisible;
            ApplyValues(banner, values!);
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "banner.updated", "Banner", banner.Id.ToString(),
                    new { isVisible = beforeVisible }, new { banner.IsVisible }, null, DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ConcurrencyConflict();
            }
            catch (DbUpdateException)
            {
                return SaveUnavailable();
            }

            var savedBanner = await FindBannerAsync(db, banner.Id, cancellationToken) ?? banner;
            SetETag(httpContext, savedBanner);
            return Results.Ok(ToDto(savedBanner));
        })
        .WithName("UpdateAdminBanner")
        .WithTags("AdminBanners")
        .WithSummary("Fully replaces one admin banner, including its Position. Returns the new ETag; If-Match is not enforced in v1.")
        .Produces<AdminBannerDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        banners.MapDelete(BannerByIdRelativeRoute, async (
            int id,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) { return ActorUnavailable(); }
            var banner = await db.Banners.FindAsync(new object[] { id }, cancellationToken);
            if (banner is null) return BannerNotFound();

            var beforeVisible = banner.IsVisible;
            db.Banners.Remove(banner);
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "banner.deleted", "Banner", id.ToString(),
                    new { isVisible = beforeVisible }, null, null, DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ConcurrencyConflict();
            }
            catch (DbUpdateException)
            {
                return DeleteConflict();
            }

            return Results.NoContent();
        })
        .WithName("DeleteAdminBanner")
        .WithTags("AdminBanners")
        .WithSummary("Deletes one admin banner; a concurrent change or failed save maps to HTTP 409.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    /// <summary>
    /// Public banners (Phase 2E-2b): visible banners inside their schedule window,
    /// ordered by Position then Id. EndsAt is inclusive, matching the public
    /// discount window precedent. A structured category destination must itself be
    /// publicly visible (including its parent), mirroring the public product rule.
    /// No authentication is required and no admin data is exposed.
    /// </summary>
    public static IEndpointRouteBuilder MapPublicBannerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(PublicBannersRoute, async (KemraDbContext db, TimeProvider timeProvider, CancellationToken cancellationToken) =>
        {
            var now = timeProvider.GetUtcNow();
            var banners = await db.Banners
                .AsNoTracking()
                .Include(banner => banner.MediaAsset)
                .Include(banner => banner.PosterMediaAsset)
                .Include(banner => banner.Category)
                .Include(banner => banner.Collection)
                .Where(banner =>
                    banner.IsVisible
                    && (banner.StartsAt == null || banner.StartsAt <= now)
                    && (banner.EndsAt == null || now <= banner.EndsAt)
                    && (banner.CategoryId == null
                        || (banner.Category != null
                            && banner.Category.IsVisible
                            && (banner.Category.Parent == null || banner.Category.Parent.IsVisible))))
                .OrderBy(banner => banner.Position)
                .ThenBy(banner => banner.Id)
                .ToListAsync(cancellationToken);
            return Results.Ok(banners.Select(ToPublicDto).ToList());
        })
        .RequireRateLimiting(CatalogEndpoints.CatalogRateLimitPolicy)
        .WithName("GetPublicBanners")
        .WithTags("Catalog")
        .WithSummary("Lists visible, in-window public banners in display order.")
        .Produces<IReadOnlyList<PublicBannerDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

        return endpoints;
    }

    /// <summary>Maps a banner (with any loaded navigations) to the safe public DTO.</summary>
    public static PublicBannerDto ToPublicDto(Banner banner) =>
        new(
            banner.Id,
            banner.Eyebrow,
            banner.Title,
            banner.Subtitle,
            banner.CtaLabel,
            banner.CtaLink,
            banner.AltText,
            banner.MediaAssetId,
            banner.MediaAsset?.Url,
            banner.MediaAsset?.MimeType,
            banner.MediaAsset?.Kind,
            banner.PosterMediaAssetId,
            banner.PosterMediaAsset?.Url,
            banner.CategoryId,
            banner.Category?.Slug,
            banner.CollectionId,
            banner.Collection?.Slug,
            banner.Position,
            banner.ShowEyebrow,
            banner.ShowTitle,
            banner.ShowDescription,
            banner.ShowButton,
            banner.ContentAlignment,
            banner.OverlayOpacity);

    /// <summary>Maps a banner (with any loaded navigations) to the admin DTO without storage internals.</summary>
    public static AdminBannerDto ToDto(Banner banner) =>
        new(
            banner.Id,
            banner.Eyebrow,
            banner.Title,
            banner.Subtitle,
            banner.CtaLabel,
            banner.CtaLink,
            banner.AltText,
            banner.MediaAssetId,
            banner.MediaAsset?.Url,
            banner.MediaAsset?.MimeType,
            banner.MediaAsset?.Kind,
            banner.PosterMediaAssetId,
            banner.PosterMediaAsset?.Url,
            banner.CategoryId,
            banner.Category?.Slug,
            banner.Category?.Name,
            banner.CollectionId,
            banner.Collection?.Slug,
            banner.Collection?.Name,
            banner.Position,
            banner.IsVisible,
            banner.ShowEyebrow,
            banner.ShowTitle,
            banner.ShowDescription,
            banner.ShowButton,
            banner.ContentAlignment,
            banner.OverlayOpacity,
            banner.StartsAt,
            banner.EndsAt,
            banner.RowVersion is { Length: > 0 } rowVersion
                ? AdminCatalogEndpoints.FormatProductTag(rowVersion)
                : string.Empty,
            banner.CreatedAt,
            banner.UpdatedAt);

    /// <summary>
    /// Pure validation/normalisation (no database access), shared by POST and PUT.
    /// Media existence/kind and structured-destination existence need the database
    /// and are checked separately by the handlers. Combination rules enforced here:
    /// Category XOR Collection, CtaLink never combined with either, poster != primary.
    /// </summary>
    public static bool TryValidate(
        AdminBannerSaveRequest? request,
        out AdminBannerValues? values,
        out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        if (request is null)
        {
            errors["request"] = ["A banner payload is required."];
            return false;
        }

        var eyebrow = NormalizeOptionalText(request.Eyebrow, "eyebrow", "Eyebrow", EyebrowMaxLength, errors);
        var title = NormalizeOptionalText(request.Title, "title", "Title", TitleMaxLength, errors);
        var subtitle = NormalizeOptionalText(request.Subtitle, "subtitle", "Subtitle", SubtitleMaxLength, errors);
        var ctaLabel = NormalizeOptionalText(request.CtaLabel, "ctaLabel", "CtaLabel", CtaLabelMaxLength, errors);
        var altText = NormalizeOptionalText(request.AltText, "altText", "AltText", AltTextMaxLength, errors);
        var ctaLink = NormalizeOptionalText(request.CtaLink, "ctaLink", "CtaLink", CtaLinkMaxLength, errors);
        if (ctaLink is not null && !IsSafeInternalLink(ctaLink))
        {
            errors["ctaLink"] = ["CtaLink must be a safe internal path starting with '/' (no external URL, '//', backslash or whitespace)."];
        }

        if (request.MediaAssetId is null or <= 0)
        {
            errors["mediaAssetId"] = ["MediaAssetId is required and must be a positive id."];
        }

        if (request.PosterMediaAssetId is <= 0)
        {
            errors["posterMediaAssetId"] = ["PosterMediaAssetId, when supplied, must be a positive id."];
        }
        else if (request.PosterMediaAssetId is { } posterId
            && request.MediaAssetId is { } primaryId && posterId == primaryId)
        {
            errors["posterMediaAssetId"] = ["PosterMediaAssetId must differ from MediaAssetId."];
        }

        if (request.CategoryId is <= 0)
        {
            errors["categoryId"] = ["CategoryId, when supplied, must be a positive id."];
        }

        if (request.CollectionId is <= 0)
        {
            errors["collectionId"] = ["CollectionId, when supplied, must be a positive id."];
        }

        if (request.CategoryId is not null && request.CollectionId is not null)
        {
            errors["categoryId"] = ["A banner can target a category or a collection, not both."];
            errors["collectionId"] = ["A banner can target a category or a collection, not both."];
        }

        if (ctaLink is not null && (request.CategoryId is not null || request.CollectionId is not null))
        {
            errors["ctaLink"] = ["CtaLink cannot be combined with a category or collection destination."];
        }

        if (request.Position < 0)
        {
            errors["position"] = ["Position must be zero or greater."];
        }

        var alignment = string.IsNullOrWhiteSpace(request.ContentAlignment)
            ? "left"
            : request.ContentAlignment.Trim().ToLowerInvariant();
        if (!AllowedAlignments.Contains(alignment))
        {
            errors["contentAlignment"] = ["ContentAlignment must be 'left', 'center' or 'right'."];
        }

        if (request.OverlayOpacity is < 0 or > 100)
        {
            errors["overlayOpacity"] = ["OverlayOpacity must be between 0 and 100."];
        }

        if (request.StartsAt is { } startsAt && request.EndsAt is { } endsAt && endsAt < startsAt)
        {
            errors["endsAt"] = ["EndsAt must not be earlier than StartsAt."];
        }

        if (errors.Count > 0)
        {
            return false;
        }

        values = new AdminBannerValues(
            eyebrow,
            title,
            subtitle,
            ctaLabel,
            ctaLink,
            altText,
            request.MediaAssetId!.Value,
            request.PosterMediaAssetId,
            request.CategoryId,
            request.CollectionId,
            request.Position,
            request.IsVisible ?? false,
            request.ShowEyebrow ?? true,
            request.ShowTitle ?? true,
            request.ShowDescription ?? true,
            request.ShowButton ?? true,
            alignment,
            request.OverlayOpacity ?? 48,
            request.StartsAt,
            request.EndsAt);
        return true;
    }

    /// <summary>
    /// A CtaLink is safe only as an internal absolute path: starts with '/', never
    /// '//' or '/\', no backslashes, no whitespace/control characters, no scheme
    /// separator, and no encoded leading slash/backslash that could become a
    /// protocol-relative URL after decoding.
    /// </summary>
    public static bool IsSafeInternalLink(string? link)
    {
        if (string.IsNullOrWhiteSpace(link)) return false;
        var value = link.Trim();
        if (value.Length == 0 || value[0] != '/') return false;
        if (value.Length > 1 && value[1] == '/') return false;
        if (value.StartsWith("/%2f", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("/%5c", StringComparison.OrdinalIgnoreCase)) return false;
        if (value.Contains('\\')) return false;
        if (value.Contains("://", StringComparison.Ordinal)) return false;
        if (value.Any(char.IsWhiteSpace) || value.Any(char.IsControl)) return false;
        return true;
    }

    private static async Task<Banner?> FindBannerAsync(KemraDbContext db, int id, CancellationToken cancellationToken) =>
        await db.Banners
            .AsNoTracking()
            .Include(banner => banner.MediaAsset)
            .Include(banner => banner.PosterMediaAsset)
            .Include(banner => banner.Category)
            .Include(banner => banner.Collection)
            .FirstOrDefaultAsync(banner => banner.Id == id, cancellationToken);

    /// <summary>
    /// Database-backed reference checks in handler order: primary media exists and is
    /// Image/Video; poster (when set) exists, is an Image, and its primary is a Video;
    /// structured destinations exist. Returns a ValidationProblem result, or null.
    /// </summary>
    private static async Task<IResult?> ValidateReferencesAsync(
        KemraDbContext db,
        AdminBannerValues values,
        CancellationToken cancellationToken)
    {
        var primaryKind = await db.MediaAssets
            .Where(media => media.Id == values.MediaAssetId)
            .Select(media => media.Kind)
            .FirstOrDefaultAsync(cancellationToken);
        if (primaryKind is null)
        {
            return ReferenceInvalid("mediaAssetId", "Media asset does not exist.");
        }

        if (!string.Equals(primaryKind, "Image", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(primaryKind, "Video", StringComparison.OrdinalIgnoreCase))
        {
            return ReferenceInvalid("mediaAssetId", "Media asset has an unsupported kind.");
        }

        if (values.PosterMediaAssetId is { } posterId)
        {
            var posterKind = await db.MediaAssets
                .Where(media => media.Id == posterId)
                .Select(media => media.Kind)
                .FirstOrDefaultAsync(cancellationToken);
            if (posterKind is null)
            {
                return ReferenceInvalid("posterMediaAssetId", "Poster media asset does not exist.");
            }

            if (!string.Equals(posterKind, "Image", StringComparison.OrdinalIgnoreCase))
            {
                return ReferenceInvalid("posterMediaAssetId", "Poster media asset must be an image.");
            }

            if (string.Equals(primaryKind, "Image", StringComparison.OrdinalIgnoreCase))
            {
                return ReferenceInvalid("posterMediaAssetId", "A poster can only be set when the primary media is a video.");
            }
        }

        if (values.CategoryId is { } categoryId
            && !await db.Categories.AnyAsync(category => category.Id == categoryId, cancellationToken))
        {
            return ReferenceInvalid("categoryId", "Category does not exist.");
        }

        if (values.CollectionId is { } collectionId
            && !await db.Collections.AnyAsync(collection => collection.Id == collectionId, cancellationToken))
        {
            return ReferenceInvalid("collectionId", "Collection does not exist.");
        }

        return null;
    }

    private static void ApplyValues(Banner banner, AdminBannerValues values)
    {
        banner.Eyebrow = values.Eyebrow;
        banner.Title = values.Title;
        banner.Subtitle = values.Subtitle;
        banner.CtaLabel = values.CtaLabel;
        banner.CtaLink = values.CtaLink;
        banner.AltText = values.AltText;
        banner.MediaAssetId = values.MediaAssetId;
        banner.PosterMediaAssetId = values.PosterMediaAssetId;
        banner.CategoryId = values.CategoryId;
        banner.CollectionId = values.CollectionId;
        banner.Position = values.Position;
        banner.IsVisible = values.IsVisible;
        banner.ShowEyebrow = values.ShowEyebrow;
        banner.ShowTitle = values.ShowTitle;
        banner.ShowDescription = values.ShowDescription;
        banner.ShowButton = values.ShowButton;
        banner.ContentAlignment = values.ContentAlignment;
        banner.OverlayOpacity = values.OverlayOpacity;
        banner.StartsAt = values.StartsAt;
        banner.EndsAt = values.EndsAt;
        banner.UpdatedAt = DateTimeOffset.UtcNow;
    }

    private static string? NormalizeOptionalText(
        string? input,
        string field,
        string label,
        int maxLength,
        Dictionary<string, string[]> errors)
    {
        var trimmed = input?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (trimmed.Length > maxLength)
        {
            errors[field] = [$"{label} must be at most {maxLength} characters."];
        }

        return trimmed;
    }

    private static void SetETag(HttpContext httpContext, Banner banner)
    {
        if (banner.RowVersion is { Length: > 0 } rowVersion)
        {
            httpContext.Response.Headers.ETag = AdminCatalogEndpoints.FormatProductTag(rowVersion);
        }
    }

    private static IResult ReferenceInvalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { [field] = [message] });

    private static IResult BannerNotFound() =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Banner not found.",
            detail: "The banner does not exist.");

    private static IResult SaveUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Banner could not be saved.",
            detail: "The banner store is unavailable.");

    private static IResult ActorUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Acting administrator could not be verified.",
            detail: "The operation was not saved.");

    private static IResult ConcurrencyConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Banner was changed.",
            detail: "The banner has changed. Reload and retry.");

    private static IResult DeleteConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Banner could not be deleted.",
            detail: "The banner could not be deleted. Reload and retry.");
}
