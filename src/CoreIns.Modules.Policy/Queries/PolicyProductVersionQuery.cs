using CoreIns.Modules.Policy.Contracts;
using CoreIns.Platform.Context;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using Dapper;

namespace CoreIns.Modules.Policy.Queries;

/// <summary>
/// <see cref="IPolicyProductVersionQuery"/> over the current rows. Read only: it never changes a policy. A policy counts when its current term
/// (open record period) is Scheduled, InForce or PendingCancellation and covers now; a quote counts when a Draft or Quoted job is pinned to the version.
/// <para>TODO(hardening): index (legal_entity_id, product_code, product_version) on pol.job and pol.policy_term when volumes need it.</para>
/// </summary>
internal sealed class PolicyProductVersionQuery(DbSession session, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock) : IPolicyProductVersionQuery
{
    public async Task<IReadOnlyDictionary<string, ProductVersionUsage>> CountAsync(string productCode, IReadOnlyList<string> versions, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(productCode);
        ArgumentNullException.ThrowIfNull(versions);
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity.")).Value;
        var wanted = versions.Distinct(StringComparer.Ordinal).ToArray();
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var policies = await connection.QueryAsync<(string Version, int Count)>(new CommandDefinition(
            """
            SELECT t.product_version AS Version, count(DISTINCT p.policy_id)::int AS Count
              FROM pol.policy p
              JOIN pol.policy_term t ON t.policy_id = p.policy_id AND t.recorded_to IS NULL
               AND t.state IN ('SCHEDULED', 'IN_FORCE', 'PENDING_CANCELLATION') AND t.valid_from <= @now AND t.valid_to > @now
             WHERE p.legal_entity_id = @legalEntity AND p.product_code = @product AND t.product_version = ANY(@versions)
             GROUP BY t.product_version
            """,
            new { legalEntity, product = productCode, versions = wanted, now = clock.Now.ToUtcDateTime() }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var quotes = await connection.QueryAsync<(string Version, int Count)>(new CommandDefinition(
            """
            SELECT j.product_version AS Version, count(*)::int AS Count
              FROM pol.job j
             WHERE j.legal_entity_id = @legalEntity AND j.product_code = @product AND j.product_version = ANY(@versions) AND j.state IN ('DRAFT', 'QUOTED')
             GROUP BY j.product_version
            """,
            new { legalEntity, product = productCode, versions = wanted }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var policyCounts = policies.ToDictionary(r => r.Version, r => r.Count, StringComparer.Ordinal);
        var quoteCounts = quotes.ToDictionary(r => r.Version, r => r.Count, StringComparer.Ordinal);
        return wanted.ToDictionary(
            v => v,
            v => new ProductVersionUsage(policyCounts.GetValueOrDefault(v), quoteCounts.GetValueOrDefault(v)),
            StringComparer.Ordinal);
    }
}
