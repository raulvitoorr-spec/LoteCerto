using LoteCerto.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using System.Text;

namespace LoteCerto.Worker;

internal sealed class OutboxPublisher(ConnectionFactory factory, IServiceScopeFactory scopes,
    TimeProvider clock, ILogger<OutboxPublisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PublishWhileConnectedAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(error, "Publicador indisponível. Eventos pendentes permanecem no SQL Server.");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private async Task PublishWhileConnectedAsync(CancellationToken ct)
    {
        await using var connection = await factory.CreateConnectionAsync("lotecerto-outbox", ct);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), ct);
        await Broker.DeclareAsync(channel, ct);

        while (!ct.IsCancellationRequested && channel.IsOpen)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<StockDb>();
            var pending = await db.Outbox.Where(x => x.PublishedAt == null)
                .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Take(20).ToListAsync(ct);

            foreach (var item in pending)
            {
                var props = new BasicProperties
                {
                    Persistent = true, ContentType = "application/json",
                    Type = Broker.EventType, MessageId = item.Id.ToString()
                };
                await channel.BasicPublishAsync("", Broker.Queue, mandatory: true, props,
                    Encoding.UTF8.GetBytes(item.Payload), ct);
                item.PublishedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                logger.LogInformation("RabbitMQ confirmou o evento {MessageId}", item.Id);
            }

            if (pending.Count == 0)
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }
}

