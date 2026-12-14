using NebimLab.Api.Models;
using NebimLab.Domain.Catalog;
using NebimLab.Domain.Orders;

namespace NebimLab.Api.Tests.Domain;

public sealed class ProductTests
{
    [Fact]
    public void RejectedChangesPreserveBalancesAndVersion()
    {
        var product = new Product { StockQuantity = 3 };
        product.Reserve(2);
        var version = product.StockVersion;
        Assert.Throws<OrderConflictException>(() => product.Archive());
        Assert.Throws<InvalidStockBalanceException>(() => product.AdjustStock(-2));
        Assert.Throws<InvalidStockBalanceException>(() => product.AdjustStock(int.MaxValue));
        Assert.Throws<InvalidStockBalanceException>(() => product.Reserve(2));
        Assert.Throws<InvalidStockBalanceException>(() => product.FulfillReservation(3));
        Assert.Throws<InvalidStockBalanceException>(() => product.ReleaseReservation(-1));
        Assert.Equal((1, 2, version, false), (product.StockQuantity, product.ReservedQuantity, product.StockVersion, product.IsArchived));
        Assert.Empty(product.StockMovements);
    }

    [Fact]
    public void OpeningAdjustmentAndEditRecordTheCorrectBalance()
    {
        var product = new Product { StockQuantity = 3 };
        product.RecordOpeningBalance();
        product.AdjustStock(4);
        product.UpdateDetails(new Product { StockQuantity = 2 });
        Assert.Equal([(3, 3), (4, 7), (-5, 2)], product.StockMovements.Select(m => (m.QuantityDelta, m.BalanceAfter)));
        product.Archive();
        Assert.Throws<InvalidStockBalanceException>(() => product.Reserve(1));
    }
}
