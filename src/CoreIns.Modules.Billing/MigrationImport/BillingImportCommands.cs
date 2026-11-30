using System.Text.Json;
using System.Text.Json.Serialization;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Persistence;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Rules;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Billing.MigrationImport;

/// <summary><c>bil.Import.reverse</c>: removes the migrated receivables and mandates of one batch through <see cref="BillingMigrationReverser"/>.</summary>
internal sealed record ImportReverse(ImportReverseRequest Request) : ICommand<ImportReverseResponse>;

/// <summary><c>bil.Import.convertCurrency</c>: the changeover plan at the migration rate (report and residuals; nothing is posted).</summary>
internal sealed record ImportConvertCurrency(ImportConvertCurrencyRequest Request) : ICommand<ImportConvertCurrencyResponse>;

/// <summary><c>bil.Dsar.export</c>.</summary>
internal sealed record DsarExport(DsarExportRequest Request) : ICommand<DsarExportResponse>;

/// <summary><c>bil.Dsar.restrict</c>.</summary>
internal sealed record DsarRestrict(DsarRestrictRequest Request) : ICommand<DsarRestrictResponse>;

/// <summary><c>bil.Dsar.erase</c>: regulated billing records are restricted, never destroyed.</summary>
internal sealed record DsarErase(DsarEraseRequest Request) : ICommand<DsarEraseResponse>;

internal static class BillingImportJson
{
    private static readonly JsonSerializerOptions Dsar = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static DomainError Invalid(string message) => DomainError.Of(ModuleCode.BIL, "VALIDATION", message);

    public static JsonElement Of(object value) => JsonSerializer.SerializeToElement(value, SharedKernelJson.Options);

    public static string? Text(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static JsonElement DsarResult(DsarModuleResult result) =>
        JsonSerializer.SerializeToElement(new { module = result.Module, outcomes = result.Outcomes }, Dsar);

    /// <summary>The BIL participant by module key: the host may wrap it (hold-aware decorator), so never match on the concrete type.</summary>
    public static IDsarParticipant Participant(IEnumerable<IDsarParticipant> participants) =>
        participants.Single(p => string.Equals(p.Module, "BIL", StringComparison.Ordinal));
}

internal sealed class ImportReverseHandler(IEnumerable<IMigrationReverser> reversers, RequestContext context) : ICommandHandler<ImportReverse, ImportReverseResponse>
{
    public async Task<Result<ImportReverseResponse>> HandleAsync(ImportReverse command, CancellationToken cancellationToken)
    {
        if (command.Request.BatchId is not { } batchId || batchId == Guid.Empty)
        {
            // TODO(hardening): resolve sourceKey to a batch through MIG once it exposes a lookup; REST takes the batch id.
            return BillingImportJson.Invalid("batchId is required (sourceKey is not resolved by BIL).");
        }

        var reverser = reversers.OfType<BillingMigrationReverser>().Single();

        // Check first: a batch with an object that moved on is refused whole, nothing is removed (D-SL6-05). Idempotent: a batch already
        // reversed finds nothing and answers reversed = 0.
        var check = await reverser.ReverseAsync(batchId, true, cancellationToken).ConfigureAwait(false);
        if (check.Any(o => !o.Reversed))
        {
            return Blocked(batchId, check);
        }

        var outcomes = context.DryRun ? check : await reverser.ReverseAsync(batchId, false, cancellationToken).ConfigureAwait(false);
        if (outcomes.Any(o => !o.Reversed))
        {
            return Blocked(batchId, outcomes);
        }

        return new ImportReverseResponse
        {
            ReversalReportPerObject = BillingImportJson.Of(new
            {
                batchId, dryRun = context.DryRun, reversed = outcomes.Count,
                objects = outcomes.Select(o => new { o.ObjectType, o.CoreId, o.Reversed }),
            }),
        };
    }

