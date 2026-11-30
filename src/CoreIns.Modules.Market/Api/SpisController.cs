using CoreIns.Modules.Market.Commands;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Market.Api;

/// <summary><c>mkt.Spi.catalogue</c>, <c>mkt.Spi.bind</c> and <c>mkt.Spi.suspend</c> (BO-MKT-09, REQ-MKT-081, REQ-MKT-002, REQ-MKT-124).</summary>
[ApiController]
[Route("api/mkt/v1/spis")]
internal sealed class SpisController(MarketSpiService service) : ControllerBase
{
    [HttpGet("catalogue")]
    [Authorize(Policy = "mkt.Spi.catalogue")]
    public async Task<IResult> CatalogueAsync([FromQuery] SpiStatus? status, CancellationToken ct) =>
        Results.Ok(await service.CatalogueAsync(status, ct).ConfigureAwait(false));

    [HttpPost("bind")]
    [Authorize(Policy = "mkt.Spi.bind")]
    public async Task<IResult> BindAsync([FromBody] SpiBindRequest request,
        [FromServices] ICommandHandler<BindSpi, SpiBindResponse> handler, CancellationToken ct) =>
        (await handler.HandleAsync(new BindSpi(request), ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("suspend")]
    [Authorize(Policy = "mkt.Spi.suspend")]
    public async Task<IResult> SuspendAsync([FromBody] SpiSuspendRequest request,
        [FromServices] ICommandHandler<SuspendSpi, SpiSuspendResponse> handler, CancellationToken ct) =>
        (await handler.HandleAsync(new SuspendSpi(request), ct).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
