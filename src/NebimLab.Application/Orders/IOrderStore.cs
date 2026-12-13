using NebimLab.Domain.Orders;

namespace NebimLab.Application.Orders;

public sealed record OrderSummary(long Id, OrderStatus Status, DateTime CreatedAtUtc, DateTime ExpiresAtUtc, int ItemCount);

public interface IOrderStore
{
    Task<IReadOnlyList<OrderSummary>> FindRecentAsync(
        long? beforeId, OrderStatus? status, int limit, CancellationToken cancellationToken);
    Task<Order?> FindByKeyAsync(Guid key, CancellationToken cancellationToken);
    Task<Order?> FindByIdAsync(long id, CancellationToken cancellationToken);
    Task<Order?> FindForUpdateAsync(long id, CancellationToken cancellationToken);
    Task<IReadOnlyList<long>> FindExpiredIdsAsync(
        DateTime cutoffUtc, long afterId, int limit, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<int, IOrderStock>> LoadStockAsync(
        IReadOnlyCollection<int> productIds, CancellationToken cancellationToken);
    void Add(Order order);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}

public interface IOrderStock
{
    decimal Price { get; }
    int AvailableQuantity { get; }
    int ReservedQuantity { get; }
    void Reserve(Order order, int quantity, DateTime nowUtc);
    void Release(Order order, int quantity, DateTime nowUtc);
    void Fulfill(int quantity);
}
