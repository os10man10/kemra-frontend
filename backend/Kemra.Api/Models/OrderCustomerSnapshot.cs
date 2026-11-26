namespace Kemra.Api.Models;

/// <summary>
/// Guest customer data frozen onto the order. There is no Customers table in this slice.
/// OrderId is both the primary key and the foreign key to Orders.
/// </summary>
public sealed class OrderCustomerSnapshot
{
    public int OrderId { get; set; }

    public Order Order { get; set; } = null!;

    public string FullName { get; set; } = string.Empty;

    public string Phone { get; set; } = string.Empty;

    public string? Email { get; set; }

    public string AddressLine1 { get; set; } = string.Empty;

    public string? AddressLine2 { get; set; }

    public string City { get; set; } = string.Empty;

    public string? Region { get; set; }

    public string? PostalCode { get; set; }

    public string Country { get; set; } = string.Empty;

    public string? Notes { get; set; }
}
