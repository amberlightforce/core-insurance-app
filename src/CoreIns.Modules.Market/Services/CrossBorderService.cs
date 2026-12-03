using CoreIns.Modules.Market.Contracts;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Modules.Market.Domain;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Market.Services;

/// <summary>
/// <c>mkt.CrossBorder.check</c> and <c>mkt.CrossBorder.basis</c> (BO-MKT-10, REQ-MKT-221/222): the business basis of a risk placed in a host
/// State (DOMESTIC when the host State is the entity's home State, FOE when an establishment authorisation covers it, otherwise FOS), whether a
/// registered authorisation covers the class on the date, and which State's premium tax applies. The register is empty by default, so a
/// cross-border risk answers "not authorised" and every cross-border answer carries <c>failClosed</c> (the tax basis awaits the D2 opinion).
/// </summary>
internal sealed class MarketCrossBorderService(CrossBorderRegister register, IClock clock) : IMarketCrossBorderService
{
    private const string TaxSource = "Directive 2009/138/EC Art. 157(1): premium tax of the State where the risk is situated; PRD-17 D2 tax opinion pending";

    private static DomainException Invalid(string message) => new(DomainError.Of(ModuleCode.MKT, "CFG-VALIDATION", message));

    /// <summary>The home State of an entity code such as <c>GR-TEST</c>, or a bare two-letter State.</summary>
    internal static string EntityCountry(string? entity)
    {
        var head = (entity ?? string.Empty).Trim().Split('-')[0];
        return head.Length == 2 ? MarketRiskLocationService.Country(head, "entity") : throw Invalid($"Unrecognised entity '{entity}'.");
    }

    /// <inheritdoc />
    public Task<CrossBorderCheckResponse> CheckAsync(CrossBorderCheckRequest request, ValidAt? validAt = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var d = Determine(request.Entity, request.HostState, request.Class, validAt);
        return Task.FromResult(new CrossBorderCheckResponse
        {
            Authorised = d.Authorised, Reason = d.Reason, DomesticFosFoe = d.Basis, EntityCountry = d.EntityCountry, HostState = d.HostState, Class = d.Class,
            ValidAt = d.On, Authorisation = d.Authorisation, TaxBasis = d.Tax, LegalStatus = d.LegalStatus, FailClosed = d.FailClosed,
            UsableInProduction = !d.FailClosed, Notes = d.Notes,
        });
    }

    /// <summary>The same determination for the GET form.</summary>
    public Task<CrossBorderBasisResponse> BasisAsync(string? entity, string? hostState, string? businessClass, ValidAt? validAt)
    {
        var d = Determine(entity, hostState, businessClass, validAt);
        return Task.FromResult(new CrossBorderBasisResponse
        {
            Authorised = d.Authorised, Reason = (CrossBorderBasisResponse.ReasonValue)(int)d.Reason, DomesticFosFoe = (CrossBorderBasisResponse.DomesticFosFoeValue)(int)d.Basis,
            EntityCountry = d.EntityCountry, HostState = d.HostState, Class = d.Class, ValidAt = d.On, Authorisation = d.Authorisation, TaxBasis = d.Tax,
            LegalStatus = d.LegalStatus, FailClosed = d.FailClosed, UsableInProduction = !d.FailClosed, Notes = d.Notes,
        });
    }

    private sealed record Determination(
        bool Authorised, CrossBorderCheckResponse.ReasonValue Reason, CrossBorderCheckResponse.DomesticFosFoeValue Basis, string EntityCountry, string HostState, string? Class,
        BusinessDate On, CrossBorderAuthorisationRef? Authorisation, CrossBorderTaxBasis Tax, string LegalStatus, bool FailClosed, List<string> Notes);

    private static bool Strong(LegalStatus status) => status is LegalStatus.Settled or LegalStatus.NotRegulatory;

    private Determination Determine(string? entity, string? hostState, string? businessClass, ValidAt? validAt)
    {
        var home = EntityCountry(entity);
        var host = MarketRiskLocationService.Country(hostState, "hostState");
        var cls = string.IsNullOrWhiteSpace(businessClass) ? null : businessClass.Trim().ToUpperInvariant();
        var on = validAt switch
        {
            { Date: { } date } => date,
            { Instant: { } instant } => instant.ToBusinessDate(BusinessTimeZone.Athens),
            _ => clock.Now.ToBusinessDate(BusinessTimeZone.Athens),
        };
        var notes = new List<string>();

        if (string.Equals(home, host, StringComparison.Ordinal))
        {
            return new Determination(true, CrossBorderCheckResponse.ReasonValue.NotCrossBorder, CrossBorderCheckResponse.DomesticFosFoeValue.Domestic, home, host, cls, on, null,
                new CrossBorderTaxBasis { Jurisdiction = home, Basis = CrossBorderTaxBasis.BasisValue.HomeState, LegalStatus = nameof(LegalStatus.NotRegulatory), Source = "Domestic business: the entity's own pack applies" },
                nameof(LegalStatus.NotRegulatory), false, notes);
        }

        // FOE (an establishment in the host State) outranks FOS when both are on record; with no record the only form open is FOS.
        var covering = register.Entries.Where(a => a.Covers(home, host, cls, on)).OrderByDescending(a => a.Basis == BusinessBasis.Foe).ThenBy(a => a.Ref, StringComparer.Ordinal).FirstOrDefault();
        var basis = covering?.Basis == BusinessBasis.Foe ? CrossBorderCheckResponse.DomesticFosFoeValue.Foe : CrossBorderCheckResponse.DomesticFosFoeValue.Fos;
        var tax = new CrossBorderTaxBasis { Jurisdiction = host, Basis = CrossBorderTaxBasis.BasisValue.StateOfRiskLocation, LegalStatus = nameof(LegalStatus.PendingOpinion), Source = TaxSource };
        CrossBorderAuthorisationRef? reference = covering is null ? null : new CrossBorderAuthorisationRef
        {
            Ref = covering.Ref, Basis = covering.Basis == BusinessBasis.Foe ? CrossBorderAuthorisationRef.BasisValue.Foe : CrossBorderAuthorisationRef.BasisValue.Fos,
            EffectiveFrom = covering.EffectiveFrom, EffectiveTo = covering.EffectiveTo, LegalStatus = covering.LegalStatus.ToString(),
        };
        if (covering is null)
        {
            notes.Add($"No cross-border authorisation of {home} for {host}{(cls is null ? string.Empty : " and class " + cls)} is on record on {on}; business is not authorised (fail closed).");
        }

        // The tax basis is pending the D2 opinion, so a cross-border answer is never usable in Production.
        var weakest = covering is not null && !Strong(covering.LegalStatus) ? covering.LegalStatus.ToString() : nameof(LegalStatus.PendingOpinion);
        return new Determination(covering is not null, covering is null ? CrossBorderCheckResponse.ReasonValue.NoAuthorisationOnRecord : CrossBorderCheckResponse.ReasonValue.Authorised,
            basis, home, host, cls, on, reference, tax, weakest, true, notes);
    }
}
