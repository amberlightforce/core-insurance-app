using CoreIns.SharedKernel;
using Microsoft.Extensions.Configuration;

namespace CoreIns.Modules.Compliance.Returns;

/// <summary>
/// The rule set of the A1004 return and the ENFIA confirmation (PRD-11 §9.1: A1004/2024 as amended by A1185/2024, REQ-CMP-178/179/180; BR-CMP-040/041).
/// Every value here is a PRD reading that no legal source in the repository confirms, so the set is <c>Unverified</c> unless configuration
/// (<c>Compliance:Returns</c>) says otherwise: a return or confirmation built on it can be prepared and reviewed but is refused for approval,
/// submission and transmission in Production (D-USR-19). An empty or non-positive value fails closed (a blocking finding), never a pass.
/// TODO(hardening): read these as MKT pack keys with effective dates once the Greek pack carries them; the file layout belongs to the pack's StatutoryDataReturnFormat (REQ-DAT-128).
/// </summary>
internal sealed class ReturnRules
{
    public const string Settled = "Settled";

    /// <summary>Rule-set version stored with each return.</summary>
    public string Version { get; set; } = "A1004-2024+A1185-2024/provisional-1";

    /// <summary>Settled, Unverified or PendingOpinion; the default is Unverified.</summary>
    public string LegalStatus { get; set; } = "Unverified";

    /// <summary>Cover codes in scope of the A1004 return (REQ-CMP-178: earthquake, fire or flood).</summary>
    public List<string> ReturnRisks { get; set; } = ["EARTHQUAKE", "FIRE", "FLOOD"];

    /// <summary>Cover codes the insurer must hold to confirm an ENFIA match (F-10: earthquake, fire and flood).</summary>
    public List<string> EnfiaRequiredRisks { get; set; } = ["EARTHQUAKE", "FIRE", "FLOOD"];

    /// <summary>Minimum cover days in the reference year for an ENFIA confirmation (BR-CMP-041: 90).</summary>
    public int EnfiaMinCoverDays { get; set; } = 90;

    /// <summary>Return deadline: day and month of the year after the reference year (BR-CMP-040: 10 January; the earlier 25 January is superseded).</summary>
    public int ReturnDueMonth { get; set; } = 1;

    public int ReturnDueDay { get; set; } = 10;

    /// <summary>ENFIA confirmation deadline (K-10: 28 February).</summary>
    public int EnfiaDueMonth { get; set; } = 2;

    public int EnfiaDueDay { get; set; } = 28;

    public bool IsSettled => string.Equals(LegalStatus, Settled, StringComparison.Ordinal);

    /// <summary>The normalised status (an unknown text counts as Unverified).</summary>
    public string Status => LegalStatus is "Settled" or "PendingOpinion" ? LegalStatus : "Unverified";

    public bool ReturnRulesComplete => ReturnRisks.Count > 0 && ReturnDueMonth is >= 1 and <= 12 && ReturnDueDay is >= 1 and <= 31;

    public bool EnfiaRulesComplete => EnfiaRequiredRisks.Count > 0 && EnfiaMinCoverDays > 0 && EnfiaDueMonth is >= 1 and <= 12 && EnfiaDueDay is >= 1 and <= 31;

    public BusinessDate? ReturnDue(int referenceYear) => Due(referenceYear + 1, ReturnDueMonth, ReturnDueDay);

    public BusinessDate? EnfiaDue(int referenceYear) => Due(referenceYear + 1, EnfiaDueMonth, EnfiaDueDay);

    private static BusinessDate? Due(int year, int month, int day) =>
        month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new BusinessDate(new DateOnly(year, month, day)) : null;

    public static ReturnRules From(IConfiguration configuration) =>
        configuration.GetSection("Compliance:Returns").Get<ReturnRules>() ?? new ReturnRules();
}
