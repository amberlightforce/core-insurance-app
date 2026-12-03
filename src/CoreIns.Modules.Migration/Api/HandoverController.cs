using CoreIns.Modules.Migration.Commands;
using CoreIns.Modules.Migration.Services.Handover;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Migration.Api;

/// <summary>REST facade of the bureau and fiscal hand-over units (BO-MIG-14; contracts/openapi/mig.yaml mig.Handover.*).</summary>
[ApiController]
[Route("api/mig/v1/handover-units")]
internal sealed class HandoverController : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = "mig.Handover.list")]
    public async Task<IResult> ListAsync(
        [FromQuery] Guid? waveId, [FromQuery] string? kind, [FromQuery] string? state, [FromQuery] int? limit, [FromQuery] int? offset, [FromServices] HandoverService service, CancellationToken cancellationToken) =>
        (await service.ListAsync(waveId, kind, state, limit, offset, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("register")]
    [Authorize(Policy = "mig.Handover.register")]
    public async Task<IResult> RegisterAsync([FromBody] HandoverRegisterBody body, [FromServices] ICommandHandler<RegisterHandoverUnit, HandoverUnitView> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RegisterHandoverUnit(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("handoff")]
    [Authorize(Policy = "mig.Handover.handoff")]
    public async Task<IResult> HandoffAsync([FromBody] HandoverHandoffBody body, [FromServices] ICommandHandler<HandoffHandoverUnits, HandoverFileView> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new HandoffHandoverUnits(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("confirm")]
    [Authorize(Policy = "mig.Handover.confirm")]
    public async Task<IResult> ConfirmAsync([FromBody] HandoverConfirmBody body, [FromServices] ICommandHandler<ConfirmHandoverUnit, HandoverUnitView> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ConfirmHandoverUnit(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
