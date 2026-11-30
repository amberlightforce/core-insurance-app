using System.Security.Cryptography;
using System.Text;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.SharedKernel;

namespace CoreIns.Modules.Market.Domain;

/// <summary>
/// An irrevocably fixed conversion between the euro and a national currency (REQ-MKT-198/199): <c>1 EUR = Rate Legacy</c>. MKT keeps
/// only the rate, the effective date and the rounding/dual-display keys; MIG owns the changeover plan itself (R-82).
/// </summary>
internal sealed record ChangeoverPlan(string Code, string LegacyCurrency, decimal Rate, int LegacyMinorUnits, BusinessDate EffectiveFrom, LegalStatus LegalStatus, string Source)
{
    /// <summary>Deterministic plan id from the plan code, so a MIG plan can reference it without a registry row.</summary>
    public Guid Id => new(SHA256.HashData(Encoding.UTF8.GetBytes($"mkt-changeover-plan|{Code}")).AsSpan(0, 16));

    public static string Euro => "EUR";
}

/// <summary>The fixed-rate plans known to the slice. TODO(hardening): move to versioned pack data and have MIG register its plan ids.</summary>
internal static class ChangeoverPlans
{
    public static IReadOnlyList<ChangeoverPlan> All { get; } =
    [
        new("EUR-BGN", "BGN", 1.95583m, 2, new BusinessDate(2026, 1, 1), LegalStatus.Settled, "Council irrevocable rate 1 EUR = 1.95583 BGN (Bulgaria changeover test fixture, PRD-17 REQ-MKT-198)"),
        new("EUR-HRK", "HRK", 7.53450m, 2, new BusinessDate(2023, 1, 1), LegalStatus.Settled, "Council irrevocable rate 1 EUR = 7.53450 HRK"),
        new("EUR-CYP", "CYP", 0.585274m, 2, new BusinessDate(2008, 1, 1), LegalStatus.Settled, "Council irrevocable rate 1 EUR = 0.585274 CYP"),
        new("EUR-GRD", "GRD", 340.750m, 0, new BusinessDate(2001, 1, 1), LegalStatus.Settled, "Council irrevocable rate 1 EUR = 340.750 GRD"),
    ];

    public static ChangeoverPlan? ByCode(string code) => All.FirstOrDefault(p => string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase));

    public static ChangeoverPlan? ById(Guid id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>The plan that links exactly these two currencies in either direction.</summary>
    public static ChangeoverPlan? ForPair(string from, string to) =>
        All.FirstOrDefault(p => (ChangeoverPlan.Euro == from && p.LegacyCurrency == to) || (ChangeoverPlan.Euro == to && p.LegacyCurrency == from));
}
