using System.Text.Json.Serialization;
using NebimLab.Api.Models;

namespace NebimLab.Api.DTOs.Products;

public sealed record StockMovementDto(
    long Id, int ProductId, int QuantityDelta, int BalanceAfter, DateTime OccurredAtUtc,
    [property: JsonConverter(typeof(JsonStringEnumConverter<StockMovementSource>))] StockMovementSource Source,
    long? OrderId = null);
