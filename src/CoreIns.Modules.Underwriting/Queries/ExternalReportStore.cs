using System.Data;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using Dapper;

namespace CoreIns.Modules.Underwriting.Queries;

/// <summary>A <c>uw.external_report</c> row as read (BO-UW-10).</summary>
internal sealed class ExternalReportRecord
{
    public Guid ReportId { get; set; }

    public Guid LegalEntityId { get; set; }

    public Guid JobId { get; set; }

    public string ReportType { get; set; } = string.Empty;

    public string SubjectRef { get; set; } = string.Empty;

    public string ProviderCode { get; set; } = string.Empty;

    public string ConsentRef { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public int Attempt { get; set; }

    public Guid? ReorderedFrom { get; set; }

    public Guid? SupersededBy { get; set; }

    public DateTime OrderedAt { get; set; }

    public string OrderedBy { get; set; } = string.Empty;

    public DateTime? DeliveredAt { get; set; }

    public DateTime? Expiry { get; set; }

    public string? Result { get; set; }

    public string? FailureReason { get; set; }

    public DateTime? CancelledAt { get; set; }

    public string? CancelledBy { get; set; }

    public string? CancelReason { get; set; }

    public int RecordVersion { get; set; }

    public DateOnly? ExpiryDate => Expiry is { } e ? DateOnly.FromDateTime(e) : null;
}

/// <summary>Filters of the external report list.</summary>
internal sealed record ExternalReportFilter(Guid? JobId, string? Status, string? ReportType);

/// <summary>Dapper reads and writes of <c>uw.external_report</c>; every statement is filtered by the legal entity.</summary>
internal sealed class ExternalReportStore(DbSession session, IClock clock)
{
    private const string Columns =
        """
        report_id AS ReportId, legal_entity_id AS LegalEntityId, job_id AS JobId, report_type AS ReportType, subject_ref AS SubjectRef,
        provider_code AS ProviderCode, consent_ref AS ConsentRef, status AS Status, attempt AS Attempt, reordered_from AS ReorderedFrom,
        superseded_by AS SupersededBy, ordered_at AS OrderedAt, ordered_by AS OrderedBy, delivered_at AS DeliveredAt, expiry AS Expiry,
        result::text AS Result, failure_reason AS FailureReason, cancelled_at AS CancelledAt, cancelled_by AS CancelledBy,
        cancel_reason AS CancelReason, record_version AS RecordVersion
        """;

    public DateTime Now => clock.Now.ToUtcDateTime();

    public DateOnly Today => DateOnly.FromDateTime(Now);

