using CoreIns.Modules.Underwriting.Commands;
using CoreIns.Modules.Underwriting.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Underwriting.Api;

/// <summary>REST facade of renewal directions and disclosure findings (BO-UW-13).</summary>
[ApiController]
[Route("api/uw/v1")]
#pragma warning disable CA1822 // MVC does not treat static methods as actions.
internal sealed class RenewalController : ControllerBase
{
    /// <summary>uw.RenewalDirection.get: the direction of a term.</summary>
    [HttpGet("renewal-directions/{id}")]
    [Authorize(Policy = "uw.RenewalDirection.get")]
    public async Task<IResult> GetDirectionAsync(string id, [FromServices] RenewalDirectionQueries queries, CancellationToken cancellationToken) =>
        Reply(await queries.GetAsync(id, cancellationToken).ConfigureAwait(false));

    /// <summary>uw.RenewalDirection.set: renew, renew with conditions or non-renew a term (dry-run supported).</summary>
    [HttpPost("renewal-directions/set")]
    [Authorize(Policy = "uw.RenewalDirection.set")]
    public Task<IResult> SetDirectionAsync(
        [FromBody] RenewalDirectionSetRequest request, [FromServices] ICommandHandler<SetRenewalDirection, RenewalDirectionSetResponse> handler, CancellationToken cancellationToken) =>
        RunAsync(handler, new SetRenewalDirection(request), cancellationToken);

    /// <summary>uw.RenewalDirection.bulkSet: one direction for many terms (managers; dry-run supported).</summary>
    [HttpPost("renewal-directions/bulk-set")]
    [Authorize(Policy = "uw.RenewalDirection.bulkSet")]
    public Task<IResult> BulkSetDirectionAsync(
        [FromBody] RenewalDirectionBulkSetRequest request, [FromServices] ICommandHandler<BulkSetRenewalDirection, RenewalDirectionBulkSetResponse> handler, CancellationToken cancellationToken) =>
        RunAsync(handler, new BulkSetRenewalDirection(request), cancellationToken);

    /// <summary>uw.DisclosureFinding.record: a non-disclosure or aggravation finding.</summary>
    [HttpPost("disclosure-findings/record")]
    [Authorize(Policy = "uw.DisclosureFinding.record")]
    public Task<IResult> RecordFindingAsync(
        [FromBody] DisclosureFindingRecordRequest request, [FromServices] ICommandHandler<RecordDisclosureFinding, DisclosureFindingRecordResponse> handler, CancellationToken cancellationToken) =>
        RunAsync(handler, new RecordDisclosureFinding(request), cancellationToken);

    /// <summary>uw.DisclosureFinding.decide: the decision and its consequence (managers; dry-run supported).</summary>
    [HttpPost("disclosure-findings/decide")]
    [Authorize(Policy = "uw.DisclosureFinding.decide")]
    public Task<IResult> DecideFindingAsync(
        [FromBody] DisclosureFindingDecideRequest request, [FromServices] ICommandHandler<DecideDisclosureFinding, DisclosureFindingDecideResponse> handler, CancellationToken cancellationToken) =>
        RunAsync(handler, new DecideDisclosureFinding(request), cancellationToken);

    /// <summary>uw.DisclosureFinding.get: a finding with its decision and reduction factor.</summary>
    [HttpGet("disclosure-findings/{id}")]
    [Authorize(Policy = "uw.DisclosureFinding.get")]
    public async Task<IResult> GetFindingAsync(string id, [FromServices] DisclosureFindingQueries queries, CancellationToken cancellationToken) =>
        Reply(await queries.GetAsync(id, cancellationToken).ConfigureAwait(false));

    /// <summary>uw.DisclosureFinding.list: findings by term, claim, status or kind.</summary>
    [HttpGet("disclosure-findings")]
    [Authorize(Policy = "uw.DisclosureFinding.list")]
    public async Task<IResult> ListFindingsAsync(
        [FromQuery] string? termRef, [FromQuery] string? claimRef, [FromQuery] string? status, [FromQuery] string? kind, [FromQuery] string? cursor, [FromQuery] int? limit,
        [FromServices] DisclosureFindingQueries queries, CancellationToken cancellationToken) =>
        Reply(await queries.ListAsync(termRef, claimRef, status, kind, cursor, limit, cancellationToken).ConfigureAwait(false));

    private IResult Reply<T>(Result<T> result) => result.IsSuccess ? Results.Ok(result.Value) : Problem(result.Error, HttpContext);

    private async Task<IResult> RunAsync<TCommand, TResult>(ICommandHandler<TCommand, TResult> handler, TCommand command, CancellationToken cancellationToken)
        where TCommand : ICommand<TResult>
    {
        var result = await handler.HandleAsync(command, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok(result.Value) : Problem(result.Error, HttpContext);
    }

    private static IResult Problem(DomainError error, HttpContext http) =>
        http.RequestServices.GetRequiredService<ProblemDetailsMapper>().ToResult(error, http);
}
