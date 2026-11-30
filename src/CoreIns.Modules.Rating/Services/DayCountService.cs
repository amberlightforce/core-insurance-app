using System.Text.Json;
using CoreIns.Modules.Product.Contracts;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Modules.Rating.Contracts.Servicing;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Rating.Services;

/// <summary>
/// <c>rat.DayCount.yearFraction</c> (REQ-RAT-004, -155, -156, -165, D-SL3-04): the whole-day count and the exact year fraction of each period,
/// exactly as <see cref="RatingProrationEngine"/> applies them (same <see cref="ProrationCalculator"/> arithmetic), without amounts or rounding.
/// With a product artefact hash, the requested convention must equal the declared one.
/// </summary>
internal sealed class RatingDayCountService(IProductArtifactService products) : IRatingDayCountService
{
    /// <summary>Upper bound on periods per request.</summary>
    internal const int MaxPeriods = 1000;

    public async Task<DayCountYearFractionResponse> YearFractionAsync(DayCountYearFractionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Convention is not (DayCountConvention.TermRatio or DayCountConvention.Act365f))
        {
            throw ProrationCalculator.Error("CONVENTION", $"The day-count convention {request.Convention} is not built; only TERM_RATIO and ACT_365F are (REQ-RAT-156).");
        }

        var provisional = false;
        string? note = null;
        if (request.ProductArtefactHash is { } hash)
        {
            var (declared, isProvisional, declaredNote) = await ProductDayCount.ReadAsync(products, hash.Value, cancellationToken).ConfigureAwait(false);
            if (declared != request.Convention)
            {
                throw ProrationCalculator.Error("CONVENTION", $"The product artefact declares {declared}; the request asks for {request.Convention} (REQ-RAT-165).");
            }

            (provisional, note) = (isProvisional, declaredNote);
        }

        if (request.Term.End is not { } termEnd || request.Periods.Any(p => p.Period.End is null))
        {
            throw ProrationCalculator.Error("PERIOD", "The term and every period must have an end.");
        }

        if (request.Periods.Count is 0 or > MaxPeriods)
        {
            throw ProrationCalculator.Error("INPUT", $"Send between 1 and {MaxPeriods} periods.");
        }

        var termFrom = request.Term.Start;
        if (termEnd <= termFrom)
        {
            throw ProrationCalculator.Error("PERIOD", $"The term [{termFrom}, {termEnd}) has no days; the term must end after it starts.");
        }

        var termDays = termEnd.DaysSince(termFrom);
        var months = request.Convention == DayCountConvention.TermRatio ? ProrationCalculator.WholeMonths(termFrom, termEnd) : 12;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var fractions = new List<DayCountYearFraction>(request.Periods.Count);
        foreach (var period in request.Periods)
        {
            var (from, to) = (period.Period.Start, period.Period.End!.Value);
            if (!seen.Add(period.SegmentId))
            {
                throw ProrationCalculator.Error("INPUT", $"Segment {period.SegmentId} is listed twice.");
            }

            if (to < from)
            {
                throw ProrationCalculator.Error("PERIOD", $"Segment {period.SegmentId} ends before it starts: [{from}, {to}).");
            }

            if (from < termFrom || to > termEnd)
            {
                throw ProrationCalculator.Error("PERIOD", $"Segment {period.SegmentId} [{from}, {to}) is not inside the term [{termFrom}, {termEnd}).");
            }

            var days = to.DaysSince(from);
            var (numerator, denominator) = ProrationCalculator.FractionParts(request.Convention, days, termDays, months);
            fractions.Add(new DayCountYearFraction
            {
                SegmentId = period.SegmentId,
                Period = period.Period,
                Days = days,
                Fraction = ExactDecimal.Divide(numerator, denominator, ProrationCalculator.Places, MidpointRounding.ToZero),
            });
        }

        return new DayCountYearFractionResponse
        {
            Fractions = fractions,
            Convention = request.Convention,
            TermDays = termDays,
            TermMonths = months,
            Explanation = provisional || request.Explain == true
                ? JsonSerializer.SerializeToElement(new
                {
                    convention = request.Convention.ToString(),
                    conventionProvisional = provisional,
                    conventionNote = note,
                    formula = request.Convention == DayCountConvention.TermRatio ? "days x termMonths / (termDays x 12)" : "days / 365",
                })
                : null,
        };
    }
}
