using CoreIns.Modules.Product.Contracts.Api;

namespace CoreIns.Modules.Product.Domain;

/// <summary>One source item that has no counterpart in the target version (it is not in the converted selections).</summary>
internal sealed record UnmappedItem(string Kind, string Path, string Code, string Reason);

/// <summary>A reason the converted term needs a person: a required field with no value or default, or a finding of the target's draft validation.</summary>
internal sealed record ConversionReferral(string Code, string Path, string Message);

/// <summary>Outcome of <see cref="RenewalConversion.Convert"/>.</summary>
internal sealed record ConversionResult(
    PolicyDraft Converted, IReadOnlyList<UnmappedItem> Unmapped, IReadOnlyList<ConversionReferral> Referrals, IReadOnlyList<string> Defaulted);

/// <summary>
/// Renewal version conversion (BO-PFC-07, REQ-PFC-008): pure conversion of a term's risk and coverage selection from one
/// product version to the next by the target version's <c>references.renewalConversion</c> rules. Items are matched by code
/// (like <c>ProductDiff</c>): what exists under the same code carries over, renames and the coverage map cover the rest, and
/// anything with no counterpart is reported as unmapped instead of being dropped silently.
/// </summary>
internal static class RenewalConversion
{
    public static ConversionResult Convert(ProductArtefact target, RenewalConversionRules rules, PolicyDraft source)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(source);
        var unmapped = new List<UnmappedItem>();
        var referrals = new List<ConversionReferral>();
        var defaulted = new List<string>();
        var carry = rules.CarryFields is { } list ? new HashSet<string>(list, StringComparer.Ordinal) : null;
        var renames = rules.FieldRenames ?? new Dictionary<string, string>();
        var defaults = rules.FieldDefaults ?? new Dictionary<string, string>();
        var coverageMap = rules.CoverageMap ?? new Dictionary<string, string>();
        var defs = target.Elements.ToDictionary(e => e.Code, StringComparer.Ordinal);

        // Elements: a source instance survives when its element exists in the target and its parent survived.
        var kept = new HashSet<string>(StringComparer.Ordinal);
        var elements = new List<PolicyDraftElement>();
        var sourceElements = source.Elements ?? [];
        for (var i = 0; i < sourceElements.Count; i++)
        {
            var inst = sourceElements[i];
            var path = $"elements[{i}]";
            if (!defs.TryGetValue(inst.Element, out var def))
            {
                unmapped.Add(new("ELEMENT", path, inst.Element, "The element is not part of the target version."));
                continue;
            }

            if (!string.IsNullOrEmpty(inst.Parent) && !kept.Contains(inst.Parent))
            {
                unmapped.Add(new("ELEMENT", path, inst.Element, "The parent instance was not converted."));
                continue;
            }

            if (!string.IsNullOrEmpty(inst.Id))
            {
                kept.Add(inst.Id);
            }

            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            var fieldDefs = def.Fields.ToDictionary(f => f.Code, StringComparer.Ordinal);
            foreach (var (name, value) in inst.Fields)
            {
                var key = inst.Element + "." + name;
                var targetName = renames.TryGetValue(key, out var renamed) ? renamed : name;
                if (!fieldDefs.TryGetValue(targetName, out var fieldDef))
                {
                    unmapped.Add(new("FIELD", $"{path}.fields.{name}", key, "The field is not part of the target version."));
                }
                else if (carry is not null && !carry.Contains(key))
                {
                    unmapped.Add(new("FIELD", $"{path}.fields.{name}", key, "The conversion rules do not carry this field."));
                }
                else if (fieldDef.Choices is { Count: > 0 } choices && !choices.Contains(value, StringComparer.Ordinal))
                {
                    unmapped.Add(new("FIELD-VALUE", $"{path}.fields.{name}", key, $"'{value}' is not a choice of the target version."));
                }
                else
                {
                    fields[targetName] = value;
                }
            }

            foreach (var fieldDef in def.Fields.Where(f => !fields.ContainsKey(f.Code)))
            {
                var key = inst.Element + "." + fieldDef.Code;
                if (defaults.TryGetValue(key, out var value))
                {
                    fields[fieldDef.Code] = value;
                    defaulted.Add(key);
                }
                else if (fieldDef.Required)
                {
                    referrals.Add(new("MISSING-REQUIRED-FIELD", $"{path}.fields.{fieldDef.Code}", $"'{key}' is required by the target version and has no value or default."));
                }
            }

            elements.Add(inst with { Fields = fields });
        }

