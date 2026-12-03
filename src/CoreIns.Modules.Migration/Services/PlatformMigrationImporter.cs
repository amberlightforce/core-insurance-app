using System.Text.Json;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Platform.MigrationImport;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Migration.Services;

/// <summary>
/// <c>IMigrationImporter</c> for module PLT (BO-PLT-11): the batch runner hands one legacy object at a time to the platform import operations
/// (<c>plt.Import.users</c>, <c>roleAssignments</c>, <c>authorityGrants</c>, <c>identityInvitations</c>), so the migration uses the same validation, audit and
/// maker-checker as the REST operations. Object types: Users, RoleAssignments, AuthorityGrants, IdentityInvitations; the payload is one record
/// (for AuthorityGrants plus <c>businessOwnerUserId</c>). A record that waits for a second approver is reported Failed with
/// <c>PLT-ERR-APPROVAL-PENDING</c> so a redrive after the approval completes it. PLT has no reverser: such a batch is NOT_REVERSIBLE (users, grants
/// and approvals are audited facts).
/// TODO(hardening): authority grants approve per batch; the runner imports them one by one, so each grant waits for its own batch approval.
/// </summary>
internal sealed class PlatformMigrationImporter(IPlatformMigrationImport imports) : IMigrationImporter
{
    private const string Validation = "MIG-ERR-VALIDATION";

    public string ModuleName => "PLT";

    public async Task<ImportOutcome> ImportAsync(MigrationImportItem item, MigrationImportContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(context);
        if (!Enum.TryParse<PlatformImportKind>(item.ObjectType, false, out var kind))
        {
            return new ImportOutcome(ImportStatus.Failed, null, Validation, $"PLT imports Users, RoleAssignments, AuthorityGrants or IdentityInvitations, not '{item.ObjectType}'.");
        }

        // The record carries its legacy key from the item.
        var record = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in item.Payload.EnumerateObject())
        {
            record[property.Name] = property.Value;
        }

        record["legacyKey"] = JsonSerializer.SerializeToElement(item.LegacyId);
        Guid? owner = record.TryGetValue("businessOwnerUserId", out var ownerElement) && Guid.TryParse(ownerElement.GetString(), out var ownerId) ? ownerId : null;
        try
        {
            var result = await imports.ImportAsync(
                kind, context.BatchId, JsonSerializer.SerializeToElement(new[] { record }), context.DryRun, owner, null, cancellationToken).ConfigureAwait(false);
            var outcome = result.Outcomes[0];
            return outcome.Outcome switch
            {
                "Loaded" => new ImportOutcome(ImportStatus.Imported, outcome.CoreId, null, outcome.Message),
                "Skipped-duplicate" => new ImportOutcome(ImportStatus.Imported, outcome.CoreId, null, "Already imported."),
                "PendingApproval" when context.DryRun => new ImportOutcome(ImportStatus.Imported, outcome.CoreId, null, "Would wait for a second approver."),
                "PendingApproval" => new ImportOutcome(ImportStatus.Failed, outcome.CoreId, "PLT-ERR-APPROVAL-PENDING", $"Waiting for approval {outcome.ApprovalRequestId}; redrive after it is decided."),
                _ => new ImportOutcome(ImportStatus.Failed, null, outcome.ErrorCode ?? Validation, outcome.Message),
            };
        }
        catch (DomainException ex)
        {
            return new ImportOutcome(ImportStatus.Failed, null, ex.Error.Code.Value, ex.Error.Detail);
        }
    }
}
