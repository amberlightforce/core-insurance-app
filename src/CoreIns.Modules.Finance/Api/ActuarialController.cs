using CoreIns.Modules.Finance.Commands;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Finance.Api;

/// <summary>Permissions of the actuarial operations (the operations' <c>x-permission</c>).</summary>
internal static class ActuarialPermissions
{
    public const string Submit = "fin.ActuarialResults.submit";
    public const string Validate = "fin.ActuarialResults.validate";
    public const string Approve = "fin.ActuarialResults.approve";
    public const string Reject = "fin.ActuarialResults.reject";
    public const string Get = "fin.ActuarialResults.get";
    public const string Extract = "fin.ActuarialInputs.extract";
}

/// <summary>REST facade of <c>fin.ActuarialResults.*</c> (BO-FIN-14b, REQ-FIN-009, -273..-278): submit, validate, approve (posts once), reject and get.</summary>
[ApiController]
[Route("api/fin/v1/actuarial-results")]
internal sealed class ActuarialResultsController : ControllerBase
{
    [HttpPost("submit")]
    [Authorize(Policy = ActuarialPermissions.Submit)]
    public async Task<IResult> SubmitAsync([FromBody] ActuarialResultsSubmitRequest request, [FromServices] ICommandHandler<SubmitActuarialResults, ActuarialResultsSubmitResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SubmitActuarialResults(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("validate")]
    [Authorize(Policy = ActuarialPermissions.Validate)]
    public async Task<IResult> ValidateAsync([FromBody] ActuarialResultsValidateRequest request, [FromServices] ActuarialService service, CancellationToken cancellationToken) =>
        (await service.ValidateAsync(request, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("approve")]
    [Authorize(Policy = ActuarialPermissions.Approve)]
    public async Task<IResult> ApproveAsync([FromBody] ActuarialResultsApproveRequest request, [FromServices] ICommandHandler<ApproveActuarialResults, ActuarialResultsApproveResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ApproveActuarialResults(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("reject")]
    [Authorize(Policy = ActuarialPermissions.Reject)]
    public async Task<IResult> RejectAsync([FromBody] ActuarialResultsRejectRequest request, [FromServices] ICommandHandler<RejectActuarialResults, ActuarialResultsRejectResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RejectActuarialResults(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpGet("{id}")]
    [Authorize(Policy = ActuarialPermissions.Get)]
    public async Task<IResult> GetAsync(string id, [FromServices] ActuarialService service, CancellationToken cancellationToken) =>
        (await service.GetAsync(id, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>REST facade of <c>fin.ActuarialInputs.extract</c> (BO-FIN-14b, REQ-FIN-279): the policy and claim extract with control totals, for DAT.</summary>
[ApiController]
[Route("api/fin/v1/actuarial-inputs")]
internal sealed class ActuarialInputsController : ControllerBase
{
    [HttpPost("extract")]
    [Authorize(Policy = ActuarialPermissions.Extract)]
    public async Task<IResult> ExtractAsync([FromBody] ActuarialInputsExtractRequest request, [FromServices] ActuarialService service, CancellationToken cancellationToken) =>
        (await service.ExtractAsync(request, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
