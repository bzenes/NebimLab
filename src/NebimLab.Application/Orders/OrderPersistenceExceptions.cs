namespace NebimLab.Application.Orders;

public sealed class OrderWriteException(bool isConcurrencyConflict, Exception cause)
    : Exception("Sipariş değişiklikleri kaydedilemedi.", cause)
{
    public bool IsConcurrencyConflict { get; } = isConcurrencyConflict;
}

public sealed class OrderProductNotFoundException()
    : Exception("Siparişteki ürünlerden biri bulunamadı.");
