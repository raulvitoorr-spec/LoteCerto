using LoteCerto.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

internal static class StockMovements
{
    public static void MapStockMovements(this RouteGroupBuilder api)
    {
        api.MapGet("/lots/{id:guid}/history", HistoryAsync).WithTags("Lotes");
        api.MapPost("/lots/{id:guid}/receipts", ReceiveAsync)
            .RequireAuthorization("stock").RequireRateLimiting("writes").WithTags("Lotes")
            .Produces<StockReceipt>(201).Produces<StockReceipt>(200).ProducesProblem(400)
            .ProducesProblem(404).ProducesProblem(409);
    }

    private static async Task<IResult> ReceiveAsync(Guid id, [FromHeader(Name = "Idempotency-Key")] Guid? key,
        ReceiptRequest request, StockDb db, TimeProvider clock, HttpContext context, CancellationToken ct)
    {
        var reference = request.Reference?.Trim().ToUpperInvariant();
        if (key is null || key == Guid.Empty || request.Boxes < 1 || reference is null or { Length: < 1 or > 40 })
            return Problem(400, "Informe uma referência, quantidade positiva e chave de idempotência.");

        var previous = await FindReceiptAsync(db, key.Value, ct);
        if (previous is not null)
            return ResolveReplay(previous, id, reference, request.Boxes);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.Lots.Where(lot => lot.Id == id && lot.TotalBoxes <= int.MaxValue - request.Boxes)
            .ExecuteUpdateAsync(set => set
                .SetProperty(lot => lot.OpeningBoxes, lot => lot.OpeningBoxes ?? lot.TotalBoxes)
                .SetProperty(lot => lot.TotalBoxes, lot => lot.TotalBoxes + request.Boxes)
                .SetProperty(lot => lot.AvailableBoxes, lot => lot.AvailableBoxes + request.Boxes), ct);
        if (changed == 0)
        {
            await transaction.RollbackAsync(ct);
            previous = await FindReceiptAsync(db, key.Value, ct);
            if (previous is not null)
                return ResolveReplay(previous, id, reference, request.Boxes);

            return await db.Lots.AnyAsync(lot => lot.Id == id, ct)
                ? Problem(409, "A entrada ultrapassa o limite de caixas do lote.")
                : Problem(404, "Lote não encontrado.");
        }

        var receipt = new StockReceipt
        {
            Id = key.Value, LotId = id, Boxes = request.Boxes, Reference = reference, CreatedAt = clock.GetUtcNow(),
            ReceivedBy = context.User.Identity?.Name
        };
        db.Add(receipt);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (StockDb.IsDuplicate(error))
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            previous = await FindReceiptAsync(db, key.Value, ct);
            if (previous is null) throw;
            return ResolveReplay(previous, id, reference, request.Boxes);
        }

        return Results.Created($"/api/lots/{id}/history", receipt);
    }

    private static async Task<IResult> HistoryAsync(Guid id, StockDb db, CancellationToken ct)
    {
        var lot = await db.Lots.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (lot is null) return Problem(404, "Lote não encontrado.");

        var receipts = db.Receipts.AsNoTracking().Where(x => x.LotId == id);
        var reservations = db.Reservations.AsNoTracking().Where(x => x.LotId == id);
        var history = await receipts.Select(x => new
            {
                Kind = "receipt", Reference = x.Reference, Boxes = x.Boxes, At = x.CreatedAt, Id = x.Id, Actor = x.ReceivedBy
            })
            .Concat(reservations.Select(x => new
            {
                Kind = "reserved", Reference = x.OrderNumber, Boxes = -x.Boxes, At = x.CreatedAt, Id = x.Id, Actor = x.ReservedBy
            }))
            .Concat(reservations.Where(x => x.CancelledAt != null).Select(x => new
            {
                Kind = "cancelled", Reference = x.OrderNumber, Boxes = x.Boxes, At = x.CancelledAt!.Value, Id = x.Id, Actor = x.CancelledBy
            }))
            .Concat(reservations.Where(x => x.CollectedAt != null).Select(x => new
            {
                Kind = "collected", Reference = x.OrderNumber, Boxes = 0, At = x.CollectedAt!.Value, Id = x.Id, Actor = x.CollectedBy
            }))
            .OrderByDescending(x => x.At).ThenByDescending(x => x.Id).ThenBy(x => x.Kind)
            .Take(50).ToListAsync(ct);
        return Results.Ok(new
        {
            openingBoxes = lot.OpeningBoxes ?? lot.TotalBoxes, openedAt = lot.CreatedAt, openedBy = lot.CreatedBy,
            movements = history.Select(x => new { x.Kind, x.Reference, x.Boxes, x.At, x.Actor })
        });
    }

    private static Task<StockReceipt?> FindReceiptAsync(StockDb db, Guid id, CancellationToken ct) =>
        db.Receipts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);

    private static IResult ResolveReplay(StockReceipt receipt, Guid lot, string reference, int boxes) =>
        receipt.LotId == lot && receipt.Reference == reference && receipt.Boxes == boxes
            ? Results.Ok(receipt)
            : Problem(409, "A chave já foi utilizada para outra entrada.");

    private static IResult Problem(int status, string title) => Results.Problem(statusCode: status, title: title);

    private sealed record ReceiptRequest(string? Reference, int Boxes);
}

