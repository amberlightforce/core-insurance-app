using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Platform.Authority;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Contracts.Events;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Identity;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;
using Npgsql;
using NpgsqlTypes;

namespace CoreIns.Platform.MigrationImport;

/// <summary><c>plt.Import.authorityGrants</c>.</summary>
internal sealed record ImportAuthorityGrants(ImportAuthorityGrantsRequest Request) : ICommand<ImportAuthorityGrantsResponse>, IImportCommand
{
    public Guid? BatchId => Request?.BatchId;

    public int RecordCount => Request?.Records is { ValueKind: JsonValueKind.Array } a ? a.GetArrayLength() : 0;
}

/// <summary>
/// <c>plt.Import.authorityGrants</c> (REQ-PLT-348): grants of authority types that owning modules registered, checked against the named business
/// owner of the batch (no grant above the owner's own authority, PLT-ERR-GRANT-ABOVE-OWN), staged, and made effective only as a whole after
/// one maker-checker approval bound to the content hash of the batch. Call 1 (no <c>approvalRequestId</c>) stages the batch and requests the
/// approval; call 2 (with the approval id and the same records) verifies the hash and activates the batch, publishing one
/// <c>AuthorityGrantChanged</c> per grant with origin MIGRATION. Altered records fail with PLT-ERR-APPROVAL-HASH-MISMATCH.
/// TODO(hardening): the authority check still reads only the configured grants (<c>Platform:Authority</c>); activated imported grants are
/// recorded, audited and announced but not yet consulted by <see cref="IAuthorityService"/> (it is synchronous and configuration-backed).
/// </summary>
internal sealed class ImportAuthorityGrantsHandler(
    DbSession session, RequestContext context, IClock clock, IPlatformApprovalService approvals, IAuthorityTypeRegistry registry,
    IAuthorityService authority, IUserDirectoryReader directory, IEventPublisher events)
    : ICommandHandler<ImportAuthorityGrants, ImportAuthorityGrantsResponse>
{
    public const string BatchApprovalType = "PLT.AUTHORITY_GRANT_BATCH";
    private const string PlatformAdminRole = "Platform.Admin";

    private sealed record ParsedGrant(string Type, string? Role, Guid? UserId, Instant? From, Instant? To, List<AuthorityLimit> Limits, JsonArray LimitsJson);

    public async Task<Result<ImportAuthorityGrantsResponse>> HandleAsync(ImportAuthorityGrants command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var records = ImportSupport.Records(request.BatchId, request.Records);
        if (records.IsFailure)
        {
            return records.Error;
        }

        if (request.BusinessOwnerUserId is not { } ownerId || ownerId == Guid.Empty)
        {
            return ImportSupport.Invalid("businessOwnerUserId is required: grants are checked against the named business owner of the batch.");
        }

        context.Origin = EventOrigin.Migration;
        var batchId = request.BatchId!.Value;
        var legalEntity = ImportSupport.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var owner = await UserDirectoryStore.FindAsync(connection, session.Transaction, legalEntity, ownerId, cancellationToken).ConfigureAwait(false);
        if (owner is null || owner.Status != UserDirectoryStore.Active)
        {
            return ImportSupport.Invalid("The business owner is not an active directory user.");
        }

        var batchHash = BatchHash(batchId, ownerId, records.Value);
        var subject = new ObjectRef(ModuleCode.PLT, "AuthorityGrantBatch", batchId.ToString("N"));
        try
        {
            if (request.ApprovalRequestId is { } approvalId)
            {
                var verified = await approvals.VerifyForExecutionAsync(
                    new ApprovalVerifyForExecutionRequest { RequestId = approvalId.Value, Hash = batchHash, Type = BatchApprovalType, ObjectRef = subject }, cancellationToken)
                    .ConfigureAwait(false);
                if (!verified.Ok)
                {
                    return DomainError.Of(ModuleCode.PLT, "APPROVAL-STALE", $"The batch approval is {verified.Status}; it needs an approval by a second administrator first.");
                }

                var activated = await ImportSupport.RunAsync(records.Value, (key, _) => ActivateAsync(connection, legalEntity, key, approvalId.Value, cancellationToken)).ConfigureAwait(false);
                return Response(activated, approvalId);
            }

            var roles = (await AuthorityApi.RolesOfAsync(ActorRef.User(owner.EntraOid), context, directory, cancellationToken).ConfigureAwait(false)).Roles ?? [];
            var staged = await ImportSupport.RunAsync(
                records.Value, (key, record) => StageAsync(connection, legalEntity, batchId, owner, roles, key, record, cancellationToken)).ConfigureAwait(false);
            Guid? requested = null;
            if (!context.DryRun && staged.Any(o => o is { Outcome: ImportOutcomes.PendingApproval, ApprovalRequestId: null }))
            {
                var approval = await approvals.RequestAsync(
                    new ApprovalRequestRequest
                    {
                        Type = BatchApprovalType,
                        ObjectRef = subject,
                        PayloadHash = batchHash,
                        Authority = new ApprovalAuthority { Type = BatchApprovalType },
                        ReferralRole = PlatformAdminRole,
                        Reason = $"Migration import: {staged.Count(o => o.Outcome == ImportOutcomes.PendingApproval).ToString(CultureInfo.InvariantCulture)} authority grants, owner {owner.DisplayName}",
                        Diff = JsonSerializer.SerializeToElement(new { batchId, businessOwner = owner.DisplayName, records = records.Value.Count, origin = "MIGRATION" }),
                    },
                    CommandOptions.New(), cancellationToken).ConfigureAwait(false);
                requested = approval.Request.RequestId;
                await using var update = new NpgsqlCommand(
                    "UPDATE plt.imported_authority_grant SET approval_request_id = @a WHERE batch_id = @b AND legal_entity = @le AND approval_request_id IS NULL AND status = 'Staged'",
                    connection, session.Transaction);
                update.Parameters.AddWithValue("a", requested.Value);
                update.Parameters.AddWithValue("b", batchId);
                update.Parameters.AddWithValue("le", legalEntity);
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await using var xrefUpdate = new NpgsqlCommand(
                    "UPDATE plt.migration_xref SET approval_request_id = @a WHERE batch_id = @b AND legal_entity = @le AND kind = 'AuthorityGrants' AND status = 'PendingApproval' AND approval_request_id IS NULL",
                    connection, session.Transaction);
                xrefUpdate.Parameters.AddWithValue("a", requested.Value);
                xrefUpdate.Parameters.AddWithValue("b", batchId);
                xrefUpdate.Parameters.AddWithValue("le", legalEntity);
                await xrefUpdate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                staged = [.. staged.Select(o => o is { Outcome: ImportOutcomes.PendingApproval, ApprovalRequestId: null } ? o with { ApprovalRequestId = requested } : o)];
            }

            return Response(staged, requested is { } id ? ApprovalRequestId.From(id) : null);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }

    private static ImportAuthorityGrantsResponse Response(IReadOnlyList<RecordOutcome> outcomes, ApprovalRequestId? approvalId) => new()
    {
        PerRecordOutcomes = ImportSupport.OutcomesJson(outcomes), LegacyXrefEntries = ImportSupport.XrefJson(ImportKinds.AuthorityGrants, outcomes), ApprovalRequestId = approvalId,
    };

    /// <summary>The hash the approval is bound to: the batch id, the owner and every submitted record (canonical JSON, in the order given).</summary>
    private static Sha256Hash BatchHash(Guid batchId, Guid ownerId, IReadOnlyList<JsonElement> records) => CanonicalJson.Hash(new JsonObject
    {
        ["batchId"] = batchId.ToString("D"),
        ["businessOwner"] = ownerId.ToString("D"),
        ["records"] = new JsonArray([.. records.Select(r => JsonNode.Parse(r.GetRawText()))]),
    });

    private async Task<RecordOutcome> StageAsync(
        NpgsqlConnection connection, string legalEntity, Guid batchId, UserRow owner, IReadOnlyCollection<string> ownerRoles, string key, JsonElement record, CancellationToken cancellationToken)
    {
        var transaction = session.Transaction;
        var existing = await ImportStore.FindXrefAsync(connection, transaction, legalEntity, ImportKinds.AuthorityGrants, key, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing.Status == ImportStore.Loaded
                ? new RecordOutcome(key, ImportOutcomes.SkippedDuplicate, existing.CoreId)
                : new RecordOutcome(key, ImportOutcomes.PendingApproval, existing.CoreId, null, "Staged by an earlier call.", existing.ApprovalRequestId);
        }

        var parsed = await ParseAsync(connection, legalEntity, record, cancellationToken).ConfigureAwait(false);
        if (parsed.IsFailure)
        {
            return RecordOutcome.Rejected(key, parsed.Error.Code.Name, parsed.Error.Detail ?? parsed.Error.Code.Value);
        }

        var grant = parsed.Value;
        var above = await AboveOwnAsync(owner, ownerRoles, grant, cancellationToken).ConfigureAwait(false);
        if (above is not null)
        {
            return RecordOutcome.Rejected(key, ImportErrors.GrantAboveOwn, above);
        }

        var now = clock.Now;
        var grantId = Guid.CreateVersion7();
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO plt.imported_authority_grant (grant_id, legal_entity, batch_id, legacy_key, authority_type, role, user_id, valid_from, valid_to, limits, business_owner, status, created_at)
            VALUES (@id, @le, @batch, @key, @type, @role, @user, @from, @to, @limits, @owner, 'Staged', @now)
            """,
            connection, transaction))
        {
            insert.Parameters.AddWithValue("id", grantId);
            insert.Parameters.AddWithValue("le", legalEntity);
            insert.Parameters.AddWithValue("batch", batchId);
            insert.Parameters.AddWithValue("key", key);
            insert.Parameters.AddWithValue("type", grant.Type);
            insert.Parameters.AddWithValue("role", (object?)grant.Role ?? DBNull.Value);
            insert.Parameters.AddWithValue("user", (object?)grant.UserId ?? DBNull.Value);
            insert.Parameters.AddWithValue("from", (object?)grant.From?.ToUtcDateTime() ?? DBNull.Value);
            insert.Parameters.AddWithValue("to", (object?)grant.To?.ToUtcDateTime() ?? DBNull.Value);
            insert.Parameters.Add(new NpgsqlParameter("limits", NpgsqlDbType.Jsonb) { Value = grant.LimitsJson.ToJsonString() });
            insert.Parameters.AddWithValue("owner", owner.UserId);
            insert.Parameters.AddWithValue("now", now.ToUtcDateTime());
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!await ImportStore.TryInsertXrefAsync(
                connection, transaction, legalEntity, new XrefRow(ImportKinds.AuthorityGrants, key, batchId, grantId, ImportStore.PendingApproval, null, ImportStore.ContentHash(record)), now, cancellationToken)
            .ConfigureAwait(false))
        {
            return new RecordOutcome(key, ImportOutcomes.SkippedDuplicate);
        }

        return new RecordOutcome(key, ImportOutcomes.PendingApproval, grantId, null, "Staged; effective after the batch approval.");
    }

    private async Task<RecordOutcome> ActivateAsync(NpgsqlConnection connection, string legalEntity, string key, Guid approvalId, CancellationToken cancellationToken)
    {
        var transaction = session.Transaction;
        var xref = await ImportStore.FindXrefAsync(connection, transaction, legalEntity, ImportKinds.AuthorityGrants, key, cancellationToken).ConfigureAwait(false);
        if (xref is { Status: ImportStore.Loaded })
        {
            return new RecordOutcome(key, ImportOutcomes.SkippedDuplicate, xref.CoreId);
        }

        if (xref is null || xref.ApprovalRequestId != approvalId)
        {
            return RecordOutcome.Rejected(key, ImportErrors.Record, "The record was not staged under this approval.");
        }

        Guid? userId = null;
        string type;
        string? role;
        Instant? from = null;
        await using (var read = new NpgsqlCommand(
            "SELECT authority_type, role, user_id, valid_from FROM plt.imported_authority_grant WHERE grant_id = @id AND legal_entity = @le AND status = 'Staged'", connection, transaction))
        {
            read.Parameters.AddWithValue("id", xref.CoreId);
            read.Parameters.AddWithValue("le", legalEntity);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return RecordOutcome.Rejected(key, ImportErrors.Record, "The staged grant is not there any more.");
            }

            type = reader.GetString(0);
            role = reader.IsDBNull(1) ? null : reader.GetString(1);
            userId = reader.IsDBNull(2) ? null : reader.GetGuid(2);
            from = reader.IsDBNull(3) ? null : Instant.FromUtcDateTime(reader.GetDateTime(3));
        }

        var now = clock.Now;
        await using (var update = new NpgsqlCommand(
            "UPDATE plt.imported_authority_grant SET status = 'Active', activated_at = @now WHERE grant_id = @id AND status = 'Staged'", connection, transaction))
        {
            update.Parameters.AddWithValue("id", xref.CoreId);
            update.Parameters.AddWithValue("now", now.ToUtcDateTime());
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await ImportStore.UpdateXrefAsync(
            connection, transaction, legalEntity, ImportKinds.AuthorityGrants, key, ImportStore.Loaded, xref.CoreId, approvalId, xref.ContentHash, now, cancellationToken).ConfigureAwait(false);
        events.Publish(new OutgoingEvent(
            EventDescriptor.From(AuthorityGrantChangedV1.Descriptor), "AuthorityProfile", xref.CoreId.ToString("D"),
            new AuthorityGrantChangedV1
            {
                ProfileId = xref.CoreId, TypeCodes = [type], UsersAffected = userId is { } u ? [u] : [], ValidPeriod = DateRange.Open((from ?? now).UtcDate),
            },
            BusinessKeys.Empty.With("authorityProfileId", xref.CoreId.ToString("D"))));
        _ = role;
        return new RecordOutcome(key, ImportOutcomes.Loaded, xref.CoreId, null, null, approvalId);
    }

    private async Task<Result<ParsedGrant>> ParseAsync(NpgsqlConnection connection, string legalEntity, JsonElement record, CancellationToken cancellationToken)
    {
        var typeText = ImportSupport.Text(record, "authorityType");
        if (typeText is null || !AuthorityTypeCode.TryParse(typeText, out var typeCode) || !registry.TryGet(typeCode, out var definition))
        {
            return DomainError.Of(ModuleCode.PLT, PlatformErrors.UnknownAuthorityType, $"Authority type {typeText} is not registered by an owning module.");
        }

        var role = ImportSupport.Text(record, "role");
        Guid? userId = null;
        if (ImportSupport.TryGuid(record, "userId", out var direct))
        {
            userId = direct;
        }
        else if (ImportSupport.Text(record, "userLegacyKey") is { } userKey
                 && await ImportStore.FindXrefAsync(connection, session.Transaction, legalEntity, ImportKinds.Users, userKey, cancellationToken).ConfigureAwait(false) is { } xref)
        {
            userId = xref.CoreId;
        }

        if ((role is null) == (userId is null) || role is { Length: > 128 })
        {
            return ImportSupport.Invalid("A grant names exactly one grantee: a role, or a user (userId or userLegacyKey of an imported user).");
        }

        if (userId is { } id && await UserDirectoryStore.FindAsync(connection, session.Transaction, legalEntity, id, cancellationToken).ConfigureAwait(false) is null)
        {
            return DomainError.Of(ModuleCode.PLT, PlatformErrors.NotFound, "The grantee user does not exist.");
        }

        if (!ImportSupport.TryInstant(record, "validFrom", out var from) || !ImportSupport.TryInstant(record, "validTo", out var to)
            || (from is { } f && to is { } t && t.CompareTo(f) <= 0))
        {
            return ImportSupport.Invalid("validFrom and validTo are instants and validTo is after validFrom.");
        }

        var limits = new List<AuthorityLimit>();
        var limitsJson = new JsonArray();
        if (record.TryGetProperty("limits", out var limitsElement))
        {
            if (limitsElement.ValueKind != JsonValueKind.Array || limitsElement.GetArrayLength() > 32)
            {
                return ImportSupport.Invalid("limits is an array of at most 32 limits.");
            }

            foreach (var item in limitsElement.EnumerateArray())
            {
                var limit = ParseLimit(item, definition);
                if (limit.IsFailure)
                {
                    return limit.Error;
                }

                limits.Add(limit.Value);
                limitsJson.Add(JsonNode.Parse(item.GetRawText()));
            }
        }

        return new ParsedGrant(typeCode.Value, role, userId, from, to, limits, limitsJson);
    }

    private static Result<AuthorityLimit> ParseLimit(JsonElement item, AuthorityTypeDefinition definition)
    {
        var dimension = ImportSupport.Text(item, "dimension");
        var declared = definition.Dimensions.FirstOrDefault(d => d.Name == dimension);
        if (declared is null || !Enum.TryParse<LimitComparison>(ImportSupport.Text(item, "comparison"), true, out var comparison))
        {
            return ImportSupport.Invalid($"A limit needs a dimension of {definition.Code} and a comparison (AtMost, AtLeast, InSet, Flag, Any).");
        }

        var amount = ImportSupport.Text(item, "amount");
        var currency = ImportSupport.Text(item, "currency");
        var codes = item.TryGetProperty("codes", out var codesElement) && codesElement.ValueKind == JsonValueKind.Array
            ? codesElement.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!).ToArray()
            : [];
        DimensionValue? value = null;
        var fits = comparison switch
        {
            LimitComparison.Any => true,
            LimitComparison.Flag => declared.Kind == DimensionKind.Flag,
            LimitComparison.InSet => declared.Kind == DimensionKind.Code && codes.Length > 0,
            _ when declared.Kind == DimensionKind.Money && Currency.TryFromCode(currency, out var cur) && DecimalText.TryParse(amount, out var money) => (value = DimensionValue.Of(new Money(money, cur))) is not null,
            _ when declared.Kind == DimensionKind.Number && DecimalText.TryParse(amount, out var number) => (value = DimensionValue.Of(number)) is not null,
            _ => false,
        };
        if (!fits)
        {
            return ImportSupport.Invalid($"The limit on '{dimension}' does not fit the dimension kind {declared.Kind} (amount, currency or codes).");
        }

        value ??= comparison switch
        {
            LimitComparison.Flag => DimensionValue.Of(true),
            LimitComparison.InSet => DimensionValue.OfCodes(codes),
            _ => null,
        };
        return new AuthorityLimit(declared.Name, comparison, value);
    }

    /// <summary>The grantor-limit rule: the owner must hold, at the validity start, authority of the type covering every limit being granted. Null when so, else why not.</summary>
    private async Task<string?> AboveOwnAsync(UserRow owner, IReadOnlyCollection<string> ownerRoles, ParsedGrant grant, CancellationToken cancellationToken)
    {
        var typeCode = AuthorityTypeCode.Parse(grant.Type);
        var actor = ActorRef.User(owner.EntraOid);
        var validAt = grant.From ?? clock.Now;
        var baseline = new Dictionary<string, DimensionValue>(StringComparer.Ordinal);
        foreach (var limit in grant.Limits.Where(l => l.Value is not null))
        {
            baseline[limit.Dimension] = limit.Comparison == LimitComparison.InSet ? DimensionValue.OfCodes(limit.Value!.Codes[0]) : limit.Value!;
        }

        // One check with the limits as the values, then one per further code of an IN_SET limit.
        var variants = new List<Dictionary<string, DimensionValue>> { baseline };
        foreach (var limit in grant.Limits.Where(l => l.Comparison == LimitComparison.InSet))
        {
            variants.AddRange(limit.Value!.Codes.Skip(1).Select(code => new Dictionary<string, DimensionValue>(baseline, StringComparer.Ordinal) { [limit.Dimension] = DimensionValue.OfCodes(code) }));
        }

        foreach (var dimensions in variants)
        {
            var check = await authority.CheckAsync(new CoreIns.Platform.Authority.AuthorityCheckRequest(actor, ownerRoles, typeCode, dimensions, null, validAt), cancellationToken).ConfigureAwait(false);
            if (check.Decision != AuthorityDecision.Allow)
            {
                return $"The business owner does not hold the authority being granted ({check.ReasonCode}).";
            }
        }

        return null;
    }
}
