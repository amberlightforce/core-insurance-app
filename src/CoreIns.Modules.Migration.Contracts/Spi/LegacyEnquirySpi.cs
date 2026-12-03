namespace CoreIns.Modules.Migration.Contracts.Spi;

/// <summary>What the cross-system enquiry asks a legacy system for: the summary of one policy or claim by its legacy key.</summary>
/// <param name="ObjectType">Policy or Claim.</param>
/// <param name="Key">The legacy key.</param>
public sealed record LegacyEnquiryRequest(string ObjectType, string Key);

/// <summary>
/// A legacy system's raw answer. <see cref="HolderName"/> is personal data: the enquiry masks it before it leaves the module
/// and never stores it.
/// </summary>
/// <param name="SourceSystem">The legacy system that answered.</param>
/// <param name="AnsweredAt">When the legacy system answered.</param>
/// <param name="Status">Legacy status text.</param>
/// <param name="Description">Product (policy) or cause of loss (claim).</param>
/// <param name="HolderName">The holder name as the legacy system holds it.</param>
/// <param name="EffectiveFrom">Start date (ISO), when known.</param>
/// <param name="EffectiveTo">End date (ISO), when known.</param>
/// <param name="Amount">Annual premium or outstanding reserve, a decimal string.</param>
/// <param name="Currency">ISO 4217 code of <paramref name="Amount"/>.</param>
public sealed record LegacyEnquirySummary(
    string SourceSystem, DateTimeOffset AnsweredAt, string Status, string? Description, string? HolderName,
    string? EffectiveFrom, string? EffectiveTo, string? Amount, string? Currency);

/// <summary>
/// Read-only port to the legacy systems for the cross-system enquiry (BO-MIG-16). It never changes anything in a legacy
/// system. A throw or a timeout makes the enquiry answer with its master marks and a degraded flag.
/// </summary>
public interface ILegacyEnquiryAdapter
{
    /// <summary>The legacy summary of the object, or null when the legacy system does not know the key.</summary>
    Task<LegacyEnquirySummary?> GetSummaryAsync(LegacyEnquiryRequest request, CancellationToken cancellationToken = default);
}
