using CoreIns.Modules.Party.Commands;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Party.Api;

/// <summary>REST facade of <c>pty.LifeEvent.*</c> (BO-PTY-13, REQ-PTY-113).</summary>
[ApiController]
[Route("api/pty/v1/life-events")]
internal sealed class LifeEventsController : ControllerBase
{
    /// <summary>pty.LifeEvent.start.</summary>
    [HttpPost("start")]
    [Authorize(Policy = "pty.LifeEvent.start")]
    public async Task<IResult> StartAsync(
        [FromBody] LifeEventStartRequest request, [FromServices] ICommandHandler<StartLifeEvent, LifeEventStartResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new StartLifeEvent(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pty.LifeEvent.complete.</summary>
    [HttpPost("complete")]
    [Authorize(Policy = "pty.LifeEvent.complete")]
    public async Task<IResult> CompleteAsync(
        [FromBody] LifeEventCompleteRequest request, [FromServices] ICommandHandler<CompleteLifeEvent, LifeEventCompleteResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CompleteLifeEvent(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pty.LifeEvent.reverse.</summary>
    [HttpPost("reverse")]
    [Authorize(Policy = "pty.LifeEvent.reverse")]
    public async Task<IResult> ReverseAsync(
        [FromBody] LifeEventReverseRequest request, [FromServices] ICommandHandler<ReverseLifeEvent, LifeEventReverseResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ReverseLifeEvent(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
