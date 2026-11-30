using System.Reflection;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Contracts.Spi;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Market.Domain;

/// <summary>One SPI kind MKT governs: its binding axis (spi.md) and the C# interface country packs implement.</summary>
internal sealed record SpiKindInfo(SpiKind Kind, string Axis, Type Interface);

/// <summary>One implementation of an SPI the deployed country-pack set provides.</summary>
internal sealed record SpiImplementation(string Handle, string Version);

/// <summary>
/// The SPI kinds the catalogue, bind and suspend operations cover (BO-MKT-09). The "pack set" of a kind is whatever the host registered for its
/// interface (the Host binds the deployed packs; MKT never references a pack), so a bind can only name a type the host already provides.
/// </summary>
internal static class SpiKinds
{
    public static IReadOnlyList<SpiKindInfo> All { get; } =
    [
        new(SpiKind.IdValidator, "SCHEME", typeof(IIdValidator)),
        new(SpiKind.TaxCalculator, "RISK_LOCATION", typeof(ITaxCalculator)),
        new(SpiKind.FiscalDocumentChannel, "LEGAL_ENTITY_HOME", typeof(IFiscalDocumentChannel)),
        new(SpiKind.FriendlySettlementClearing, "RISK_LOCATION", typeof(IFriendlySettlementClearing)),
    ];

    public static SpiKindInfo Of(SpiKind kind) => All.Single(k => k.Kind == kind);

    /// <summary>The stored (and wire) code of a kind.</summary>
    public static string Code(SpiKind kind) => kind.ToString();

    public static SpiKind? Parse(string code) => Enum.TryParse<SpiKind>(code, out var kind) ? kind : null;

    /// <summary>The distinct implementations registered for the SPI, in registration order (the last one is what plain DI resolution returns).</summary>
    public static IReadOnlyList<SpiImplementation> Implementations(IServiceProvider services, SpiKind kind)
    {
        var info = Of(kind);
        var list = new List<SpiImplementation>();
        foreach (var instance in services.GetServices(info.Interface))
        {
            if (instance is null)
            {
                continue;
            }

            var type = instance.GetType();
            var handle = type.FullName ?? type.Name;
            if (list.All(i => i.Handle != handle))
            {
                list.Add(new SpiImplementation(handle, VersionOf(type)));
            }
        }

        return list;
    }

    private static string VersionOf(Type type)
    {
        var assembly = type.Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = informational ?? assembly.GetName().Version?.ToString() ?? "0.0.0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? version[..plus] : version;
    }
}
