using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace LoteCerto.Core;

public sealed class ReservationService(StockDb db, TimeProvider clock)
{
    public static string? NormalizeOrder(string? input) => input?.Trim().ToUpperInvariant();

    public async Task<ReserveResult> ReserveAsync(Guid key, ReserveRequest request, CancellationToken ct, string? actor = null)
    {
        var order = NormalizeOrder(request.OrderNumber);
        if (key == Guid.Empty || request.LotId == Guid.Empty || request.Boxes < 1 ||
            order is null or { Length: < 1 or > 40 } ||
            order.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '/')))
            return new(ReserveOutcome.Invalid);

        var previous = await FindAsync(key, ct);
        if (previous is not null)
            return Compare(previous, request.LotId, order, request.Boxes);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var affected = await db.Lots
            .Where(lot => lot.Id == request.LotId && lot.AvailableBoxes >= request.Boxes)
            .ExecuteUpdateAsync(set => set.SetProperty(lot => lot.AvailableBoxes,
                lot => lot.AvailableBoxes - request.Boxes), ct);

        if (affected == 0)
        {
            await transaction.RollbackAsync(ct);
            previous = await FindAsync(key, ct);
            if (previous is not null)
                return Compare(previous, request.LotId, order, request.Boxes);

            var exists = await db.Lots.AnyAsync(lot => lot.Id == request.LotId, ct);
            return new(exists ? ReserveOutcome.InsufficientStock : ReserveOutcome.LotMissing);
        }

        var now = clock.GetUtcNow();
        var reservation = new Reservation
        {
            Id = key, LotId = request.LotId, OrderNumber = order, Boxes = request.Boxes, CreatedAt = now,
            ReservedBy = actor
        };
        var message = new ReservationCreated(key, request.LotId, order, request.Boxes);
        db.Add(reservation);
        db.Add(new OutboxMessage { Id = key, CreatedAt = now, Payload = JsonSerializer.Serialize(message) });

        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new(ReserveOutcome.Created, reservation);
        }
        catch (DbUpdateException error) when (StockDb.IsDuplicate(error))
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            previous = await FindAsync(key, ct);
            if (previous is null)
                throw;

            return Compare(previous, request.LotId, order, request.Boxes);
        }
    }

    private Task<Reservation?> FindAsync(Guid key, CancellationToken ct) =>
        db.Reservations.AsNoTracking().SingleOrDefaultAsync(r => r.Id == key, ct);

    internal static ReserveResult Compare(Reservation existing, Guid lotId, string order, int boxes) =>
        existing.LotId == lotId && existing.OrderNumber == order && existing.Boxes == boxes
            ? new(ReserveOutcome.Replayed, existing)
            : new(ReserveOutcome.KeyConflict);
}

