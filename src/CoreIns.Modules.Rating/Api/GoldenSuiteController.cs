using CoreIns.Modules.Rating.Commands;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Rating.Api;

/// <summary>REST facade of the golden test suites (BO-RAT-07).</summary>
[ApiController]
[Route("api/rat/v1/golden-suites")]
internal sealed class GoldenSuiteController : ControllerBase
{
    /// <summary>rat.GoldenSuite.run: run the golden cases against a candidate artefact.</summary>
    [HttpPost("run")]
    [Authorize(Policy = "rat.GoldenSuite.run")]
    public async Task<IResult> RunAsync(
        [FromBody] GoldenSuiteRunRequest request,
        [FromServices] ICommandHandler<RunGoldenSuite, GoldenSuiteRunResponse> handler, CancellationToken cancellationToken) =>
        Respond(await handler.HandleAsync(new RunGoldenSuite(request), cancellationToken).ConfigureAwait(false));

    /// <summary>rat.GoldenSuite.requestRebaseline: propose new expected premiums; they change only once the PLT approval is approved.</summary>
    [HttpPost("request-rebaseline")]
    [Authorize(Policy = "rat.GoldenSuite.requestRebaseline")]
    public async Task<IResult> RequestRebaselineAsync(
        [FromBody] GoldenSuiteRequestRebaselineRequest request,
        [FromServices] ICommandHandler<RequestGoldenRebaseline, GoldenSuiteRequestRebaselineResponse> handler, CancellationToken cancellationToken) =>
        Respond(await handler.HandleAsync(new RequestGoldenRebaseline(request), cancellationToken).ConfigureAwait(false));

    private IResult Respond<T>(Result<T> result) =>
        result.IsSuccess
            ? Results.Ok(result.Value)
            : HttpContext.RequestServices.GetRequiredService<ProblemDetailsMapper>().ToResult(result.Error!, HttpContext);
}
