using System.Text.Json;
using CoreIns.Modules.Market.Contracts;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.Extensions.Configuration;

namespace CoreIns.Modules.Market.Services;

/// <summary>
/// <c>mkt.Capability.get</c> (REQ-MKT-004, BO-MKT-05): the state of a capability switch, read from the pack data of the current
/// configuration state (a <c>cap.*</c> Flag row at the country node). <c>scope</c> is the jurisdiction (default: the stamp's
/// <c>Stamp:Country</c>); <c>validAt</c> defaults to today. A switch with no row for the jurisdiction is OFF. An undeclared switch is refused.
/// The answer names the configuration hash and the pack version it came from, so a pack version bump is visible.
/// TODO(hardening): honour <c>knownAt</c>-style replay (pinned hash) and an entity-level override layer.
/// </summary>
internal sealed class MarketCapabilityService(IConfigurationStates states, IClock clock, IConfiguration configuration) : IMarketCapabilityService
{
    public async Task<CapabilityGetResponse> GetAsync(ValidAt? validAt = null, string? @switch = null, string? scope = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(@switch))
        {
            throw new DomainException(DomainError.Of(ModuleCode.MKT, "CFG-VALIDATION", "A capability switch key is required."));
        }

        CapabilityCatalogue.Validate([@switch]);
        var jurisdiction = (string.IsNullOrWhiteSpace(scope) ? configuration["Stamp:Country"] ?? "GR" : scope).ToUpperInvariant();
        var date = validAt is { Date: { } day } ? day
            : validAt is { Instant: { } at } ? at.ToBusinessDate(TimeZoneInfo.Utc)
            : clock.Now.ToBusinessDate(TimeZoneInfo.Utc);

        var catalogue = await states.CurrentAsync(cancellationToken).ConfigureAwait(false);
        var entry = catalogue.Find(@switch, jurisdiction, date);
        var enabled = entry is not null && bool.TryParse(entry.Value, out var on) && on;
        var state = JsonSerializer.SerializeToElement(new { @switch, enabled, reversible = true });
        var source = entry is null
            ? JsonSerializer.SerializeToElement(new { kind = "DEFAULT_OFF", jurisdiction, configurationHash = catalogue.Hash.ToString() })
            : JsonSerializer.SerializeToElement(new
            {
                kind = "PACK_DATA", jurisdiction, pack = entry.PackId, packVersion = entry.PackVersion, node = entry.Node,
                legalStatus = entry.LegalStatus.ToString(), configurationHash = catalogue.Hash.ToString(),
            });
        return new CapabilityGetResponse { State = state, Source = source };
    }
}
