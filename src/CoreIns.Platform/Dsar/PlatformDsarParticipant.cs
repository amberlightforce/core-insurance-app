using System.Globalization;
using System.Text.Json;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel.Dsar;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;

namespace CoreIns.Platform.Dsar;

/// <summary>
/// PLT's part in a data-subject request (D-SL6-07). The platform keeps append-only audit entries, the event outbox and
/// approvals: none of them is erasable, and none is keyed by data subject. They are reported RESTRICTED with retention end
/// UNSET_F404 (fail closed) so PLT never shows as NOT_BUILT. A user directory entry found by email or Entra object id is exported, or anonymised on erasure. This is the one participant allowed outside a module project.
/// </summary>
public sealed class PlatformDsarParticipant(IServiceScopeFactory scopes) : IDsarParticipant
{
    internal static readonly string[] Classes = ["AUDIT_LOG", "EVENT_OUTBOX", "APPROVALS"];

    private const string Basis = "Retention of audit, outbox and approval records (GDPR Art. 17(3)(b); retention period unset, F-404)";

    /// <inheritdoc />
    public string Module => "PLT";

    /// <inheritdoc />
    public async Task<DsarModuleResult> ExportAsync(SubjectRef subject, DsarContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);

        // Audit entries that name the subject through their business keys (partyId) or as the audited object. Metadata only: the
        // field-level changes are redacted for personal data and other actors' identities are left out. Read in keyset pages.
        await using var scope = scopes.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<DbSession>();
        var connection = await session.OpenConnectionAsync(ct).ConfigureAwait(false);
        var party = subject.PartyId.Value.ToString("D", CultureInfo.InvariantCulture);
        var rows = new List<string>();
        DateTime? afterAt = null;
        Guid? afterId = null;
        var truncated = false;
        while (true)
        {
            await using var command = new NpgsqlCommand(
                "SELECT occurred_at, audit_id, to_jsonb(t)::text FROM (" +
                "SELECT audit_id, occurred_at, operation, outcome, object_module, object_type, object_id, object_number, reason " +
                "FROM plt.audit_event WHERE (business_keys ->> 'partyId' = @p OR (object_type = 'Party' AND object_id = @p)) " +
                "AND (@at::timestamptz IS NULL OR (occurred_at, audit_id) > (@at, @id)) " +
                "ORDER BY occurred_at, audit_id LIMIT @take) t ORDER BY occurred_at, audit_id", connection, session.Transaction);
            command.Parameters.AddWithValue("p", NpgsqlDbType.Text, party);
            command.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = afterAt is { } a ? a : DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = afterId is { } i ? i : DBNull.Value });
            command.Parameters.AddWithValue("take", PageSize);
            var page = 0;
            await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    afterAt = reader.GetFieldValue<DateTime>(0);
                    afterId = reader.GetGuid(1);
                    rows.Add(reader.GetString(2));
                    page++;
                }
            }

            if (page < PageSize)
            {
                break;
            }

            if (rows.Count >= MaxAuditRows)
            {
                truncated = true;
                break;
            }
        }

        var count = (long)rows.Count;
        var users = await ExportUsersAsync(scope.ServiceProvider.GetRequiredService<NpgsqlDataSource>(), subject, ct).ConfigureAwait(false);
        using var auditJson = JsonDocument.Parse("[" + string.Join(',', rows) + "]");
        using var usersJson = JsonDocument.Parse(users.Json);
        // TODO(hardening): outbox and approval records are not keyed by party and are not exported; stream the audit export instead of buffering.
        var payload = JsonSerializer.Serialize(new
        {
            module = Module,
            auditLog = auditJson.RootElement,
            auditTruncated = truncated,
            userProfiles = usersJson.RootElement,
            note = "Outbox and approval records are not keyed by data subject.",
        });
        var outcomes = Restricted(null, true)
            .Select(o => o.RecordClass == "AUDIT_LOG" ? o with { RecordCount = (int)count } : o)
            .ToList();
        outcomes.AddRange(UserOutcomes(subject, users.Profiles, users.Assignments, exported: true));
        return new DsarModuleResult(Module, outcomes, payload);
    }

    /// <inheritdoc />
    public Task<DsarModuleResult> RestrictAsync(SubjectRef subject, string reason, string legalBasis, DateOnly? retentionEnd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return Task.FromResult(new DsarModuleResult(Module, Restricted(retentionEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), false)));
    }

    /// <inheritdoc />
    public async Task<DsarModuleResult> EraseAsync(SubjectRef subject, DsarContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var outcomes = Restricted(null, false).Select(o => o with { Detail = DsarRetentionPolicy.NotErasedDetail(Basis) }).ToList();

        // The user directory entry of the subject (found by email or Entra object id) is anonymised and its role assignments are
        // revoked; the rows stay (audit and role history are retained). Never a hard delete (BO-PLT-07).
        if (HasUserIdentifier(subject))
        {
            await using var scope = scopes.CreateAsyncScope();
            var (profiles, assignments) = await AnonymiseUsersAsync(scope.ServiceProvider.GetRequiredService<NpgsqlDataSource>(), subject, ct).ConfigureAwait(false);
            outcomes.AddRange(UserOutcomes(subject, profiles, assignments, exported: false));
        }

        return new DsarModuleResult(Module, outcomes);
    }

    private const int PageSize = 2000;
    private const int MaxAuditRows = 100_000;

    private static bool HasUserIdentifier(SubjectRef subject) => Identifiers(subject, "email").Length > 0 || Identifiers(subject, "entraOid").Length > 0;

    private static string[] Identifiers(SubjectRef subject, string kind) =>
        subject.KnownIdentifiers.TryGetValue(kind, out var values) ? [.. values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim())] : [];

    private static IEnumerable<DsarRecordOutcome> UserOutcomes(SubjectRef subject, int profiles, int assignments, bool exported)
    {
        if (!HasUserIdentifier(subject))
        {
            yield break;
        }

        if (profiles == 0)
        {
            yield return DsarRecordOutcome.NotHeld("USER_PROFILE");
            yield break;
        }

        yield return exported
            ? DsarRecordOutcome.Restricted("USER_PROFILE", Basis, profiles) with { Detail = "exported" }
            : new DsarRecordOutcome("USER_PROFILE", DsarOutcomeKind.Anonymised, profiles);
        yield return DsarRecordOutcome.Restricted("ROLE_ASSIGNMENT", "Role history is retained for audit", assignments) with { Detail = exported ? "exported" : "revoked, kept for audit" };
    }

    private static async Task<(string Json, int Profiles, int Assignments)> ExportUsersAsync(NpgsqlDataSource dataSource, SubjectRef subject, CancellationToken ct)
    {
        if (!HasUserIdentifier(subject))
        {
            return ("[]", 0, 0);
        }

        await using var command = dataSource.CreateCommand(
            """
            SELECT COALESCE(jsonb_agg(jsonb_build_object(
                     'userId', u.user_id, 'displayName', u.display_name, 'email', u.email, 'language', u.language, 'status', u.status,
                     'createdAt', u.created_at, 'lastSeenAt', u.last_seen_at,
                     'roleAssignments', (SELECT COALESCE(jsonb_agg(jsonb_build_object('role', a.role, 'scope', a.scope, 'status', a.status, 'grantedAt', a.granted_at, 'revokedAt', a.revoked_at)), '[]'::jsonb)
                                         FROM plt.role_assignment a WHERE a.user_id = u.user_id))), '[]'::jsonb)::text,
                   count(*)::int,
                   COALESCE(sum((SELECT count(*) FROM plt.role_assignment a WHERE a.user_id = u.user_id)), 0)::int
            FROM plt.user_profile u WHERE lower(u.email) = ANY(@emails) OR u.entra_oid = ANY(@oids)
            """);
        AddUserParameters(command, subject);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return (reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    private static async Task<(int Profiles, int Assignments)> AnonymiseUsersAsync(NpgsqlDataSource dataSource, SubjectRef subject, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            WITH hit AS (SELECT user_id FROM plt.user_profile WHERE lower(email) = ANY(@emails) OR entra_oid = ANY(@oids)),
                 counted AS (SELECT count(*)::int AS n FROM plt.role_assignment WHERE user_id IN (SELECT user_id FROM hit)),
                 revoked AS (
                   UPDATE plt.role_assignment SET status = 'Revoked', revoked_at = now(), revoked_by = 'dsar', revoke_reason = 'Data-subject erasure'
                   WHERE user_id IN (SELECT user_id FROM hit) AND status = 'Active' RETURNING 1),
                 anon AS (
                   UPDATE plt.user_profile SET display_name = 'Erased user', email = NULL, entra_oid = 'erased:' || user_id::text, status = 'Disabled',
                          status_reason = 'Data-subject erasure', updated_at = now()
                   WHERE user_id IN (SELECT user_id FROM hit) RETURNING 1)
            SELECT (SELECT count(*) FROM anon)::int, (SELECT n FROM counted)
            """,
            connection, transaction);
        AddUserParameters(command, subject);
        int profiles;
        int assignments;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            await reader.ReadAsync(ct).ConfigureAwait(false);
            profiles = reader.GetInt32(0);
            assignments = reader.GetInt32(1);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return (profiles, assignments);
    }

    private static void AddUserParameters(NpgsqlCommand command, SubjectRef subject)
    {
        command.Parameters.Add(new NpgsqlParameter("emails", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = Identifiers(subject, "email").Select(e => e.ToLowerInvariant()).ToArray() });
        command.Parameters.Add(new NpgsqlParameter("oids", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = Identifiers(subject, "entraOid") });
    }

    private static List<DsarRecordOutcome> Restricted(string? retentionEnd, bool exported) =>
        [.. Classes.Select(c => DsarRecordOutcome.Restricted(c, Basis, 0, retentionEnd) with { Detail = exported ? "exported" : null })];
}
