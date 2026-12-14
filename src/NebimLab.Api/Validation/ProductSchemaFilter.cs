using Microsoft.OpenApi;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.DTOs.Orders;
using NebimLab.Api.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace NebimLab.Api.Validation;

internal sealed class ProductSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type == typeof(CreateOrderDto) && schema.Properties?["items"] is OpenApiSchema lines)
        {
            lines.MinItems = 1;
            lines.MaxItems = CreateOrderValidator.MaxLines;
            lines.Description = "Her ürün yalnızca bir kez yer alabilir.";
            return;
        }
        if (context.Type == typeof(CreateOrderItemDto) && schema.Properties is { } item)
        {
            ((OpenApiSchema)item["productId"]).Minimum = "1";
            ((OpenApiSchema)item["quantity"]).Minimum = "1";
            return;
        }
        var update = context.Type == typeof(UpdateProductDto);
        if (!update && context.Type != typeof(CreateProductDto)) return;
        if (schema is not OpenApiSchema { Properties: { } fields } product) return;

        product.Required ??= new HashSet<string>();
        void Require(string name)
        {
            product.Required.Add(name);
            if (fields[name] is OpenApiSchema property)
                property.Type &= ~JsonSchemaType.Null;
        }

        foreach (var (name, length) in new[] { ("name", Product.NameMaxLength), ("barcode", Product.BarcodeMaxLength) })
        {
            Require(name);
            var text = (OpenApiSchema)fields[name];
            text.MinLength = 1;
            text.MaxLength = length;
            text.Pattern = @"\S";
        }
        Require("price");
        var price = (OpenApiSchema)fields["price"];
        price.Minimum = ProductLimits.MinimumPrice.ToString(System.Globalization.CultureInfo.InvariantCulture);
        price.Maximum = ProductLimits.MaximumPrice.ToString(System.Globalization.CultureInfo.InvariantCulture);
        price.MultipleOf = ProductLimits.MinimumPrice;
        price.Description = "En fazla iki ondalık basamak, sondaki sıfırlar dahil.";
        if (update) Require("stockQuantity");
        ((OpenApiSchema)fields["stockQuantity"]).Minimum = "0";
        ((OpenApiSchema)fields["categoryId"]).Minimum = "1";
    }
}

internal sealed class ProductQueryFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (!context.MethodInfo.GetParameters().Any(p => p.ParameterType == typeof(ProductListQuery))
            || operation.Parameters is null) return;
        foreach (var parameter in operation.Parameters.OfType<OpenApiParameter>())
        {
            if (parameter.Schema is not OpenApiSchema field) continue;
            switch (parameter.Name?.ToLowerInvariant())
            {
                case "name": field.MaxLength = Product.NameMaxLength; break;
                case "barcode": field.MaxLength = Product.BarcodeMaxLength; break;
                case "categoryid": field.Minimum = "1"; break;
                case "page":
                    field.Minimum = "1";
                    parameter.Description = "Sayfa başlangıcı (page - 1) × pageSize en fazla 2.147.483.647 olabilir.";
                    break;
                case "pagesize":
                    field.Minimum = "1";
                    field.Maximum = ProductListQuery.MaxPageSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    break;
            }
        }
    }
}
