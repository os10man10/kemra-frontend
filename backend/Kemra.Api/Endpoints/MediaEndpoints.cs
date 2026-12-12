using Kemra.Api.Data;
using Kemra.Api.Media;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Endpoints;

public sealed record AdminMediaDto(
    int Id, string Url, string MimeType, long Bytes, int? Width, int? Height, string Kind, DateTimeOffset CreatedAt,
    int ProductImageCount, string? AltText, string StorageProvider, string Checksum, int CategoryImageCount, int CollectionImageCount, int UsageCount,
    int BannerMediaCount, int BannerPosterCount);
public sealed record AdminMediaUpdateRequest(string? AltText);
public sealed record AdminMediaListDto(IReadOnlyList<AdminMediaDto> Items, int Page, int PageSize, int Total, int TotalPages);

/// <summary>
/// Media library + secure upload. Admin operations require media permissions (Owner bypass) + CSRF + no-store. Binary bytes
/// stored by <see cref="IMediaStorageProvider"/>, never in DB; server-generated keys; safe
/// public retrieval; deletion blocked when referenced by any product image, category,
/// collection or banner (primary or poster media); no external provider assumed.
/// Metadata (alt text) can be updated.
/// </summary>
public static class MediaEndpoints
{
    public const string AdminRoute = "/api/v1/admin/media";
    public const string PublicContentRoute = "/api/v1/media/content/{key}";
    public const long DefaultMaxUploadBytes = 10L * 1024 * 1024;
    public const long DefaultMaxVideoBytes = 50L * 1024 * 1024;
    /// <summary>Whole multipart request ceiling for the upload endpoint only: 50MiB file + overhead.</summary>
    public const long MediaRequestBodyLimitBytes = 52L * 1024 * 1024;
    public const int AltTextMaxLength = 256;

    public static IEndpointRouteBuilder MapMediaEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup(AdminRoute)
            .RequireCsrf()
            .RequireReadWriteAuthorization(AdminPermissions.MediaRead, AdminPermissions.MediaWrite);

        admin.MapPost("", async (HttpRequest request, KemraDbContext db, IMediaStorageProvider storage, Microsoft.Extensions.Options.IOptions<MediaStorageOptions> opts, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) return Results.Problem(statusCode: 400, title: "multipart form required");
            IFormCollection form;
            try { form = await request.ReadFormAsync(ct); }
            catch (InvalidDataException) { return Results.Problem(statusCode: 400, title: "file exceeds size limit"); }
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null || file.Length == 0) return Results.Problem(statusCode: 400, title: "no file");

            var imageMax = opts.Value.MaxUploadBytes > 0 ? opts.Value.MaxUploadBytes : DefaultMaxUploadBytes;
            var videoMax = opts.Value.MaxVideoBytes > 0 ? opts.Value.MaxVideoBytes : DefaultMaxVideoBytes;
            var hardMax = Math.Max(imageMax, videoMax);
            if (file.Length > hardMax) return Results.Problem(statusCode: 400, title: "file exceeds size limit");

