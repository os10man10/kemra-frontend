namespace Kemra.Api.Models;

/// <summary>
/// Launch discount: a unique code applied once to the order subtotal, before shipping
/// and tax. Product/collection scopes, usage limits and advanced types are deferred.
/// Amounts and minimum are expressed in the store's current currency; no conversion.
/// </summary>
public sealed class Discount
{
    public int Id { get; set; }

    /// <summary>Uppercase-normalized by the future service; 3-20 letters, digits, '-' or '_'.</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Launch tokens: 'percentage' or 'fixed'.</summary>
    public string DiscountType { get; set; } = string.Empty;

    /// <summary>Percentage (0-100) or fixed amount in the store currency; never negative.</summary>
    public decimal Value { get; set; }

    /// <summary>Order subtotal required to use the code; zero means no minimum.</summary>
    public decimal MinimumSubtotal { get; set; }

    /// <summary>Optional calendar start date; no time of day or time zone is stored.</summary>
    public DateOnly? StartsAt { get; set; }

    /// <summary>Optional calendar end date; the whole day is inclusive in store-local time.</summary>
    public DateOnly? EndsAt { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Server-owned count of orders that consumed this code at creation. Never accepted from admin write DTOs.</summary>
    public int UsageCount { get; set; }

    /// <summary>Global redemption cap; null means unlimited. When set it must be at least 1.</summary>
    public int? MaxUsageCount { get; set; }

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }
}
