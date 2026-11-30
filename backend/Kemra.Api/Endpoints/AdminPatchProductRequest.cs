using System.Text.Json.Serialization;

namespace Kemra.Api.Endpoints;

/// <summary>
/// JSON Merge Patch payload for <c>PATCH /api/v1/admin/catalog/products/{id}</c>.
/// Every member is <see cref="Optional{T}"/>: omitted preserves the current database value;
/// explicit JSON null clears an optional nullable field; explicit JSON null on a required
/// field (Title, Price, CategoryId, AudienceId, PublicationStatus) is rejected with 400.
/// Unknown or server-managed properties (Id, RowVersion, Source, SourceKey, EF navigations)
/// have no member and are ignored; they are never read or applied. No schema change is made.
/// </summary>
public sealed record AdminPatchProductRequest
{
    /// <summary>Patchable product title. Omitted preserves; explicit null is rejected.</summary>
    public Optional<string> Title { get; init; }

    /// <summary>Patchable category id. Omitted preserves; explicit null is rejected.</summary>
    public Optional<int> CategoryId { get; init; }

    /// <summary>Patchable audience id. Omitted preserves; explicit null is rejected.</summary>
    public Optional<int> AudienceId { get; init; }

    /// <summary>Patchable price. Omitted preserves; explicit null is rejected.</summary>
    public Optional<decimal> Price { get; init; }

    /// <summary>Patchable compare-at price. Omitted preserves; explicit null clears.</summary>
    public Optional<decimal?> CompareAtPrice { get; init; }

    /// <summary>Patchable cost per item. Omitted preserves; explicit null clears.</summary>
    public Optional<decimal?> CostPerItem { get; init; }

    /// <summary>Patchable brand. Omitted preserves; explicit null clears.</summary>
    public Optional<string> Brand { get; init; }

    /// <summary>Patchable description. Omitted preserves; explicit null clears.</summary>
    public Optional<string> Description { get; init; }

    /// <summary>Patchable SEO title. Omitted preserves; explicit null clears.</summary>
    public Optional<string> SeoTitle { get; init; }

    /// <summary>Patchable SEO description. Omitted preserves; explicit null clears.</summary>
    public Optional<string> SeoDescription { get; init; }

    /// <summary>Patchable SEO handle. Omitted preserves; explicit null clears.</summary>
    public Optional<string> SeoHandle { get; init; }

    /// <summary>Patchable publication status. Omitted preserves; explicit null is rejected.</summary>
    public Optional<string> PublicationStatus { get; init; }

    /// <summary>Patchable tags. Omitted preserves; explicit null clears.</summary>
    public Optional<string> Tags { get; init; }

    /// <summary>
    /// Binding constructor. A parameterless constructor is intentionally selected for both
    /// System.Text.Json and OpenAPI so that absent properties remain <see cref="Optional{T}.None"/>
    /// without the schema exporter serializing a constructor default through the custom converter.
    /// </summary>
    [JsonConstructor]
    public AdminPatchProductRequest()
    {
    }

    /// <summary>Convenience constructor for callers that supply only selected patch fields.</summary>
    public AdminPatchProductRequest(
        Optional<string> Title = default,
        Optional<int> CategoryId = default,
        Optional<int> AudienceId = default,
        Optional<decimal> Price = default,
        Optional<decimal?> CompareAtPrice = default,
        Optional<decimal?> CostPerItem = default,
        Optional<string> Brand = default,
        Optional<string> Description = default,
        Optional<string> SeoTitle = default,
        Optional<string> SeoDescription = default,
        Optional<string> SeoHandle = default,
        Optional<string> PublicationStatus = default,
        Optional<string> Tags = default)
    {
        this.Title = Title;
        this.CategoryId = CategoryId;
        this.AudienceId = AudienceId;
        this.Price = Price;
        this.CompareAtPrice = CompareAtPrice;
        this.CostPerItem = CostPerItem;
        this.Brand = Brand;
        this.Description = Description;
        this.SeoTitle = SeoTitle;
        this.SeoDescription = SeoDescription;
        this.SeoHandle = SeoHandle;
        this.PublicationStatus = PublicationStatus;
        this.Tags = Tags;
    }
}
