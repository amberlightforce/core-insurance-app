using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Modules.Policy.Domain;
using CoreIns.Modules.Policy.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.Rules;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Policy.Commands.Earning;

/// <summary>
/// <c>pol.Earning.compute</c> (REQ-POL-118, BO-POL-11): the daily earned premium of a term as of a business day, from its premium charge
/// lines and the Suspension and Reactivation transactions recorded by <c>knownAt</c>. A read-only computation: nothing is stored, so it is
/// a dry run by nature (the FIN earning run books the result). TODO(hardening): the rounding mode is the platform default; resolve the MKT rule per legal entity.
/// </summary>
internal sealed class ComputeEarning(PolicyDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IOptions<PolicyOptions> options)
{
    public async Task<Result<EarningComputeResponse>> ExecuteAsync(PolicyTermId termId, Instant? validAt, Instant? knownAt, bool includeDaily, CancellationToken cancellationToken)
    {
        var legalEntity = JobSupport.LegalEntity(context, legalEntities);
        var zone = options.Value.Zone;
        var known = knownAt ?? clock.Now;
        var asOf = (validAt ?? clock.Now).ToBusinessDate(zone);

        var term = await db.Terms.AsNoTracking()
            .Where(t => t.TermId == termId && t.LegalEntityId == legalEntity && t.RecordedFrom <= known && (t.RecordedTo == null || t.RecordedTo > known))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (term is null)
        {
            return JobSupport.NotFound("term");
        }

        var currency = Currency.FromCode(term.Currency.Trim());
        var charges = await db.ChargeLines.AsNoTracking()
            .Where(c => c.TermId == termId && c.LegalEntityId == legalEntity && c.RecordedAt <= known && c.ChargeCategory == ChargeCategories.Premium)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var suspendCode = Codes.Of(PolicyTransactionKind.Suspension);
        var kinds = new[] { suspendCode, Codes.Of(PolicyTransactionKind.Reactivation) };
        var suspensionEvents = await db.Transactions.AsNoTracking()
            .Where(x => x.TermId == termId && x.LegalEntityId == legalEntity && x.RecordedAt <= known && kinds.Contains(x.Kind))
            .OrderBy(x => x.EffectiveAt).ThenBy(x => x.Sequence)
            .Select(x => new { x.Kind, x.EffectiveAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var periods = EarningCalculator.Periods(suspensionEvents.Select(e => (e.Kind == suspendCode, e.EffectiveAt.ToBusinessDate(zone))));

        var result = EarningCalculator.Compute(
            charges.Select(c => new EarningLineInput(c.ElementLocator, c.CoverageCode, c.ChargeType, c.Amount, c.ValidFrom, c.ValidTo)),
            periods, asOf, currency.MinorUnits, DecimalRounding.DefaultMoneyMode, includeDaily);

        Money M(decimal amount) => new(amount, currency);
        return new EarningComputeResponse
        {
            TermId = termId, PolicyId = term.PolicyId, ValidAt = asOf, Currency = currency, TermPremium = M(result.Written), Earned = M(result.Earned),
            Unearned = M(result.Unearned), SuspendedPremium = M(result.Suspended), CoveredDays = result.CoveredDays, SuspendedDays = result.SuspendedDays,
            Lines = [.. result.Groups.Select(g => new EarningLine
            {
                ElementLocator = g.ElementLocator, CoverageCode = g.CoverageCode, ChargeType = g.ChargeType,
                Written = M(g.Written), Earned = M(g.Earned), Unearned = M(g.Unearned), Suspended = M(g.Suspended),
            })],
            Daily = includeDaily ? [.. result.Daily.Select(d => new EarningDay { Date = d.Date, Amount = M(d.Amount) })] : null,
        };
    }
}