    public async Task<ExternalReportRecord?> GetAsync(Guid legalEntity, Guid id, bool forUpdate, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QueryFirstOrDefaultAsync<ExternalReportRecord>(new CommandDefinition(
            $"SELECT {Columns} FROM uw.external_report WHERE legal_entity_id = @legalEntity AND report_id = @id {(forUpdate ? "FOR UPDATE" : string.Empty)}",
            new { legalEntity, id }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>Inserts an Ordered report. <paramref name="reorderedFrom"/> is set on a reorder (the unique index allows one reorder per report).</summary>
    public async Task InsertAsync(ExternalReportRecord row, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new
        {
            row.ReportId, row.LegalEntityId, row.JobId, row.ReportType, row.SubjectRef, row.ProviderCode, row.ConsentRef, row.Attempt, row.OrderedBy, now = row.OrderedAt,
        });
        args.Add("reorderedFrom", row.ReorderedFrom, DbType.Guid);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO uw.external_report (report_id, legal_entity_id, job_id, report_type, subject_ref, provider_code, consent_ref, status, attempt,
                                            reordered_from, ordered_at, ordered_by, record_version)
            VALUES (@ReportId, @LegalEntityId, @JobId, @ReportType, @SubjectRef, @ProviderCode, @ConsentRef, 'Ordered', @Attempt,
                    @reorderedFrom, @now, @OrderedBy, 1)
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>The provider delivered: the result and its expiry are stored.</summary>
    public async Task DeliverAsync(Guid id, string resultJson, DateOnly? expiry, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new { id, result = resultJson, now = Now });
        args.Add("expiry", expiry, DbType.Date);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE uw.external_report SET status = 'Delivered', delivered_at = @now, expiry = @expiry, result = @result::jsonb, record_version = record_version + 1 WHERE report_id = @id",
            args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>The provider failed.</summary>
    public async Task FailAsync(Guid id, string reason, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE uw.external_report SET status = 'Failed', failure_reason = @reason, record_version = record_version + 1 WHERE report_id = @id",
            new { id, reason }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task SupersedeAsync(Guid id, Guid newReportId, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE uw.external_report SET superseded_by = @newReportId, record_version = record_version + 1 WHERE report_id = @id",
            new { id, newReportId }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task CancelAsync(Guid id, string by, string reason, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE uw.external_report SET status = 'Cancelled', cancelled_at = @now, cancelled_by = @by, cancel_reason = @reason, record_version = record_version + 1 WHERE report_id = @id",
            new { id, by, reason, now = Now }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ExternalReportRecord>> ListAsync(
        Guid legalEntity, ExternalReportFilter filter, (DateTime OrderedAt, Guid Id)? after, int limit, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new { legalEntity, status = filter.Status, type = filter.ReportType, limit });
        args.Add("jobId", filter.JobId, DbType.Guid);
        args.Add("afterAt", after?.OrderedAt, DbType.DateTime);
        args.Add("afterId", after?.Id, DbType.Guid);
        return (await connection.QueryAsync<ExternalReportRecord>(new CommandDefinition(
            $"""
            SELECT {Columns} FROM uw.external_report
             WHERE legal_entity_id = @legalEntity
               AND (@jobId::uuid IS NULL OR job_id = @jobId::uuid)
               AND (@status::text IS NULL OR status = @status::text)
               AND (@type::text IS NULL OR report_type = @type::text)
               AND (@afterAt::timestamptz IS NULL OR (ordered_at, report_id) < (@afterAt::timestamptz, @afterId::uuid))
             ORDER BY ordered_at DESC, report_id DESC LIMIT @limit
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
    }
}

/// <summary>A <c>uw.inspection</c> row as read (BO-UW-10).</summary>
internal sealed class InspectionRecord
{
    public Guid InspectionId { get; set; }

    public Guid LegalEntityId { get; set; }

    public Guid JobId { get; set; }

    public Guid? TermId { get; set; }

    public string InspectionType { get; set; } = string.Empty;

    public string? Inspector { get; set; }

    public DateTime? ScheduledDate { get; set; }

    public string? Instructions { get; set; }

    public string Status { get; set; } = string.Empty;

    public string? ConditionRatingCode { get; set; }

    public string? ResultRef { get; set; }

    public string? Findings { get; set; }

    public DateTime? InspectedOn { get; set; }

    public DateTime? ResultSubmittedAt { get; set; }

    public string? ResultSubmittedBy { get; set; }

    public DateTime? CompletedAt { get; set; }

    public string? CompletedBy { get; set; }

    public string? CompletionNote { get; set; }

    public DateTime OrderedAt { get; set; }

    public string OrderedBy { get; set; } = string.Empty;

    public int RecordVersion { get; set; }
}

/// <summary>Dapper reads and writes of <c>uw.inspection</c>; every statement is filtered by the legal entity.</summary>
internal sealed class InspectionStore(DbSession session, IClock clock)
{
    private const string Columns =
        """
        inspection_id AS InspectionId, legal_entity_id AS LegalEntityId, job_id AS JobId, term_id AS TermId, inspection_type AS InspectionType,
        inspector AS Inspector, scheduled_date AS ScheduledDate, instructions AS Instructions, status AS Status, condition_rating_code AS ConditionRatingCode,
        result_ref AS ResultRef, findings AS Findings, inspected_on AS InspectedOn, result_submitted_at AS ResultSubmittedAt, result_submitted_by AS ResultSubmittedBy,
        completed_at AS CompletedAt, completed_by AS CompletedBy, completion_note AS CompletionNote, ordered_at AS OrderedAt, ordered_by AS OrderedBy,
        record_version AS RecordVersion
        """;

    public DateTime Now => clock.Now.ToUtcDateTime();

    public DateOnly Today => DateOnly.FromDateTime(Now);

    public async Task<InspectionRecord?> GetAsync(Guid legalEntity, Guid id, bool forUpdate, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QueryFirstOrDefaultAsync<InspectionRecord>(new CommandDefinition(
            $"SELECT {Columns} FROM uw.inspection WHERE legal_entity_id = @legalEntity AND inspection_id = @id {(forUpdate ? "FOR UPDATE" : string.Empty)}",
            new { legalEntity, id }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task InsertAsync(InspectionRecord row, DateOnly? scheduledDate, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new { row.InspectionId, row.LegalEntityId, row.JobId, row.InspectionType, row.Inspector, row.Instructions, row.OrderedBy, now = row.OrderedAt });
        args.Add("termId", row.TermId, DbType.Guid);
        args.Add("scheduledDate", scheduledDate, DbType.Date);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO uw.inspection (inspection_id, legal_entity_id, job_id, term_id, inspection_type, inspector, scheduled_date, instructions, status,
                                       ordered_at, ordered_by, record_version)
            VALUES (@InspectionId, @LegalEntityId, @JobId, @termId, @InspectionType, @Inspector, @scheduledDate, @Instructions, 'Ordered', @now, @OrderedBy, 1)
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task SubmitResultAsync(Guid id, string rating, string resultRef, string? findings, DateOnly inspectedOn, string by, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new { id, rating, resultRef, findings, by, now = Now });
        args.Add("inspectedOn", inspectedOn, DbType.Date);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE uw.inspection SET status = 'ResultSubmitted', condition_rating_code = @rating, result_ref = @resultRef, findings = @findings,
                                     inspected_on = @inspectedOn, result_submitted_at = @now, result_submitted_by = @by, record_version = record_version + 1
             WHERE inspection_id = @id
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task CompleteAsync(Guid id, string by, string? note, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE uw.inspection SET status = 'Completed', completed_at = @now, completed_by = @by, completion_note = @note, record_version = record_version + 1 WHERE inspection_id = @id",
            new { id, by, note, now = Now }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
