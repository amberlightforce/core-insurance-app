using CoreIns.Platform.Contracts.Api;
using CoreIns.SharedKernel;
using Npgsql;
using NpgsqlTypes;

namespace CoreIns.Platform.Identity;

/// <summary>A <c>plt.external_user</c> row.</summary>
internal sealed record ExternalUserRow
{
    public required Guid ExternalUserId { get; init; }
    public required string LegalEntity { get; init; }
    public required string ExternalOid { get; init; }
    public string? DisplayName { get; init; }
    public required string Status { get; init; }
    public required Instant CreatedAt { get; init; }
    public required Instant UpdatedAt { get; init; }

    public ExternalUserView ToView(IReadOnlyList<ExternalUserLinkView> links) => new()
    {
        ExternalUserId = ExternalUserId,
        Status = Status == "Disabled" ? ExternalUserStatus.Disabled : ExternalUserStatus.Active,
        DisplayName = DisplayName,
        Links = links,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
    };
}

/// <summary>A <c>plt.external_invitation</c> row.</summary>
internal sealed record InvitationRow
{
    public required Guid InvitationId { get; init; }
    public required string LegalEntity { get; init; }
    public required string Kind { get; init; }
    public required string CodeHash { get; init; }
    public string? PartyRef { get; init; }
    public string? IntermediaryRef { get; init; }
    public string? ContactPoint { get; init; }
    public required string[] Roles { get; init; }
    public string? Scope { get; init; }
    public Guid? ExternalUserId { get; init; }
    public string? Reason { get; init; }
    public required string Status { get; init; }
    public required string CreatedBy { get; init; }
    public required Instant CreatedAt { get; init; }
    public required Instant ExpiresAt { get; init; }
    public Instant? RedeemedAt { get; init; }

    public ExternalInvitationView ToView(Instant now) => new()
    {
        InvitationId = InvitationId,
        Kind = Kind == "Recover" ? ExternalInvitationKind.Recover : ExternalInvitationKind.Register,
        Status = Status == "Redeemed" ? ExternalInvitationStatus.Redeemed : ExpiresAt <= now ? ExternalInvitationStatus.Expired : ExternalInvitationStatus.Pending,
        PartyRef = PartyRef,
        IntermediaryRef = IntermediaryRef,
        ContactPointMasked = Mask(ContactPoint),
        Roles = Roles,
        Scope = Scope,
        ExternalUserId = ExternalUserId,
        CreatedBy = CreatedBy,
        CreatedAt = CreatedAt,
        ExpiresAt = ExpiresAt,
        RedeemedAt = RedeemedAt,
    };

    /// <summary><c>j***@example.com</c>: the first character and the domain only.</summary>
    internal static string? Mask(string? contactPoint)
    {
        if (string.IsNullOrEmpty(contactPoint))
        {
            return null;
        }

        var at = contactPoint.IndexOf('@', StringComparison.Ordinal);
        return at > 0 ? contactPoint[0] + "***" + contactPoint[at..] : contactPoint[0] + "***";
    }
}

/// <summary>A <c>plt.external_user_link</c> row.</summary>
internal sealed record LinkRow
{
    public required Guid LinkId { get; init; }
    public required Guid ExternalUserId { get; init; }
    public string? PartyRef { get; init; }
    public string? IntermediaryRef { get; init; }
    public required string[] Roles { get; init; }
    public string? Scope { get; init; }
    public required Guid InvitationId { get; init; }
    public required Instant LinkedAt { get; init; }

    public ExternalUserLinkView ToView() => new()
    {
        LinkId = LinkId,
        PartyRef = PartyRef,
        IntermediaryRef = IntermediaryRef,
        Roles = Roles,
        Scope = Scope,
        InvitationId = InvitationId,
        LinkedAt = LinkedAt,
    };
}

/// <summary>A <c>plt.privileged_access</c> row.</summary>
internal sealed record PrivilegedAccessRow
{
    public required Guid AccessId { get; init; }
    public required string LegalEntity { get; init; }
    public required string Role { get; init; }
    public required string Reason { get; init; }
    public required int DurationMinutes { get; init; }
    public required string Status { get; init; }
    public required string RequestedBy { get; init; }
    public required Instant RequestedAt { get; init; }
    public string? ApprovedBy { get; init; }
    public Instant? ApprovedAt { get; init; }
    public Instant? StartsAt { get; init; }
    public Instant? ExpiresAt { get; init; }
    public Instant? EndedAt { get; init; }
    public string? EndedBy { get; init; }
    public string? EndReason { get; init; }
    public required int UseCount { get; init; }

