using System.Globalization;
using System.Text.Json.Nodes;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;

namespace CoreIns.Modules.Rating.Domain;

/// <summary>
/// Customer-facing views of stored worksheets (BO-RAT-03, REQ-RAT-008, REQ-RAT-236): the premium breakdown by coverage and charge category,
/// and the step-by-step explanation of what changed between two worksheets. Pure: only reads the worksheet JSON, adds and subtracts the stored
/// amounts (no rounding, nothing is recomputed) and takes its text from the step explanations the worksheet carries.
/// </summary>
internal static class BreakdownBuilder
{
    // TODO(hardening): coverage labels should come from the product definition (PFC), not from this table.
    private static readonly Dictionary<string, (string En, string El)> CoverageLabels = new(StringComparer.Ordinal)
    {
        ["MTPL"] = ("Motor third-party liability", "Αστική ευθύνη αυτοκινήτου"),
        ["OWN-DAMAGE"] = ("Own damage", "Ίδιες ζημιές"),
        ["WINDSCREEN"] = ("Windscreen", "Παρμπρίζ"),
    };

    public static string CoverageLabel(string code, string language) =>
        CoverageLabels.TryGetValue(code, out var label) ? (language == "el" ? label.El : label.En) : code;

    // ---- breakdown -----------------------------------------------------------------------------------------------------------------------

    /// <summary>Grouped lines (one per coverage with its premium, taxes and total), factor categories (what each step added) and the totals.</summary>
    public static JsonObject Breakdown(JsonObject worksheet, string audience, string language)
    {
        var intermediary = string.Equals(audience, "intermediary", StringComparison.OrdinalIgnoreCase);
        var taxes = Items(worksheet, "taxes");
        var groups = new JsonArray();
        var effects = new Dictionary<string, Effect>(StringComparer.Ordinal);
        var order = new List<string>();
        var premiumSum = 0m;
        var taxSum = 0m;
        var multi = MultiVehicleKeys(worksheet);

        foreach (var line in Items(worksheet, "lines"))
        {
            var segment = Text(line, "segmentId");
            var coverage = Text(line, "coverageCode");
            var premium = Amount(line, "annualPremium");
            var lineTaxes = new JsonArray();
            var lineTax = 0m;
            foreach (var tax in taxes.Where(t => Text(t, "segmentId") == segment && Text(t, "coverageCode") == coverage
                && (Text(t, "elementId").Length == 0 || Text(t, "elementId") == Text(line, "elementId"))))
            {
                lineTax += Amount(tax, "amount");
                lineTaxes.Add(new JsonObject
                {
                    ["category"] = Text(tax, "category"),
                    ["chargeType"] = Text(tax, "chargeType"),
                    ["rate"] = Text(tax, "rate"),
                    ["base"] = Text(tax, "base"),
                    ["amount"] = Text(tax, "amount"),
                    ["provisional"] = tax?["provisional"]?.GetValue<bool>() ?? false,
                });
            }

            premiumSum += premium;
            taxSum += lineTax;
            var group = new JsonObject
            {
                ["segmentId"] = segment,
                ["coverageCode"] = coverage,
                ["label"] = CoverageLabel(coverage, language),
                ["chargeType"] = Text(line, "chargeType"),
                ["premium"] = Format(premium),
                ["taxes"] = lineTaxes,
                ["tax"] = Format(lineTax),
                ["total"] = Format(premium + lineTax),
            };
            if (multi.Contains(PlainKey(line)))
            {
                group["elementId"] = Text(line, "elementId");
            }

            if (intermediary)
            {
                group["steps"] = StepsOf(line, language);
            }

            groups.Add(group);
            foreach (var step in Items(line, "steps"))
            {
                var id = Text(step, "step");
                if (!effects.TryGetValue(id, out var effect))
                {
                    effects[id] = effect = new Effect(id, Text(step, "kind"), Label(step, language));
                    order.Add(id);
                }

                effect.Add(coverage, StepEffect(step));
            }
        }

        var categories = new JsonArray(order.Select(id => (JsonNode)effects[id].ToJson(delta: false)).ToArray());
        var totals = worksheet["totals"] as JsonObject ?? new JsonObject();
        var result = new JsonObject
        {
            ["audience"] = intermediary ? "intermediary" : "customer",
            ["language"] = language,
            ["currency"] = Text(worksheet["header"], "currency"),
            ["groupedLines"] = groups,
            ["factorCategories"] = categories,
            ["taxCategories"] = TaxCategories(taxes),
            ["totals"] = new JsonObject
            {
                ["coveragePremium"] = Text(totals, "coveragePremium"),
                ["tax"] = Text(totals, "tax"),
                ["gross"] = Text(totals, "gross"),
                ["reconciled"] = premiumSum == Amount(totals, "coveragePremium") && taxSum == Amount(totals, "tax"),
            },
        };
        var notice = Text(worksheet["header"], "notice");
        if (notice.Length > 0)
        {
            result["notice"] = notice;
        }

        return result;
    }

