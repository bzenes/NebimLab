using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NebimLab.Api.DTOs.Orders;
using NebimLab.Application.Orders;
using NebimLab.Domain.Orders;
using NebimLab.Api.Security;

namespace NebimLab.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class OrdersController(OrderService service) : ControllerBase
{
    [HttpPost]
    [Authorize(Policy = ApiSecurity.OrderPlace)]
    public async Task<ActionResult<OrderDto>> Create(
        CreateOrderDto request,
        [FromHeader(Name = "Idempotency-Key")] Guid? key,
        [FromServices] IValidator<CreateOrderDto> validator,
        CancellationToken cancellationToken)
    {
        if (key is null || key == Guid.Empty)
        {
            ModelState.AddModelError("Idempotency-Key", "Boş olmayan bir UUID gönderilmelidir.");
        }

        var validation = await validator.ValidateAsync(request, cancellationToken);
        foreach (var error in validation.Errors)
        {
            ModelState.TryAddModelError(error.PropertyName, error.ErrorMessage);
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var lines = request.Items.Select(item => new OrderLine(item.ProductId, item.Quantity)).ToArray();
        var result = await service.CreateAsync(key!.Value, lines, cancellationToken);
        var response = ToDto(result.Order);
        return result.Created ? CreatedAtAction(nameof(Get), new { id = response.Id }, response) : Ok(response);
    }

    [HttpGet("{id:long}")]
    [Authorize(Policy = ApiSecurity.OrderRead)]
    public async Task<ActionResult<OrderDto>> Get(long id, CancellationToken cancellationToken) =>
        OrderResult(await service.GetAsync(id, cancellationToken));

    [HttpPost("{id:long}/cancel")]
    [Authorize(Policy = ApiSecurity.OrderPlace)]
    public async Task<ActionResult<OrderDto>> Cancel(long id, CancellationToken cancellationToken) =>
        OrderResult(await service.ChangeStatusAsync(id, OrderStatus.Cancelled, cancellationToken));

    [HttpPost("{id:long}/fulfill")]
    [Authorize(Policy = ApiSecurity.OrderFulfill)]
    public async Task<ActionResult<OrderDto>> Fulfill(long id, CancellationToken cancellationToken) =>
        OrderResult(await service.ChangeStatusAsync(id, OrderStatus.Fulfilled, cancellationToken));

    private ActionResult<OrderDto> OrderResult(Order? order) =>
        order is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, detail: "Sipariş bulunamadı.")
            : Ok(ToDto(order));

    private static OrderDto ToDto(Order order) =>
        new(order.Id, order.Status, order.CreatedAtUtc, order.ExpiresAtUtc, order.Items
            .OrderBy(item => item.ProductId)
            .Select(item => new OrderItemDto(item.ProductId, item.Quantity, item.UnitPrice)).ToArray());
}
