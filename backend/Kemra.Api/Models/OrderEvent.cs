namespace Kemra.Api.Models;

/// <summary>
/// Order lifecycle event. Intended to be appended by the application only; EF model
/// metadata alone does not enforce append-only, so no such claim is made here.
/// </summary>
public sealed class OrderEvent
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public Order Order { get; set; } = null!;

    public string EventType { get; set; } = string.Empty;

    public string? PreviousValue { get; set; }

    public string? NewValue { get; set; }

    public string? Reason { get; set; }

    public string? Note { get; set; }

    public DateTimeOffset OccurredAt { get; set; }
}
