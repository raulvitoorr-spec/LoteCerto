using LoteCerto.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

internal static class StockEndpoints
{
    public static void MapStockEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api");
        api.MapGet("/lots", ListLots).WithTags("Lotes");
        api.MapGet("/summary", GetSummary).WithTags("Operação");
        api.MapGet("/reservations", ListReservations).WithTags("Reservas");
        api.MapGet("/reservations/{id:guid}", GetReservation).WithTags("Reservas");
        api.MapPost("/reservations", Reserve)
            .RequireRateLimiting("writes").WithTags("Reservas")
            .Produces<Reservation>(201).Produces<Reservation>(200)
            .ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        api.MapPost("/reservations/{id:guid}/collect", Collect)
            .RequireRateLimiting("writes").WithTags("Reservas")
            .Produces(204).ProducesProblem(404).ProducesProblem(409);
    }

    private static async Task<IResult> ListLots(string? sku, string? tone, string? caliber, string? batch,
        int? page, StockDb db, CancellationToken ct)
    {
        if (new[] { sku, tone, caliber, batch }.Any(s => s?.Length > 32) || page is < 1 or > 10000)
            return Problem(400, "Filtro ou página inválida.");

        var query = db.Lots.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(sku))
            query = query.Where(lot => lot.Sku == Normalize(sku));
        if (!string.IsNullOrWhiteSpace(tone))
            query = query.Where(lot => lot.Tone == Normalize(tone));
        if (!string.IsNullOrWhiteSpace(caliber))
            query = query.Where(lot => lot.Caliber == Normalize(caliber));
        if (!string.IsNullOrWhiteSpace(batch))
            query = query.Where(lot => lot.Batch == Normalize(batch));

        var lots = await query.OrderBy(lot => lot.Sku).ThenBy(lot => lot.Batch)
            .Skip(((page ?? 1) - 1) * 50).Take(50).ToListAsync(ct);
        return Results.Ok(lots);
    }

    private static string Normalize(string text) => text.Trim().ToUpperInvariant();

    private static async Task<IResult> GetSummary(StockDb db, CancellationToken ct)
    {
        var lots = await db.Lots.CountAsync(ct);
        var available = await db.Lots.SumAsync(lot => (long)lot.AvailableBoxes, ct);
        var pending = await db.Outbox.CountAsync(x => x.PublishedAt == null, ct);
        var picking = await db.PickingTasks.CountAsync(task =>
            db.Reservations.Any(r => r.Id == task.Id && r.CollectedAt == null), ct);
        return Results.Ok(new { lots, available, pending, picking });
    }

    private static IQueryable<ReservationView> Views(StockDb db) =>
        from reservation in db.Reservations.AsNoTracking()
        join lot in db.Lots on reservation.LotId equals lot.Id
        join task in db.PickingTasks on reservation.Id equals task.Id into tasks
        from task in tasks.DefaultIfEmpty()
        select new ReservationView
        {
            Id = reservation.Id,
            OrderNumber = reservation.OrderNumber,
            Sku = lot.Sku,
            Batch = lot.Batch,
            Boxes = reservation.Boxes,
            Location = task == null ? null : task.Location,
            CreatedAt = reservation.CreatedAt,
            Status = reservation.CollectedAt != null ? "collected" : task != null ? "ready" : "queued"
        };

    private static async Task<IResult> ListReservations(StockDb db, CancellationToken ct) =>
        Results.Ok(await Views(db).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Take(30).ToListAsync(ct));

    private static async Task<IResult> GetReservation(Guid id, StockDb db, CancellationToken ct) =>
        await Views(db).SingleOrDefaultAsync(x => x.Id == id, ct) is { } view
            ? Results.Ok(view)
            : Problem(404, "Reserva não encontrada.");

    private static async Task<IResult> Reserve([FromHeader(Name = "Idempotency-Key")] Guid? key,
        ReserveRequest request, ReservationService service, ILogger<ReservationService> logger, CancellationToken ct)
    {
        var result = await service.ReserveAsync(key.GetValueOrDefault(), request, ct);
        if (result.Outcome == ReserveOutcome.Created)
            logger.LogInformation("Reserva {ReservationId} criada para o lote {LotId}", key, request.LotId);

        return result.Outcome switch
        {
            ReserveOutcome.Created => Results.Created($"/api/reservations/{key}", result.Reservation),
            ReserveOutcome.Replayed => Results.Ok(result.Reservation),
            ReserveOutcome.Invalid => Problem(400, "Informe lote, caixas (mínimo 1), pedido válido e Idempotency-Key (UUID)."),
            ReserveOutcome.KeyConflict => Problem(409, "A chave já foi utilizada para uma reserva diferente."),
            ReserveOutcome.LotMissing => Problem(404, "Lote não encontrado."),
            ReserveOutcome.InsufficientStock => Problem(409, "O lote não tem caixas suficientes."),
            _ => throw new InvalidOperationException("Resultado desconhecido.")
        };
    }

    private static async Task<IResult> Collect(Guid id, StockDb db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var updated = await db.Reservations
            .Where(r => r.Id == id && r.CollectedAt == null && db.PickingTasks.Any(task => task.Id == id))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.CollectedAt, now), ct);

        if (updated == 1)
            return Results.NoContent();

        var reservation = await db.Reservations.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (reservation is null)
            return Problem(404, "Reserva não encontrada.");

        return reservation.CollectedAt is not null
            ? Results.NoContent()
            : Problem(409, "A expedição ainda não recebeu a tarefa de separação.");
    }

    private static IResult Problem(int status, string title) => Results.Problem(statusCode: status, title: title);

    private sealed record ReservationView
    {
        public Guid Id { get; init; }
        public required string OrderNumber { get; init; }
        public required string Sku { get; init; }
        public required string Batch { get; init; }
        public int Boxes { get; init; }
        public string? Location { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public required string Status { get; init; }
    }
}

