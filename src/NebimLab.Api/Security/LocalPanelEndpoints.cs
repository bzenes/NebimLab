using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using NebimLab.Api.Errors;

namespace NebimLab.Api.Security;

internal static class LocalPanelEndpoints
{
    private const string AuthPath = "/api/panel/auth";

    internal static void MapLocalPanel(this WebApplication app)
    {
        var panel = app.MapGroup("/api/panel").ExcludeFromDescription();
        panel.MapGet("/session", async (HttpContext context, IAuthorizationService authorization) =>
        {
            var writeAccess = await authorization.AuthorizeAsync(context.User, ApiSecurity.CatalogWrite);
            var stockAccess = await authorization.AuthorizeAsync(context.User, ApiSecurity.StockManage);
            var orderRead = await authorization.AuthorizeAsync(context.User, ApiSecurity.OrderRead);
            var orderPlace = await authorization.AuthorizeAsync(context.User, ApiSecurity.OrderPlace);
            var orderFulfill = await authorization.AuthorizeAsync(context.User, ApiSecurity.OrderFulfill);
            return Results.Ok(new
            {
                CanWrite = writeAccess.Succeeded,
                CanManageStock = stockAccess.Succeeded,
                CanReadOrders = orderRead.Succeeded,
                CanPlaceOrders = orderPlace.Succeeded,
                CanFulfillOrders = orderFulfill.Succeeded,
                UserName = context.User.Identity?.Name
            });
        }).RequireAuthorization(ApiSecurity.CatalogRead);

        var admin = panel.MapGroup("/admin").RequireAuthorization(policy => policy
            .RequireAuthenticatedUser().RequireRole(ApiSecurity.Admin)
            .RequireAssertion(c => c.User.Identity?.AuthenticationType == LocalPanelAccess.CookieScheme));
        admin.MapGet("/users", async (LocalPanelAccounts accounts, CancellationToken token) =>
            (await accounts.ReadAsync(token)).Select(a => new { a.UserName, a.Role }));
        admin.MapPost("/users", (AccountInput input, HttpContext context, LocalPanelAccounts accounts,
            CancellationToken token) => ChangeUser(input.UserName, input, true, context, accounts, token));
        admin.MapPut("/users/{name}", (string name, AccountInput input, HttpContext context,
            LocalPanelAccounts accounts, CancellationToken token) => ChangeUser(name, input, false, context, accounts, token));
        admin.MapDelete("/users/{name}", (string name, HttpContext context, LocalPanelAccounts accounts,
            CancellationToken token) => accounts.ChangeAsync(context, name, null, null, false, token));
        admin.MapPost("/nebim-v3/import", NebimSimulation.ImportAsync)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(256 * 1024));
        admin.MapReports();

        var auth = panel.MapGroup("/auth");
        auth.MapGet("/form", (HttpContext context, IAntiforgery antiforgery, LocalPanelAccounts accounts,
            IConfiguration configuration) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Ok(new
            {
                CsrfToken = tokens.RequestToken,
                SignedIn = context.User.Identity?.AuthenticationType == LocalPanelAccess.CookieScheme,
                NeedsSetup = !accounts.IsConfigured,
                SetupEnabled = configuration.GetValue<bool>("LocalPanel:AllowSetup")
            });
        }).AllowAnonymous();

        auth.MapPost("/login", LoginAsync).AllowAnonymous().RequireRateLimiting(LocalPanelAccess.LoginLimiter);
        auth.MapPost("/setup", SetupAsync).AllowAnonymous().RequireRateLimiting(LocalPanelAccess.LoginLimiter);
        auth.MapPost("/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(LocalPanelAccess.CookieScheme);
            return Results.NoContent();
        }).RequireAuthorization(ApiSecurity.CatalogRead);
    }

    internal static async Task ProtectWritesAsync(HttpContext context, RequestDelegate next)
    {
        var method = context.Request.Method;
        var safeMethod = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
        var cookieRequest = context.User.Identity?.AuthenticationType == LocalPanelAccess.CookieScheme;
        if (!safeMethod && (cookieRequest || context.Request.Path.StartsWithSegments(AuthPath)) &&
            (!LocalPanelAccess.HasSameOrigin(context) ||
                !await context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context)))
        {
            await RequestProblems.WriteAsync(context, StatusCodes.Status403Forbidden, "Oturum isteği doğrulanamadı.");
            return;
        }

        await next(context);
    }

    private static async Task<IResult> LoginAsync(PanelCredentials input, HttpContext context,
        LocalPanelAccounts accounts, CancellationToken cancellationToken)
    {
        var name = ValidName(input.UserName);
        if (name is null || input.Password is not { Length: >= 1 and <= 128 } password)
        {
            return InvalidLogin();
        }

        var account = await accounts.AuthenticateAsync(name, password, cancellationToken);
        return account is null ? InvalidLogin() : await SignInAsync(context, account);
    }

    private static async Task<IResult> SetupAsync(PanelCredentials input, HttpContext context,
        LocalPanelAccounts accounts, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!configuration.GetValue<bool>("LocalPanel:AllowSetup"))
        {
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, detail: "İlk hesap kurulumu kapalı.");
        }
        if (accounts.IsConfigured)
        {
            return SetupComplete();
        }

        var name = ValidName(input.UserName);
        if (name is null || input.Password is not { Length: >= 12 and <= 128 } password || string.IsNullOrWhiteSpace(password))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: "Kullanıcı adı 3–40 karakter olmalı ve yalnızca Latin harf, rakam, nokta, tire veya alt çizgi içermelidir. Parola 12–128 karakter olmalıdır.");
        }

        var account = await accounts.CreateFirstAdminAsync(name, password, cancellationToken);
        return account is null ? SetupComplete() : await SignInAsync(context, account);
    }

    private sealed record AccountInput(string? UserName, string? Role, string? Password);

    private static Task<IResult> ChangeUser(string? inputName, AccountInput input, bool create,
        HttpContext context, LocalPanelAccounts accounts, CancellationToken token)
    {
        if (ValidName(inputName) is not { } name || input.Role is null || !ApiSecurity.Roles.Contains(input.Role) ||
            ((create || input.Password is not null) &&
             (string.IsNullOrWhiteSpace(input.Password) || input.Password.Length is < 12 or > 128)))
            return Task.FromResult(Results.Problem(statusCode: 400, detail: "Ad, rol veya parola geçersiz."));
        return accounts.ChangeAsync(context, name, input.Role, input.Password, create, token);
    }

    private static string? ValidName(string? input)
    {
        var name = input?.Trim();
        return name is { Length: >= 3 and <= 40 } &&
            name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ? name : null;
    }

    private static async Task<IResult> SignInAsync(HttpContext context, LocalPanelAccount account)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, account.UserName.ToLowerInvariant()),
            new Claim(ClaimTypes.Name, account.UserName),
            new Claim("revision", account.Revision ?? "initial"),
            new Claim(ClaimTypes.Role, account.Role)
        ], LocalPanelAccess.CookieScheme);
        await context.SignInAsync(LocalPanelAccess.CookieScheme, new ClaimsPrincipal(identity));
        return Results.NoContent();
    }

    private static IResult SetupComplete() => Results.Problem(statusCode: StatusCodes.Status409Conflict,
        detail: "İlk yönetici hesabı daha önce oluşturuldu. Giriş ekranına dön.");

    private static IResult InvalidLogin() => Results.Problem(statusCode: StatusCodes.Status401Unauthorized,
        detail: "Kullanıcı adı veya parola hatalı.");

    private sealed record PanelCredentials(string? UserName, string? Password);
}
