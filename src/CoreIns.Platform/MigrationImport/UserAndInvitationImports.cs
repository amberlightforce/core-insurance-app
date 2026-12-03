using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Identity;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CoreIns.Platform.MigrationImport;

/// <summary><c>plt.Import.users</c>.</summary>
internal sealed record ImportUsers(ImportUsersRequest Request) : ICommand<ImportUsersResponse>, IImportCommand
{
    public Guid? BatchId => Request?.BatchId;

    public int RecordCount => Request?.Records is { ValueKind: JsonValueKind.Array } a ? a.GetArrayLength() : 0;
}

/// <summary><c>plt.Import.identityInvitations</c>.</summary>
internal sealed record ImportIdentityInvitations(ImportIdentityInvitationsRequest Request) : ICommand<ImportIdentityInvitationsResponse>, IImportCommand
{
    public Guid? BatchId => Request?.BatchId;

    public int RecordCount => Request?.Records is { ValueKind: JsonValueKind.Array } a ? a.GetArrayLength() : 0;
}

/// <summary>Settings of the imported identity invitations (<c>Platform:Imports</c>).</summary>
public sealed class ImportOptions
{
    /// <summary>Configuration section.</summary>
    public const string Section = "Platform:Imports";

    /// <summary>Days an invitation stays usable before it expires (REQ-PLT-349).</summary>
    public int InvitationExpiryDays { get; set; } = 90;
}

/// <summary>
/// <c>plt.Import.users</c> (REQ-PLT-346): staff exceptions, intermediary users and service identities enter the directory as <c>Invited</c>, never
/// with a credential, and each legacy key is recorded in the legacy-to-core cross-reference. Importing the same legacy key again is a
/// Skipped-duplicate. The user becomes Active when the person first signs in with the pre-linked Entra identity.
/// TODO(hardening): an entry without an Entra object id carries the placeholder <c>invited:&lt;legacyKey&gt;</c>; linking it to the real identity at
/// first sign-in (by verified e-mail) is not built.
/// </summary>
internal sealed class ImportUsersHandler(DbSession session, RequestContext context, IClock clock) : ICommandHandler<ImportUsers, ImportUsersResponse>
{
    public async Task<Result<ImportUsersResponse>> HandleAsync(ImportUsers command, CancellationToken cancellationToken)
    {
        var records = ImportSupport.Records(command.Request.BatchId, command.Request.Records);
        if (records.IsFailure)
        {
            return records.Error;
        }

        context.Origin = EventOrigin.Migration;
        var batchId = command.Request.BatchId!.Value;
        var legalEntity = ImportSupport.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var outcomes = await ImportSupport.RunAsync(records.Value, (key, record) => ImportOneAsync(connection, legalEntity, batchId, key, record, cancellationToken)).ConfigureAwait(false);
        return new ImportUsersResponse { PerRecordOutcomes = ImportSupport.OutcomesJson(outcomes), LegacyXrefEntries = ImportSupport.XrefJson(ImportKinds.Users, outcomes) };
    }

