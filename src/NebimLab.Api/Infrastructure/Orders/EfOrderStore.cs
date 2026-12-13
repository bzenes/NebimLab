using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;
using Microsoft.Extensions.Options;
using NebimLab.Api.Infrastructure.Caching;
using NebimLab.Api.Infrastructure.Messaging;
using NebimLab.Api.Models;
using NebimLab.Application.Orders;
using NebimLab.Domain.Orders;

namespace NebimLab.Api.Infrastructure.Orders;

public sealed class EfOrderStore(AppDbContext context, ProductDetailCache? cache = null,
    IOptions<OrderMessagingOptions>? messaging = null) : IOrderStore
{
    public async Task<IReadOnlyList<OrderSummary>> FindRecentAsync(
        long? beforeId, OrderStatus? status, int limit, CancellationToken cancellationToken)
    {
        var query = context.Orders.AsNoTracking();
        if (beforeId is long cursor)
        {
            query = query.Where(order => order.Id < cursor);
        }
        if (status is OrderStatus filter)
        {
            query = query.Where(order => order.Status == filter);
        }
        return await query.OrderByDescending(order => order.Id).Take(limit)
            .Select(order => new OrderSummary(order.Id, order.Status, order.CreatedAtUtc, order.ExpiresAtUtc, order.Items.Count))
            .ToListAsync(cancellationToken);
    }

    public Task<Order?> FindByKeyAsync(Guid key, CancellationToken cancellationToken) =>
        Orders.AsNoTracking().SingleOrDefaultAsync(item => item.IdempotencyKey == key, cancellationToken);

    public Task<Order?> FindByIdAsync(long id, CancellationToken cancellationToken) =>
        Orders.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

    public Task<Order?> FindForUpdateAsync(long id, CancellationToken cancellationToken) =>
        Orders.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

    public async Task<IReadOnlyList<long>> FindExpiredIdsAsync(
        DateTime cutoffUtc, long afterId, int limit, CancellationToken cancellationToken) =>
        await context.Orders
            .Where(order => order.Id > afterId && order.Status == OrderStatus.Reserved && order.ExpiresAtUtc <= cutoffUtc)
            .OrderBy(order => order.Id)
            .Select(order => order.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

    private IQueryable<Order> Orders => context.Orders.Include(item => item.Items);

    public async Task<IReadOnlyDictionary<int, IOrderStock>> LoadStockAsync(
        IReadOnlyCollection<int> productIds, CancellationToken cancellationToken) =>
        await context.Products.Where(product => productIds.Contains(product.Id))
            .ToDictionaryAsync(product => product.Id, product => (IOrderStock)new TrackedStock(product), cancellationToken);

    public void Add(Order order)
    {
        context.Orders.Add(order);
        if (messaging?.Value.Enabled == true)
        {
            context.OrderOutboxMessages.Add(new OrderOutboxMessage(order));
        }
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        var changedProducts = cache?.IsEnabled == true
            ? context.ChangeTracker.Entries<Product>().Where(entry => entry.State == EntityState.Modified)
                .Select(entry => entry.Entity.Id).ToArray()
            : [];
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            // A retry lookup must start after the failed unit of work was rolled back.
            context.ChangeTracker.Clear();
            throw new OrderWriteException(exception is DbUpdateConcurrencyException, exception);
        }

        if (changedProducts.Length > 0)
        {
            await cache!.InvalidateAsync(changedProducts);
        }
    }

    private sealed class TrackedStock(Product product) : IOrderStock
    {
        public decimal Price => product.Price;
        public int AvailableQuantity => product.StockQuantity;
        public int ReservedQuantity => product.ReservedQuantity;

        public void Reserve(Order order, int quantity, DateTime nowUtc)
        {
            product.Reserve(quantity);
            RecordMovement(order, -quantity, StockMovementSource.OrderReservation, nowUtc);
        }

        public void Release(Order order, int quantity, DateTime nowUtc)
        {
            product.ReleaseReservation(quantity);
            RecordMovement(order, quantity, StockMovementSource.OrderCancellation, nowUtc);
        }

        public void Fulfill(int quantity) => product.FulfillReservation(quantity);

        private void RecordMovement(Order order, int delta, StockMovementSource source, DateTime nowUtc) =>
            product.StockMovements.Add(new StockMovement
            {
                Order = order,
                QuantityDelta = delta,
                BalanceAfter = product.StockQuantity,
                Source = source,
                OccurredAtUtc = nowUtc
            });
    }
}
