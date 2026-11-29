using CoreIns.Modules.Party.Commands;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Modules.Party.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Party.Api;

/// <summary>Permission names (the operations' <c>x-permission</c>), granted to roles in <c>Platform:Permissions</c>.</summary>
internal static class PartyPermissions
{
    public const string Create = "pty.Party.create";
    public const string Update = "pty.Party.update";
    public const string Validate = "pty.Party.validate";
    public const string IdentifierVerify = "pty.Identifier.verify";
    public const string Get = "pty.Party.get";
    public const string Search = "pty.Party.search";
    public const string RevealP2 = "pty.Party.revealP2";
    public const string IntermediaryCreate = "pty.Intermediary.create";
    public const string IntermediaryGet = "pty.Intermediary.get";
    public const string IntermediaryUpdate = "pty.Intermediary.update";
    public const string IntermediarySuspend = "pty.Intermediary.suspend";
    public const string IntermediaryTerminate = "pty.Intermediary.terminate";
    public const string IntermediaryImportRegister = "pty.Intermediary.importRegister";
    public const string ProducerCodeValidate = "pty.ProducerCode.validate";
    public const string ProducerCodeSearch = "pty.ProducerCode.search";
    public const string VulnerabilityQuery = "pty.Vulnerability.query";
    public const string VulnerabilityRecord = "pty.Vulnerability.record";
    public const string VulnerabilityRemove = "pty.Vulnerability.remove";
}

/// <summary>
/// REST facade of <c>pty.Party.*</c> (contracts/openapi/pty.yaml). Controllers stay thin: bind the contract DTO, send the
/// command through the platform pipeline (or run the query), map the <see cref="Result{T}"/> to HTTP / Problem Details.
/// The Idempotency-Key of commands is enforced by the platform middleware and the pipeline.
/// </summary>
[ApiController]
[Route("api/pty/v1/parties")]
internal sealed class PartiesController : ControllerBase
{
    /// <summary>pty.Party.create → 201 with Location.</summary>
    [HttpPost]
    [Authorize(Policy = PartyPermissions.Create)]
    public async Task<IResult> CreateAsync(
        [FromBody] PartyCreateRequest request, [FromServices] ICommandHandler<CreateParty, PartyCreateResponse> handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new CreateParty(request), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Results.Created($"/api/pty/v1/parties/{result.Value.Party.PartyId.Value}", result.Value)
            : HttpResults.Problem(result.Error, HttpContext);
    }

