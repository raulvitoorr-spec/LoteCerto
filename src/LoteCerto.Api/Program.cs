using System.Threading.RateLimiting;
using LoteCerto.Core;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration.GetConnectionString("Stock")
    ?? throw new InvalidOperationException("Configure ConnectionStrings__Stock.");
builder.Services.AddDbContext<StockDb>(options => options.UseSqlServer(connection));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<ReservationService>();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddCheck<SqlHealth>("sql", tags: ["ready"]);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("writes", limiter =>
    {
        limiter.PermitLimit = 120;
        limiter.Window = TimeSpan.FromMinutes(1);
    });
});

var app = builder.Build();
if (app.Configuration.GetValue("Stock:ApplyMigrations", true))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<StockDb>().Database.MigrateAsync();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.MapOpenApi();
app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "LoteCerto v1"));
app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = item => item.Tags.Contains("ready") });
app.MapStockEndpoints();
await app.RunAsync();

internal sealed class SqlHealth(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var stock = scope.ServiceProvider.GetRequiredService<StockDb>();
        return await stock.Database.CanConnectAsync(ct)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("SQL Server indisponível.");
    }
}

