using CoreIns.Modules.Billing.Commands;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Billing.Api;

/// <summary>Permission names of the commission operations (<c>x-permission</c>).</summary>
internal static class CommissionPermissions
{
    public const string Calculations = "bil.Commission.calculations";
    public const string Statements = "bil.Commission.statements";
    public const string Calculate = "bil.Commission.calculate";
    public const string Dispute = "bil.Commission.dispute";
    public const string Simulate = "bil.Commission.simulate";
    public const string Approve = "bil.Commission.approve";
    public const string RunPayments = "bil.Commission.runPayments";
}

/// <summary>REST facade of commission calculation and statements (BO-BIL-16).</summary>
[ApiController]
[Route("api/bil/v1/commission")]
internal sealed class CommissionController : ControllerBase
{
    /// <summary>bil.Commission.calculations: the calculation lines.</summary>
    [HttpGet("calculations")]
    [Authorize(Policy = CommissionPermissions.Calculations)]
    public async Task<IResult> CalculationsAsync(
        [FromQuery] string? producerCode, [FromQuery] string? period, [FromQuery] string? cursor, [FromQuery] int? limit,
        [FromServices] CommissionService service, CancellationToken cancellationToken)
    {
        var result = await service.LinesAsync(producerCode, period, cursor, limit, cancellationToken).ConfigureAwait(false);
        return result.IsFailure
            ? HttpResults.Problem(result.Error!, HttpContext)
            : Results.Ok(new CommissionCalculationsPage { Items = [.. result.Value.Page.Select(l => new CommissionCalculationsItem { Line = l })], NextCursor = result.Value.Next });
    }

    /// <summary>bil.Commission.statements: the statements with their lines.</summary>
    [HttpGet("statements")]
    [Authorize(Policy = CommissionPermissions.Statements)]
    public async Task<IResult> StatementsAsync(
        [FromQuery] string? producerCode, [FromQuery] string? period, [FromQuery] string? cursor, [FromQuery] int? limit,
        [FromServices] CommissionService service, CancellationToken cancellationToken)
    {
        var result = await service.StatementsAsync(producerCode, period, cursor, limit, cancellationToken).ConfigureAwait(false);
        return result.IsFailure
            ? HttpResults.Problem(result.Error!, HttpContext)
            : Results.Ok(new CommissionStatementsPage { Items = result.Value.Page, NextCursor = result.Value.Next });
    }

    /// <summary>bil.Commission.calculate: calculate the month of an intermediary.</summary>
    [HttpPost("calculate")]
    [Authorize(Policy = CommissionPermissions.Calculate)]
    public async Task<IResult> CalculateAsync(
        [FromBody] CommissionCalculateRequest request,
        [FromServices] ICommandHandler<CalculateCommission, CommissionCalculateResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CalculateCommission(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>bil.Commission.dispute: hold commission lines.</summary>
    [HttpPost("dispute")]
    [Authorize(Policy = CommissionPermissions.Dispute)]
    public async Task<IResult> DisputeAsync(
        [FromBody] CommissionDisputeRequest request,
        [FromServices] ICommandHandler<DisputeCommission, CommissionDisputeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DisputeCommission(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>bil.Commission.approve: a second person approves a statement for payment.</summary>
    [HttpPost("approve")]
    [Authorize(Policy = CommissionPermissions.Approve)]
    public async Task<IResult> ApproveAsync(
        [FromBody] CommissionApproveRequest request,
        [FromServices] ICommandHandler<ApproveCommission, CommissionApproveResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ApproveCommission(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>bil.Commission.runPayments: pay the approved commission of an intermediary month.</summary>
    [HttpPost("run-payments")]
    [Authorize(Policy = CommissionPermissions.RunPayments)]
    public async Task<IResult> RunPaymentsAsync(
        [FromBody] CommissionRunPaymentsRequest request,
        [FromServices] ICommandHandler<RunCommissionPayments, CommissionRunPaymentsResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RunCommissionPayments(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>bil.Commission.simulate: totals of a draft rate; nothing is stored.</summary>
    [HttpPost("simulate")]
    [Authorize(Policy = CommissionPermissions.Simulate)]
    public async Task<IResult> SimulateAsync([FromBody] CommissionSimulateRequest request, [FromServices] CommissionService service, CancellationToken cancellationToken)
    {
        var result = await service.SimulateAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? HttpResults.Problem(result.Error!, HttpContext) : Results.Ok(result.Value);
    }
}
