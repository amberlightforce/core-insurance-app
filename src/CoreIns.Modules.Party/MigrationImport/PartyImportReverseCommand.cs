using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel;
using CoreIns.Platform.Errors;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Party.MigrationImport;

/// <summary>
/// <c>pty.Import.reverse</c> (BO-PTY-14): reverses the parties and contact points a migration batch created (by batch id) or named
/// migrated objects (by id), for MIG rollback. The importer itself runs through the MIG batch framework (<see cref="PartyMigrationImporter"/>:
/// every party is created through <c>pty.Party.create</c>, so duplicate detection and screening apply as for a live create). Dry run checks only.
/// </summary>
internal sealed record ImportReverse(ImportReverseRequest Request) : ICommand<ImportReverseResponse>;

internal sealed class ImportReverseHandler(IEnumerable<IMigrationReverser> reversers, RequestContext context) : ICommandHandler<ImportReverse, ImportReverseResponse>
{
    public async Task<Result<ImportReverseResponse>> HandleAsync(ImportReverse command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var byBatch = request.ImportBatchId is { } batch && batch != Guid.Empty;
        var byObjects = request.ObjectIds is { Count: > 0 };
        if (byBatch == byObjects)
        {
            return DomainError.Of(ModuleCode.PTY, "VALIDATION", "Give either importBatchId or objectIds.");
        }

        var reverser = reversers.OfType<PartyMigrationReverser>().Single();
        var outcomes = byBatch
            ? await reverser.ReverseAsync(request.ImportBatchId!.Value, context.DryRun, cancellationToken).ConfigureAwait(false)
            : await reverser.ReverseObjectsAsync(request.ObjectIds!, context.DryRun, cancellationToken).ConfigureAwait(false);

        if (outcomes.Count == 0 || outcomes.All(o => o.ErrorCode == "NOT-MIGRATED"))
        {
            return DomainError.Of(ModuleCode.PTY, "NOT-MIGRATED", byBatch ? "The batch created no party or contact point here." : "None of the objects was created by a migration.");
        }

        if (outcomes.All(o => !o.Reversed))
        {
            return DomainError.Of(
                ModuleCode.PTY, "LIVE-DEPENDANT",
                "Nothing could be reversed: " + string.Join("; ", outcomes.Select(o => $"{o.CoreId}: {o.Message}")));
        }

        return new ImportReverseResponse
        {
            DryRun = context.DryRun,
            Outcomes =
            [
                .. outcomes.Select(o => new ImportReverseOutcome
                {
                    ObjectId = o.CoreId,
                    ObjectType = o.ObjectType,
                    Reversed = o.Reversed,
                    ReasonCode = o.Reversed ? null : o.ErrorCode,
                    Reason = o.Reversed ? null : o.Message,
                }),
            ],
        };
    }
}
