using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Modules.Rating.MigrationImport;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Dapper;
using FluentValidation;

namespace CoreIns.Modules.Rating.Commands;

/// <summary><c>rat.LegacyRating.import</c> (BO-RAT-13): stores the legacy rating of migrated policies as read-only records for the renewal comparison. Idempotent by legacy policy number; dry run supported.</summary>
internal sealed record ImportLegacyRatings(LegacyRatingImportRequest Request) : ICommand<LegacyRatingImportResponse>;

internal sealed class ImportLegacyRatingsValidator : AbstractValidator<ImportLegacyRatings>
{
    public ImportLegacyRatingsValidator()
    {
        RuleFor(c => c.Request.LegacyBreakdowns).NotNull().Must(b => b is { Count: >= 1 and <= 500 }).WithMessage("Send between 1 and 500 legacy breakdowns.");
        RuleFor(c => c.Request.BatchId).Must(b => b is null || b.Value != Guid.Empty).WithMessage("batchId must not be empty.");
    }
}

/// <summary>
/// All-or-nothing: every breakdown is validated by the importer and one refusal (or a source key twice in the request) fails the request
/// with <c>RAT-ERR-IMPORT-INVALID</c>, naming each problem; the transaction then rolls back what came before. A legacy number already
/// imported is answered ALREADY_IMPORTED and left untouched.
/// </summary>
internal sealed class ImportLegacyRatingsHandler(DbSession session, RequestContext context, ILegalEntityDirectory legalEntities, RatingMigrationImporter importer)
    : ICommandHandler<ImportLegacyRatings, LegacyRatingImportResponse>
{
    private const int MaxReported = 10;

    public async Task<Result<LegacyRatingImportResponse>> HandleAsync(ImportLegacyRatings command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var breakdowns = request.LegacyBreakdowns;
        var batchId = request.BatchId ?? EntityIds.NewGuid();
        var errors = new List<string>();

        var keys = breakdowns.Select(b => b.SourceKey).ToList();
        foreach (var repeated in keys.GroupBy(k => k, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            errors.Add($"{repeated.Key}: the source key appears {repeated.Count()} times in the request.");
        }

        var entity = LifecycleSupport.LegalEntityOf(context, legalEntities);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var existing = (await connection.QueryAsync<(string SourceKey, Guid LegacyRatingId)>(new CommandDefinition(
            "SELECT source_key AS SourceKey, legacy_rating_id AS LegacyRatingId FROM rat.legacy_rating WHERE legal_entity_id = @entity AND source_key = ANY(@keys)",
            new { entity, keys = keys.ToArray() }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false))
            .ToDictionary(r => r.SourceKey, r => r.LegacyRatingId, StringComparer.Ordinal);

        var items = new List<LegacyRatingImportItem>(breakdowns.Count);
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (var breakdown in breakdowns)
        {
            if (existing.TryGetValue(breakdown.SourceKey, out var existingId))
            {
                items.Add(new LegacyRatingImportItem { SourceKey = breakdown.SourceKey, Status = LegacyRatingImportItem.StatusValue.AlreadyImported, LegacyRatingId = existingId });
                continue;
            }

            if (!written.Add(breakdown.SourceKey))
            {
                continue; // a repeat within the request is reported once above
            }

            var outcome = await importer.ImportAsync(
                new MigrationImportItem(RatingMigrationImporter.ObjectType, breakdown.SourceKey, SharedKernelJsonElement(breakdown)),
                new MigrationImportContext(batchId, context.DryRun, null), cancellationToken).ConfigureAwait(false);
            if (outcome.Status != ImportStatus.Imported)
            {
                errors.Add($"{breakdown.SourceKey}: {outcome.ErrorCode}: {outcome.Message}");
                continue;
            }

            items.Add(new LegacyRatingImportItem
            {
                SourceKey = breakdown.SourceKey,
                Status = context.DryRun ? LegacyRatingImportItem.StatusValue.WouldImport : LegacyRatingImportItem.StatusValue.Imported,
                LegacyRatingId = outcome.CoreId,
            });
        }

        if (errors.Count > 0)
        {
            var shown = string.Join(" ", errors.Take(MaxReported));
            var more = errors.Count > MaxReported ? $" (+{errors.Count - MaxReported} more)" : string.Empty;
            return DomainError.Of(ModuleCode.RAT, "IMPORT-INVALID", $"{errors.Count} legacy breakdown(s) refused, nothing imported: {shown}{more}");
        }

        return new LegacyRatingImportResponse
        {
            BatchId = batchId,
            DryRun = context.DryRun,
            Imported = items.Count(i => i.Status != LegacyRatingImportItem.StatusValue.AlreadyImported),
            AlreadyImported = items.Count(i => i.Status == LegacyRatingImportItem.StatusValue.AlreadyImported),
            Items = items,
        };
    }

    private static System.Text.Json.JsonElement SharedKernelJsonElement(LegacyRatingBreakdown breakdown) =>
        System.Text.Json.JsonSerializer.SerializeToElement(breakdown, CoreIns.SharedKernel.Json.SharedKernelJson.Options);
}

internal sealed class ImportLegacyRatingsAuditor : ICommandAuditor<ImportLegacyRatings, LegacyRatingImportResponse>
{
    public CommandAuditFacts Describe(ImportLegacyRatings command, Result<LegacyRatingImportResponse>? result) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.RAT, "LegacyRating", (result is { IsSuccess: true } ok ? ok.Value.BatchId : command.Request.BatchId ?? Guid.Empty).ToString("D")),
        BusinessKeys = BusinessKeys.Empty.With("count", command.Request.LegacyBreakdowns.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        Changes = result is { IsSuccess: true } done
            ? AuditDiff.Compute(null, new { batch = done.Value.BatchId, done.Value.Imported, done.Value.AlreadyImported, dryRun = done.Value.DryRun })
            : [],
    };
}
