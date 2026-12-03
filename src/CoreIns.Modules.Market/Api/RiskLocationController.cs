using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Services;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Market.Api;

/// <summary><c>mkt.RiskLocation.resolve</c> (REQ-MKT-216): the State a risk is located in, a pure read sent as POST.</summary>
[ApiController]
[Route("api/mkt/v1/risk-locations")]
internal sealed class RiskLocationsController(MarketRiskLocationService service) : ControllerBase
{
    /// <summary>A pure read sent as POST, so it takes no Idempotency-Key.</summary>
    [HttpPost("resolve")]
    [SkipIdempotency]
    [Authorize(Policy = "mkt.RiskLocation.resolve")]
    public async Task<IActionResult> Resolve([FromBody] RiskLocationResolveRequest request, CancellationToken cancellationToken) =>
        Ok(await service.ResolveAsync(request, cancellationToken));
}

/// <summary><c>mkt.CrossBorder.check</c> and <c>mkt.CrossBorder.basis</c> (REQ-MKT-221/222): DOMESTIC, FOS or FOE and the authorisation.</summary>
[ApiController]
[Route("api/mkt/v1/cross-borders")]
internal sealed class CrossBordersController(MarketCrossBorderService service) : ControllerBase
{
    private static ValidAt? ParseValidAt(string? validAt) =>
        ConfigurationController.TryValidAt(validAt, out var parsed)
            ? parsed
            : throw new DomainException(DomainError.Of(ModuleCode.MKT, "CFG-VALIDATION", "validAt must be a date (yyyy-MM-dd) or an RFC 3339 instant."));

    /// <summary>A pure read sent as POST, so it takes no Idempotency-Key.</summary>
    [HttpPost("check")]
    [SkipIdempotency]
    [Authorize(Policy = "mkt.CrossBorder.check")]
    public async Task<IActionResult> Check([FromBody] CrossBorderCheckRequest request, [FromQuery] string? validAt, CancellationToken cancellationToken) =>
        Ok(await service.CheckAsync(request, ParseValidAt(validAt), cancellationToken));

    [HttpGet("basis")]
    [Authorize(Policy = "mkt.CrossBorder.basis")]
    public async Task<IActionResult> Basis([FromQuery] string? entity, [FromQuery] string? hostState, [FromQuery(Name = "class")] string? businessClass, [FromQuery] string? validAt) =>
        Ok(await service.BasisAsync(entity, hostState, businessClass, ParseValidAt(validAt)));
}
