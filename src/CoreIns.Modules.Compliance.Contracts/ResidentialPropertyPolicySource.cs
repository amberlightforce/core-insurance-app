namespace CoreIns.Modules.Compliance.Contracts;

/// <summary>
/// One residential property policy as the A1004 return and the ENFIA confirmation need it (REQ-CMP-179, REQ-CMP-185/186). The policy data comes from
/// POL (and DAT for the return file), never from the CMP database; the holder identifiers are personal data and stay inside CMP (never in events or logs).
/// </summary>
/// <param name="PolicyNumber">Policy number.</param>
/// <param name="HolderAfm">Policyholder tax number (AFM).</param>
/// <param name="HolderName">Policyholder name.</param>
/// <param name="CoverStart">First day of cover.</param>
/// <param name="CoverEnd">Last day of cover (inclusive).</param>
/// <param name="CoveredRisks">Upper-snake cover codes the policy carries, for example EARTHQUAKE, FIRE, FLOOD.</param>
/// <param name="InsuredCapital">Insured capital (exact decimal; null when not held).</param>
/// <param name="Currency">Currency of the capital.</param>
/// <param name="PropertyId">Property registration id (ATAK), when the policy holds it.</param>
/// <param name="Prefecture">Prefecture of the insured address.</param>
/// <param name="Municipality">Municipality.</param>
/// <param name="Street">Street.</param>
/// <param name="StreetNumber">Street number.</param>
/// <param name="Postcode">Postcode.</param>
/// <param name="Floor">Floor.</param>
/// <param name="AreaSqm">Area in square metres.</param>
/// <param name="ConstructionYear">Year of construction.</param>
/// <param name="RegistrationNumber">Unique policy registration number of the A1004 return.</param>
/// <param name="PreviousRegistrationNumber">Registration number of the previous year, when the policy renews one.</param>
public sealed record ResidentialPropertyPolicy(
    string PolicyNumber,
    string HolderAfm,
    string HolderName,
    DateOnly CoverStart,
    DateOnly CoverEnd,
    IReadOnlyList<string> CoveredRisks,
    decimal? InsuredCapital,
    string? Currency,
    string? PropertyId,
    string? Prefecture,
    string? Municipality,
    string? Street,
    string? StreetNumber,
    string? Postcode,
    string? Floor,
    decimal? AreaSqm,
    int? ConstructionYear,
    string? RegistrationNumber,
    string? PreviousRegistrationNumber);

/// <summary>
/// In-process SPI through which CMP reads the residential property policies of an individual policyholder (BO-CMP-10: "generate reads POL aggregates
/// through contracts only"). POL (or DAT, which builds the A1004 data package, REQ-DAT-125) implements it for the caller's legal entity. When no
/// implementation is bound, generating a return and proposing ENFIA matches fail closed (<c>CMP-ERR-RETURN-SOURCE-UNAVAILABLE</c>).
/// </summary>
public interface IResidentialPropertyPolicySource
{
    /// <summary>The policies of individuals covering earthquake, fire or flood on a residential property whose term overlaps the period, in a stable order.</summary>
    Task<IReadOnlyList<ResidentialPropertyPolicy>> ListAsync(DateOnly periodFrom, DateOnly periodTo, CancellationToken cancellationToken = default);
}
