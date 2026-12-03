using CoreIns.Modules.Market.Contracts;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Modules.Market.Domain;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Market.Services;

/// <summary>
/// <c>mkt.RiskLocation.resolve</c> (BO-MKT-10, REQ-MKT-216): which State a risk is located in under Solvency II Art. 13(13), plus the
/// canonical risk location (country, NUTS subdivision, postcode area). A pure function of the request and the code data in
/// <see cref="RiskLocationRules"/>; no database. The rule values are Unverified, so every answer carries <c>failClosed</c>.
/// Accumulation (DAT) and policy events (POL) group by the first three digits of a Greek postcode; that is exactly <c>postcodeArea</c> here,
/// so they can later call this operation instead of cutting the postcode themselves (not rewired in this item).
/// </summary>
internal sealed class MarketRiskLocationService : IMarketRiskLocationService
{
    private static DomainException Invalid(string message) => new(DomainError.Of(ModuleCode.MKT, "CFG-VALIDATION", message));

    /// <summary>A two-letter State code, upper-cased; throws when <paramref name="value"/> is not one.</summary>
    internal static string Country(string? value, string name)
    {
        var code = value?.Trim().ToUpperInvariant();
        return code is { Length: 2 } && code.All(char.IsAsciiLetterUpper) ? code : throw Invalid($"{name} must be a two-letter ISO 3166-1 State code.");
    }

    /// <inheritdoc />
    public Task<RiskLocationResolveResponse> ResolveAsync(RiskLocationResolveRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var attributes = request.Attributes ?? new RiskLocationAttributes();
        var holder = request.Policyholder;
        string country;
        string? postcode = string.IsNullOrWhiteSpace(attributes.Postcode) ? null : attributes.Postcode;
        RiskLocationRuleDef rule;
        var notes = new List<string>();

        switch (request.RiskType)
        {
            case RiskLocationResolveRequest.RiskTypeValue.Building:
                rule = RiskLocationRules.Buildings;
                country = Country(attributes.PropertyCountry, "attributes.propertyCountry");
                break;
            case RiskLocationResolveRequest.RiskTypeValue.Vehicle:
                rule = RiskLocationRules.Vehicles;
                country = Country(attributes.RegistrationCountry, "attributes.registrationCountry");
                break;
            case RiskLocationResolveRequest.RiskTypeValue.Travel:
                var start = attributes.TravelStart ?? throw Invalid("attributes.travelStart is required for TRAVEL.");
                var end = attributes.TravelEnd ?? throw Invalid("attributes.travelEnd is required for TRAVEL.");
                if (end < start)
                {
                    throw Invalid("attributes.travelEnd must not be before travelStart.");
                }

                if (end <= start.AddMonths(RiskLocationRules.TravelThresholdMonths))
                {
                    rule = RiskLocationRules.Travel;
                    country = Country(attributes.PolicyTakenOutCountry, "attributes.policyTakenOutCountry");
                }
                else
                {
                    rule = RiskLocationRules.Residence;
                    (country, postcode) = Residence(holder, postcode);
                    notes.Add($"Travel longer than {RiskLocationRules.TravelThresholdMonths} months: the residence rule applies.");
                }

                break;
            default:
                rule = RiskLocationRules.Residence;
                (country, postcode) = Residence(holder, postcode);
                break;
        }

        string? normalised = null;
        string? area = null;
        string? nuts = null;
        LegalStatus? nutsStatus = null;
        var scheme = RiskLocationRules.Scheme(country);
        if (postcode is not null)
        {
            normalised = RiskLocationRules.NormalisePostcode(postcode);
            if (scheme is not null)
            {
                if (!scheme.Format.IsMatch(normalised))
                {
                    throw Invalid($"The postcode is not a valid {country} postcode.");
                }

                area = normalised[..scheme.AreaLength];
                nuts = RiskLocationRules.Nuts(scheme, normalised);
                nutsStatus = scheme.NutsStatus;
                if (nuts is null)
                {
                    notes.Add("The pack data holds no NUTS subdivision for this postcode.");
                }
            }
            else
            {
                notes.Add($"No postcode scheme for {country}: the State is resolved, not the subdivision.");
            }
        }

        var failClosed = rule.LegalStatus != LegalStatus.Settled || (nutsStatus is { } ns && ns != LegalStatus.Settled);
        return Task.FromResult(new RiskLocationResolveResponse
        {
            Jurisdiction = new RiskLocationJurisdiction { Country = country, Subdivision = nuts, SubdivisionLegalStatus = nutsStatus?.ToString(), Postcode = normalised, PostcodeArea = area },
            RuleApplied = new RiskLocationRule { Code = rule.Code, Name = rule.Name, Source = rule.Source, LegalStatus = rule.LegalStatus.ToString() },
            LegalStatus = rule.LegalStatus.ToString(),
            FailClosed = failClosed,
            UsableInProduction = !failClosed,
            Notes = notes,
        });
    }

    private static (string Country, string? Postcode) Residence(RiskLocationPolicyholder? holder, string? explicitPostcode)
    {
        if (holder is null)
        {
            throw Invalid("policyholder is required when the residence rule applies.");
        }

        return holder.LegalPerson == true
            ? (Country(holder.EstablishmentCountry, "policyholder.establishmentCountry"), explicitPostcode ?? Blank(holder.EstablishmentPostcode))
            : (Country(holder.ResidenceCountry, "policyholder.residenceCountry"), explicitPostcode ?? Blank(holder.ResidencePostcode));
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