    /// <summary>pty.Party.update (PATCH): name, birth date, language; optimistic <c>expectedRecordVersion</c>, dry-run supported.</summary>
    [HttpPatch("{id}")]
    [Authorize(Policy = PartyPermissions.Update)]
    public async Task<IResult> UpdateAsync(
        string id, [FromBody] PartyUpdateRequest request, [FromServices] ICommandHandler<UpdateParty, PartyUpdateResponse> handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new UpdateParty(id, request), cancellationToken).ConfigureAwait(false);
        return result.ToHttpResult(HttpContext);
    }

    /// <summary>pty.Party.validate: the create rules, identifier checks and duplicate candidates without saving; personal data stays in the body.</summary>
    [HttpPost("validate")]
    [SkipIdempotency]
    [Authorize(Policy = PartyPermissions.Validate)]
    public async Task<IResult> ValidateAsync(
        [FromBody] PartyValidateRequest request, [FromServices] PartyValidationService service, CancellationToken cancellationToken)
    {
        if (request.PartyData is null)
        {
            return HttpResults.Problem(DomainError.Of(ModuleCode.PTY, "VALIDATION", "partyData is required."), HttpContext);
        }

        return (await service.ValidateAsync(request, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
    }

    /// <summary>pty.Party.get (by id, or by number with <c>partyNumber</c>); P2 masked unless <c>revealPurpose</c> is given.</summary>
    [HttpGet("{id}")]
    [Authorize(Policy = PartyPermissions.Get)]
    public async Task<IResult> GetAsync(
        string id, [FromQuery] string? validAt, [FromQuery] string? knownAt, [FromQuery] string? partyNumber, [FromQuery] string? revealPurpose,
        CancellationToken cancellationToken)
    {
        var services = HttpContext.RequestServices;
        var context = services.GetRequiredService<RequestContext>();
        if (!TryTime(services.GetRequiredService<IClock>(), validAt, knownAt, out var at))
        {
            return HttpResults.Problem(DomainError.Of(ModuleCode.PTY, "VALIDATION", "validAt must be a date or instant, knownAt an instant."), HttpContext);
        }

        Guid? partyId = Guid.TryParse(id, out var guid) ? guid : null;
        var number = partyId is null ? partyNumber ?? id : partyNumber;
        if (revealPurpose is not null)
        {
            context.Reason = revealPurpose;
            var reveal = await services.GetRequiredService<ICommandHandler<RevealParty, PartyGetResponse>>()
                .HandleAsync(new RevealParty(partyId, number, at, revealPurpose), cancellationToken).ConfigureAwait(false);
            return reveal.ToHttpResult(HttpContext);
        }

        var protection = services.GetRequiredService<Domain.PartyProtection>();
        var view = await services.GetRequiredService<PartyReader>()
            .GetAsync(protection.Current(context), context.LegalEntity!.Value, partyId, number, at, revealP2: false, cancellationToken).ConfigureAwait(false);
        return view is null
            ? HttpResults.Problem(DomainError.Of(ModuleCode.PTY, "NOT-FOUND", "The party does not exist."), HttpContext)
            : Results.Ok(new PartyGetResponse { Party = view });
    }

    /// <summary>pty.Party.search (GET): the party number only; no personal data in URLs (D-SLC-05).</summary>
    [HttpGet("search")]
    [Authorize(Policy = PartyPermissions.Search)]
    public Task<IResult> SearchAsync(
        [FromQuery] string? partyNumber, [FromQuery] int? limit, [FromQuery] string? cursor, [FromServices] PartySearch search,
        CancellationToken cancellationToken) =>
        RunAsync(search, null, null, null, null, partyNumber, limit, cursor, cancellationToken);

    /// <summary>pty.Party.searchByCriteria (POST): names, identifiers and the single search box travel in the body, never in a URL (D-SLC-05).</summary>
    [HttpPost("search")]
    [SkipIdempotency]
    [Authorize(Policy = PartyPermissions.Search)]
    public Task<IResult> SearchByCriteriaAsync(
        [FromBody] PartySearchCriteria body, [FromQuery] int? limit, [FromQuery] string? cursor, [FromServices] PartySearch search,
        CancellationToken cancellationToken) =>
        RunAsync(search, body.Criteria, body.Name, body.IdentifierScheme, body.IdentifierValue, body.PartyNumber, limit, cursor, cancellationToken);

    private async Task<IResult> RunAsync(
        PartySearch search, string? criteria, string? name, string? scheme, string? value, string? partyNumber, int? limit, string? cursor,
        CancellationToken cancellationToken)
    {
        var offset = PartySearch.DecodeCursor(cursor);
        if (offset is null || limit is < 1 or > 200)
        {
            return HttpResults.Problem(DomainError.Of(ModuleCode.PTY, "VALIDATION", "cursor is malformed or limit is outside 1..200."), HttpContext);
        }

        var result = await search.SearchAsync(new SearchCriteria(criteria, name, scheme, value, partyNumber, limit ?? 25, offset.Value), cancellationToken)
            .ConfigureAwait(false);
        return result.ToHttpResult(HttpContext);
    }

    /// <summary>Parses <c>validAt</c> (date or instant) and <c>knownAt</c> (instant); both default to now.</summary>
    internal static bool TryTime(IClock clock, string? validAt, string? knownAt, out TimePoint at)
    {
        var now = clock.Now;
        var valid = new BusinessDate(DateOnly.FromDateTime(now.ToUtcDateTime()));
        var known = now;
        at = default;
        if (validAt is not null)
        {
            if (Instant.TryParse(validAt, out var instant))
            {
                valid = new BusinessDate(DateOnly.FromDateTime(instant.ToUtcDateTime()));
            }
            else if (DateOnly.TryParseExact(validAt, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
            {
                valid = new BusinessDate(date);
            }
            else
            {
                return false;
            }
        }

        if (knownAt is not null && !Instant.TryParse(knownAt, out known))
        {
            return false;
        }

        at = new TimePoint(valid, known);
        return true;
    }
}

/// <summary>Problem Details from a domain error.</summary>
internal static class HttpResults
{
    public static IResult Problem(DomainError error, HttpContext http) =>
        http.RequestServices.GetRequiredService<ProblemDetailsMapper>().ToResult(error, http);
}

/// <summary>REST facade of <c>pty.Identifier.*</c>.</summary>
[ApiController]
[Route("api/pty/v1/identifiers")]
internal sealed class IdentifiersController : ControllerBase
{
    /// <summary>pty.Identifier.verify: re-checks a party's identifier and records the outcome.</summary>
    [HttpPost("verify")]
    [Authorize(Policy = PartyPermissions.IdentifierVerify)]
    public async Task<IResult> VerifyAsync(
        [FromBody] IdentifierVerifyRequest request, [FromServices] ICommandHandler<VerifyIdentifier, IdentifierVerifyResponse> handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new VerifyIdentifier(request), cancellationToken).ConfigureAwait(false);
        return result.ToHttpResult(HttpContext);
    }
}
