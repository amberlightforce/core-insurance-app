using CoreIns.Modules.Migration.Commands;
using CoreIns.Modules.Migration.Services.Decommission;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Migration.Api;

/// <summary>REST facade of the legacy decommissioning checklist (BO-MIG-15; contracts/openapi/mig.yaml mig.Decommission.*).</summary>
[ApiController]
[Route("api/mig/v1/decommission")]
internal sealed class DecommissionController : ControllerBase
{
    [HttpGet("checklist")]
    [Authorize(Policy = "mig.Decommission.checklist")]
    public async Task<IResult> ChecklistAsync([FromServices] DecommissionService service, CancellationToken cancellationToken) =>
        (await service.ChecklistAsync(cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("attest")]
    [Authorize(Policy = "mig.Decommission.attest")]
    public async Task<IResult> AttestAsync([FromBody] DecommissionAttestBody body, [FromServices] ICommandHandler<AttestDecommission, DecommissionChecklistView> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new AttestDecommission(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("confirm")]
    [Authorize(Policy = "mig.Decommission.confirm")]
    public async Task<IResult> ConfirmAsync([FromBody] DecommissionConfirmBody body, [FromServices] ICommandHandler<ConfirmDecommission, DecommissionChecklistView> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ConfirmDecommission(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
