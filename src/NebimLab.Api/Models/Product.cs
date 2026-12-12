namespace NebimLab.Api.Models;

public class Product
{
    internal const int BarcodeMaxLength = 50;
    internal const int NameMaxLength = 150;

    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Barcode { get; set; } = string.Empty;

    public decimal Price { get; set; }

    public int StockQuantity { get; set; }
    public int ReservedQuantity { get; private set; }
    public Guid StockVersion { get; private set; } = Guid.NewGuid();

    public int? CategoryId { get; set; }
    public bool IsArchived { get; set; }
    public ICollection<StockMovement> StockMovements { get; } = new List<StockMovement>();

    internal void TouchStockVersion() => StockVersion = Guid.NewGuid();

    internal void Reserve(int quantity)
    {
        StockQuantity -= quantity;
        ReservedQuantity += quantity;
        TouchStockVersion();
    }

    internal void ReleaseReservation(int quantity)
    {
        ReservedQuantity -= quantity;
        StockQuantity += quantity;
        TouchStockVersion();
    }

    internal void FulfillReservation(int quantity)
    {
        ReservedQuantity -= quantity;
        TouchStockVersion();
    }

    internal bool CanSetAvailableStock(long available) =>
        available >= 0 && available + ReservedQuantity <= int.MaxValue;
}
