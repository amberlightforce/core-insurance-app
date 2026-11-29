using CoreIns.Platform.Contracts.Api;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Npgsql;
using NpgsqlTypes;

namespace CoreIns.Platform.Retention;

/// <summary>A <c>plt.retention_dataset</c> row (BO-PLT-07).</summary>
internal sealed record DatasetRow
{
    public required Guid DatasetId { get; init; }
    public required string LegalEntity { get; init; }
    public required string Module { get; init; }
    public required string RecordClass { get; init; }
    public string? Description { get; init; }
    public required bool PersonalData { get; init; }
    public string? RcCode { get; init; }
    public string? Jurisdiction { get; init; }
    public string? RetentionPeriod { get; init; }
    public required string LegalStatus { get; init; }
    public required string RegisteredBy { get; init; }
    public required Instant RegisteredAt { get; init; }

    public RetentionDatasetView ToView() => new()
    {
        DatasetId = DatasetId,
        Module = Module,
        RecordClass = RecordClass,
        Description = Description,
        PersonalData = PersonalData,
        RcCode = RcCode,
        Jurisdiction = Jurisdiction,
        RetentionPeriod = RetentionPeriod,
        LegalStatus = LegalStatus == "Verified" ? RetentionLegalStatus.Verified : RetentionLegalStatus.Unverified,
        RegisteredBy = RegisteredBy,
        RegisteredAt = RegisteredAt,
    };
}

/// <summary>A <c>plt.legal_hold</c> row.</summary>
internal sealed record HoldRow
{
    public required Guid HoldId { get; init; }
    public required string LegalEntity { get; init; }
    public Guid? PartyId { get; init; }
    public string? ObjectType { get; init; }
    public string? ObjectId { get; init; }
    public required string Reason { get; init; }
    public string? CaseReference { get; init; }
    public required string Status { get; init; }
    public required string AppliedBy { get; init; }
    public required Instant AppliedAt { get; init; }
    public string? ReleasedBy { get; init; }
    public Instant? ReleasedAt { get; init; }
    public string? ReleaseReason { get; init; }

    public LegalHoldView ToView() => new()
    {
        HoldId = HoldId,
        PartyId = PartyId is { } p ? global::CoreIns.SharedKernel.Identifiers.PartyId.From(p) : null,
        ObjectType = ObjectType,
        ObjectId = ObjectId,
        Reason = Reason,
        CaseReference = CaseReference,
        Status = Status == "Released" ? LegalHoldStatus.Released : LegalHoldStatus.Active,
        AppliedBy = AppliedBy,
        AppliedAt = AppliedAt,
        ReleasedBy = ReleasedBy,
        ReleasedAt = ReleasedAt,
        ReleaseReason = ReleaseReason,
    };
}

/// <summary>A <c>plt.retention_run</c> row: counts of the record outcomes of one erasure run.</summary>
internal sealed record RunRow
{
    public required Guid RunId { get; init; }
    public required string Status { get; init; }
    public required bool DryRun { get; init; }
    public Guid? CaseId { get; init; }
    public required Instant StartedAt { get; init; }
    public int Modules { get; init; }
    public int Erased { get; init; }
    public int Anonymised { get; init; }
    public int Restricted { get; init; }
    public int NotHeld { get; init; }
    public int NotBuilt { get; init; }
    public required string TriggeredBy { get; init; }

    public RetentionRunsItem ToView() => new()
    {
        RunId = RunId,
        Kind = RetentionRunsItem.KindValue.Erasure,
        Status = Status switch
        {
            "Held" => RetentionRunsItem.StatusValue.Held,
            "DryRun" => RetentionRunsItem.StatusValue.DryRun,
            _ => RetentionRunsItem.StatusValue.Completed,
        },
        DryRun = DryRun,
        CaseId = CaseId,
        StartedAt = StartedAt,
        Modules = Modules,
        Erased = Erased,
        Anonymised = Anonymised,
        Restricted = Restricted,
        NotHeld = NotHeld,
        NotBuilt = NotBuilt,
        TriggeredBy = TriggeredBy,
    };
}