    public PrivilegedAccessView ToView() => new()
    {
        AccessId = AccessId,
        Role = Role,
        Status = Enum.Parse<PrivilegedAccessStatus>(Status),
        Reason = Reason,
        DurationMinutes = DurationMinutes,
        RequestedBy = RequestedBy,
        RequestedAt = RequestedAt,
        ApprovedBy = ApprovedBy,
        ApprovedAt = ApprovedAt,
        StartsAt = StartsAt,
        ExpiresAt = ExpiresAt,
        EndedAt = EndedAt,
        EndedBy = EndedBy,
        EndReason = EndReason,
        UseCount = UseCount,
    };
}

/// <summary>An active delegation with the subject's directory facts, as the delegation middleware needs it.</summary>
internal sealed record DelegationRow(Guid DelegationId, string ClientId, Guid SubjectUserId, string SubjectOid, string SubjectStatus, string[] Scopes, Instant IssuedAt, Instant ExpiresAt)
{
    public AgentDelegationView ToView() => new()
    {
        DelegationId = DelegationId,
        ClientId = ClientId,
        SubjectUserId = SubjectUserId,
        Scopes = Scopes,
        IssuedAt = IssuedAt,
        ExpiresAt = ExpiresAt,
    };
}

/// <summary>SQL of external users, privileged access and agent delegation. Every statement is scoped to a legal entity.</summary>
internal static class IdentityAccessStore
{
    private const string ExternalUserColumns = "external_user_id, legal_entity, external_oid, display_name, status, created_at, updated_at";

    private const string InvitationColumns =
        "invitation_id, legal_entity, kind, code_hash, party_ref, intermediary_ref, contact_point, roles, scope, external_user_id, reason, status, created_by, created_at, expires_at, redeemed_at";

    private const string LinkColumns = "link_id, external_user_id, party_ref, intermediary_ref, roles, scope, invitation_id, linked_at";

    private const string AccessColumns =
        "access_id, legal_entity, role, reason, duration_minutes, status, requested_by, requested_at, approved_by, approved_at, starts_at, expires_at, ended_at, ended_by, end_reason, use_count";

    private static Instant At(NpgsqlDataReader reader, int ordinal) => Instant.FromUtcDateTime(reader.GetFieldValue<DateTime>(ordinal));

