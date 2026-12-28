namespace LoteCerto.Core;

public sealed class StockLot
{
    public Guid Id { get; init; }
    public required string Sku { get; init; }
    public required string Product { get; init; }
    public required string Batch { get; init; }
    public required string Tone { get; init; }
    public required string Caliber { get; init; }
    public required string Location { get; init; }
    public int TotalBoxes { get; set; }
    public int AvailableBoxes { get; set; }
    public int? OpeningBoxes { get; set; }
    public DateTimeOffset? CreatedAt { get; init; }
    public string? CreatedBy { get; init; }
}

public sealed class StockReceipt
{
    public Guid Id { get; init; }
    public Guid LotId { get; init; }
    public int Boxes { get; init; }
    public required string Reference { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string? ReceivedBy { get; init; }
}

public sealed class Reservation
{
    public Guid Id { get; init; }
    public Guid LotId { get; init; }
    public required string OrderNumber { get; init; }
    public int Boxes { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string? ReservedBy { get; init; }
    public DateTimeOffset? CollectedAt { get; set; }
    public string? CollectedBy { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public string? CancelledBy { get; set; }
}

public sealed class OutboxMessage
{
    public Guid Id { get; init; }
    public required string Payload { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? PublishedAt { get; set; }
}

public sealed class PickingTask
{
    public Guid Id { get; init; }
    public required string Location { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record ReservationCreated(Guid ReservationId, Guid LotId, string OrderNumber, int Boxes);
public sealed record ReserveRequest(Guid LotId, string? OrderNumber, int Boxes);

public enum ReserveOutcome { Created, Replayed, Invalid, KeyConflict, LotMissing, InsufficientStock }

public sealed record ReserveResult(ReserveOutcome Outcome, Reservation? Reservation = null);

