using System.Net;
using Kemra.Api;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Phase 2E-2a admin banners API checks. Pure validator/DTO checks never touch a
/// database; the HTTP checks assert route registration, Owner policy, the CSRF
/// marker and anonymous 401s (rejected before any query, so the NoDatabase test
/// connection is never opened). Media-kind/poster/destination-existence rules are
/// database-backed and are asserted at handler-source level here (the established
/// pattern for DB-bound branches without a SQL selector); no SQL suite is run by
/// this selector. The public banners route (2E-2b) is asserted at wiring/DTO level
/// here; its SQL-backed visibility behaviour needs a disposable-database suite.
/// </summary>
public static class BannerEndpointChecks
{
    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        await checkAsync("Banner validator accepts a minimal valid banner and applies model defaults", () =>
        {
            var ok = BannerEndpoints.TryValidate(
                Request() with { Title = "  Sale  ", CtaLink = "/category/fragrances" },
                out var values, out var errors);
            return Task.FromResult(
                ok && errors.Count == 0 && values is not null
                && values.Title == "Sale"
                && values.CtaLink == "/category/fragrances"
                && values.MediaAssetId == 1
                && !values.IsVisible
                && values.ShowEyebrow && values.ShowTitle && values.ShowDescription && values.ShowButton
                && values.ContentAlignment == "left"
                && values.OverlayOpacity == 48
                && values.Eyebrow is null && values.AltText is null);
        });

        await checkAsync("Banner validator enforces the three destination rules", () =>
        {
            var categoryOnly = BannerEndpoints.TryValidate(Request() with { CategoryId = 5 }, out _, out _);
            var collectionOnly = BannerEndpoints.TryValidate(Request() with { CollectionId = 7 }, out _, out _);
            var linkOnly = BannerEndpoints.TryValidate(Request() with { CtaLink = "/sale" }, out _, out _);
            var neither = BannerEndpoints.TryValidate(Request(), out _, out _);
            var bothStructured = BannerEndpoints.TryValidate(
                Request() with { CategoryId = 5, CollectionId = 7 }, out _, out _);
            var linkPlusCategory = BannerEndpoints.TryValidate(
                Request() with { CtaLink = "/sale", CategoryId = 5 }, out _, out _);
            var linkPlusCollection = BannerEndpoints.TryValidate(
                Request() with { CtaLink = "/sale", CollectionId = 7 }, out _, out _);
            return Task.FromResult(
                categoryOnly && collectionOnly && linkOnly && neither
                && !bothStructured && !linkPlusCategory && !linkPlusCollection);
        });

        await checkAsync("Banner CtaLink accepts only safe internal paths", () =>
        {
            string[] safe = ["/", "/category/fragrances", "/products?sort=asc#top", "/sale-2026"];
            string[] unsafeLinks =
            [
                "https://evil.test/phish", "http://evil.test", "//evil.test/phish",
                "/\\evil.test", "\\evil", "javascript:alert(1)", "ftp://evil.test",
                "category/fragrances", "sale", "/a b", "/a://b", "/%2fevil.test",
                "/%5Cevil.test", "/path\n/evil"
            ];
            return Task.FromResult(
                safe.All(link => BannerEndpoints.IsSafeInternalLink(link))
                && unsafeLinks.All(link => !BannerEndpoints.IsSafeInternalLink(link)));
        });