/// <summary>SQL of the retention catalogue, legal holds and runs. Parameters only.</summary>
internal static class RetentionStore
{
    private const string DatasetColumns =
        "dataset_id, legal_entity, module, record_class, description, personal_data, rc_code, jurisdiction, retention_period, legal_status, registered_by, registered_at";

    private const string HoldColumns =
        "hold_id, legal_entity, party_id, object_type, object_id, reason, case_reference, status, applied_by, applied_at, released_by, released_at, release_reason";

    private const string RunColumns =
        "run_id, status, dry_run, case_id, started_at, modules, erased, anonymised, restricted, not_held, not_built, triggered_by";

    private static DateTime Utc(Instant instant) => instant.ToUtcDateTime();

    private static object Db(object? value) => value ?? DBNull.Value;

    // ---- datasets -------------------------------------------------------------------------------------------------

    /// <summary>Registers the record class, or refreshes its description and category (never its period). True when new.</summary>
    public static async Task<(DatasetRow Row, bool Created)> UpsertDatasetAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, DatasetRow row, Instant now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"""
            INSERT INTO plt.retention_dataset (dataset_id, legal_entity, module, record_class, description, personal_data, rc_code, jurisdiction, legal_status, registered_by, registered_at, updated_at)
            VALUES (@id, @le, @module, @class, @desc, @pd, @rc, @jur, 'Unverified', @by, @now, @now)
            ON CONFLICT (legal_entity, module, record_class) DO UPDATE
              SET description = EXCLUDED.description, personal_data = EXCLUDED.personal_data,
                  rc_code = COALESCE(EXCLUDED.rc_code, plt.retention_dataset.rc_code),
                  jurisdiction = COALESCE(EXCLUDED.jurisdiction, plt.retention_dataset.jurisdiction), updated_at = EXCLUDED.updated_at
            RETURNING {DatasetColumns}, (xmax = 0)
            """,
            connection, transaction);
        command.Parameters.AddWithValue("id", row.DatasetId);
        command.Parameters.AddWithValue("le", row.LegalEntity);
        command.Parameters.AddWithValue("module", row.Module);
        command.Parameters.AddWithValue("class", row.RecordClass);
        command.Parameters.AddWithValue("desc", Db(row.Description));
        command.Parameters.AddWithValue("pd", row.PersonalData);
        command.Parameters.AddWithValue("rc", Db(row.RcCode));
        command.Parameters.AddWithValue("jur", Db(row.Jurisdiction));
        command.Parameters.AddWithValue("by", row.RegisteredBy);
        command.Parameters.AddWithValue("now", Utc(now));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return (ReadDataset(reader), reader.GetBoolean(12));
    }

    public static async Task<IReadOnlyList<DatasetRow>> DatasetsOfAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, string rcCode, string jurisdiction, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT {DatasetColumns} FROM plt.retention_dataset WHERE legal_entity = @le AND rc_code = @rc AND jurisdiction = @jur ORDER BY module, record_class",
            connection, transaction);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("rc", rcCode);
        command.Parameters.AddWithValue("jur", jurisdiction);
        var rows = new List<DatasetRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(ReadDataset(reader));
        }

        return rows;
    }

    /// <summary>Records the approved period on every dataset of the category. The legal status is left as it is (Unverified).</summary>
    public static async Task<int> SetPeriodAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, string rcCode, string jurisdiction, string period, string? source, Instant now,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            UPDATE plt.retention_dataset SET retention_period = @period, legal_source = @source, updated_at = @now
            WHERE legal_entity = @le AND rc_code = @rc AND jurisdiction = @jur
            """,
            connection, transaction);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("rc", rcCode);
        command.Parameters.AddWithValue("jur", jurisdiction);
        command.Parameters.AddWithValue("period", period);
        command.Parameters.AddWithValue("source", Db(source));
        command.Parameters.AddWithValue("now", Utc(now));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    // ---- legal holds ----------------------------------------------------------------------------------------------

    public static async Task InsertHoldAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, HoldRow row, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO plt.legal_hold (hold_id, legal_entity, party_id, object_type, object_id, reason, case_reference, status, applied_by, applied_at)
            VALUES (@id, @le, @party, @otype, @oid, @reason, @case, 'Active', @by, @now)
            """,
            connection, transaction);
        command.Parameters.AddWithValue("id", row.HoldId);
        command.Parameters.AddWithValue("le", row.LegalEntity);
        command.Parameters.Add(new NpgsqlParameter("party", NpgsqlDbType.Uuid) { Value = Db(row.PartyId) });
        command.Parameters.Add(new NpgsqlParameter("otype", NpgsqlDbType.Text) { Value = Db(row.ObjectType) });
        command.Parameters.Add(new NpgsqlParameter("oid", NpgsqlDbType.Text) { Value = Db(row.ObjectId) });
        command.Parameters.AddWithValue("reason", row.Reason);
        command.Parameters.Add(new NpgsqlParameter("case", NpgsqlDbType.Text) { Value = Db(row.CaseReference) });
        command.Parameters.AddWithValue("by", row.AppliedBy);
        command.Parameters.AddWithValue("now", Utc(row.AppliedAt));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<HoldRow?> FindHoldAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid holdId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"SELECT {HoldColumns} FROM plt.legal_hold WHERE hold_id = @id", connection, transaction);
        command.Parameters.AddWithValue("id", holdId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadHold(reader) : null;
    }

    /// <summary>Conditional release: false when the hold was not active any more.</summary>
    public static async Task<bool> TryReleaseHoldAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid holdId, string by, string reason, Instant now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "UPDATE plt.legal_hold SET status = 'Released', released_by = @by, released_at = @now, release_reason = @reason WHERE hold_id = @id AND status = 'Active'",
            connection, transaction);
        command.Parameters.AddWithValue("id", holdId);
        command.Parameters.AddWithValue("by", by);
        command.Parameters.AddWithValue("now", Utc(now));
        command.Parameters.AddWithValue("reason", reason);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <summary>The active holds on a party, or on one object. Not scoped to a legal entity: a hold follows the data.</summary>
    public static async Task<IReadOnlyList<HoldRow>> ActiveHoldsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid? partyId, string? objectType, string? objectId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"""
            SELECT {HoldColumns} FROM plt.legal_hold
            WHERE status = 'Active' AND ((@party::uuid IS NOT NULL AND party_id = @party) OR (@otype::text IS NOT NULL AND object_type = @otype AND object_id = @oid))
            ORDER BY applied_at, hold_id
            """,
            connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("party", NpgsqlDbType.Uuid) { Value = Db(partyId) });
        command.Parameters.Add(new NpgsqlParameter("otype", NpgsqlDbType.Text) { Value = Db(objectType) });
        command.Parameters.Add(new NpgsqlParameter("oid", NpgsqlDbType.Text) { Value = Db(objectId) });
        var rows = new List<HoldRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(ReadHold(reader));
        }

        return rows;
    }

    // ---- runs -----------------------------------------------------------------------------------------------------

    public static async Task InsertRunAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, RunRow run, string legalEntity, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO plt.retention_run (run_id, legal_entity, kind, status, dry_run, case_id, started_at, modules, erased, anonymised, restricted, not_held, not_built, triggered_by)
            VALUES (@id, @le, 'Erasure', @status, @dry, @case, @at, @modules, @erased, @anon, @restricted, @nh, @nb, @by)
            """,
            connection, transaction);
        command.Parameters.AddWithValue("id", run.RunId);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("status", run.Status);
        command.Parameters.AddWithValue("dry", run.DryRun);
        command.Parameters.Add(new NpgsqlParameter("case", NpgsqlDbType.Uuid) { Value = Db(run.CaseId) });
        command.Parameters.AddWithValue("at", Utc(run.StartedAt));
        command.Parameters.AddWithValue("modules", run.Modules);
        command.Parameters.AddWithValue("erased", run.Erased);
        command.Parameters.AddWithValue("anon", run.Anonymised);
        command.Parameters.AddWithValue("restricted", run.Restricted);
        command.Parameters.AddWithValue("nh", run.NotHeld);
        command.Parameters.AddWithValue("nb", run.NotBuilt);
        command.Parameters.AddWithValue("by", run.TriggeredBy);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Newest first, keyset on (started_at, run_id); <paramref name="after"/> is the last row of the previous page.</summary>
    public static async Task<IReadOnlyList<RunRow>> RunsAsync(
        NpgsqlDataSource dataSource, string legalEntity, string? status, (long Ticks, Guid Id)? after, int take, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            $"""
            SELECT {RunColumns} FROM plt.retention_run
            WHERE legal_entity = @le AND (@status::text IS NULL OR status = @status)
              AND (@after_at::timestamptz IS NULL OR (started_at, run_id) < (@after_at, @after_id))
            ORDER BY started_at DESC, run_id DESC
            LIMIT @take
            """);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = Db(status) });
        command.Parameters.Add(new NpgsqlParameter("after_at", NpgsqlDbType.TimestampTz) { Value = after is { } a ? new DateTime(a.Ticks, DateTimeKind.Utc) : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("after_id", NpgsqlDbType.Uuid) { Value = after is { } b ? b.Id : DBNull.Value });
        command.Parameters.AddWithValue("take", take);
        var rows = new List<RunRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new RunRow
            {
                RunId = reader.GetGuid(0),
                Status = reader.GetString(1),
                DryRun = reader.GetBoolean(2),
                CaseId = reader.IsDBNull(3) ? null : reader.GetGuid(3),
                StartedAt = Instant.FromUtcDateTime(reader.GetFieldValue<DateTime>(4)),
                Modules = reader.GetInt32(5),
                Erased = reader.GetInt32(6),
                Anonymised = reader.GetInt32(7),
                Restricted = reader.GetInt32(8),
                NotHeld = reader.GetInt32(9),
                NotBuilt = reader.GetInt32(10),
                TriggeredBy = reader.GetString(11),
            });
        }

        return rows;
    }

    private static DatasetRow ReadDataset(NpgsqlDataReader reader) => new()
    {
        DatasetId = reader.GetGuid(0),
        LegalEntity = reader.GetString(1),
        Module = reader.GetString(2),
        RecordClass = reader.GetString(3),
        Description = reader.IsDBNull(4) ? null : reader.GetString(4),
        PersonalData = reader.GetBoolean(5),
        RcCode = reader.IsDBNull(6) ? null : reader.GetString(6),
        Jurisdiction = reader.IsDBNull(7) ? null : reader.GetString(7),
        RetentionPeriod = reader.IsDBNull(8) ? null : reader.GetString(8),
        LegalStatus = reader.GetString(9),
        RegisteredBy = reader.GetString(10),
        RegisteredAt = Instant.FromUtcDateTime(reader.GetFieldValue<DateTime>(11)),
    };

    private static HoldRow ReadHold(NpgsqlDataReader reader) => new()
    {
        HoldId = reader.GetGuid(0),
        LegalEntity = reader.GetString(1),
        PartyId = reader.IsDBNull(2) ? null : reader.GetGuid(2),
        ObjectType = reader.IsDBNull(3) ? null : reader.GetString(3),
        ObjectId = reader.IsDBNull(4) ? null : reader.GetString(4),
        Reason = reader.GetString(5),
        CaseReference = reader.IsDBNull(6) ? null : reader.GetString(6),
        Status = reader.GetString(7),
        AppliedBy = reader.GetString(8),
        AppliedAt = Instant.FromUtcDateTime(reader.GetFieldValue<DateTime>(9)),
        ReleasedBy = reader.IsDBNull(10) ? null : reader.GetString(10),
        ReleasedAt = reader.IsDBNull(11) ? null : Instant.FromUtcDateTime(reader.GetFieldValue<DateTime>(11)),
        ReleaseReason = reader.IsDBNull(12) ? null : reader.GetString(12),
    };
}
