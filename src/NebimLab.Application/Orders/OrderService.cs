using NebimLab.Domain.Orders;

namespace NebimLab.Application.Orders;

public sealed record OrderLine(int ProductId, int Quantity);

public sealed class OrderService(IOrderStore store, TimeProvider clock)
{
    public async Task<(Order Order, bool Created)> CreateAsync(
        Guid key, IReadOnlyCollection<OrderLine> request, CancellationToken cancellationToken)
    {
        var lines = request.OrderBy(item => item.ProductId).ToArray();
        var previous = await store.FindByKeyAsync(key, cancellationToken);
        if (previous is not null)
        {
            return Replay(previous, lines);
        }

        var stock = await store.LoadStockAsync(lines.Select(item => item.ProductId).ToArray(), cancellationToken);
        foreach (var line in lines)
        {
            stock.TryGetValue(line.ProductId, out var product);
            if (product is not null && product.AvailableQuantity >= line.Quantity)
            {
                continue;
            }

            previous = await store.FindByKeyAsync(key, cancellationToken);
            if (previous is not null)
            {
                return Replay(previous, lines);
            }

            if (product is null)
            {
                throw new OrderProductNotFoundException();
            }

            throw new OrderConflictException($"Ürün {line.ProductId} için kullanılabilir stok yetersiz.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var order = new Order(key, now);
        foreach (var line in lines)
        {
            var item = stock[line.ProductId];
            order.AddItem(line.ProductId, line.Quantity, item.Price);
            item.Reserve(order, line.Quantity, now);
        }

        store.Add(order);
        try
        {
            await store.SaveChangesAsync(cancellationToken);
        }
        catch (OrderWriteException)
        {
            previous = await store.FindByKeyAsync(key, cancellationToken);
            if (previous is not null)
            {
                return Replay(previous, lines);
            }

            throw;
        }

        return (order, true);
    }

    public Task<Order?> GetAsync(long id, CancellationToken cancellationToken) =>
        store.FindByIdAsync(id, cancellationToken);

    public Task<IReadOnlyList<OrderSummary>> GetRecentAsync(
        long? beforeId, OrderStatus? status, int limit, CancellationToken cancellationToken) =>
        store.FindRecentAsync(beforeId, status, limit, cancellationToken);

    public async Task<Order?> ChangeStatusAsync(long id, OrderStatus target, CancellationToken cancellationToken)
    {
        var order = await store.FindForUpdateAsync(id, cancellationToken);
        if (order is null)
        {
            return null;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (!order.ChangeStatus(target, now))
        {
            return order;
        }

        await SaveStatusChangeAsync(order, target, now, cancellationToken);
        return order;
    }

    public async Task<bool> TryExpireAsync(long id, CancellationToken cancellationToken)
    {
        var order = await store.FindForUpdateAsync(id, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        if (order is null || order.Status != OrderStatus.Reserved || order.ExpiresAtUtc > now)
        {
            return false;
        }

        order.ChangeStatus(OrderStatus.Cancelled, now);
        await SaveStatusChangeAsync(order, OrderStatus.Cancelled, now, cancellationToken);
        return true;
    }

    private async Task SaveStatusChangeAsync(
        Order order, OrderStatus target, DateTime now, CancellationToken cancellationToken)
    {
        var products = await store.LoadStockAsync(order.Items.Select(item => item.ProductId).ToArray(), cancellationToken);
        var lines = order.Items.OrderBy(item => item.ProductId).ToArray();
        if (lines.Any(line => !products.TryGetValue(line.ProductId, out var product)
            || product.ReservedQuantity < line.Quantity))
        {
            throw new OrderConflictException("Siparişin stok rezervasyonu güncel stok ile eşleşmiyor.");
        }

        foreach (var line in lines)
        {
            var item = products[line.ProductId];
            if (target == OrderStatus.Cancelled)
            {
                item.Release(order, line.Quantity, now);
            }
            else
            {
                item.Fulfill(line.Quantity);
            }
        }

        await store.SaveChangesAsync(cancellationToken);
    }

    private static (Order Order, bool Created) Replay(Order order, OrderLine[] lines)
    {
        var stored = order.Items.OrderBy(item => item.ProductId)
            .Select(item => new OrderLine(item.ProductId, item.Quantity));
        if (!stored.SequenceEqual(lines))
        {
            throw new OrderConflictException("Bu Idempotency-Key farklı bir sipariş isteği için kullanılmış.");
        }

        return (order, false);
    }
}
