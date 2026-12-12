using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Real SQL Server coverage for Batch 1 party master data: shared contacts,
/// primary-contact rules, four-eyes challenge verification with attempt
/// exhaustion, verified-email conflict, supplier Code normalization, disable
/// gating, audit masking, and snapshot immutability. Uses only the shared
/// SQL gate and the documented disposable test database; every fixture is
/// test-owned and removed by exact id. Nothing runs without
/// KEMRA_ADMIN_CATALOG_TEST_CONNECTION. NOT executed by default.
/// </summary>
public static class PartySqlEndpointChecks
{
    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Action<IServiceCollection>?, Task> withAppAsync)
    {
        var connection = Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting);
        var gate = SqlTestConnectionGate.EvaluatePartySql(connection, SqlTestConnectionGate.PartySqlSuiteName);
        if (!gate.IsAccepted)
        {
            Console.WriteLine($"SKIP  Batch 1 party SQL Server checks: {gate.Reason}.");
            return;
        }

        var appArgs = new[] { $"--ConnectionStrings:Kemra={gate.ConnectionString}" };
        var marker = Guid.NewGuid().ToString("N")[..8];
        var issuedCodes = new List<string>();
        var customerIds = new List<int>();
        var supplierIds = new List<int>();
        var userIds = new List<int>();
        var orderIds = new List<int>();

        await withAppAsync("Development", async (app, client) =>
        {
            int admin1Id;
            int admin2Id;
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var u1 = new ApplicationUser { UserName = $"party-admin1-{marker}@example.test", Email = $"party-admin1-{marker}@example.test", EmailConfirmed = true };
                var u2 = new ApplicationUser { UserName = $"party-admin2-{marker}@example.test", Email = $"party-admin2-{marker}@example.test", EmailConfirmed = true };
                db.Users.AddRange(u1, u2);
                await db.SaveChangesAsync();
                admin1Id = u1.Id;
                admin2Id = u2.Id;
                userIds.AddRange([u1.Id, u2.Id]);
            }

            using var admin1 = CreateAdminClient(client, admin1Id);
            using var admin2 = CreateAdminClient(client, admin2Id);
            var token1 = await GetCsrfTokenAsync(admin1);
            var token2 = await GetCsrfTokenAsync(admin2);

            async Task CleanupAsync()
            {
                await using var scope = app.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var challenges = await db.ContactChallenges
                    .Where(c => customerIds.Contains(c.CustomerId)).ToListAsync();
                db.ContactChallenges.RemoveRange(challenges);
                var audits = await db.AuditLogs
                    .Where(a => userIds.Contains(a.AdminUserId ?? 0)).ToListAsync();
                db.AuditLogs.RemoveRange(audits);
                var snapshots = await db.OrderCustomerSnapshots
                    .Where(s => orderIds.Contains(s.OrderId)).ToListAsync();
                db.OrderCustomerSnapshots.RemoveRange(snapshots);
                var orders = await db.Orders.Where(o => orderIds.Contains(o.Id)).ToListAsync();
                db.Orders.RemoveRange(orders);
                var contacts = await db.CustomerContacts.Where(k => customerIds.Contains(k.CustomerId)).ToListAsync();
                db.CustomerContacts.RemoveRange(contacts);
                var addresses = await db.CustomerAddresses.Where(a => customerIds.Contains(a.CustomerId)).ToListAsync();
                db.CustomerAddresses.RemoveRange(addresses);
                var customers = await db.Customers.Where(c => customerIds.Contains(c.Id)).ToListAsync();
                db.Customers.RemoveRange(customers);
                var sContacts = await db.SupplierContacts.Where(k => supplierIds.Contains(k.SupplierId)).ToListAsync();
                db.SupplierContacts.RemoveRange(sContacts);
                var sAddresses = await db.SupplierAddresses.Where(a => supplierIds.Contains(a.SupplierId)).ToListAsync();
                db.SupplierAddresses.RemoveRange(sAddresses);
                var suppliers = await db.Suppliers.Where(s => supplierIds.Contains(s.Id)).ToListAsync();
                db.Suppliers.RemoveRange(suppliers);
                await db.SaveChangesAsync();
                var audits2 = await db.AuditLogs
                    .Where(a => userIds.Contains(a.AdminUserId ?? 0)).ToListAsync();
                db.AuditLogs.RemoveRange(audits2);
                var users = await db.Users.Where(u => userIds.Contains(u.Id)).ToListAsync();
                db.Users.RemoveRange(users);
                await db.SaveChangesAsync();
            }

            try
            {
                int customerA = 0, customerB = 0, customerC = 0;
                string customerAEmail = $"shared-{marker}@example.test";
                string sharedPhone = "0100 234 5678";

                await checkAsync("SQL party: create customer with contacts; shared unverified email/phone allowed on second customer", async () =>
                {
                    var a = await SendJsonAsync(admin1, token1, HttpMethod.Post, "/api/v1/admin/customers", new
                    {
                        displayName = $"Party A {marker}",
                        contacts = new object[]
                        {
                            new { channel = "Email", label = (string?)null, displayValue = customerAEmail, isPrimary = true },
                            new { channel = "Phone", label = (string?)null, displayValue = sharedPhone, isPrimary = true },
                        },
                    });
                    var b = await SendJsonAsync(admin1, token1, HttpMethod.Post, "/api/v1/admin/customers", new
                    {
                        displayName = $"Party B {marker}",
                        contacts = new object[]
                        {
                            new { channel = "Email", label = (string?)null, displayValue = customerAEmail.ToUpperInvariant(), isPrimary = true },
                            new { channel = "Phone", label = (string?)null, displayValue = sharedPhone, isPrimary = true },
                        },
                    });
                    if (a.Status != HttpStatusCode.Created || b.Status != HttpStatusCode.Created) return false;
                    var aJson = a.Json;
                    var bJson = b.Json;
                    if (aJson is null || bJson is null) return false;
                    customerA = aJson.Value.GetProperty("id").GetInt32();
                    customerB = bJson.Value.GetProperty("id").GetInt32();
                    customerIds.AddRange([customerA, customerB]);
                    return customerA > 0 && customerB > 0;
                });

                await checkAsync("SQL party: supplier Code is normalized and unique", async () =>
                {
                    var created = await SendJsonAsync(admin1, token1, HttpMethod.Post, "/api/v1/admin/suppliers", new
                    {
                        code = $" sup-{marker} ", legalName = $"Supplier {marker}", displayName = (string?)null,
                        taxReference = (string?)null, paymentTermsDays = (int?)null, paymentTermsText = (string?)null,
                    });
                    if (created.Status != HttpStatusCode.Created) return false;
                    var id = created.Json!.Value.GetProperty("id").GetInt32();
                    supplierIds.Add(id);
                    var code = created.Json.Value.GetProperty("code").GetString();
                    var dupe = await SendJsonAsync(admin1, token1, HttpMethod.Post, "/api/v1/admin/suppliers", new
                    {
                        code = $"SUP-{marker}".ToUpperInvariant(), legalName = "Duplicate", displayName = (string?)null,
                        taxReference = (string?)null, paymentTermsDays = (int?)null, paymentTermsText = (string?)null,
                    });
                    return code == $"SUP-{marker}".ToUpperInvariant() && dupe.Status == HttpStatusCode.Conflict;
                });

                await checkAsync("SQL party: four-eyes challenge verifies contact; same-admin and replay are rejected", async () =>
                {
                    var detail = await GetCustomerDetailAsync(admin1, token1, customerA);
                    var contactId = detail.Contacts.Single(k => k.Channel == "Email").Id;
                    var issued = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerA}/contacts/{contactId}/challenges", new { reason = "verify at onboarding" });
                    if (issued.Status != HttpStatusCode.Created) return false;
                    var challengeId = issued.Json!.Value.GetProperty("challengeId").GetGuid();
                    var code = issued.Json.Value.GetProperty("code").GetString()!;
                    issuedCodes.Add(code);
                    var sameAdmin = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerA}/contacts/{contactId}/challenges/complete",
                        new { challengeId, code });
                    var wrongCode = await SendJsonAsync(admin2, token2, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerA}/contacts/{contactId}/challenges/complete",
                        new { challengeId, code = WrongCode(code) });
                    var good = await SendJsonAsync(admin2, token2, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerA}/contacts/{contactId}/challenges/complete",
                        new { challengeId, code });
                    var replay = await SendJsonAsync(admin2, token2, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerA}/contacts/{contactId}/challenges/complete",
                        new { challengeId, code });
                    var after = await GetCustomerDetailAsync(admin1, token1, customerA);
                    var verified = after.Contacts.Single(k => k.Id == contactId).VerificationStatus == "Verified";
                    await using var replayScope = app.Services.CreateAsyncScope();
                    var replayDb = replayScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var replayAudits = await replayDb.AuditLogs.AsNoTracking()
                        .Where(a => a.EntityType == "ContactChallenge" && a.EntityId == challengeId.ToString()
                            && a.Action == "challenge.attempt_failed")
                        .ToListAsync();
                    var replayAudited = replayAudits.Any(a =>
                        (a.AfterJson ?? string.Empty).Contains("consumed", StringComparison.Ordinal));
                    return replayAudited
                        && sameAdmin.Status == HttpStatusCode.BadRequest
                        && wrongCode.Status == HttpStatusCode.BadRequest
                        && good.Status == HttpStatusCode.OK
                        && replay.Status == HttpStatusCode.BadRequest
                        && verified;
                });

                await checkAsync("SQL party: fifth failed attempt invalidates the challenge", async () =>
                {
                    var detail = await GetCustomerDetailAsync(admin1, token1, customerB);
                    var contactId = detail.Contacts.Single(k => k.Channel == "Email").Id;
                    var issued = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerB}/contacts/{contactId}/challenges", new { reason = "verify B" });
                    if (issued.Status != HttpStatusCode.Created) return false;
                    var challengeId = issued.Json!.Value.GetProperty("challengeId").GetGuid();
                    var code = issued.Json.Value.GetProperty("code").GetString()!;
                    issuedCodes.Add(code);
                    var statuses = new List<HttpStatusCode>();
                    for (var i = 0; i < 5; i++)
                    {
                        var attempt = await SendJsonAsync(admin2, token2, HttpMethod.Post,
                            $"/api/v1/admin/customers/{customerB}/contacts/{contactId}/challenges/complete",
                            new { challengeId, code = WrongCode(code) });
                        statuses.Add(attempt.Status);
                    }
                    var sixth = await SendJsonAsync(admin2, token2, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerB}/contacts/{contactId}/challenges/complete",
                        new { challengeId, code });
                    return statuses.All(s => s == HttpStatusCode.BadRequest) && sixth.Status == HttpStatusCode.BadRequest;
                });

                await checkAsync("SQL party: verified-email conflict blocks second verification (generic failure)", async () =>
                {
                    var createdC = await SendJsonAsync(admin1, token1, HttpMethod.Post, "/api/v1/admin/customers", new
                    {
                        displayName = $"Party C {marker}",
                        contacts = new object[]
                        {
                            new { channel = "Email", label = (string?)null, displayValue = customerAEmail, isPrimary = true },
                        },
                    });
                    if (createdC.Status != HttpStatusCode.Created || createdC.Json is null) return false;
                    customerC = createdC.Json.Value.GetProperty("id").GetInt32();
                    customerIds.Add(customerC);
                    var detail = await GetCustomerDetailAsync(admin1, token1, customerC);
                    var contactId = detail.Contacts.Single().Id;
                    var issued = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerC}/contacts/{contactId}/challenges", new { reason = "verify C" });
                    if (issued.Status != HttpStatusCode.Created) return false;
                    var challengeId = issued.Json!.Value.GetProperty("challengeId").GetGuid();
                    var code = issued.Json.Value.GetProperty("code").GetString()!;
                    issuedCodes.Add(code);
                    var complete = await SendJsonAsync(admin2, token2, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerC}/contacts/{contactId}/challenges/complete",
                        new { challengeId, code });
                    var after = await GetCustomerDetailAsync(admin1, token1, customerC);
                    await using var conflictScope = app.Services.CreateAsyncScope();
                    var conflictDb = conflictScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var conflictChallenge = await conflictDb.ContactChallenges.AsNoTracking()
                        .SingleAsync(c => c.PublicId == challengeId);
                    return complete.Status == HttpStatusCode.BadRequest
                        && after.Contacts.Single().VerificationStatus == "Unverified"
                        && conflictChallenge.Attempts == 0
                        && conflictChallenge.ConsumedAt is null;
                });

                await checkAsync("SQL party F-01: code issued for destination A cannot verify destination B after contact update", async () =>
                {
                    var createdD = await SendJsonAsync(admin1, token1, HttpMethod.Post, "/api/v1/admin/customers", new
                    {
                        displayName = $"Party D {marker}",
                        contacts = new object[]
                        {
                            new { channel = "Email", label = (string?)null, displayValue = $"d-{marker}@example.test", isPrimary = true },
                            new { channel = "Phone", label = (string?)null, displayValue = "0101 111 2222", isPrimary = true },
                        },
                    });
                    if (createdD.Status != HttpStatusCode.Created || createdD.Json is null) return false;
                    var customerD = createdD.Json.Value.GetProperty("id").GetInt32();
                    customerIds.Add(customerD);
                    var detailD = await GetCustomerDetailAsync(admin1, token1, customerD);
                    var emailContact = detailD.Contacts.Single(k => k.Channel == "Email");
                    var issued = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerD}/contacts/{emailContact.Id}/challenges", new { reason = "verify D email" });
                    if (issued.Status != HttpStatusCode.Created || issued.Json is null) return false;
                    if (issued.Location is not null && issued.Location.Contains("challenges/", StringComparison.Ordinal)) return false;
                    var challengeId = issued.Json.Value.GetProperty("challengeId").GetGuid();
                    var code = issued.Json.Value.GetProperty("code").GetString()!;
                    issuedCodes.Add(code);
                    var updated = await SendJsonAsync(admin1, token1, HttpMethod.Put,
                        $"/api/v1/admin/customers/{customerD}/contacts/{emailContact.Id}",
                        new { channel = "Email", label = (string?)null, displayValue = $"d-new-{marker}@example.test", isPrimary = true },
                        emailContact.ETag);
                    if (updated.Status != HttpStatusCode.OK) return false;
                    var complete = await SendJsonAsync(admin2, token2, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerD}/contacts/{emailContact.Id}/challenges/complete",
                        new { challengeId, code });
                    var after = await GetCustomerDetailAsync(admin1, token1, customerD);
                    var changed = after.Contacts.Single(k => k.Channel == "Email");
                    await using var scope = app.Services.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var challenge = await db.ContactChallenges.AsNoTracking().SingleAsync(c => c.PublicId == challengeId);
                    var audits = await db.AuditLogs.AsNoTracking()
                        .Where(a => a.EntityType == "ContactChallenge" && a.EntityId == challengeId.ToString()).ToListAsync();
                    return complete.Status == HttpStatusCode.BadRequest
                        && changed.VerificationStatus == "Unverified"
                        && changed.DisplayValue == $"d-new-{marker}@example.test"
                        && challenge.InvalidatedAt is not null
                        && challenge.ConsumedAt is null
                        && audits.Any(a => a.Action == "challenge.invalidated");
                });

                await checkAsync("SQL party F-02: address Kind change and default deletion keep exactly one default per kind", async () =>
                {
                    var detail = await GetCustomerDetailAsync(admin1, token1, customerIds[^1]);
                    var customerD = detail.Id;
                    var addr1 = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerD}/addresses",
                        new { kind = "Shipping", addressLine1 = "1 A Street", addressLine2 = (string?)null, city = "Cairo", region = (string?)null, postalCode = (string?)null, country = "Egypt", isDefault = false });
                    var addr2 = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerD}/addresses",
                        new { kind = "Shipping", addressLine1 = "2 B Street", addressLine2 = (string?)null, city = "Giza", region = (string?)null, postalCode = (string?)null, country = "Egypt", isDefault = false });
                    if (addr1.Status != HttpStatusCode.Created || addr2.Status != HttpStatusCode.Created) return false;
                    var afterCreate = await GetCustomerDetailAsync(admin1, token1, customerD);
                    var first = afterCreate.Addresses.Single(a => a.Kind == "Shipping" && a.IsDefault);
                    var second = afterCreate.Addresses.Single(a => a.Kind == "Shipping" && !a.IsDefault);
                    var moved = await SendJsonAsync(admin1, token1, HttpMethod.Put,
                        $"/api/v1/admin/customers/{customerD}/addresses/{first.Id}",
                        new { kind = "Billing", addressLine1 = "1 A Street", addressLine2 = (string?)null, city = "Cairo", region = (string?)null, postalCode = (string?)null, country = "Egypt", isDefault = false },
                        first.ETag);
                    if (moved.Status != HttpStatusCode.OK) return false;
                    var afterMove = await GetCustomerDetailAsync(admin1, token1, customerD);
                    var shippingDefault = afterMove.Addresses.Single(a => a.Kind == "Shipping" && a.IsDefault);
                    if (shippingDefault.Id != second.Id) return false;
                    var billingDefault = afterMove.Addresses.Single(a => a.Kind == "Billing");
                    if (!billingDefault.IsDefault) return false;
                    var addr3 = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerD}/addresses",
                        new { kind = "Shipping", addressLine1 = "3 C Street", addressLine2 = (string?)null, city = "Luxor", region = (string?)null, postalCode = (string?)null, country = "Egypt", isDefault = false });
                    if (addr3.Status != HttpStatusCode.Created) return false;
                    var beforeDelete = await GetCustomerDetailAsync(admin1, token1, customerD);
                    var shipDefault = beforeDelete.Addresses.Single(a => a.Kind == "Shipping" && a.IsDefault);
                    var deleted = await SendJsonAsync(admin1, token1, HttpMethod.Delete,
                        $"/api/v1/admin/customers/{customerD}/addresses/{shipDefault.Id}", null, shipDefault.ETag);
                    if (deleted.Status != HttpStatusCode.NoContent) return false;
                    var afterDelete = await GetCustomerDetailAsync(admin1, token1, customerD);
                    if (afterDelete.Addresses.Count(a => a.Kind == "Shipping" && a.IsDefault) != 1) return false;
                    // C-01: unsetting the sole remaining Shipping default is rejected.
                    var soleShipping = afterDelete.Addresses.Single(a => a.Kind == "Shipping");
                    var soleUnset = await SendJsonAsync(admin1, token1, HttpMethod.Put,
                        $"/api/v1/admin/customers/{customerD}/addresses/{soleShipping.Id}",
                        new { kind = "Shipping", addressLine1 = "3 C Street", addressLine2 = (string?)null, city = "Luxor", region = (string?)null, postalCode = (string?)null, country = "Egypt", isDefault = false },
                        soleShipping.ETag);
                    if (soleUnset.Status != HttpStatusCode.Conflict) return false;
                    var finalDetail = await GetCustomerDetailAsync(admin1, token1, customerD);
                    if (finalDetail.Addresses.Count(a => a.Kind == "Shipping" && a.IsDefault) != 1) return false;
                    // C-03: the moved address's updated-audit after-payload must
                    // reflect its final state (Billing kind, IsDefault=true).
                    await using var auditScope = app.Services.CreateAsyncScope();
                    var auditDb = auditScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var updatedAudit = await auditDb.AuditLogs.AsNoTracking()
                        .Where(a => a.EntityType == "CustomerAddress" && a.EntityId == first.Id.ToString() && a.Action == "customer_address.updated")
                        .OrderByDescending(a => a.OccurredAt)
                        .FirstAsync();
                    return updatedAudit.AfterJson is not null
                        && updatedAudit.AfterJson.Contains("\"IsDefault\":true", StringComparison.Ordinal);
                });

                await checkAsync("SQL party F-04/F-10: replayed completion is audited; already-verified contact re-issue is rejected; If-Match enforced", async () =>
                {
                    var detailA = await GetCustomerDetailAsync(admin1, token1, customerA);
                    var verifiedEmail = detailA.Contacts.Single(k => k.Channel == "Email");
                    await using (var scope = app.Services.CreateAsyncScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var before = await db.ContactChallenges.CountAsync(c => c.CustomerContactId == verifiedEmail.Id);
                        var reissue = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                            $"/api/v1/admin/customers/{customerA}/contacts/{verifiedEmail.Id}/challenges", new { reason = "already verified" });
                        var afterCount = await db.ContactChallenges.CountAsync(c => c.CustomerContactId == verifiedEmail.Id);
                        if (reissue.Status != HttpStatusCode.Conflict || afterCount != before) return false;
                    }
                    var missingEtag = await SendJsonAsync(admin1, token1, HttpMethod.Put,
                        $"/api/v1/admin/customers/{customerA}", new { displayName = "No ETag" });
                    if (missingEtag.Status != HttpStatusCode.PreconditionRequired) return false;
                    var staleEtag = await SendJsonAsync(admin1, token1, HttpMethod.Put,
                        $"/api/v1/admin/customers/{customerA}", new { displayName = "Stale ETag" }, "\"AAAA\"");
                    return staleEtag.Status == HttpStatusCode.PreconditionFailed;
                });

                await checkAsync("SQL party F-06/F-07: duplicate warnings are advisory; supplier contact names stay out of audit payloads", async () =>
                {
                    var createdE = await SendJsonAsync(admin1, token1, HttpMethod.Post, "/api/v1/admin/customers", new
                    {
                        displayName = $"Party E {marker}",
                        contacts = new object[]
                        {
                            new { channel = "Email", label = (string?)null, displayValue = customerAEmail, isPrimary = true },
                        },
                    });
                    if (createdE.Status != HttpStatusCode.Created || createdE.Json is null) return false;
                    var customerE = createdE.Json.Value.GetProperty("id").GetInt32();
                    customerIds.Add(customerE);
                    var warningsText = createdE.Json.Value.TryGetProperty("duplicateWarnings", out var w) ? w.GetRawText() : "";
                    if (!warningsText.Contains("already used", StringComparison.Ordinal)) return false;
                    var dupSupplier = await SendJsonAsync(admin1, token1, HttpMethod.Post, "/api/v1/admin/suppliers", new
                    {
                        code = $"DUPLE-{marker}".ToUpperInvariant(), legalName = $"Supplier {marker}", displayName = (string?)null,
                        taxReference = (string?)null, paymentTermsDays = (int?)null, paymentTermsText = (string?)null,
                    });
                    if (dupSupplier.Status != HttpStatusCode.Created || dupSupplier.Json is null) return false;
                    var dupSupplierId = dupSupplier.Json.Value.GetProperty("id").GetInt32();
                    supplierIds.Add(dupSupplierId);
                    var dupWarnings = dupSupplier.Json.Value.TryGetProperty("duplicateWarnings", out var dw) ? dw.GetRawText() : "";
                    if (!dupWarnings.Contains("legal name", StringComparison.Ordinal)) return false;
                    var uniqueName = $"ContactName{marker}";
                    var contact = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/suppliers/{dupSupplierId}/contacts",
                        new { kind = "Primary", name = uniqueName, email = $"contact-{marker}@example.test", phone = (string?)null });
                    if (contact.Status != HttpStatusCode.Created) return false;
                    await using var scope = app.Services.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var audits = await db.AuditLogs.AsNoTracking()
                        .Where(a => a.EntityType == "SupplierContact").ToListAsync();
                    var payloads = string.Join("\n", audits.Select(a => (a.BeforeJson ?? "") + (a.AfterJson ?? "")));
                    return !payloads.Contains(uniqueName, StringComparison.Ordinal);
                });

                await checkAsync("SQL party: primary replacement gates revocation; audit has no codes or full contacts", async () =>
                {
                    var detail = await GetCustomerDetailAsync(admin1, token1, customerA);
                    var second = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerA}/contacts",
                        new { channel = "Phone", label = "Work", displayValue = "0109 876 5432", isPrimary = false });
                    if (second.Status != HttpStatusCode.Created) return false;
                    var refreshed = await GetCustomerDetailAsync(admin1, token1, customerA);
                    var primaryPhone = refreshed.Contacts.Single(k => k.Channel == "Phone" && k.IsPrimary);
                    var otherPhone = refreshed.Contacts.Single(k => k.Channel == "Phone" && !k.IsPrimary);
                    var revokePrimary = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerA}/contacts/{primaryPhone.Id}/revoke",
                        new { reason = "replace primary" }, primaryPhone.ETag);
                    if (revokePrimary.Status != HttpStatusCode.Conflict) return false;
                    var promote = await SendJsonAsync(admin1, token1, HttpMethod.Put,
                        $"/api/v1/admin/customers/{customerA}/contacts/{otherPhone.Id}",
                        new { channel = "Phone", label = otherPhone.Label, displayValue = otherPhone.DisplayValue, isPrimary = true },
                        otherPhone.ETag);
                    if (promote.Status != HttpStatusCode.OK) return false;
                    var afterPromote = await GetCustomerDetailAsync(admin1, token1, customerA);
                    var oldPrimary = afterPromote.Contacts.Single(k => k.Id == primaryPhone.Id);
                    var revokeOld = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerA}/contacts/{oldPrimary.Id}/revoke",
                        new { reason = "old number retired" }, oldPrimary.ETag);
                    if (revokeOld.Status != HttpStatusCode.OK) return false;
                    await using var scope = app.Services.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var audits = await db.AuditLogs.AsNoTracking()
                        .Where(a => userIds.Contains(a.AdminUserId ?? 0)).ToListAsync();
                    var payloads = string.Join("\n", audits.Select(a => (a.BeforeJson ?? "") + (a.AfterJson ?? "") + (a.Reason ?? "")));
                    return audits.All(a => a.CustomerId is null)
                        && !issuedCodes.Any(code => payloads.Contains(code, StringComparison.Ordinal))
                        && !payloads.Contains(customerAEmail, StringComparison.Ordinal);
                });

                await checkAsync("SQL party: disabled customer cannot start verification; snapshots stay immutable", async () =>
                {
                    await using (var scope = app.Services.CreateAsyncScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var order = new Order
                        {
                            OrderNumber = $"PARTY-{marker}",
                            CurrencyCode = "EGP",
                            CustomerId = customerA,
                            CustomerSnapshot = new OrderCustomerSnapshot
                            {
                                FullName = $"Snapshot Person {marker}",
                                Phone = "0100 000 0000",
                                Email = $"snapshot-{marker}@example.test",
                                AddressLine1 = "1 Test Street",
                                City = "Cairo",
                                Country = "Egypt",
                            },
                        };
                        db.Orders.Add(order);
                        await db.SaveChangesAsync();
                        orderIds.Add(order.Id);
                    }
                    var detailB = await GetCustomerDetailAsync(admin1, token1, customerB);
                    var disable = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerB}/disable", new { reason = "duplicate test record" }, detailB.ETag);
                    if (disable.Status != HttpStatusCode.OK) return false;
                    var contactB = detailB.Contacts.First();
                    var issue = await SendJsonAsync(admin1, token1, HttpMethod.Post,
                        $"/api/v1/admin/customers/{customerB}/contacts/{contactB.Id}/challenges", new { reason = "should be blocked" });
                    await using var scope2 = app.Services.CreateAsyncScope();
                    var db2 = scope2.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var snapshot = await db2.OrderCustomerSnapshots.AsNoTracking()
                        .SingleAsync(s => orderIds.Contains(s.OrderId));
                    return issue.Status == HttpStatusCode.Conflict
                        && snapshot.FullName == $"Snapshot Person {marker}"
                        && snapshot.Phone == "0100 000 0000"
                        && snapshot.Email == $"snapshot-{marker}@example.test";
                });
            }
            finally
            {
                await CleanupAsync();
            }
        }, AdminCatalogEndpointChecks.ConfigureTestApp, appArgs, null);
    }

    private sealed record ContactView(int Id, string Channel, string DisplayValue, bool IsPrimary, string VerificationStatus, string ETag, string? Label);
    private sealed record AddressView(int Id, string Kind, bool IsDefault, string ETag);
    private sealed record CustomerDetailView(int Id, string ETag, List<ContactView> Contacts, List<AddressView> Addresses);

    private static async Task<CustomerDetailView> GetCustomerDetailAsync(HttpClient client, string token, int customerId)
    {
        var response = await SendJsonAsync(client, token, HttpMethod.Get, $"/api/v1/admin/customers/{customerId}", null);
        var root = response.Json.Value;
        var contacts = new List<ContactView>();
        foreach (var c in root.GetProperty("contacts").EnumerateArray())
        {
            contacts.Add(new ContactView(
                c.GetProperty("id").GetInt32(),
                c.GetProperty("channel").GetString()!,
                c.GetProperty("displayValue").GetString()!,
                c.GetProperty("isPrimary").GetBoolean(),
                c.GetProperty("verificationStatus").GetString()!,
                c.TryGetProperty("eTag", out var et) ? et.GetString() ?? "" : "",
                c.TryGetProperty("label", out var lb) && lb.ValueKind == JsonValueKind.String ? lb.GetString() : null));
        }
        var addresses = new List<AddressView>();
        if (root.TryGetProperty("addresses", out var addressArray))
        {
            foreach (var a in addressArray.EnumerateArray())
            {
                addresses.Add(new AddressView(
                    a.GetProperty("id").GetInt32(),
                    a.GetProperty("kind").GetString()!,
                    a.GetProperty("isDefault").GetBoolean(),
                    a.TryGetProperty("eTag", out var aetag) ? aetag.GetString() ?? "" : ""));
            }
        }
        return new CustomerDetailView(
            root.GetProperty("id").GetInt32(),
            root.TryGetProperty("eTag", out var cetag) ? cetag.GetString() ?? "" : "",
            contacts, addresses);
    }

    private static string WrongCode(string code) => code == "000000" ? "000001" : "000000";

    private static HttpClient CreateAdminClient(HttpClient client, int userId)
    {
        var copy = new HttpClient(new HttpClientHandler
        {
            UseCookies = true,
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
        }) { BaseAddress = client.BaseAddress };
        copy.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        copy.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId.ToString());
        return copy;
    }

    private static async Task<string> GetCsrfTokenAsync(HttpClient client)
    {
        using var response = await client.GetAsync(AuthEndpoints.CsrfRoute);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        return payload?.Token ?? string.Empty;
    }

    private sealed record SendResult(HttpStatusCode Status, JsonElement? Json, string? Location = null);

    private static async Task<SendResult> SendJsonAsync(
        HttpClient client, string token, HttpMethod method, string url, object? body, string? etag = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("X-CSRF-TOKEN", token);
            if (body is not null) request.Content = JsonContent.Create(body);
        }
        if (!string.IsNullOrEmpty(etag)) request.Headers.Add("If-Match", etag);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        JsonElement? json = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            try { json = JsonDocument.Parse(text).RootElement.Clone(); } catch { json = null; }
        }
        return new SendResult(response.StatusCode, json, response.Headers.Location?.ToString());
    }
}
