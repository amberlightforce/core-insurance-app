using CoreIns.Modules.Migration.Commands;
using CoreIns.Modules.Migration.Services.Coexistence;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Migration.Api;

/// <summary>REST facade of the misdirected-payment queue (BO-MIG-13; contracts/openapi/mig.yaml mig.MisdirectedPayment.*).</summary>
[ApiController]
[Route("api/mig/v1/misdirected-payments")]
internal sealed class MisdirectedPaymentController : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = "mig.MisdirectedPayment.list")]
    public async Task<IResult> ListAsync([FromQuery] string? status, [FromQuery] int? limit, [FromQuery] int? offset, [FromServices] PaymentRerouting service, CancellationToken cancellationToken) =>
        (await service.ListAsync(status, limit, offset, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("handoff")]
    [Authorize(Policy = "mig.MisdirectedPayment.handoff")]
    public async Task<IResult> HandoffAsync([FromBody] HandoffBody body, [FromServices] ICommandHandler<HandoffMisdirectedPayments, HandoffView> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new HandoffMisdirectedPayments(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("acknowledge")]
    [Authorize(Policy = "mig.MisdirectedPayment.acknowledge")]
    public async Task<IResult> AcknowledgeAsync([FromBody] AcknowledgeBody body, [FromServices] ICommandHandler<AcknowledgeMisdirectedPayment, MisdirectedPaymentView> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new AcknowledgeMisdirectedPayment(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
