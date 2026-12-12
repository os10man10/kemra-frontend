using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Endpoints;

/// <summary>
/// Batch 1 supplier master-data admin API. Manual normalized-unique Code,
/// fail-closed party audit, parent-scoped children. No procurement or
/// financial operations in this slice.
/// </summary>
public static class SuppliersEndpoints
{
    private static readonly Regex CodePattern = new(
        @"^[A-Z0-9][A-Z0-9-_]{1,49}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EmailPattern = new(
        @"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IEndpointRouteBuilder MapSuppliersEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var suppliers = endpoints.MapAdminGroup("suppliers", AdminPermissions.SuppliersRead, AdminPermissions.SuppliersWrite);

        suppliers.MapGet("", async (
            KemraDbContext db, CancellationToken cancellationToken,
            string? search = null, bool? active = null, string? sort = null, int page = 1, int pageSize = 24) =>
        {
            var errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            if (sort is not null && sort is not ("legalName" or "createdAt"))
                errors["sort"] = ["Sort must be legalName or createdAt."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            var query = db.Suppliers.AsNoTracking().AsQueryable();
            if (active is not null) query = query.Where(s => s.IsActive == active.Value);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var needle = search.Trim();
                var codeNeedle = needle.ToUpperInvariant();
                query = query.Where(s => s.Code.Contains(codeNeedle)
                    || s.LegalName.Contains(needle)
                    || (s.DisplayName != null && s.DisplayName.Contains(needle))
                    || s.Contacts.Any(k => k.Name.Contains(needle)
                        || (k.Email != null && k.Email.Contains(needle))
                        || (k.Phone != null && k.Phone.Contains(needle))));
            }
            var total = await query.CountAsync(cancellationToken);
            var size = pageSize <= 0 ? 24 : Math.Min(pageSize, 100);
            var current = Math.Min(Math.Max(page, 1), int.MaxValue / size);
            var rows = await (sort == "legalName"
                    ? query.OrderBy(s => s.LegalName).ThenBy(s => s.Id)
                    : query.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id))
                .Skip((current - 1) * size).Take(size)
                .Select(s => new SupplierListItemDto(s.Id, s.Code, s.LegalName, s.DisplayName, s.IsActive, FormatTag(s.RowVersion), s.CreatedAt))
                .ToListAsync(cancellationToken);
            return Results.Ok(new PagedSuppliersDto(rows, current, size, total,
                size == 0 ? 0 : (int)Math.Ceiling(total / (double)size)));
        }).WithName("ListAdminSuppliers").WithTags("AdminSuppliers");

        suppliers.MapGet("/{id:int}", async (int id, KemraDbContext db, HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            var supplier = await LoadDetailAsync(db, id, cancellationToken);
            if (supplier is null) return Results.NotFound();
            SetETag(httpResponse, supplier.RowVersion);
            return Results.Ok(ToDetailDto(supplier));
        }).WithName("GetAdminSupplier").WithTags("AdminSuppliers");

