using LoteCerto.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

internal static class StockEndpoints
{
    public static void MapStockEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api");
        api.RequireAuthorization("read");
        api.MapGet("/lots", ListLots).WithTags("Lotes");
        api.MapGet("/lots/{id:guid}", async Task<IResult> (Guid id, StockDb db, CancellationToken ct) =>
            await db.Lots.AsNoTracking().SingleOrDefaultAsync(lot => lot.Id == id, ct) is { } lot
                ? Results.Ok(lot)
                : Problem(404, "Lote não encontrado.")).WithTags("Lotes");
        api.MapPost("/lots", CreateLot).RequireAuthorization("stock").RequireRateLimiting("writes").WithTags("Lotes")
            .Produces<StockLot>(201).ProducesProblem(400).ProducesProblem(409);
        api.MapStockMovements();
        api.MapGet("/summary", GetSummary).WithTags("Operação");
        api.MapGet("/reservations", ListReservations).WithTags("Reservas");
        api.MapGet("/reservations/{id:guid}", GetReservation).WithTags("Reservas");
        api.MapPost("/reservations", Reserve)
            .RequireAuthorization("stock").RequireRateLimiting("writes").WithTags("Reservas")
            .Produces<Reservation>(201).Produces<Reservation>(200)
            .ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        api.MapPost("/reservations/{id:guid}/collect", Collect)
            .RequireAuthorization("picking").RequireRateLimiting("writes").WithTags("Reservas")
            .Produces(204).ProducesProblem(404).ProducesProblem(409);
        api.MapPost("/reservations/{id:guid}/cancel", Cancel)
            .RequireAuthorization("stock").RequireRateLimiting("writes").WithTags("Reservas")
            .Produces(204).ProducesProblem(404).ProducesProblem(409);
    }

    private static async Task<IResult> CreateLot(CreateLotRequest request, StockDb db, TimeProvider clock, HttpContext context,
        CancellationToken ct)
    {
        var sku = request.Sku?.Trim().ToUpperInvariant();
        var product = request.Product?.Trim();
        var batch = request.Batch?.Trim().ToUpperInvariant();
        var tone = request.Tone?.Trim().ToUpperInvariant();
        var caliber = request.Caliber?.Trim().ToUpperInvariant();
        var location = request.Location?.Trim();
        if (sku is null or { Length: < 1 or > 32 } ||
            product is null or { Length: < 1 or > 100 } ||
            batch is null or { Length: < 1 or > 32 } ||
            tone is null or { Length: < 1 or > 16 } ||
            caliber is null or { Length: < 1 or > 16 } ||
            location is null or { Length: < 1 or > 32 } || request.Boxes < 1)
            return Problem(400, "Preencha a identificação, o endereço e a quantidade do lote.");

        var lot = new StockLot
        {
            Id = Guid.NewGuid(), Sku = sku, Product = product, Batch = batch, Tone = tone,
            Caliber = caliber, Location = location, TotalBoxes = request.Boxes, AvailableBoxes = request.Boxes,
            OpeningBoxes = request.Boxes,
            CreatedAt = clock.GetUtcNow(), CreatedBy = context.User.Identity?.Name
        };
        db.Add(lot);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (StockDb.IsDuplicate(error))
        {
            return Problem(409, "Já existe um lote com essa referência e esse número.");
        }

        return Results.Created($"/api/lots/{lot.Id}", lot);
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
            db.Reservations.Any(r => r.Id == task.Id && r.CollectedAt == null && r.CancelledAt == null), ct);
        var queued = await db.Reservations.CountAsync(r => r.CollectedAt == null && r.CancelledAt == null &&
            !db.PickingTasks.Any(task => task.Id == r.Id), ct);
        return Results.Ok(new { lots, available, pending, picking, queued });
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
            Status = reservation.CancelledAt != null ? "cancelled"
                : reservation.CollectedAt != null ? "collected" : task != null ? "ready" : "queued"
        };

    private static async Task<IResult> ListReservations(string? orderNumber, string? status, int? page,
        StockDb db, CancellationToken ct)
    {
        if (orderNumber?.Length > 40 || page is < 1 or > 10000 ||
            status is not (null or "" or "queued" or "ready" or "collected" or "cancelled"))
            return Problem(400, "Filtro ou página inválida.");

        var query = Views(db);
        if (!string.IsNullOrWhiteSpace(orderNumber))
            query = query.Where(x => x.OrderNumber == Normalize(orderNumber));
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(x => x.Status == status);
        var reservations = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip(((page ?? 1) - 1) * 30).Take(30).ToListAsync(ct);
        return Results.Ok(reservations);
    }

    private static async Task<IResult> GetReservation(Guid id, StockDb db, CancellationToken ct) =>
        await Views(db).SingleOrDefaultAsync(x => x.Id == id, ct) is { } view
            ? Results.Ok(view)
            : Problem(404, "Reserva não encontrada.");

    private static async Task<IResult> Reserve([FromHeader(Name = "Idempotency-Key")] Guid? key,
        ReserveRequest request, ReservationService service, ILogger<ReservationService> logger,
        HttpContext context, CancellationToken ct)
    {
        var result = await service.ReserveAsync(key.GetValueOrDefault(), request, ct, context.User.Identity?.Name);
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

    private static async Task<IResult> Collect(Guid id, StockDb db, TimeProvider clock, HttpContext context, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var actor = context.User.Identity?.Name;
        var updated = await db.Reservations
            .Where(r => r.Id == id && r.CollectedAt == null && r.CancelledAt == null &&
                db.PickingTasks.Any(task => task.Id == id))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.CollectedAt, now).SetProperty(r => r.CollectedBy, actor), ct);

        if (updated == 1)
            return Results.NoContent();

        var reservation = await db.Reservations.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (reservation is null)
            return Problem(404, "Reserva não encontrada.");

        return reservation.CollectedAt is not null
            ? Results.NoContent()
            : Problem(409, reservation.CancelledAt != null
                ? "Uma reserva cancelada não pode ser separada."
                : "A expedição ainda não recebeu a tarefa de separação.");
    }

    private static async Task<IResult> Cancel(Guid id, StockDb db, TimeProvider clock, HttpContext context, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        var actor = context.User.Identity?.Name;
        var updated = await db.Reservations
            .Where(r => r.Id == id && r.CollectedAt == null && r.CancelledAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.CancelledAt, now).SetProperty(r => r.CancelledBy, actor), ct);

        var reservation = await db.Reservations.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (reservation is null)
            return Problem(404, "Reserva não encontrada.");
        if (updated == 0)
            return reservation.CancelledAt is not null
                ? Results.NoContent()
                : Problem(409, "Uma reserva já separada não pode ser cancelada.");

        var restored = await db.Lots.Where(lot => lot.Id == reservation.LotId)
            .ExecuteUpdateAsync(set => set.SetProperty(lot => lot.AvailableBoxes,
                lot => lot.AvailableBoxes + reservation.Boxes), ct);
        if (restored != 1)
            throw new InvalidOperationException("O lote associado à reserva não foi encontrado.");

        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static IResult Problem(int status, string title) => Results.Problem(statusCode: status, title: title);

    private sealed record CreateLotRequest(string? Sku, string? Product, string? Batch, string? Tone,
        string? Caliber, string? Location, int Boxes);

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

