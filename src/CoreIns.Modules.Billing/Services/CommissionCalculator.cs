using CoreIns.Rules;

namespace CoreIns.Modules.Billing.Services;

/// <summary>One producer share of a collected item: its percentage share of the business and the agreed rate.</summary>
internal sealed record CommissionShare(string ProducerCode, decimal SharePct, decimal RatePct, Guid? VersionId, IReadOnlyList<string> Explanation);

/// <summary>
/// The commission arithmetic of BO-BIL-16, free of persistence.
/// TODO(hardening): currencies with other minor units (the cent allocator is two-decimal).
/// </summary>
internal static class CommissionCalculator
{
    private const int Places = 2;

    /// <summary>
    /// Commission of the producers on a collected amount: each exact amount is base x share x rate; the total is rounded once and split over the
    /// producers by largest remainder, so the parts always add up to the rounded total.
    /// </summary>
    public static decimal[] Earn(decimal collected, IReadOnlyList<CommissionShare> shares)
    {
        ArgumentNullException.ThrowIfNull(shares);
        if (shares.Count == 0)
        {
            return [];
        }

        var exacts = shares.Select(s => collected * s.SharePct / 100m * s.RatePct / 100m).ToList();
        var total = DecimalRounding.RoundTo(exacts.Sum(), Places, DecimalRounding.DefaultMoneyMode);
        return CentAllocation.Distribute(total, exacts);
    }

    /// <summary>
    /// Clawback of the commission paid on a policy when premium is credited back (a pro-rata cancellation): each producer gives back its original
    /// commission in the proportion credited to invoiced, never more than the commission it still holds. Results are zero or negative.
    /// </summary>
    public static decimal[] Clawback(IReadOnlyList<decimal> originalCommissions, IReadOnlyList<decimal> netCommissions, decimal credited, decimal invoiced)
    {
        ArgumentNullException.ThrowIfNull(originalCommissions);
        ArgumentNullException.ThrowIfNull(netCommissions);
        if (originalCommissions.Count == 0 || invoiced <= 0m || credited <= 0m)
        {
            return [.. originalCommissions.Select(_ => 0m)];
        }

        var ratio = Math.Min(1m, credited / invoiced);
        var exacts = originalCommissions.Select((o, i) => -Math.Min(Math.Max(o, 0m) * ratio, Math.Max(netCommissions[i], 0m))).ToList();
        var total = DecimalRounding.RoundTo(exacts.Sum(), Places, DecimalRounding.DefaultMoneyMode);
        return CentAllocation.Distribute(total, exacts);
    }
}
