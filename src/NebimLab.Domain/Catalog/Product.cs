using NebimLab.Domain.Catalog;
using NebimLab.Domain.Orders;

// Keep the existing EF model identity for migration compatibility.
namespace NebimLab.Api.Models;

public class Product
{
    public const int BarcodeMaxLength = 50;
    public const int NameMaxLength = 150;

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

    public void Archive()
    {
        if (ReservedQuantity > 0)
            throw new OrderConflictException("Aktif stok rezervasyonu bulunan ürün arşivlenemez.");

        IsArchived = true;
        TouchStockVersion();
    }

    public void UpdateDetails(Product changes)
    {
        if (!CanSetAvailableStock(changes.StockQuantity)) throw new InvalidStockBalanceException();
        Name = changes.Name;
        Barcode = changes.Barcode;
        Price = changes.Price;
        CategoryId = changes.CategoryId;
        var delta = changes.StockQuantity - StockQuantity;
        StockQuantity = changes.StockQuantity;
        TouchStockVersion();
        if (delta != 0) Record(delta, StockMovementSource.ProductUpdate);
    }

    public void RecordOpeningBalance()
    {
        if (StockQuantity != 0) Record(StockQuantity, StockMovementSource.OpeningBalance);
    }

    public StockMovement AdjustStock(int delta)
    {
        if (delta == 0) throw new ArgumentOutOfRangeException(nameof(delta));
        var balance = (long)StockQuantity + delta;
        if (!CanSetAvailableStock(balance)) throw new InvalidStockBalanceException();
        StockQuantity = (int)balance;
        TouchStockVersion();
        return Record(delta, StockMovementSource.Manual);
    }

    private StockMovement Record(int delta, StockMovementSource source)
    {
        var movement = new StockMovement
        {
            QuantityDelta = delta,
            BalanceAfter = StockQuantity,
            Source = source,
            OccurredAtUtc = DateTime.UtcNow
        };
        StockMovements.Add(movement);
        return movement;
    }

    private void TouchStockVersion() => StockVersion = Guid.NewGuid();

    public void Reserve(int quantity)
    {
        if (quantity <= 0 || quantity > StockQuantity || IsArchived) throw new InvalidStockBalanceException();
        StockQuantity -= quantity;
        ReservedQuantity += quantity;
        TouchStockVersion();
    }

    public void ReleaseReservation(int quantity)
    {
        if (quantity <= 0 || quantity > ReservedQuantity) throw new InvalidStockBalanceException();
        ReservedQuantity -= quantity;
        StockQuantity += quantity;
        TouchStockVersion();
    }

    public void FulfillReservation(int quantity)
    {
        if (quantity <= 0 || quantity > ReservedQuantity) throw new InvalidStockBalanceException();
        ReservedQuantity -= quantity;
        TouchStockVersion();
    }

    private bool CanSetAvailableStock(long available) =>
        available >= 0 && available <= int.MaxValue - ReservedQuantity;
}