        await checkAsync("Banner validator enforces text lengths at the model boundaries", () =>
        {
            var atMax = BannerEndpoints.TryValidate(Request() with
            {
                Eyebrow = new string('e', BannerEndpoints.EyebrowMaxLength),
                Title = new string('t', BannerEndpoints.TitleMaxLength),
                Subtitle = new string('s', BannerEndpoints.SubtitleMaxLength),
                CtaLabel = new string('c', BannerEndpoints.CtaLabelMaxLength),
                AltText = new string('a', BannerEndpoints.AltTextMaxLength)
            }, out _, out _);
            var overMax = BannerEndpoints.TryValidate(Request() with
            {
                Eyebrow = new string('e', BannerEndpoints.EyebrowMaxLength + 1),
                Title = new string('t', BannerEndpoints.TitleMaxLength + 1),
                Subtitle = new string('s', BannerEndpoints.SubtitleMaxLength + 1),
                CtaLabel = new string('c', BannerEndpoints.CtaLabelMaxLength + 1),
                AltText = new string('a', BannerEndpoints.AltTextMaxLength + 1)
            }, out _, out var errors);
            var linkAtMax = BannerEndpoints.TryValidate(
                Request() with { CtaLink = "/" + new string('x', BannerEndpoints.CtaLinkMaxLength - 1) },
                out _, out _);
            var linkOverMax = BannerEndpoints.TryValidate(
                Request() with { CtaLink = "/" + new string('x', BannerEndpoints.CtaLinkMaxLength) },
                out _, out _);
            return Task.FromResult(atMax && !overMax && errors.Count >= 5 && linkAtMax && !linkOverMax);
        });

        await checkAsync("Banner validator enforces alignment, overlay, schedule, position and media ids", () =>
        {
            var centered = BannerEndpoints.TryValidate(
                Request() with { ContentAlignment = " CENTER " }, out var centeredValues, out _);
            var badAlignment = BannerEndpoints.TryValidate(
                Request() with { ContentAlignment = "middle" }, out _, out _);
            var overlayBounds = BannerEndpoints.TryValidate(Request() with { OverlayOpacity = 0 }, out _, out _)
                && BannerEndpoints.TryValidate(Request() with { OverlayOpacity = 100 }, out _, out _);
            var overlayOutOfRange = BannerEndpoints.TryValidate(Request() with { OverlayOpacity = -1 }, out _, out _)
                || BannerEndpoints.TryValidate(Request() with { OverlayOpacity = 101 }, out _, out _);
            var starts = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var badSchedule = BannerEndpoints.TryValidate(
                Request() with { StartsAt = starts, EndsAt = starts.AddDays(-1) }, out _, out _);
            var okSchedule = BannerEndpoints.TryValidate(
                Request() with { StartsAt = starts, EndsAt = starts }, out _, out _);
            var badPosition = BannerEndpoints.TryValidate(Request() with { Position = -1 }, out _, out _);
            var missingMedia = BannerEndpoints.TryValidate(Request() with { MediaAssetId = null }, out _, out _)
                || BannerEndpoints.TryValidate(Request() with { MediaAssetId = 0 }, out _, out _);
            var posterEqualsPrimary = BannerEndpoints.TryValidate(
                Request() with { PosterMediaAssetId = 1 }, out _, out _);
            var posterNonPositive = BannerEndpoints.TryValidate(
                Request() with { PosterMediaAssetId = 0 }, out _, out _);
            return Task.FromResult(
                centered && centeredValues?.ContentAlignment == "center"
                && !badAlignment && overlayBounds && !overlayOutOfRange
                && !badSchedule && okSchedule && !badPosition
                && !missingMedia && !posterEqualsPrimary && !posterNonPositive);
        });

        await checkAsync("Banner DTO carries the quoted RowVersion ETag and no storage internals", () =>
        {
            var rowVersion = new byte[] { 1, 2, 3, 4 };
            var banner = new Banner
            {
                Id = 9,
                Title = "Sale",
                MediaAssetId = 3,
                MediaAsset = new MediaAsset
                {
                    Id = 3, StorageProvider = "local", StorageKey = "secret-key",
                    Url = "/api/v1/media/content/secret-key", Kind = "Video",
                    MimeType = "video/mp4", Bytes = 10, Checksum = "secret-checksum"
                },
                PosterMediaAssetId = 4,
                PosterMediaAsset = new MediaAsset
                {
                    Id = 4, StorageProvider = "local", StorageKey = "poster-key",
                    Url = "/api/v1/media/content/poster-key", Kind = "Image",
                    MimeType = "image/png", Bytes = 5, Checksum = "poster-checksum"
                },
                RowVersion = rowVersion
            };
            var dto = BannerEndpoints.ToDto(banner);
            var propertyNames = typeof(AdminBannerDto).GetProperties().Select(property => property.Name).ToArray();
            var noRowVersion = BannerEndpoints.ToDto(new Banner { Id = 10, MediaAssetId = 3 });
            return Task.FromResult(
                dto.ETag == AdminCatalogEndpoints.FormatProductTag(rowVersion)
                && dto.MediaKind == "Video"
                && dto.PosterUrl == "/api/v1/media/content/poster-key"
                && noRowVersion.ETag == string.Empty
                && propertyNames.All(name =>
                    name != "RowVersion" && name != "StorageKey"
                    && name != "StorageProvider" && name != "Checksum"));
        });

