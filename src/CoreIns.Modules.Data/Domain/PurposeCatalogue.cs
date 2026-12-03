namespace CoreIns.Modules.Data.Domain;

/// <summary>
/// The catalogue of data sets a purpose grant can cover, with each column's allowed purposes (BO-DAT-07, DAT-ERR-061). Identifier columns
/// (policy, claim, invoice, aggregate ids) are personal data under the pseudonymisation rules and are allowed only for AUDIT and
/// REGULATORY_REPORTING; the rest are allowed for every purpose. A data set or column that is not listed cannot be granted (fail closed).
/// </summary>
internal static class PurposeCatalogue
{
    public const string ActuarialAnalysis = "ACTUARIAL_ANALYSIS";
    public const string RegulatoryReporting = "REGULATORY_REPORTING";
    public const string FinancialClose = "FINANCIAL_CLOSE";
    public const string Audit = "AUDIT";

    public static readonly IReadOnlyList<string> Purposes = [ActuarialAnalysis, RegulatoryReporting, FinancialClose, Audit];

    private static readonly string[] All = [.. Purposes];
    private static readonly string[] Identifying = [Audit, RegulatoryReporting];

    public const string FactPolicyTerm = "rpt_conformed.fact_policy_term";
    public const string FactPremium = "rpt_conformed.fact_premium";
    public const string FactClaimMovement = "rpt_conformed.fact_claim_movement";
    public const string EventLedger = "rpt_raw.event_ledger";

    private static readonly Dictionary<string, Dictionary<string, string[]>> Sets = new(StringComparer.Ordinal)
    {
        [FactPolicyTerm] = new(StringComparer.Ordinal)
        {
            ["row_id"] = All, ["source_event_id"] = All, ["product_code"] = All, ["status"] = All, ["sum_insured"] = All,
            ["policy_id"] = Identifying, ["term_id"] = Identifying, ["postcode_area"] = Identifying,
        },
        [FactPremium] = new(StringComparer.Ordinal)
        {
            ["row_id"] = All, ["source_event_id"] = All, ["product_code"] = All, ["amount"] = All, ["currency"] = All,
            ["invoice_id"] = Identifying, ["term_id"] = Identifying,
        },
        [FactClaimMovement] = new(StringComparer.Ordinal)
        {
            ["row_id"] = All, ["source_event_id"] = All, ["product_code"] = All, ["amount"] = All, ["currency"] = All,
            ["claim_id"] = Identifying, ["policy_term_id"] = Identifying,
        },
        [EventLedger] = new(StringComparer.Ordinal)
        {
            ["event_id"] = All, ["registry_name"] = All, ["occurred_at"] = All,
            ["aggregate_id"] = Identifying,
        },
    };

    public static IReadOnlyCollection<string> DataSets => Sets.Keys;

    public static bool IsPurpose(string? value) => value is not null && Purposes.Contains(value, StringComparer.Ordinal);

    /// <summary>The columns of the data set, or null when the data set is not catalogued.</summary>
    public static IReadOnlyCollection<string>? ColumnsOf(string dataSet) => Sets.TryGetValue(dataSet, out var c) ? c.Keys : null;

    /// <summary>True when the purpose may read the column (the data set and column must be catalogued).</summary>
    public static bool Allows(string dataSet, string column, string purpose) =>
        Sets.TryGetValue(dataSet, out var c) && c.TryGetValue(column, out var purposes) && purposes.Contains(purpose, StringComparer.Ordinal);

    /// <summary>What a lineage trace reads: the source rows (ids, amounts) and the raw events with their aggregate ids.</summary>
    public static readonly IReadOnlyList<string> TraceFactColumns = ["row_id", "source_event_id", "amount"];

    public static readonly IReadOnlyList<string> TraceLedgerColumns = ["event_id", "aggregate_id"];
}
