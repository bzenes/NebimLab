using NebimLab.Domain.Orders;

// Keep the existing EF model identity for migration compatibility.
namespace NebimLab.Api.Models;

public sealed class StockMovement
{
    public long Id { get; set; }
    public int ProductId { get; set; }
    public int QuantityDelta { get; set; }
    public int BalanceAfter { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public StockMovementSource Source { get; set; }
    public long? OrderId { get; set; }
    public Order? Order { get; set; }
}

public enum StockMovementSource
{
    OpeningBalance,
    ProductUpdate,
    Manual,
    OrderReservation,
    OrderCancellation
}
