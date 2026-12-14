using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using NebimLab.Api.Data;
using NebimLab.Api.Deployment;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.DTOs.Orders;
using NebimLab.Api.Errors;
using NebimLab.Api.Interfaces;
using NebimLab.Api.Infrastructure.Caching;
using NebimLab.Api.Infrastructure.Messaging;
using NebimLab.Api.Infrastructure.Orders;
using NebimLab.Api.Infrastructure.SupplierCatalog;
using NebimLab.Api.Services;
using NebimLab.Api.Security;
using NebimLab.Api.Observability;
using NebimLab.Api.Validation;
using FluentValidation;
using NebimLab.Application.Orders;
using Microsoft.OpenApi;
using NebimLab.Application.Catalog;
using NebimLab.Api.Infrastructure.Catalog;

var builder = WebApplication.CreateBuilder(args);

if (builder.Configuration["Deployment:SecretsPath"] is { Length: > 0 } secretsPath)
{
    builder.Configuration.AddKeyPerFile(Path.GetFullPath(secretsPath), optional: false);
}

builder.Logging.AddJsonConsole(options =>
{
    options.UseUtcTimestamp = true;
    options.TimestampFormat = "O";
});

// Servis kayıtları
builder.Services.AddControllers();
builder.Services.AddSingleton<LocalTelemetry>();
builder.AddApiSecurity();
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSingleton<ILoggerProvider, LocalWarningProvider>();
    builder.Services.AddSingleton<LocalPanelAccounts>();
    builder.Services.AddAntiforgery(options =>
    {
        options.HeaderName = LocalPanelAccess.AntiforgeryHeader;
        options.Cookie.Name = "NebimLab.Panel.Csrf";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    });
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddFixedWindowLimiter(LocalPanelAccess.LoginLimiter, limiter =>
        {
            limiter.PermitLimit = 8;
            limiter.Window = TimeSpan.FromMinutes(1);
            limiter.QueueLimit = 0;
        });
    });
}
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddHealthChecks().AddCheck<DatabaseReadinessCheck>(
    "database", tags: [DatabaseReadinessCheck.ReadinessTag], timeout: TimeSpan.FromSeconds(3));
builder.Services.AddScoped<IValidator<CreateProductDto>, CreateProductValidator>();
builder.Services.AddScoped<IValidator<UpdateProductDto>, UpdateProductValidator>();
builder.Services.AddScoped<IValidator<ProductListQuery>, ProductListQueryValidator>();
builder.Services.AddScoped<IValidator<CreateOrderDto>, CreateOrderValidator>();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SchemaFilter<ProductSchemaFilter>();
    options.OperationFilter<ProductQueryFilter>();
    options.AddSecurityDefinition("bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT"
    });
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("bearer", document)] = []
    });
});

builder.Services.AddScoped<IProductService, ProductService>();
builder.Services.AddSingleton<ProductDetailCache>();
builder.Services.AddScoped<CategoryService>();
builder.Services.AddScoped<ICategoryStore, EfCategoryStore>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<IOrderStore, EfOrderStore>();
builder.Services.AddHostedService<ReservationExpiryWorker>();
builder.Services.Configure<OrderMessagingOptions>(builder.Configuration.GetSection("OrderMessaging"));
builder.Services.AddSingleton<RabbitOrderBroker>();
builder.Services.AddSingleton<IOrderEventPublisher, RabbitOrderPublisher>();
builder.Services.AddScoped<OrderOutboxDispatcher>();
builder.Services.AddScoped<OrderOutboxRecovery>();
builder.Services.AddScoped<OrderReservationInbox>();
builder.Services.AddHostedService<OrderOutboxWorker>();
builder.Services.AddHostedService<RabbitOrderConsumer>();
builder.Services.AddSingleton<OrderMessagingMonitor>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<OrderMessagingMonitor>());
builder.Services.AddScoped<OrderMessagingRetention>();
builder.Services.AddHostedService<OrderMessagingRetentionWorker>();
builder.Services.AddScoped<SupplierCatalogImporter>();
builder.Services.AddHttpClient(SupplierCatalogClient.ClientName, client =>
    {
        client.Timeout = Timeout.InfiniteTimeSpan;
        client.MaxResponseContentBufferSize = 256 * 1024;
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    .AddTypedClient<SupplierCatalogClient>();
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"))
        .ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.SaveChangesFailed))
);

var app = builder.Build();

// HTTP Request Pipeline
app.UseMiddleware<RequestTelemetryMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages(context => RequestProblems.WriteAsync(
    context.HttpContext, context.HttpContext.Response.StatusCode));

var exposesApi = DeploymentRoles.Read(app.Configuration) != DeploymentRole.Worker;
var hasLocalPanel = exposesApi && app.Environment.IsDevelopment();
if (hasLocalPanel)
{
    app.UseSwagger();
    app.UseSwaggerUI();
    app.MapLocalPanel();
    app.UseWhen(context => context.Request.Path.StartsWithSegments("/panel") ||
        context.Request.Path.StartsWithSegments("/api/panel"), panel =>
    {
        panel.Use(async (context, next) =>
        {
            if (!LocalPanelAccess.IsLoopback(context))
            {
                await RequestProblems.WriteAsync(context, StatusCodes.Status404NotFound);
                return;
            }

            context.Response.Headers.ContentSecurityPolicy =
                "default-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
            context.Response.Headers.CacheControl = "no-cache, no-store";
            context.Response.Headers.Pragma = "no-cache";
            await next(context);
        });
        panel.UseDefaultFiles();
        panel.UseStaticFiles();
    });
}

if (app.Configuration.GetValue("Deployment:HttpsRedirection", true))
{
    app.UseHttpsRedirection();
}

if (exposesApi)
{
    app.UseAuthentication();
    if (hasLocalPanel)
    {
        app.UseRateLimiter();
        app.Use(LocalPanelEndpoints.ProtectWritesAsync);
    }
    app.UseAuthorization();
    app.MapControllers();
}
else
{
    app.MapFallback("{**path}", () => Results.NotFound()).AllowAnonymous();
}
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains(DatabaseReadinessCheck.ReadinessTag)
}).AllowAnonymous();

app.Run();

// Expose the application entry point to WebApplicationFactory.
public partial class Program
{
}
