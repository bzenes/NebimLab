using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.DTOs.Orders;
using NebimLab.Api.Errors;
using NebimLab.Api.Interfaces;
using NebimLab.Api.Infrastructure.Orders;
using NebimLab.Api.Services;
using NebimLab.Api.Security;
using NebimLab.Api.Observability;
using NebimLab.Api.Validation;
using FluentValidation;
using NebimLab.Application.Orders;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddJsonConsole(options =>
{
    options.UseUtcTimestamp = true;
    options.TimestampFormat = "O";
});

// Servis kayıtları
builder.Services.AddControllers();
builder.AddApiSecurity();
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
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<IOrderStore, EfOrderStore>();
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

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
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
