using CoreIns.Modules.Billing.Commands;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Billing.Api;

/// <summary>Permission names of the account-current operations (<c>x-permission</c>), granted to roles in <c>Platform:Permissions</c>.</summary>
internal static class AccountCurrentPermissions
{
    public const string Get = "bil.AccountCurrent.get";
    public const string List = "bil.AccountCurrent.list";
    public const string Dispute = "bil.AccountCurrent.dispute";
}

/// <summary>REST facade of the intermediary statements (BO-BIL-15b): read a statement, list them, dispute items.</summary>
[ApiController]
[Route("api/bil/v1/account-currents")]
internal sealed class AccountCurrentController : ControllerBase
{
    /// <summary>bil.AccountCurrent.list: statements, newest month first; optional producer code and month filters.</summary>
    [HttpGet]
    [Authorize(Policy = AccountCurrentPermissions.List)]
    public async Task<IResult> ListAsync(
        [FromQuery] string? producerCode, [FromQuery] string? period, [FromQuery] string? cursor, [FromQuery] int? limit,
        [FromServices] AccountCurrentReader reader, CancellationToken cancellationToken)
    {
        var result = await reader.ListAsync(producerCode, period, cursor, limit, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return HttpResults.Problem(result.Error!, HttpContext);
        }

        var (page, next) = result.Value;
        return Results.Ok(new AccountCurrentListPage { Items = [.. page.Select(s => new AccountCurrentListItem { Statement = s })], NextCursor = next });
    }

    /// <summary>bil.AccountCurrent.get: one statement with its items.</summary>
    [HttpGet("{id}")]
    [Authorize(Policy = AccountCurrentPermissions.Get)]
    public async Task<IResult> GetAsync(string id, [FromServices] AccountCurrentReader reader, CancellationToken cancellationToken)
    {
        var result = await reader.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsFailure
            ? HttpResults.Problem(result.Error!, HttpContext)
            : Results.Ok(new AccountCurrentGetResponse { Statement = result.Value.Statement, Items = result.Value.Items });
    }

    /// <summary>bil.AccountCurrent.dispute: hold statement items and open the review task.</summary>
    [HttpPost("dispute")]
    [Authorize(Policy = AccountCurrentPermissions.Dispute)]
    public async Task<IResult> DisputeAsync(
        [FromBody] AccountCurrentDisputeRequest request,
        [FromServices] ICommandHandler<DisputeAccountCurrent, AccountCurrentDisputeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DisputeAccountCurrent(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
