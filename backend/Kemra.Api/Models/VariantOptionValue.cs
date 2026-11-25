namespace Kemra.Api.Models;

/// <summary>
/// One chosen option value in a Variant. ProductId and GroupId are repeated so composite
/// foreign keys can make cross-product or cross-group selections impossible.
/// </summary>
public sealed class VariantOptionValue
{
    public int ProductId { get; set; }

    public int VariantId { get; set; }

    public Variant Variant { get; set; } = null!;

    public int GroupId { get; set; }

    public int OptionValueId { get; set; }

    public ProductOptionValue OptionValue { get; set; } = null!;
}
