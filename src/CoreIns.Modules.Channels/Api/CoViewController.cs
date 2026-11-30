using CoreIns.Modules.Channels.Commands;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Channels.Api;

/// <summary>REST facade of <c>chn.CoView.*</c> (REQ-CHN-307, BO-CHN-11): consented, read-only, time-boxed, audited contact-centre co-view.</summary>
[ApiController]
[Route("api/chn/v1/co-view")]
internal sealed class CoViewController : ControllerBase
{
    /// <summary>chn.CoView.consent: the customer gets the code to read out.</summary>
    [HttpPost("consent")]
    [Authorize(Policy = "chn.CoView.consent")]
    public async Task<IResult> ConsentAsync([FromServices] ICommandHandler<IssueCoViewConsent, CoViewConsentResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new IssueCoViewConsent(), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.CoView.start: the agent enters the code.</summary>
    [HttpPost("start")]
    [Authorize(Policy = "chn.CoView.start")]
    public async Task<IResult> StartAsync([FromBody] CoViewStartRequest request, [FromServices] ICommandHandler<StartCoView, CoViewStartResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new StartCoView(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.CoView.end: the agent closes the session.</summary>
    [HttpPost("end")]
    [Authorize(Policy = "chn.CoView.end")]
    public async Task<IResult> EndAsync([FromBody] CoViewEndRequest request, [FromServices] ICommandHandler<EndCoView, CoViewEndResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new EndCoView(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
