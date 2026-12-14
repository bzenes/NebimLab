using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace NebimLab.Api.Security;

internal static class ApiSecurity
{
    internal const string CatalogRead = nameof(CatalogRead);
    internal const string CatalogWrite = nameof(CatalogWrite);
    internal const string StockManage = nameof(StockManage);
    internal const string OrderRead = nameof(OrderRead);
    internal const string OrderPlace = nameof(OrderPlace);
    internal const string OrderFulfill = nameof(OrderFulfill);

    internal const string Admin = "Admin";
    internal static readonly string[] Roles = [Admin, Sales, Warehouse, ReadOnly];
    private const string Warehouse = "Warehouse";
    private const string Sales = "Sales";
    private const string ReadOnly = "ReadOnly";

    internal static void AddApiSecurity(this WebApplicationBuilder builder)
    {
        var allowLocalTokens = builder.Environment.IsDevelopment();
        var bearer = builder.Configuration.GetSection("Authentication:Schemes:Bearer");
        var authentication = builder.Services.AddAuthentication(allowLocalTokens ? "PanelOrBearer" : JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.IncludeErrorDetails = false;
                options.RequireHttpsMetadata = true;
                options.MapInboundClaims = true;

                var validation = options.TokenValidationParameters;
                validation.RequireSignedTokens = true;
                validation.RequireExpirationTime = true;
                validation.RequireAudience = true;
                validation.ValidateIssuerSigningKey = true;
                validation.ValidateIssuer = true;
                validation.ValidateAudience = true;
                validation.ValidateLifetime = true;
                validation.ClockSkew = TimeSpan.FromSeconds(30);
                validation.RoleClaimType = ClaimTypes.Role;

                if (!allowLocalTokens)
                {
                    // Outside Development, trust public signing keys and issuer from HTTPS OIDC discovery.
                    options.Authority = bearer["Authority"];
                    options.MetadataAddress = string.Empty;
                    validation.IssuerSigningKey = null;
                    validation.IssuerSigningKeys = null;
                    validation.ValidIssuer = null;
                    validation.ValidIssuers = null;
                    validation.ValidAudience = bearer["Audience"];
                    validation.ValidAudiences = null;
                    validation.ValidAlgorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.EcdsaSha256];
                }

                options.Events.OnTokenValidated = context =>
                {
                    if (string.IsNullOrWhiteSpace(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier)))
                    {
                        context.Fail("A subject is required.");
                    }
                    return Task.CompletedTask;
                };
            });

        if (allowLocalTokens)
        {
            authentication.AddPolicyScheme("PanelOrBearer", "Local panel session or bearer token", options =>
            {
                options.ForwardDefaultSelector = context =>
                    LocalPanelAccess.IsLoopback(context) && !context.Request.Headers.ContainsKey("Authorization") &&
                    context.Request.Cookies.ContainsKey(LocalPanelAccess.CookieName)
                        ? LocalPanelAccess.CookieScheme
                        : JwtBearerDefaults.AuthenticationScheme;
            });
            authentication.AddCookie(LocalPanelAccess.CookieScheme, options =>
            {
                options.Cookie.Name = LocalPanelAccess.CookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
                options.SlidingExpiration = false;
                options.Events = new CookieAuthenticationEvents
                {
                    OnValidatePrincipal = async context =>
                    {
                        var accounts = context.HttpContext.RequestServices.GetRequiredService<LocalPanelAccounts>();
                        if (context.Principal is null ||
                            !await accounts.IsCurrentAsync(context.Principal, context.HttpContext.RequestAborted))
                            context.RejectPrincipal();
                    },
                    OnRedirectToLogin = context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return Task.CompletedTask;
                    },
                    OnRedirectToAccessDenied = context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return Task.CompletedTask;
                    }
                };
            });
        }

        builder.Services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            options.AddPolicy(CatalogRead, policy => policy.RequireAuthenticatedUser().RequireRole(Admin, Warehouse, Sales, ReadOnly));
            options.AddPolicy(CatalogWrite, policy => policy.RequireAuthenticatedUser().RequireRole(Admin));
            options.AddPolicy(StockManage, policy => policy.RequireAuthenticatedUser().RequireRole(Admin, Warehouse));
            options.AddPolicy(OrderRead, policy => policy.RequireAuthenticatedUser().RequireRole(Admin, Sales, Warehouse));
            options.AddPolicy(OrderPlace, policy => policy.RequireAuthenticatedUser().RequireRole(Admin, Sales));
            options.AddPolicy(OrderFulfill, policy => policy.RequireAuthenticatedUser().RequireRole(Admin, Warehouse));
        });
    }
}
