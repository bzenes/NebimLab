using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Models;
using NebimLab.Api.Infrastructure.Messaging;
using NebimLab.Domain.Orders;

namespace NebimLab.Api.Data;

public class AppDbContext : DbContext
{
    internal const string ProductBarcodeIndexName = "IX_Products_Barcode";

    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<Product> Products { get; set; }
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderOutboxMessage> OrderOutboxMessages => Set<OrderOutboxMessage>();
    public DbSet<ProcessedOrderReservation> ProcessedOrderReservations => Set<ProcessedOrderReservation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        var product = modelBuilder.Entity<Product>();
        product.ToTable(table =>
        {
            table.HasCheckConstraint("CK_Products_StockQuantity", "[StockQuantity] >= 0");
            table.HasCheckConstraint("CK_Products_ReservedQuantity",
                "[ReservedQuantity] >= 0 AND CAST([StockQuantity] AS bigint) + [ReservedQuantity] <= 2147483647");
        });
        product.Property(p => p.Name).HasMaxLength(Product.NameMaxLength);
        product.Property(p => p.Price).HasPrecision(18, 2);
        product.Property(p => p.Barcode).HasMaxLength(Product.BarcodeMaxLength);
        product.Property(p => p.StockVersion).IsConcurrencyToken();
        product.HasQueryFilter(p => !p.IsArchived);
        product.HasIndex(p => p.Barcode).IsUnique().HasDatabaseName(ProductBarcodeIndexName)
            .HasFilter("[IsArchived] = 0");
        product.HasOne<Category>().WithMany().HasForeignKey(p => p.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Category>().Property(category => category.Name)
            .HasMaxLength(Category.NameMaxLength);

        var movement = modelBuilder.Entity<StockMovement>();
        movement.ToTable(table =>
        {
            table.HasCheckConstraint("CK_StockMovements_QuantityDelta", "[QuantityDelta] <> 0");
            table.HasCheckConstraint("CK_StockMovements_BalanceAfter", "[BalanceAfter] >= 0");
        });
        movement.HasOne<Product>().WithMany(p => p.StockMovements)
            .HasForeignKey(item => item.ProductId).OnDelete(DeleteBehavior.Restrict);
        movement.HasIndex(item => new { item.ProductId, item.Id });
        movement.Property(item => item.OccurredAtUtc).HasConversion(
            value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        movement.HasOne(item => item.Order).WithMany().HasForeignKey(item => item.OrderId)
            .OnDelete(DeleteBehavior.Restrict);

        var order = modelBuilder.Entity<Order>();
        order.ToTable(table => table.HasCheckConstraint("CK_Orders_Status", "[Status] IN (0, 1, 2)"));
        order.HasIndex(item => item.IdempotencyKey).IsUnique();
        order.HasIndex(item => item.Id)
            .HasDatabaseName("IX_Orders_Reserved_Id")
            .HasFilter($"[Status] = {(int)OrderStatus.Reserved}")
            .IncludeProperties(item => item.ExpiresAtUtc);
        order.Property(item => item.Status).IsConcurrencyToken();
        order.Property(item => item.CreatedAtUtc).HasConversion(
            value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        order.Property(item => item.ExpiresAtUtc).HasConversion(
            value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        order.HasMany(item => item.Items).WithOne().HasForeignKey(item => item.OrderId)
            .OnDelete(DeleteBehavior.Restrict);

        var orderItem = modelBuilder.Entity<OrderItem>();
        orderItem.ToTable("OrderItems", table =>
            table.HasCheckConstraint("CK_OrderItems_Quantity", "[Quantity] > 0"));
        orderItem.HasKey(item => new { item.OrderId, item.ProductId });
        orderItem.HasOne<Product>().WithMany().HasForeignKey(item => item.ProductId)
            .OnDelete(DeleteBehavior.Restrict);
        orderItem.Property(item => item.UnitPrice).HasPrecision(18, 2);

        var outbox = modelBuilder.Entity<OrderOutboxMessage>();
        outbox.Property(item => item.Id).ValueGeneratedNever();
        outbox.HasOne(item => item.Order).WithMany().HasForeignKey(item => item.OrderId)
            .OnDelete(DeleteBehavior.Restrict);
        outbox.HasIndex(item => item.OrderId).IsUnique();
        outbox.HasIndex(item => new { item.NextAttemptAtUtc, item.Id }).HasFilter("[PublishedAtUtc] IS NULL");

        var receipt = modelBuilder.Entity<ProcessedOrderReservation>();
        receipt.HasKey(item => item.EventId);
        receipt.Property(item => item.EventId).ValueGeneratedNever();
    }
}
