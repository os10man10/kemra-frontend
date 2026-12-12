using System.Text.RegularExpressions;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Endpoints;

/// <summary>Single-store settings persisted in the existing StoreSettings table.</summary>
public static class StoreSettingsEndpoints
{
    public const string PublicRoute = "/api/v1/store-settings";
    public const string AdminRoute = "/api/v1/admin/store-settings";
    public const string AdminRelativeRoute = "/store-settings";

    private static readonly Regex SupportEmailPattern = new(
        @"^[^@\s]+@[^@\s]+\.[^@\s]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IEndpointRouteBuilder MapStoreSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(PublicRoute, async (KemraDbContext db, CancellationToken cancellationToken) =>
        {
            var store = await db.StoreSettings.AsNoTracking().FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
            return Results.Ok(ToPublicDto(store));
        })
        .WithName("GetPublicStoreSettings")
        .WithTags("StoreSettings")
        .Produces<PublicStoreSettingsDto>(StatusCodes.Status200OK)
        .AllowAnonymous();

        var admin = endpoints.MapAdminGroup(AdminRelativeRoute, AdminPermissions.StoreSettingsRead, AdminPermissions.StoreSettingsWrite);

        admin.MapGet("", async (KemraDbContext db, CancellationToken cancellationToken) =>
        {
            var store = await db.StoreSettings.AsNoTracking().FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
            return Results.Ok(ToAdminDto(store));
        })
        .WithName("GetAdminStoreSettings")
        .WithTags("AdminStoreSettings")
        .Produces<AdminStoreSettingsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapPut("", async (
            AdminStoreSettingsDto request,
            KemraDbContext db,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidate(request, out var values, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) { return ActorUnavailable(); }
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var validated = values!;
            var socials = validated.Socials ?? new StoreSettingsSocialsDto(null, null, null, null);

            // PUT is full replacement: omitted/empty optional footer and social
            // fields clear their stored values; email and threshold are always required.
            void ApplyValues(StoreSettings target)
            {
                target.SupportEmail = validated.SupportEmail ?? string.Empty;
                target.FooterDescription = string.IsNullOrWhiteSpace(validated.FooterDescription) ? null : validated.FooterDescription;
                target.LowStockThreshold = validated.LowStockThreshold;
                target.InstagramUrl = socials.Instagram;
                target.FacebookUrl = socials.Facebook;
                target.WhatsAppUrl = socials.Whatsapp;
                target.TikTokUrl = socials.Tiktok;
            }

            var store = await db.StoreSettings.FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
            if (store is null)
            {
                store = new StoreSettings
                {
                    Id = 1,
                    DefaultCurrencyCode = "EGP",
                };
                db.StoreSettings.Add(store);
            }

            ApplyValues(store);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsStoreSettingsCreateRaceViolation(exception))
            {
                // Another session committed the singleton row between our read and
                // save. Reload it and apply this request once as an update; every
                // other database failure still falls through to unavailable below.
                db.ChangeTracker.Clear();
                var existing = await db.StoreSettings.FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
                if (existing is null)
                {
                    return SaveUnavailable();
                }

                ApplyValues(existing);
                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                    PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "store_settings.updated", "StoreSettings", "1",
                        null, new { existing.DefaultCurrencyCode, existing.LowStockThreshold }, null, DateTimeOffset.UtcNow);
                    await db.SaveChangesAsync(cancellationToken);
                    await tx.CommitAsync(cancellationToken);
                }
                catch (DbUpdateException)
                {
                    return SaveUnavailable();
                }