    private static JsonArray TaxCategories(JsonArray taxes) =>
        new(taxes.GroupBy(t => (Category: Text(t, "category"), Charge: Text(t, "chargeType")))
            .Select(g => (JsonNode)new JsonObject
            {
                ["category"] = g.Key.Category,
                ["chargeType"] = g.Key.Charge,
                ["amount"] = Format(g.Sum(t => Amount(t, "amount"))),
            }).ToArray());

    private static JsonArray StepsOf(JsonNode? line, string language) => new(Items(line, "steps").Select(s => (JsonNode)new JsonObject
    {
        ["step"] = Text(s, "step"),
        ["kind"] = Text(s, "kind"),
        ["label"] = Label(s, language),
        ["value"] = Text(s, "value"),
        ["applied"] = s?["applied"]?.GetValue<bool>() ?? false,
        ["effect"] = Format(StepEffect(s)),
    }).ToArray());

    // ---- change explanation --------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What changed from <paramref name="before"/> to <paramref name="after"/> (two worksheets of one job): the input fields that differ,
    /// the effect per step (they sum to the change of the coverage premium), the tax change and the total change.
    /// </summary>
    public static JsonObject ChangeExplanation(JsonObject before, JsonObject after, string language)
    {
        var effects = new Dictionary<string, Effect>(StringComparer.Ordinal);
        var order = new List<string>();
        var coverageChanges = new JsonArray();
        var multi = MultiVehicleKeys(before);
        multi.UnionWith(MultiVehicleKeys(after));
        var keys = Items(after, "lines").Concat(Items(before, "lines")).Select(l => Key(l, multi)).Distinct().ToList();
        foreach (var key in keys)
        {
            var b = Items(before, "lines").FirstOrDefault(l => Key(l, multi) == key);
            var a = Items(after, "lines").FirstOrDefault(l => Key(l, multi) == key);
            var beforePremium = b is null ? 0m : Amount(b, "annualPremium");
            var afterPremium = a is null ? 0m : Amount(a, "annualPremium");
            var coverage = Text(a ?? b, "coverageCode");
            var changed = new JsonObject
            {
                ["segmentId"] = Text(a ?? b, "segmentId"),
                ["coverageCode"] = coverage,
                ["label"] = CoverageLabel(coverage, language),
                ["before"] = b is null ? null : Format(beforePremium),
                ["after"] = a is null ? null : Format(afterPremium),
                ["change"] = Format(afterPremium - beforePremium),
            };
            if (multi.Contains(PlainKey(a ?? b)))
            {
                changed["elementId"] = Text(a ?? b, "elementId");
            }

            coverageChanges.Add(changed);

            // Per step: the effect in the new line minus the effect in the old one (a missing line counts as nothing). A line's step
            // effects telescope to its premium, so the step changes sum to the premium change.
            var steps = Items(a, "steps").Concat(Items(b, "steps")).Select(s => Text(s, "step")).Distinct().ToList();
            foreach (var id in steps)
            {
                var sa = Items(a, "steps").FirstOrDefault(s => Text(s, "step") == id);
                var sb = Items(b, "steps").FirstOrDefault(s => Text(s, "step") == id);
                if (!effects.TryGetValue(id, out var effect))
                {
                    var template = sa ?? sb;
                    effects[id] = effect = new Effect(id, Text(template, "kind"), Label(template, language));
                    order.Add(id);
                }

                effect.AddChange(
                    coverage, (sa is null ? 0m : StepEffect(sa)) - (sb is null ? 0m : StepEffect(sb)),
                    sb is null ? null : Text(sb, "value"), sa is null ? null : Text(sa, "value"));
            }
        }

        var effectList = new JsonArray();
        var effectSum = 0m;
        foreach (var id in order)
        {
            effectSum += effects[id].Total;
            if (effects[id].HasChange)
            {
                effectList.Add(effects[id].ToJson(delta: true));
            }
        }

        var premiumChange = Amount(after["totals"], "coveragePremium") - Amount(before["totals"], "coveragePremium");
        var taxChange = Amount(after["totals"], "tax") - Amount(before["totals"], "tax");
        var grossChange = Amount(after["totals"], "gross") - Amount(before["totals"], "gross");
        var inputChanges = new JsonArray();
        InputDiff(before["inputs"], after["inputs"], "inputs", inputChanges);
        return new JsonObject
        {
            ["language"] = language,
            ["currency"] = Text(after["header"], "currency"),
            ["inputChanges"] = inputChanges,
            ["effects"] = effectList,
            ["coverageChanges"] = coverageChanges,
            ["summary"] = new JsonObject
            {
                ["premiumBefore"] = Text(before["totals"], "coveragePremium"),
                ["premiumAfter"] = Text(after["totals"], "coveragePremium"),
                ["premiumChange"] = Format(premiumChange),
                ["taxChange"] = Format(taxChange),
                ["grossBefore"] = Text(before["totals"], "gross"),
                ["grossAfter"] = Text(after["totals"], "gross"),
                ["grossChange"] = Format(grossChange),
                ["effectsSumToPremiumChange"] = effectSum == premiumChange,
                ["grossReconciled"] = premiumChange + taxChange == grossChange,
            },
        };
    }

