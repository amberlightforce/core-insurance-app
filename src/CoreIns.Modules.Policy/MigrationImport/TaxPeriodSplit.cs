using CoreIns.Rules;
using CoreIns.SharedKernel;

namespace CoreIns.Modules.Policy.MigrationImport;

/// <summary>
/// Splits a tax or levy amount of a converted term on a declared tax-period boundary (BO-MIG-08). The boundary is the first day of the
/// new tax period (31 Dec is the last day of the old one, so the boundary is 1 Jan). The legacy amount is divided by days, the first part
/// rounded to the currency's minor units, the second takes the remainder so the parts always add up to the legacy amount.
/// </summary>
internal static class TaxPeriodSplit
{
    public static IReadOnlyList<(Money Amount, DateRange Period)> Split(Money amount, DateRange term, BusinessDate boundary)
    {
        if (term.End is not { } end || boundary <= term.Start || boundary >= end)
        {
            return [(amount, term)];
        }

        var firstDays = boundary.DaysSince(term.Start);
        var first = DecimalRounding.RoundTo(amount.Amount * firstDays / end.DaysSince(term.Start), amount.Currency.MinorUnits, DecimalRounding.DefaultMoneyMode);
        return
        [
            (new Money(first, amount.Currency), DateRange.Of(term.Start, boundary)),
            (new Money(amount.Amount - first, amount.Currency), DateRange.Of(boundary, end)),
        ];
    }
}
