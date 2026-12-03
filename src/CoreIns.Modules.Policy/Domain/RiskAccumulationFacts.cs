using System.Text.Json;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.SharedKernel;

namespace CoreIns.Modules.Policy.Domain;

/// <summary>
/// The accumulation facts DAT reads from PolicyIssued / PolicyChanged (BO-DAT-08), taken from the bound risk tree: the coarse postcode
/// area (first three digits of the Greek five-digit garaging postcode) and the total sum insured (the vehicles' declared values).
/// A fact the tree does not carry is left out (null), never defaulted.
/// <para>TODO(hardening): with vehicles in several postcode areas only the first (by locator) is reported; split accumulation per element.</para>
/// </summary>
internal static class RiskAccumulationFacts
{
    /// <summary>Length of the area: the first three digits of a Greek postcode.</summary>
    private const int AreaLength = 3;

    /// <summary>The area and sum insured of <paramref name="tree"/>; the sum is in <paramref name="currency"/> unless a value names its own.</summary>
    public static (string? Area, Money? SumInsured) From(RiskTree tree, Currency currency)
    {
        string? area = null;
        decimal total = 0m;
        var any = false;
        foreach (var vehicle in tree.Vehicles.OrderBy(v => v.Locator ?? string.Empty, StringComparer.Ordinal))
        {
            if (area is null && vehicle.Fields is { ValueKind: JsonValueKind.Object } fields
                && fields.TryGetProperty("garagingPostcode", out var pc) && pc.ValueKind == JsonValueKind.String)
            {
                area = Area(pc.GetString());
            }

            if (vehicle.Value is { } value && value.Currency == currency && value.Amount > 0m)
            {
                total += value.Amount;
                any = true;
            }
        }

        return (area, any ? new Money(total, currency) : null);
    }

    /// <summary>The first three digits of a five-digit postcode (spaces ignored); null for anything else.</summary>
    internal static string? Area(string? postcode)
    {
        var digits = (postcode ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal);
        return digits.Length == 5 && digits.All(char.IsAsciiDigit) ? digits[..AreaLength] : null;
    }
}
