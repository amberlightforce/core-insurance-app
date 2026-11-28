using CoreIns.Modules.Claims.Domain;
using CoreIns.Platform.Context;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Search;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Dapper;

namespace CoreIns.Modules.Claims.Queries;

/// <summary>
/// Global search over claims (BO-WRK-14): claim number prefix in the caller's legal entity. The hit shows the claim number, policy number and
/// status; never the loss description, location or claimant (the encrypted free text stays in <c>clm.Claim.get</c>).
/// </summary>
internal sealed class ClaimGlobalSearchSource(DbSession session, RequestContext context, ClaimProtection protection) : IGlobalSearchSource
{
    public string Kind => "CLAIM";

    public ModuleCode Owner => ModuleCode.CLM;

    public string ReadPermission => "clm.Claim.search";

    public async Task<IReadOnlyList<GlobalSearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        var like = query.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<(Guid ClaimId, string ClaimNumber, string PolicyNumber, string Status)>(new CommandDefinition(
            """
            SELECT claim_id, claim_number, policy_number, status FROM clm.claim
             WHERE legal_entity_id = @le AND claim_number ILIKE @like AND status <> 'DRAFT'
             ORDER BY claim_number DESC LIMIT @take
            """,
            new { le = protection.Current(context).Value, like, take = limit }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return [.. rows.Select(r => new GlobalSearchHit(r.ClaimId.ToString(), r.ClaimNumber, r.PolicyNumber, r.Status, new ObjectRef(ModuleCode.CLM, "Claim", r.ClaimId.ToString())))];
    }
}
