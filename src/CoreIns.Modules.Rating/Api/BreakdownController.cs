using CoreIns.Modules.Rating.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Rating.Api;

/// <summary>REST facade of the customer breakdown and the change explanation (BO-RAT-03).</summary>
[ApiController]
[Route("api/rat/v1")]
internal sealed class BreakdownController : ControllerBase
{
    public const string BreakdownGet = "rat.Breakdown.get";
    public const string ChangeExplanationGet = "rat.ChangeExplanation.get";

    /// <summary>rat.Breakdown.get: premium by coverage and charge category of a stored worksheet; <c>id</c> is the worksheet id.</summary>
    [HttpGet("breakdowns/{id}")]
    [Authorize(Policy = BreakdownGet)]
    public async Task<IResult> GetBreakdownAsync(
        string id, [FromQuery] string? audience, [FromQuery] string? language, [FromServices] IRatingBreakdownService service, CancellationToken cancellationToken) =>
        await RunAsync(() => service.GetAsync(id, audience, language, cancellationToken)).ConfigureAwait(false);

    /// <summary>rat.ChangeExplanation.get: step-by-step difference between two worksheets of one job.</summary>
    [HttpGet("change-explanations/get")]
    [Authorize(Policy = ChangeExplanationGet)]
    public async Task<IResult> GetChangeExplanationAsync(
        [FromQuery] string? worksheetBefore, [FromQuery] string? worksheetAfter, [FromQuery] string? language,
        [FromServices] IRatingChangeExplanationService service, CancellationToken cancellationToken) =>
        await RunAsync(() => service.GetAsync(worksheetBefore, worksheetAfter, language, cancellationToken)).ConfigureAwait(false);

    private async Task<IResult> RunAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return Results.Json(await call().ConfigureAwait(false));
        }
        catch (DomainException ex)
        {
            return HttpContext.RequestServices.GetRequiredService<ProblemDetailsMapper>().ToResult(ex.Error, HttpContext);
        }
    }
}
