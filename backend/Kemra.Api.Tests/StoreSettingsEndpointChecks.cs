using Kemra.Api.Endpoints;

namespace Kemra.Api.Tests;

/// <summary>No-database contract checks for persisted single-store settings.</summary>
public static class StoreSettingsEndpointChecks
{
    private static readonly StoreSettingsSocialsDto EmptySocials = new(null, null, null, null);

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("StoreSettings accepts valid support, http/https socials, footer and low-stock bounds", () =>
        {
            var valid = Request();
            var ok = StoreSettingsEndpoints.TryValidate(valid, out var values, out var errors);
            return Task.FromResult(
                ok
                && errors.Count == 0
                && values?.SupportEmail == "support@kemra.com"
                && values.Socials?.Instagram == "https://example.test/kemra"
                && values.Socials.Facebook == "http://example.test/kemra");
        });

        await checkAsync("StoreSettings rejects invalid support email characters, spaces and malformed addresses", () =>
        {
            string[] invalid =
            [
                "support kemra.com", "support@kemra.com ", " support@kemra.com", "support?@kemra.com",
                "support&@kemra.com", "support#@kemra.com", "support/@kemra.com", "support\\@kemra.com",
                "support@kemra.com?x", "support@kemra.com&x", "support@kemra.com#x", "support@kemra.com/x",
                "support@kemra.com\\x", "support@kemra.com\n", "support", "support@", "@kemra.com", "a@b"
            ];
            return Task.FromResult(invalid.All(value =>
                !StoreSettingsEndpoints.TryValidate(Request() with { SupportEmail = value }, out _, out _)));
        });

        await checkAsync("StoreSettings rejects invalid/oversize social URLs; empty socials are hidden", () =>
        {
            string[] invalid = ["javascript:alert(1)", "file:///tmp/x", "ftp://example.test", "data:text/html,x", "//example.test", "example.test", "http://", "https://example.test/" + new string('x', 2048)];
            var invalidRejected = invalid.All(value =>
                !StoreSettingsEndpoints.TryValidate(
                    Request() with { Socials = EmptySocials with { Instagram = value } },
                    out _, out _));
            var emptyAccepted = StoreSettingsEndpoints.TryValidate(
                Request() with { Socials = EmptySocials with { Instagram = "" } }, out var values, out _);
            return Task.FromResult(invalidRejected && emptyAccepted && values?.Socials?.Instagram is null);
        });

        await checkAsync("StoreSettings enforces footer + low-stock + required-field validation", () =>
        {
            var tooLongFooter = Request() with { FooterDescription = new string('x', 221) };
            var low = Request() with { LowStockThreshold = 0 };
            var high = Request() with { LowStockThreshold = 1000 };
            var missing = Request() with { SupportEmail = "" };
            return Task.FromResult(
                !StoreSettingsEndpoints.TryValidate(tooLongFooter, out _, out _)
                && !StoreSettingsEndpoints.TryValidate(low, out _, out _)
                && !StoreSettingsEndpoints.TryValidate(high, out _, out _)
                && !StoreSettingsEndpoints.TryValidate(missing, out _, out _));
        });

        await checkAsync("StoreSettings accepts exact backend boundaries for email, footer, socials and threshold", () =>
        {
            var email256 = new string('a', 248) + "@bbbb.cc";
            var email257 = new string('a', 249) + "@bbbb.cc";
            var socialPrefix = "https://example.test/";
            var social2048 = socialPrefix + new string('x', 2048 - socialPrefix.Length);
            var social2049 = socialPrefix + new string('x', 2049 - socialPrefix.Length);

            return Task.FromResult(
                email256.Length == 256
                && social2048.Length == 2048
                && StoreSettingsEndpoints.TryValidate(Request() with { SupportEmail = email256 }, out _, out _)
                && !StoreSettingsEndpoints.TryValidate(Request() with { SupportEmail = email257 }, out _, out _)
                && StoreSettingsEndpoints.TryValidate(Request() with { FooterDescription = new string('x', 220) }, out _, out _)
                && StoreSettingsEndpoints.TryValidate(Request() with { Socials = EmptySocials with { Instagram = social2048 } }, out _, out _)
                && !StoreSettingsEndpoints.TryValidate(Request() with { Socials = EmptySocials with { Instagram = social2049 } }, out _, out _)
                && StoreSettingsEndpoints.TryValidate(Request() with { LowStockThreshold = 1 }, out _, out _)
                && StoreSettingsEndpoints.TryValidate(Request() with { LowStockThreshold = 999 }, out _, out _));
        });

