using CoreIns.Modules.Channels.Commands;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Channels.Api;

/// <summary>REST facade of <c>chn.ApiProduct.*</c> (BO-CHN-08): the partner API catalogue.</summary>
[ApiController]
[Route("api/chn/v1/api-products")]
internal sealed class ApiProductsController(PartnerFoundationReader reader) : ControllerBase
{
    /// <summary>chn.ApiProduct.create.</summary>
    [HttpPost]
    [Authorize(Policy = "chn.ApiProduct.create")]
    public async Task<IResult> CreateAsync(
        [FromBody] ApiProductCreateRequest request, [FromServices] ICommandHandler<CreateApiProduct, ApiProductCreateResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CreateApiProduct(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.ApiProduct.list.</summary>
    [HttpGet]
    [Authorize(Policy = "chn.ApiProduct.list")]
    public async Task<IResult> ListAsync([FromQuery] string? state, [FromQuery] string? cursor, [FromQuery] int? limit, CancellationToken cancellationToken) =>
        Results.Ok(await reader.ListProductsAsync(state, cursor, limit, cancellationToken).ConfigureAwait(false));

    /// <summary>chn.ApiProduct.get.</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = "chn.ApiProduct.get")]
    public async Task<IResult> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await reader.GetProductAsync(id, cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);

    /// <summary>chn.ApiProduct.publish.</summary>
    [HttpPost("publish")]
    [Authorize(Policy = "chn.ApiProduct.publish")]
    public async Task<IResult> PublishAsync(
        [FromBody] ApiProductPublishRequest request, [FromServices] ICommandHandler<PublishApiProduct, ApiProductPublishResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new PublishApiProduct(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.ApiProduct.deprecate.</summary>
    [HttpPost("deprecate")]
    [Authorize(Policy = "chn.ApiProduct.deprecate")]
    public async Task<IResult> DeprecateAsync(
        [FromBody] ApiProductDeprecateRequest request, [FromServices] ICommandHandler<DeprecateApiProduct, ApiProductDeprecateResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DeprecateApiProduct(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.ApiProduct.retire.</summary>
    [HttpPost("retire")]
    [Authorize(Policy = "chn.ApiProduct.retire")]
    public async Task<IResult> RetireAsync(
        [FromBody] ApiProductRetireRequest request, [FromServices] ICommandHandler<RetireApiProduct, ApiProductRetireResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RetireApiProduct(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>REST facade of <c>chn.Partner.register</c> and <c>chn.Client.*</c> (BO-CHN-08): partner onboarding and the client lifecycle.</summary>
[ApiController]
[Route("api/chn/v1")]
internal sealed class PartnersController : ControllerBase
{
    /// <summary>chn.Partner.register.</summary>
    [HttpPost("partners/register")]
    [Authorize(Policy = "chn.Partner.register")]
    public async Task<IResult> RegisterAsync(
        [FromBody] PartnerRegisterRequest request, [FromServices] ICommandHandler<RegisterPartner, PartnerRegisterResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RegisterPartner(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Client.request.</summary>
    [HttpPost("clients/request")]
    [Authorize(Policy = "chn.Client.request")]
    public async Task<IResult> RequestAsync(
        [FromBody] ClientRequestRequest request, [FromServices] ICommandHandler<RequestClient, ClientRequestResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RequestClient(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Client.approve.</summary>
    [HttpPost("clients/approve")]
    [Authorize(Policy = "chn.Client.approve")]
    public async Task<IResult> ApproveAsync(
        [FromBody] ClientApproveRequest request, [FromServices] ICommandHandler<ApproveClient, ClientApproveResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ApproveClient(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Client.suspend.</summary>
    [HttpPost("clients/suspend")]
    [Authorize(Policy = "chn.Client.suspend")]
    public async Task<IResult> SuspendAsync(
        [FromBody] ClientSuspendRequest request, [FromServices] ICommandHandler<SuspendClient, ClientSuspendResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SuspendClient(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Client.revoke.</summary>
    [HttpPost("clients/revoke")]
    [Authorize(Policy = "chn.Client.revoke")]
    public async Task<IResult> RevokeAsync(
        [FromBody] ClientRevokeRequest request, [FromServices] ICommandHandler<RevokeClient, ClientRevokeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RevokeClient(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>REST facade of <c>chn.Webhook.*</c> (BO-CHN-08): subscribe, verify, pause, replay and the delivery log.</summary>
[ApiController]
[Route("api/chn/v1/webhooks")]
internal sealed class WebhooksController(PartnerFoundationReader reader) : ControllerBase
{
    /// <summary>chn.Webhook.subscribe.</summary>
    [HttpPost("subscribe")]
    [Authorize(Policy = "chn.Webhook.subscribe")]
    public async Task<IResult> SubscribeAsync(
        [FromBody] WebhookSubscribeRequest request, [FromServices] ICommandHandler<SubscribeWebhook, WebhookSubscribeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SubscribeWebhook(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Webhook.verify.</summary>
    [HttpPost("verify")]
    [Authorize(Policy = "chn.Webhook.verify")]
    public async Task<IResult> VerifyAsync(
        [FromBody] WebhookVerifyRequest request, [FromServices] ICommandHandler<VerifyWebhook, WebhookVerifyResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new VerifyWebhook(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Webhook.pause.</summary>
    [HttpPost("pause")]
    [Authorize(Policy = "chn.Webhook.pause")]
    public async Task<IResult> PauseAsync(
        [FromBody] WebhookPauseRequest request, [FromServices] ICommandHandler<PauseWebhook, WebhookPauseResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new PauseWebhook(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Webhook.replay.</summary>
    [HttpPost("replay")]
    [Authorize(Policy = "chn.Webhook.replay")]
    public async Task<IResult> ReplayAsync(
        [FromBody] WebhookReplayRequest request, [FromServices] ICommandHandler<ReplayWebhook, WebhookReplayResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ReplayWebhook(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.Webhook.deliveries.</summary>
    [HttpGet("deliveries")]
    [Authorize(Policy = "chn.Webhook.deliveries")]
    public async Task<IResult> DeliveriesAsync(
        [FromQuery] Guid? subscriptionId, [FromQuery] string? state, [FromQuery] string? cursor, [FromQuery] int? limit, CancellationToken cancellationToken) =>
        await reader.ListDeliveriesAsync(subscriptionId, state, cursor, limit, cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);
}