        // Coverages: one-to-one by code or by the coverage map; terms by code, options must still exist.
        var coverages = new List<PolicyDraftCoverage>();
        var sourceCoverages = source.Coverages ?? [];
        for (var i = 0; i < sourceCoverages.Count; i++)
        {
            var cov = sourceCoverages[i];
            var path = $"coverages[{i}]";
            var targetCode = coverageMap.TryGetValue(cov.Coverage, out var mapped) ? mapped : cov.Coverage;
            var covDef = target.Coverages.FirstOrDefault(c => c.Code == targetCode);
            if (covDef is null)
            {
                unmapped.Add(new("COVERAGE", path, cov.Coverage, "The coverage is not part of the target version."));
                continue;
            }

            if (!string.IsNullOrEmpty(cov.Element) && !kept.Contains(cov.Element))
            {
                unmapped.Add(new("COVERAGE", path, cov.Coverage, "The covered element was not converted."));
                continue;
            }

            var terms = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (code, value) in cov.Terms)
            {
                var term = covDef.Terms.FirstOrDefault(t => t.Code == code);
                if (term is null)
                {
                    unmapped.Add(new("TERM", $"{path}.terms.{code}", cov.Coverage + "." + code, "The term is not part of the target coverage."));
                }
                else if (term.Options is { Count: > 0 } options && !options.Any(o => o.Code == value))
                {
                    unmapped.Add(new("TERM-VALUE", $"{path}.terms.{code}", cov.Coverage + "." + code, $"Option '{value}' no longer exists in the target version."));
                }
                else
                {
                    terms[code] = value;
                }
            }

            coverages.Add(cov with { Coverage = targetCode, Terms = terms });
        }

        // Answers: carried to the same question set; new questions take the rule's default.
        var questionSet = source.QuestionSet;
        var answers = new Dictionary<string, string>(StringComparer.Ordinal);
        var set = string.IsNullOrEmpty(questionSet) ? null : target.QuestionSets.FirstOrDefault(s => s.Code == questionSet);
        if (!string.IsNullOrEmpty(questionSet) && set is null)
        {
            unmapped.Add(new("QUESTION-SET", "questionSet", questionSet, "The question set is not part of the target version."));
            questionSet = null;
        }
        else
        {
            foreach (var (code, value) in source.Answers ?? new Dictionary<string, string>())
            {
                if (set?.Questions.Any(q => q.Code == code) == true)
                {
                    answers[code] = value;
                }
                else
                {
                    unmapped.Add(new("ANSWER", "answers." + code, code, "The question is not part of the target question set."));
                }
            }

            foreach (var (code, value) in rules.AnswerDefaults ?? new Dictionary<string, string>())
            {
                if (set?.Questions.Any(q => q.Code == code) == true && !answers.ContainsKey(code))
                {
                    answers[code] = value;
                    defaulted.Add("answers." + code);
                }
            }
        }

        var converted = new PolicyDraft { Elements = elements, Coverages = coverages, QuestionSet = questionSet, Answers = answers.Count > 0 ? answers : null };
        foreach (var issue in PolicyDraftValidator.Validate(target, converted, null).Where(i => i.Severity == PolicyDraftIssue.SeverityValue.Error))
        {
            if (!referrals.Any(r => r.Path == issue.Path))
            {
                referrals.Add(new(issue.Rule, issue.Path, issue.Message.En));
            }
        }

        return new ConversionResult(converted, unmapped, referrals, defaulted);
    }
}
