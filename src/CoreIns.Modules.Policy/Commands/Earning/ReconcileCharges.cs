using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Modules.Policy.Domain;
using CoreIns.Modules.Policy.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Policy.Commands.Earning;

/// <summary>
/// <c>pol.Charges.reconcile</c> (REQ-POL-122, BO-POL-11): for one term, or the terms written in a period, compares the charge lines frozen on each
/// transaction (premium; tax plus levy) with the transaction's own totals, and optionally the term's net lines with totals a counterpart holds.
/// Returns the differences (empty when all agree). Read-only. TODO(hardening): the period is capped at <see cref="MaxTerms"/> terms, no paging.
/// </summary>
internal sealed class ReconcileCharges(PolicyDbContext db, RequestContext context, ILegalEntityDirectory legalEntities)
{
    public const int MaxTerms = 500;

    public async Task<Result<ChargesReconcileResponse>> ExecuteAsync(ChargesReconcileRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.TermId is null) == (request.Period is null))
        {
            return Invalid("Give either termId or period.");
        }

        var legalEntity = JobSupport.LegalEntity(context, legalEntities);
        var terms = db.Terms.AsNoTracking().Where(t => t.LegalEntityId == legalEntity && t.RecordedTo == null);
        if (request.TermId is { } termId)
        {
            terms = terms.Where(t => t.TermId == termId);
        }
        else
        {
            var period = request.Period!;
            if (period.To < period.From || period.To.DaysSince(period.From) > 366)
            {
                return Invalid("The period must run forwards and cover at most 366 days.");
            }

            var from = period.From;
            var to = period.To;
            terms = terms.Where(t => t.WrittenDate >= from && t.WrittenDate <= to);
        }

        var heads = await terms.OrderBy(t => t.WrittenDate).ThenBy(t => t.TermId).Take(MaxTerms + 1)
            .Select(t => new { t.TermId, t.PolicyId, t.Currency }).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (request.TermId is not null && heads.Count == 0)
        {
            return JobSupport.NotFound("term");
        }

        if (heads.Count > MaxTerms)
        {
            return Invalid($"More than {MaxTerms} terms match; narrow the period.");
        }

        var ids = heads.Select(h => h.TermId).ToList();
        var transactions = await db.Transactions.AsNoTracking().Where(x => ids.Contains(x.TermId) && x.LegalEntityId == legalEntity)
            .OrderBy(x => x.Sequence).ToListAsync(cancellationToken).ConfigureAwait(false);
        var lines = await db.ChargeLines.AsNoTracking().Where(c => ids.Contains(c.TermId) && c.LegalEntityId == legalEntity)
            .Select(c => new { c.TermId, c.TransactionId, c.ChargeCategory, c.Amount }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var counterparts = (request.CounterpartTotals ?? []).GroupBy(c => c.TermId).ToDictionary(g => g.Key, g => g.Last());

        var differences = new List<ChargeDifference>();
        foreach (var head in heads)
        {
            var currency = Currency.FromCode(head.Currency.Trim());
            var termId0 = head.TermId;
            var policyId = head.PolicyId;
            Money M(decimal amount) => new(amount, currency);
            ChargeDifference Diff(PolicyTransactionId? tx, ChargeDifference.KindValue kind, ChargeDifference.FieldValue field, decimal expected, decimal actual) => new()
            {
                TermId = termId0, PolicyId = policyId, TransactionId = tx, Kind = kind, Field = field,
                Expected = M(expected), Actual = M(actual), Difference = M(actual - expected),
            };

            foreach (var tx in transactions.Where(x => x.TermId == termId0))
            {
                var mine = lines.Where(l => l.TransactionId == tx.TransactionId).ToList();
                var premium = mine.Where(l => l.ChargeCategory == ChargeCategories.Premium).Sum(l => l.Amount);
                var taxes = mine.Where(l => l.ChargeCategory != ChargeCategories.Premium).Sum(l => l.Amount);
                var kind = ChargeDifference.KindValue.TransactionVsCharges;
                if (tx.Premium != premium)
                {
                    differences.Add(Diff(tx.TransactionId, kind, ChargeDifference.FieldValue.Premium, premium, tx.Premium));
                }

                if (tx.Taxes != taxes)
                {
                    differences.Add(Diff(tx.TransactionId, kind, ChargeDifference.FieldValue.Taxes, taxes, tx.Taxes));
                }

                if (tx.Total != premium + taxes)
                {
                    differences.Add(Diff(tx.TransactionId, kind, ChargeDifference.FieldValue.Total, premium + taxes, tx.Total));
                }
            }

            if (counterparts.TryGetValue(termId0, out var other))
            {
                var mine = lines.Where(l => l.TermId == termId0).ToList();
                var premium = mine.Where(l => l.ChargeCategory == ChargeCategories.Premium).Sum(l => l.Amount);
                var taxes = mine.Where(l => l.ChargeCategory != ChargeCategories.Premium).Sum(l => l.Amount);
                var kind = ChargeDifference.KindValue.TermVsCounterpart;
                if (other.Premium is { } p && p.Amount != premium)
                {
                    differences.Add(Diff(null, kind, ChargeDifference.FieldValue.Premium, premium, p.Amount));
                }

                if (other.Taxes is { } t && t.Amount != taxes)
                {
                    differences.Add(Diff(null, kind, ChargeDifference.FieldValue.Taxes, taxes, t.Amount));
                }

                if (other.Total is { } total && total.Amount != premium + taxes)
                {
                    differences.Add(Diff(null, kind, ChargeDifference.FieldValue.Total, premium + taxes, total.Amount));
                }
            }
        }

        return new ChargesReconcileResponse { TermsChecked = heads.Count, Differences = differences };
    }

    private static DomainError Invalid(string message) => DomainError.Of(ModuleCode.POL, "VALIDATION", message);
}
