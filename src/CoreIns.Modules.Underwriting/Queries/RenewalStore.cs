using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using Dapper;

namespace CoreIns.Modules.Underwriting.Queries;

/// <summary>A <c>uw.renewal_direction</c> row as read (BO-UW-13).</summary>
internal sealed class RenewalDirectionRecord
{
    public Guid DirectionId { get; set; }

    public Guid LegalEntityId { get; set; }

    public Guid TermId { get; set; }

    public string Direction { get; set; } = string.Empty;

    public string? ReasonCode { get; set; }

    public string? Reason { get; set; }

    public string Changes { get; set; } = "[]";

    public DateTime? TermEndDate { get; set; }

    public bool LateNoticeAcknowledged { get; set; }

    public DateTime SetAt { get; set; }

    public string SetBy { get; set; } = string.Empty;

    public int RecordVersion { get; set; }
}

/// <summary>A <c>uw.disclosure_finding</c> row as read (BO-UW-13).</summary>
internal sealed class DisclosureFindingRecord
{
    public Guid FindingId { get; set; }

    public Guid LegalEntityId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public Guid? TermId { get; set; }

    public Guid? ClaimId { get; set; }

    public string Evidence { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public string? Decision { get; set; }

    public string? DecisionReason { get; set; }

    public decimal? PremiumCharged { get; set; }

    public decimal? PremiumDue { get; set; }

    public decimal? ReductionFactor { get; set; }

    public DateTime RecordedAt { get; set; }

    public string RecordedBy { get; set; } = string.Empty;

    public DateTime? DecidedAt { get; set; }

    public string? DecidedBy { get; set; }

    public int RecordVersion { get; set; }
}

/// <summary>What a finding list is narrowed by.</summary>
internal sealed record DisclosureFindingFilter(Guid? TermId, Guid? ClaimId, string? Status, string? Kind);

/// <summary>Dapper reads and writes of <c>uw.renewal_direction</c>; every statement is filtered by the legal entity.</summary>
internal sealed class RenewalDirectionStore(DbSession session, IClock clock)
{
    private const string Columns =
        """
        direction_id AS DirectionId, legal_entity_id AS LegalEntityId, term_id AS TermId, direction AS Direction, reason_code AS ReasonCode,
        reason AS Reason, changes::text AS Changes, term_end_date AS TermEndDate, late_notice_acknowledged AS LateNoticeAcknowledged,
        set_at AS SetAt, set_by AS SetBy, record_version AS RecordVersion
        """;

    public DateTime Now => clock.Now.ToUtcDateTime();

