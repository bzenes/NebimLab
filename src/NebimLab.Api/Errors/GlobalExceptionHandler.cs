using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Infrastructure.SupplierCatalog;
using NebimLab.Api.Services;
using NebimLab.Application.Orders;
using NebimLab.Domain.Orders;
using NebimLab.Domain.Catalog;

namespace NebimLab.Api.Errors;

internal sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is SupplierCatalogException supplierError)
        {
            logger.LogWarning("Supplier catalog import returned {StatusCode}. Trace ID: {TraceId}",
                supplierError.StatusCode, RequestProblems.GetTraceId(httpContext));
            await RequestProblems.WriteAsync(httpContext, supplierError.StatusCode, supplierError.Message);
            return true;
        }

        if (exception is DuplicateProductBarcodeException conflict)
        {
            await RequestProblems.WriteAsync(httpContext, StatusCodes.Status409Conflict, conflict.Message);
            return true;
        }

        if (exception is CategoryNotFoundException or OrderProductNotFoundException)
        {
            await RequestProblems.WriteAsync(httpContext, StatusCodes.Status404NotFound, exception.Message);
            return true;
        }

        var concurrencyConflict = exception is DbUpdateConcurrencyException or
            OrderWriteException { IsConcurrencyConflict: true };
        if (concurrencyConflict || exception is InvalidStockBalanceException or OrderConflictException)
        {
            var detail = concurrencyConflict
                ? "Kayıt başka bir işlem tarafından değiştirildi. Güncel veriyi okuyup tekrar deneyin."
                : exception.Message;
            await RequestProblems.WriteAsync(httpContext, StatusCodes.Status409Conflict, detail);
            return true;
        }

        const int statusCode = StatusCodes.Status500InternalServerError;

        logger.LogError(
            "Unhandled {ExceptionType} for {RequestMethod}. Returning {StatusCode}. Trace ID: {TraceId}",
            exception.GetType().FullName, httpContext.Request.Method, statusCode, RequestProblems.GetTraceId(httpContext));

        await RequestProblems.WriteAsync(httpContext, statusCode);
        return true;
    }
}
