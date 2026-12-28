using LoteCerto.Core;
using LoteCerto.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RabbitMQ.Client;

var builder = Host.CreateApplicationBuilder(args);
var connection = builder.Configuration.GetConnectionString("Stock")
    ?? throw new InvalidOperationException("Configure ConnectionStrings__Stock.");
var broker = builder.Configuration["RabbitMq:Uri"]
    ?? throw new InvalidOperationException("Configure RabbitMq__Uri.");
builder.Services.AddDbContext<StockDb>(options => options.UseSqlServer(connection));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new ConnectionFactory { Uri = new Uri(broker), AutomaticRecoveryEnabled = false });
builder.Services.AddHostedService<OutboxPublisher>();
builder.Services.AddHostedService<PickingConsumer>();
await builder.Build().RunAsync();