    private static string PlainKey(JsonNode? line) => Text(line, "segmentId") + "/" + Text(line, "coverageCode");

    /// <summary>A line is keyed by segment and coverage; when a segment has several vehicles the vehicle's element id is part of the key.</summary>
    private static string Key(JsonNode? line, HashSet<string> multi) => multi.Contains(PlainKey(line)) ? PlainKey(line) + "/" + Text(line, "elementId") : PlainKey(line);

    /// <summary>The segment/coverage pairs that occur on more than one line (one per vehicle) in the worksheet.</summary>
    private static HashSet<string> MultiVehicleKeys(JsonNode? worksheet) =>
        [.. Items(worksheet, "lines").GroupBy(PlainKey, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key)];

    private static void InputDiff(JsonNode? before, JsonNode? after, string path, JsonArray changes)
    {
        switch (before, after)
        {
            case (JsonObject a, JsonObject b):
                foreach (var name in a.Select(p => p.Key).Union(b.Select(p => p.Key)).Order(StringComparer.Ordinal))
                {
                    InputDiff(a[name], b[name], $"{path}.{name}", changes);
                }

                break;
            case (JsonArray a, JsonArray b):
                for (var i = 0; i < Math.Max(a.Count, b.Count); i++)
                {
                    InputDiff(i < a.Count ? a[i] : null, i < b.Count ? b[i] : null, $"{path}[{i}]", changes);
                }

                break;
            default:
                if (!JsonNode.DeepEquals(before, after))
                {
                    changes.Add(new JsonObject { ["path"] = path, ["before"] = before?.DeepClone(), ["after"] = after?.DeepClone() });
                }

                break;
        }
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------------------

    /// <summary>What a step did to the running premium (after minus before); a step that did not apply did nothing.</summary>
    private static decimal StepEffect(JsonNode? step) =>
        (step?["applied"]?.GetValue<bool>() ?? false) ? Amount(step, "after") - Amount(step, "before") : 0m;

    /// <summary>The plain-language text of the step in the asked language (falls back to English, then to the step id).</summary>
    private static string Label(JsonNode? step, string language) =>
        step?["explanation"]?[language]?.GetValue<string>() ?? step?["explanation"]?["en"]?.GetValue<string>() ?? Text(step, "step");

    private static JsonArray Items(JsonNode? node, string name) => node?[name] as JsonArray ?? [];

    private static string Text(JsonNode? node, string name)
    {
        var value = node?[name];
        return value is null ? string.Empty : value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value.ToJsonString();
    }

    private static decimal Amount(JsonNode? node, string name)
    {
        var text = Text(node, name);
        return text.Length == 0 || text == "-" ? 0m
            : decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new DomainException(DomainError.Of(ModuleCode.RAT, "DOMAIN", $"'{text}' is not an amount."));
    }

    private static string Format(decimal value) => RatingEngine.Format(value);

    /// <summary>A step's accumulated effect across coverages.</summary>
    private sealed class Effect(string step, string kind, string label)
    {
        private readonly Dictionary<string, decimal> _byCoverage = new(StringComparer.Ordinal);
        private string? _valueBefore;
        private string? _valueAfter;

        public decimal Total => _byCoverage.Values.Sum();

        public bool HasChange => _byCoverage.Values.Any(v => v != 0m);

        public void Add(string coverage, decimal amount) => _byCoverage[coverage] = _byCoverage.GetValueOrDefault(coverage) + amount;

        public void AddChange(string coverage, decimal amount, string? valueBefore, string? valueAfter)
        {
            Add(coverage, amount);
            if (amount != 0m)
            {
                _valueBefore ??= valueBefore;
                _valueAfter ??= valueAfter;
            }
        }

        public JsonObject ToJson(bool delta)
        {
            var field = delta ? "change" : "amount";
            var result = new JsonObject
            {
                ["step"] = step,
                ["kind"] = kind,
                ["label"] = label,
                [field] = Format(Total),
                ["coverages"] = new JsonArray(_byCoverage.Where(c => c.Value != 0m).OrderBy(c => c.Key, StringComparer.Ordinal)
                    .Select(c => (JsonNode)new JsonObject { ["coverageCode"] = c.Key, [field] = Format(c.Value) }).ToArray()),
            };
            if (delta)
            {
                result["valueBefore"] = _valueBefore;
                result["valueAfter"] = _valueAfter;
            }

            return result;
        }
    }
}
