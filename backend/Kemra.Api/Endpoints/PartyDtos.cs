namespace Kemra.Api.Endpoints;

// ---- Customers ----

public sealed record CustomerContactInputDto(
    string? Channel,
    string? Label,
    string? DisplayValue,
    bool IsPrimary,
    // Protected fields: accepted by the binder only so their presence can be
    // rejected explicitly (400). Verification state is server-owned.
    string? VerificationStatus = null,
    DateTimeOffset? VerifiedAt = null);

public sealed record CreateCustomerRequest(
    string? DisplayName,
    IReadOnlyList<CustomerContactInputDto>? Contacts);

public sealed record UpdateCustomerRequest(string? DisplayName);

public sealed record CustomerContactRequest(
    string? Channel,
    string? Label,
    string? DisplayValue,
    bool IsPrimary,
    string? VerificationStatus = null,
    DateTimeOffset? VerifiedAt = null);

public sealed record CustomerAddressRequest(
    string? Kind,
    string? AddressLine1,
    string? AddressLine2,
    string? City,
    string? Region,
    string? PostalCode,
    string? Country,
    bool IsDefault);

public sealed record PartyLifecycleRequest(string? Reason);

public sealed record IssueChallengeRequest(string? Reason);

public sealed record CompleteChallengeRequest(Guid ChallengeId, string? Code);

public sealed record CustomerContactDto(
    int Id,
    string Channel,
    string? Label,
    string DisplayValue,
    string NormalizedValue,
    bool IsPrimary,
    string VerificationStatus,
    DateTimeOffset? VerifiedAt,
    string Status,
    string ETag,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string> DuplicateWarnings);

public sealed record CustomerAddressDto(
    int Id,
    string Kind,
    string AddressLine1,
    string? AddressLine2,
    string City,
    string? Region,
    string? PostalCode,
    string Country,
    bool IsDefault,
    string ETag,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CustomerListItemDto(
    int Id,
    string DisplayName,
    string Status,
    string? PrimaryEmail,
    string? PrimaryPhone,
    int ContactCount,
    string ETag,
    DateTimeOffset CreatedAt);

public sealed record CustomerDetailDto(
    int Id,
    string DisplayName,
    string Status,
    string ETag,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<CustomerContactDto> Contacts,
    IReadOnlyList<CustomerAddressDto> Addresses,
    IReadOnlyList<string> DuplicateWarnings);

public sealed record PagedCustomersDto(
    IReadOnlyList<CustomerListItemDto> Items, int Page, int PageSize, int Total, int TotalPages);

public sealed record CustomerOrderSummaryDto(
    int Id,
    string OrderNumber,
    string OrderStatus,
    string PaymentStatus,
    string FulfillmentStatus,
    decimal TotalAmount,
    string CurrencyCode,
    DateTimeOffset CreatedAt);

public sealed record PagedCustomerOrdersDto(
    IReadOnlyList<CustomerOrderSummaryDto> Items, int Page, int PageSize, int Total, int TotalPages);

public sealed record LinkSuggestionDto(
    int OrderId,
    string OrderNumber,
    DateTimeOffset CreatedAt,
    string MatchedChannel,
    string? SnapshotName,
    string MaskedSnapshotContact);

public sealed record IssuedChallengeDto(Guid ChallengeId, string Code, DateTimeOffset ExpiresAt);

// ---- Suppliers ----

public sealed record SupplierContactRequest(
    string? Kind,
    string? Name,
    string? Email,
    string? Phone);

public sealed record SupplierAddressRequest(
    string? Kind,
    string? AddressLine1,
    string? AddressLine2,
    string? City,
    string? Region,
    string? PostalCode,
    string? Country);

public sealed record CreateSupplierRequest(
    string? Code,
    string? LegalName,
    string? DisplayName,
    string? TaxReference,
    int? PaymentTermsDays,
    string? PaymentTermsText);

public sealed record UpdateSupplierRequest(
    string? Code,
    string? LegalName,
    string? DisplayName,
    string? TaxReference,
    int? PaymentTermsDays,
    string? PaymentTermsText);

public sealed record SupplierContactDto(
    int Id, string? Kind, string Name, string? Email, string? Phone,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record SupplierAddressDto(
    int Id, string Kind, string AddressLine1, string? AddressLine2, string City,
    string? Region, string? PostalCode, string Country,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record SupplierListItemDto(
    int Id, string Code, string LegalName, string? DisplayName, bool IsActive,
    string ETag, DateTimeOffset CreatedAt);

public sealed record SupplierDetailDto(
    int Id, string Code, string LegalName, string? DisplayName, string? TaxReference,
    int? PaymentTermsDays, string? PaymentTermsText, bool IsActive, string ETag,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    IReadOnlyList<SupplierContactDto> Contacts,
    IReadOnlyList<SupplierAddressDto> Addresses,
    IReadOnlyList<string> DuplicateWarnings);

public sealed record PagedSuppliersDto(
    IReadOnlyList<SupplierListItemDto> Items, int Page, int PageSize, int Total, int TotalPages);
