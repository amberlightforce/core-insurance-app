using System.Security.Cryptography;
using System.Text;
using CoreIns.Rules;

namespace CoreIns.Modules.Claims.Services.Fraud;

/// <summary>The facts one claim is scored on (BO-CLM-11). Counts and amounts only: no claimant data enters the rule set.</summary>
/// <param name="LateReportDays">Days from the loss date to the notice date.</param>
/// <param name="PriorClaims12m">Other claims of the same insured with a loss date in the 12 months before this loss.</param>
/// <param name="OpenReserve">Open reserve of the claim's open exposures, EUR.</param>
/// <param name="BankAccountReuse">True when a payee account of the claim (masked IBAN) is also held by another party on another claim.</param>
internal sealed record FraudFacts(int LateReportDays, int PriorClaims12m, decimal OpenReserve, bool BankAccountReuse);

/// <summary>One indicator that fired.</summary>
internal sealed record FraudIndicatorHit(string Code, int Weight);

/// <summary>The outcome of a scoring.</summary>
internal sealed record FraudOutcome(string RuleVersion, string RuleHash, int Score, int Threshold, string Band, bool ThresholdExceeded, IReadOnlyList<FraudIndicatorHit> Indicators);

/// <summary>One rule of a rule set: a code, the weight added when the CEL condition is true.</summary>
internal sealed record FraudRule(string Code, int Weight, string Condition);

/// <summary>
/// A versioned fraud rule set (BO-CLM-11). A new version is a new instance with a new <see cref="Version"/>; stored scores keep the version and
/// the content hash they were produced with. TODO(hardening): load rule sets from a PLT-managed, approved configuration instead of code.
/// </summary>
internal sealed record FraudRuleSet(string Version, int Threshold, int MediumFrom, IReadOnlyList<FraudRule> Rules)
{
    /// <summary>Rule set 1. A score at or above the threshold opens an SIU case. ILLUSTRATIVE weights until SIU owns the list.</summary>
    public static FraudRuleSet V1 { get; } = new(
        "FRAUD-RULES-1",
        Threshold: 60,
        MediumFrom: 30,
        [
            new("LATE_REPORT", 20, "lateReportDays > 14"),
            new("LATE_REPORT_SEVERE", 20, "lateReportDays > 60"),
            new("REPEAT_CLAIMANT", 30, "priorClaims12m >= 2"),
            new("RESERVE_HIGH", 25, "openReserve >= 50000.00"),
            new("BANK_ACCOUNT_REUSE", 40, "bankAccountReuse"),
        ]);
}

/// <summary>Scores facts with a rule set on the CoreIns.Rules engine (CEL subset): deterministic, fails closed.</summary>
internal sealed class FraudScorer
{
    private static readonly InputSchema Schema = InputSchema.Define()
        .Variable("lateReportDays", RuleType.Int)
        .Variable("priorClaims12m", RuleType.Int)
        .Variable("openReserve", RuleType.Decimal)
        .Variable("bankAccountReuse", RuleType.Bool)
        .Build();

    private readonly FraudRuleSet _set;
    private readonly (FraudRule Rule, CompiledExpression Expression)[] _compiled;

    public FraudScorer(FraudRuleSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        _set = set;
        var env = RuleEnvironment.Create(Schema);
        _compiled = [.. set.Rules.Select(r => (r, env.Compile(r.Condition, RuleType.Bool)))];
        var text = string.Join('|', _set.Version, _set.Threshold, _set.MediumFrom, string.Join(';', _compiled.Select(c => $"{c.Rule.Code}:{c.Rule.Weight}:{c.Expression.ContentHash}")));
        RuleHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>The default scorer: rule set 1.</summary>
    public static FraudScorer Default { get; } = new(FraudRuleSet.V1);

    /// <summary>Hash over the version, threshold, weights and the content hashes of the compiled conditions.</summary>
    public string RuleHash { get; }

    public string Version => _set.Version;

    /// <summary>Evaluates every rule; a rule that fails to evaluate fires nothing (the score never rises on an error).</summary>
    public FraudOutcome Score(FraudFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var inputs = Schema.NewInputs()
            .Set("lateReportDays", facts.LateReportDays)
            .Set("priorClaims12m", facts.PriorClaims12m)
            .Set("openReserve", facts.OpenReserve)
            .Set("bankAccountReuse", facts.BankAccountReuse)
            .Build();
        var hits = new List<FraudIndicatorHit>();
        foreach (var (rule, expression) in _compiled)
        {
            var result = expression.Evaluate(inputs);
            if (result is { IsSuccess: true, Value: BoolValue { Value: true } })
            {
                hits.Add(new FraudIndicatorHit(rule.Code, rule.Weight));
            }
        }

        var score = hits.Sum(h => h.Weight);
        var band = score >= _set.Threshold ? "HIGH" : score >= _set.MediumFrom ? "MEDIUM" : "LOW";
        return new FraudOutcome(_set.Version, RuleHash, score, _set.Threshold, band, score >= _set.Threshold, hits);
    }
}
