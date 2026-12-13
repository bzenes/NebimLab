using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Orders;
using NebimLab.Api.Infrastructure.Orders;
using NebimLab.Api.Models;
using NebimLab.Api.Tests.Infrastructure;
using NebimLab.Application.Orders;
using NebimLab.Domain.Orders;

namespace NebimLab.Api.Tests.Http;

public sealed class SqlServerOrderConcurrencyTests
{
    [SqlServerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentOrderRequestsReserveTheSameStockOnlyOnce(bool reuseKey)
    {
        var connection = Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)!;
        await using var schema = new SqlServerTestSchema(connection);
        await schema.InitializeAsync();

        var gate = new ConcurrentWriteGate<Order>(EntityState.Added, 2);
        await using var factory = new ProductApiFactory(options =>
        {
            schema.Configure(options);
            options.AddInterceptors(gate);
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var product = new Product { Name = "Concurrent stock", Barcode = "TEST-RACE", StockQuantity = 5, Price = 10.25m };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            context.Products.Add(product);
            await context.SaveChangesAsync();
        }

        var firstKey = Guid.NewGuid();
        var secondKey = reuseKey ? firstKey : Guid.NewGuid();
        using var first = BuildRequest(firstKey, product.Id);
        using var second = BuildRequest(secondKey, product.Id);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var responses = await Task.WhenAll(client.SendAsync(first, timeout.Token), client.SendAsync(second, timeout.Token));
        using var firstResponse = responses[0];
        using var secondResponse = responses[1];
        var created = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        var order = await created.Content.ReadFromJsonAsync<OrderDto>();
        Assert.NotNull(order);
        Assert.NotNull(created.Headers.Location);
        if (reuseKey)
        {
            var replay = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Equal(order.Id, (await replay.Content.ReadFromJsonAsync<OrderDto>())?.Id);
        }
        else
        {
            var rejected = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
            var problem = await rejected.Content.ReadFromJsonAsync<ProblemDetails>();
            Assert.NotNull(problem);
            Assert.True(problem.Extensions.ContainsKey("traceId"));
        }

        await using var verification = factory.Services.CreateAsyncScope();
        var database = verification.ServiceProvider.GetRequiredService<AppDbContext>();
        var stock = await database.Products.AsNoTracking().SingleAsync();
        Assert.Equal((1, 4), (stock.StockQuantity, stock.ReservedQuantity));
        var stored = await database.Orders.AsNoTracking().Include(item => item.Items).SingleAsync();
        var line = Assert.Single(stored.Items);
        Assert.Equal((order.Id, OrderStatus.Reserved, product.Id, 4, 10.25m),
            (stored.Id, stored.Status, line.ProductId, line.Quantity, line.UnitPrice));
        var movement = await database.StockMovements.AsNoTracking().SingleAsync();
        Assert.Equal(((long?)order.Id, product.Id, -4, 1, StockMovementSource.OrderReservation),
            (movement.OrderId, movement.ProductId, movement.QuantityDelta, movement.BalanceAfter, movement.Source));
    }

    [SqlServerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompetingExpiryWorkersReleaseStockOnceEvenDuringManualCancellation(bool includeManualCancellation)
    {
        var connection = Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)!;
        await using var schema = new SqlServerTestSchema(connection);
        await schema.InitializeAsync();
        var gate = new ConcurrentWriteGate<Order>(EntityState.Modified, includeManualCancellation ? 3 : 2);
        await using var factory = new ProductApiFactory(options =>
        {
            schema.Configure(options);
            options.AddInterceptors(gate);
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var clock = new SweepClock();
        long expiredId;
        long pendingId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var product = new Product { Name = "Expiring stock", Barcode = "EXPIRY-RACE", StockQuantity = 5, Price = 10m };
            database.Products.Add(product);
            await database.SaveChangesAsync(deadline.Token);
            var orders = new OrderService(scope.ServiceProvider.GetRequiredService<IOrderStore>(), clock);
            var expired = await orders.CreateAsync(Guid.NewGuid(), [new(product.Id, 3)], deadline.Token);
            expiredId = expired.Order.Id;
            clock.UtcNow = clock.UtcNow.AddMinutes(1);
            var pending = await orders.CreateAsync(Guid.NewGuid(), [new(product.Id, 1)], deadline.Token);
            pendingId = pending.Order.Id;
        }

        clock.UtcNow = clock.UtcNow.AddMinutes(14);
        var otherClock = new SweepClock { UtcNow = clock.UtcNow };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ReservationExpiry:Enabled"] = "true" }).Build();
        var scopes = factory.Services.GetRequiredService<IServiceScopeFactory>();
        using var firstWorker = new ReservationExpiryWorker(scopes, clock, configuration, NullLogger<ReservationExpiryWorker>.Instance);
        using var secondWorker = new ReservationExpiryWorker(scopes, otherClock, configuration, NullLogger<ReservationExpiryWorker>.Instance);
        try
        {
            await firstWorker.StartAsync(deadline.Token);
            await secondWorker.StartAsync(deadline.Token);
            if (includeManualCancellation)
            {
                using var response = await client.PostAsync($"/api/orders/{expiredId}/cancel", null, deadline.Token);
                Assert.Contains(response.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            }
            await Task.WhenAll(clock.SweepFinished.Task, otherClock.SweepFinished.Task).WaitAsync(deadline.Token);
        }
        finally
        {
            using var stopDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Task.WhenAll(firstWorker.StopAsync(stopDeadline.Token), secondWorker.StopAsync(stopDeadline.Token));
        }

        await using var verification = factory.Services.CreateAsyncScope();
        var read = verification.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(OrderStatus.Cancelled, (await read.Orders.SingleAsync(order => order.Id == expiredId)).Status);
        Assert.Equal(OrderStatus.Reserved, (await read.Orders.SingleAsync(order => order.Id == pendingId)).Status);
        var balance = await read.Products.SingleAsync();
        Assert.Equal((4, 1), (balance.StockQuantity, balance.ReservedQuantity));
        var release = await read.StockMovements.SingleAsync(item => item.Source == StockMovementSource.OrderCancellation);
        Assert.Equal(((long?)expiredId, 3, 4), (release.OrderId, release.QuantityDelta, release.BalanceAfter));
    }

    private static HttpRequestMessage BuildRequest(Guid key, int productId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderDto([new(productId, 4)]))
        };
        request.Headers.Add("Idempotency-Key", key.ToString());
        return request;
    }

    private sealed class SqlServerTheoryAttribute : TheoryAttribute
    {
        public SqlServerTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)))
            {
                Skip = $"Set {SqlServerTestSchema.ConnectionSetting} to a SQL Server tempdb connection.";
            }
        }
    }
}
