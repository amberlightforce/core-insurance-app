using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Market.Contracts;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Modules.Market.Domain;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.Rules;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.Extensions.Configuration;

namespace CoreIns.Modules.Market.Services;

/// <summary>
/// <c>mkt.Currency.rule</c>, <c>mkt.Currency.convertFixed</c> and <c>mkt.Changeover.configuration</c> (BO-MKT-08, REQ-MKT-190/196-199).
/// The rule reads the currency roles and the rounding rule from the current configuration state and adds the rate types and missing-rate
/// policy (code data). Fixed conversion divides or multiplies by the plan's irrevocable rate and rounds once, to the target currency's
/// minor units, with <see cref="DecimalRounding"/> half away from zero, so a negative midpoint rounds symmetrically to a positive one.
/// TODO(hardening): rate types and the missing-rate policy as <c>cur.rate_type.*</c> keys; plans from pack data; triangulation between two legacy currencies.
/// </summary>
internal sealed class MarketCurrencyService(IConfigurationStates states, IClock clock, IConfiguration configuration) : IMarketCurrencyService
{
    private static readonly string[] ChangeoverKeys = [ConfigKeys.CurTransaction, ConfigKeys.CurFunctional, ConfigKeys.RoundingDefault, ConfigKeys.OrderOfOperations];

    private static readonly Dictionary<string, string> RateTypes = new(StringComparer.Ordinal)
    {
        ["booking"] = "REFERENCE",
        ["revaluation"] = "SPOT",
        ["group-reporting"] = "GROUP_MONTH_END",
        ["settlement"] = "SPOT",
        ["changeover"] = "FIXED",
    };

    private string Country => (configuration["Stamp:Country"] ?? "GR").ToUpperInvariant();

    private static DomainException Invalid(string message) => new(DomainError.Of(ModuleCode.MKT, "CFG-VALIDATION", message));

    private BusinessDate Today => clock.Now.ToBusinessDate(TimeZoneInfo.Utc);

    private string Jurisdiction(string? entity)
    {
        if (string.IsNullOrWhiteSpace(entity))
        {
            return Country;
        }

        // An entity code looks like GR-TEST; a bare country code is accepted too.
        var head = entity.Trim().Split('-')[0].ToUpperInvariant();
        return head.Length == 2 ? head : throw Invalid($"Unrecognised entity '{entity}'.");
    }

    public async Task<CurrencyRuleResponse> RuleAsync(string? entity = null, string? purpose = null, CancellationToken cancellationToken = default)
    {
        var jurisdiction = Jurisdiction(entity);
        var catalogue = await states.CurrentAsync(cancellationToken).ConfigureAwait(false);
        var today = Today;
        string? Text(string key) => catalogue.Find(key, jurisdiction, today)?.Value;

        var transaction = Text(ConfigKeys.CurTransaction);
        var functional = Text(ConfigKeys.CurFunctional);
        var purposeKey = string.IsNullOrWhiteSpace(purpose) ? null : purpose.Trim();
        var entry = (purposeKey is null ? null : catalogue.Find(ConfigKeys.RoundingPrefix + purposeKey, jurisdiction, today))
                    ?? catalogue.Find(ConfigKeys.RoundingDefault, jurisdiction, today);
        object? rounding = null;
        if (entry is not null)
        {
            var parsed = RoundingRule.Parse(entry.ToJsonElement());
            rounding = new { key = entry.Key, mode = parsed.ModeCode, scale = parsed.Scale, level = parsed.Level, legalStatus = entry.LegalStatus.ToString() };
        }

        var rateType = purposeKey is not null && RateTypes.TryGetValue(purposeKey, out var rt) ? rt : "REFERENCE";
        return new CurrencyRuleResponse
        {
            Rule = JsonSerializer.SerializeToElement(new
            {
                jurisdiction,
                purpose = purposeKey,
                roles = new { transaction, functional, group = "USD", settlement = transaction },
                rateType,
                missingRate = new { policy = "LATEST_WITHIN", maxAgeDays = 3, then = "FAIL" },
                rounding,
                configurationHash = catalogue.Hash.ToString(),
                failClosed = transaction is null || functional is null,
            }),
        };
    }

    public Task<CurrencyConvertFixedResponse> ConvertFixedAsync(CurrencyConvertFixedRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Amount is not { } amount)
        {
            throw Invalid("amount is required.");
        }

        var from = Code(request.From, "from");
        var to = Code(request.To, "to");
        if (from == to)
        {
            throw Invalid("from and to must differ.");
        }

        if (!string.Equals(from, amount.Currency.Code, StringComparison.Ordinal))
        {
            throw Invalid("from must be the currency of amount.");
        }

