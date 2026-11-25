namespace Kemra.Api.Models;

/// <summary>A selectable value belonging to one option group of one product.</summary>
public sealed class ProductOptionValue
{
    public int Id { get; set; }

    public int ProductId { get; set; }

    public int GroupId { get; set; }

    public ProductOptionGroup Group { get; set; } = null!;

    /// <summary>Stable value, not the display label.</summary>
    public string Value { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public string? Swatch { get; set; }

    public int Position { get; set; }
}
