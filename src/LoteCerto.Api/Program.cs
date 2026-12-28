using System.Threading.RateLimiting;
using System.Net;
using LoteCerto.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

if (args is ["--hash-password"])
{
    if (!Console.IsInputRedirected)
        Console.Error.Write("Digite a senha (entrada oculta): ");
    var password = Console.IsInputRedirected ? Console.ReadLine() : ReadHiddenPassword();
    if (password is null or { Length: < 12 or > 128 })
    {
        Console.Error.WriteLine("Use uma senha de 12 a 128 caracteres.");
        return 1;
    }
    Console.WriteLine(new PasswordHasher<string>().HashPassword("", password));
    return 0;
}

if (args is ["--check-live"])
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
    try
    {
        using var response = await client.GetAsync("http://127.0.0.1:8080/health/live");
        return response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (HttpRequestException)
    {
        return 1;
    }
    catch (TaskCanceledException)
    {
        return 1;
    }
}

var builder = WebApplication.CreateBuilder(args);
var access = new StockAccess(builder.Configuration);
builder.ConfigureAccess(access);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 64 * 1024);
var proxy = builder.Configuration["StockAccess:TrustedProxy"];
if (!string.IsNullOrWhiteSpace(proxy))
{
    if (!IPAddress.TryParse(proxy, out var address))
        throw new InvalidOperationException("StockAccess__TrustedProxy exige um endereço IP.");
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
        options.KnownProxies.Add(address);
    });
}
var keyPath = builder.Configuration["StockAccess:KeyPath"];
if (access.Enabled && !string.IsNullOrWhiteSpace(keyPath))
    builder.Services.AddDataProtection().SetApplicationName("LoteCerto")
        .PersistKeysToFileSystem(new DirectoryInfo(keyPath));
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
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 8,
            Window = TimeSpan.FromMinutes(5)
        }));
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

if (!string.IsNullOrWhiteSpace(proxy))
    app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (access.Enabled && !access.AllowHttp)
    app.Use(async (context, next) =>
    {
        var internalLive = context.Request.Path == "/health/live" &&
            context.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote.MapToIPv4());
        if (!context.Request.IsHttps && !internalLive)
        {
            await Results.Problem(statusCode: 400, title: "Acesse o LoteCerto por HTTPS.").ExecuteAsync(context);
            return;
        }
        await next(context);
    });
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
if (access.Enabled)
    app.Use(AccessEndpoints.ValidateWriteAsync);
app.MapOpenApi();
app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "LoteCerto v1"));
app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = item => item.Tags.Contains("ready") });
app.MapAccessEndpoints(access);
app.MapStockEndpoints();
await app.RunAsync();
return 0;

static string ReadHiddenPassword()
{
    var password = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.Error.WriteLine();
            return password.ToString();
        }
        if (key.Key == ConsoleKey.Backspace && password.Length > 0)
            password.Length--;
        if (!char.IsControl(key.KeyChar) && password.Length < 129)
            password.Append(key.KeyChar);
    }
}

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

