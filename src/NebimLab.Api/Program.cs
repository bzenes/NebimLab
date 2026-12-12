using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.DTOs.Orders;
using NebimLab.Api.Errors;
using NebimLab.Api.Interfaces;
using NebimLab.Api.Infrastructure.Orders;
using NebimLab.Api.Services;
using NebimLab.Api.Validation;
using FluentValidation;
using NebimLab.Application.Orders;

var builder = WebApplication.CreateBuilder(args);

// Servis kayıtları
builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddScoped<IValidator<CreateProductDto>, CreateProductValidator>();
builder.Services.AddScoped<IValidator<UpdateProductDto>, UpdateProductValidator>();
builder.Services.AddScoped<IValidator<ProductListQuery>, ProductListQueryValidator>();
builder.Services.AddScoped<IValidator<CreateOrderDto>, CreateOrderValidator>();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddScoped<IProductService, ProductService>(); 
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<IOrderStore, EfOrderStore>();
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("DefaultConnection")
    )
);

var app = builder.Build();

// HTTP Request Pipeline
app.UseExceptionHandler();
app.UseStatusCodePages(context => RequestProblems.WriteAsync(
    context.HttpContext, context.HttpContext.Response.StatusCode));

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();

// Expose the application entry point to WebApplicationFactory.
public partial class Program
{
}
