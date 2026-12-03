using System.Text.Json;
using CoreIns.SharedKernel;
using Npgsql;

namespace CoreIns.Platform.MigrationImport;

/// <summary>The legacy cross-reference kinds of the PLT imports (<c>plt.migration_xref.kind</c>).</summary>
internal static class ImportKinds
{
    public const string Users = "Users";
    public const string RoleAssignments = "RoleAssignments";
    public const string AuthorityGrants = "AuthorityGrants";
    public const string IdentityInvitations = "IdentityInvitations";
}

/// <summary>A <c>plt.migration_xref</c> row: one imported legacy record, the core id it became and where it stands.</summary>
internal sealed record XrefRow(string Kind, string LegacyKey, Guid BatchId, Guid CoreId, string Status, Guid? ApprovalRequestId, string ContentHash);

/// <summary>SQL of the migration imports (BO-PLT-11). Every statement is scoped to a legal entity; nothing is ever deleted.</summary>
internal static class ImportStore
{
    public const string Loaded = "Loaded";
    public const string PendingApproval = "PendingApproval";

    public static async Task<XrefRow?> FindXrefAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, string kind, string legacyKey, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT kind, legacy_key, batch_id, core_id, status, approval_request_id, content_hash FROM plt.migration_xref WHERE legal_entity = @le AND kind = @kind AND legacy_key = @key",
            connection, transaction);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("key", legacyKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new XrefRow(reader.GetString(0), reader.GetString(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.GetString(6))
            : null;
    }

    /// <summary>Inserts the entry; false when the legacy key already has one (a concurrent import won).</summary>
    public static async Task<bool> TryInsertXrefAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, XrefRow row, Instant now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO plt.migration_xref (legal_entity, kind, legacy_key, batch_id, core_id, status, approval_request_id, content_hash, created_at, updated_at)
            VALUES (@le, @kind, @key, @batch, @core, @status, @approval, @hash, @now, @now)
            ON CONFLICT DO NOTHING
            """,
            connection, transaction);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("kind", row.Kind);
        command.Parameters.AddWithValue("key", row.LegacyKey);
        command.Parameters.AddWithValue("batch", row.BatchId);
        command.Parameters.AddWithValue("core", row.CoreId);
        command.Parameters.AddWithValue("status", row.Status);
        command.Parameters.AddWithValue("approval", (object?)row.ApprovalRequestId ?? DBNull.Value);
        command.Parameters.AddWithValue("hash", row.ContentHash);
        command.Parameters.AddWithValue("now", now.ToUtcDateTime());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public static async Task UpdateXrefAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, string kind, string legacyKey, string status, Guid coreId, Guid? approvalRequestId,
        string contentHash, Instant now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            UPDATE plt.migration_xref SET status = @status, core_id = @core, approval_request_id = @approval, content_hash = @hash, updated_at = @now
            WHERE legal_entity = @le AND kind = @kind AND legacy_key = @key
            """,
            connection, transaction);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("key", legacyKey);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("core", coreId);
        command.Parameters.AddWithValue("approval", (object?)approvalRequestId ?? DBNull.Value);
        command.Parameters.AddWithValue("hash", contentHash);
        command.Parameters.AddWithValue("now", now.ToUtcDateTime());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>SHA-256 of the canonical JSON of one record: the content the xref entry was made for.</summary>
    public static string ContentHash(JsonElement record) => CoreIns.SharedKernel.Json.CanonicalJson.Hash(record.GetRawText()).Value;
}
