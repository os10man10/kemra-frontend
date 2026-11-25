namespace Kemra.Api.Models;

/// <summary>Independent audience property, separate from product categories.</summary>
public sealed class Audience
{
    public int Id { get; set; }

    /// <summary>Stable code: Men, Women, Children, Unisex or NotSpecified.</summary>
    public string Code { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public ICollection<Product> Products { get; set; } = new List<Product>();
}

/// <summary>Stable ids for the seeded audience rows. Do not rely on raw numbers.</summary>
public static class AudienceIds
{
    public const int Men = 1;
    public const int Women = 2;
    public const int Children = 3;
    public const int Unisex = 4;
    public const int NotSpecified = 5;
}
