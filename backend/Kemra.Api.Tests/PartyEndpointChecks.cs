using System.Net;
using System.Net.Http.Json;
using Kemra.Api;
using Kemra.Api.Endpoints;
using Microsoft.AspNetCore.Builder;

namespace Kemra.Api.Tests;

/// <summary>
/// Batch 1 party endpoint checks that never touch a database: pure
/// validators/normalization, challenge hashing, audit masking, permission
/// catalog, and route wiring (anonymous requests are rejected 401 before any
/// handler runs). SQL-backed behaviour lives in the gated party-sql suite.
/// </summary>
public static class PartyEndpointChecks
{
    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        await checkAsync("Email normalization trims and case-folds while display value is preserved", () =>
        {
            var ok = CustomersEndpoints.TryValidateContactRequest(
                new CustomerContactRequest("Email", "Work", "  Person@Example.COM ", true), out var values, out _);
            return Task.FromResult(ok
                && values!.DisplayValue == "Person@Example.COM"
                && values.NormalizedValue == "person@example.com");
        });

        await checkAsync("Phone normalization strips separators, converts leading 00, and adds no country prefix", () =>
        {
            var intl = CustomersEndpoints.TryNormalizePhone("0020 100-234-5678", out var n1);
            var national = CustomersEndpoints.TryNormalizePhone("(0100) 234 5678", out var n2);
            var bad = CustomersEndpoints.TryNormalizePhone("12", out _);
            var letters = CustomersEndpoints.TryNormalizePhone("0100-CALL-ME", out _);
            return Task.FromResult(intl && n1 == "+201002345678"
                && national && n2 == "01002345678"
                && !bad && !letters);
        });

        await checkAsync("Customer creation requires at least one contact", () =>
        {
            var none = CustomersEndpoints.TryValidateCreateCustomer(
                new CreateCustomerRequest("Ahmed", []), out _, out var errors);
            var onePhone = CustomersEndpoints.TryValidateCreateCustomer(
                new CreateCustomerRequest("Ahmed", [new CustomerContactInputDto("Phone", null, "0100 234 5678", true)]),
                out var values, out _);
            return Task.FromResult(!none && errors.ContainsKey("contacts")
                && onePhone && values!.Contacts.Count == 1);
        });

        await checkAsync("Client-supplied verification state is rejected on contact DTOs", () =>
        {
            var withStatus = CustomersEndpoints.TryValidateContactRequest(
                new CustomerContactRequest("Email", null, "a@example.com", false, "Verified"), out _, out _);
            var withVerifiedAt = CustomersEndpoints.TryValidateContactRequest(
                new CustomerContactRequest("Email", null, "a@example.com", false, null, DateTimeOffset.UtcNow), out _, out _);
            var inCreate = CustomersEndpoints.TryValidateCreateCustomer(
                new CreateCustomerRequest("Ahmed", [new CustomerContactInputDto("Email", null, "a@example.com", true, "Verified")]),
                out _, out _);
            return Task.FromResult(!withStatus && !withVerifiedAt && !inCreate);
        });

        await checkAsync("Two primaries for one channel in a create payload are rejected", () =>
        {
            var ok = CustomersEndpoints.TryValidateCreateCustomer(
                new CreateCustomerRequest("Ahmed",
                [
                    new CustomerContactInputDto("Email", null, "a@example.com", true),
                    new CustomerContactInputDto("Email", null, "b@example.com", true),
                ]), out _, out _);
            return Task.FromResult(!ok);
        });

        await checkAsync("Reason is required and bounded for lifecycle/challenge operations", () =>
        {
            var missing = CustomersEndpoints.TryValidateReason("  ", out _, out _);
            var tooLong = CustomersEndpoints.TryValidateReason(new string('r', 501), out _, out _);
            var ok = CustomersEndpoints.TryValidateReason("customer requested", out var value, out _);
            return Task.FromResult(!missing && !tooLong && ok && value == "customer requested");
        });

        await checkAsync("Challenge codes are six digits and hashes are salt-dependent and deterministic", () =>
        {
            var allSixDigits = Enumerable.Range(0, 200).All(_ =>
                RegexIsSixDigits(CustomersEndpoints.GenerateChallengeCode()));
            var saltA = "00112233445566778899AABBCCDDEEFF";
            var saltB = "FFEEDDCCBBAA99887766554433221100";
            var hashA1 = CustomersEndpoints.ComputeChallengeHash(saltA, "123456");
            var hashA2 = CustomersEndpoints.ComputeChallengeHash(saltA, "123456");
            var hashB = CustomersEndpoints.ComputeChallengeHash(saltB, "123456");
            var wrongCode = CustomersEndpoints.ComputeChallengeHash(saltA, "123457");
            return Task.FromResult(allSixDigits && hashA1 == hashA2 && hashA1 != hashB && hashA1 != wrongCode
                && hashA1.Length == 64);
        });

        await checkAsync("Audit masking never reveals full email or phone", () =>
        {
            return Task.FromResult(
                PartyAudit.MaskEmail("person@example.com") == "p***@example.com"
                && PartyAudit.MaskPhone("+20 100 234 5678") == "***5678"
                && !PartyAudit.MaskEmail("person@example.com").Contains("person")
                && !PartyAudit.MaskPhone("01002345678").Contains("0100"));
        });

