using RabbitMQ.Client;

namespace LoteCerto.Worker;

internal static class Broker
{
    public const string Queue = "lotecerto.picking.v1";
    public const string DeadQueue = "lotecerto.picking.dead";
    public const string EventType = "lotecerto.reservation.created.v1";

    public static async Task DeclareAsync(IChannel channel, CancellationToken ct)
    {
        await channel.QueueDeclareAsync(DeadQueue, true, false, false, cancellationToken: ct);
        await channel.QueueDeclareAsync(Queue, true, false, false, new Dictionary<string, object?>
        {
            ["x-queue-type"] = "quorum",
            ["x-delivery-limit"] = 5,
            ["x-dead-letter-exchange"] = "",
            ["x-dead-letter-routing-key"] = DeadQueue
        }, cancellationToken: ct);
    }
}

