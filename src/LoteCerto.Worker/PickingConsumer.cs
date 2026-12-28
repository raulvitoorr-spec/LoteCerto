using System.Text.Json;
using LoteCerto.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace LoteCerto.Worker;

internal sealed class PickingConsumer(ConnectionFactory factory, IServiceScopeFactory scopes,
    TimeProvider clock, ILogger<PickingConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeWhileConnectedAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(error, "Consumidor indisponível. Reconectando ao RabbitMQ.");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private async Task ConsumeWhileConnectedAsync(CancellationToken ct)
    {
        await using var connection = await factory.CreateConnectionAsync("lotecerto-picking", ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        await Broker.DeclareAsync(channel, ct);
        await channel.BasicQosAsync(0, 1, false, ct);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => ProcessAsync(channel, delivery, ct);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        consumer.UnregisteredAsync += (_, _) =>
        {
            stopped.TrySetResult();
            return Task.CompletedTask;
        };
        await channel.BasicConsumeAsync(Broker.Queue, autoAck: false, consumer, cancellationToken: ct);

        while (!ct.IsCancellationRequested && channel.IsOpen && !stopped.Task.IsCompleted)
            await Task.WhenAny(stopped.Task, Task.Delay(TimeSpan.FromSeconds(1), ct));
    }

    private async Task ProcessAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken ct)
    {
        try
        {
            var message = JsonSerializer.Deserialize<ReservationCreated>(delivery.Body.Span);
            if (message is null || delivery.BasicProperties.Type != Broker.EventType ||
                !Guid.TryParse(delivery.BasicProperties.MessageId, out var id) || id != message.ReservationId)
                throw new JsonException("Envelope de evento inválido.");

            await CreatePickingTaskAsync(message, ct);
        }
        catch (JsonException error)
        {
            logger.LogWarning(error, "Evento inválido {MessageId}; encaminhando para a DLQ.", delivery.BasicProperties.MessageId);
            await channel.BasicNackAsync(delivery.DeliveryTag, false, requeue: false, ct);
            return;
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Falha ao processar {MessageId}; solicitando nova entrega.", delivery.BasicProperties.MessageId);
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            await channel.BasicNackAsync(delivery.DeliveryTag, false, requeue: true, ct);
            return;
        }

        await channel.BasicAckAsync(delivery.DeliveryTag, false, ct);
    }

    private async Task CreatePickingTaskAsync(ReservationCreated message, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StockDb>();
        if (await db.PickingTasks.AnyAsync(x => x.Id == message.ReservationId, ct))
            return;

        var location = await (from reservation in db.Reservations
            join lot in db.Lots on reservation.LotId equals lot.Id
            where reservation.Id == message.ReservationId && reservation.LotId == message.LotId &&
                reservation.OrderNumber == message.OrderNumber && reservation.Boxes == message.Boxes
            select lot.Location).SingleOrDefaultAsync(ct)
            ?? throw new JsonException("Evento incompatível com a reserva registrada.");

        db.Add(new PickingTask { Id = message.ReservationId, Location = location, CreatedAt = clock.GetUtcNow() });
        try
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Tarefa de separação criada para a reserva {ReservationId}", message.ReservationId);
        }
        catch (DbUpdateException error) when (StockDb.IsDuplicate(error))
        {
            logger.LogDebug("Evento {ReservationId} já processado por outro consumidor.", message.ReservationId);
        }
    }
}

