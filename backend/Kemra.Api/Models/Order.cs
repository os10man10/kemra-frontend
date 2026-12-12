namespace Kemra.Api.Models;

/// <summary>
/// Order header. Statuses are stored independently; transition rules are not part of
/// this schema slice. RowVersion detects concurrent administrative edits only.
/// </summary>
public sealed class Order
{
    public int Id { get; set; }

    public string OrderNumber { get; set; } = string.Empty;

    /// <summary>The application sets EGP as the default; the database does not constrain currencies.</summary>
    public string CurrencyCode { get; set; } = "EGP";

    public decimal Subtotal { get; set; }

    public decimal DiscountAmount { get; set; }

    /// <summary>
    /// Historical code used for the order-level discount; null when no code was applied.
    /// A snapshot only: changing or deleting the discount later never rewrites the order.
    /// </summary>
    public string? DiscountCodeSnapshot { get; set; }

    /// <summary>
    /// Discount row this order consumed at creation; null for orders without a code
    /// and for historical orders predating usage tracking. Usage restoration on
    /// cancellation keys on this id, never on the snapshot text.
    /// </summary>
    public int? DiscountId { get; set; }

    public Discount? Discount { get; set; }

    public decimal ShippingAmount { get; set; }

    public decimal TaxAmount { get; set; }

    public decimal TotalAmount { get; set; }

    public string OrderStatus { get; set; } = "New";

    public string PaymentStatus { get; set; } = "Pending";

    public string FulfillmentStatus { get; set; } = "Unfulfilled";

    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>HMAC-SHA-256 in lowercase hexadecimal; hashing logic is added by the application later.</summary>
    public string RequestHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>SQL Server rowversion concurrency token.</summary>
    public byte[]? RowVersion { get; set; }

    /// <summary>
    /// Registered customer this order is associated with (Batch 1), or null for
    /// guest/historical orders. Linking existing guest orders is deferred; the
    /// snapshot below remains the historical contact record regardless.
    /// </summary>
    public int? CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public OrderCustomerSnapshot? CustomerSnapshot { get; set; }

    public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();

    public ICollection<OrderEvent> Events { get; set; } = new List<OrderEvent>();
}
