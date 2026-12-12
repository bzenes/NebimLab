namespace NebimLab.Domain.Orders;

public sealed class Order
{
    private readonly List<OrderItem> _items = [];

    private Order()
    {
    }

    public Order(Guid idempotencyKey, DateTime createdAtUtc)
    {
        IdempotencyKey = idempotencyKey;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = createdAtUtc.AddMinutes(15);
    }

    public long Id { get; private set; }
    public Guid IdempotencyKey { get; private set; }
    public OrderStatus Status { get; private set; } = OrderStatus.Reserved;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public IReadOnlyCollection<OrderItem> Items => _items;

    public void AddItem(int productId, int quantity, decimal unitPrice)
    {
        if (Status != OrderStatus.Reserved)
        {
            throw new OrderConflictException("Siparişin mevcut durumu kalem eklemeye izin vermiyor.");
        }

        _items.Add(new OrderItem(productId, quantity, unitPrice));
    }

    public bool ChangeStatus(OrderStatus target, DateTime nowUtc)
    {
        if (target is not (OrderStatus.Cancelled or OrderStatus.Fulfilled))
        {
            throw new ArgumentOutOfRangeException(nameof(target));
        }

        if (Status == target)
        {
            return false;
        }

        if (Status != OrderStatus.Reserved || (target == OrderStatus.Fulfilled && nowUtc >= ExpiresAtUtc))
        {
            throw new OrderConflictException("Siparişin mevcut durumu veya rezervasyon süresi bu işleme izin vermiyor.");
        }

        Status = target;
        return true;
    }
}

public enum OrderStatus
{
    Reserved = 0,
    Cancelled = 1,
    Fulfilled = 2
}
