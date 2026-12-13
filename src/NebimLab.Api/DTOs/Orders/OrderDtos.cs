using System.Text.Json.Serialization;
using NebimLab.Domain.Orders;

namespace NebimLab.Api.DTOs.Orders;

public sealed record CreateOrderDto(List<CreateOrderItemDto> Items);

public sealed record CreateOrderItemDto(int ProductId, int Quantity);

public sealed record OrderDto(
    long Id,
    [property: JsonConverter(typeof(JsonStringEnumConverter<OrderStatus>))] OrderStatus Status,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    IReadOnlyList<OrderItemDto> Items);

public sealed record OrderItemDto(int ProductId, int Quantity, decimal UnitPrice);

public sealed record OrderSummaryDto(
    long Id,
    [property: JsonConverter(typeof(JsonStringEnumConverter<OrderStatus>))] OrderStatus Status,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    int ItemCount);
