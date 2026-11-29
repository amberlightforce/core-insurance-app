using CoreIns.Modules.Claims.Commands;
using CoreIns.Modules.Claims.Commands.Certificates;
using CoreIns.Modules.Claims.Commands.StatutoryOffers;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Claims.Persistence;
using CoreIns.Modules.Claims.Queries;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Claims.Api;

/// <summary>Reads for the MTPL screens (BO-CLM-17): the statutory offers of a claim and the claims-history certificates.</summary>
[ApiController]
[Route("api/clm/v1")]
internal sealed class MtplReadController : ControllerBase
{
    /// <summary>clm.StatutoryOffer.list: the offers and replies of one claim, oldest first.</summary>
    [HttpGet("claims/{id}/statutory-offers")]
    [Authorize(Policy = "clm.StatutoryOffer.list")]
    public async Task<IResult> OffersAsync(string id, [FromServices] ClaimsDbContext db, [FromServices] FinancialsReader reader, CancellationToken cancellationToken)
    {
        var legalEntity = ClaimsQueryContext.LegalEntity(HttpContext.RequestServices);
        if (!Guid.TryParse(id, out var guid) || !await reader.ClaimExistsAsync(legalEntity, new ClaimId(guid), cancellationToken).ConfigureAwait(false))
        {
            return HttpResults.Problem(ClaimSupport.NotFound("claim"), HttpContext);
        }

        var claimId = new ClaimId(guid);
        var rows = await db.StatutoryOffers.AsNoTracking()
            .Where(o => o.LegalEntityId == legalEntity && o.ClaimId == claimId)
            .OrderBy(o => o.IssuedAt).ThenBy(o => o.OfferId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return Results.Ok(new StatutoryOfferListPage { Items = [.. rows.Select(StatutoryOfferSupport.View)], NextCursor = null, Limit = 200 });
    }

    /// <summary>clm.Certificate.get.</summary>
    [HttpGet("certificates/{id}")]
    [Authorize(Policy = "clm.Certificate.get")]
    public async Task<IResult> CertificateAsync(string id, [FromServices] ClaimsDbContext db, CancellationToken cancellationToken)
    {
        var legalEntity = ClaimsQueryContext.LegalEntity(HttpContext.RequestServices);
        var row = Guid.TryParse(id, out var guid)
            ? await db.CertificateRequests.AsNoTracking().SingleOrDefaultAsync(c => c.LegalEntityId == legalEntity && c.CertificateId == guid, cancellationToken).ConfigureAwait(false)
            : null;
        return row is null
            ? HttpResults.Problem(ClaimSupport.NotFound("certificate"), HttpContext)
            : Results.Ok(new CertificateGetResponse { Certificate = CertificateSupport.View(row) });
    }

    /// <summary>clm.Certificate.list: newest first (UUIDv7 keyset), optionally one requester party and status.</summary>
    [HttpGet("certificates")]
    [Authorize(Policy = "clm.Certificate.list")]
    public async Task<IResult> CertificatesAsync(
        [FromQuery] string? party, [FromQuery] string? status, [FromQuery] int? limit, [FromQuery] string? cursor, [FromServices] ClaimsDbContext db, CancellationToken cancellationToken)
    {
        var upper = status?.ToUpperInvariant();
        Guid? partyGuid = null;
        Guid? after = null;
        if (limit is < 1 or > 200
            || (upper is not null and not (CertificateRequestRow.Requested or CertificateRequestRow.Assembled or CertificateRequestRow.Issued))
            || (party is not null && (!Guid.TryParse(party, out var p) || (partyGuid = p) is null))
            || (cursor is not null && (!Guid.TryParse(cursor, out var c) || (after = c) is null)))
        {
            return HttpResults.Problem(DomainError.Of(ModuleCode.CLM, "VALIDATION", "limit must be 1..200, status REQUESTED, ASSEMBLED or ISSUED, party and cursor UUIDs."), HttpContext);
        }

        var take = limit ?? 50;
        var legalEntity = ClaimsQueryContext.LegalEntity(HttpContext.RequestServices);
        var query = db.CertificateRequests.AsNoTracking().Where(c => c.LegalEntityId == legalEntity);
        if (upper is not null)
        {
            query = query.Where(c => c.Status == upper);
        }

        if (partyGuid is { } pg)
        {
            var requester = new PartyId(pg);
            query = query.Where(c => c.RequesterPartyId == requester);
        }

        if (after is { } a)
        {
            query = query.Where(c => c.CertificateId.CompareTo(a) < 0);
        }

        var rows = await query.OrderByDescending(c => c.CertificateId).Take(take + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var more = rows.Count > take;
        var page = rows.Take(take).ToList();
        return Results.Ok(new CertificateListPage
        {
            Items = [.. page.Select(CertificateSupport.View)],
            NextCursor = more ? page[^1].CertificateId.ToString("D") : null,
            Limit = take,
        });
    }
}
