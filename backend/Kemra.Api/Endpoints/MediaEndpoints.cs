using Kemra.Api.Data;
using Kemra.Api.Media;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Endpoints;

public sealed record AdminMediaDto(
    int Id, string Url, string MimeType, long Bytes, int? Width, int? Height, string Kind, DateTimeOffset CreatedAt,
    int ProductImageCount, string? AltText, string StorageProvider, string Checksum, int CategoryImageCount, int CollectionImageCount, int UsageCount);
public sealed record AdminMediaUpdateRequest(string? AltText);
public sealed record AdminMediaListDto(IReadOnlyList<AdminMediaDto> Items, int Page, int PageSize, int Total, int TotalPages);

/// <summary>
/// Media library + secure upload. Admin operations Owner-only + CSRF + no-store. Binary bytes
/// stored by <see cref="IMediaStorageProvider"/>, never in DB; server-generated keys; safe
/// public retrieval; deletion blocked when referenced by any product image, category or
/// collection; no external provider assumed. Metadata (alt text) can be updated.
/// </summary>
public static class MediaEndpoints
{
    public const string AdminRoute = "/api/v1/admin/media";
    public const string PublicContentRoute = "/api/v1/media/content/{key}";
    public const long DefaultMaxUploadBytes = 10L * 1024 * 1024;
    public const int AltTextMaxLength = 256;

    public static IEndpointRouteBuilder MapMediaEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup(AdminRoute)
            .RequireAuthorization(AdminPolicies.OwnerOnly)
            .RequireCsrf();

        admin.MapPost("", async (HttpRequest request, KemraDbContext db, IMediaStorageProvider storage, Microsoft.Extensions.Options.IOptions<MediaStorageOptions> opts, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) return Results.Problem(statusCode: 400, title: "multipart form required");
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null || file.Length == 0) return Results.Problem(statusCode: 400, title: "no file");

            var max = opts.Value.MaxUploadBytes > 0 ? opts.Value.MaxUploadBytes : DefaultMaxUploadBytes;
            if (file.Length > max) return Results.Problem(statusCode: 400, title: "file exceeds size limit");

            byte[] bytes;
            try { using var ms = new MemoryStream(); await file.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
            catch { return Results.Problem(statusCode: 400, title: "could not read file"); }
            if (bytes.LongLength > max) return Results.Problem(statusCode: 400, title: "file exceeds size limit");

            var v = MediaUploadValidator.Validate(bytes, max);
            if (!v.Ok || v.Info is null) return Results.Problem(statusCode: 400, title: v.Error ?? "invalid image");

            var key = MediaUploadValidator.SafeKey(v.Info.Extension);
            StoredMediaObject stored;
            try { stored = await storage.SaveAsync(key, bytes, v.Info.MimeType, ct); }
            catch { return Results.Problem(statusCode: 503, title: "media storage unavailable"); }

            var asset = new MediaAsset
            {
                StorageProvider = stored.StorageProvider,
                StorageKey = stored.StorageKey,
                Url = PublicUrl(stored.StorageKey),
                Kind = "Image",
                MimeType = v.Info.MimeType,
                Bytes = stored.Bytes,
                Width = v.Info.Width,
                Height = v.Info.Height,
                Checksum = stored.ChecksumSha256,
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.MediaAssets.Add(asset);
            try { await db.SaveChangesAsync(ct); }
            catch { try { await storage.DeleteAsync(stored.StorageKey, ct); } catch { } return Results.Problem(statusCode: 503, title: "media save unavailable"); }

            request.HttpContext.Response.Headers.CacheControl = "no-store";
            return Results.Created($"{AdminRoute}/{asset.Id}", Dto(asset, 0, 0, 0));
        });

        admin.MapGet("", async (KemraDbContext db, CancellationToken ct, string? search = null, int page = 1, int pageSize = 24) =>
        {
            var q = db.MediaAssets.AsNoTracking().Where(m => m.Kind == "Image");
            if (!string.IsNullOrWhiteSpace(search))
            {
                var t = search.Trim();
                q = q.Where(m => m.Url.Contains(t) || m.MimeType.Contains(t)
                    || (m.AltText != null && m.AltText.Contains(t)) || m.Checksum.Contains(t));
            }
            var total = await q.CountAsync(ct);
            var size = pageSize <= 0 ? 24 : Math.Min(pageSize, 100);
            var current = Math.Max(page, 1);
            var rows = await q.OrderByDescending(m => m.Id).Skip((current - 1) * size).Take(size)
                .Select(m => new
                {
                    m,
                    cnt = m.ProductImages.Count,
                    catCnt = db.Categories.Count(c => c.ImageMediaAssetId == m.Id),
                    colCnt = db.Collections.Count(c => c.ImageMediaAssetId == m.Id)
                }).ToListAsync(ct);
            return Results.Ok(new AdminMediaListDto(rows.Select(x => Dto(x.m, x.cnt, x.catCnt, x.colCnt)).ToList(), current, size, total, (int)Math.Ceiling(total / (double)size)));
        });

