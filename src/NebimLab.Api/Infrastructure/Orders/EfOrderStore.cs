using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;
using NebimLab.Api.Models;
using NebimLab.Application.Orders;
using NebimLab.Domain.Orders;

namespace NebimLab.Api.Infrastructure.Orders;

public sealed class EfOrderStore(AppDbContext context) : IOrderStore
{
    public Task<Order?> FindByKeyAsync(Guid key, CancellationToken cancellationToken) =>
        Orders.AsNoTracking().SingleOrDefaultAsync(item => item.IdempotencyKey == key, cancellationToken);

    public Task<Order?> FindByIdAsync(long id, CancellationToken cancellationToken) =>
        Orders.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

    public Task<Order?> FindForUpdateAsync(long id, CancellationToken cancellationToken) =>
        Orders.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

    private IQueryable<Order> Orders => context.Orders.Include(item => item.Items);

    public async Task<IReadOnlyDictionary<int, IOrderStock>> LoadStockAsync(
        IReadOnlyCollection<int> productIds, CancellationToken cancellationToken) =>
        await context.Products.Where(product => productIds.Contains(product.Id))
            .ToDictionaryAsync(product => product.Id, product => (IOrderStock)new TrackedStock(product), cancellationToken);

    public void Add(Order order) => context.Orders.Add(order);

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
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
