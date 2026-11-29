using System.Globalization;

namespace CoreIns.Modules.Finance.Domain;

/// <summary>
/// IFRS 17 grouping rules (BO-FIN-14a, REQ-FIN-011, REQ-FIN-121..128): a group is portfolio, annual cohort, profitability group and measurement
/// model, fixed at initial recognition and never reassessed (para. 24). A group never holds contracts issued more than a year apart because the
/// cohort is the calendar year of the recognition date (BR-FIN-030). The default decision table puts every contract into NO_SIGNIFICANT_POSSIBILITY
/// (PRD-09 section 10.2); PAA is chosen when coverage is at most 12 months (BR-FIN-035). Nothing here is verified by an actuary: groups carry
/// <see cref="Unverified"/> as their legal status, which is the fail-closed default (PRD-09 OI-FIN-12).
/// </summary>
internal static class Ifrs17
{
    public const string Issued = "ISSUED";
    public const string ReinsuranceHeld = "REINSURANCE_HELD";

    public const string SubjectTerm = "TERM";
    public const string SubjectRiContract = "RI_CONTRACT";

    public const string AssignmentEntry = "ASSIGNMENT";
    public const string ReversalEntry = "REVERSAL";

    public const string Onerous = "ONEROUS";
    public const string NoSignificantPossibility = "NO_SIGNIFICANT_POSSIBILITY";
    public const string Remaining = "REMAINING";

    public const string Paa = "PAA";
    public const string GmmRequired = "GMM_REQUIRED";

    public const string Open = "OPEN";

    /// <summary>Fail-closed legal status of every measurement assumption (eligibility threshold, cohort calendar, default decision table).</summary>
    public const string Unverified = "Unverified";

    public const string Book = "IFRS17";
    public const string DefaultRuleId = "DEFAULT-NSP";
    public const string DefaultDecisionTable = "default-1";
    public const string ImportRuleId = "IMPORT";
    public const string CorrectionRuleId = "CORRECTION";

    /// <summary>Premium basis of the LRC (D-CON-12): PREMIUMS_RECEIVED is the configured default.</summary>
    public const string LrcPremiumBasis = "PREMIUMS_RECEIVED";

    public static readonly string[] ProfitabilityGroups = [Onerous, NoSignificantPossibility, Remaining];

    public static bool IsProfitabilityGroup(string value) => Array.IndexOf(ProfitabilityGroups, value) >= 0;

    /// <summary>The cohort: the calendar year containing the recognition date.</summary>
    public static string Cohort(DateOnly recognitionDate) => recognitionDate.Year.ToString(CultureInfo.InvariantCulture);

    /// <summary>PAA applies when the coverage period is at most 12 months; otherwise the group is flagged GMM_REQUIRED.</summary>
    public static bool PaaEligible(DateOnly start, DateOnly end) => end > start && end <= start.AddMonths(12);

    public static string ModelOf(bool paaEligible) => paaEligible ? Paa : GmmRequired;

    /// <summary>portfolio-cohort-profitability-model, upper case.</summary>
    public static string GroupCode(string portfolio, string cohort, string profitabilityGroup, string model) =>
        string.Join('-', portfolio.ToUpperInvariant(), cohort.ToUpperInvariant(), profitabilityGroup, model);

    /// <summary>Portfolio of an issued term. TODO(hardening): the PFC IFRS 17 portfolio mapping of the product (REQ-FIN-121); until then the product code is the portfolio.</summary>
    public static string PortfolioOfProduct(string productCode) => productCode.Trim().ToUpperInvariant();

    /// <summary>Reinsurance-held groups are separate per RI contract (para. 60 onward, REQ-FIN-139).</summary>
    public static string PortfolioOfRiContract(string contractNumber) => "RI-" + contractNumber.Trim().ToUpperInvariant();

    /// <summary>The half-open date range of an accounting period code (yyyy-MM), or null when the code is malformed.</summary>
    public static (DateOnly Start, DateOnly End)? Period(string yearMonth)
    {
        if (!DateOnly.TryParseExact(yearMonth + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first))
        {
            return null;
        }

        return (first, first.AddMonths(1));
    }
}