        await checkAsync("Banner handlers enforce DB-backed media/poster/destination rules without If-Match", async () =>
        {
            var source = await File.ReadAllTextAsync(BannerEndpointsSourcePath());
            return source.Contains("Media asset does not exist.", StringComparison.Ordinal)
                && source.Contains("Poster media asset must be an image.", StringComparison.Ordinal)
                && source.Contains("A poster can only be set when the primary media is a video.", StringComparison.Ordinal)
                && source.Contains("Category does not exist.", StringComparison.Ordinal)
                && source.Contains("Collection does not exist.", StringComparison.Ordinal)
                && !source.Contains("IfMatchResult", StringComparison.Ordinal)
                && !source.Contains("Request.Headers.IfMatch", StringComparison.Ordinal);
        });

        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("admin banner routes are GET/POST plus GET/PUT/DELETE with permission policy and CSRF marker", () =>
            {
                var routeEndpoints = GetRouteEndpoints(app);
                var list = routeEndpoints
                    .Where(endpoint => endpoint.RoutePattern.RawText == BannerEndpoints.AdminBannersRoute + "/").ToArray();
                var byId = routeEndpoints
                    .Where(endpoint => endpoint.RoutePattern.RawText == BannerEndpoints.BannerByIdRoute).ToArray();
                var listMethods = list
                    .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).ToArray();
                var byIdMethods = byId
                    .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).ToArray();
                return Task.FromResult(
                    list.Length == 2 && byId.Length == 3
                    && list.Concat(byId).All(endpoint =>
                        endpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy == ExpectedBannerPolicy(endpoint)
                        && endpoint.Metadata.GetMetadata<RequireCsrfMetadata>() is not null)
                    && listMethods.Count(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == 1
                    && listMethods.Count(method => string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase)) == 1
                    && byIdMethods.Count(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == 1
                    && byIdMethods.Count(method => string.Equals(method, "PUT", StringComparison.OrdinalIgnoreCase)) == 1
                    && byIdMethods.Count(method => string.Equals(method, "DELETE", StringComparison.OrdinalIgnoreCase)) == 1);
            });

            await checkAsync("public banners route is registered once without authorization metadata", () =>
            {
                var publicEndpoints = GetRouteEndpoints(app)
                    .Where(endpoint => string.Equals(endpoint.RoutePattern.RawText, BannerEndpoints.PublicBannersRoute, StringComparison.Ordinal))
                    .ToArray();
                var methods = publicEndpoints
                    .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).ToArray();
                return Task.FromResult(
                    publicEndpoints.Length == 1
                    && methods.Count(method => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) == 1
                    && publicEndpoints.All(endpoint => endpoint.Metadata.GetMetadata<IAuthorizeData>() is null));
            });

            await checkAsync("public banner DTO and query enforce visibility, inclusive window and safe fields", async () =>
            {
                var source = await File.ReadAllTextAsync(BannerEndpointsSourcePath());
                var banner = new Banner
                {
                    Id = 4, Title = "Public", MediaAssetId = 8, IsVisible = true,
                    MediaAsset = new MediaAsset
                    {
                        Id = 8, StorageProvider = "local", StorageKey = "secret-key",
                        Url = "/api/v1/media/content/secret-key", Kind = "Video",
                        MimeType = "video/mp4", Bytes = 10, Checksum = "secret-checksum"
                    },
                    PosterMediaAssetId = 9,
                    PosterMediaAsset = new MediaAsset
                    {
                        Id = 9, StorageProvider = "local", StorageKey = "poster-key",
                        Url = "/api/v1/media/content/poster-key", Kind = "Image",
                        MimeType = "image/png", Bytes = 5, Checksum = "poster-checksum"
                    },
                    RowVersion = new byte[] { 1, 2, 3 }
                };
                var dto = BannerEndpoints.ToPublicDto(banner);
                var propertyNames = typeof(PublicBannerDto).GetProperties().Select(property => property.Name).ToArray();
                return banner.IsVisible
                    && dto.MediaKind == "Video"
                    && dto.PosterUrl == "/api/v1/media/content/poster-key"
                    && propertyNames.All(name =>
                        name != "RowVersion" && name != "ETag" && name != "StorageKey"
                        && name != "StorageProvider" && name != "Checksum"
                        && name != "IsVisible" && name != "StartsAt" && name != "EndsAt"
                        && name != "CreatedAt" && name != "UpdatedAt")
                    && source.Contains("banner.IsVisible", StringComparison.Ordinal)
                    && source.Contains("banner.StartsAt <= now", StringComparison.Ordinal)
                    && source.Contains("now <= banner.EndsAt", StringComparison.Ordinal)
                    && source.Contains(".ThenBy(banner => banner.Id)", StringComparison.Ordinal)
                    && source.Contains("RequireRateLimiting(CatalogEndpoints.CatalogRateLimitPolicy)", StringComparison.Ordinal);
            });

            await checkAsync("anonymous admin banner requests are rejected with 401 without a database", async () =>
            {
                var list = await client.GetAsync(BannerEndpoints.AdminBannersRoute);
                var byId = await client.GetAsync(BannerEndpoints.AdminBannersRoute + "/1");
                using var post = new HttpRequestMessage(HttpMethod.Post, BannerEndpoints.AdminBannersRoute);
                var postStatus = (await client.SendAsync(post)).StatusCode;
                using var put = new HttpRequestMessage(HttpMethod.Put, BannerEndpoints.AdminBannersRoute + "/1");
                var putStatus = (await client.SendAsync(put)).StatusCode;
                using var delete = new HttpRequestMessage(HttpMethod.Delete, BannerEndpoints.AdminBannersRoute + "/1");
                var deleteStatus = (await client.SendAsync(delete)).StatusCode;
                return list.StatusCode == HttpStatusCode.Unauthorized
                    && byId.StatusCode == HttpStatusCode.Unauthorized
                    && postStatus == HttpStatusCode.Unauthorized
                    && putStatus == HttpStatusCode.Unauthorized
                    && deleteStatus == HttpStatusCode.Unauthorized;
            });
        }, null, null);
    }

    private static AdminBannerSaveRequest Request() => new(
        Eyebrow: null,
        Title: "Sale",
        Subtitle: null,
        CtaLabel: null,
        CtaLink: null,
        AltText: null,
        MediaAssetId: 1,
        PosterMediaAssetId: null,
        CategoryId: null,
        CollectionId: null,
        Position: 0,
        IsVisible: null,
        ShowEyebrow: null,
        ShowTitle: null,
        ShowDescription: null,
        ShowButton: null,
        ContentAlignment: null,
        OverlayOpacity: null,
        StartsAt: null,
        EndsAt: null);

    private static RouteEndpoint[] GetRouteEndpoints(WebApplication app) =>
        app.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToArray();

    private static string ExpectedBannerPolicy(RouteEndpoint endpoint)
    {
        var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
        return methods.Count > 0 && methods.All(method =>
                string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
                || string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
            ? AdminPermissions.BannersRead
            : AdminPermissions.BannersWrite;
    }

    private static string BannerEndpointsSourcePath() =>
        Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..",
            "Kemra.Api", "Endpoints", "BannerEndpoints.cs"));
}
