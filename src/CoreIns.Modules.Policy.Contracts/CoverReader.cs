using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Policy.Contracts;

/// <summary>What a proof of cover (cover note) states about a bound policy transaction (BO-DOC-08).</summary>
/// <param name="PolicyId">The policy.</param>
/// <param name="PolicyNumber">Its number.</param>
/// <param name="ProductCode">Product code.</param>
/// <param name="ProductVersion">Pinned product version (<c>major.minor</c>).</param>
/// <param name="PolicyholderPartyId">The policyholder.</param>
/// <param name="TermNumber">Term number of the policy (1 for new business).</param>
/// <param name="TermFrom">Start of the term.</param>
/// <param name="TermTo">End of the term (exclusive).</param>
/// <param name="TermState">State of the term now.</param>
/// <param name="TransactionKind">Kind of the transaction (e.g. <c>NewBusiness</c>).</param>
/// <param name="EffectiveAt">When the transaction takes effect.</param>
/// <param name="Currency">Currency of the amounts.</param>
/// <param name="Total">Total of the transaction including taxes.</param>
public sealed record PolicyCoverView(
    PolicyId PolicyId,
    string PolicyNumber,
    string ProductCode,
    string ProductVersion,
    PartyId PolicyholderPartyId,
    int TermNumber,
    Instant TermFrom,
    Instant TermTo,
    string TermState,
    string TransactionKind,
    Instant EffectiveAt,
    string Currency,
    decimal Total);

/// <summary>The capability "bound transaction as cover facts" that DOC asks of POL. In-process only (D-ARC-16); the legal entity is the caller's.</summary>
public interface IPolicyCoverReader
{
    /// <summary>The facts of a bound transaction, or null when it does not exist in the caller's legal entity (a transaction exists only once bound).</summary>
    Task<PolicyCoverView?> GetBoundAsync(PolicyTransactionId transactionId, CancellationToken cancellationToken = default);
}
