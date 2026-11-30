using CoreIns.Rules;
using CoreIns.SharedKernel;

namespace CoreIns.Modules.Policy.Domain;

/// <summary>A premium charge line to earn: <paramref name="Amount"/> belongs to the days <c>[From, To)</c> (REQ-POL-118).</summary>
internal readonly record struct EarningLineInput(string ElementLocator, string CoverageCode, string ChargeType, decimal Amount, BusinessDate From, BusinessDate To);

/// <summary>The days <c>[From, To)</c> on which the cover is suspended; <paramref name="To"/> null = still suspended.</summary>
internal readonly record struct SuspendedPeriod(BusinessDate From, BusinessDate? To)
{
    public bool Contains(BusinessDate day) => day >= From && (To is not { } end || day < end);
}

/// <summary>Premium earned on one day.</summary>
internal readonly record struct EarnedDay(BusinessDate Date, decimal Amount);

/// <summary>The earning of one element, coverage and charge type (the net of all its delta lines).</summary>
internal sealed record EarningGroup(string ElementLocator, string CoverageCode, string ChargeType, decimal Written, decimal Earned, decimal Suspended)
{
    public decimal Unearned => Written - Earned;
}

/// <summary>The result of <see cref="EarningCalculator.Compute"/>.</summary>
internal sealed record EarningResult(
    decimal Written, decimal Earned, decimal Suspended, int CoveredDays, int SuspendedDays, IReadOnlyList<EarningGroup> Groups, IReadOnlyList<EarnedDay> Daily)
{
    public decimal Unearned => Written - Earned;
}

/// <summary>
/// Daily earned premium (BO-POL-11, REQ-POL-118). Every line is spread over its own valid period one calendar day at a time. The
/// split is cumulative, so the rounding stays in the money rule's hands (<see cref="DecimalRounding.RoundTo"/>, NX-EC-01) and the days of a
/// line add up to the rounded line amount exactly: day k earns <c>round(amount * k / n) - round(amount * (k - 1) / n)</c>. Days on which
/// the cover is suspended earn nothing (REQ-POL-236); their share stays unearned. Pure: no I/O.
/// </summary>
internal static class EarningCalculator
{
    /// <summary>The daily split of one line amount over <paramref name="days"/> days; it sums to the rounded amount.</summary>
    public static decimal[] Spread(decimal amount, int days, int places, RoundingMode mode)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        var total = DecimalRounding.RoundTo(amount, places, mode);
        var spread = new decimal[days];
        var previous = 0m;
        for (var k = 1; k <= days; k++)
        {
            var cumulative = k == days ? total : DecimalRounding.RoundTo(total * k / days, places, mode);
            spread[k - 1] = cumulative - previous;
            previous = cumulative;
        }

        return spread;
    }

    /// <summary>Earns <paramref name="lines"/> up to and including <paramref name="asOf"/>.</summary>
    public static EarningResult Compute(
        IEnumerable<EarningLineInput> lines, IReadOnlyList<SuspendedPeriod> suspensions, BusinessDate asOf, int places, RoundingMode mode, bool includeDaily)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(suspensions);
        var groups = new Dictionary<(string, string, string), Group>();
        var daily = new SortedDictionary<BusinessDate, decimal>();
        var allDays = new SortedSet<BusinessDate>();
        var suspendedDays = new HashSet<BusinessDate>();
        foreach (var line in lines)
        {
            var n = line.To.DaysSince(line.From);
            if (n < 1)
            {
                // TODO(hardening): a line with an empty or inverted period carries no days; its amount is reported as written but never earns.
                Of(groups, line).Written += line.Amount;
                continue;
            }

            var group = Of(groups, line);
            group.Written += line.Amount;
            var spread = Spread(line.Amount, n, places, mode);
            for (var i = 0; i < n; i++)
            {
                var day = line.From.AddDays(i);
                if (day > asOf)
                {
                    break;
                }

                allDays.Add(day);
                if (suspensions.Any(s => s.Contains(day)))
                {
                    group.Suspended += spread[i];
                    suspendedDays.Add(day);
                    continue;
                }

                group.Earned += spread[i];
                daily[day] = daily.GetValueOrDefault(day) + spread[i];
            }
        }

        var result = groups.Values.Select(g => new EarningGroup(g.Element, g.Coverage, g.ChargeType, g.Written, g.Earned, g.Suspended))
            .OrderBy(g => g.ElementLocator, StringComparer.Ordinal).ThenBy(g => g.CoverageCode, StringComparer.Ordinal).ThenBy(g => g.ChargeType, StringComparer.Ordinal).ToList();
        var covered = allDays.Count(d => !suspendedDays.Contains(d));
        return new EarningResult(
            result.Sum(g => g.Written), result.Sum(g => g.Earned), result.Sum(g => g.Suspended), covered, suspendedDays.Count, result,
            includeDaily ? [.. daily.Where(d => d.Value != 0m).Select(d => new EarnedDay(d.Key, d.Value))] : []);
    }

    /// <summary>
    /// The suspended periods of a term from its Suspension and Reactivation transactions (effective instants as business days, in order):
    /// a suspension opens a period on its day, the next reactivation closes it on its day. A suspension on the day of its reactivation is empty.
    /// </summary>
    public static List<SuspendedPeriod> Periods(IEnumerable<(bool Suspend, BusinessDate Day)> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var periods = new List<SuspendedPeriod>();
        BusinessDate? open = null;
        foreach (var (suspend, day) in events)
        {
            if (suspend && open is null)
            {
                open = day;
            }
            else if (!suspend && open is { } from)
            {
                if (day > from)
                {
                    periods.Add(new SuspendedPeriod(from, day));
                }

                open = null;
            }
        }

        if (open is { } still)
        {
            periods.Add(new SuspendedPeriod(still, null));
        }

        return periods;
    }

    private static Group Of(Dictionary<(string, string, string), Group> groups, EarningLineInput line)
    {
        var key = (line.ElementLocator, line.CoverageCode, line.ChargeType);
        if (!groups.TryGetValue(key, out var group))
        {
            group = new Group { Element = line.ElementLocator, Coverage = line.CoverageCode, ChargeType = line.ChargeType };
            groups[key] = group;
        }

        return group;
    }

    private sealed class Group
    {
        public string Element { get; init; } = string.Empty;

        public string Coverage { get; init; } = string.Empty;

        public string ChargeType { get; init; } = string.Empty;

        public decimal Written { get; set; }

        public decimal Earned { get; set; }

        public decimal Suspended { get; set; }
    }
}
