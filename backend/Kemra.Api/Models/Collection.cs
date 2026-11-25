namespace Kemra.Api.Models;

/// <summary>Independent merchandising group, not a product category.</summary>
public sealed class Collection
{
    public int Id { get; set; }

    public string Slug { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public bool NavigationEnabled { get; set; } = true;

    public bool HomeEnabled { get; set; } = true;

    public int Position { get; set; }

    public ICollection<ProductCollection> ProductCollections { get; set; } = new List<ProductCollection>();
}
