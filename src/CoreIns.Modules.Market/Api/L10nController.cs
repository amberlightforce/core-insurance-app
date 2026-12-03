using CoreIns.SharedKernel.Results;
using CoreIns.Modules.Market.Commands;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Persistence;
using CoreIns.Modules.Market.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Market.Api;

/// <summary>Localisation (BO-MKT-07, REQ-MKT-005): UI bundle, formatting, search keys, case mapping, UI language and the translation gate.</summary>
[ApiController]
[Route("api/mkt/v1")]
internal sealed class L10nController(MarketL10nService service) : ControllerBase
{
    [HttpGet("l10n/bundle")]
    [Authorize(Policy = "mkt.L10n.bundle")]
    public async Task<IResult> BundleAsync([FromQuery] string? language, [FromQuery] string? version, [FromQuery(Name = "namespace")] string? ns, CancellationToken ct) =>
        Results.Ok(await service.BundleAsync(language, version, ns, ct).ConfigureAwait(false));

    [HttpGet("l10n/format")]
    [Authorize(Policy = "mkt.L10n.format")]
    public async Task<IResult> FormatAsync([FromQuery] L10nFormatKind? kind, [FromQuery] string? value, [FromQuery] string? language,
        [FromQuery] L10nFormatRegionFormat? regionFormat, [FromQuery] string? currency, CancellationToken ct) =>
        Results.Ok(await service.FormatAsync(kind ?? throw new DomainException(DomainError.Of(ModuleCode.MKT, "L10N-VALIDATION", "kind is required.")),
            value ?? string.Empty, language, regionFormat, currency, ct).ConfigureAwait(false));

    [HttpGet("l10n/search-keys")]
    [Authorize(Policy = "mkt.L10n.searchKeys")]
    public async Task<IResult> SearchKeysAsync([FromQuery] string? text, [FromQuery] string? language, [FromQuery] string? script, CancellationToken ct) =>
        Results.Ok(await service.SearchKeysAsync(text, language, script, ct).ConfigureAwait(false));

    [HttpGet("l10n/case-map")]
    [Authorize(Policy = "mkt.L10n.caseMap")]
    public async Task<IResult> CaseMapAsync([FromQuery] string? text, [FromQuery] string? language, [FromQuery] string? mode) =>
        Results.Ok(await service.CaseMapAsync(text, language, mode).ConfigureAwait(false));

    /// <summary>A pure read sent as POST, so it takes no Idempotency-Key.</summary>
    [HttpPost("l10n-ui-languages/resolve")]
    [SkipIdempotency]
    [Authorize(Policy = "mkt.L10nUiLanguage.resolve")]
    public async Task<IResult> ResolveAsync([FromBody] L10nUiLanguageResolveRequest request) =>
        Results.Ok(await service.ResolveUiLanguageAsync(request).ConfigureAwait(false));

    /// <summary>A pure check sent as POST, so it takes no Idempotency-Key.</summary>
    [HttpPost("translations/gate")]
    [SkipIdempotency]
    [Authorize(Policy = "mkt.Translation.gate")]
    public async Task<IResult> GateAsync([FromBody] TranslationGateRequest request) =>
        Results.Ok(await service.GateAsync(request).ConfigureAwait(false));
}

/// <summary><c>mkt.Terminology.list</c>, <c>propose</c> and <c>approve</c> (BO-MKT-07, REQ-MKT-342).</summary>
[ApiController]
[Route("api/mkt/v1/terminology")]
internal sealed class TerminologyController(MarketDbContext db) : ControllerBase
{
    private static readonly string[] Statuses = ["PENDING_APPROVAL", "APPROVED", "REJECTED", "SUPERSEDED"];

    [HttpGet]
    [Authorize(Policy = "mkt.Terminology.list")]
    public async Task<IResult> ListAsync([FromQuery] string? status, [FromQuery] string? term, [FromQuery] string? cursor, [FromQuery] int? limit, CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var query = db.TerminologyEntries.AsNoTracking();
        if (status is not null)
        {
            if (!Statuses.Contains(status))
            {
                return Results.BadRequest();
            }

            query = query.Where(e => e.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(term))
        {
            var key = term.Trim().ToLowerInvariant();
            query = query.Where(e => e.TermKey == key);
        }

        if (cursor is not null)
        {
            if (!Guid.TryParse(cursor, out var after))
            {
                return Results.BadRequest();
            }

            query = query.Where(e => e.Id.CompareTo(after) < 0);
        }

        var rows = await query.OrderByDescending(e => e.Id).Take(take + 1).ToListAsync(ct).ConfigureAwait(false);
        return Results.Ok(new TerminologyListPage
        {
            Items = [.. rows.Take(take).Select(TerminologyEngine.View)],
            NextCursor = rows.Count > take ? rows[take - 1].Id.ToString("D") : null,
            Limit = take,
        });
    }

    [HttpPost("propose")]
    [Authorize(Policy = "mkt.Terminology.propose")]
    public async Task<IResult> ProposeAsync([FromBody] TerminologyProposeRequest request,
        [FromServices] ICommandHandler<ProposeTerm, TerminologyProposeResponse> handler, CancellationToken ct) =>
        (await handler.HandleAsync(new ProposeTerm(request), ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("approve")]
    [Authorize(Policy = "mkt.Terminology.approve")]
    public async Task<IResult> ApproveAsync([FromBody] TerminologyApproveRequest request,
        [FromServices] ICommandHandler<ApproveTerm, TerminologyApproveResponse> handler, CancellationToken ct) =>
        (await handler.HandleAsync(new ApproveTerm(request), ct).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
