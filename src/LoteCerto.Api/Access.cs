using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

internal sealed class StockAccess
{
    public bool Enabled { get; }
    public bool AllowHttp { get; }
    private readonly PasswordHasher<string> hasher = new();
    private readonly Dictionary<string, string> accounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? unknownAccountHash;

    public StockAccess(IConfiguration config)
    {
        Enabled = config.GetValue<bool>("StockAccess:Enabled");
        AllowHttp = config.GetValue<bool>("StockAccess:AllowHttp");
        if (!Enabled) return;

        var operatorPassword = config["StockAccess:OperatorPassword"];
        var pickerPassword = config["StockAccess:PickerPassword"];
        if (operatorPassword is null or { Length: < 12 or > 128 } ||
            pickerPassword is null or { Length: < 12 or > 128 } ||
            operatorPassword == pickerPassword)
            throw new InvalidOperationException("Configure senhas diferentes de 12 a 128 caracteres para estoque e expedição.");

        accounts.Add("estoque", hasher.HashPassword("estoque", operatorPassword));
        accounts.Add("expedicao", hasher.HashPassword("expedicao", pickerPassword));
        unknownAccountHash = hasher.HashPassword("", Guid.NewGuid().ToString());
    }

    public bool Authenticate(string account, string password)
    {
        var known = accounts.TryGetValue(account, out var hash);
        var result = hasher.VerifyHashedPassword(account, hash ?? unknownAccountHash!, password);
        return known && result != PasswordVerificationResult.Failed;
    }
}

internal static class AccessEndpoints
{
    public static void ConfigureAccess(this WebApplicationBuilder builder, StockAccess access)
    {
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "LoteCerto.Session";
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = access.AllowHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
                options.SlidingExpiration = false;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = 401;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = 403;
                    return Task.CompletedTask;
                };
            });
        builder.Services.AddAuthorization(options =>
        {
            if (!access.Enabled)
            {
                foreach (var name in new[] { "read", "stock", "picking" })
                    options.AddPolicy(name, policy => policy.RequireAssertion(_ => true));
                return;
            }

            options.AddPolicy("read", policy => policy.RequireAuthenticatedUser());
            options.AddPolicy("stock", policy => policy.RequireRole("estoque"));
            options.AddPolicy("picking", policy => policy.RequireRole("expedicao", "estoque"));
        });
        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "LoteCerto.Antiforgery";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = access.AllowHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        });
    }

    public static void MapAccessEndpoints(this WebApplication app, StockAccess access)
    {
        app.MapGet("/api/session", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var user = context.User.Identity?.Name;
            var token = access.Enabled ? antiforgery.GetAndStoreTokens(context).RequestToken : null;
            return Results.Ok(new { required = access.Enabled, user, token });
        }).WithTags("Sessão");

        app.MapPost("/api/session/login", async Task<IResult> (LoginRequest request, HttpContext context) =>
        {
            if (!access.Enabled) return Results.NotFound();

            var account = request.Account?.Trim().ToLowerInvariant();
            if (account is null or { Length: > 30 } || request.Password is null or { Length: > 128 } ||
                !access.Authenticate(account, request.Password))
                return Results.Problem(statusCode: 401, title: "Usuário ou senha inválidos.");

            var identity = new ClaimsIdentity(
                [new(ClaimTypes.Name, account), new(ClaimTypes.Role, account)],
                CookieAuthenticationDefaults.AuthenticationScheme);
            await context.SignInAsync(new ClaimsPrincipal(identity));
            return Results.NoContent();
        }).RequireRateLimiting("login").WithTags("Sessão");

        app.MapPost("/api/session/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization("read").WithTags("Sessão");
    }

    public static async Task ValidateWriteAsync(HttpContext context, RequestDelegate next)
    {
        if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path.StartsWithSegments("/api"))
        {
            var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                await Results.Problem(statusCode: 400, title: "Sessão de segurança inválida. Atualize a página.").ExecuteAsync(context);
                return;
            }
        }

        await next(context);
    }

    private sealed record LoginRequest(string? Account, string? Password);
}

