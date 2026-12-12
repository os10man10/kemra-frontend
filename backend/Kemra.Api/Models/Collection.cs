namespace Kemra.Api.Models;

/// <summary>Independent merchandising group, not a product category.</summary>
public sealed class Collection
{
    public int Id { get; set; }

    public string Slug { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Optional marketing description; never used as a category label.</summary>
    public string? Description { get; set; }

    public bool NavigationEnabled { get; set; } = true;

    public bool HomeEnabled { get; set; } = true;

    public int Position { get; set; }

    /// <summary>Optional collection image referencing a reusable media asset. No bytes stored here.</summary>
    public int? ImageMediaAssetId { get; set; }

    public MediaAsset? Image { get; set; }

    public ICollection<ProductCollection> ProductCollections { get; set; } = new List<ProductCollection>();

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }
}
