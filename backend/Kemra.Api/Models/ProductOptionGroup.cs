namespace Kemra.Api.Models;

/// <summary>A real option group defined on a product, such as color, size or volume.</summary>
public sealed class ProductOptionGroup
{
    public int Id { get; set; }

    public int ProductId { get; set; }

    public Product Product { get; set; } = null!;

    /// <summary>Stable key used by the server; display labels are never used for hashes.</summary>
    public string Key { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public int Position { get; set; }

    public ICollection<ProductOptionValue> Values { get; set; } = new List<ProductOptionValue>();
}
