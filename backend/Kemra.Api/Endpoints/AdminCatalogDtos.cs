namespace Kemra.Api.Endpoints;

/// <summary>
/// Admin category list item. Limited to the fields the current flat admin category model
/// needs, including the on-site visibility flag. Unrelated columns and EF entities are
/// never returned. ParentId is intentionally omitted: the current admin model is flat.
/// </summary>
public sealed record AdminCategoryListItemDto(
    int Id,
    string Slug,
    string Name,
    int Position,
    bool IsVisible,
    bool IsComingSoon);

/// <summary>
/// Create payload for an admin category. Only fields the flat admin model owns are exposed.
/// Id is assigned by the server and ParentId is omitted because this model is flat.
/// Nullable booleans let the server apply the model defaults instead of treating an omitted
/// flag as an explicit false.
/// </summary>
public sealed record AdminCreateCategoryRequest(
    string? Slug,
    string? Name,
    int Position,
    bool? IsVisible,
    bool? IsComingSoon);

/// <summary>
/// Full-replacement payload for PUT. Only the five writable flat fields are exposed, with no
/// Id, ParentId or EF entity. Nullable booleans force the client to state both flags; a missing
/// flag is a validation error rather than an implicit false.
/// </summary>
public sealed record AdminUpdateCategoryRequest(
    string? Slug,
    string? Name,
    int Position,
    bool? IsVisible,
    bool? IsComingSoon);

/// <summary>Validated, normalised values passed to the EF entity. Never bound from JSON.</summary>
public sealed record AdminCategoryCreateValues(
    string Slug,
    string Name,
    int Position,
    bool IsVisible,
    bool IsComingSoon);

/// <summary>
/// Admin collection list item. Limited to the fields of the current flat collection model;
/// no EF entity, product links or server-only state is returned.
/// </summary>
public sealed record AdminCollectionListItemDto(
    int Id,
    string Slug,
    string Name,
    bool NavigationEnabled,
    bool HomeEnabled,
    int Position);

/// <summary>
/// Create payload for an admin collection. Id is assigned by the server. Nullable flags let
/// the server apply the model defaults (both true) instead of treating an omitted flag as false.
/// </summary>
public sealed record AdminCreateCollectionRequest(
    string? Slug,
    string? Name,
    int Position,
    bool? NavigationEnabled,
    bool? HomeEnabled);

/// <summary>
/// Full-replacement payload for PUT. Both flags must be present so a missing JSON property is
/// a validation error rather than an implicit false. No Id or EF entity is accepted.
/// </summary>
public sealed record AdminUpdateCollectionRequest(
    string? Slug,
    string? Name,
    int Position,
    bool? NavigationEnabled,
    bool? HomeEnabled);

/// <summary>Validated, normalised collection values. Never bound from JSON.</summary>
public sealed record AdminCollectionValues(
    string Slug,
    string Name,
    int Position,
    bool NavigationEnabled,
    bool HomeEnabled);