    private async Task<RecordOutcome> ImportOneAsync(NpgsqlConnection connection, string legalEntity, Guid batchId, string key, JsonElement record, CancellationToken cancellationToken)
    {
        var transaction = session.Transaction;
        var existing = await ImportStore.FindXrefAsync(connection, transaction, legalEntity, ImportKinds.Users, key, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return new RecordOutcome(key, ImportOutcomes.SkippedDuplicate, existing.CoreId);
        }

        if (ImportSupport.CredentialField(record) is { } field)
        {
            return RecordOutcome.Rejected(key, ImportErrors.Credential, $"The field '{field}' looks like a credential; credentials are never migrated.");
        }

        var name = ImportSupport.Text(record, "displayName");
        var email = ImportSupport.Text(record, "email");
        var language = ImportSupport.Text(record, "language") ?? "el";
        var oid = ImportSupport.Text(record, "entraOid") ?? $"invited:{key}";
        if (name is not { Length: >= 1 and <= 200 })
        {
            return RecordOutcome.Rejected(key, PlatformErrors.Validation, "displayName is required (1 to 200 characters).");
        }

        if (email is not null && (email.Length > 320 || !email.Contains('@', StringComparison.Ordinal)))
        {
            return RecordOutcome.Rejected(key, PlatformErrors.Validation, "email is not an e-mail address.");
        }

        if (language is not ("el" or "en") || oid.Length > 200)
        {
            return RecordOutcome.Rejected(key, PlatformErrors.Validation, "language is el or en; entraOid is at most 200 characters.");
        }

        var now = clock.Now;
        var row = new UserRow
        {
            UserId = Guid.CreateVersion7(), LegalEntity = legalEntity, EntraOid = oid, DisplayName = name, Email = email, Language = language,
            Status = UserDirectoryStore.Invited, CreatedBy = context.Actor.Id, CreatedAt = now, UpdatedAt = now,
        };
        if (!await UserDirectoryStore.TryInsertAsync(connection, transaction, row, cancellationToken).ConfigureAwait(false))
        {
            return RecordOutcome.Rejected(key, UserErrors.Exists, "A directory entry for this Entra identity already exists.");
        }

        if (!await ImportStore.TryInsertXrefAsync(
                connection, transaction, legalEntity, new XrefRow(ImportKinds.Users, key, batchId, row.UserId, ImportStore.Loaded, null, ImportStore.ContentHash(record)), now, cancellationToken).ConfigureAwait(false))
        {
            return new RecordOutcome(key, ImportOutcomes.SkippedDuplicate);
        }

        return new RecordOutcome(key, ImportOutcomes.Loaded, row.UserId);
    }
}

