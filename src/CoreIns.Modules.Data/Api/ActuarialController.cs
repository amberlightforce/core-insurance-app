using CoreIns.Modules.Data.Commands;
using CoreIns.Modules.Data.Contracts.Api;
using CoreIns.Modules.Data.Services.Actuarial;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Data.Api;

/// <summary>REST facade of the actuarial supply to FIN and of the SCR results intake (BO-DAT-09; contracts/openapi/dat.yaml).</summary>
[ApiController]
internal sealed class ActuarialController : ControllerBase
{
    [HttpPost("api/dat/v1/actuarial/input-set")]
    [Authorize(Policy = "dat.Actuarial.inputSet")]
    public async Task<IResult> InputSetAsync([FromBody] ActuarialInputSetRequest request, [FromServices] ICommandHandler<CreateActuarialInputSet, ActuarialInputSetResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CreateActuarialInputSet(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/dat/v1/actuarial/run")]
    [Authorize(Policy = "dat.Actuarial.run")]
    public async Task<IResult> RunAsync([FromBody] ActuarialRunRequest request, [FromServices] ICommandHandler<RunActuarial, ActuarialRunResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RunActuarial(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/dat/v1/actuarial-result-sets/submit")]
    [Authorize(Policy = "dat.ActuarialResultSet.submit")]
    public async Task<IResult> SubmitResultSetAsync([FromBody] ActuarialResultSetSubmitRequest request, [FromServices] ICommandHandler<SubmitActuarialResultSet, ActuarialResultSetSubmitResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SubmitActuarialResultSet(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/dat/v1/actuarial/supersede")]
    [Authorize(Policy = "dat.Actuarial.supersede")]
    public async Task<IResult> SupersedeAsync([FromBody] ActuarialSupersedeRequest request, [FromServices] ICommandHandler<SupersedeActuarialRun, ActuarialSupersedeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SupersedeActuarialRun(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/dat/v1/scr-results/submit")]
    [Authorize(Policy = "dat.ScrResults.submit")]
    public async Task<IResult> ScrSubmitAsync([FromBody] ScrResultsSubmitRequest request, [FromServices] ICommandHandler<SubmitScrResults, ScrResultsSubmitResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SubmitScrResults(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/dat/v1/scr-results/accept")]
    [Authorize(Policy = "dat.ScrResults.accept")]
    public async Task<IResult> ScrAcceptAsync([FromBody] ScrResultsAcceptRequest request, [FromServices] ICommandHandler<AcceptScrResults, ScrResultsAcceptResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new AcceptScrResults(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpGet("api/dat/v1/scr-results/{id}")]
    [Authorize(Policy = "dat.ScrResults.get")]
    public async Task<IResult> ScrGetAsync(string id, [FromServices] ScrResults scr, CancellationToken cancellationToken) =>
        (await scr.GetAsync(id, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
