using System.Text.Json;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Authority;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Platform.MigrationImport;

/// <summary>The four kinds of platform data a migration loads.</summary>
public enum PlatformImportKind
{
    /// <summary>Users (status Invited, no credentials).</summary>
    Users,

    /// <summary>Role assignments (second approver).</summary>
    RoleAssignments,

    /// <summary>Authority grants (batch approval).</summary>
    AuthorityGrants,

    /// <summary>External-identity invitations.</summary>
    IdentityInvitations,
}

/// <summary>The outcome of one imported record: Loaded, Rejected, Skipped-duplicate or PendingApproval.</summary>
/// <param name="LegacyKey">The legacy key.</param>
/// <param name="Outcome">The outcome.</param>
/// <param name="CoreId">Core id, when there is one.</param>
/// <param name="ErrorCode">PLT-ERR-* code of a rejection.</param>
/// <param name="Message">Detail.</param>
/// <param name="ApprovalRequestId">The approval a record or batch waits for.</param>
public sealed record PlatformImportRecordOutcome(string LegacyKey, string Outcome, Guid? CoreId, string? ErrorCode, string? Message, Guid? ApprovalRequestId);

/// <summary>The result of one import call.</summary>
/// <param name="Outcomes">One outcome per record.</param>
/// <param name="ApprovalRequestId">The approval of an authority-grant batch.</param>
public sealed record PlatformImportResult(IReadOnlyList<PlatformImportRecordOutcome> Outcomes, Guid? ApprovalRequestId);

/// <summary>
/// In-process entry of the PLT migration imports for the migration runner (REQ-PLT-345): the same commands as the REST operations, so the same
/// validation, audit and origin=MIGRATION apply. A command-level refusal (bad batch) throws <see cref="DomainException"/>.
/// </summary>
public interface IPlatformMigrationImport
{
    /// <summary>Imports a batch of records of one kind (or, with <paramref name="dryRun"/>, validates it and writes nothing).</summary>
    Task<PlatformImportResult> ImportAsync(
        PlatformImportKind kind, Guid batchId, JsonElement records, bool dryRun, Guid? businessOwnerUserId = null, Guid? approvalRequestId = null, CancellationToken cancellationToken = default);
}

internal sealed class PlatformMigrationImport(
    RequestContext context,
    ICommandHandler<ImportUsers, ImportUsersResponse> users,
    ICommandHandler<ImportRoleAssignments, ImportRoleAssignmentsResponse> roleAssignments,
    ICommandHandler<ImportAuthorityGrants, ImportAuthorityGrantsResponse> grants,
    ICommandHandler<ImportIdentityInvitations, ImportIdentityInvitationsResponse> invitations) : IPlatformMigrationImport
{
    public async Task<PlatformImportResult> ImportAsync(
        PlatformImportKind kind, Guid batchId, JsonElement records, bool dryRun, Guid? businessOwnerUserId = null, Guid? approvalRequestId = null, CancellationToken cancellationToken = default)
    {
        var key = CommandOptions.New().IdempotencyKey;
        using (context.Use(key, dryRun))
        {
            (JsonElement? outcomes, Guid? approval) = kind switch
            {
                PlatformImportKind.Users => Unwrap(await users.HandleAsync(new ImportUsers(new ImportUsersRequest { BatchId = batchId, Records = records }), cancellationToken).ConfigureAwait(false)).Pick(),
                PlatformImportKind.RoleAssignments => Unwrap(await roleAssignments.HandleAsync(
                    new ImportRoleAssignments(new ImportRoleAssignmentsRequest { BatchId = batchId, Records = records }), cancellationToken).ConfigureAwait(false)).Pick(),
                PlatformImportKind.AuthorityGrants => Unwrap(await grants.HandleAsync(
                    new ImportAuthorityGrants(new ImportAuthorityGrantsRequest
                    {
                        BatchId = batchId, Records = records, BusinessOwnerUserId = businessOwnerUserId,
                        ApprovalRequestId = approvalRequestId is { } id ? ApprovalRequestId.From(id) : null,
                    }), cancellationToken).ConfigureAwait(false)).Pick(),
                PlatformImportKind.IdentityInvitations => Unwrap(await invitations.HandleAsync(
                    new ImportIdentityInvitations(new ImportIdentityInvitationsRequest { BatchId = batchId, Records = records }), cancellationToken).ConfigureAwait(false)).Pick(),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
            };
            var list = outcomes?.Deserialize<List<PlatformImportRecordOutcome>>(CoreIns.SharedKernel.Json.SharedKernelJson.Options) ?? [];
            return new PlatformImportResult(list, approval);
        }
    }

    private static T Unwrap<T>(Result<T> result) => result.IsSuccess ? result.Value : throw new DomainException(result.Error);
}

internal static class ImportResponsePick
{
    public static (JsonElement?, Guid?) Pick(this ImportUsersResponse r) => (r.PerRecordOutcomes, null);

    public static (JsonElement?, Guid?) Pick(this ImportRoleAssignmentsResponse r) => (r.PerRecordOutcomes, null);

    public static (JsonElement?, Guid?) Pick(this ImportAuthorityGrantsResponse r) => (r.PerRecordOutcomes, r.ApprovalRequestId?.Value);

    public static (JsonElement?, Guid?) Pick(this ImportIdentityInvitationsResponse r) => (r.PerRecordOutcomes, null);
}