            byte[] bytes;
            try { using var ms = new MemoryStream(); await file.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
            catch { return Results.Problem(statusCode: 400, title: "could not read file"); }
            if (bytes.LongLength > hardMax) return Results.Problem(statusCode: 400, title: "file exceeds size limit");

            var v = MediaUploadValidator.Validate(bytes, hardMax);
            if (!v.Ok || v.Info is null) return Results.Problem(statusCode: 400, title: v.Error ?? "invalid media");

            var kindLimit = string.Equals(v.Info.Kind, "Video", StringComparison.Ordinal) ? videoMax : imageMax;
            if (bytes.LongLength > kindLimit) return Results.Problem(statusCode: 400, title: "file exceeds size limit");

            var key = MediaUploadValidator.SafeKey(v.Info.Extension);
            StoredMediaObject stored;
            try { stored = await storage.SaveAsync(key, bytes, v.Info.MimeType, ct); }
            catch { return Results.Problem(statusCode: 503, title: "media storage unavailable"); }

            var asset = new MediaAsset
            {
                StorageProvider = stored.StorageProvider,
                StorageKey = stored.StorageKey,
                Url = PublicUrl(stored.StorageKey),
                Kind = v.Info.Kind,
                MimeType = v.Info.MimeType,
                Bytes = stored.Bytes,
                Width = v.Info.Width,
                Height = v.Info.Height,
                Checksum = stored.ChecksumSha256,
                CreatedAt = DateTimeOffset.UtcNow
            };
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, request.HttpContext, ct);
            if (actorId is null) { try { await storage.DeleteAsync(stored.StorageKey, ct); } catch { } return ActorUnavailable(); }
            db.MediaAssets.Add(asset);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await db.SaveChangesAsync(ct);
                PartyAudit.Add(db, actorId.Value, request.HttpContext.TraceIdentifier, "media.created", "MediaAsset", asset.Id.ToString(),
                    null, new { asset.Kind, asset.MimeType }, null, DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch { try { await storage.DeleteAsync(stored.StorageKey, ct); } catch { } return Results.Problem(statusCode: 503, title: "media save unavailable"); }

            request.HttpContext.Response.Headers.CacheControl = "no-store";
            return Results.Created($"{AdminRoute}/{asset.Id}", Dto(asset, 0, 0, 0, 0, 0));
        })
        .WithMetadata(new RequestSizeLimitAttribute(MediaRequestBodyLimitBytes))
        .WithMetadata(new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MediaRequestBodyLimitBytes });

        admin.MapGet("", async (KemraDbContext db, CancellationToken ct, string? search = null, string? kind = null, int page = 1, int pageSize = 24) =>
        {
            // Optional kind filter (Phase 2D): omitted/blank defaults to Image for backward
            // compatibility; Video returns only videos and All returns both kinds.
            var normalizedKind = string.IsNullOrWhiteSpace(kind) ? "Image" : kind.Trim();
            if (!string.Equals(normalizedKind, "Image", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(normalizedKind, "Video", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(normalizedKind, "All", StringComparison.OrdinalIgnoreCase))
                return Results.Problem(statusCode: 400, title: "invalid media kind",
                    detail: "kind must be Image, Video or All.");
            var q = db.MediaAssets.AsNoTracking();
            if (string.Equals(normalizedKind, "Video", StringComparison.OrdinalIgnoreCase))
                q = q.Where(m => m.Kind == "Video");
            else if (!string.Equals(normalizedKind, "All", StringComparison.OrdinalIgnoreCase))
                q = q.Where(m => m.Kind == "Image");
            if (!string.IsNullOrWhiteSpace(search))
            {
                var t = search.Trim();
                q = q.Where(m => m.Url.Contains(t) || m.MimeType.Contains(t)
                    || (m.AltText != null && m.AltText.Contains(t)) || m.Checksum.Contains(t));
            }
            var total = await q.CountAsync(ct);
            var size = pageSize <= 0 ? 24 : Math.Min(pageSize, 100);
            var current = Math.Min(Math.Max(page, 1), int.MaxValue / size);
            var rows = await q.OrderByDescending(m => m.Id).Skip((current - 1) * size).Take(size)
                .Select(m => new
                {
                    m,
                    cnt = m.ProductImages.Count,
                    catCnt = db.Categories.Count(c => c.ImageMediaAssetId == m.Id),
                    colCnt = db.Collections.Count(c => c.ImageMediaAssetId == m.Id),
                    bannerCnt = db.Banners.Count(b => b.MediaAssetId == m.Id),
                    bannerPosterCnt = db.Banners.Count(b => b.PosterMediaAssetId == m.Id)
                }).ToListAsync(ct);
            return Results.Ok(new AdminMediaListDto(rows.Select(x => Dto(x.m, x.cnt, x.catCnt, x.colCnt, x.bannerCnt, x.bannerPosterCnt)).ToList(), current, size, total, (int)Math.Ceiling(total / (double)size)));
        });

        admin.MapGet("/{id:int}", async (int id, KemraDbContext db, CancellationToken ct) =>
        {
            var m = await db.MediaAssets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null) return Results.NotFound();
            var cnt = await db.ProductImages.CountAsync(p => p.MediaAssetId == id, ct);
            var catCnt = await db.Categories.CountAsync(c => c.ImageMediaAssetId == id, ct);
            var colCnt = await db.Collections.CountAsync(c => c.ImageMediaAssetId == id, ct);
            var bannerCnt = await db.Banners.CountAsync(b => b.MediaAssetId == id, ct);
            var bannerPosterCnt = await db.Banners.CountAsync(b => b.PosterMediaAssetId == id, ct);
            return Results.Ok(Dto(m, cnt, catCnt, colCnt, bannerCnt, bannerPosterCnt));
        });

        // Update metadata. Alt text max 256; unknown assets 404.
        admin.MapPut("/{id:int}", async (int id, AdminMediaUpdateRequest req, KemraDbContext db, HttpContext httpContext, CancellationToken ct) =>
        {
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, ct);
            if (actorId is null) { return ActorUnavailable(); }
            var m = await db.MediaAssets.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null) return Results.NotFound();
            var alt = req?.AltText?.Trim();
            if (alt is { Length: > AltTextMaxLength })
                return Results.Problem(statusCode: 400, title: "alt text too long", detail: $"Alt text must be at most {AltTextMaxLength} characters.");
            var altChanged = !string.Equals(m.AltText ?? string.Empty, string.IsNullOrEmpty(alt) ? string.Empty : alt, StringComparison.Ordinal);
            m.AltText = string.IsNullOrEmpty(alt) ? null : alt;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await db.SaveChangesAsync(ct);
                PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "media.updated", "MediaAsset", id.ToString(),
                    null, new { altTextChanged = altChanged }, null, DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateException) { return Results.Problem(statusCode: 503, title: "media update unavailable"); }
            var cnt = await db.ProductImages.CountAsync(p => p.MediaAssetId == id, ct);
            var catCnt = await db.Categories.CountAsync(c => c.ImageMediaAssetId == id, ct);
            var colCnt = await db.Collections.CountAsync(c => c.ImageMediaAssetId == id, ct);
            var bannerCnt = await db.Banners.CountAsync(b => b.MediaAssetId == id, ct);
            var bannerPosterCnt = await db.Banners.CountAsync(b => b.PosterMediaAssetId == id, ct);
            return Results.Ok(Dto(m, cnt, catCnt, colCnt, bannerCnt, bannerPosterCnt));
        });

        // Safe delete: blocked when referenced by any product image, category, collection or banner;
        // stored file removed only after DB row removal and only for this provider; never
        // deletes a file used elsewhere. Unreferenced assets are removed safely.
        admin.MapDelete("/{id:int}", async (int id, [Microsoft.AspNetCore.Mvc.FromServices] KemraDbContext db, [Microsoft.AspNetCore.Mvc.FromServices] IMediaStorageProvider storage, HttpContext httpContext, CancellationToken ct) =>
        {
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, ct);
            if (actorId is null) { return ActorUnavailable(); }
            var m = await db.MediaAssets.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null) return Results.NotFound();

            var usedByProduct = await db.ProductImages.AnyAsync(p => p.MediaAssetId == id, ct);
            var usedByCategory = await db.Categories.AnyAsync(c => c.ImageMediaAssetId == id, ct);
            var usedByCollection = await db.Collections.AnyAsync(c => c.ImageMediaAssetId == id, ct);
            var usedByBanner = await db.Banners.AnyAsync(b => b.MediaAssetId == id || b.PosterMediaAssetId == id, ct);
            if (usedByProduct || usedByCategory || usedByCollection || usedByBanner)
                return Results.Problem(statusCode: 409, title: "media still referenced",
                    detail: "This media asset is used by a product, category, collection or banner and cannot be deleted.");

            var key = m.StorageKey; var provider = m.StorageProvider; var kind = m.Kind;
            db.MediaAssets.Remove(m);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await db.SaveChangesAsync(ct);
                PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "media.deleted", "MediaAsset", id.ToString(),
                    new { kind }, null, null, DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateException) { return Results.Problem(statusCode: 409, title: "media still referenced",
                detail: "This media asset is used by a product, category, collection or banner and cannot be deleted."); }
            if (provider == storage.Name && !string.IsNullOrEmpty(key)) { try { await storage.DeleteAsync(key, ct); } catch { } }
            return Results.NoContent();
        });

        // Safe public retrieval; server-owned key; no traversal; secure content headers.
        endpoints.MapGet(PublicContentRoute, async (string key, KemraDbContext db, IMediaStorageProvider storage, HttpContext httpContext, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(key) || key.Length > 128
                || key.IndexOfAny(new[] { '/', '\\' }) >= 0 || key.Contains("..", StringComparison.Ordinal) || key.Contains(':', StringComparison.Ordinal))
                return Results.NotFound();
            var meta = await db.MediaAssets.AsNoTracking().FirstOrDefaultAsync(m => m.StorageKey == key, ct);
            if (meta is null) return Results.NotFound();
            var stream = await storage.OpenReadAsync(meta.StorageKey, ct);
            if (stream is null) return Results.NotFound();
            // Explicit on this public/file response (also set globally on OnStarting):
            // stored bytes must never be sniffed as a different content type.
            httpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";
            httpContext.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
            return Results.File(stream, meta.MimeType, enableRangeProcessing: true);
        })
        .RequireRateLimiting(CatalogEndpoints.CatalogRateLimitPolicy)
        .AllowAnonymous();

        return endpoints;
    }

    public static string PublicUrl(string key) => $"/api/v1/media/content/{key}";

    private static IResult ActorUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Acting administrator could not be verified.",
            detail: "The operation was not saved.");

    private static AdminMediaDto Dto(MediaAsset m, int productImageCount, int categoryImageCount, int collectionImageCount, int bannerMediaCount, int bannerPosterCount) =>
        new(m.Id, m.Url, m.MimeType, m.Bytes, m.Width, m.Height, m.Kind, m.CreatedAt, productImageCount,
            m.AltText, m.StorageProvider, m.Checksum, categoryImageCount, collectionImageCount,
            productImageCount + categoryImageCount + collectionImageCount + bannerMediaCount + bannerPosterCount,
            bannerMediaCount, bannerPosterCount);
}
