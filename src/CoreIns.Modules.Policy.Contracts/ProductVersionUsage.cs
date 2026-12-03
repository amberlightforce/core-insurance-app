namespace CoreIns.Modules.Policy.Contracts;

/// <summary>What is pinned to one product version (BO-PFC-08).</summary>
/// <param name="Policies">Distinct policies whose current term is pinned to the version and is Scheduled, InForce or PendingCancellation now.</param>
/// <param name="OpenQuotes">Draft or Quoted jobs (quotes, renewals in preparation) pinned to the version.</param>
public sealed record ProductVersionUsage(int Policies, int OpenQuotes);

/// <summary>
/// The capability "POL policies by product version" that PFC asks of POL for its impact analysis. Read only, in-process only (D-ARC-16);
/// the legal entity is the caller's. A version with nothing pinned to it is present in the result with zero counts.
/// </summary>
public interface IPolicyProductVersionQuery
{
    /// <summary>Counts what is pinned to each of <paramref name="versions"/> (<c>major.minor</c>) of <paramref name="productCode"/>.</summary>
    Task<IReadOnlyDictionary<string, ProductVersionUsage>> CountAsync(string productCode, IReadOnlyList<string> versions, CancellationToken cancellationToken = default);
}
