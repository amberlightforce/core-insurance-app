using CoreIns.SharedKernel.Results;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreIns.Modules.Market.Contracts;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Contracts.Localisation;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Modules.Market.Domain;
using CoreIns.Modules.Market.Persistence;
using CoreIns.Modules.Market.Queries;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Market.Services;

/// <summary>
/// Localisation (BO-MKT-07, REQ-MKT-005): <c>mkt.L10n.bundle</c> and <c>format</c> (the in-process <see cref="IMarketL10nService"/>), <c>searchKeys</c>,
/// <c>caseMap</c>, <c>mkt.L10nUiLanguage.resolve</c> and <c>mkt.Translation.gate</c>. Language rules (case, accents, search keys) come only from the bound
/// <see cref="ILanguageRuleSet"/> and the name transliterator, so core code states no language rules; a language without a rule set is refused. Messages
/// are the web i18n JSON (<see cref="UiBundles"/>) plus the approved terminology renderings. No external translation service is called.
/// </summary>
internal sealed class MarketL10nService(
    MarketDbContext db, UiBundles bundles, IEnumerable<ILanguageRuleSet> ruleSets, IEnumerable<INameTransliterator> transliterators,
    LegalEntityRegistry entities, RequestContext context) : IMarketL10nService
{
    public const string TerminologyNamespace = "terminology";
    private const string DefaultLanguage = "el";

    private static DomainException Invalid(string message) => new(DomainError.Of(ModuleCode.MKT, "L10N-VALIDATION", message));

    private static DomainException Unsupported(string language) =>
        new(DomainError.Of(ModuleCode.MKT, "L10N-UNSUPPORTED-LANGUAGE", $"No bundle or language rules are held for '{language}'."));

    /// <summary>The primary language subtag, lower-cased (el-GR gives el).</summary>
    internal static string Primary(string? tag)
    {
        var text = tag?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 35)
        {
            return string.Empty;
        }

        var cut = text.IndexOfAny(['-', '_']);
        return (cut < 0 ? text : text[..cut]).ToLowerInvariant();
    }

    private string RequireBundleLanguage(string? language)
    {
        var primary = Primary(string.IsNullOrWhiteSpace(language) ? DefaultLanguage : language);
        return bundles.Has(primary) ? primary : throw Unsupported(primary.Length == 0 ? "(none)" : primary);
    }

    private ILanguageRuleSet Rules(string? language)
    {
        var primary = Primary(language);
        if (primary.Length == 0)
        {
            throw Invalid("language is required.");
        }

        return ruleSets.FirstOrDefault(r => string.Equals(Primary(r.Language), primary, StringComparison.Ordinal)) ?? throw Unsupported(primary);
    }

    // ---- bundle ------------------------------------------------------------------------------------------------------------------------

    private async Task<Dictionary<string, string>> ApprovedTerminologyAsync(string language, CancellationToken ct)
    {
        var rows = await db.TerminologyEntries.AsNoTracking().Where(e => e.Status == "APPROVED").OrderBy(e => e.TermKey).ToListAsync(ct).ConfigureAwait(false);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var renderings = JsonSerializer.Deserialize<Dictionary<string, string>>(row.RenderingsJson) ?? [];
            if (renderings.TryGetValue(language, out var text) && !string.IsNullOrWhiteSpace(text))
            {
                result[row.Term] = text;
            }
        }

        return result;
    }

    private static string Combine(string baseVersion, Dictionary<string, string> terminology)
    {
        if (terminology.Count == 0)
        {
            return baseVersion;
        }

        var text = baseVersion + "\n" + string.Join('\n', terminology.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}\t{t.Value}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }

    public async Task<L10nBundleResponse> BundleAsync(string? language = null, string? version = null, string? @namespace = null, CancellationToken cancellationToken = default)
    {
        var lang = RequireBundleLanguage(language);
        var terminology = await ApprovedTerminologyAsync(lang, cancellationToken).ConfigureAwait(false);
        var current = Combine(bundles.Version(lang), terminology);
        if (version is not null && string.Equals(version, current, StringComparison.Ordinal))
        {
            return new L10nBundleResponse { Language = lang, Version = current, NotModified = true };
        }

        var names = bundles.Namespaces.Append(TerminologyNamespace).Distinct(StringComparer.Ordinal).ToList();
        if (!string.IsNullOrWhiteSpace(@namespace))
        {
            names = [.. names.Where(n => string.Equals(n, @namespace, StringComparison.Ordinal))];
            if (names.Count == 0)
            {
                throw Invalid($"Unknown namespace '{@namespace}'.");
            }
        }

        var result = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (name == TerminologyNamespace)
            {
                if (terminology.Count > 0)
                {
                    result[name] = terminology;
                }
            }
            else
            {
                result[name] = bundles.Keys(lang, name);
            }
        }

        return new L10nBundleResponse { Language = lang, Version = current, NotModified = false, Namespaces = result };
    }

    // ---- format ------------------------------------------------------------------------------------------------------------------------

    private static string Group(string digits, char separator)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < digits.Length; i++)
        {
            if (i > 0 && (digits.Length - i) % 3 == 0)
            {
                sb.Append(separator);
            }

            sb.Append(digits[i]);
        }

        return sb.ToString();
    }

    private static string Number(decimal value, int minDecimals, bool gr)
    {
        var plain = Math.Abs(value).ToString("0.#############################", CultureInfo.InvariantCulture);
        var parts = plain.Split('.');
        var fraction = parts.Length > 1 ? parts[1] : string.Empty;
        fraction = fraction.PadRight(minDecimals, '0');
        var text = Group(parts[0], gr ? '.' : ',') + (fraction.Length > 0 ? (gr ? "," : ".") + fraction : string.Empty);
        return value < 0 ? "-" + text : text;
    }

    public Task<L10nFormatResponse> FormatAsync(L10nFormatKind kind, string @value, string? language = null, L10nFormatRegionFormat? regionFormat = null, string? currency = null, CancellationToken cancellationToken = default)
    {
        var lang = RequireBundleLanguage(language);
        var region = regionFormat ?? (lang == "el" ? L10nFormatRegionFormat.Gr : L10nFormatRegionFormat.Gb);
        var gr = region == L10nFormatRegionFormat.Gr;
        var raw = @value?.Trim() ?? string.Empty;
        string text;
        if (kind == L10nFormatKind.Date)
        {
            if (!DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                throw Invalid("value must be a date (yyyy-MM-dd).");
            }

            text = date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }
        else
        {
            if (!decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
            {
                throw Invalid("value must be a plain number (for example 1234.5).");
            }

            switch (kind)
            {
                case L10nFormatKind.Percent:
                    text = Number(number * 100m, 0, gr) + "%";
                    break;
                case L10nFormatKind.Money:
                    var code = currency?.Trim().ToUpperInvariant();
                    if (code is not { Length: 3 } || !code.All(char.IsAsciiLetterUpper))
                    {
                        throw Invalid("currency (ISO 4217) is required for MONEY.");
                    }

                    var amount = Number(number, 2, gr);
                    var symbol = code == "EUR" ? "€" : code;
                    text = gr ? $"{amount} {symbol}" : (code == "EUR" ? symbol + amount : $"{symbol} {amount}");
                    break;
                default:
                    text = Number(number, 0, gr);
                    break;
            }
        }

        return Task.FromResult(new L10nFormatResponse
        {
            FormattedString = text,
            RegionFormat = gr ? L10nFormatResponse.RegionFormatValue.Gr : L10nFormatResponse.RegionFormatValue.Gb,
        });
    }

    // ---- search keys and case map ------------------------------------------------------------------------------------------------------

    public async Task<L10nSearchKeysResponse> SearchKeysAsync(string? text, string? language, string? script, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 500)
        {
            throw Invalid("text is required (at most 500 characters).");
        }

        if (script is not null && script is not ("Grek" or "Latn"))
        {
            throw Invalid("script must be Grek or Latn.");
        }

        var rules = Rules(language);
        var keys = new SortedSet<string>(StringComparer.Ordinal) { rules.SearchKey(text) };
        foreach (var transliterator in transliterators)
        {
            try
            {
                foreach (var variant in await transliterator.SearchVariantsAsync(text, ct).ConfigureAwait(false))
                {
                    keys.Add(variant);
                }
            }
            catch (SpiException)
            {
                // The transliterator does not cover this script: the language key alone stands (the SPI fails closed per call).
            }
        }

        return new L10nSearchKeysResponse { NormalisedKeys = [.. keys.Where(k => k.Length > 0)], RuleVersion = rules.RuleVersion };
    }

    public Task<L10nCaseMapResponse> CaseMapAsync(string? text, string? language, string? mode)
    {
        if (text is null || text.Length > 500)
        {
            throw Invalid("text is required (at most 500 characters).");
        }

        var parsed = mode switch
        {
            "UPPER" => CaseMapMode.Upper,
            "LOWER" => CaseMapMode.Lower,
            "TITLE" => CaseMapMode.Title,
            _ => throw Invalid("mode must be UPPER, LOWER or TITLE."),
        };
        var rules = Rules(language);
        return Task.FromResult(new L10nCaseMapResponse { MappedText = rules.CaseMap(text, parsed), RuleVersion = rules.RuleVersion });
    }

    // ---- UI language -------------------------------------------------------------------------------------------------------------------

    public Task<L10nUiLanguageResolveResponse> ResolveUiLanguageAsync(L10nUiLanguageResolveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var entityText = request.LegalEntity ?? context.LegalEntity?.Value;
        if (entityText is null || !LegalEntityCode.TryParse(entityText, out var code))
        {
            throw Invalid("legalEntity must be a legal entity code.");
        }

        if (entities.Find(code) is null)
        {
            throw new DomainException(DomainError.Of(ModuleCode.MKT, "CFG-LEGAL-ENTITY-UNKNOWN", "The legal entity is not in the registry."));
        }

        var allowed = bundles.AvailableLanguages;
        if (allowed.Count == 0)
        {
            throw Unsupported("(any)");
        }

        string Pick(string? tag) => allowed.FirstOrDefault(a => a == Primary(tag)) ?? string.Empty;
        L10nUiLanguageResolveResponse Answer(string language, L10nUiLanguageResolveResponse.SourceValue source) =>
            new() { Language = language, Source = source, AllowedLanguages = allowed };

        if (Pick(request.ProfileLanguage) is { Length: > 0 } profile)
        {
            return Task.FromResult(Answer(profile, L10nUiLanguageResolveResponse.SourceValue.Profile));
        }

        if (Pick(request.DeviceChoice) is { Length: > 0 } device)
        {
            return Task.FromResult(Answer(device, L10nUiLanguageResolveResponse.SourceValue.Device));
        }

        foreach (var tag in request.BrowserLanguages ?? [])
        {
            if (Pick(tag) is { Length: > 0 } browser)
            {
                return Task.FromResult(Answer(browser, L10nUiLanguageResolveResponse.SourceValue.Browser));
            }
        }

        // Greek is the language of record of the product; an entity whose pack ships no Greek bundle gets the first language that exists.
        return Task.FromResult(Answer(allowed.Contains(DefaultLanguage) ? DefaultLanguage : allowed[0], L10nUiLanguageResolveResponse.SourceValue.EntityDefault));
    }

    // ---- translation gate --------------------------------------------------------------------------------------------------------------

    public Task<TranslationGateResponse> GateAsync(TranslationGateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var failures = new List<TranslationGateFailure>();
        var names = bundles.Namespaces.ToList();
        if (names.Count == 0)
        {
            failures.Add(new TranslationGateFailure { Namespace = "*", Reason = TranslationGateFailure.ReasonValue.UnknownNamespace });
        }

        if (!string.IsNullOrWhiteSpace(request.Module))
        {
            if (names.Contains(request.Module, StringComparer.Ordinal))
            {
                names = [request.Module];
            }
            else
            {
                failures.Add(new TranslationGateFailure { Namespace = request.Module, Reason = TranslationGateFailure.ReasonValue.UnknownNamespace });
                names = [];
            }
        }

        // Greek is the language of record: every key of one language must exist and be non-empty in the other.
        foreach (var ns in names)
        {
            foreach (var language in UiBundles.Languages)
            {
                var own = bundles.Keys(language, ns);
                foreach (var other in UiBundles.Languages.Where(l => l != language))
                {
                    var theirs = bundles.Keys(other, ns);
                    foreach (var key in theirs.Keys.Where(k => !own.ContainsKey(k)))
                    {
                        failures.Add(new TranslationGateFailure { Namespace = ns, Key = key, Language = language, Reason = TranslationGateFailure.ReasonValue.Missing });
                    }
                }

                // An empty text is a failure only when the other language has a text for the key (some messages are deliberately empty in both).
                foreach (var key in own.Where(k => string.IsNullOrWhiteSpace(k.Value) && UiBundles.Languages.Any(o => o != language && bundles.Keys(o, ns).TryGetValue(k.Key, out var t) && !string.IsNullOrWhiteSpace(t))).Select(k => k.Key))
                {
                    failures.Add(new TranslationGateFailure { Namespace = ns, Key = key, Language = language, Reason = TranslationGateFailure.ReasonValue.Empty });
                }
            }
        }

        var versions = bundles.AvailableLanguages.Select(l => new TranslationGateBundleVersion { Language = l, Version = bundles.Version(l) }).ToList();
        var evidenceText = $"{request.Module}|{request.Version}|{request.BuildId}|{string.Join(',', versions.Select(v => v.Version))}|{failures.Count}";
        var evidence = "l10n-gate:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(evidenceText)))[..32];
        return Task.FromResult(new TranslationGateResponse
        {
            Result = failures.Count == 0 ? TranslationGateResponse.ResultValue.Pass : TranslationGateResponse.ResultValue.Fail,
            Failures = failures.OrderBy(f => f.Namespace, StringComparer.Ordinal).ThenBy(f => f.Key, StringComparer.Ordinal).ThenBy(f => f.Language, StringComparer.Ordinal).ToList(),
            BundleVersions = versions,
            EvidenceRef = evidence,
        });
    }
}