        admin.MapGet("/{id:int}", async (int id, KemraDbContext db, CancellationToken ct) =>
        {
            var m = await db.MediaAssets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null) return Results.NotFound();
            var cnt = await db.ProductImages.CountAsync(p => p.MediaAssetId == id, ct);
            var catCnt = await db.Categories.CountAsync(c => c.ImageMediaAssetId == id, ct);
            var colCnt = await db.Collections.CountAsync(c => c.ImageMediaAssetId == id, ct);
            return Results.Ok(Dto(m, cnt, catCnt, colCnt));
        });

        // Update metadata. Alt text max 256; unknown assets 404.
        admin.MapPut("/{id:int}", async (int id, AdminMediaUpdateRequest req, KemraDbContext db, CancellationToken ct) =>
        {
            var m = await db.MediaAssets.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null) return Results.NotFound();
            var alt = req?.AltText?.Trim();
            if (alt is { Length: > AltTextMaxLength })
                return Results.Problem(statusCode: 400, title: "alt text too long", detail: $"Alt text must be at most {AltTextMaxLength} characters.");
            m.AltText = string.IsNullOrEmpty(alt) ? null : alt;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return Results.Problem(statusCode: 503, title: "media update unavailable"); }
            var cnt = await db.ProductImages.CountAsync(p => p.MediaAssetId == id, ct);
            var catCnt = await db.Categories.CountAsync(c => c.ImageMediaAssetId == id, ct);
            var colCnt = await db.Collections.CountAsync(c => c.ImageMediaAssetId == id, ct);
            return Results.Ok(Dto(m, cnt, catCnt, colCnt));
        });

        // Safe delete: blocked when referenced by any product image, category or collection;
        // stored file removed only after DB row removal and only for this provider; never
        // deletes a file used elsewhere. Unreferenced assets are removed safely.
        admin.MapDelete("/{id:int}", async (int id, [Microsoft.AspNetCore.Mvc.FromServices] KemraDbContext db, [Microsoft.AspNetCore.Mvc.FromServices] IMediaStorageProvider storage, CancellationToken ct) =>
        {
            var m = await db.MediaAssets.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null) return Results.NotFound();

            var usedByProduct = await db.ProductImages.AnyAsync(p => p.MediaAssetId == id, ct);
            var usedByCategory = await db.Categories.AnyAsync(c => c.ImageMediaAssetId == id, ct);
            var usedByCollection = await db.Collections.AnyAsync(c => c.ImageMediaAssetId == id, ct);
            if (usedByProduct || usedByCategory || usedByCollection)
                return Results.Problem(statusCode: 409, title: "media still referenced",
                    detail: "This media asset is used by a product, category or collection and cannot be deleted.");

            var key = m.StorageKey; var provider = m.StorageProvider;
            db.MediaAssets.Remove(m);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return Results.Problem(statusCode: 409, title: "media still referenced"); }
            if (provider == storage.Name && !string.IsNullOrEmpty(key)) { try { await storage.DeleteAsync(key, ct); } catch { } }
            return Results.NoContent();
        });

        // Safe public retrieval; server-owned key; no traversal; secure content headers.
        endpoints.MapGet(PublicContentRoute, async (string key, KemraDbContext db, IMediaStorageProvider storage, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(key) || key.Length > 128
                || key.IndexOfAny(new[] { '/', '\\' }) >= 0 || key.Contains("..", StringComparison.Ordinal) || key.Contains(':', StringComparison.Ordinal))
                return Results.NotFound();
            var meta = await db.MediaAssets.AsNoTracking().FirstOrDefaultAsync(m => m.StorageKey == key, ct);
            if (meta is null) return Results.NotFound();
            var stream = await storage.OpenReadAsync(meta.StorageKey, ct);
            if (stream is null) return Results.NotFound();
            return Results.File(stream, meta.MimeType, enableRangeProcessing: true);
        });

        return endpoints;
    }

    public static string PublicUrl(string key) => $"/api/v1/media/content/{key}";

    private static AdminMediaDto Dto(MediaAsset m, int productImageCount, int categoryImageCount, int collectionImageCount) =>
        new(m.Id, m.Url, m.MimeType, m.Bytes, m.Width, m.Height, m.Kind, m.CreatedAt, productImageCount,
            m.AltText, m.StorageProvider, m.Checksum, categoryImageCount, collectionImageCount,
            productImageCount + categoryImageCount + collectionImageCount);
}