    private static Instant? AtOrNull(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : At(reader, ordinal);

    private static string? TextOrNull(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static object Db(string? value) => value ?? (object)DBNull.Value;

    private static object Db(Guid? value) => value is { } id ? id : DBNull.Value;

    // ---- external users ----

    public static async Task<ExternalUserRow?> FindExternalByOidAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, string oid, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"SELECT {ExternalUserColumns} FROM plt.external_user WHERE legal_entity = @le AND external_oid = @oid", connection, transaction);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("oid", oid);
        return await ReadExternalAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<ExternalUserRow?> FindExternalAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, Guid id, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"SELECT {ExternalUserColumns} FROM plt.external_user WHERE legal_entity = @le AND external_user_id = @id", connection, transaction);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("id", id);
        return await ReadExternalAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ExternalUserRow?> ReadExternalAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new ExternalUserRow
            {
                ExternalUserId = reader.GetGuid(0),
                LegalEntity = reader.GetString(1),
                ExternalOid = reader.GetString(2),
                DisplayName = TextOrNull(reader, 3),
                Status = reader.GetString(4),
                CreatedAt = At(reader, 5),
                UpdatedAt = At(reader, 6),
            }
            : null;
    }

    public static async Task<bool> TryInsertExternalAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, ExternalUserRow row, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO plt.external_user (external_user_id, legal_entity, external_oid, display_name, status, created_at, updated_at)
            VALUES (@id, @le, @oid, @name, @status, @now, @now)
            ON CONFLICT (legal_entity, external_oid) DO NOTHING
            """,
            connection, transaction);
        command.Parameters.AddWithValue("id", row.ExternalUserId);
        command.Parameters.AddWithValue("le", row.LegalEntity);
        command.Parameters.AddWithValue("oid", row.ExternalOid);
        command.Parameters.AddWithValue("name", Db(row.DisplayName));
        command.Parameters.AddWithValue("status", row.Status);
        command.Parameters.AddWithValue("now", row.CreatedAt.ToUtcDateTime());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <summary>Rebinds the external user to a new identity; false when the user is not active or the new identity already belongs to another external user.</summary>
    public static async Task<bool> TryRebindAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid id, string newOid, Instant now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            UPDATE plt.external_user SET external_oid = @oid, updated_at = @now
            WHERE external_user_id = @id AND status = 'Active'
              AND NOT EXISTS (SELECT 1 FROM plt.external_user o WHERE o.legal_entity = plt.external_user.legal_entity AND o.external_oid = @oid)
            """,
            connection, transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("oid", newOid);
        command.Parameters.AddWithValue("now", now.ToUtcDateTime());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public static async Task<IReadOnlyList<LinkRow>> LinksOfAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid externalUserId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"SELECT {LinkColumns} FROM plt.external_user_link WHERE external_user_id = @id ORDER BY linked_at, link_id", connection, transaction);
        command.Parameters.AddWithValue("id", externalUserId);
        var rows = new List<LinkRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new LinkRow
            {
                LinkId = reader.GetGuid(0),
                ExternalUserId = reader.GetGuid(1),
                PartyRef = TextOrNull(reader, 2),
                IntermediaryRef = TextOrNull(reader, 3),
                Roles = reader.GetFieldValue<string[]>(4),
                Scope = TextOrNull(reader, 5),
                InvitationId = reader.GetGuid(6),
                LinkedAt = At(reader, 7),
            });
        }

        return rows;
    }

    public static async Task InsertLinkAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, LinkRow row, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "INSERT INTO plt.external_user_link (link_id, external_user_id, party_ref, intermediary_ref, roles, scope, invitation_id, linked_at) VALUES (@id, @user, @party, @intermediary, @roles, @scope, @invitation, @now)",
            connection, transaction);
        command.Parameters.AddWithValue("id", row.LinkId);
        command.Parameters.AddWithValue("user", row.ExternalUserId);
        command.Parameters.AddWithValue("party", Db(row.PartyRef));
        command.Parameters.AddWithValue("intermediary", Db(row.IntermediaryRef));
        command.Parameters.Add(new NpgsqlParameter("roles", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = row.Roles });
        command.Parameters.AddWithValue("scope", Db(row.Scope));
        command.Parameters.AddWithValue("invitation", row.InvitationId);
        command.Parameters.AddWithValue("now", row.LinkedAt.ToUtcDateTime());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    // ---- invitations ----

    public static async Task InsertInvitationAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, InvitationRow row, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO plt.external_invitation (invitation_id, legal_entity, kind, code_hash, party_ref, intermediary_ref, contact_point, roles, scope, external_user_id, reason, status, created_by, created_at, expires_at)
            VALUES (@id, @le, @kind, @hash, @party, @intermediary, @contact, @roles, @scope, @user, @reason, 'Pending', @by, @now, @expires)
            """,
            connection, transaction);
        command.Parameters.AddWithValue("id", row.InvitationId);
        command.Parameters.AddWithValue("le", row.LegalEntity);
        command.Parameters.AddWithValue("kind", row.Kind);
        command.Parameters.AddWithValue("hash", row.CodeHash);
        command.Parameters.AddWithValue("party", Db(row.PartyRef));
        command.Parameters.AddWithValue("intermediary", Db(row.IntermediaryRef));
        command.Parameters.AddWithValue("contact", Db(row.ContactPoint));
        command.Parameters.Add(new NpgsqlParameter("roles", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = row.Roles });
        command.Parameters.AddWithValue("scope", Db(row.Scope));
        command.Parameters.AddWithValue("user", Db(row.ExternalUserId));
        command.Parameters.AddWithValue("reason", Db(row.Reason));
        command.Parameters.AddWithValue("by", row.CreatedBy);
        command.Parameters.AddWithValue("now", row.CreatedAt.ToUtcDateTime());
        command.Parameters.AddWithValue("expires", row.ExpiresAt.ToUtcDateTime());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Redeems the pending, unexpired invitation of the given kind with this code hash in one statement (the row lock makes a
    /// second redemption of the same code lose); null when there is none. The caller learns nothing about why.
    /// </summary>
    public static async Task<InvitationRow?> TryRedeemAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, string kind, string codeHash, string redeemedBy, Instant now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"""
            UPDATE plt.external_invitation SET status = 'Redeemed', redeemed_at = @now, redeemed_by = @by
            WHERE legal_entity = @le AND kind = @kind AND code_hash = @hash AND status = 'Pending' AND expires_at > @now
            RETURNING {InvitationColumns}
            """,
            connection, transaction);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("hash", codeHash);
        command.Parameters.AddWithValue("by", redeemedBy);
        command.Parameters.AddWithValue("now", now.ToUtcDateTime());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new InvitationRow
        {
            InvitationId = reader.GetGuid(0),
            LegalEntity = reader.GetString(1),
            Kind = reader.GetString(2),
            CodeHash = reader.GetString(3),
            PartyRef = TextOrNull(reader, 4),
            IntermediaryRef = TextOrNull(reader, 5),
            ContactPoint = TextOrNull(reader, 6),
            Roles = reader.GetFieldValue<string[]>(7),
            Scope = TextOrNull(reader, 8),
            ExternalUserId = reader.IsDBNull(9) ? null : reader.GetGuid(9),
            Reason = TextOrNull(reader, 10),
            Status = reader.GetString(11),
            CreatedBy = reader.GetString(12),
            CreatedAt = At(reader, 13),
            ExpiresAt = At(reader, 14),
            RedeemedAt = AtOrNull(reader, 15),
        };
    }

    // ---- privileged access ----

    private static PrivilegedAccessRow ReadAccess(NpgsqlDataReader reader) => new()
    {
        AccessId = reader.GetGuid(0),
        LegalEntity = reader.GetString(1),
        Role = reader.GetString(2),
        Reason = reader.GetString(3),
        DurationMinutes = reader.GetInt32(4),
        Status = reader.GetString(5),
        RequestedBy = reader.GetString(6),
        RequestedAt = At(reader, 7),
        ApprovedBy = TextOrNull(reader, 8),
        ApprovedAt = AtOrNull(reader, 9),
        StartsAt = AtOrNull(reader, 10),
        ExpiresAt = AtOrNull(reader, 11),
        EndedAt = AtOrNull(reader, 12),
        EndedBy = TextOrNull(reader, 13),
        EndReason = TextOrNull(reader, 14),
        UseCount = reader.GetInt32(15),
    };

    public static async Task<PrivilegedAccessRow?> FindAccessAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, Guid id, bool forUpdate, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT {AccessColumns} FROM plt.privileged_access WHERE legal_entity = @le AND access_id = @id" + (forUpdate ? " FOR UPDATE" : string.Empty), connection, transaction);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadAccess(reader) : null;
    }

    /// <summary>Inserts a request; false when the requester already has an open request or elevation for the role.</summary>
    public static async Task<bool> TryInsertAccessAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, PrivilegedAccessRow row, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO plt.privileged_access (access_id, legal_entity, role, reason, duration_minutes, status, requested_by, requested_at)
            VALUES (@id, @le, @role, @reason, @minutes, 'Requested', @by, @now)
            ON CONFLICT DO NOTHING
            """,
            connection, transaction);
        command.Parameters.AddWithValue("id", row.AccessId);
        command.Parameters.AddWithValue("le", row.LegalEntity);
        command.Parameters.AddWithValue("role", row.Role);
        command.Parameters.AddWithValue("reason", row.Reason);
        command.Parameters.AddWithValue("minutes", row.DurationMinutes);
        command.Parameters.AddWithValue("by", row.RequestedBy);
        command.Parameters.AddWithValue("now", row.RequestedAt.ToUtcDateTime());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <summary>Approves a Requested row: the window starts now and lasts the requested duration. False when the row is no longer Requested.</summary>
    public static async Task<bool> TryApproveAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid id, string approver, Instant now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            UPDATE plt.privileged_access
            SET status = 'Approved', approved_by = @by, approved_at = @now, starts_at = @now, expires_at = @now + duration_minutes * interval '1 minute'
            WHERE access_id = @id AND status = 'Requested'
            """,
            connection, transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("by", approver);
        command.Parameters.AddWithValue("now", now.ToUtcDateTime());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public static async Task<bool> TryEndAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid id, string from, string to, string endedBy, string? reason, Instant now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "UPDATE plt.privileged_access SET status = @to, ended_at = @now, ended_by = @by, end_reason = @reason WHERE access_id = @id AND status = @from",
            connection, transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("from", from);
        command.Parameters.AddWithValue("to", to);
        command.Parameters.AddWithValue("by", endedBy);
        command.Parameters.AddWithValue("reason", Db(reason));
        command.Parameters.AddWithValue("now", now.ToUtcDateTime());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <summary>The roles an identity holds through an approved elevation at <paramref name="now"/>: approved and inside [starts, expires).</summary>
    public static async Task<IReadOnlyList<(Guid AccessId, string Role)>> ActiveElevationsAsync(
        NpgsqlConnection connection, string legalEntity, string oid, Instant now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT access_id, role FROM plt.privileged_access
            WHERE legal_entity = @le AND lower(requested_by) = lower(@oid) AND status = 'Approved' AND starts_at <= @now AND expires_at > @now
            ORDER BY access_id
            """,
            connection);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("oid", oid);
        command.Parameters.AddWithValue("now", now.ToUtcDateTime());
        var rows = new List<(Guid, string)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add((reader.GetGuid(0), reader.GetString(1)));
        }

        return rows;
    }

    public static async Task NoteUseAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyCollection<Guid> accessIds, Instant now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "UPDATE plt.privileged_access SET use_count = use_count + 1, last_used_at = @now WHERE access_id = ANY(@ids) AND status = 'Approved'", connection, transaction);
        command.Parameters.AddWithValue("ids", accessIds.ToArray());
        command.Parameters.AddWithValue("now", now.ToUtcDateTime());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Approved elevations whose window elapsed and requests that waited past their time to live (locked for the sweep).</summary>
    public static async Task<IReadOnlyList<(Guid AccessId, string From, string RequestedBy, string Role, string LegalEntity)>> DueAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Instant now, Instant requestCutoff, int take, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT access_id, status, requested_by, role, legal_entity FROM plt.privileged_access
            WHERE (status = 'Approved' AND expires_at <= @now) OR (status = 'Requested' AND requested_at <= @cutoff)
            ORDER BY requested_at LIMIT @take FOR UPDATE SKIP LOCKED
            """,
            connection, transaction);
        command.Parameters.AddWithValue("now", now.ToUtcDateTime());
        command.Parameters.AddWithValue("cutoff", requestCutoff.ToUtcDateTime());
        command.Parameters.AddWithValue("take", take);
        var rows = new List<(Guid, string, string, string, string)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add((reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        }

        return rows;
    }

    // ---- agent scopes and delegations ----

    /// <summary>Records the grant; false when the client already holds the scope.</summary>
    public static async Task<bool> TryInsertScopeGrantAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, string client, string scope, string grantedBy, Instant now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "INSERT INTO plt.agent_scope_grant (grant_id, legal_entity, client_id, scope, granted_by, granted_at) VALUES (@id, @le, @client, @scope, @by, @now) ON CONFLICT DO NOTHING",
            connection, transaction);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("client", client);
        command.Parameters.AddWithValue("scope", scope);
        command.Parameters.AddWithValue("by", grantedBy);
        command.Parameters.AddWithValue("now", now.ToUtcDateTime());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public static async Task<HashSet<string>> ScopesOfClientAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, string client, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT scope FROM plt.agent_scope_grant WHERE legal_entity = @le AND client_id = @client", connection, transaction);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("client", client);
        var scopes = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            scopes.Add(reader.GetString(0));
        }

        return scopes;
    }

    public static async Task InsertDelegationAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string legalEntity, Guid id, string client, Guid subject, string[] scopes, Instant now, Instant expires, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "INSERT INTO plt.agent_delegation (delegation_id, legal_entity, client_id, subject_user_id, scopes, issued_at, expires_at) VALUES (@id, @le, @client, @subject, @scopes, @now, @expires)",
            connection, transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("client", client);
        command.Parameters.AddWithValue("subject", subject);
        command.Parameters.Add(new NpgsqlParameter("scopes", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = scopes });
        command.Parameters.AddWithValue("now", now.ToUtcDateTime());
        command.Parameters.AddWithValue("expires", expires.ToUtcDateTime());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<DelegationRow?> FindDelegationAsync(NpgsqlConnection connection, string legalEntity, Guid id, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT d.delegation_id, d.client_id, d.subject_user_id, u.entra_oid, u.status, d.scopes, d.issued_at, d.expires_at
            FROM plt.agent_delegation d JOIN plt.user_profile u ON u.user_id = d.subject_user_id
            WHERE d.legal_entity = @le AND d.delegation_id = @id
            """,
            connection);
        command.Parameters.AddWithValue("le", legalEntity);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new DelegationRow(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4), reader.GetFieldValue<string[]>(5), At(reader, 6), At(reader, 7))
            : null;
    }
}
