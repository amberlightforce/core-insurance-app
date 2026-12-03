using CoreIns.Modules.Policy.Commands.Renewal;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.SharedKernel.Results;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Policy.Api;

/// <summary>Permission names of the renewal run operations (the operations' <c>x-permission</c>).</summary>
internal static class RenewalRunPermissions
{
    public const string Start = "pol.RenewalRun.start";
    public const string Pause = "pol.RenewalRun.pause";
    public const string RetryItem = "pol.RenewalRun.retryItem";
    public const string List = "pol.RenewalRun.list";
    public const string Get = "pol.RenewalRun.get";
}

/// <summary>REST facade of <c>pol.RenewalRun.*</c> (BO-POL-10): thin, commands through the pipeline. The batch itself runs on the worker role.</summary>
[ApiController]
[Route("api/pol/v1/renewal-runs")]
internal sealed class RenewalRunController : ControllerBase
{
    /// <summary>pol.RenewalRun.start: select the terms in the window and queue them (or resume a paused run).</summary>
    [HttpPost("start")]
    [Authorize(Policy = RenewalRunPermissions.Start)]
    public async Task<IResult> StartAsync(
        [FromBody] RenewalRunStartRequest request, [FromServices] ICommandHandler<StartRenewalRun, RenewalRunStartResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new StartRenewalRun(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pol.RenewalRun.pause.</summary>
    [HttpPost("pause")]
    [Authorize(Policy = RenewalRunPermissions.Pause)]
    public async Task<IResult> PauseAsync(
        [FromBody] RenewalRunPauseRequest request, [FromServices] ICommandHandler<PauseRenewalRun, RenewalRunPauseResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new PauseRenewalRun(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pol.RenewalRun.retryItem.</summary>
    [HttpPost("retry-item")]
    [Authorize(Policy = RenewalRunPermissions.RetryItem)]
    public async Task<IResult> RetryItemAsync(
        [FromBody] RenewalRunRetryItemRequest request, [FromServices] ICommandHandler<RetryRenewalRunItem, RenewalRunRetryItemResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RetryRenewalRunItem(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pol.RenewalRun.list: the newest runs of the legal entity with counters (no items).</summary>
    [HttpGet]
    [Authorize(Policy = RenewalRunPermissions.List)]
    public async Task<IResult> ListAsync([FromServices] RenewalRunReader reader, CancellationToken cancellationToken) =>
        Results.Ok(await reader.ListAsync(PolicyQueryContext.LegalEntity(HttpContext.RequestServices), cancellationToken).ConfigureAwait(false));

    /// <summary>pol.RenewalRun.get: one run with its counters and up to 500 items, failed ones first (the console polls it).</summary>
    [HttpGet("{id}")]
    [Authorize(Policy = RenewalRunPermissions.Get)]
    public async Task<IResult> GetAsync(string id, [FromServices] RenewalRunReader reader, CancellationToken cancellationToken)
    {
        var view = Guid.TryParse(id, out var runId)
            ? await reader.GetAsync(runId, cancellationToken, PolicyQueryContext.LegalEntity(HttpContext.RequestServices)).ConfigureAwait(false)
            : null;
        Result<RenewalRunView> result = view is null ? RenewalRunSupport.NotFound() : view;
        return result.ToHttpResult(HttpContext);
    }
}
