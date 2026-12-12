using NebimLab.Domain.Orders;

namespace NebimLab.Api.Tests.Domain;

public sealed class OrderTests
{
    private static readonly DateTime CreatedAt = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ExpiredOrderStaysReservedUntilCancelled()
    {
        var order = new Order(Guid.NewGuid(), CreatedAt);
        var expires = CreatedAt.AddMinutes(15);

        Assert.Equal(expires, order.ExpiresAtUtc);
        Assert.Throws<OrderConflictException>(() => order.ChangeStatus(OrderStatus.Fulfilled, expires));
        Assert.Equal(OrderStatus.Reserved, order.Status);
        Assert.True(order.ChangeStatus(OrderStatus.Cancelled, expires));
        Assert.False(order.ChangeStatus(OrderStatus.Cancelled, expires));
        Assert.Throws<OrderConflictException>(() => order.ChangeStatus(OrderStatus.Fulfilled, expires));
    }

    [Fact]
    public void FulfilledOrderCannotBeCancelledOrReceiveItems()
    {
        var order = new Order(Guid.NewGuid(), CreatedAt);
        order.AddItem(7, 2, 9.99m);
        var beforeExpiry = order.ExpiresAtUtc.AddTicks(-1);

        Assert.True(order.ChangeStatus(OrderStatus.Fulfilled, beforeExpiry));
        Assert.False(order.ChangeStatus(OrderStatus.Fulfilled, beforeExpiry));
        Assert.Throws<OrderConflictException>(() => order.ChangeStatus(OrderStatus.Cancelled, beforeExpiry));
        Assert.Throws<OrderConflictException>(() => order.AddItem(8, 3, 10m));
        var item = Assert.Single(order.Items);
        Assert.Equal((7, 2, 9.99m), (item.ProductId, item.Quantity, item.UnitPrice));
    }
}