/// <summary>REST facade of <c>plt.Import.*</c> (BO-PLT-11): thin, commands through the pipeline. Used by the migration service actor.</summary>
[ApiController]
[Route("api/plt/v1/import")]
internal sealed class ImportController : ControllerBase
{
    /// <summary>plt.Import.users (dry-run supported).</summary>
    [HttpPost("users")]
    [Authorize(Policy = "plt.Import.users")]
    public async Task<IResult> UsersAsync([FromBody] ImportUsersRequest body, [FromServices] ICommandHandler<ImportUsers, ImportUsersResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportUsers(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Import.roleAssignments (dry-run supported).</summary>
    [HttpPost("role-assignments")]
    [Authorize(Policy = "plt.Import.roleAssignments")]
    public async Task<IResult> RoleAssignmentsAsync(
        [FromBody] ImportRoleAssignmentsRequest body, [FromServices] ICommandHandler<ImportRoleAssignments, ImportRoleAssignmentsResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportRoleAssignments(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Import.authorityGrants (dry-run supported).</summary>
    [HttpPost("authority-grants")]
    [Authorize(Policy = "plt.Import.authorityGrants")]
    public async Task<IResult> AuthorityGrantsAsync(
        [FromBody] ImportAuthorityGrantsRequest body, [FromServices] ICommandHandler<ImportAuthorityGrants, ImportAuthorityGrantsResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportAuthorityGrants(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Import.identityInvitations (dry-run supported).</summary>
    [HttpPost("identity-invitations")]
    [Authorize(Policy = "plt.Import.identityInvitations")]
    public async Task<IResult> IdentityInvitationsAsync(
        [FromBody] ImportIdentityInvitationsRequest body, [FromServices] ICommandHandler<ImportIdentityInvitations, ImportIdentityInvitationsResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportIdentityInvitations(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>Registration of the PLT migration imports (BO-PLT-11).</summary>
internal static class PlatformImportsModule
{
    public static IServiceCollection AddPlatformImports(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ImportOptions>().Bind(configuration.GetSection(ImportOptions.Section));
        services.AddScoped<IPlatformMigrationImport, PlatformMigrationImport>();

        var dry = (string operation) => CommandDescriptor.For(operation) with { SupportsDryRun = true };
        services.AddCommandAuditor<ImportUsers, ImportUsersResponse, ImportAuditor<ImportUsers, ImportUsersResponse>>();
        services.AddCommand<ImportUsers, ImportUsersResponse, ImportUsersHandler>(dry("plt.Import.users"));
        services.AddCommandAuditor<ImportRoleAssignments, ImportRoleAssignmentsResponse, ImportAuditor<ImportRoleAssignments, ImportRoleAssignmentsResponse>>();
        services.AddCommand<ImportRoleAssignments, ImportRoleAssignmentsResponse, ImportRoleAssignmentsHandler>(dry("plt.Import.roleAssignments"));
        services.AddCommandAuditor<ImportAuthorityGrants, ImportAuthorityGrantsResponse, ImportAuditor<ImportAuthorityGrants, ImportAuthorityGrantsResponse>>();
        services.AddCommand<ImportAuthorityGrants, ImportAuthorityGrantsResponse, ImportAuthorityGrantsHandler>(dry("plt.Import.authorityGrants"));
        services.AddCommandAuditor<ImportIdentityInvitations, ImportIdentityInvitationsResponse, ImportAuditor<ImportIdentityInvitations, ImportIdentityInvitationsResponse>>();
        services.AddCommand<ImportIdentityInvitations, ImportIdentityInvitationsResponse, ImportIdentityInvitationsHandler>(dry("plt.Import.identityInvitations"));

        // The batch approval of imported authority grants: decided in the generic inbox by Platform.Admin (plt.json), like a role grant.
        services.AddAuthorityType(new AuthorityTypeDefinition(
            AuthorityTypeCode.Parse(ImportAuthorityGrantsHandler.BatchApprovalType), ModuleCode.PLT, new LocalizedText("Έγκριση παρτίδας δικαιωμάτων εξουσιοδότησης", "Authority grant batch"), []));

        services.AddErrorDefinitions(
            ErrorDefinition.For(ModuleCode.PLT, ImportErrors.Credential, 422, "Δεν μεταφέρονται διαπιστευτήρια", "Credentials are not migrated")
                .Describe("Η εγγραφή χρήστη περιέχει κωδικό, κατακερματισμό, μυστικό ή αυθεντικοποιητή· τα διαπιστευτήρια δεν μεταφέρονται ποτέ.", "The user record carries a password, hash, secret or authenticator; credentials are never migrated."),
            ErrorDefinition.For(ModuleCode.PLT, ImportErrors.GrantAboveOwn, 403, "Το δικαίωμα υπερβαίνει τον υπεύθυνο", "The grant exceeds its owner")
                .Describe("Ο ονομασμένος υπεύθυνος της παρτίδας δεν διαθέτει ο ίδιος την εξουσιοδότηση που χορηγείται.", "The named business owner of the batch does not hold the authority being granted."),
            ErrorDefinition.For(ModuleCode.PLT, ImportErrors.Record, 422, "Μη έγκυρη εγγραφή εισαγωγής", "Invalid import record")
                .Describe("Η εγγραφή δεν έχει έγκυρο legacyKey ή δεν έχει τεθεί σε αναμονή υπό αυτή την έγκριση.", "The record has no valid legacyKey or was not staged under this approval."));
        return services;
    }
}
