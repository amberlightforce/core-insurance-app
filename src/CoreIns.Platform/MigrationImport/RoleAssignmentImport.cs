using System.Text.Json;
using CoreIns.Platform.Authorization;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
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

/// <summary><c>plt.Import.roleAssignments</c>.</summary>
internal sealed record ImportRoleAssignments(ImportRoleAssignmentsRequest Request) : ICommand<ImportRoleAssignmentsResponse>, IImportCommand
{
    public Guid? BatchId => Request?.BatchId;

    public int RecordCount => Request?.Records is { ValueKind: JsonValueKind.Array } a ? a.GetArrayLength() : 0;
}

/// <summary>
/// <c>plt.Import.roleAssignments</c> (REQ-PLT-347): the same validation as <c>plt.RoleAssignment.grant</c> (known role, person may receive a role,
/// never to oneself) and the same second-approver rule: every assignment is requested as a <c>PLT.ROLE_GRANT</c> approval and takes effect
/// only when the record is submitted again after a second administrator approved it (the migration runner redrives it). Nothing bypasses maker-checker.
/// </summary>
internal sealed class ImportRoleAssignmentsHandler(
    DbSession session, RequestContext context, IClock clock, IPlatformApprovalService approvals, IOptionsMonitor<PermissionOptions> permissions)
    : ICommandHandler<ImportRoleAssignments, ImportRoleAssignmentsResponse>
{
    private const string PlatformAdminRole = "Platform.Admin";

    public async Task<Result<ImportRoleAssignmentsResponse>> HandleAsync(ImportRoleAssignments command, CancellationToken cancellationToken)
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
        var known = GrantRoleHandler.KnownRoles(permissions.CurrentValue);
        var outcomes = await ImportSupport.RunAsync(records.Value, (key, record) => ImportOneAsync(connection, legalEntity, batchId, known, key, record, cancellationToken)).ConfigureAwait(false);
        return new ImportRoleAssignmentsResponse
        {
            PerRecordOutcomes = ImportSupport.OutcomesJson(outcomes), LegacyXrefEntries = ImportSupport.XrefJson(ImportKinds.RoleAssignments, outcomes),
        };
    }

    private async Task<RecordOutcome> ImportOneAsync(
        NpgsqlConnection connection, string legalEntity, Guid batchId, HashSet<string> known, string key, JsonElement record, CancellationToken cancellationToken)
    {
        var transaction = session.Transaction;
        var existing = await ImportStore.FindXrefAsync(connection, transaction, legalEntity, ImportKinds.RoleAssignments, key, cancellationToken).ConfigureAwait(false);
        if (existing is { Status: ImportStore.Loaded })
        {
            return new RecordOutcome(key, ImportOutcomes.SkippedDuplicate, existing.CoreId);
        }

        // The user: a directory id, or the legacy key of an imported user.
        Guid userId;
        if (ImportSupport.TryGuid(record, "userId", out var direct))
        {
            userId = direct;
        }
        else if (ImportSupport.Text(record, "userLegacyKey") is { } userKey
                 && await ImportStore.FindXrefAsync(connection, transaction, legalEntity, ImportKinds.Users, userKey, cancellationToken).ConfigureAwait(false) is { } userXref)
        {
            userId = userXref.CoreId;
        }
        else
        {
            return RecordOutcome.Rejected(key, PlatformErrors.NotFound, "The user is unknown: give userId or the legacyKey of an imported user.");
        }

        var user = await UserDirectoryStore.FindAsync(connection, transaction, legalEntity, userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return RecordOutcome.Rejected(key, PlatformErrors.NotFound, "The user does not exist.");
        }

        if (context.Actor.Kind == ActorKind.User && string.Equals(user.EntraOid, context.Actor.Id, StringComparison.Ordinal))
        {
            return RecordOutcome.Rejected(key, UserErrors.Sod, "You cannot grant a role to yourself.");
        }

        if (user.Status is not (UserDirectoryStore.Active or UserDirectoryStore.Invited))
        {
            return RecordOutcome.Rejected(key, UserErrors.InvalidTransition, $"A {user.Status} user cannot receive a role.");
        }

        var role = ImportSupport.Text(record, "role");
        if (role is not { Length: >= 1 and <= 128 } || !known.Contains(role))
        {
            return RecordOutcome.Rejected(key, UserErrors.UnknownRole, $"{role} is not an application role.");
        }

        var scope = ImportSupport.Text(record, "scope");
        if (string.IsNullOrEmpty(scope))
        {
            scope = null;
        }

        if (scope is { Length: > 128 } || !ImportSupport.TryInstant(record, "validFrom", out var validFrom) || !ImportSupport.TryInstant(record, "validTo", out var validTo)
            || (validFrom is { } from && validTo is { } to && to.CompareTo(from) <= 0))
        {
            return RecordOutcome.Rejected(key, PlatformErrors.Validation, "scope is at most 128 characters; validFrom and validTo are instants and validTo is after validFrom.");
        }

        var hash = UserDirectory.GrantHash(userId, role, scope, validFrom, validTo);
        var subject = UserDirectory.GrantSubject(userId, role, scope);
        var contentHash = ImportStore.ContentHash(record);
        var now = clock.Now;
        if (existing is null)
        {
            if (context.DryRun)
            {
                return new RecordOutcome(key, ImportOutcomes.PendingApproval, null, null, "Would request the second approver.");
            }

            var approvalId = await RequestAsync(user, role, scope, validFrom, validTo, hash, subject, cancellationToken).ConfigureAwait(false);
            var coreId = Guid.CreateVersion7();
            if (!await ImportStore.TryInsertXrefAsync(
                    connection, transaction, legalEntity, new XrefRow(ImportKinds.RoleAssignments, key, batchId, coreId, ImportStore.PendingApproval, approvalId, contentHash), now, cancellationToken)
                .ConfigureAwait(false))
            {
                return new RecordOutcome(key, ImportOutcomes.SkippedDuplicate);
            }

            return new RecordOutcome(key, ImportOutcomes.PendingApproval, coreId, null, "Waiting for a second administrator.", approvalId);
        }

        // Pending since an earlier call: the record must be unchanged; then the approval decides.
        if (!string.Equals(existing.ContentHash, contentHash, StringComparison.Ordinal) || existing.ApprovalRequestId is not { } pendingId)
        {
            return RecordOutcome.Rejected(key, "APPROVAL-HASH-MISMATCH", "The record changed after its approval was requested.");
        }

        var verified = await approvals.VerifyForExecutionAsync(
            new ApprovalVerifyForExecutionRequest { RequestId = pendingId, Hash = hash, Type = UserDirectory.RoleGrantType, ObjectRef = subject }, cancellationToken).ConfigureAwait(false);
        if (verified.Ok)
        {
            return await ExecuteAsync(connection, user, role, scope, validFrom, validTo, existing, pendingId, now, cancellationToken).ConfigureAwait(false);
        }

        if (verified.Status == ApprovalStatus.PendingApproval || context.DryRun)
        {
            return new RecordOutcome(key, ImportOutcomes.PendingApproval, existing.CoreId, null, "Waiting for a second administrator.", pendingId);
        }

        // Rejected or withdrawn: a new request is made (a rejection is not launderable, the second approver decides again).
        var renewed = await RequestAsync(user, role, scope, validFrom, validTo, hash, subject, cancellationToken).ConfigureAwait(false);
        await ImportStore.UpdateXrefAsync(
            connection, transaction, legalEntity, ImportKinds.RoleAssignments, key, ImportStore.PendingApproval, existing.CoreId, renewed, contentHash, now, cancellationToken).ConfigureAwait(false);
        return new RecordOutcome(key, ImportOutcomes.PendingApproval, existing.CoreId, null, "The earlier request was not approved; a new one was made.", renewed);
    }

    private async Task<Guid> RequestAsync(UserRow user, string role, string? scope, Instant? validFrom, Instant? validTo, Sha256Hash hash, ObjectRef subject, CancellationToken cancellationToken)
    {
        var approval = await approvals.RequestAsync(
            new ApprovalRequestRequest
            {
                Type = UserDirectory.RoleGrantType,
                ObjectRef = subject,
                PayloadHash = hash,
                Authority = new ApprovalAuthority { Type = UserDirectory.RoleGrantType },
                ReferralRole = PlatformAdminRole,
                Reason = $"Migration import: grant {role} to {user.DisplayName}",
                Diff = JsonSerializer.SerializeToElement(new { userId = user.UserId, user = user.DisplayName, role, scope, validFrom = validFrom?.ToString(), validTo = validTo?.ToString(), origin = "MIGRATION" }),
            },
            CommandOptions.New(), cancellationToken).ConfigureAwait(false);
        return approval.Request.RequestId;
    }

    private async Task<RecordOutcome> ExecuteAsync(
        NpgsqlConnection connection, UserRow user, string role, string? scope, Instant? validFrom, Instant? validTo, XrefRow xref, Guid approvalId, Instant now, CancellationToken cancellationToken)
    {
        var approval = await approvals.GetAsync(approvalId.ToString("D"), cancellationToken).ConfigureAwait(false);
        var row = new RoleAssignmentRow
        {
            AssignmentId = xref.CoreId, UserId = user.UserId, LegalEntity = user.LegalEntity, Role = role, Scope = scope, ValidFrom = validFrom, ValidTo = validTo,
            Status = "Active", GrantedBy = approval.Request.Maker.Id, ApprovedBy = approval.Decision?.Checker.Id, ApprovalRequestId = approvalId, GrantedAt = now,
        };
        if (!await UserDirectoryStore.TryInsertAssignmentAsync(connection, session.Transaction, row, cancellationToken).ConfigureAwait(false))
        {
            return RecordOutcome.Rejected(xref.LegacyKey, UserErrors.AssignmentExists, "The user already holds this role in this scope, or this approval was already used.");
        }

        await ImportStore.UpdateXrefAsync(
            connection, session.Transaction, user.LegalEntity, ImportKinds.RoleAssignments, xref.LegacyKey, ImportStore.Loaded, xref.CoreId, approvalId, xref.ContentHash, now, cancellationToken)
            .ConfigureAwait(false);
        return new RecordOutcome(xref.LegacyKey, ImportOutcomes.Loaded, xref.CoreId, null, null, approvalId);
    }
}
