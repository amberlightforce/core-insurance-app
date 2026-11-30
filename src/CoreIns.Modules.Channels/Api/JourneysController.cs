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

/// <summary>
/// REST facade of the customer quote-and-buy journeys (BO-CHN-06): <c>chn.Journey.*</c>, <c>chn.Quote.startMotor/startHome</c> and
/// <c>chn.Purchase.confirm</c>. Callers are linked customers or anonymous prospects (role <c>Anonymous.Prospect</c>, behind the bot hook);
/// every journey belongs to the identity that started it.
/// </summary>
[ApiController]
[Route("api/chn/v1")]
internal sealed class JourneysController : ControllerBase
{
    /// <summary>chn.Journey.start</summary>
    [HttpPost("journeys/start")]
    [Authorize(Policy = "chn.Journey.start")]
    public async Task<IResult> StartAsync([FromBody] JourneyStartRequest request, [FromServices] ICommandHandler<StartJourney, JourneyStartResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new StartJourney(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Journey.save</summary>
    [HttpPost("journeys/save")]
    [Authorize(Policy = "chn.Journey.save")]
    public async Task<IResult> SaveAsync([FromBody] JourneySaveRequest request, [FromServices] ICommandHandler<SaveJourney, JourneySaveResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SaveJourney(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Journey.resume</summary>
    [HttpPost("journeys/resume")]
    [Authorize(Policy = "chn.Journey.resume")]
    public async Task<IResult> ResumeAsync([FromBody] JourneyResumeRequest request, [FromServices] ICommandHandler<ResumeJourney, JourneyResumeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ResumeJourney(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Journey.abandon</summary>
    [HttpPost("journeys/abandon")]
    [Authorize(Policy = "chn.Journey.abandon")]
    public async Task<IResult> AbandonAsync([FromBody] JourneyAbandonRequest request, [FromServices] ICommandHandler<AbandonJourney, JourneyAbandonResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new AbandonJourney(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Quote.startMotor</summary>
    [HttpPost("quotes/start-motor")]
    [Authorize(Policy = "chn.Quote.startMotor")]
    public async Task<IResult> StartMotorAsync([FromBody] QuoteStartMotorRequest request, [FromServices] ICommandHandler<StartMotorQuote, QuoteStartMotorResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new StartMotorQuote(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Quote.startHome</summary>
    [HttpPost("quotes/start-home")]
    [Authorize(Policy = "chn.Quote.startHome")]
    public async Task<IResult> StartHomeAsync([FromBody] QuoteStartHomeRequest request, [FromServices] ICommandHandler<StartHomeQuote, QuoteStartHomeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new StartHomeQuote(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Purchase.confirm</summary>
    [HttpPost("purchases/confirm")]
    [Authorize(Policy = "chn.Purchase.confirm")]
    public async Task<IResult> ConfirmPurchaseAsync([FromBody] PurchaseConfirmRequest request, [FromServices] ICommandHandler<ConfirmPurchase, PurchaseConfirmResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ConfirmPurchase(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
