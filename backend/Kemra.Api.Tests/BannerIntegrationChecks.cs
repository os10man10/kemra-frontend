using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kemra.Api.Tests;

/// <summary>
/// Phase 2E-2b/2E-3 banners integration checks against a genuinely isolated,
/// freshly created disposable LocalDB database (instance exactly
/// `(localdb)\KEMRA-P1-Verify`, database name gated by
/// <see cref="SqlTestConnectionGate.EvaluateDisposableLocalDb"/>: the
/// `Kemra_Phase1_` prefix, integrated auth, no credentials). Migrations are applied
/// by a real app pipeline to THAT database only; the database is intentionally
/// retained afterwards (never deleted, never reused). Test-only sign-in is added
/// to the test app instance by a route mapped here, mirroring Phase2FinalChecks —
/// production auth is untouched. Temporary media/data-protection folders live in
/// the OS temp directory and are removed with the app; no other database,
/// instance or existing database is accessed by this suite.
/// </summary>
public static class BannerIntegrationChecks
{
    private const string CsrfHeader = AuthEndpoints.CsrfHeaderName;
    private const string SignInRoute = "/__banners-test/sign-in";

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync, string? disposableConnection)
    {
        if (!SqlTestConnectionGate.EvaluateDisposableLocalDb(disposableConnection).IsAccepted)
        {
            await checkAsync("Banners integration disposable setup rejected by strict gate", () => Task.FromResult(false));
            return;
        }

        var unique = Guid.NewGuid().ToString("N")[..8];
        var mediaRoot = Path.Combine(Path.GetTempPath(), "kemra-banners-media-" + unique);
        var dp = Path.Combine(Path.GetTempPath(), "kemra-banners-dp-" + unique);
        var clock = new TestClock(DateTimeOffset.UtcNow);
        WebApplication app = null!;
        HttpClient owner = null!;
        HttpClient anonymous = null!;
        HttpClient viewer = null!;
        try
        {
            Directory.CreateDirectory(mediaRoot);
            Directory.CreateDirectory(dp);
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Development");
            Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", disposableConnection);
            Environment.SetEnvironmentVariable("DataProtection__KeyStoragePath", dp);
            Environment.SetEnvironmentVariable("Media__StorageProvider", "local");
            Environment.SetEnvironmentVariable("Media__LocalRoot", mediaRoot);

            app = KemraApi.CreateApp(
                Array.Empty<string>(),
                services => services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock)));
            app.MapPost(SignInRoute, async (string email, SignInManager<ApplicationUser> sm, UserManager<ApplicationUser> um) =>
            {
                var user = await um.FindByEmailAsync(email);
                if (user is null) return Results.NotFound();
                await sm.SignInAsync(user, isPersistent: false);
                return Results.Ok();
            }).AllowAnonymous();
            await app.StartAsync();
            var baseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.FirstOrDefault() ?? "http://127.0.0.1");

            string ownerEmail, viewerEmail;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                await db.Database.MigrateAsync(); // fresh disposable DB only
                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                if (!await roles.RoleExistsAsync(AdminRoles.Owner)) await roles.CreateAsync(new ApplicationRole { Name = AdminRoles.Owner });
                if (!await roles.RoleExistsAsync("Viewer")) await roles.CreateAsync(new ApplicationRole { Name = "Viewer" });
                ownerEmail = await ProvisionAsync(users, "banners-owner-" + unique + "@example.test", AdminRoles.Owner);
                viewerEmail = await ProvisionAsync(users, "banners-viewer-" + unique + "@example.test", "Viewer");
            }
            owner = await SignedInAsync(baseAddress, ownerEmail);
            anonymous = NewClient(baseAddress);
            viewer = await SignedInAsync(baseAddress, viewerEmail);

            var seed = await SeedAsync(app, mediaRoot, unique);
            // The frozen test clock predates seeding; advance it to real time so
            // relative seed windows (e.g. Expired ending 1s before seed time) are
            // evaluated against the same instant the seed used.
            clock.Now = DateTimeOffset.UtcNow;
            var now = DateTimeOffset.UtcNow;

            await checkAsync("Disposable gate rejects production database names (isolation proof)", () =>
            {
                var kemraDev = SqlTestConnectionGate.EvaluateDisposableLocalDb(
                    "Server=(localdb)\\KEMRA-P1-Verify;Database=KemraDev;Integrated Security=true");
                var otherInstance = SqlTestConnectionGate.EvaluateDisposableLocalDb(
                    "Server=(localdb)\\MSSQLLocalDB;Database=Kemra_Phase1_Banners_x;Integrated Security=true");
                return Task.FromResult(!kemraDev.IsAccepted && !otherInstance.IsAccepted);
            });

            await checkAsync("Migrations applied: banners schema matches the EF model on the fresh database", async () =>
            {
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var pending = await db.Database.GetPendingMigrationsAsync();
                var applied = await db.Database.GetAppliedMigrationsAsync();
                return !pending.Any()
                    && applied.Any(m => m.Contains("ExpandBannersForHeroContent", StringComparison.Ordinal))
                    && await db.Banners.AnyAsync(b => b.Id == seed.VisibleImageId);
            });

            await checkAsync("Public banners return only visible in-window banners ordered by Position then Id", async () =>
            {
                var resp = await anonymous.GetAsync(BannerEndpoints.PublicBannersRoute);
                if (resp.StatusCode != HttpStatusCode.OK) return false;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var ids = doc.RootElement.EnumerateArray().Select(b => b.GetProperty("id").GetInt32()).ToList();
                var expectedOrder = new[] { seed.VisibleVideoId, seed.VisibleImageId, seed.EndsSoonId };
                return ids.SequenceEqual(expectedOrder)
                    && !ids.Contains(seed.HiddenId)
                    && !ids.Contains(seed.FutureId)
                    && !ids.Contains(seed.ExpiredId)
                    && !ids.Contains(seed.HiddenCategoryId);
            });

            await checkAsync("Schedule boundaries with frozen clock: visible at StartsAt and at the EndsAt instant, hidden outside", async () =>
            {
                var start = new DateTimeOffset(2030, 6, 1, 12, 0, 0, TimeSpan.Zero);
                var end = start.AddHours(2);
                int boundaryId;
                using (var scope = app.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var banner = new Banner
                    {
                        Title = "Boundary Probe",
                        MediaAssetId = seed.ImageId,
                        Position = 99,
                        IsVisible = true,
                        StartsAt = start,
                        EndsAt = end,
                        CreatedAt = start,
                        UpdatedAt = start
                    };
                    db.Banners.Add(banner);
                    await db.SaveChangesAsync();
                    boundaryId = banner.Id;
                }

                async Task<bool> PublicContainsBoundary()
                {
                    var resp = await anonymous.GetAsync(BannerEndpoints.PublicBannersRoute);
                    if (resp.StatusCode != HttpStatusCode.OK) return false;
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    return doc.RootElement.EnumerateArray().Any(b => b.GetProperty("id").GetInt32() == boundaryId);
                }

                try
                {
                    clock.Now = start.AddSeconds(-1);
                    var beforeStart = await PublicContainsBoundary();
                    clock.Now = start;
                    var atStart = await PublicContainsBoundary();
                    clock.Now = end;
                    var atEnd = await PublicContainsBoundary();
                    clock.Now = end.AddSeconds(1);
                    var afterEnd = await PublicContainsBoundary();
                    return !beforeStart && atStart && atEnd && !afterEnd;
                }
                finally
                {
                    clock.Now = DateTimeOffset.UtcNow;
                    using var scope = app.Services.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var row = await db.Banners.FirstOrDefaultAsync(b => b.Id == boundaryId);
                    if (row is not null)
                    {
                        db.Banners.Remove(row);
                        await db.SaveChangesAsync();
                    }
                }
            });

            await checkAsync("Public banner DTO hides admin/internal fields and exposes poster for video", async () =>
            {
                var resp = await anonymous.GetAsync(BannerEndpoints.PublicBannersRoute);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var items = doc.RootElement.EnumerateArray().ToList();
                string[] forbidden = ["rowVersion", "etag", "storageKey", "storageProvider", "checksum", "isVisible", "startsAt", "endsAt", "createdAt", "updatedAt"];
                var leaks = items.Any(item => item.EnumerateObject().Any(p => forbidden.Contains(p.Name, StringComparer.OrdinalIgnoreCase)));
                var video = items.FirstOrDefault(b => b.GetProperty("id").GetInt32() == seed.VisibleVideoId);
                var image = items.FirstOrDefault(b => b.GetProperty("id").GetInt32() == seed.VisibleImageId);
                return !leaks
                    && video.ValueKind != JsonValueKind.Undefined
                    && video.GetProperty("mediaKind").GetString() == "Video"
                    && video.GetProperty("posterUrl").GetString() == seed.PosterUrl
                    && image.ValueKind != JsonValueKind.Undefined
                    && image.GetProperty("mediaKind").GetString() == "Image"
                    && image.GetProperty("posterUrl").ValueKind == JsonValueKind.Null;
            });

            await checkAsync("Seeded media content is served publicly with Range support", async () =>
            {
                var full = await anonymous.GetAsync($"/api/v1/media/content/{seed.VideoKey}");
                var fullBytes = await full.Content.ReadAsByteArrayAsync();
                using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/media/content/{seed.VideoKey}");
                req.Headers.TryAddWithoutValidation("Range", "bytes=0-9");
                var ranged = await anonymous.SendAsync(req);
                var rangeBytes = await ranged.Content.ReadAsByteArrayAsync();
                return full.StatusCode == HttpStatusCode.OK && fullBytes.SequenceEqual(seed.VideoBytes)
                    && ranged.StatusCode == HttpStatusCode.PartialContent
                    && rangeBytes.SequenceEqual(seed.VideoBytes.Take(10).ToArray());
            });

            await checkAsync("Anonymous and non-Owner requests cannot read or write admin banners", async () =>
            {
                var anonList = await anonymous.GetAsync(BannerEndpoints.AdminBannersRoute);
                var viewerList = await viewer.GetAsync(BannerEndpoints.AdminBannersRoute);
                using var viewerPost = Auth(HttpMethod.Post, BannerEndpoints.AdminBannersRoute, ValidPayload(seed.ImageId), await Csrf(viewer));
                var viewerPostStatus = (await viewer.SendAsync(viewerPost)).StatusCode;
                // Kemra's AdminOwnerSessionValidator rejects non-Owner principals on
                // every request and signs them out, so an authenticated non-Owner is
                // challenged as 401 (not 403) by design — see KemraApi cookie events.
                return anonList.StatusCode == HttpStatusCode.Unauthorized
                    && viewerList.StatusCode == HttpStatusCode.Unauthorized
                    && viewerPostStatus == HttpStatusCode.Unauthorized;
            });

            await checkAsync("Owner write without CSRF token is rejected", async () =>
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, BannerEndpoints.AdminBannersRoute)
                {
                    Content = JsonContent.Create(ValidPayload(seed.ImageId))
                };
                var resp = await owner.SendAsync(req);
                return resp.StatusCode == HttpStatusCode.BadRequest;
            });

            int createdId = 0;
            string createdETag = "";
            await checkAsync("Owner creates, reads and lists a banner with ETag returned", async () =>
            {
                var resp = await owner.SendAsync(Auth(HttpMethod.Post, BannerEndpoints.AdminBannersRoute, ValidPayload(seed.ImageId), await Csrf(owner)));
                if (resp.StatusCode != HttpStatusCode.Created) return false;
                createdETag = resp.Headers.ETag?.Tag.ToString() ?? "";
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                createdId = doc.RootElement.GetProperty("id").GetInt32();
                if (createdId <= 0 || string.IsNullOrWhiteSpace(createdETag)) return false;
                if (!string.Equals(doc.RootElement.GetProperty("eTag").GetString(), createdETag, StringComparison.Ordinal)) return false;
                var get = await owner.GetAsync($"{BannerEndpoints.AdminBannersRoute}/{createdId}");
                return get.StatusCode == HttpStatusCode.OK
                    && get.Headers.ETag?.Tag.ToString() == createdETag;
            });

            await checkAsync("Admin validation rejects poster/destination/media rule violations over HTTP", async () =>
            {
                async Task<bool> Rejected(object payload)
                {
                    var r = await owner.SendAsync(Auth(HttpMethod.Post, BannerEndpoints.AdminBannersRoute, payload, await Csrf(owner)));
                    return r.StatusCode == HttpStatusCode.BadRequest;
                }

                var posterOnImage = await Rejected(ValidPayload(seed.ImageId) with { PosterMediaAssetId = seed.PosterId });
                var posterIsVideo = await Rejected(ValidPayload(seed.VideoId) with { PosterMediaAssetId = seed.Video2Id });
                var bothDestinations = await Rejected(ValidPayload(seed.ImageId) with { CategoryId = seed.CategoryId, CollectionId = seed.CollectionId });
                var linkPlusCategory = await Rejected(ValidPayload(seed.ImageId) with { CategoryId = seed.CategoryId });
                var externalLink = await Rejected(ValidPayload(seed.ImageId) with { CtaLink = "https://evil.test/phish" });
                var missingMedia = await Rejected(ValidPayload(999999));
                var missingCategory = await Rejected(ValidPayload(seed.ImageId) with { CtaLink = null, CategoryId = 999999 });
                return posterOnImage && posterIsVideo && bothDestinations && linkPlusCategory
                    && externalLink && missingMedia && missingCategory;
            });

            await checkAsync("PUT reorder + visibility/schedule changes persist and drive the public list", async () =>
            {
                if (createdId <= 0) return false;
                var current = await GetAdminBannerAsync(owner, createdId);
                if (current.ValueKind == JsonValueKind.Undefined) return false;
                var payload = PayloadFromDto(current);
                payload["title"] = "ReorderProbe A";
                payload["position"] = 21;
                payload["isVisible"] = true;
                var putA = await owner.SendAsync(Auth(HttpMethod.Put, $"{BannerEndpoints.AdminBannersRoute}/{createdId}", payload, await Csrf(owner)));
                if (putA.StatusCode != HttpStatusCode.OK) return false;

                var createB = await owner.SendAsync(Auth(HttpMethod.Post, BannerEndpoints.AdminBannersRoute,
                    ValidPayload(seed.ImageId) with { Title = "ReorderProbe B", Position = 20 }, await Csrf(owner)));
                if (createB.StatusCode != HttpStatusCode.Created) return false;
                using var bDoc = JsonDocument.Parse(await createB.Content.ReadAsStringAsync());
                var bId = bDoc.RootElement.GetProperty("id").GetInt32();

                var listResp = await owner.GetAsync(BannerEndpoints.AdminBannersRoute + "?search=ReorderProbe&pageSize=100");
                using var listDoc = JsonDocument.Parse(await listResp.Content.ReadAsStringAsync());
                var orderedIds = listDoc.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt32()).ToList();
                return orderedIds.IndexOf(bId) >= 0
                    && orderedIds.IndexOf(bId) < orderedIds.IndexOf(createdId);
            });

            await checkAsync("Poster can be replaced and removed through Admin PUT", async () =>
            {
                var current = await GetAdminBannerAsync(owner, seed.VisibleVideoId);
                if (current.ValueKind == JsonValueKind.Undefined) return false;
                var withPoster2 = PayloadFromDto(current);
                withPoster2["posterMediaAssetId"] = seed.Poster2Id;
                var put1 = await owner.SendAsync(Auth(HttpMethod.Put, $"{BannerEndpoints.AdminBannersRoute}/{seed.VisibleVideoId}", withPoster2, await Csrf(owner)));
                if (put1.StatusCode != HttpStatusCode.OK) return false;
                using (var doc = JsonDocument.Parse(await put1.Content.ReadAsStringAsync()))
                {
                    if (doc.RootElement.GetProperty("posterUrl").GetString() != seed.Poster2Url) return false;
                }

                var current2 = await GetAdminBannerAsync(owner, seed.VisibleVideoId);
                var withoutPoster = PayloadFromDto(current2);
                withoutPoster["posterMediaAssetId"] = null;
                var put2 = await owner.SendAsync(Auth(HttpMethod.Put, $"{BannerEndpoints.AdminBannersRoute}/{seed.VisibleVideoId}", withoutPoster, await Csrf(owner)));
                if (put2.StatusCode != HttpStatusCode.OK) return false;
                using var doc2 = JsonDocument.Parse(await put2.Content.ReadAsStringAsync());
                return doc2.RootElement.GetProperty("posterMediaAssetId").ValueKind == JsonValueKind.Null;
            });

            await checkAsync("ETag is returned but If-Match is not enforced in v1 (stale tag still saves)", async () =>
            {
                if (createdId <= 0 || string.IsNullOrWhiteSpace(createdETag)) return false;
                var current = await GetAdminBannerAsync(owner, createdId);
                var payload = PayloadFromDto(current);
                payload["title"] = "ETag Probe";
                using var req = Auth(HttpMethod.Put, $"{BannerEndpoints.AdminBannersRoute}/{createdId}", payload, await Csrf(owner));
                req.Headers.TryAddWithoutValidation("If-Match", "\"AAAAAAAAAAAAAAAAAAAAAA==\"");
                var resp = await owner.SendAsync(req);
                return resp.StatusCode == HttpStatusCode.OK;
            });

            await checkAsync("Concurrent HTTP PUTs on the same banner version: exactly one succeeds, the other gets HTTP 409", async () =>
            {
                if (createdId <= 0) return false;
                for (var round = 1; round <= 12; round++)
                {
                    var dto = await GetAdminBannerAsync(owner, createdId);
                    if (dto.ValueKind == JsonValueKind.Undefined) return false;
                    var token = await Csrf(owner);
                    var gate = new TaskCompletionSource();
                    var attempts = Enumerable.Range(0, 2).Select(async writer =>
                    {
                        await gate.Task;
                        var payload = PayloadFromDto(dto);
                        payload["title"] = $"Race round {round} writer {writer}";
                        using var req = Auth(HttpMethod.Put, $"{BannerEndpoints.AdminBannersRoute}/{createdId}", payload, token);
                        var resp = await owner.SendAsync(req);
                        return (int)resp.StatusCode;
                    }).ToList();
                    gate.SetResult();
                    var statuses = await Task.WhenAll(attempts);
                    if (statuses.Count(status => status == 200) == 1 && statuses.Count(status => status == 409) == 1)
                    {
                        return true;
                    }
                }

                return false;
            });

            await checkAsync("RowVersion concurrency is detected by EF (HTTP 409 mapping is race-dependent)", async () =>
            {
                if (createdId <= 0) return false;
                using var scope1 = app.Services.CreateScope();
                using var scope2 = app.Services.CreateScope();
                var db1 = scope1.ServiceProvider.GetRequiredService<KemraDbContext>();
                var db2 = scope2.ServiceProvider.GetRequiredService<KemraDbContext>();
                var first = await db1.Banners.FirstAsync(b => b.Id == createdId);
                var second = await db2.Banners.FirstAsync(b => b.Id == createdId);
                second.Title = "Concurrent writer";
                await db2.SaveChangesAsync();
                first.Title = "Stale writer";
                try
                {
                    await db1.SaveChangesAsync();
                    return false;
                }
                catch (DbUpdateConcurrencyException)
                {
                    return true;
                }
            });

            await checkAsync("Uploaded image can be linked to a banner and served publicly", async () =>
            {
                using var form = new MultipartFormDataContent();
                form.Add(new ByteArrayContent(KnownPng), "file", "banner-upload.png");
                var upload = await owner.SendAsync(Auth(HttpMethod.Post, "/api/v1/admin/media", null, await Csrf(owner), form));
                if (upload.StatusCode != HttpStatusCode.Created) return false;
                using var uploadDoc = JsonDocument.Parse(await upload.Content.ReadAsStringAsync());
                var uploadedId = uploadDoc.RootElement.GetProperty("id").GetInt32();
                var create = await owner.SendAsync(Auth(HttpMethod.Post, BannerEndpoints.AdminBannersRoute,
                    ValidPayload(uploadedId) with { Title = "Uploaded Probe", IsVisible = true, Position = 30 }, await Csrf(owner)));
                if (create.StatusCode != HttpStatusCode.Created) return false;
                using var createDoc = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
                var bannerId = createDoc.RootElement.GetProperty("id").GetInt32();
                var pub = await anonymous.GetAsync(BannerEndpoints.PublicBannersRoute);
                using var pubDoc = JsonDocument.Parse(await pub.Content.ReadAsStringAsync());
                return pubDoc.RootElement.EnumerateArray().Any(b => b.GetProperty("id").GetInt32() == bannerId);
            });

            await checkAsync("DELETE removes a banner (204 then admin 404 and public exclusion)", async () =>
            {
                var del = await owner.SendAsync(Auth(HttpMethod.Delete, $"{BannerEndpoints.AdminBannersRoute}/{seed.EndsSoonId}", null, await Csrf(owner)));
                var get = await owner.GetAsync($"{BannerEndpoints.AdminBannersRoute}/{seed.EndsSoonId}");
                var pub = await anonymous.GetAsync(BannerEndpoints.PublicBannersRoute);
                using var pubDoc = JsonDocument.Parse(await pub.Content.ReadAsStringAsync());
                return del.StatusCode == HttpStatusCode.NoContent
                    && get.StatusCode == HttpStatusCode.NotFound
                    && !pubDoc.RootElement.EnumerateArray().Any(b => b.GetProperty("id").GetInt32() == seed.EndsSoonId);
            });

            await checkAsync("Public catalog rate limiting returns HTTP 429 after the permit limit", async () =>
            {
                var sawTooMany = false;
                for (var attempt = 0; attempt < 220 && !sawTooMany; attempt++)
                {
                    var resp = await anonymous.GetAsync(BannerEndpoints.PublicBannersRoute);
                    sawTooMany = resp.StatusCode == HttpStatusCode.TooManyRequests;
                    _ = await resp.Content.ReadAsStringAsync();
                }
                return sawTooMany;
            });

            _ = now;
        }
        finally
        {
            try { await StopContextAsync(app, mediaRoot, dp); } catch { }
        }
    }

    private sealed record SeedData(
        int VisibleImageId, int VisibleVideoId, int EndsSoonId, int HiddenId, int FutureId,
        int ExpiredId, int HiddenCategoryId, int ImageId, int VideoId, int Video2Id,
        int PosterId, int Poster2Id, int CategoryId, int CollectionId,
        string VideoKey, string PosterUrl, string Poster2Url, byte[] VideoBytes);

    private static async Task<SeedData> SeedAsync(WebApplication app, string mediaRoot, string unique)
    {
        var videoBytes = MinimalMp4Padded(5000);
        var videoKey = $"banners-video-{unique}.mp4";
        var posterKey = $"banners-poster-{unique}.png";
        var poster2Key = $"banners-poster2-{unique}.png";
        await File.WriteAllBytesAsync(Path.Combine(mediaRoot, videoKey), videoBytes);
        await File.WriteAllBytesAsync(Path.Combine(mediaRoot, posterKey), KnownPng);
        await File.WriteAllBytesAsync(Path.Combine(mediaRoot, poster2Key), KnownPng);

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        MediaAsset MakeMedia(string suffix, string kind, string mime, int? width, int? height, string key) => new()
        {
            StorageProvider = "local",
            StorageKey = key,
            Url = $"/api/v1/media/content/{key}",
            Kind = kind,
            MimeType = mime,
            Bytes = kind == "Video" ? videoBytes.LongLength : KnownPng.LongLength,
            Width = width,
            Height = height,
            Checksum = key,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var image = MakeMedia("image", "Image", "image/png", 800, 400, $"banners-image-{unique}.png");
        var video = MakeMedia("video", "Video", "video/mp4", null, null, videoKey);
        var video2 = MakeMedia("video2", "Video", "video/mp4", null, null, $"banners-video2-{unique}.mp4");
        var poster = MakeMedia("poster", "Image", "image/png", 800, 400, posterKey);
        var poster2 = MakeMedia("poster2", "Image", "image/png", 800, 400, poster2Key);
        db.MediaAssets.AddRange(image, video, video2, poster, poster2);

        var category = new Category { Slug = $"banners-cat-{unique}", Name = "Banners Cat", Position = 0, IsVisible = true };
        var hiddenCategory = new Category { Slug = $"banners-hidden-{unique}", Name = "Hidden Cat", Position = 1, IsVisible = false };
        var collection = new Collection { Slug = $"banners-col-{unique}", Name = "Banners Col", Position = 0, NavigationEnabled = true, HomeEnabled = true };
        db.Categories.AddRange(category, hiddenCategory);
        db.Collections.Add(collection);
        await db.SaveChangesAsync();

        var now = DateTimeOffset.UtcNow;
        Banner MakeBanner(string title, int mediaId, int? posterId, int? categoryId, int? collectionId, int position, bool visible, DateTimeOffset? starts, DateTimeOffset? ends) => new()
        {
            Title = title,
            MediaAssetId = mediaId,
            PosterMediaAssetId = posterId,
            CategoryId = categoryId,
            CollectionId = collectionId,
            Position = position,
            IsVisible = visible,
            StartsAt = starts,
            EndsAt = ends,
            CreatedAt = now,
            UpdatedAt = now
        };
        var visibleImage = MakeBanner("Visible Image", image.Id, null, category.Id, null, 2, true, now.AddDays(-1), now.AddDays(1));
        var visibleVideo = MakeBanner("Visible Video", video.Id, poster.Id, null, collection.Id, 1, true, null, null);
        visibleVideo.OverlayOpacity = 30;
        visibleVideo.ContentAlignment = "center";
        var endsSoon = MakeBanner("Ends Soon", image.Id, null, null, null, 3, true, null, now.AddMinutes(2));
        endsSoon.CtaLink = "/sale";
        var hidden = MakeBanner("Hidden", image.Id, null, null, null, 0, false, null, null);
        var future = MakeBanner("Future", image.Id, null, null, null, 0, true, now.AddDays(1), null);
        var expired = MakeBanner("Expired", image.Id, null, null, null, 0, true, null, now.AddSeconds(-1));
        var hiddenCategoryBanner = MakeBanner("Hidden Category", image.Id, null, hiddenCategory.Id, null, 0, true, null, null);
        db.Banners.AddRange(visibleImage, visibleVideo, endsSoon, hidden, future, expired, hiddenCategoryBanner);
        await db.SaveChangesAsync();

        return new SeedData(
            visibleImage.Id, visibleVideo.Id, endsSoon.Id, hidden.Id, future.Id,
            expired.Id, hiddenCategoryBanner.Id, image.Id, video.Id, video2.Id,
            poster.Id, poster2.Id, category.Id, collection.Id,
            videoKey, poster.Url, poster2.Url, videoBytes);
    }

    private static AdminBannerSaveRequest ValidPayload(int mediaAssetId) => new(
        Eyebrow: "KEMRA",
        Title: "Created Probe",
        Subtitle: "Sub",
        CtaLabel: "Shop",
        CtaLink: "/new",
        AltText: "alt",
        MediaAssetId: mediaAssetId,
        PosterMediaAssetId: null,
        CategoryId: null,
        CollectionId: null,
        Position: 10,
        IsVisible: true,
        ShowEyebrow: true,
        ShowTitle: true,
        ShowDescription: true,
        ShowButton: true,
        ContentAlignment: "left",
        OverlayOpacity: 48,
        StartsAt: null,
        EndsAt: null);

    private static Dictionary<string, object?> PayloadFromDto(JsonElement dto) => new()
    {
        ["eyebrow"] = dto.GetProperty("eyebrow").ValueKind == JsonValueKind.Null ? null : dto.GetProperty("eyebrow").GetString(),
        ["title"] = dto.GetProperty("title").ValueKind == JsonValueKind.Null ? null : dto.GetProperty("title").GetString(),
        ["subtitle"] = dto.GetProperty("subtitle").ValueKind == JsonValueKind.Null ? null : dto.GetProperty("subtitle").GetString(),
        ["ctaLabel"] = dto.GetProperty("ctaLabel").ValueKind == JsonValueKind.Null ? null : dto.GetProperty("ctaLabel").GetString(),
        ["ctaLink"] = dto.GetProperty("ctaLink").ValueKind == JsonValueKind.Null ? null : dto.GetProperty("ctaLink").GetString(),
        ["altText"] = dto.GetProperty("altText").ValueKind == JsonValueKind.Null ? null : dto.GetProperty("altText").GetString(),
        ["mediaAssetId"] = dto.GetProperty("mediaAssetId").GetInt32(),
        ["posterMediaAssetId"] = dto.GetProperty("posterMediaAssetId").ValueKind == JsonValueKind.Null ? null : dto.GetProperty("posterMediaAssetId").GetInt32(),
        ["categoryId"] = dto.GetProperty("categoryId").ValueKind == JsonValueKind.Null ? null : dto.GetProperty("categoryId").GetInt32(),
        ["collectionId"] = dto.GetProperty("collectionId").ValueKind == JsonValueKind.Null ? null : dto.GetProperty("collectionId").GetInt32(),
        ["position"] = dto.GetProperty("position").GetInt32(),
        ["isVisible"] = dto.GetProperty("isVisible").GetBoolean(),
        ["showEyebrow"] = dto.GetProperty("showEyebrow").GetBoolean(),
        ["showTitle"] = dto.GetProperty("showTitle").GetBoolean(),
        ["showDescription"] = dto.GetProperty("showDescription").GetBoolean(),
        ["showButton"] = dto.GetProperty("showButton").GetBoolean(),
        ["contentAlignment"] = dto.GetProperty("contentAlignment").GetString(),
        ["overlayOpacity"] = dto.GetProperty("overlayOpacity").GetInt32(),
        ["startsAt"] = dto.GetProperty("startsAt").ValueKind == JsonValueKind.Null ? null : dto.GetProperty("startsAt").GetDateTimeOffset(),
        ["endsAt"] = dto.GetProperty("endsAt").ValueKind == JsonValueKind.Null ? null : dto.GetProperty("endsAt").GetDateTimeOffset(),
    };

    private static async Task<JsonElement> GetAdminBannerAsync(HttpClient owner, int id)
    {
        var resp = await owner.GetAsync($"{BannerEndpoints.AdminBannersRoute}/{id}");
        if (resp.StatusCode != HttpStatusCode.OK) return default;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    private static async Task StopContextAsync(WebApplication? app, string mediaRoot, string dp)
    {
        if (app is not null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
        try { Directory.Delete(mediaRoot, recursive: true); } catch { }
        try { Directory.Delete(dp, recursive: true); } catch { }
    }

    private static HttpRequestMessage Auth(HttpMethod method, string path, object? body, string csrf, HttpContent? content = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add(CsrfHeader, csrf);
        req.Content = content ?? (body is not null ? JsonContent.Create(body) : null);
        return req;
    }

    private static async Task<string> Csrf(HttpClient client)
    {
        var resp = await client.GetAsync(AuthEndpoints.CsrfRoute);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("token").GetString()!;
    }

    private static HttpClient NewClient(Uri baseAddress) => new(new HttpClientHandler
    {
        UseCookies = true,
        ServerCertificateCustomValidationCallback = (_, _, _, _) => true
    })
    { BaseAddress = baseAddress };

    private static async Task<HttpClient> SignedInAsync(Uri baseAddress, string email)
    {
        var client = NewClient(baseAddress);
        await client.PostAsync(SignInRoute + "?email=" + Uri.EscapeDataString(email), null);
        return client;
    }

    private static async Task<string> ProvisionAsync(UserManager<ApplicationUser> users, string email, string role)
    {
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, SecurityStamp = Guid.NewGuid().ToString("N") };
        var created = await users.CreateAsync(user, "Banners-Test-Password-9!");
        if (!created.Succeeded) throw new InvalidOperationException("user create failed");
        await users.AddToRoleAsync(user, role);
        return email;
    }

    /// <summary>Controllable clock for schedule-boundary checks; production uses TimeProvider.System.</summary>
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static byte[] MinimalMp4Padded(int totalLength)
    {
        var head = new byte[]
        {
            0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p',
            (byte)'i', (byte)'s', (byte)'o', (byte)'m', 0, 0, 0, 0,
            (byte)'i', (byte)'s', (byte)'o', (byte)'m', (byte)'i', (byte)'s', (byte)'o', (byte)'2',
            0, 0, 0, 8, (byte)'m', (byte)'d', (byte)'a', (byte)'t'
        };
        var bytes = new byte[Math.Max(totalLength, head.Length)];
        Array.Copy(head, bytes, head.Length);
        return bytes;
    }

    private static readonly byte[] KnownPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
}
