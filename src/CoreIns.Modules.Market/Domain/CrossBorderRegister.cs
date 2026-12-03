using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.SharedKernel;

namespace CoreIns.Modules.Market.Domain;

/// <summary>Business basis of a risk placed in a State (REQ-MKT-221).</summary>
internal enum BusinessBasis
{
    Domestic,
    Fos,
    Foe,
}

/// <summary>
/// One cross-border authorisation on record (REQ-MKT-218, CrossBorderAuthorisation): the home State of the entity has notified the host State
/// that it will write the listed classes there under <see cref="Basis"/> (FOS or FOE) from <see cref="EffectiveFrom"/> to <see cref="EffectiveTo"/>.
/// </summary>
/// <param name="Ref">Register reference.</param>
/// <param name="EntityCountry">Home State of the legal entity.</param>
/// <param name="HostState">Host State.</param>
/// <param name="Basis">FOS or FOE; never Domestic.</param>
/// <param name="Classes">Classes covered; empty means every class.</param>
/// <param name="EffectiveFrom">First day in force.</param>
/// <param name="EffectiveTo">Last day in force, or null while open.</param>
/// <param name="LegalStatus">Status of the record; only Settled is relied on in Production.</param>
internal sealed record CrossBorderAuthorisation(
    string Ref, string EntityCountry, string HostState, BusinessBasis Basis, IReadOnlyList<string> Classes, BusinessDate EffectiveFrom, BusinessDate? EffectiveTo, LegalStatus LegalStatus)
{
    /// <summary>Whether this record covers the host State, class and date.</summary>
    public bool Covers(string entityCountry, string hostState, string? businessClass, BusinessDate on) =>
        string.Equals(EntityCountry, entityCountry, StringComparison.Ordinal)
        && string.Equals(HostState, hostState, StringComparison.Ordinal)
        && on >= EffectiveFrom && (EffectiveTo is not { } to || on <= to)
        && (Classes.Count == 0 || (businessClass is not null && Classes.Contains(businessClass, StringComparer.OrdinalIgnoreCase)));
}

/// <summary>
/// The register of cross-border authorisations the check reads. No State has any entry by default: with no notification on record the answer is
/// "not authorised" and fails closed. The register screen and the <c>CrossBorderAuthorisationChanged</c> event (SCR-MKT-11, Should P4) will fill it.
/// TODO(hardening): persist the register (table, maker-checker, event) instead of in-memory code data.
/// </summary>
internal sealed class CrossBorderRegister(IReadOnlyList<CrossBorderAuthorisation>? entries = null)
{
    /// <summary>The records.</summary>
    public IReadOnlyList<CrossBorderAuthorisation> Entries { get; } = entries ?? [];
}
