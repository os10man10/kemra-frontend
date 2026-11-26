namespace Kemra.Api.Models;

/// <summary>
/// Stock movement record. Append-only is an application intent, not an EF-enforced
/// constraint. Order and admin-user references are stored as optional columns; no
/// movement rows or identities are seeded in this schema slice.
/// </summary>
public sealed class InventoryMovement
{
    public int Id { get; set; }

    public int InventoryId { get; set; }

    public Inventory Inventory { get; set; } = null!;

    public int OnHandBefore { get; set; }

    public int OnHandAfter { get; set; }

    public int ReservedBefore { get; set; }

    public int ReservedAfter { get; set; }

    /// <summary>Stable, short reason code. Display labels are not stored here.</summary>
    public string Reason { get; set; } = string.Empty;

    public string? Note { get; set; }

    /// <summary>Optional batch id for a group of movements; NULL for ordinary movements.</summary>
    public Guid? BatchId { get; set; }

    /// <summary>Optional order that caused the movement; NULL when not order-related.</summary>
    public int? OrderId { get; set; }

    public Order? Order { get; set; }

    /// <summary>Optional admin user who caused the movement; NULL for system movements.</summary>
    public int? UserId { get; set; }

    public ApplicationUser? User { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
