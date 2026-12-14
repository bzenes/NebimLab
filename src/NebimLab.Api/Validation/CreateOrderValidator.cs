using FluentValidation;
using NebimLab.Api.DTOs.Orders;

namespace NebimLab.Api.Validation;

internal sealed class CreateOrderValidator : AbstractValidator<CreateOrderDto>
{
    internal const int MaxLines = 50;

    public CreateOrderValidator()
    {
        RuleFor(request => request.Items).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Sipariş en az bir kalem içermelidir.")
            .Must(items => items.Count <= MaxLines).WithMessage("Sipariş en fazla 50 kalem içerebilir.")
            .Must(items => items.GroupBy(item => item?.ProductId).All(group => group.Key is null || group.Count() == 1))
            .WithMessage("Bir ürün siparişte yalnızca bir kez yer alabilir.");

        RuleForEach(request => request.Items).Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Sipariş kalemi boş olamaz.")
            .ChildRules(item =>
            {
                item.RuleFor(line => line.ProductId).GreaterThan(0).WithMessage("Ürün kimliği pozitif olmalıdır.");
                item.RuleFor(line => line.Quantity).GreaterThan(0).WithMessage("Sipariş miktarı pozitif olmalıdır.");
            });
    }
}
