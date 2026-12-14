using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;
using NebimLab.Api.Observability;
using NebimLab.Api.Infrastructure.Reporting;
using NebimLab.Api.Infrastructure.Messaging;

namespace NebimLab.Api.Security;

internal static class PanelReports
{
    internal static void MapReports(this RouteGroupBuilder admin)
    {
        admin.MapGet("/overview", async (AppDbContext db, LocalTelemetry telemetry, OrderMessagingMonitor monitor, CancellationToken token) =>
        {
            var stock = await db.Products.GroupBy(_ => 1).Select(g => new
            {
                count = g.LongCount(), available = g.Sum(p => (long)p.StockQuantity),
                reserved = g.Sum(p => (long)p.ReservedQuantity), empty = g.LongCount(p => p.StockQuantity == 0)
            }).SingleOrDefaultAsync(token);
            var orders = await db.Orders.GroupBy(o => o.Status)
                .Select(g => new { status = g.Key, count = g.LongCount() }).ToListAsync(token);
            var pending = await db.OrderOutboxMessages.LongCountAsync(o => o.PublishedAtUtc == null, token);
            return Results.Ok(new
            {
                stock, orders = orders.ToDictionary(o => o.status.ToString(), o => o.count),
                pending, deadLetters = monitor.ReadyDeadLetters, http = telemetry.Snapshot()
            });
        });

        admin.MapGet("/stock.xlsx", async (AppDbContext db, CancellationToken token) =>
        {
            var rows = await db.Products.AsNoTracking().OrderBy(p => p.Id)
                .Select(p => new StockRow(p.Name, p.Barcode, p.Price, p.StockQuantity, p.ReservedQuantity))
                .Take(50001).ToListAsync(token);
            if (rows.Count > 50000)
                return Results.Problem(statusCode: 422, detail: "Excel sınırı 50.000 aktif üründür.");
            return Results.File(StockWorkbook.Create(rows),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "NebimLab-Stok.xlsx");
        });
    }
}