                return Results.Ok(ToAdminDto(existing));
            }
            catch (DbUpdateException)
            {
                return SaveUnavailable();
            }

            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "store_settings.updated", "StoreSettings", "1",
                null, new { store.DefaultCurrencyCode, store.LowStockThreshold }, null, DateTimeOffset.UtcNow);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                return SaveUnavailable();
            }

            return Results.Ok(ToAdminDto(store));
        })
        .WithName("UpdateAdminStoreSettings")
        .WithTags("AdminStoreSettings")
        .Produces<AdminStoreSettingsDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    public static bool TryValidate(
        AdminStoreSettingsDto? request,
        out AdminStoreSettingsDto? values,
        out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        if (request is null)
        {
            errors["request"] = ["A store settings payload is required."];
            return false;
        }

        var supportEmail = request.SupportEmail ?? string.Empty;
        if (supportEmail.Length == 0)
        {
            errors["supportEmail"] = ["Customer support email is required."];
        }
        else if (supportEmail.Length > 256)
        {
            errors["supportEmail"] = ["Support email must be at most 256 characters."];
        }
        else if (!IsValidSupportEmail(supportEmail))
        {
            errors["supportEmail"] = ["Enter a valid support email without spaces, ?, &, #, /, or \\."];
        }

        var footerDescription = request.FooterDescription?.Trim();
        if (footerDescription?.Length > 220)
        {
            errors["footerDescription"] = ["Footer description must be at most 220 characters."];
        }

        if (request.LowStockThreshold is < 1 or > 999)
        {
            errors["lowStockThreshold"] = ["Low stock alert must be a whole number between 1 and 999."];
        }

        var socials = request.Socials ?? new StoreSettingsSocialsDto(null, null, null, null);
        var socialChecks = new (string Field, string? Value)[]
        {
            ("socials.instagram", socials.Instagram),
            ("socials.facebook", socials.Facebook),
            ("socials.whatsapp", socials.Whatsapp),
            ("socials.tiktok", socials.Tiktok),
        };
        foreach (var (field, value) in socialChecks)
        {
            if (!TryValidateOptionalWebUrl(value, out _))
            {
                errors[field] = ["Enter a valid http or https link, or leave it empty."];
            }
        }

        if (errors.Count > 0) return false;

        values = new AdminStoreSettingsDto(
            supportEmail,
            footerDescription ?? string.Empty,
            request.LowStockThreshold,
            new StoreSettingsSocialsDto(
                NormalizeOptionalWebUrl(socials.Instagram),
                NormalizeOptionalWebUrl(socials.Facebook),
                NormalizeOptionalWebUrl(socials.Whatsapp),
                NormalizeOptionalWebUrl(socials.Tiktok)));
        return true;
    }

    public static bool IsValidSupportEmail(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (value.IndexOfAny(['?', '&', '#', '/', '\\']) >= 0) return false;
        if (Regex.IsMatch(value, @"\s")) return false;
        return value.Length <= 256 && SupportEmailPattern.IsMatch(value);
    }

    public static bool IsValidOptionalWebUrl(string? value) => TryValidateOptionalWebUrl(value, out _);

    private static bool TryValidateOptionalWebUrl(string? value, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        var trimmed = value.Trim();
        if (trimmed.Length > 2048) return false;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        normalized = trimmed;
        return true;
    }

    private static string? NormalizeOptionalWebUrl(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static PublicStoreSettingsDto ToPublicDto(StoreSettings? store) => new(
        store?.SupportEmail ?? string.Empty,
        store?.FooterDescription ?? string.Empty,
        new StoreSettingsSocialsDto(
            SafeOptionalWebUrl(store?.InstagramUrl),
            SafeOptionalWebUrl(store?.FacebookUrl),
            SafeOptionalWebUrl(store?.WhatsAppUrl),
            SafeOptionalWebUrl(store?.TikTokUrl)));

    private static AdminStoreSettingsDto ToAdminDto(StoreSettings? store) => new(
        store?.SupportEmail ?? string.Empty,
        store?.FooterDescription ?? string.Empty,
        store?.LowStockThreshold ?? 4,
        new StoreSettingsSocialsDto(
            SafeOptionalWebUrl(store?.InstagramUrl),
            SafeOptionalWebUrl(store?.FacebookUrl),
            SafeOptionalWebUrl(store?.WhatsAppUrl),
            SafeOptionalWebUrl(store?.TikTokUrl)));

    private static string? SafeOptionalWebUrl(string? value) =>
        TryValidateOptionalWebUrl(value, out var normalized) ? normalized : null;

    private static IResult SaveUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Store settings could not be saved.",
            detail: "The store settings store is unavailable.");

    private static IResult ActorUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Acting administrator could not be verified.",
            detail: "The operation was not saved.");

    /// <summary>True only for a primary-key violation on the singleton StoreSettings row.</summary>
    public static bool IsStoreSettingsCreateRaceViolation(int sqlErrorNumber, string? sqlMessage) =>
        sqlErrorNumber is 2601 or 2627
        && sqlMessage?.Contains("PK_StoreSettings", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>True only when a unique violation names the StoreSettings primary key.</summary>
    public static bool IsStoreSettingsCreateRaceViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && IsStoreSettingsCreateRaceViolation(sql.Number, sql.Message))
            {
                return true;
            }
        }

        return false;
    }
}

public sealed record StoreSettingsSocialsDto(
    string? Instagram,
    string? Facebook,
    string? Whatsapp,
    string? Tiktok);

public sealed record PublicStoreSettingsDto(
    string SupportEmail,
    string FooterDescription,
    StoreSettingsSocialsDto Socials);

public sealed record AdminStoreSettingsDto(
    string? SupportEmail,
    string? FooterDescription,
    int LowStockThreshold,
    StoreSettingsSocialsDto? Socials);
