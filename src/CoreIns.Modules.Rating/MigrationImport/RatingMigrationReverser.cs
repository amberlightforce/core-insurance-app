using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Platform.Context;
using CoreIns.Platform.Persistence;
using Dapper;

namespace CoreIns.Modules.Rating.MigrationImport;

/// <summary>
/// <c>IMigrationReverser</c> for module RAT (D-SL6-05, BO-RAT-13). A legacy rating is a read-only record nothing depends on yet, so every
/// record of the batch is reversible. The delete runs in <c>rat.reverse_legacy_rating</c> (SECURITY DEFINER): the app role has no DELETE grant.
/// TODO(hardening): block the reversal once a renewal comparison has been issued against the record.
/// </summary>
internal sealed class RatingMigrationReverser(DbSession session, RequestContext context, ILegalEntityDirectory legalEntities) : IMigrationReverser
{
    public string ModuleName => "RAT";

    public async Task<IReadOnlyList<ReversalOutcome>> ReverseAsync(Guid batchId, bool dryRun, CancellationToken cancellationToken)
    {
        var entity = Commands.LifecycleSupport.LegalEntityOf(context, legalEntities);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var ids = (await connection.QueryAsync<Guid>(new CommandDefinition(
            "SELECT legacy_rating_id FROM rat.legacy_rating WHERE batch_id = @batchId AND legal_entity_id = @entity ORDER BY imported_at, legacy_rating_id",
            new { batchId, entity }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
        var outcomes = new List<ReversalOutcome>(ids.Count);
        foreach (var id in ids)
        {
            var removed = dryRun || await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT rat.reverse_legacy_rating(@id)", new { id }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            outcomes.Add(removed
                ? new ReversalOutcome(RatingMigrationImporter.ObjectType, id, true)
                : new ReversalOutcome(RatingMigrationImporter.ObjectType, id, false, MigrationReversalCodes.Blocked, "The record is gone or no longer a migrated record."));
        }

        return outcomes;
    }
}
