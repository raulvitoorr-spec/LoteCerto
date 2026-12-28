using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

internal sealed class StockAccess
{
    public bool Enabled { get; }
    public bool AllowHttp { get; }
    private readonly PasswordHasher<string> hasher = new();
    private readonly Dictionary<string, Account> accounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? unknownAccountHash;

    public StockAccess(IConfiguration config)
    {
        Enabled = config.GetValue<bool>("StockAccess:Enabled");
        AllowHttp = config.GetValue<bool>("StockAccess:AllowHttp");
        if (!Enabled) return;

        var accountJson = config["StockAccess:AccountsJson"];
        if (!string.IsNullOrWhiteSpace(accountJson))
        {
            var configured = JsonSerializer.Deserialize<ConfiguredAccount[]>(accountJson, JsonSerializerOptions.Web);
            if (configured is null or { Length: 0 or > 200 })
                throw new InvalidOperationException("Configure de 1 a 200 contas individuais.");
            foreach (var entry in configured)
                AddAccount(entry.Username, entry.Role, entry.PasswordHash);
            if (!accounts.Values.Any(account => account.Role == "estoque"))
                throw new InvalidOperationException("Configure pelo menos uma conta com perfil de estoque.");
            unknownAccountHash = hasher.HashPassword("", Guid.NewGuid().ToString());
            return;
        }

        var operatorPassword = config["StockAccess:OperatorPassword"];
        var pickerPassword = config["StockAccess:PickerPassword"];
        if (operatorPassword is null or { Length: < 12 or > 128 } ||
            pickerPassword is null or { Length: < 12 or > 128 } ||
            operatorPassword == pickerPassword)
            throw new InvalidOperationException("Configure senhas diferentes de 12 a 128 caracteres para estoque e expedição.");

        AddAccount("estoque", "estoque", hasher.HashPassword("estoque", operatorPassword));
        AddAccount("expedicao", "expedicao", hasher.HashPassword("expedicao", pickerPassword));
        unknownAccountHash = hasher.HashPassword("", Guid.NewGuid().ToString());
    }

    public Account? Authenticate(string username, string password)
    {
        var account = Find(username);
        var result = hasher.VerifyHashedPassword(username, account?.PasswordHash ?? unknownAccountHash!, password);
        return result != PasswordVerificationResult.Failed ? account : null;
    }

    public Account? Find(string username) => accounts.GetValueOrDefault(username);

    private void AddAccount(string? username, string? role, string? hash)
    {
        username = username?.Trim().ToLowerInvariant();
        if (username is null or { Length: < 2 or > 30 } ||
            username.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_')) ||
            role is not ("estoque" or "expedicao") || hash is null or { Length: < 60 or > 256 } ||
            !Convert.TryFromBase64String(hash, new byte[192], out _))
            throw new InvalidOperationException("Conta inválida. Use um nome válido, um perfil permitido e um hash do LoteCerto.");

        var stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash)));
        if (!accounts.TryAdd(username, new Account(role, hash, stamp)))
            throw new InvalidOperationException("Cada conta do LoteCerto precisa ter um nome único.");
    }

    public sealed record Account(string Role, string PasswordHash, string Stamp);
    private sealed record ConfiguredAccount(string? Username, string? Role, string? PasswordHash);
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
                options.Events.OnValidatePrincipal = async context =>
                {
                    var identity = context.Principal;
                    var name = identity?.Identity?.Name;
                    var account = name is null || !access.Enabled ? null : access.Find(name);
                    if (identity is null || account is null || account.Role != identity.FindFirstValue(ClaimTypes.Role) ||
                        account.Stamp != identity.FindFirstValue("credential_version"))
                    {
                        context.RejectPrincipal();
                        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    }
                };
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
            return Results.Ok(new { required = access.Enabled, user, role = context.User.FindFirstValue(ClaimTypes.Role), token });
        }).WithTags("Sessão");

        app.MapPost("/api/session/login", async Task<IResult> (LoginRequest request, HttpContext context) =>
        {
            if (!access.Enabled) return Results.NotFound();

            var account = request.Account?.Trim().ToLowerInvariant();
            if (account is null or { Length: > 30 } || request.Password is null or { Length: > 128 } ||
                access.Authenticate(account, request.Password) is not { } authenticated)
                return Results.Problem(statusCode: 401, title: "Usuário ou senha inválidos.");

            var identity = new ClaimsIdentity(
                [new(ClaimTypes.Name, account), new(ClaimTypes.Role, authenticated.Role),
                    new("credential_version", authenticated.Stamp)],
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

