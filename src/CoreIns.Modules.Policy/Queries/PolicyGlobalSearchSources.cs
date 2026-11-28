using CoreIns.Modules.Policy.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Search;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Dapper;

namespace CoreIns.Modules.Policy.Queries;

/// <summary>Escapes the LIKE wildcards of a search text (backslash is PostgreSQL's default escape) and appends the prefix wildcard.</summary>
internal static class GlobalSearchLike
{
    public static string Prefix(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
}

/// <summary>Global search over policies (BO-WRK-14): policy number prefix, in the caller's legal entity. Number and product only: no holder, no premium.</summary>
internal sealed class PolicyGlobalSearchSource(DbSession session, RequestContext context, ILegalEntityDirectory legalEntities) : IGlobalSearchSource
{
    public string Kind => "POLICY";

    public ModuleCode Owner => ModuleCode.POL;

    public string ReadPermission => "pol.Policy.search";

    public async Task<IReadOnlyList<GlobalSearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<(Guid PolicyId, string PolicyNumber, string ProductCode)>(new CommandDefinition(
            """
            SELECT policy_id, policy_number, product_code FROM pol.policy
             WHERE legal_entity_id = @le AND policy_number ILIKE @like
             ORDER BY policy_number DESC LIMIT @take
            """,
            new { le = JobSupport.LegalEntity(context, legalEntities).Value, like = GlobalSearchLike.Prefix(query), take = limit },
            session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return [.. rows.Select(r => new GlobalSearchHit(r.PolicyId.ToString(), r.PolicyNumber, r.ProductCode, null, new ObjectRef(ModuleCode.POL, "Policy", r.PolicyId.ToString())))];
    }
}

/// <summary>Global search over quotes (jobs): job number prefix, in the caller's legal entity. Number, state and product only.</summary>
internal sealed class QuoteGlobalSearchSource(DbSession session, RequestContext context, ILegalEntityDirectory legalEntities) : IGlobalSearchSource
{
    public string Kind => "QUOTE";

    public ModuleCode Owner => ModuleCode.POL;

    public string ReadPermission => "pol.Job.list";

    public async Task<IReadOnlyList<GlobalSearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<(Guid JobId, string JobNumber, string State, string ProductCode)>(new CommandDefinition(
            """
            SELECT job_id, job_number, state, product_code FROM pol.job
             WHERE legal_entity_id = @le AND job_number ILIKE @like
             ORDER BY created_at DESC, job_id LIMIT @take
            """,
            new { le = JobSupport.LegalEntity(context, legalEntities).Value, like = GlobalSearchLike.Prefix(query), take = limit },
            session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return [.. rows.Select(r => new GlobalSearchHit(r.JobId.ToString(), r.JobNumber, r.ProductCode, r.State, new ObjectRef(ModuleCode.POL, "Job", r.JobId.ToString())))];
    }
}