/// <summary>
/// <c>plt.Import.identityInvitations</c> (REQ-PLT-349): pre-links a future external user to a party or intermediary (verified contact point,
/// population, scope) and puts it in a sending wave. Invitations stay <c>Pending</c>; sending in paced waves is the migration plan's job.
/// The contact point is kept as a hash and a masked form only.
/// TODO(hardening): the sender needs the real contact: store it field-encrypted (D-SL2-10) when the sender is built; verify the party
/// through the PTY contract; pace the waves (REQ-PLT-349 acceptance) and expire unused invitations with a job.
/// </summary>
internal sealed class ImportIdentityInvitationsHandler(DbSession session, RequestContext context, IClock clock, IOptions<ImportOptions> options)
    : ICommandHandler<ImportIdentityInvitations, ImportIdentityInvitationsResponse>
{
    public async Task<Result<ImportIdentityInvitationsResponse>> HandleAsync(ImportIdentityInvitations command, CancellationToken cancellationToken)
    {
        var records = ImportSupport.Records(command.Request.BatchId, command.Request.Records);
        if (records.IsFailure)
        {
            return records.Error;
        }

        context.Origin = EventOrigin.Migration;
        var batchId = command.Request.BatchId!.Value;
        var legalEntity = ImportSupport.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var outcomes = await ImportSupport.RunAsync(records.Value, (key, record) => ImportOneAsync(connection, legalEntity, batchId, key, record, cancellationToken)).ConfigureAwait(false);
        return new ImportIdentityInvitationsResponse
        {
            PerRecordOutcomes = ImportSupport.OutcomesJson(outcomes), LegacyXrefEntries = ImportSupport.XrefJson(ImportKinds.IdentityInvitations, outcomes),
        };
    }

    private async Task<RecordOutcome> ImportOneAsync(NpgsqlConnection connection, string legalEntity, Guid batchId, string key, JsonElement record, CancellationToken cancellationToken)
    {
        var transaction = session.Transaction;
        var existing = await ImportStore.FindXrefAsync(connection, transaction, legalEntity, ImportKinds.IdentityInvitations, key, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return new RecordOutcome(key, ImportOutcomes.SkippedDuplicate, existing.CoreId);
        }

        var partyId = ImportSupport.Text(record, "partyId");
        var partyKind = ImportSupport.Text(record, "partyKind")?.ToUpperInvariant();
        var contactKind = ImportSupport.Text(record, "contactKind")?.ToUpperInvariant();
        var contact = ImportSupport.Text(record, "contact");
        var population = ImportSupport.Text(record, "population");
        var scope = ImportSupport.Text(record, "scope");
        var wave = 1;
        if (record.TryGetProperty("wave", out var waveElement) && !(waveElement.ValueKind == JsonValueKind.Number && waveElement.TryGetInt32(out wave) && wave >= 1))
        {
            return RecordOutcome.Rejected(key, PlatformErrors.Validation, "wave is a number of 1 or more.");
        }

        if (partyId is not { Length: >= 1 and <= 64 } || partyKind is not ("PARTY" or "INTERMEDIARY") || contactKind is not ("EMAIL" or "PHONE")
            || contact is not { Length: >= 3 and <= 320 } || population is not { Length: >= 1 and <= 64 } || scope is { Length: > 128 })
        {
            return RecordOutcome.Rejected(key, PlatformErrors.Validation, "An invitation needs partyId, partyKind (PARTY|INTERMEDIARY), contactKind (EMAIL|PHONE), contact, population and a valid scope.");
        }

        // The contact point must be verified in the legacy system: an unverified address never receives a pre-linked invitation.
        if (!(record.TryGetProperty("contactVerified", out var verified) && verified.ValueKind == JsonValueKind.True))
        {
            return RecordOutcome.Rejected(key, PlatformErrors.Validation, "contactVerified must be true: only a verified contact point is invited.");
        }

        var now = clock.Now;
        var invitationId = Guid.CreateVersion7();
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO plt.identity_invitation (invitation_id, legal_entity, batch_id, legacy_key, party_id, party_kind, contact_kind, contact_hash, contact_masked,
              population, scope, wave, status, expires_at, created_by, created_at)
            VALUES (@id, @le, @batch, @key, @party, @pkind, @ckind, @hash, @masked, @pop, @scope, @wave, 'Pending', @expires, @by, @now)
            ON CONFLICT DO NOTHING
            """,
            connection, transaction))
        {
            insert.Parameters.AddWithValue("id", invitationId);
            insert.Parameters.AddWithValue("le", legalEntity);
            insert.Parameters.AddWithValue("batch", batchId);
            insert.Parameters.AddWithValue("key", key);
            insert.Parameters.AddWithValue("party", partyId);
            insert.Parameters.AddWithValue("pkind", partyKind);
            insert.Parameters.AddWithValue("ckind", contactKind);
            insert.Parameters.AddWithValue("hash", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(contact.ToLowerInvariant()))));
            insert.Parameters.AddWithValue("masked", Mask(contact));
            insert.Parameters.AddWithValue("pop", population);
            insert.Parameters.AddWithValue("scope", (object?)scope ?? DBNull.Value);
            insert.Parameters.AddWithValue("wave", wave);
            insert.Parameters.AddWithValue("expires", now.ToUtcDateTime().AddTicks(TimeSpan.TicksPerDay * options.Value.InvitationExpiryDays));
            insert.Parameters.AddWithValue("by", context.Actor.Id);
            insert.Parameters.AddWithValue("now", now.ToUtcDateTime());
            if (await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                return new RecordOutcome(key, ImportOutcomes.SkippedDuplicate);
            }
        }

        await ImportStore.TryInsertXrefAsync(
            connection, transaction, legalEntity, new XrefRow(ImportKinds.IdentityInvitations, key, batchId, invitationId, ImportStore.Loaded, null, ImportStore.ContentHash(record)), now, cancellationToken)
            .ConfigureAwait(false);
        return new RecordOutcome(key, ImportOutcomes.Loaded, invitationId);
    }

    /// <summary>The last two characters (and the domain of an address) are kept so a person can recognise their own contact.</summary>
    private static string Mask(string contact)
    {
        var at = contact.IndexOf('@', StringComparison.Ordinal);
        return at > 0 ? string.Create(CultureInfo.InvariantCulture, $"{contact[0]}***{contact[at..]}") : string.Create(CultureInfo.InvariantCulture, $"***{contact[^2..]}");
    }
}