    private static DomainError Blocked(Guid batchId, IReadOnlyList<ReversalOutcome> outcomes) =>
        DomainError.Of(
            ModuleCode.BIL,
            "LIVE-ACTIVITY",
            $"Batch {batchId} cannot be reversed: " + string.Join("; ", outcomes.Where(o => !o.Reversed).Select(o => $"{o.ObjectType} {o.CoreId}: {o.Message}")));
}

/// <summary>
/// Changeover plan (later markets): previews the migrated receivables of the old currency converted at the plan's rate, with the
/// residual (rounding difference against the plain total conversion). Nothing is changed: the migration tables carry no UPDATE grant.
/// TODO(hardening): the apply step (SECURITY DEFINER function, paired sub-ledger lines, set approval) once a changeover market exists.
/// </summary>
internal sealed class ImportConvertCurrencyHandler(BillingDbContext db, RequestContext context, ILegalEntityDirectory legalEntities)
    : ICommandHandler<ImportConvertCurrency, ImportConvertCurrencyResponse>
{
    public async Task<Result<ImportConvertCurrencyResponse>> HandleAsync(ImportConvertCurrency command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (!Currency.TryFromCode(request.FromCurrency, out var from) || !Currency.TryFromCode(request.ToCurrency, out var to) || from == to
            || request.Rate is not { } rate || rate <= 0m)
        {
            return DomainError.Of(ModuleCode.BIL, "PLAN", "The plan needs fromCurrency, a different toCurrency and a positive rate.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var query = db.MigrationReceivables.AsNoTracking().Where(r => r.LegalEntityId == legalEntity && r.Currency == from.Code);
        if (request.BatchId is { } batchId && batchId != Guid.Empty)
        {
            query = query.Where(r => r.BatchId == batchId);
        }

        var rows = await query.OrderBy(r => r.ImportedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        var lines = rows.Select(r => new
        {
            receivableId = r.ReceivableId, r.LegacyInvoiceNumber, outstandingBefore = r.OutstandingAmount,
            outstandingAfter = DecimalRounding.RoundTo(r.OutstandingAmount * rate, to.MinorUnits, DecimalRounding.DefaultMoneyMode),
            collected = r.CollectedAmount,
        }).ToList();
        var totalBefore = lines.Sum(l => l.outstandingBefore);
        var totalAfter = lines.Sum(l => l.outstandingAfter);
        var residual = totalAfter - DecimalRounding.RoundTo(totalBefore * rate, to.MinorUnits, DecimalRounding.DefaultMoneyMode);
        return new ImportConvertCurrencyResponse
        {
            ConversionReport = BillingImportJson.Of(new
            {
                planId = request.PlanId, fromCurrency = from.Code, toCurrency = to.Code, rate, applied = false, lineCount = lines.Count, totalBefore, totalAfter, lines,
            }),
            Residuals = BillingImportJson.Of(new
            {
                roundingResidual = residual,
                withCollections = lines.Where(l => l.collected > 0m).Select(l => l.receivableId),
            }),
        };
    }
}

internal sealed class DsarExportHandler(IEnumerable<IDsarParticipant> participants, RequestContext context) : ICommandHandler<DsarExport, DsarExportResponse>
{
    public async Task<Result<DsarExportResponse>> HandleAsync(DsarExport command, CancellationToken cancellationToken)
    {
        if (command.Request.PartyId is not { } party || party.Value == Guid.Empty)
        {
            return BillingImportJson.Invalid("partyId is required.");
        }

        var result = await BillingImportJson.Participant(participants)
            .ExportAsync(SubjectRef.ForParty(party), new DsarContext(Guid.NewGuid(), context.Actor.ToString(), null), cancellationToken).ConfigureAwait(false);
        return new DsarExportResponse
        {
            Export = result.ExportPayload is { } payload ? JsonDocument.Parse(payload).RootElement.Clone() : null,
            Outcome = BillingImportJson.DsarResult(result),
        };
    }
}

internal sealed class DsarRestrictHandler(IEnumerable<IDsarParticipant> participants) : ICommandHandler<DsarRestrict, DsarRestrictResponse>
{
    public async Task<Result<DsarRestrictResponse>> HandleAsync(DsarRestrict command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (request.PartyId is not { } party || party.Value == Guid.Empty)
        {
            return BillingImportJson.Invalid("partyId is required.");
        }

        DateOnly? end = null;
        if (BillingImportJson.Text(request.Scope, "retentionEnd") is { } text)
        {
            if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
            {
                return BillingImportJson.Invalid("scope.retentionEnd must be a date (yyyy-MM-dd).");
            }

            end = parsed;
        }

        var result = await BillingImportJson.Participant(participants)
            .RestrictAsync(SubjectRef.ForParty(party), BillingImportJson.Text(request.Scope, "reason") ?? "DSAR_RESTRICTION", BillingImportJson.Text(request.Scope, "legalBasis") ?? string.Empty, end, cancellationToken)
            .ConfigureAwait(false);
        return new DsarRestrictResponse { RestrictionOutcomePerObjectReason = BillingImportJson.DsarResult(result) };
    }
}

internal sealed class DsarEraseHandler(IEnumerable<IDsarParticipant> participants, RequestContext context) : ICommandHandler<DsarErase, DsarEraseResponse>
{
    public async Task<Result<DsarEraseResponse>> HandleAsync(DsarErase command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (request.PartyId is not { } party || party.Value == Guid.Empty)
        {
            return BillingImportJson.Invalid("partyId is required.");
        }

        var caseId = request.DsarId is { } dsar && dsar.Value != Guid.Empty ? dsar.Value : Guid.NewGuid();
        var result = await BillingImportJson.Participant(participants)
            .EraseAsync(SubjectRef.ForParty(party), new DsarContext(caseId, context.Actor.ToString(), null), cancellationToken).ConfigureAwait(false);
        return new DsarEraseResponse { PerObjectOutcome = BillingImportJson.DsarResult(result) };
    }
}
