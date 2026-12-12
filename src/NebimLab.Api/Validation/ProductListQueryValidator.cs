using FluentValidation;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Models;

namespace NebimLab.Api.Validation;

internal sealed class ProductListQueryValidator : AbstractValidator<ProductListQuery>
{
    public ProductListQueryValidator()
    {
        RuleFor(query => query.Name).MaximumLength(Product.NameMaxLength)
            .WithMessage("Ürün adı araması en fazla {MaxLength} karakter olabilir.");
        RuleFor(query => query.Barcode).MaximumLength(Product.BarcodeMaxLength)
            .WithMessage("Barkod araması en fazla {MaxLength} karakter olabilir.");
        RuleFor(query => query.CategoryId).GreaterThan(0).WithMessage("Kategori kimliği pozitif olmalıdır.");

        RuleFor(query => query.PageSize).InclusiveBetween(1, ProductListQuery.MaxPageSize)
            .WithMessage("Sayfa boyutu 1 ile {To} arasında olmalıdır.");
        RuleFor(query => query.Page).Cascade(CascadeMode.Stop)
            .GreaterThanOrEqualTo(1).WithMessage("Sayfa numarası en az 1 olmalıdır.")
            .Must((query, page) => (page - 1L) * query.PageSize <= int.MaxValue)
            .WithMessage("Sayfa numarası, seçilen sayfa boyutu için çok büyük.");
    }
}