    public async Task<RenewalDirectionRecord?> GetAsync(Guid legalEntity, Guid termId, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QueryFirstOrDefaultAsync<RenewalDirectionRecord>(new CommandDefinition(
            $"SELECT {Columns} FROM uw.renewal_direction WHERE legal_entity_id = @legalEntity AND term_id = @termId",
            new { legalEntity, termId }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>Sets the direction of the term: inserts, or replaces the stored one and bumps its version. The term row is locked by the unique index.</summary>
    public async Task<RenewalDirectionRecord> UpsertAsync(
        Guid legalEntity, Guid termId, string direction, string? reasonCode, string? reason, string changes, DateOnly? termEnd, bool lateAcknowledged, string by,
        CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new
        {
            id = Guid.CreateVersion7(), legalEntity, termId, direction, reasonCode, reason, changes, lateAcknowledged, by, now = Now,
        });
        args.Add("termEnd", termEnd?.ToDateTime(TimeOnly.MinValue), System.Data.DbType.Date);
        return await connection.QuerySingleAsync<RenewalDirectionRecord>(new CommandDefinition(
            $"""
            INSERT INTO uw.renewal_direction (direction_id, legal_entity_id, term_id, direction, reason_code, reason, changes, term_end_date, late_notice_acknowledged, set_at, set_by, record_version)
            VALUES (@id, @legalEntity, @termId, @direction, @reasonCode, @reason, @changes::jsonb, @termEnd, @lateAcknowledged, @now, @by, 1)
            ON CONFLICT (legal_entity_id, term_id) DO UPDATE
               SET direction = EXCLUDED.direction, reason_code = EXCLUDED.reason_code, reason = EXCLUDED.reason, changes = EXCLUDED.changes,
                   term_end_date = EXCLUDED.term_end_date, late_notice_acknowledged = EXCLUDED.late_notice_acknowledged, set_at = EXCLUDED.set_at,
                   set_by = EXCLUDED.set_by, record_version = uw.renewal_direction.record_version + 1
            RETURNING {Columns}
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}

/// <summary>Dapper reads and writes of <c>uw.disclosure_finding</c>; every statement is filtered by the legal entity.</summary>
internal sealed class DisclosureFindingStore(DbSession session, IClock clock)
{
    private const string Columns =
        """
        finding_id AS FindingId, legal_entity_id AS LegalEntityId, kind AS Kind, term_id AS TermId, claim_id AS ClaimId, evidence AS Evidence,
        status AS Status, decision AS Decision, decision_reason AS DecisionReason, premium_charged AS PremiumCharged, premium_due AS PremiumDue,
        reduction_factor AS ReductionFactor, recorded_at AS RecordedAt, recorded_by AS RecordedBy, decided_at AS DecidedAt, decided_by AS DecidedBy,
        record_version AS RecordVersion
        """;

    public DateTime Now => clock.Now.ToUtcDateTime();

    public async Task<DisclosureFindingRecord?> GetAsync(Guid legalEntity, Guid id, bool forUpdate, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QueryFirstOrDefaultAsync<DisclosureFindingRecord>(new CommandDefinition(
            $"SELECT {Columns} FROM uw.disclosure_finding WHERE legal_entity_id = @legalEntity AND finding_id = @id {(forUpdate ? "FOR UPDATE" : string.Empty)}",
            new { legalEntity, id }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<DisclosureFindingRecord> InsertAsync(
        Guid legalEntity, string kind, Guid? termId, Guid? claimId, string evidence, string by, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new { id = Guid.CreateVersion7(), legalEntity, kind, evidence, by, now = Now });
        args.Add("termId", termId, System.Data.DbType.Guid);
        args.Add("claimId", claimId, System.Data.DbType.Guid);
        return await connection.QuerySingleAsync<DisclosureFindingRecord>(new CommandDefinition(
            $"""
            INSERT INTO uw.disclosure_finding (finding_id, legal_entity_id, kind, term_id, claim_id, evidence, status, recorded_at, recorded_by, record_version)
            VALUES (@id, @legalEntity, @kind, @termId, @claimId, @evidence, 'Recorded', @now, @by, 1)
            RETURNING {Columns}
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<DisclosureFindingRecord> DecideAsync(
        Guid id, string decision, string reason, decimal? charged, decimal? due, decimal? factor, string by, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QuerySingleAsync<DisclosureFindingRecord>(new CommandDefinition(
            $"""
            UPDATE uw.disclosure_finding
               SET status = 'Decided', decision = @decision, decision_reason = @reason, premium_charged = @charged, premium_due = @due, reduction_factor = @factor,
                   decided_at = @now, decided_by = @by, record_version = record_version + 1
             WHERE finding_id = @id
            RETURNING {Columns}
            """, new { id, decision, reason, charged, due, factor, by, now = Now }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DisclosureFindingRecord>> ListAsync(
        Guid legalEntity, DisclosureFindingFilter filter, (DateTime RecordedAt, Guid Id)? after, int limit, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new { legalEntity, status = filter.Status, kind = filter.Kind, limit });
        args.Add("termId", filter.TermId, System.Data.DbType.Guid);
        args.Add("claimId", filter.ClaimId, System.Data.DbType.Guid);
        args.Add("afterAt", after?.RecordedAt, System.Data.DbType.DateTime);
        args.Add("afterId", after?.Id, System.Data.DbType.Guid);
        return (await connection.QueryAsync<DisclosureFindingRecord>(new CommandDefinition(
            $"""
            SELECT {Columns} FROM uw.disclosure_finding
             WHERE legal_entity_id = @legalEntity
               AND (@termId::uuid IS NULL OR term_id = @termId::uuid)
               AND (@claimId::uuid IS NULL OR claim_id = @claimId::uuid)
               AND (@status::text IS NULL OR status = @status::text)
               AND (@kind::text IS NULL OR kind = @kind::text)
               AND (@afterAt::timestamptz IS NULL OR (recorded_at, finding_id) < (@afterAt::timestamptz, @afterId::uuid))
             ORDER BY recorded_at DESC, finding_id DESC LIMIT @limit
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
    }
}