        await checkAsync("StoreSettings optional-field omission and whitespace clear only optional values", () =>
        {
            var whitespaceFooterAccepted = StoreSettingsEndpoints.TryValidate(
                Request() with { FooterDescription = "   " }, out var footerValues, out _);
            var whitespaceSocialAccepted = StoreSettingsEndpoints.TryValidate(
                Request() with { Socials = EmptySocials with { Instagram = "   " } }, out var socialValues, out _);
            var nullSocialsAccepted = StoreSettingsEndpoints.TryValidate(
                Request() with { Socials = null }, out var nullSocialValues, out _);

            return Task.FromResult(
                whitespaceFooterAccepted
                && footerValues?.FooterDescription == string.Empty
                && whitespaceSocialAccepted
                && socialValues?.Socials?.Instagram is null
                && nullSocialsAccepted
                && nullSocialValues?.Socials is not null
                && nullSocialValues.Socials.Instagram is null
                && nullSocialValues.Socials.Facebook is null
                && nullSocialValues.Socials.Whatsapp is null
                && nullSocialValues.Socials.Tiktok is null
                && !StoreSettingsEndpoints.TryValidate(Request() with { SupportEmail = null }, out _, out _)
                && !StoreSettingsEndpoints.TryValidate(Request() with { SupportEmail = "   " }, out _, out _)
                && !StoreSettingsEndpoints.TryValidate(Request() with { LowStockThreshold = 0 }, out _, out _));
        });

        await checkAsync("StoreSettings create-race classifier matches only the singleton primary key and reloads once", () =>
        {
            const string primaryKeyMessage =
                "Violation of PRIMARY KEY constraint 'PK_StoreSettings'. Cannot insert duplicate key in object 'dbo.StoreSettings'.";
            var source = File.ReadAllText(Path.Combine(ApiRoot(), "Endpoints", "StoreSettingsEndpoints.cs")).Replace("\r\n", "\n");
            var raceIndex = source.IndexOf("when (IsStoreSettingsCreateRaceViolation(exception))", StringComparison.Ordinal);
            var genericIndex = source.IndexOf("catch (DbUpdateException)\n            {", raceIndex >= 0 ? raceIndex : 0, StringComparison.Ordinal);

            return Task.FromResult(
                StoreSettingsEndpoints.IsStoreSettingsCreateRaceViolation(2627, primaryKeyMessage)
                && StoreSettingsEndpoints.IsStoreSettingsCreateRaceViolation(2601, primaryKeyMessage)
                && !StoreSettingsEndpoints.IsStoreSettingsCreateRaceViolation(
                    2627,
                    "Cannot insert duplicate key row in object 'dbo.Products' with unique index 'IX_Products_SeoHandle'.")
                && !StoreSettingsEndpoints.IsStoreSettingsCreateRaceViolation(547, primaryKeyMessage)
                && !StoreSettingsEndpoints.IsStoreSettingsCreateRaceViolation(2627, null)
                && raceIndex >= 0
                && genericIndex > raceIndex
                && source.Contains("db.ChangeTracker.Clear()", StringComparison.Ordinal)
                && source.Split("await db.SaveChangesAsync(cancellationToken);", StringSplitOptions.None).Length - 1 == 2);
        });

        await checkAsync("StoreSettings uses existing StoreSettings, preserves DefaultCurrencyCode, no RowVersion, no new schema", () =>
        {
            var source = File.ReadAllText(Path.Combine(ApiRoot(), "Endpoints", "StoreSettingsEndpoints.cs"));
            return Task.FromResult(
                source.Contains("db.StoreSettings", StringComparison.Ordinal)
                && source.Contains("DefaultCurrencyCode = \"EGP\"", StringComparison.Ordinal)
                && !source.Contains("store.DefaultCurrencyCode =", StringComparison.Ordinal)
                && !source.Contains("RowVersion", StringComparison.Ordinal)
                && source.Contains("Id = 1", StringComparison.Ordinal));
        });
    }

    private static AdminStoreSettingsDto Request() => new(
        "support@kemra.com",
        "Kemra footer",
        4,
        EmptySocials with { Instagram = "https://example.test/kemra", Facebook = "http://example.test/kemra" });

    private static string ApiRoot() => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Kemra.Api"));
}
