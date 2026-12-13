using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NebimLab.Api.Security;
using NebimLab.Api.Services;

namespace NebimLab.Api.Controllers;

[ApiController]
[Route("api/integrations/supplier-catalog")]
[Authorize(Policy = ApiSecurity.CatalogWrite)]
public sealed class SupplierCatalogController(SupplierCatalogImporter importer) : ControllerBase
{
    [HttpPost("import")]
    [ProducesResponseType<SupplierCatalogImportResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<SupplierCatalogImportResult>> Import(CancellationToken cancellationToken) =>
        Ok(await importer.ImportAsync(cancellationToken));
}
