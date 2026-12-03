using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CoreIns.Modules.Market.Domain;

/// <summary>
/// The UI message bundles (BO-MKT-07, REQ-MKT-005): the web i18n JSON files embedded at build time, merged per language and namespace exactly as
/// <c>web/src/i18n/index.ts</c> does (<c>src/i18n/locales/&lt;lng&gt;/&lt;ns&gt;.json</c> is namespace ns; <c>src/&lt;area&gt;/i18n/&lt;lng&gt;/*.json</c> and
/// <c>src/modules/&lt;m&gt;/i18n/&lt;lng&gt;/*.json</c> merge into the area or module; design-system is ds, app-shell is shell). Nested objects are
/// flattened to dotted keys. No translation service is called: the data is what the web ships.
/// </summary>
internal sealed partial class UiBundles
{
    public const string Prefix = "uimessages/";
    public static readonly string[] Languages = ["el", "en"];

    private static readonly Dictionary<string, string> Aliases = new() { ["design-system"] = "ds", ["app-shell"] = "shell" };

    // language -> namespace -> key -> text
    private readonly Dictionary<string, Dictionary<string, SortedDictionary<string, string>>> _data;
    private readonly Dictionary<string, string> _versions;

    public UiBundles(IEnumerable<(string Path, string Json)> files)
    {
        _data = Languages.ToDictionary(l => l, _ => new Dictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var (path, json) in files)
        {
            var (language, ns) = Classify(path);
            if (language is null || ns is null || !_data.TryGetValue(language, out var namespaces))
            {
                continue;
            }

            if (!namespaces.TryGetValue(ns, out var keys))
            {
                namespaces[ns] = keys = new SortedDictionary<string, string>(StringComparer.Ordinal);
            }

            using var doc = JsonDocument.Parse(json);
            Flatten(doc.RootElement, string.Empty, keys);
        }

        _versions = Languages.ToDictionary(l => l, l => Digest(_data[l]), StringComparer.Ordinal);
    }

    /// <summary>The bundles embedded in this assembly (empty when the web sources were not present at build time).</summary>
    public static UiBundles FromAssembly()
    {
        var assembly = typeof(UiBundles).Assembly;
        var files = assembly.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(n =>
        {
            using var stream = assembly.GetManifestResourceStream(n)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return (n[Prefix.Length..], reader.ReadToEnd());
        });
        return new UiBundles(files.ToList());
    }

    [GeneratedRegex(@"^i18n/locales/(?<l>[^/]+)/(?<n>[^/]+)\.json$")]
    private static partial Regex AppFile();

    [GeneratedRegex(@"^(?:modules/)?(?<a>[^/]+)/i18n/(?<l>[^/]+)/[^/]+\.json$")]
    private static partial Regex AreaFile();

    private static (string? Language, string? Namespace) Classify(string path)
    {
        if (AppFile().Match(path) is { Success: true } app)
        {
            return (app.Groups["l"].Value, app.Groups["n"].Value);
        }

        if (AreaFile().Match(path) is { Success: true } area)
        {
            var name = area.Groups["a"].Value;
            return (area.Groups["l"].Value, Aliases.GetValueOrDefault(name, name));
        }

        return (null, null);
    }

    private static void Flatten(JsonElement element, string prefix, SortedDictionary<string, string> into)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Flatten(property.Value, prefix.Length == 0 ? property.Name : prefix + "." + property.Name, into);
                }

                break;
            case JsonValueKind.String:
                into[prefix] = element.GetString() ?? string.Empty;
                break;
            case JsonValueKind.Array:
                var i = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Flatten(item, prefix + "." + i++, into);
                }

                break;
            default:
                into[prefix] = element.ToString();
                break;
        }
    }

    private static string Digest(Dictionary<string, SortedDictionary<string, string>> namespaces)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (ns, keys) in namespaces.OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            foreach (var (key, text) in keys)
            {
                hash.AppendData(Encoding.UTF8.GetBytes($"{ns}\n{key}\n{text}\n"));
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset())[..32];
    }

    public bool Has(string language) => _data.ContainsKey(language) && _data[language].Count > 0;

    public IReadOnlyList<string> AvailableLanguages => [.. Languages.Where(Has)];

    public string Version(string language) => _versions[language];

    public IEnumerable<string> Namespaces => _data.Values.SelectMany(d => d.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> Keys(string language, string ns) =>
        _data[language].TryGetValue(ns, out var keys) ? keys : new Dictionary<string, string>();
}