        suppliers.MapPost("", async (
            CreateSupplierRequest request, KemraDbContext db, HttpContext httpContext,
            HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            if (!TryValidateSupplier(request?.Code, request?.LegalName, request?.DisplayName,
                    request?.TaxReference, request?.PaymentTermsDays, request?.PaymentTermsText,
                    out var values, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            if (await db.Suppliers.AsNoTracking().AnyAsync(s => s.Code == values!.Code, cancellationToken))
                return Conflict("A supplier with this Code already exists.");
            var warnings = await LegalNameWarningsAsync(db, values.LegalName, null, cancellationToken);
            var now = DateTimeOffset.UtcNow;
            var supplier = new Supplier
            {
                Code = values.Code, LegalName = values.LegalName, DisplayName = values.DisplayName,
                TaxReference = values.TaxReference, PaymentTermsDays = values.PaymentTermsDays,
                PaymentTermsText = values.PaymentTermsText, IsActive = true,
                CreatedAt = now, UpdatedAt = now,
            };
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            db.Suppliers.Add(supplier);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Conflict("A supplier with this Code already exists."); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "supplier.created", "Supplier", supplier.Id.ToString(),
                null, new { supplier.Code, supplier.LegalName }, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            SetETag(httpResponse, supplier.RowVersion);
            return Results.Created($"/api/v1/admin/suppliers/{supplier.Id}", ToDetailDto(supplier, warnings));
        }).WithName("CreateAdminSupplier").WithTags("AdminSuppliers");

        suppliers.MapPut("/{id:int}", async (
            int id, UpdateSupplierRequest request, KemraDbContext db, HttpContext httpContext,
            HttpRequest httpRequest, HttpResponse httpResponse, CancellationToken cancellationToken) =>
        {
            var syntaxFailure = ValidateIfMatchSyntaxOnly(httpRequest);
            if (syntaxFailure is not null) return syntaxFailure;
            if (!TryValidateSupplier(request?.Code, request?.LegalName, request?.DisplayName,
                    request?.TaxReference, request?.PaymentTermsDays, request?.PaymentTermsText,
                    out var values, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var supplier = await db.Suppliers
                .Include(s => s.Contacts).Include(s => s.Addresses)
                .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
            if (supplier is null) return Results.NotFound();
            if (AdminCatalogEndpoints.CheckIfMatch(httpRequest, supplier.RowVersion) != AdminCatalogEndpoints.IfMatchResult.Match)
                return Results.Problem(statusCode: 412, title: "The supplier changed. Reload and retry.");
            if (await db.Suppliers.AsNoTracking().AnyAsync(s => s.Code == values!.Code && s.Id != id, cancellationToken))
                return Conflict("A supplier with this Code already exists.");
            var warnings = await LegalNameWarningsAsync(db, values.LegalName, id, cancellationToken);
            var before = new { supplier.Code, supplier.LegalName };
            supplier.Code = values.Code;
            supplier.LegalName = values.LegalName;
            supplier.DisplayName = values.DisplayName;
            supplier.TaxReference = values.TaxReference;
            supplier.PaymentTermsDays = values.PaymentTermsDays;
            supplier.PaymentTermsText = values.PaymentTermsText;
            supplier.UpdatedAt = now;
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "supplier.updated", "Supplier", id.ToString(),
                before, new { supplier.Code, supplier.LegalName }, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateConcurrencyException) { return Conflict("The supplier changed. Reload and retry."); }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Conflict("A supplier with this Code already exists."); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            SetETag(httpResponse, supplier.RowVersion);
            return Results.Ok(ToDetailDto(supplier, warnings));
        }).WithName("UpdateAdminSupplier").WithTags("AdminSuppliers");

        suppliers.MapPost("/{id:int}/disable", (int id, PartyLifecycleRequest request, KemraDbContext db, HttpContext httpContext, HttpRequest httpRequest, HttpResponse httpResponse, CancellationToken ct)
            => LifecycleAsync(id, false, request, db, httpContext, httpRequest, httpResponse, ct))
            .WithName("DeactivateAdminSupplier").WithTags("AdminSuppliers");
        suppliers.MapPost("/{id:int}/enable", (int id, PartyLifecycleRequest request, KemraDbContext db, HttpContext httpContext, HttpRequest httpRequest, HttpResponse httpResponse, CancellationToken ct)
            => LifecycleAsync(id, true, request, db, httpContext, httpRequest, httpResponse, ct))
            .WithName("ReactivateAdminSupplier").WithTags("AdminSuppliers");

        suppliers.MapGet("/{id:int}/contacts", async (int id, KemraDbContext db, CancellationToken cancellationToken) =>
        {
            if (!await db.Suppliers.AsNoTracking().AnyAsync(s => s.Id == id, cancellationToken)) return Results.NotFound();
            var rows = await db.SupplierContacts.AsNoTracking()
                .Where(k => k.SupplierId == id).OrderBy(k => k.Id)
                .ToListAsync(cancellationToken);
            return Results.Ok(rows.Select(ToContactDto).ToList());
        }).WithName("ListSupplierContacts").WithTags("AdminSuppliers");

        suppliers.MapPost("/{id:int}/contacts", async (
            int id, SupplierContactRequest request, KemraDbContext db, HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateSupplierContact(request, out var values, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            if (!await db.Suppliers.AsNoTracking().AnyAsync(s => s.Id == id, cancellationToken)) return Results.NotFound();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var contact = new SupplierContact
            {
                SupplierId = id, Kind = values!.Kind, Name = values.Name,
                Email = values.Email, Phone = values.Phone, CreatedAt = now, UpdatedAt = now,
            };
            db.SupplierContacts.Add(contact);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "supplier_contact.created", "SupplierContact", contact.Id.ToString(),
                null, new { contact.Kind, maskedEmail = PartyAudit.MaskEmail(contact.Email), maskedPhone = PartyAudit.MaskPhone(contact.Phone) }, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            return Results.Created($"/api/v1/admin/suppliers/{id}/contacts/{contact.Id}", ToContactDto(contact));
        }).WithName("CreateSupplierContact").WithTags("AdminSuppliers");

        suppliers.MapPut("/{id:int}/contacts/{contactId:int}", async (
            int id, int contactId, SupplierContactRequest request, KemraDbContext db, HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateSupplierContact(request, out var values, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var contact = await db.SupplierContacts
                .FirstOrDefaultAsync(k => k.Id == contactId && k.SupplierId == id, cancellationToken);
            if (contact is null) return Results.NotFound();
            var before = new { contact.Kind };
            contact.Kind = values!.Kind;
            contact.Name = values.Name;
            contact.Email = values.Email;
            contact.Phone = values.Phone;
            contact.UpdatedAt = now;
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "supplier_contact.updated", "SupplierContact", contact.Id.ToString(),
                before, new { contact.Kind, maskedEmail = PartyAudit.MaskEmail(contact.Email), maskedPhone = PartyAudit.MaskPhone(contact.Phone) }, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            return Results.Ok(ToContactDto(contact));
        }).WithName("UpdateSupplierContact").WithTags("AdminSuppliers");

        suppliers.MapDelete("/{id:int}/contacts/{contactId:int}", async (
            int id, int contactId, KemraDbContext db, HttpContext httpContext, CancellationToken cancellationToken) =>
        {
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var contact = await db.SupplierContacts
                .FirstOrDefaultAsync(k => k.Id == contactId && k.SupplierId == id, cancellationToken);
            if (contact is null) return Results.NotFound();
            db.SupplierContacts.Remove(contact);
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "supplier_contact.deleted", "SupplierContact", contactId.ToString(),
                new { contact.Kind }, null, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            return Results.NoContent();
        }).WithName("DeleteSupplierContact").WithTags("AdminSuppliers");

        suppliers.MapGet("/{id:int}/addresses", async (int id, KemraDbContext db, CancellationToken cancellationToken) =>
        {
            if (!await db.Suppliers.AsNoTracking().AnyAsync(s => s.Id == id, cancellationToken)) return Results.NotFound();
            var rows = await db.SupplierAddresses.AsNoTracking()
                .Where(a => a.SupplierId == id).OrderBy(a => a.Kind).ThenBy(a => a.Id)
                .ToListAsync(cancellationToken);
            return Results.Ok(rows.Select(ToAddressDto).ToList());
        }).WithName("ListSupplierAddresses").WithTags("AdminSuppliers");

        suppliers.MapPost("/{id:int}/addresses", async (
            int id, SupplierAddressRequest request, KemraDbContext db, HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateSupplierAddress(request, out var values, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            if (!await db.Suppliers.AsNoTracking().AnyAsync(s => s.Id == id, cancellationToken)) return Results.NotFound();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var address = new SupplierAddress
            {
                SupplierId = id, Kind = values!.Kind, AddressLine1 = values.AddressLine1,
                AddressLine2 = values.AddressLine2, City = values.City, Region = values.Region,
                PostalCode = values.PostalCode, Country = values.Country,
                CreatedAt = now, UpdatedAt = now,
            };
            db.SupplierAddresses.Add(address);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "supplier_address.created", "SupplierAddress", address.Id.ToString(),
                null, new { address.Kind, address.City, address.Country }, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            return Results.Created($"/api/v1/admin/suppliers/{id}/addresses/{address.Id}", ToAddressDto(address));
        }).WithName("CreateSupplierAddress").WithTags("AdminSuppliers");

        suppliers.MapPut("/{id:int}/addresses/{addressId:int}", async (
            int id, int addressId, SupplierAddressRequest request, KemraDbContext db, HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (!TryValidateSupplierAddress(request, out var values, out var errors))
                return Results.ValidationProblem(errors);
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var address = await db.SupplierAddresses
                .FirstOrDefaultAsync(a => a.Id == addressId && a.SupplierId == id, cancellationToken);
            if (address is null) return Results.NotFound();
            var before = new { address.Kind, address.City };
            address.Kind = values!.Kind;
            address.AddressLine1 = values.AddressLine1;
            address.AddressLine2 = values.AddressLine2;
            address.City = values.City;
            address.Region = values.Region;
            address.PostalCode = values.PostalCode;
            address.Country = values.Country;
            address.UpdatedAt = now;
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "supplier_address.updated", "SupplierAddress", address.Id.ToString(),
                before, new { address.Kind, address.City, address.Country }, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            return Results.Ok(ToAddressDto(address));
        }).WithName("UpdateSupplierAddress").WithTags("AdminSuppliers");

        suppliers.MapDelete("/{id:int}/addresses/{addressId:int}", async (
            int id, int addressId, KemraDbContext db, HttpContext httpContext, CancellationToken cancellationToken) =>
        {
            var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
            if (actorId is null) return ActorUnavailable();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var address = await db.SupplierAddresses
                .FirstOrDefaultAsync(a => a.Id == addressId && a.SupplierId == id, cancellationToken);
            if (address is null) return Results.NotFound();
            db.SupplierAddresses.Remove(address);
            PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier, "supplier_address.deleted", "SupplierAddress", addressId.ToString(),
                new { address.Kind, address.City }, null, null, now);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return SaveUnavailable(); }
            await tx.CommitAsync(cancellationToken);
            return Results.NoContent();
        }).WithName("DeleteSupplierAddress").WithTags("AdminSuppliers");

        return endpoints;
    }

    private static async Task<IResult> LifecycleAsync(
        int id, bool activate, PartyLifecycleRequest request, KemraDbContext db,
        HttpContext httpContext, HttpRequest httpRequest, HttpResponse httpResponse,
        CancellationToken cancellationToken)
    {
        var syntaxFailure = ValidateIfMatchSyntaxOnly(httpRequest);
        if (syntaxFailure is not null) return syntaxFailure;
        if (!CustomersEndpoints.TryValidateReason(request?.Reason, out var reason, out var errors))
            return Results.ValidationProblem(errors);
        var actorId = await PartyAudit.ResolveRequiredActorIdAsync(db, httpContext, cancellationToken);
        if (actorId is null) return ActorUnavailable();
        var now = DateTimeOffset.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var supplier = await db.Suppliers
            .Include(s => s.Contacts).Include(s => s.Addresses)
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (supplier is null) return Results.NotFound();
        if (AdminCatalogEndpoints.CheckIfMatch(httpRequest, supplier.RowVersion) != AdminCatalogEndpoints.IfMatchResult.Match)
            return Results.Problem(statusCode: 412, title: "The supplier changed. Reload and retry.");
        if (supplier.IsActive == activate)
            return Conflict(activate ? "The supplier is already active." : "The supplier is already inactive.");
        var before = new { supplier.IsActive };
        supplier.IsActive = activate;
        supplier.UpdatedAt = now;
        PartyAudit.Add(db, actorId.Value, httpContext.TraceIdentifier,
            activate ? "supplier.reactivated" : "supplier.deactivated", "Supplier", id.ToString(),
            before, new { supplier.IsActive }, reason, now);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return Conflict("The supplier changed. Reload and retry."); }
        catch (DbUpdateException) { return SaveUnavailable(); }
        await tx.CommitAsync(cancellationToken);
        SetETag(httpResponse, supplier.RowVersion);
        return Results.Ok(ToDetailDto(supplier));
    }

    // ---- Validation (public for tests) ----

    public sealed record ValidatedSupplier(string Code, string LegalName, string? DisplayName,
        string? TaxReference, int? PaymentTermsDays, string? PaymentTermsText);
    public sealed record ValidatedSupplierContact(string? Kind, string Name, string? Email, string? Phone);
    public sealed record ValidatedSupplierAddress(string Kind, string AddressLine1, string? AddressLine2,
        string City, string? Region, string? PostalCode, string Country);

    public static string NormalizeSupplierCode(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

    public static bool TryValidateSupplier(
        string? code, string? legalName, string? displayName, string? taxReference,
        int? paymentTermsDays, string? paymentTermsText,
        [NotNullWhen(true)] out ValidatedSupplier? values, out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var normalizedCode = NormalizeSupplierCode(code);
        if (normalizedCode.Length == 0) errors["code"] = ["Supplier code is required."];
        else if (normalizedCode.Length > 50 || !CodePattern.IsMatch(normalizedCode))
            errors["code"] = ["Code must be 2-50 characters: letters, digits, hyphen or underscore, starting with a letter or digit."];
        var legal = legalName?.Trim();
        if (string.IsNullOrWhiteSpace(legal)) errors["legalName"] = ["Legal name is required."];
        else if (legal.Length > 200) errors["legalName"] = ["Legal name must be at most 200 characters."];
        var display = displayName?.Trim();
        if (display?.Length > 200) errors["displayName"] = ["Display name must be at most 200 characters."];
        var tax = taxReference?.Trim();
        if (tax?.Length > 50) errors["taxReference"] = ["Tax reference must be at most 50 characters."];
        if (paymentTermsDays is < 0) errors["paymentTermsDays"] = ["Payment terms days cannot be negative."];
        var terms = paymentTermsText?.Trim();
        if (terms?.Length > 200) errors["paymentTermsText"] = ["Payment terms text must be at most 200 characters."];
        if (errors.Count > 0) return false;
        values = new ValidatedSupplier(normalizedCode, legal!,
            string.IsNullOrWhiteSpace(display) ? null : display,
            string.IsNullOrWhiteSpace(tax) ? null : tax,
            paymentTermsDays, string.IsNullOrWhiteSpace(terms) ? null : terms);
        return true;
    }

    public static bool TryValidateSupplierContact(
        SupplierContactRequest? request, [NotNullWhen(true)] out ValidatedSupplierContact? values, out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        if (request is null)
        {
            errors["request"] = ["A contact payload is required."];
            return false;
        }
        var kind = request.Kind?.Trim();
        if (kind is not null && kind is not ("Primary" or "Finance" or "Operations"))
            errors["kind"] = ["Kind must be Primary, Finance, or Operations."];
        var name = request.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name)) errors["name"] = ["Contact name is required."];
        else if (name.Length > 200) errors["name"] = ["Contact name must be at most 200 characters."];
        var email = request.Email?.Trim();
        if (!string.IsNullOrWhiteSpace(email) && (email.Length > 256 || !EmailPattern.IsMatch(email)))
            errors["email"] = ["Enter a valid email address."];
        var phone = request.Phone?.Trim();
        if (phone?.Length > 64) errors["phone"] = ["Phone must be at most 64 characters."];
        if (string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(phone))
            errors["contact"] = ["At least one of email or phone is required."];
        if (errors.Count > 0) return false;
        values = new ValidatedSupplierContact(
            string.IsNullOrWhiteSpace(kind) ? null : kind, name!,
            string.IsNullOrWhiteSpace(email) ? null : email,
            string.IsNullOrWhiteSpace(phone) ? null : phone);
        return true;
    }

    public static bool TryValidateSupplierAddress(
        SupplierAddressRequest? request, [NotNullWhen(true)] out ValidatedSupplierAddress? values, out Dictionary<string, string[]> errors)
    {
        values = null;
        errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        if (request is null)
        {
            errors["request"] = ["An address payload is required."];
            return false;
        }
        var kind = request.Kind?.Trim();
        if (kind is not ("Billing" or "Shipping" or "Registered"))
            errors["kind"] = ["Kind must be Billing, Shipping, or Registered."];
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
        values = new ValidatedSupplierAddress(kind!, line1!,
            string.IsNullOrWhiteSpace(line2) ? null : line2, city!,
            string.IsNullOrWhiteSpace(region) ? null : region,
            string.IsNullOrWhiteSpace(postal) ? null : postal, country!);
        return true;
    }

    // ---- Helpers ----

    /// <summary>
    /// F-06: non-blocking duplicate legal-name warning (generic text only).
    /// Duplicate legal names are allowed; only Code is unique.
    /// </summary>
    private static async Task<IReadOnlyList<string>> LegalNameWarningsAsync(
        KemraDbContext db, string legalName, int? excludeSupplierId, CancellationToken cancellationToken)
    {
        var normalized = legalName.Trim().ToLowerInvariant();
        var duplicate = await db.Suppliers.AsNoTracking().AnyAsync(s =>
            (excludeSupplierId == null || s.Id != excludeSupplierId.Value)
            && s.LegalName.ToLower() == normalized, cancellationToken);
        return duplicate ? ["Another supplier already has this legal name."] : [];
    }

    private static async Task<Supplier?> LoadDetailAsync(KemraDbContext db, int id, CancellationToken cancellationToken)
    {
        return await db.Suppliers.AsNoTracking()
            .Include(s => s.Contacts).Include(s => s.Addresses)
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
    }

    private static SupplierDetailDto ToDetailDto(Supplier s, IReadOnlyList<string>? duplicateWarnings = null) => new(
        s.Id, s.Code, s.LegalName, s.DisplayName, s.TaxReference, s.PaymentTermsDays, s.PaymentTermsText,
        s.IsActive, FormatTag(s.RowVersion), s.CreatedAt, s.UpdatedAt,
        s.Contacts.OrderBy(k => k.Id).Select(ToContactDto).ToList(),
        s.Addresses.OrderBy(a => a.Kind).ThenBy(a => a.Id).Select(ToAddressDto).ToList(),
        duplicateWarnings ?? []);

    private static SupplierContactDto ToContactDto(SupplierContact k) => new(
        k.Id, k.Kind, k.Name, k.Email, k.Phone, k.CreatedAt, k.UpdatedAt);

    private static SupplierAddressDto ToAddressDto(SupplierAddress a) => new(
        a.Id, a.Kind, a.AddressLine1, a.AddressLine2, a.City, a.Region, a.PostalCode, a.Country,
        a.CreatedAt, a.UpdatedAt);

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
            title: "The supplier could not be saved.",
            detail: "The supplier store is unavailable.");
}
