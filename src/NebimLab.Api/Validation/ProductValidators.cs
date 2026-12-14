using System.Linq.Expressions;
using FluentValidation;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Models;

namespace NebimLab.Api.Validation;

internal static class ProductLimits
{
    internal const decimal MinimumPrice = 0.01m;
    internal const decimal MaximumPrice = 999_999_999m;
}

internal sealed class CreateProductValidator : ProductInputValidator<CreateProductDto>
{
    public CreateProductValidator() : base(dto => dto.Name, dto => dto.Barcode, dto => dto.Price)
    {
        RuleFor(dto => dto.CategoryId).GreaterThan(0).WithMessage("Kategori kimliği pozitif olmalıdır.");
        RuleFor(dto => dto.StockQuantity)
            .GreaterThanOrEqualTo(0).WithMessage("Stok miktarı negatif olamaz.");
    }
}

internal sealed class UpdateProductValidator : ProductInputValidator<UpdateProductDto>
{
    public UpdateProductValidator() : base(dto => dto.Name, dto => dto.Barcode, dto => dto.Price)
    {
        RuleFor(dto => dto.CategoryId).GreaterThan(0).WithMessage("Kategori kimliği pozitif olmalıdır.");
        RuleFor(dto => dto.StockQuantity).Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Stok miktarı zorunludur.")
            .GreaterThanOrEqualTo(0).WithMessage("Stok miktarı negatif olamaz.");
    }
}

internal abstract class ProductInputValidator<T> : AbstractValidator<T>
{
    protected ProductInputValidator(
        Expression<Func<T, string?>> name,
        Expression<Func<T, string?>> barcode,
        Expression<Func<T, decimal>> price)
    {
        RuleFor(name).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Ürün adı zorunludur.")
            .MaximumLength(Product.NameMaxLength).WithMessage("Ürün adı en fazla {MaxLength} karakter olabilir.");

        RuleFor(barcode).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Barkod zorunludur.")
            .MaximumLength(Product.BarcodeMaxLength)
            .WithMessage("Barkod en fazla {MaxLength} karakter olabilir.");

        RuleFor(price).Cascade(CascadeMode.Stop)
            .InclusiveBetween(ProductLimits.MinimumPrice, ProductLimits.MaximumPrice)
            .WithMessage("Fiyat 0,01 ile 999.999.999 arasında olmalıdır.")
            .Must(value => value.Scale <= 2)
            .WithMessage("Fiyat en fazla iki ondalık basamak içerebilir.");
    }
}
