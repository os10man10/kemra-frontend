using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Endpoints;

/// <summary>
/// Batch 1 customer master-data admin API. Fail-closed party audit, ETag
/// concurrency, parent-scoped children. Guest-order linking execution is
/// deliberately deferred (see ADR-A4 consent decision); only read-only link
/// suggestions are exposed.
/// </summary>
public static class CustomersEndpoints
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);
    public const int MaxIssuancesPerDestinationPerHour = 5;

    private static readonly Regex EmailPattern = new(
        @"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PhonePattern = new(
        @"^\+?[0-9]{7,15}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IEndpointRouteBuilder MapCustomersEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var customers = endpoints.MapAdminGroup("customers", AdminPermissions.CustomersRead, AdminPermissions.CustomersWrite);

        customers.MapGet("", async (
            KemraDbContext db, CancellationToken cancellationToken,
            string? search = null, string? status = null, string? sort = null, int page = 1, int pageSize = 24) =>
        {
            var errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            if (status is not null && status is not ("Active" or "Disabled"))
                errors["status"] = ["Status must be Active or Disabled."];
            if (sort is not null && sort is not ("name" or "createdAt"))
                errors["sort"] = ["Sort must be name or createdAt."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var query = db.Customers.AsNoTracking().AsQueryable();
            if (status is not null) query = query.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var needle = search.Trim().ToLowerInvariant();
                var phoneNeedle = NormalizePhoneForSearch(needle);
                query = query.Where(c => c.DisplayName.Contains(search.Trim())
                    || c.Contacts.Any(k => k.NormalizedValue.Contains(needle)
                        || (phoneNeedle.Length > 0 && k.NormalizedValue.Contains(phoneNeedle))));
            }
            var total = await query.CountAsync(cancellationToken);
            var size = pageSize <= 0 ? 24 : Math.Min(pageSize, 100);
            var current = Math.Min(Math.Max(page, 1), int.MaxValue / size);
            var rows = await (sort == "name"
                    ? query.OrderBy(c => c.DisplayName).ThenByDescending(c => c.Id)
                    : query.OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id))
                .Skip((current - 1) * size).Take(size)
                .Select(c => new { c.Id, c.DisplayName, c.Status, c.RowVersion, c.CreatedAt })
                .ToListAsync(cancellationToken);
            var ids = rows.Select(r => r.Id).ToList();
            var contacts = await db.CustomerContacts.AsNoTracking()
                .Where(k => ids.Contains(k.CustomerId) && k.Status == "Active")
                .Select(k => new { k.CustomerId, k.Channel, k.NormalizedValue, k.IsPrimary })
                .ToListAsync(cancellationToken);
            var items = rows.Select(r =>
            {
                var mine = contacts.Where(k => k.CustomerId == r.Id).ToList();
                return new CustomerListItemDto(
                    r.Id, r.DisplayName, r.Status,
                    mine.FirstOrDefault(k => k.Channel == "Email" && k.IsPrimary)?.NormalizedValue,
                    mine.FirstOrDefault(k => k.Channel == "Phone" && k.IsPrimary)?.NormalizedValue,
                    mine.Count, FormatTag(r.RowVersion), r.CreatedAt);
            }).ToList();
            return Results.Ok(new PagedCustomersDto(items, current, size, total,
                size == 0 ? 0 : (int)Math.Ceiling(total / (double)size)));
        })
        .WithName("ListAdminCustomers").WithTags("AdminCustomers")
        .Produces<PagedCustomersDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        customers.MapGet("/{id:int}", async (int id, KemraDbContext db, HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            var customer = await LoadDetailAsync(db, id, cancellationToken);
            if (customer is null) return Results.NotFound();
            SetETag(httpResponse, customer.RowVersion);
            return Results.Ok(ToDetailDto(customer));
        })
        .WithName("GetAdminCustomer").WithTags("AdminCustomers")
        .Produces<CustomerDetailDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        customers.MapPost("", async (
            CreateCustomerRequest request, KemraDbContext db, HttpContext httpContext,
            HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            if (!TryValidateCreateCustomer(request, out var values, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var warnings = await ComputeDuplicateWarningsAsync(db, values!.Contacts, cancellationToken);
            var now = DateTimeOffset.UtcNow;
            var customer = new Customer
            {
                DisplayName = values!.DisplayName,
                Status = "Active",
                CreatedAt = now,
                UpdatedAt = now,
            };
            var primariesAssigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var contact in values.Contacts)
            {
                var makePrimary = contact.IsPrimary || primariesAssigned.Add(contact.Channel);
                customer.Contacts.Add(new CustomerContact
                {
                    Channel = contact.Channel,
                    Label = contact.Label,
                    DisplayValue = contact.DisplayValue,
                    NormalizedValue = contact.NormalizedValue,
                    IsPrimary = makePrimary,
                    VerificationStatus = "Unverified",
                    Status = "Active",
                    CreatedAt = now,
                    UpdatedAt = now,
                });
                if (makePrimary) primariesAssigned.Add(contact.Channel);
            }
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            db.Customers.Add(customer);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Conflict("A customer with the same verified contact already exists."); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer.created", "Customer", customer.Id.ToString(),
                null, new { customer.DisplayName, contactCount = values.Contacts.Count }, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            SetETag(httpResponse, customer.RowVersion);
            return Results.Created($"/api/v1/admin/customers/{customer.Id}", ToDetailDto(customer, warnings));
        })
        .WithName("CreateAdminCustomer").WithTags("AdminCustomers")
        .Produces<CustomerDetailDto>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        customers.MapPut("/{id:int}", async (
            int id, UpdateCustomerRequest request, KemraDbContext db, HttpContext httpContext,
            HttpRequest httpRequest, HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            var ifMatchFailure = ValidateIfMatchSyntaxOnly(httpRequest);
            if (ifMatchFailure is not null) return ifMatchFailure;
            if (!TryValidateDisplayName(request?.DisplayName, out var displayName, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var customer = await db.Customers
                .Include(c => c.Contacts).Include(c => c.Addresses)
                .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
            if (customer is null) return Results.NotFound();
            if (AdminCatalogEndpoints.CheckIfMatch(httpRequest, customer.RowVersion) != AdminCatalogEndpoints.IfMatchResult.Match)
                return Results.Problem(statusCode: 412, title: "The customer changed. Reload and retry.");
            var before = new { customer.DisplayName, customer.Status };
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            customer.DisplayName = displayName!;
            customer.UpdatedAt = DateTimeOffset.UtcNow;
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer.updated", "Customer", id.ToString(),
                before, new { customer.DisplayName, customer.Status }, null, customer.UpdatedAt);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateConcurrencyException) { return Conflict("The customer changed. Reload and retry."); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            SetETag(httpResponse, customer.RowVersion);
            return Results.Ok(ToDetailDto(customer));
        })
        .WithName("UpdateAdminCustomer").WithTags("AdminCustomers")
        .Produces<CustomerDetailDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status412PreconditionFailed)
        .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        customers.MapPost("/{id:int}/disable", (int id, PartyLifecycleRequest request, KemraDbContext db, HttpContext httpContext, HttpRequest httpRequest, HttpResponse httpResponse, CancellationToken ct)
            => LifecycleAsync(id, true, request, db, httpContext, httpRequest, httpResponse, ct))
            .WithName("DisableAdminCustomer").WithTags("AdminCustomers");
        customers.MapPost("/{id:int}/enable", (int id, PartyLifecycleRequest request, KemraDbContext db, HttpContext httpContext, HttpRequest httpRequest, HttpResponse httpResponse, CancellationToken ct)
            => LifecycleAsync(id, false, request, db, httpContext, httpRequest, httpResponse, ct))
            .WithName("EnableAdminCustomer").WithTags("AdminCustomers");

        // ---- Contacts ----
        customers.MapGet("/{id:int}/contacts", async (int id, KemraDbContext db, CancellationToken cancellationToken) =>
        {
            if (!await db.Customers.AsNoTracking().AnyAsync(c => c.Id == id, cancellationToken)) return Results.NotFound();
            var rows = await db.CustomerContacts.AsNoTracking()
                .Where(k => k.CustomerId == id).OrderBy(k => k.Channel).ThenBy(k => k.Id)
                .ToListAsync(cancellationToken);
            return Results.Ok(rows.Select(k => ToContactDto(k)).ToList());
        }).WithName("ListCustomerContacts").WithTags("AdminCustomers");

        customers.MapPost("/{id:int}/contacts", async (
            int id, CustomerContactRequest request, KemraDbContext db, HttpContext httpContext,
            HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            if (!TryValidateContactRequest(request, out var values, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            if (!await db.Customers.AsNoTracking().AnyAsync(c => c.Id == id, cancellationToken)) return Results.NotFound();
            var contactWarnings = await ComputeDuplicateWarningsAsync(db, [values!], cancellationToken);
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var existingPrimary = await db.CustomerContacts
                .FirstOrDefaultAsync(k => k.CustomerId == id && k.Channel == values!.Channel && k.IsPrimary && k.Status == "Active", cancellationToken);
            var hasAnyActiveOfChannel = await db.CustomerContacts
                .AnyAsync(k => k.CustomerId == id && k.Channel == values.Channel && k.Status == "Active", cancellationToken);
            var makePrimary = values.IsPrimary || !hasAnyActiveOfChannel;
            var contact = new CustomerContact
            {
                CustomerId = id, Channel = values.Channel, Label = values.Label,
                DisplayValue = values.DisplayValue, NormalizedValue = values.NormalizedValue,
                IsPrimary = makePrimary, VerificationStatus = "Unverified", Status = "Active",
                CreatedAt = now, UpdatedAt = now,
            };
            db.CustomerContacts.Add(contact);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Conflict("A primary contact for this channel already exists. Reload and retry."); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_contact.created", "CustomerContact", contact.Id.ToString(),
                null, new { contact.Channel, isPrimary = makePrimary, masked = PartyAudit.MaskDestination(values.Channel, values.NormalizedValue) }, null, now);
            if (makePrimary && existingPrimary is not null)
            {
                existingPrimary.IsPrimary = false;
                existingPrimary.UpdatedAt = now;
                PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_contact.primary_changed", "CustomerContact", existingPrimary.Id.ToString(),
                    new { isPrimary = true }, new { isPrimary = false, replacedByContactId = contact.Id }, null, now);
            }
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateConcurrencyException) { return Conflict("The contact changed. Reload and retry."); }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Conflict("A primary contact for this channel already exists. Reload and retry."); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            SetETag(httpResponse, contact.RowVersion);
            return Results.Created($"/api/v1/admin/customers/{id}/contacts/{contact.Id}", ToContactDto(contact, contactWarnings));
        }).WithName("CreateCustomerContact").WithTags("AdminCustomers");

        customers.MapPut("/{id:int}/contacts/{contactId:int}", async (
            int id, int contactId, CustomerContactRequest request, KemraDbContext db, HttpContext httpContext,
            HttpRequest httpRequest, HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            var syntaxFailure = ValidateIfMatchSyntaxOnly(httpRequest);
            if (syntaxFailure is not null) return syntaxFailure;
            if (!TryValidateContactRequest(request, out var values, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var contact = await db.CustomerContacts
                .FirstOrDefaultAsync(k => k.Id == contactId && k.CustomerId == id, cancellationToken);
            if (contact is null) return Results.NotFound();
            if (AdminCatalogEndpoints.CheckIfMatch(httpRequest, contact.RowVersion) != AdminCatalogEndpoints.IfMatchResult.Match)
                return Results.Problem(statusCode: 412, title: "The contact changed. Reload and retry.");
            if (contact.Status == "Revoked")
                return Conflict("A revoked contact cannot be updated.");
            var normalizedChanged = !string.Equals(contact.NormalizedValue, values!.NormalizedValue, StringComparison.Ordinal);
            if (contact.VerificationStatus == "Verified" && normalizedChanged)
                return Conflict("A verified contact value cannot be changed by ordinary update. Revoke and recreate it instead.");
            if (normalizedChanged && contact.Channel != values.Channel)
                return Conflict("The contact channel cannot be changed by update.");
            var before = new { contact.Channel, contact.IsPrimary, contact.VerificationStatus };
            contact.Label = values.Label;
            contact.DisplayValue = values.DisplayValue;
            contact.NormalizedValue = values.NormalizedValue;
            contact.UpdatedAt = now;
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_contact.updated", "CustomerContact", contact.Id.ToString(),
                before, new { contact.Channel, masked = PartyAudit.MaskDestination(contact.Channel, contact.NormalizedValue) }, null, now);
            if (values.IsPrimary && !contact.IsPrimary)
            {
                var prior = await db.CustomerContacts
                    .FirstOrDefaultAsync(k => k.CustomerId == id && k.Channel == contact.Channel && k.IsPrimary && k.Status == "Active" && k.Id != contact.Id, cancellationToken);
                if (prior is not null)
                {
                    prior.IsPrimary = false;
                    prior.UpdatedAt = now;
                    PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_contact.primary_changed", "CustomerContact", prior.Id.ToString(),
                        new { isPrimary = true }, new { isPrimary = false, replacedByContactId = contact.Id }, null, now);
                }
                contact.IsPrimary = true;
            }
            else if (!values.IsPrimary && contact.IsPrimary)
            {
                var otherActive = await db.CustomerContacts
                    .AnyAsync(k => k.CustomerId == id && k.Channel == contact.Channel && k.Status == "Active" && k.Id != contact.Id, cancellationToken);
                if (otherActive)
                    return Conflict("Another Active contact of this channel exists. Promote a replacement primary first.");
                contact.IsPrimary = false;
            }
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateConcurrencyException) { return Conflict("The contact changed. Reload and retry."); }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Conflict("A primary contact for this channel already exists. Reload and retry."); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            SetETag(httpResponse, contact.RowVersion);
            return Results.Ok(ToContactDto(contact));
        }).WithName("UpdateCustomerContact").WithTags("AdminCustomers");

        customers.MapPost("/{id:int}/contacts/{contactId:int}/revoke", async (
            int id, int contactId, PartyLifecycleRequest request, KemraDbContext db, HttpContext httpContext,
            HttpRequest httpRequest, HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            var syntaxFailure = ValidateIfMatchSyntaxOnly(httpRequest);
            if (syntaxFailure is not null) return syntaxFailure;
            if (!TryValidateReason(request?.Reason, out var reason, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var contact = await db.CustomerContacts
                .FirstOrDefaultAsync(k => k.Id == contactId && k.CustomerId == id, cancellationToken);
            if (contact is null) return Results.NotFound();
            if (AdminCatalogEndpoints.CheckIfMatch(httpRequest, contact.RowVersion) != AdminCatalogEndpoints.IfMatchResult.Match)
                return Results.Problem(statusCode: 412, title: "The contact changed. Reload and retry.");
            if (contact.Status == "Revoked") return Conflict("The contact is already revoked.");
            if (contact.IsPrimary)
            {
                var otherActive = await db.CustomerContacts
                    .AnyAsync(k => k.CustomerId == id && k.Channel == contact.Channel && k.Status == "Active" && k.Id != contact.Id, cancellationToken);
                if (otherActive)
                    return Conflict("Promote a replacement primary contact before revoking the current primary.");
            }
            var before = new { contact.Status, contact.VerificationStatus };
            contact.Status = "Revoked";
            contact.IsPrimary = false;
            contact.VerificationStatus = "Revoked";
            contact.UpdatedAt = now;
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_contact.revoked", "CustomerContact", contact.Id.ToString(),
                before, new { contact.Status, contact.VerificationStatus }, reason, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateConcurrencyException) { return Conflict("The contact changed. Reload and retry."); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            SetETag(httpResponse, contact.RowVersion);
            return Results.Ok(ToContactDto(contact));
        }).WithName("RevokeCustomerContact").WithTags("AdminCustomers");

        // ---- Verification challenges (VerifyContact only) ----
        customers.MapPost("/{id:int}/contacts/{contactId:int}/challenges", async (
            int id, int contactId, IssueChallengeRequest request, KemraDbContext db, HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateReason(request?.Reason, out var reason, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
            if (customer is null) return Results.NotFound();
            var contact = await db.CustomerContacts.AsNoTracking()
                .FirstOrDefaultAsync(k => k.Id == contactId && k.CustomerId == id, cancellationToken);
            if (contact is null) return Results.NotFound();
            if (customer.Status != "Active") return Conflict("A disabled customer cannot start contact verification.");
            if (contact.Status != "Active") return Conflict("A revoked contact cannot be verified.");
            if (contact.VerificationStatus == "Verified") return Conflict("The contact is already verified.");
            var latest = await db.ContactChallenges.AsNoTracking()
                .Where(ch => ch.CustomerContactId == contactId && ch.Purpose == "VerifyContact")
                .OrderByDescending(ch => ch.CreatedAt)
                .Select(ch => new { ch.CreatedAt })
                .FirstOrDefaultAsync(cancellationToken);
            if (latest is not null && now - latest.CreatedAt < ResendCooldown)
                return Results.Problem(statusCode: 429, title: "Wait before requesting another code for this contact.");
            var issuedLastHour = await db.ContactChallenges.AsNoTracking()
                .CountAsync(ch => ch.DestinationNormalized == contact.NormalizedValue && ch.CreatedAt > now.AddHours(-1), cancellationToken);
            if (issuedLastHour >= MaxIssuancesPerDestinationPerHour)
                return Results.Problem(statusCode: 429, title: "Too many verification codes were requested for this destination.");
            var priorActiveId = await db.ContactChallenges.AsNoTracking()
                .Where(ch => ch.CustomerContactId == contactId && ch.Purpose == "VerifyContact"
                    && ch.ConsumedAt == null && ch.InvalidatedAt == null && ch.ExpiresAt > now)
                .OrderByDescending(ch => ch.CreatedAt)
                .Select(ch => (int?)ch.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (priorActiveId is not null)
            {
                await db.ContactChallenges
                    .Where(ch => ch.Id == priorActiveId.Value)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(ch => ch.InvalidatedAt, now), cancellationToken);
                PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "challenge.invalidated", "ContactChallenge", priorActiveId.Value.ToString(),
                    null, new { reason = "superseded" }, reason, now);
            }
            var code = GenerateChallengeCode();
            var salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var challenge = new ContactChallenge
            {
                PublicId = Guid.NewGuid(),
                Purpose = "VerifyContact",
                CustomerId = id,
                CustomerContactId = contactId,
                OrderId = null,
                Channel = contact.Channel,
                DestinationNormalized = contact.NormalizedValue,
                CodeSalt = salt,
                CodeHash = ComputeChallengeHash(salt, code),
                ExpiresAt = now.Add(ChallengeLifetime),
                Attempts = 0,
                IssuedByAdminUserId = actorId.Value,
                CreatedAt = now,
            };
            db.ContactChallenges.Add(challenge);
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "challenge.issued", "ContactChallenge", challenge.PublicId.ToString(),
                null, new
                {
                    challenge.Purpose, challenge.Channel,
                    maskedDestination = PartyAudit.MaskDestination(challenge.Channel, challenge.DestinationNormalized),
                    expiresAt = challenge.ExpiresAt,
                }, reason, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            // F-05: no retrieval route exists for a challenge resource, so the
            // 201 carries no Location header (the code exists only in this body).
            return Results.Json(new IssuedChallengeDto(challenge.PublicId, code, challenge.ExpiresAt),
                statusCode: StatusCodes.Status201Created);
        }).WithName("IssueContactChallenge").WithTags("AdminCustomers");

        customers.MapPost("/{id:int}/contacts/{contactId:int}/challenges/complete", async (
            int id, int contactId, CompleteChallengeRequest request, KemraDbContext db, HttpContext httpContext,
            HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            if (request is null || request.ChallengeId == Guid.Empty || string.IsNullOrWhiteSpace(request.Code))
                return GenericChallengeFailure();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var challenge = await db.ContactChallenges.AsNoTracking()
                .FirstOrDefaultAsync(ch => ch.PublicId == request.ChallengeId
                    && ch.CustomerId == id && ch.CustomerContactId == contactId
                    && ch.Purpose == "VerifyContact", cancellationToken);
            if (challenge is null) return GenericChallengeFailure();
            var customerActive = await db.Customers.AsNoTracking().AnyAsync(c => c.Id == id && c.Status == "Active", cancellationToken);
            var contactSnapshot = await db.CustomerContacts.AsNoTracking()
                .FirstOrDefaultAsync(k => k.Id == contactId && k.CustomerId == id, cancellationToken);
            // F-01: the contact's CURRENT channel/destination must still equal
            // the challenge binding. A challenge issued for value A can never
            // verify a contact later changed to value B.
            var bindingMismatch = contactSnapshot is not null
                && (contactSnapshot.Channel != challenge.Channel
                    || !string.Equals(contactSnapshot.NormalizedValue, challenge.DestinationNormalized, StringComparison.Ordinal));
            if (bindingMismatch && challenge.ConsumedAt is null && challenge.InvalidatedAt is null && challenge.ExpiresAt > now)
            {
                // Policy: invalidate the stale challenge (never leave it usable)
                // and record append-only evidence in the same transaction.
                await db.ContactChallenges
                    .Where(ch => ch.Id == challenge.Id && ch.ConsumedAt == null && ch.InvalidatedAt == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(ch => ch.InvalidatedAt, now), cancellationToken);
                PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "challenge.invalidated", "ContactChallenge", challenge.PublicId.ToString(),
                    null, new { category = "stale_binding", challenge.Channel, maskedDestination = PartyAudit.MaskDestination(challenge.Channel, challenge.DestinationNormalized) }, null, now);
                try { await db.SaveChangesAsync(cancellationToken); }
                catch (DbUpdateException) { return SaveUnavailable(); }
                await tx.CommitAsync(cancellationToken);
                return GenericChallengeFailure();
            }
            var stateValid = customerActive
                && contactSnapshot is not null
                && contactSnapshot.Status == "Active"
                && contactSnapshot.Channel == challenge.Channel
                && string.Equals(contactSnapshot.NormalizedValue, challenge.DestinationNormalized, StringComparison.Ordinal)
                && challenge.ConsumedAt is null
                && challenge.InvalidatedAt is null
                && challenge.ExpiresAt > now
                && challenge.Attempts < MaxFailedAttempts
                && challenge.IssuedByAdminUserId != actorId.Value;
            var codeMatches = stateValid
                && CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(ComputeChallengeHash(challenge.CodeSalt, request.Code.Trim())),
                    Convert.FromHexString(challenge.CodeHash));
            if (!codeMatches)
            {
                // F-04: an existing challenge rejected for lifecycle/actor state
                // (expired, consumed, invalidated, exhausted, disabled/revoked,
                // four-eyes) still gets append-only audit evidence in an
                // audit-only transaction. Attempts are NOT incremented: these
                // are not wrong-code attempts.
                var invalidCategory = !customerActive ? "customer_disabled"
                    : contactSnapshot?.Status != "Active" ? "contact_revoked"
                    : challenge.ConsumedAt is not null ? "consumed"
                    : challenge.InvalidatedAt is not null ? "invalidated"
                    : challenge.ExpiresAt <= now ? "expired"
                    : challenge.Attempts >= MaxFailedAttempts ? "exhausted"
                    : challenge.IssuedByAdminUserId == actorId.Value ? "four_eyes_rejected"
                    : null;
                if (invalidCategory is not null)
                {
                    PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "challenge.attempt_failed", "ContactChallenge", challenge.PublicId.ToString(),
                        null, new { category = invalidCategory, challenge.Channel, maskedDestination = PartyAudit.MaskDestination(challenge.Channel, challenge.DestinationNormalized) }, null, now);
                    try { await db.SaveChangesAsync(cancellationToken); }
                    catch (DbUpdateException) { return SaveUnavailable(); }
                    await tx.CommitAsync(cancellationToken);
                    return GenericChallengeFailure();
                }
                if (challenge.ConsumedAt is null && challenge.InvalidatedAt is null && challenge.ExpiresAt > now && challenge.Attempts < MaxFailedAttempts)
                {
                    var updated = await db.ContactChallenges
                        .Where(ch => ch.Id == challenge.Id && ch.ConsumedAt == null && ch.InvalidatedAt == null && ch.ExpiresAt > now && ch.Attempts < MaxFailedAttempts)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(ch => ch.Attempts, ch => ch.Attempts + 1), cancellationToken);
                    if (updated == 1)
                    {
                        var newAttempts = challenge.Attempts + 1;
                        if (newAttempts >= MaxFailedAttempts)
                        {
                            await db.ContactChallenges
                                .Where(ch => ch.Id == challenge.Id)
                                .ExecuteUpdateAsync(setters => setters.SetProperty(ch => ch.InvalidatedAt, now), cancellationToken);
                            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "challenge.attempts_exhausted", "ContactChallenge", challenge.PublicId.ToString(),
                                new { attempts = challenge.Attempts }, new { attempts = newAttempts, invalidated = true },
                                PartyAudit.MaskDestination(challenge.Channel, challenge.DestinationNormalized), now);
                        }
                        else
                        {
                            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "challenge.attempt_failed", "ContactChallenge", challenge.PublicId.ToString(),
                                new { attempts = challenge.Attempts }, new { attempts = newAttempts },
                                PartyAudit.MaskDestination(challenge.Channel, challenge.DestinationNormalized), now);
                        }
                        await tx.CommitAsync(cancellationToken);
                    }
                }
                return GenericChallengeFailure();
            }
            // Verified-email uniqueness is a database backstop (filtered unique
            // index); pre-check for a controlled conflict before consuming.
            // F-10: a uniqueness conflict is not a wrong-code attempt — Attempts
            // intentionally stay unchanged and the challenge is not consumed.
            if (challenge.Channel == "Email")
            {
                var conflictExists = await db.CustomerContacts.AsNoTracking().AnyAsync(k =>
                    k.Id != contactId && k.Channel == "Email" && k.NormalizedValue == challenge.DestinationNormalized
                    && k.VerificationStatus == "Verified" && k.Status == "Active", cancellationToken);
                if (conflictExists)
                {
                    PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "challenge.attempt_failed", "ContactChallenge", challenge.PublicId.ToString(),
                        null, new { reason = "verified_email_conflict" }, null, now);
                    await tx.CommitAsync(cancellationToken);
                    return GenericChallengeFailure();
                }
            }
            var consumed = await db.ContactChallenges
                .Where(ch => ch.Id == challenge.Id && ch.ConsumedAt == null && ch.InvalidatedAt == null && ch.ExpiresAt > now && ch.Attempts < MaxFailedAttempts)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(ch => ch.ConsumedAt, now)
                    .SetProperty(ch => ch.CompletedByAdminUserId, actorId.Value), cancellationToken);
            if (consumed != 1) return GenericChallengeFailure();
            var contact = await db.CustomerContacts
                .FirstAsync(k => k.Id == contactId && k.CustomerId == id, cancellationToken);
            contact.VerificationStatus = "Verified";
            contact.VerifiedAt = now;
            contact.UpdatedAt = now;
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "challenge.consumed", "ContactChallenge", challenge.PublicId.ToString(),
                new { state = "Active" }, new { state = "Consumed", challenge.Channel }, PartyAudit.MaskDestination(challenge.Channel, challenge.DestinationNormalized), now);
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_contact.verified", "CustomerContact", contact.Id.ToString(),
                new { verificationStatus = "Unverified" }, new { verificationStatus = "Verified", verificationChannel = challenge.Channel }, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex))
            {
                return GenericChallengeFailure();
            }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            SetETag(httpResponse, contact.RowVersion);
            return Results.Ok(ToContactDto(contact));
        }).WithName("CompleteContactChallenge").WithTags("AdminCustomers");

        // ---- Addresses ----
        customers.MapGet("/{id:int}/addresses", async (int id, KemraDbContext db, CancellationToken cancellationToken) =>
        {
            if (!await db.Customers.AsNoTracking().AnyAsync(c => c.Id == id, cancellationToken)) return Results.NotFound();
            var rows = await db.CustomerAddresses.AsNoTracking()
                .Where(a => a.CustomerId == id).OrderBy(a => a.Kind).ThenBy(a => a.Id)
                .ToListAsync(cancellationToken);
            return Results.Ok(rows.Select(ToAddressDto).ToList());
        }).WithName("ListCustomerAddresses").WithTags("AdminCustomers");

        customers.MapPost("/{id:int}/addresses", async (
            int id, CustomerAddressRequest request, KemraDbContext db, HttpContext httpContext,
            HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            if (!TryValidateAddressRequest(request, out var values, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            if (!await db.Customers.AsNoTracking().AnyAsync(c => c.Id == id, cancellationToken)) return Results.NotFound();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var hasKind = await db.CustomerAddresses
                .AnyAsync(a => a.CustomerId == id && a.Kind == values!.Kind, cancellationToken);
            var makeDefault = values.IsDefault || !hasKind;
            if (makeDefault)
            {
                var prior = await db.CustomerAddresses
                    .Where(a => a.CustomerId == id && a.Kind == values.Kind && a.IsDefault)
                    .ToListAsync(cancellationToken);
                foreach (var p in prior)
                {
                    p.IsDefault = false;
                    p.UpdatedAt = now;
                }
            }
            var address = new CustomerAddress
            {
                CustomerId = id, Kind = values.Kind, AddressLine1 = values.AddressLine1,
                AddressLine2 = values.AddressLine2, City = values.City, Region = values.Region,
                PostalCode = values.PostalCode, Country = values.Country,
                IsDefault = makeDefault, CreatedAt = now, UpdatedAt = now,
            };
            db.CustomerAddresses.Add(address);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Conflict("A default address for this kind already exists. Reload and retry."); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_address.created", "CustomerAddress", address.Id.ToString(),
                null, new { address.Kind, isDefault = makeDefault }, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            SetETag(httpResponse, address.RowVersion);
            return Results.Created($"/api/v1/admin/customers/{id}/addresses/{address.Id}", ToAddressDto(address));
        }).WithName("CreateCustomerAddress").WithTags("AdminCustomers");

        customers.MapPut("/{id:int}/addresses/{addressId:int}", async (
            int id, int addressId, CustomerAddressRequest request, KemraDbContext db, HttpContext httpContext,
            HttpRequest httpRequest, HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            var syntaxFailure = ValidateIfMatchSyntaxOnly(httpRequest);
            if (syntaxFailure is not null) return syntaxFailure;
            if (!TryValidateAddressRequest(request, out var values, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var address = await db.CustomerAddresses
                .FirstOrDefaultAsync(a => a.Id == addressId && a.CustomerId == id, cancellationToken);
            if (address is null) return Results.NotFound();
            if (AdminCatalogEndpoints.CheckIfMatch(httpRequest, address.RowVersion) != AdminCatalogEndpoints.IfMatchResult.Match)
                return Results.Problem(statusCode: 412, title: "The address changed. Reload and retry.");
            // F-02 invariant: a kind with addresses always has exactly one
            // default. Transitions are phased inside the transaction so the
            // filtered unique index is never violated mid-save and tracked
            // RowVersion values stay consistent phase to phase.
            var oldKind = address.Kind;
            var wasDefault = address.IsDefault;
            var kindChanged = !string.Equals(oldKind, values!.Kind, StringComparison.Ordinal);
            var oldKindSiblings = await db.CustomerAddresses.AsNoTracking()
                .Where(a => a.CustomerId == id && a.Kind == oldKind && a.Id != addressId)
                .OrderBy(a => a.Id)
                .Select(a => a.Id)
                .ToListAsync(cancellationToken);
            if (!values.IsDefault && wasDefault && !kindChanged)
                return Conflict(oldKindSiblings.Count > 0
                    ? "Another address of this kind exists. Assign a replacement default first."
                    : "The only address of this kind must remain the default.");
            var before = new { address.Kind, address.IsDefault };
            if (wasDefault && kindChanged && oldKindSiblings.Count > 0)
            {
                // Phase 1: demote self (still old kind), then promote the
                // earliest old-kind sibling — same transaction, no gap.
                address.IsDefault = false;
                address.UpdatedAt = now;
                try { await db.SaveChangesAsync(cancellationToken); }
                catch (DbUpdateConcurrencyException) { return Conflict("The address changed. Reload and retry."); }
                catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Conflict("A default address for this kind already exists. Reload and retry."); }
                catch (DbUpdateException) { return SaveUnavailable(); }
                var replacementId = oldKindSiblings[0];
                var replacement = await db.CustomerAddresses
                    .FirstOrDefaultAsync(a => a.Id == replacementId && a.CustomerId == id, cancellationToken);
                if (replacement is null)
                    return Conflict("The replacement address is no longer available. Reload and retry.");
                replacement.IsDefault = true;
                replacement.UpdatedAt = now;
                PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_address.default_changed", "CustomerAddress", replacement.Id.ToString(),
                    new { isDefault = false }, new { isDefault = true, replacedByAddressId = addressId }, null, now);
                try { await db.SaveChangesAsync(cancellationToken); }
                catch (DbUpdateConcurrencyException) { return Conflict("The address changed. Reload and retry."); }
                catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Conflict("A default address for this kind already exists. Reload and retry."); }
                catch (DbUpdateException) { return SaveUnavailable(); }
                wasDefault = false;
            }
            address.Kind = values.Kind;
            address.AddressLine1 = values.AddressLine1;
            address.AddressLine2 = values.AddressLine2;
            address.City = values.City;
            address.Region = values.Region;
            address.PostalCode = values.PostalCode;
            address.Country = values.Country;
            address.UpdatedAt = now;
            if (values.IsDefault)
            {
                // Demote priors with immediate conditional updates BEFORE the
                // tracked save below promotes this address, so the filtered
                // unique index is never violated regardless of update order.
                var priorIds = await db.CustomerAddresses.AsNoTracking()
                    .Where(a => a.CustomerId == id && a.Kind == values.Kind && a.IsDefault && a.Id != addressId)
                    .Select(a => a.Id)
                    .ToListAsync(cancellationToken);
                foreach (var priorId in priorIds)
                {
                    await db.CustomerAddresses
                        .Where(a => a.Id == priorId)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(a => a.IsDefault, false)
                            .SetProperty(a => a.UpdatedAt, now), cancellationToken);
                    PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_address.default_changed", "CustomerAddress", priorId.ToString(),
                        new { isDefault = true }, new { isDefault = false, replacedByAddressId = addressId }, null, now);
                }
                if (!address.IsDefault)
                {
                    address.IsDefault = true;
                    PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_address.default_changed", "CustomerAddress", address.Id.ToString(),
                        new { isDefault = false }, new { isDefault = true }, null, now);
                }
            }
            else if (kindChanged)
            {
                // Moved into a kind: it must become that kind's default when
                // the new kind has none (including first-of-kind).
                var newKindHasDefault = await db.CustomerAddresses.AsNoTracking()
                    .AnyAsync(a => a.CustomerId == id && a.Kind == values.Kind && a.IsDefault && a.Id != addressId, cancellationToken);
                address.IsDefault = !newKindHasDefault;
                if (address.IsDefault)
                {
                    PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_address.default_changed", "CustomerAddress", address.Id.ToString(),
                        new { isDefault = false }, new { isDefault = true }, null, now);
                }
            }
            else
            {
                address.IsDefault = false;
            }
            // C-03: the updated-audit after-payload is built only now, from the
            // final Kind/IsDefault actually being committed by the save below.
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_address.updated", "CustomerAddress", address.Id.ToString(),
                before, new { address.Kind, address.IsDefault }, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateConcurrencyException) { return Conflict("The address changed. Reload and retry."); }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Conflict("A default address for this kind already exists. Reload and retry."); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            SetETag(httpResponse, address.RowVersion);
            return Results.Ok(ToAddressDto(address));
        }).WithName("UpdateCustomerAddress").WithTags("AdminCustomers");

        customers.MapDelete("/{id:int}/addresses/{addressId:int}", async (
            int id, int addressId, KemraDbContext db, HttpContext httpContext,
            HttpRequest httpRequest, CancellationToken cancellationToken) =>
        {
            var syntaxFailure = ValidateIfMatchSyntaxOnly(httpRequest);
            if (syntaxFailure is not null) return syntaxFailure;
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var address = await db.CustomerAddresses
                .FirstOrDefaultAsync(a => a.Id == addressId && a.CustomerId == id, cancellationToken);
            if (address is null) return Results.NotFound();
            if (AdminCatalogEndpoints.CheckIfMatch(httpRequest, address.RowVersion) != AdminCatalogEndpoints.IfMatchResult.Match)
                return Results.Problem(statusCode: 412, title: "The address changed. Reload and retry.");
            var wasDefault = address.IsDefault;
            var kind = address.Kind;
            db.CustomerAddresses.Remove(address);
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_address.deleted", "CustomerAddress", addressId.ToString(),
                new { kind, isDefault = wasDefault }, null, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateConcurrencyException) { return Conflict("The address changed. Reload and retry."); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            if (wasDefault)
            {
                // F-02: promote the earliest remaining sibling in the same
                // transaction (delete already saved above, so no unique clash).
                var replacement = await db.CustomerAddresses
                    .Where(a => a.CustomerId == id && a.Kind == kind)
                    .OrderBy(a => a.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                if (replacement is not null)
                {
                    replacement.IsDefault = true;
                    replacement.UpdatedAt = now;
                    PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "customer_address.default_changed", "CustomerAddress", replacement.Id.ToString(),
                        new { isDefault = false }, new { isDefault = true, replacedByAddressId = addressId }, null, now);
                    try { await db.SaveChangesAsync(cancellationToken); }
                    catch (DbUpdateConcurrencyException) { return Conflict("The address changed. Reload and retry."); }
                    catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Conflict("A default address for this kind already exists. Reload and retry."); }
                    catch (DbUpdateException) { return SaveUnavailable(); }
                }
            }
            await tx.CommitAsync(cancellationToken);
            return Results.NoContent();
        }).WithName("DeleteCustomerAddress").WithTags("AdminCustomers");

        customers.MapGet("/{id:int}/orders", async (
            int id, KemraDbContext db, CancellationToken cancellationToken, int page = 1, int pageSize = 24) =>
        {
            if (!await db.Customers.AsNoTracking().AnyAsync(c => c.Id == id, cancellationToken)) return Results.NotFound();
            var query = db.Orders.AsNoTracking().Where(o => o.CustomerId == id);
            var total = await query.CountAsync(cancellationToken);
            var size = pageSize <= 0 ? 24 : Math.Min(pageSize, 100);
            var current = Math.Min(Math.Max(page, 1), int.MaxValue / size);
            var rows = await query.OrderByDescending(o => o.CreatedAt)
                .Skip((current - 1) * size).Take(size)
                .Select(o => new CustomerOrderSummaryDto(o.Id, o.OrderNumber, o.OrderStatus, o.PaymentStatus,
                    o.FulfillmentStatus, o.TotalAmount, o.CurrencyCode, o.CreatedAt))
                .ToListAsync(cancellationToken);
            return Results.Ok(new PagedCustomerOrdersDto(rows, current, size, total,
                size == 0 ? 0 : (int)Math.Ceiling(total / (double)size)));
        }).WithName("ListCustomerOrders").WithTags("AdminCustomers");

        customers.MapGet("/{id:int}/link-suggestions", async (int id, KemraDbContext db, CancellationToken cancellationToken) =>
        {
            var contacts = await db.CustomerContacts.AsNoTracking()
                .Where(k => k.CustomerId == id && k.Status == "Active")
                .Select(k => new { k.Channel, k.NormalizedValue })
                .ToListAsync(cancellationToken);
            if (contacts.Count == 0)
            {
                var exists = await db.Customers.AsNoTracking().AnyAsync(c => c.Id == id, cancellationToken);
                return exists ? Results.Ok(new List<LinkSuggestionDto>()) : Results.NotFound();
            }
            var emails = contacts.Where(k => k.Channel == "Email").Select(k => k.NormalizedValue).ToList();
            var phones = contacts.Where(k => k.Channel == "Phone").Select(k => k.NormalizedValue).ToList();
            var rows = await db.Orders.AsNoTracking()
                .Where(o => o.CustomerId == null)
                .OrderByDescending(o => o.CreatedAt)
                .Take(200)
                .Select(o => new
                {
                    o.Id, o.OrderNumber, o.CreatedAt,
                    o.CustomerSnapshot!.FullName, o.CustomerSnapshot.Phone, o.CustomerSnapshot.Email,
                })
                .ToListAsync(cancellationToken);
            var suggestions = new List<LinkSuggestionDto>();
            foreach (var row in rows)
            {
                var snapshotEmail = TryNormalizeEmail(row.Email, out var ne) ? ne : null;
                var snapshotPhone = TryNormalizePhone(row.Phone, out var np) ? np : null;
                string? channel = null;
                string? masked = null;
                if (snapshotEmail is not null && emails.Contains(snapshotEmail))
                {
                    channel = "Email";
                    masked = PartyAudit.MaskEmail(snapshotEmail);
                }
                else if (snapshotPhone is not null && phones.Contains(snapshotPhone))
                {
                    channel = "Phone";
                    masked = PartyAudit.MaskPhone(snapshotPhone);
                }
                if (channel is not null)
                {
                    suggestions.Add(new LinkSuggestionDto(row.Id, row.OrderNumber, row.CreatedAt, channel, row.FullName, masked ?? string.Empty));
                    if (suggestions.Count >= 50) break;
                }
            }
            return Results.Ok(suggestions);
        }).WithName("ListCustomerLinkSuggestions").WithTags("AdminCustomers");

        return endpoints;
    }

    private static async Task<IResult> LifecycleAsync(
        int id, bool disable, PartyLifecycleRequest request, KemraDbContext db,
        HttpContext httpContext, HttpRequest httpRequest, HttpResponse httpResponse,
        CancellationToken cancellationToken)
    {
        var syntaxFailure = ValidateIfMatchSyntaxOnly(httpRequest);
        if (syntaxFailure is not null) return syntaxFailure;
        if (!TryValidateReason(request?.Reason, out var reason, out var errors))
            return Results.ValidationProblem(errors);
        var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
        if (actorId is null) return ActorUnavailable();
        var now = DateTimeOffset.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var customer = await db.Customers
            .Include(c => c.Contacts).Include(c => c.Addresses)
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (customer is null) return Results.NotFound();
        if (AdminCatalogEndpoints.CheckIfMatch(httpRequest, customer.RowVersion) != AdminCatalogEndpoints.IfMatchResult.Match)
            return Results.Problem(statusCode: 412, title: "The customer changed. Reload and retry.");
        var target = disable ? "Disabled" : "Active";
        if (customer.Status == target)
            return Conflict($"The customer is already {target}.");
        var before = new { customer.Status };
        customer.Status = target;
        customer.UpdatedAt = now;
        PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier,
            disable ? "customer.disabled" : "customer.enabled", "Customer", id.ToString(),
            before, new { customer.Status }, reason, now);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return Conflict("The customer changed. Reload and retry."); }
        catch (DbUpdateException) { return SaveUnavailable(); }
        await tx.CommitAsync(cancellationToken);
        SetETag(httpResponse, customer.RowVersion);
        return Results.Ok(ToDetailDto(customer));
    }

    // ---- Validation / normalization (public for tests) ----

    public sealed record ValidatedContact(string Channel, string? Label, string DisplayValue, string NormalizedValue, bool IsPrimary);
    public sealed record ValidatedCustomerCreate(string DisplayName, IReadOnlyList<ValidatedContact> Contacts);
    public sealed record ValidatedAddress(string Kind, string AddressLine1, string? AddressLine2, string City,
        string? Region, string? PostalCode, string Country, bool IsDefault);

    public static bool TryNormalizeEmail(string? displayValue, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(displayValue)) return false;
        var trimmed = displayValue.Trim();
        if (trimmed.Length > 256 || !EmailPattern.IsMatch(trimmed)) return false;
        normalized = trimmed.ToLowerInvariant();
        return true;
    }

    public static bool TryNormalizePhone(string? displayValue, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(displayValue)) return false;
        var cleaned = displayValue.Trim()
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("(", string.Empty, StringComparison.Ordinal)
            .Replace(")", string.Empty, StringComparison.Ordinal);
        if (cleaned.StartsWith("00", StringComparison.Ordinal)) cleaned = "+" + cleaned[2..];
        if (!PhonePattern.IsMatch(cleaned)) return false;
        normalized = cleaned;
        return true;
    }

    public static bool TryValidateDisplayName(string? displayName, [NotNullWhen(true)] out string? value, out Dictionary<string, string[]> errors)
    {
        value = null;
        errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var trimmed = displayName?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) errors["displayName"] = ["Display name is required."];
        else if (trimmed.Length > 200) errors["displayName"] = ["Display name must be at most 200 characters."];
        else value = trimmed;
        return errors.Count == 0;
    }

    public static bool TryValidateReason(string? reason, [NotNullWhen(true)] out string? value, out Dictionary<string, string[]> errors)
    {
        value = null;
        errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var trimmed = reason?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) errors["reason"] = ["A reason is required."];
        else if (trimmed.Length > 500) errors["reason"] = ["Reason must be at most 500 characters."];
        else value = trimmed;
        return errors.Count == 0;
    }

    public static bool TryValidateContactRequest(
        CustomerContactRequest? request, [NotNullWhen(true)] out ValidatedContact? values, out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        if (request is null)
        {
            errors["request"] = ["A contact payload is required."];
            return false;
        }
        if (request.VerificationStatus is not null || request.VerifiedAt is not null)
            errors["verificationStatus"] = ["Verification state is server-owned and cannot be set by clients."];
        var channel = request.Channel?.Trim();
        if (channel is not ("Email" or "Phone"))
            errors["channel"] = ["Channel must be Email or Phone."];
        var display = request.DisplayValue?.Trim();
        if (string.IsNullOrWhiteSpace(display)) errors["displayValue"] = ["Contact value is required."];
        else if (display.Length > 256) errors["displayValue"] = ["Contact value must be at most 256 characters."];
        var label = request.Label?.Trim();
        if (label?.Length > 50) errors["label"] = ["Label must be at most 50 characters."];
        string normalized = string.Empty;
        if (errors.Count == 0 && string.Equals(channel, "Email", StringComparison.Ordinal))
        {
            if (!TryNormalizeEmail(display, out normalized))
                errors["displayValue"] = ["Enter a valid email address."];
        }
        else if (errors.Count == 0 && string.Equals(channel, "Phone", StringComparison.Ordinal))
        {
            if (!TryNormalizePhone(display, out normalized))
                errors["displayValue"] = ["Enter a valid phone number (7 to 15 digits, optional leading +)."];
        }
        if (errors.Count > 0) return false;
        values = new ValidatedContact(channel!, string.IsNullOrWhiteSpace(label) ? null : label, display!, normalized, request.IsPrimary);
        return true;
    }

    public static bool TryValidateCreateCustomer(
        CreateCustomerRequest? request, [NotNullWhen(true)] out ValidatedCustomerCreate? values, out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        if (!TryValidateDisplayName(request?.DisplayName, out var displayName, out var nameErrors))
            foreach (var kv in nameErrors) errors[kv.Key] = kv.Value;
        if (request?.Contacts is null || request.Contacts.Count == 0)
        {
            errors["contacts"] = ["At least one contact is required."];
            return false;
        }
        var validated = new List<ValidatedContact>();
        for (var i = 0; i < request.Contacts.Count; i++)
        {
            var input = request.Contacts[i];
            if (!TryValidateContactRequest(
                    new CustomerContactRequest(input.Channel, input.Label, input.DisplayValue, input.IsPrimary, input.VerificationStatus, input.VerifiedAt),
                    out var contactValues, out var contactErrors))
            {
                foreach (var kv in contactErrors) errors[$"contacts[{i}].{kv.Key}"] = kv.Value;
            }
            else validated.Add(contactValues!);
        }
        var primaryChannels = validated.Where(c => c.IsPrimary).GroupBy(c => c.Channel).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        foreach (var channel in primaryChannels)
            errors["contacts"] = [$"Only one contact may be marked primary per channel ({channel})."];
        if (errors.Count > 0) return false;
        values = new ValidatedCustomerCreate(displayName!, validated);
        return true;
    }

    public static bool TryValidateAddressRequest(
        CustomerAddressRequest? request, [NotNullWhen(true)] out ValidatedAddress? values, out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        if (request is null)
        {
            errors["request"] = ["An address payload is required."];
            return false;
        }
        var kind = request.Kind?.Trim();
        if (kind is not ("Shipping" or "Billing")) errors["kind"] = ["Kind must be Shipping or Billing."];
        var line1 = request.AddressLine1?.Trim();
        if (string.IsNullOrWhiteSpace(line1)) errors["addressLine1"] = ["Address line 1 is required."];
        else if (line1.Length > 256) errors["addressLine1"] = ["Address line 1 must be at most 256 characters."];
        var city = request.City?.Trim();
        if (string.IsNullOrWhiteSpace(city)) errors["city"] = ["City is required."];
        else if (city.Length > 128) errors["city"] = ["City must be at most 128 characters."];
        var country = request.Country?.Trim();
        if (string.IsNullOrWhiteSpace(country)) errors["country"] = ["Country is required."];
        else if (country.Length > 128) errors["country"] = ["Country must be at most 128 characters."];
        var line2 = request.AddressLine2?.Trim();
        if (line2?.Length > 256) errors["addressLine2"] = ["Address line 2 must be at most 256 characters."];
        var region = request.Region?.Trim();
        if (region?.Length > 128) errors["region"] = ["Region must be at most 128 characters."];
        var postal = request.PostalCode?.Trim();
        if (postal?.Length > 32) errors["postalCode"] = ["Postal code must be at most 32 characters."];
        if (errors.Count > 0) return false;
        values = new ValidatedAddress(kind!, line1!, string.IsNullOrWhiteSpace(line2) ? null : line2, city!,
            string.IsNullOrWhiteSpace(region) ? null : region, string.IsNullOrWhiteSpace(postal) ? null : postal,
            country!, request.IsDefault);
        return true;
    }

    public static string GenerateChallengeCode()
    {
        return RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
    }

    public static string ComputeChallengeHash(string saltHex, string code)
    {
        var salt = Convert.FromHexString(saltHex);
        var hash = SHA256.HashData(salt.Concat(Encoding.UTF8.GetBytes(code)).ToArray());
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // ---- Helpers ----

    private static async Task<Customer?> LoadDetailAsync(KemraDbContext db, int id, CancellationToken cancellationToken)
    {
        return await db.Customers.AsNoTracking()
            .Include(c => c.Contacts).Include(c => c.Addresses)
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
    }

    private static CustomerDetailDto ToDetailDto(Customer customer, IReadOnlyList<string>? duplicateWarnings = null) => new(
        customer.Id, customer.DisplayName, customer.Status, FormatTag(customer.RowVersion),
        customer.CreatedAt, customer.UpdatedAt,
        customer.Contacts.OrderBy(k => k.Channel).ThenBy(k => k.Id).Select(k => ToContactDto(k)).ToList(),
        customer.Addresses.OrderBy(a => a.Kind).ThenBy(a => a.Id).Select(ToAddressDto).ToList(),
        duplicateWarnings ?? []);

    private static CustomerContactDto ToContactDto(CustomerContact k, IReadOnlyList<string>? duplicateWarnings = null) => new(
        k.Id, k.Channel, k.Label, k.DisplayValue, k.NormalizedValue, k.IsPrimary,
        k.VerificationStatus, k.VerifiedAt, k.Status, FormatTag(k.RowVersion), k.CreatedAt, k.UpdatedAt,
        duplicateWarnings ?? []);

    private static CustomerAddressDto ToAddressDto(CustomerAddress a) => new(
        a.Id, a.Kind, a.AddressLine1, a.AddressLine2, a.City, a.Region, a.PostalCode, a.Country,
        a.IsDefault, FormatTag(a.RowVersion), a.CreatedAt, a.UpdatedAt);

    /// <summary>
    /// F-06: non-blocking duplicate warnings (generic text only, no other
    /// party's contact details). Duplicate unverified emails and shared
    /// phones are allowed; warnings never block the save.
    /// </summary>
    private static async Task<IReadOnlyList<string>> ComputeDuplicateWarningsAsync(
        KemraDbContext db, IReadOnlyList<ValidatedContact> contacts, CancellationToken cancellationToken)
    {
        var warnings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var contact in contacts)
        {
            var inPayloadDuplicate = contacts.Count(c =>
                string.Equals(c.Channel, contact.Channel, StringComparison.Ordinal)
                && string.Equals(c.NormalizedValue, contact.NormalizedValue, StringComparison.Ordinal)) > 1;
            var existingDuplicate = await db.CustomerContacts.AsNoTracking().AnyAsync(k =>
                k.Channel == contact.Channel && k.NormalizedValue == contact.NormalizedValue && k.Status == "Active",
                cancellationToken);
            if (inPayloadDuplicate || existingDuplicate)
            {
                warnings.Add(string.Equals(contact.Channel, "Email", StringComparison.Ordinal)
                    ? "This email address is already used by another contact."
                    : "This phone number is already used by another contact.");
            }
        }
        return warnings.ToList();
    }

    private static string FormatTag(byte[]? rowVersion) =>
        rowVersion is { Length: > 0 } ? AdminCatalogEndpoints.FormatProductTag(rowVersion) : string.Empty;

    private static void SetETag(HttpResponse response, byte[]? rowVersion)
    {
        var tag = FormatTag(rowVersion);
        if (tag.Length > 0) response.Headers.ETag = tag;
    }

    private static IResult? ValidateIfMatchSyntaxOnly(HttpRequest httpRequest)
    {
        var result = AdminCatalogEndpoints.ValidateIfMatchSyntax(httpRequest);
        return result == AdminCatalogEndpoints.IfMatchResult.Match
            ? null
            : Results.Problem(statusCode: result == AdminCatalogEndpoints.IfMatchResult.Missing ? 428 : 400,
                title: "A current ETag is required.");
    }

    private static string NormalizePhoneForSearch(string needle)
    {
        if (TryNormalizePhone(needle, out var normalized)) return normalized;
        var digits = new string(needle.Where(char.IsDigit).ToArray());
        return digits;
    }

    private static bool IsUniqueViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && sql.Number is 2601 or 2627) return true;
        }
        return false;
    }

    private static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict.", detail: detail);

    private static IResult ActorUnavailable() =>
        Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Acting administrator could not be verified.",
            detail: "The operation was not saved.");

    private static IResult SaveUnavailable() =>
        Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "The customer could not be saved.",
            detail: "The customer store is unavailable.");

    private static IResult GenericChallengeFailure() =>
        Results.Problem(statusCode: StatusCodes.Status400BadRequest,
            title: "Verification could not be completed.");
}
