using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Market.Services;

/// <summary>
/// The capability switches the code looks up (REQ-MKT-004). A switch is code-declared: its default is OFF, and the per-jurisdiction state
/// is versioned pack data (BO-MKT-05: a <c>cap.*</c> Flag row in the country pack, GR 0.4.0 / CY 0.3.0). Load validation
/// (<see cref="Validate"/>) refuses a key the code never looks up (PITFALLS 37), so pack data cannot carry a dead switch.
/// SL4-MKT-FS ships one switch, <c>cap.clm.friendly_settlement</c> (REVERSIBLE, off by default, on for GR). The switch is resolved the
/// same in every environment: in Production the key may resolve on, but the SPI is unbound (country-pack binding), so Friendly
/// Settlement still fails closed (D-SL4-03).
/// </summary>
internal static class CapabilityCatalogue
{
    /// <summary>The key of Friendly Settlement.</summary>
    public const string FriendlySettlement = IFriendlySettlementClearing.CapabilityKey;

    /// <summary>Keys the code looks up.</summary>
    public static IReadOnlySet<string> Declared { get; } = new HashSet<string>([FriendlySettlement], StringComparer.Ordinal);

    /// <summary>Throws when a key is not a switch the code looks up.</summary>
    public static void Validate(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys)
        {
            if (!Declared.Contains(key))
            {
                throw new DomainException(DomainError.Of(ModuleCode.MKT, "CFG-UNKNOWN-KEY", $"'{key}' is not a capability switch the code looks up (PITFALLS 37)."));
            }
        }
    }
}
