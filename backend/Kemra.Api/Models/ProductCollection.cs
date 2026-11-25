namespace Kemra.Api.Models;

/// <summary>Join entity for products in merchandising collections.</summary>
public sealed class ProductCollection
{
    public int ProductId { get; set; }

    public Product Product { get; set; } = null!;

    public int CollectionId { get; set; }

    public Collection Collection { get; set; } = null!;
}
