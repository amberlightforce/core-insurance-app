using System.Text.RegularExpressions;
using CoreIns.Modules.Market.Contracts.Spi;

namespace CoreIns.Modules.Market.Domain;

/// <summary>One Solvency II Art. 13(13) rule as MKT serves it (BO-MKT-10, REQ-MKT-216, BR-MKT-021).</summary>
internal sealed record RiskLocationRuleDef(string Code, string Name, string Source, LegalStatus LegalStatus);

/// <summary>
/// Postcode data of a State: the format, the length of the coarse postcode area and the NUTS-2 subdivision by postcode prefix. The
/// subdivision data is pack-like data, kept here as code data until it moves into versioned country-pack data.
/// </summary>
internal sealed record PostcodeScheme(string Country, Regex Format, int AreaLength, int NutsPrefixLength, IReadOnlyDictionary<string, string> Nuts, LegalStatus NutsStatus, string Source);

/// <summary>
/// The risk-location rules and postcode schemes (BO-MKT-10). The four rules are the EU-wide Art. 13(13) determination (one core rule, no country
/// variation, spi.md RiskLocationResolver); every value is served as <see cref="LegalStatus.Unverified"/> until a legal reviewer settles it, so
/// callers fail closed in Production (PITFALLS 36). A State with no postcode scheme still resolves its country; it only has no subdivision.
/// TODO(hardening): move the schemes into versioned country-pack data (pack version bump, configuration hash) and read them through the resolver;
/// the dispatched-vehicle 30-day election (REQ-MKT-217, Should P4) is not modelled.
/// </summary>
internal static class RiskLocationRules
{
    private const string Art1313 = "Directive 2009/138/EC Art. 13(13) (PRD-17 REQ-MKT-216, BR-MKT-021)";

    /// <summary>State where the property is.</summary>
    public static RiskLocationRuleDef Buildings { get; } = new("SII-13-13-BUILDINGS", "Buildings: State where the property is", Art1313 + " (a)", LegalStatus.Unverified);

    /// <summary>State of registration.</summary>
    public static RiskLocationRuleDef Vehicles { get; } = new("SII-13-13-VEHICLES", "Vehicles: State of registration", Art1313 + " (b)", LegalStatus.Unverified);

    /// <summary>State where the policy was taken out, for travel of four months or less.</summary>
    public static RiskLocationRuleDef Travel { get; } = new("SII-13-13-TRAVEL", "Travel of four months or less: State where the policy was taken out", Art1313 + " (c)", LegalStatus.Unverified);

    /// <summary>Policyholder residence, or the establishment of a legal person.</summary>
    public static RiskLocationRuleDef Residence { get; } = new("SII-13-13-RESIDENCE", "Otherwise: policyholder residence, or the establishment for a legal person", Art1313 + " (d)", LegalStatus.Unverified);

    /// <summary>Travel threshold in months (<c>xb.risk_location.travel_threshold</c> P4M, REQ-MKT-216).</summary>
    public const int TravelThresholdMonths = 4;

    private static readonly IReadOnlyDictionary<string, string> GreekNuts = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Illustrative: Attica, the Thessaloniki area and Heraklion only. Everything else resolves to the country with no subdivision.
        ["10"] = "EL30", ["11"] = "EL30", ["12"] = "EL30", ["13"] = "EL30", ["14"] = "EL30", ["15"] = "EL30", ["16"] = "EL30", ["17"] = "EL30", ["18"] = "EL30", ["19"] = "EL30",
        ["54"] = "EL52", ["55"] = "EL52", ["56"] = "EL52", ["57"] = "EL52",
        ["70"] = "EL43", ["71"] = "EL43",
    };

    private static readonly PostcodeScheme[] Schemes =
    [
        new("GR", new Regex(@"^\d{5}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking), 3, 2, GreekNuts, LegalStatus.Unverified,
            "Hellenic Post five-digit scheme; NUTS-2 by two-digit prefix is an ILLUSTRATIVE partial table, not verified against Eurostat's postcode-to-NUTS correspondence"),
        new("CY", new Regex(@"^\d{4}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking), 2, 0,
            new Dictionary<string, string>(StringComparer.Ordinal) { [string.Empty] = "CY00" }, LegalStatus.Unverified,
            "Cyprus four-digit scheme; the whole State is one NUTS-2 region (CY00); area length is illustrative"),
    ];

    /// <summary>The scheme of a State, or null when the State has none.</summary>
    public static PostcodeScheme? Scheme(string country) => Schemes.FirstOrDefault(s => string.Equals(s.Country, country, StringComparison.Ordinal));

    /// <summary>The postcode without spaces, upper-cased.</summary>
    public static string NormalisePostcode(string postcode) => new([.. postcode.Where(c => !char.IsWhiteSpace(c)).Select(char.ToUpperInvariant)]);

    /// <summary>The NUTS code for a normalised postcode, or null when the scheme does not know it.</summary>
    public static string? Nuts(PostcodeScheme scheme, string postcode)
    {
        var prefix = scheme.NutsPrefixLength == 0 ? string.Empty : postcode[..Math.Min(scheme.NutsPrefixLength, postcode.Length)];
        return scheme.Nuts.TryGetValue(prefix, out var nuts) ? nuts : null;
    }
}
