using CoreIns.Modules.Finance.Commands;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Posting;
using CoreIns.Modules.Finance.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Finance.Api;

/// <summary>REST facade of <c>fin.Ifrs17Group.*</c> and <c>fin.Ifrs17.movements</c> (BO-FIN-14a, REQ-FIN-011, -126, -146).</summary>
[ApiController]
[Route("api/fin/v1")]
internal sealed class Ifrs17Controller : ControllerBase
{
    private static readonly DomainError NotFoundError = DomainError.Of(ModuleCode.FIN, "NOT-FOUND", "There is no such IFRS 17 group or subject.");

    /// <summary>fin.Ifrs17Group.assignment: the term's group as at validAt, or pending.</summary>
    [HttpGet("ifrs17-groups/assignment")]
    [Authorize(Policy = "fin.Ifrs17Group.assignment")]
    public async Task<IResult> AssignmentAsync([FromQuery] Guid? termId, [FromQuery] string? validAt, [FromServices] Ifrs17Reader reader, CancellationToken cancellationToken)
    {
        if (termId is not { } id || id == Guid.Empty)
        {
            return this.Problem(FinanceHttp.Invalid("termId is required."));
        }

        if (!TryValidAt(validAt, out var at))
        {
            return this.Problem(FinanceHttp.Invalid("validAt must be a date or an instant."));
        }

        if (FinanceHttp.LegalEntity(HttpContext) is not (var entity, _))
        {
            return this.Problem(NotFoundError);
        }

        return Results.Ok(await reader.AssignmentAsync(entity.Value, id, at, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>fin.Ifrs17Group.riHeldAssignment: the reinsurance-held group of an RI contract and its issued links, or pending.</summary>
    [HttpGet("ifrs17-groups/ri-held-assignment")]
    [Authorize(Policy = "fin.Ifrs17Group.riHeldAssignment")]
    public async Task<IResult> RiHeldAsync([FromQuery] Guid? riContractId, [FromQuery] Guid? sectionId, [FromQuery] string? validAt, [FromServices] Ifrs17Reader reader, CancellationToken cancellationToken)
    {
        if (riContractId is not { } id || id == Guid.Empty)
        {
            return this.Problem(FinanceHttp.Invalid("riContractId is required."));
        }

        if (!TryValidAt(validAt, out var at))
        {
            return this.Problem(FinanceHttp.Invalid("validAt must be a date or an instant."));
        }

        if (FinanceHttp.LegalEntity(HttpContext) is not (var entity, _))
        {
            return this.Problem(NotFoundError);
        }

        // TODO(hardening): sectionId (a group per section of the RI contract); the group is per contract today.
        return (await reader.RiHeldAsync(entity.Value, id, at, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
    }

    /// <summary>fin.Ifrs17Group.get: one group by id or code.</summary>
    [HttpGet("ifrs17-groups/{id}")]
    [Authorize(Policy = "fin.Ifrs17Group.get")]
    public async Task<IResult> GetAsync(string id, [FromQuery] string? filters, [FromServices] Ifrs17Reader reader, CancellationToken cancellationToken)
    {
        if (FinanceHttp.LegalEntity(HttpContext) is not (var entity, _))
        {
            return this.Problem(NotFoundError);
        }

        var group = await reader.GetAsync(entity.Value, id, cancellationToken).ConfigureAwait(false);
        return group is null ? this.Problem(NotFoundError) : Results.Ok(group);
    }

    /// <summary>fin.Ifrs17Group.list: the group registry.</summary>
    [HttpGet("ifrs17-groups")]
    [Authorize(Policy = "fin.Ifrs17Group.list")]
    public async Task<IResult> ListAsync([FromQuery] Guid? groupId, [FromQuery] string? filters, [FromQuery] string? cursor, [FromQuery] int? limit, [FromServices] Ifrs17Reader reader, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > FinanceHttp.MaxLimit)
        {
            return this.Problem(FinanceHttp.Invalid($"limit must be within 1..{FinanceHttp.MaxLimit}."));
        }

        if (FinanceHttp.LegalEntity(HttpContext) is not (var entity, _))
        {
            return Results.Ok(new Ifrs17GroupListPage { Items = [], NextCursor = null });
        }

        return (await reader.ListAsync(entity.Value, groupId, filters, cursor, limit ?? FinanceHttp.DefaultLimit, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
    }

    /// <summary>fin.Ifrs17Group.correctAssignment: reversal of the current version and a new one in the target group.</summary>
    [HttpPost("ifrs17-groups/correct-assignment")]
    [Authorize(Policy = "fin.Ifrs17Group.correctAssignment")]
    public async Task<IResult> CorrectAsync(
        [FromBody] Ifrs17GroupCorrectAssignmentRequest request, [FromServices] ICommandHandler<CorrectIfrs17Assignment, Ifrs17GroupCorrectAssignmentResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CorrectIfrs17Assignment(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>fin.Ifrs17.movements: LRC movement tables per group and period.</summary>
    [HttpGet("ifrs17/movements")]
    [Authorize(Policy = "fin.Ifrs17.movements")]
    public async Task<IResult> MovementsAsync(
        [FromQuery] string? groupPortfolio, [FromQuery] string? period, [FromServices] Ifrs17Reader reader, [FromServices] ReferenceData reference, CancellationToken cancellationToken)
    {
        if (FinanceHttp.LegalEntity(HttpContext) is not (var entity, var code))
        {
            return this.Problem(FinanceHttp.Invalid("The legal entity is not served by this stamp."));
        }

        var profile = await reference.BookProfileAsync(code.Value, cancellationToken).ConfigureAwait(false);
        return profile is null
            ? this.Problem(FinanceHttp.Invalid("The legal entity has no book profile."))
            : (await reader.MovementsAsync(entity.Value, groupPortfolio, period, profile.FunctionalCurrency.Code, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
    }

    private static bool TryValidAt(string? text, out Instant? at)
    {
        at = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (Instant.TryParse(text, out var instant))
        {
            at = instant;
            return true;
        }

        if (BusinessDate.TryParse(text, out var date))
        {
            // A date means the end of that day (UTC): the assignment in force at the close of the day.
            var next = date.Value.AddDays(1);
            at = Instant.FromUtc(next.Year, next.Month, next.Day);
            return true;
        }

        return false;
    }
}