        await checkAsync("Supplier code normalization trims, uppercases, and validates format", () =>
        {
            var normalized = SuppliersEndpoints.NormalizeSupplierCode("  sup-01 ");
            var ok = SuppliersEndpoints.TryValidateSupplier(" sup-01 ", "Acme LLC", null, " tax-9 ", 30, null, out var values, out _);
            var badChars = SuppliersEndpoints.TryValidateSupplier("SUP 01", "Acme", null, null, null, null, out _, out _);
            var badTerms = SuppliersEndpoints.TryValidateSupplier("SUP01", "Acme", null, null, -1, null, out _, out _);
            return Task.FromResult(normalized == "SUP-01" && ok && values!.Code == "SUP-01" && values.TaxReference == "tax-9"
                && !badChars && !badTerms);
        });

        await checkAsync("Supplier contact requires a name and at least one channel", () =>
        {
            var noChannel = SuppliersEndpoints.TryValidateSupplierContact(
                new SupplierContactRequest("Primary", "Mona", null, null), out _, out _);
            var noName = SuppliersEndpoints.TryValidateSupplierContact(
                new SupplierContactRequest(null, " ", "m@acme.test", null), out _, out _);
            var ok = SuppliersEndpoints.TryValidateSupplierContact(
                new SupplierContactRequest("Finance", "Mona", "m@acme.test", null), out _, out _);
            return Task.FromResult(!noChannel && !noName && ok);
        });

        await checkAsync("Permission catalog contains the four Batch 1 party permissions", () =>
        {
            return Task.FromResult(
                AdminPermissions.All.Contains("customers.read")
                && AdminPermissions.All.Contains("customers.write")
                && AdminPermissions.All.Contains("suppliers.read")
                && AdminPermissions.All.Contains("suppliers.write")
                && AdminPermissions.All.Count == 16);
        });

        await checkAsync("F-05/F-06/F-07 contracts: no dangling challenge Location, duplicate-warning DTO fields, no raw supplier contact names in audit payloads", () =>
        {
            var apiRoot = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "Kemra.Api"));
            var customers = File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "CustomersEndpoints.cs"));
            var suppliers = File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "SuppliersEndpoints.cs"));
            var dtos = File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "PartyDtos.cs"));
            return Task.FromResult(
                !customers.Contains("challenges/{challenge.PublicId}", StringComparison.Ordinal)
                && customers.Contains("StatusCodes.Status201Created", StringComparison.Ordinal)
                && dtos.Contains("DuplicateWarnings", StringComparison.Ordinal)
                && !suppliers.Contains("new { contact.Kind, contact.Name", StringComparison.Ordinal));
        });

        await checkAsync("C-01/C-02/C-03 contracts: sole-default unset rejected, replacement miss is a controlled conflict, updated-audit built after final IsDefault", () =>
        {
            var apiRoot = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "Kemra.Api"));
            var customers = File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "CustomersEndpoints.cs"));
            var auditIndex = customers.IndexOf("\"customer_address.updated\"", StringComparison.Ordinal);
            var finalSaveIndex = customers.IndexOf("C-03: the updated-audit after-payload is built only now", StringComparison.Ordinal);
            return Task.FromResult(
                customers.Contains("must remain the default", StringComparison.Ordinal)
                && customers.Contains("replacement address is no longer available", StringComparison.Ordinal)
                && !customers.Contains("FirstAsync(a => a.Id == replacementId", StringComparison.Ordinal)
                && auditIndex >= 0 && finalSaveIndex >= 0 && auditIndex > finalSaveIndex);
        });

        await checkAsync("PH02 session response is additive (roles + permissions) and reset route is Owner-group only", () =>
        {
            var sessionProps = typeof(SessionResponse).GetProperties().Select(p => p.Name).ToArray();
            var routeSource = File.ReadAllText(Path.Combine(
                Path.GetFullPath(Path.Combine(
                    AppContext.BaseDirectory, "..", "..", "..", "..", "Kemra.Api")),
                "Endpoints", "AdminUsersEndpoints.cs"));
            return Task.FromResult(
                sessionProps.SequenceEqual(["Authenticated", "Roles", "Permissions"], StringComparer.Ordinal)
                && routeSource.Contains("reset-password", StringComparison.Ordinal)
                && routeSource.Contains("RequireAuthorization(AdminPolicies.OwnerOnly)", StringComparison.Ordinal));
        });

        await checkAsync("Challenge constants match the approved parameters", () =>
        {
            return Task.FromResult(
                CustomersEndpoints.ChallengeLifetime == TimeSpan.FromMinutes(10)
                && CustomersEndpoints.MaxFailedAttempts == 5
                && CustomersEndpoints.ResendCooldown == TimeSpan.FromSeconds(60)
                && CustomersEndpoints.MaxIssuancesPerDestinationPerHour == 5);
        });

        await withAppAsync("Development", async (_, client) =>
        {
            await checkAsync("Anonymous party admin routes are rejected before any handler runs", async () =>
            {
                using var list = await client.GetAsync("/api/v1/admin/customers");
                using var suppliers = await client.GetAsync("/api/v1/admin/suppliers");
                using var create = await client.PostAsJsonAsync("/api/v1/admin/customers", new { });
                return list.StatusCode == HttpStatusCode.Unauthorized
                    && suppliers.StatusCode == HttpStatusCode.Unauthorized
                    && create.StatusCode == HttpStatusCode.Unauthorized;
            });
        }, AdminCatalogEndpointChecks.ConfigureTestApp, null);
    }

    private static bool RegexIsSixDigits(string code) =>
        code.Length == 6 && code.All(char.IsDigit);
}
