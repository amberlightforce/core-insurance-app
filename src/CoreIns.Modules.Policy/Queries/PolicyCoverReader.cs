using CoreIns.Modules.Policy.Contracts;
using CoreIns.Platform.Context;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Dapper;

namespace CoreIns.Modules.Policy.Queries;

/// <summary>
/// <see cref="IPolicyCoverReader"/> over the bound transaction and the current version of its term. Read only.
/// <para>TODO(hardening): the insured risk (vehicle, plate) is not part of the view; add it from the segment snapshot when the cover-note wording is approved.</para>
/// </summary>
internal sealed class PolicyCoverReader(DbSession session, RequestContext context, ILegalEntityDirectory legalEntities) : IPolicyCoverReader
{
    public async Task<PolicyCoverView?> GetBoundAsync(PolicyTransactionId transactionId, CancellationToken cancellationToken = default)
    {
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity.")).Value;
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<CoverRow>(new CommandDefinition(
            """
            SELECT p.policy_id AS PolicyId, p.policy_number AS PolicyNumber, p.product_code AS ProductCode, t.product_version AS ProductVersion,
                   p.policyholder_party_id AS PolicyholderPartyId, t.term_number AS TermNumber, t.valid_from AS TermFrom, t.valid_to AS TermTo,
                   t.state AS TermState, x.kind AS TransactionKind, x.effective_at AS EffectiveAt, x.currency AS Currency, x.total AS Total
              FROM pol.policy_transaction x
              JOIN pol.policy p ON p.policy_id = x.policy_id AND p.legal_entity_id = @legalEntity
              JOIN pol.policy_term t ON t.term_id = x.term_id AND t.recorded_to IS NULL
             WHERE x.transaction_id = @transactionId AND x.legal_entity_id = @legalEntity
            """,
            new { legalEntity, transactionId = transactionId.Value }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row is null
            ? null
            : new PolicyCoverView(
                new PolicyId(row.PolicyId), row.PolicyNumber, row.ProductCode, row.ProductVersion, new PartyId(row.PolicyholderPartyId), row.TermNumber,
                Instant.FromUtcDateTime(DateTime.SpecifyKind(row.TermFrom, DateTimeKind.Utc)), Instant.FromUtcDateTime(DateTime.SpecifyKind(row.TermTo, DateTimeKind.Utc)),
                row.TermState, row.TransactionKind, Instant.FromUtcDateTime(DateTime.SpecifyKind(row.EffectiveAt, DateTimeKind.Utc)), row.Currency.Trim(), row.Total);
    }

    private sealed class CoverRow
    {
        public Guid PolicyId { get; set; }

        public string PolicyNumber { get; set; } = string.Empty;

        public string ProductCode { get; set; } = string.Empty;

        public string ProductVersion { get; set; } = string.Empty;

        public Guid PolicyholderPartyId { get; set; }

        public int TermNumber { get; set; }

        public DateTime TermFrom { get; set; }

        public DateTime TermTo { get; set; }

        public string TermState { get; set; } = string.Empty;

        public string TransactionKind { get; set; } = string.Empty;

        public DateTime EffectiveAt { get; set; }

        public string Currency { get; set; } = string.Empty;

        public decimal Total { get; set; }
    }
}