        var planText = request.Plan is { ValueKind: JsonValueKind.String } p ? p.GetString() : null;
        var plan = string.IsNullOrWhiteSpace(planText)
            ? ChangeoverPlans.ForPair(from, to)
            : Guid.TryParse(planText, out var id) ? ChangeoverPlans.ById(id) : ChangeoverPlans.ByCode(planText);
        if (plan is null)
        {
            throw new DomainException(DomainError.Of(ModuleCode.MKT, "CFG-RULE-MISSING", $"No fixed-rate plan for {from} to {to}; the operation fails closed."));
        }

        var toEuro = from == plan.LegacyCurrency && to == ChangeoverPlan.Euro;
        var fromEuro = from == ChangeoverPlan.Euro && to == plan.LegacyCurrency;
        if (!toEuro && !fromEuro)
        {
            throw Invalid($"Plan {plan.Code} converts only between {ChangeoverPlan.Euro} and {plan.LegacyCurrency}; there is no triangulation.");
        }

        // Council Regulation 1103/97: divide to euro, multiply from euro, round once to the target's minor units, never use an inverse rate.
        var targetScale = toEuro ? Currency.EUR.MinorUnits : plan.LegacyMinorUnits;
        var raw = toEuro ? amount.Amount / plan.Rate : amount.Amount * plan.Rate;
        var converted = DecimalRounding.RoundTo(raw, targetScale, RoundingMode.HalfUp);

        return Task.FromResult(new CurrencyConvertFixedResponse
        {
            Converted = JsonSerializer.SerializeToElement(new
            {
                amount = converted.ToString(CultureInfo.InvariantCulture),
                currency = to,
                scale = targetScale,
                unrounded = raw.ToString(CultureInfo.InvariantCulture),
                residual = (raw - converted).ToString(CultureInfo.InvariantCulture),
            }),
            Rule = JsonSerializer.SerializeToElement(new
            {
                planId = plan.Id,
                plan = plan.Code,
                rate = plan.Rate.ToString(CultureInfo.InvariantCulture),
                direction = toEuro ? "TO_EURO" : "FROM_EURO",
                rounding = "HALF_UP",
                effectiveFrom = plan.EffectiveFrom.ToString(),
                planState = StateOf(plan),
                legalStatus = plan.LegalStatus.ToString(),
                source = plan.Source,
            }),
        });
    }

    /// <summary><c>mkt.Changeover.configuration</c>: the MKT keys bound to a plan id and the plan's activation state. No plan id lists every plan.</summary>
    public async Task<ChangeoverConfigurationResponse> ConfigurationAsync(Guid? planId, CancellationToken cancellationToken = default)
    {
        var catalogue = await states.CurrentAsync(cancellationToken).ConfigureAwait(false);
        var today = Today;
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var key in ChangeoverKeys)
        {
            if (catalogue.Find(key, Country, today) is { } e)
            {
                values[key] = new { value = e.Value, legalStatus = e.LegalStatus.ToString() };
            }
        }

        object View(ChangeoverPlan plan) => new
        {
            planId = plan.Id, plan = plan.Code, legacyCurrency = plan.LegacyCurrency, rate = plan.Rate.ToString(CultureInfo.InvariantCulture),
            effectiveFrom = plan.EffectiveFrom.ToString(), state = StateOf(plan), legalStatus = plan.LegalStatus.ToString(),
        };

        object activation = planId is null
            ? ChangeoverPlans.All.Select(View).ToList()
            : View(ChangeoverPlans.ById(planId.Value)
                   ?? throw new DomainException(DomainError.Of(ModuleCode.MKT, "CFG-RULE-MISSING", $"No changeover plan {planId}; the operation fails closed.")));
        return new ChangeoverConfigurationResponse
        {
            Keys = JsonSerializer.SerializeToElement(ChangeoverKeys),
            Values = JsonSerializer.SerializeToElement(values),
            ActivationState = JsonSerializer.SerializeToElement(activation),
        };
    }

    private string StateOf(ChangeoverPlan plan) => Today >= plan.EffectiveFrom ? "ACTIVE" : "PLANNED";

    /// <summary>An ISO 4217 code, or a withdrawn national currency of a plan (HRK, CYP, GRD), which the ISO table no longer lists.</summary>
    private static string Code(JsonElement? element, string name)
    {
        var text = element is { ValueKind: JsonValueKind.String } e ? e.GetString()?.ToUpperInvariant() : null;
        return text is not null && (Currency.TryFromCode(text, out _) || ChangeoverPlans.All.Any(p => p.LegacyCurrency == text))
            ? text
            : throw Invalid($"{name} must be an ISO 4217 currency code.");
    }
}
