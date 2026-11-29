using CoreIns.Modules.Channels.Commands;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Channels.Api;

/// <summary>REST facade of <c>chn.PortalClaim.*</c> (BO-CHN-07): the customer reports a claim, lists and tracks own claims, proposes a payee.</summary>
[ApiController]
[Route("api/chn/v1/portal/claims")]
internal sealed class PortalClaimsController(PortalClaimReader reader) : ControllerBase
{
    /// <summary>chn.PortalClaim.list.</summary>
    [HttpGet]
    [Authorize(Policy = "chn.PortalClaim.list")]
    public async Task<IResult> ListAsync([FromQuery] string? state, [FromQuery] string? cursor, [FromQuery] int? limit, CancellationToken cancellationToken) =>
        await reader.ListAsync(state, cursor, limit, cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);

    /// <summary>chn.PortalClaim.getTracking.</summary>
    [HttpGet("{no}")]
    [Authorize(Policy = "chn.PortalClaim.getTracking")]
    public async Task<IResult> GetAsync(string no, CancellationToken cancellationToken) =>
        await reader.GetAsync(no, cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);

    /// <summary>chn.PortalClaim.report.</summary>
    [HttpPost("report")]
    [Authorize(Policy = "chn.PortalClaim.report")]
    public async Task<IResult> ReportAsync(
        [FromBody] PortalClaimReportRequest request, [FromServices] ICommandHandler<ReportPortalClaim, PortalClaimReportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ReportPortalClaim(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PortalClaim.proposePayee.</summary>
    [HttpPost("{no}/payee-proposal")]
    [Authorize(Policy = "chn.PortalClaim.proposePayee")]
    public async Task<IResult> ProposePayeeAsync(
        string no, [FromBody] PortalClaimPayeeProposalRequest request, [FromServices] ICommandHandler<ProposeClaimPayee, PortalClaimPayeeProposalResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ProposeClaimPayee(no, request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>REST facade of the partner claim resource (BO-CHN-07): <c>chn.PartnerClaim.report</c> and <c>chn.PartnerClaim.getTracking</c>.</summary>
[ApiController]
[Route("api/chn/v1/claims")]
internal sealed class PartnerClaimsController(PartnerClaimReader reader) : ControllerBase
{
    /// <summary>chn.PartnerClaim.report.</summary>
    [HttpPost]
    [Authorize(Policy = "chn.PartnerClaim.report")]
    public async Task<IResult> ReportAsync(
        [FromBody] PartnerClaimReportRequest request, [FromServices] ICommandHandler<ReportPartnerClaim, PartnerClaimReportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ReportPartnerClaim(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PartnerClaim.getTracking.</summary>
    [HttpGet("{no}/tracking")]
    [Authorize(Policy = "chn.PartnerClaim.getTracking")]
    public async Task<IResult> GetTrackingAsync(string no, CancellationToken cancellationToken) =>
        await reader.GetAsync(no, cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);
}
