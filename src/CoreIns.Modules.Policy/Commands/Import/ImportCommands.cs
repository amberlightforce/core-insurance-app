using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Modules.Policy.MigrationImport;
using CoreIns.Modules.Policy.Persistence;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Rules;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Policy.Commands.Import;

/// <summary><c>pol.Import.policy</c> (BO-POL-12): imports one legacy in-force policy through the migration importer. Idempotent by source key.</summary>
internal sealed record ImportPolicy(ImportPolicyRequest Request) : ICommand<ImportPolicyResponse>;

/// <summary><c>pol.Import.term</c>: the renewal-based conversion of a legacy policy (mode forced to RENEWAL_BASED).</summary>
internal sealed record ImportTerm(ImportTermRequest Request) : ICommand<ImportTermResponse>;

/// <summary><c>pol.Import.reverse</c>: named reversal by batch or by source keys, per-object outcome.</summary>
internal sealed record ImportReverse(ImportReverseRequest Request) : ICommand<ImportReverseResponse>;

/// <summary><c>pol.Import.convertCurrency</c>: currency changeover plan, previewed on the charge lines.</summary>
internal sealed record ImportConvertCurrency(ImportConvertCurrencyRequest Request) : ICommand<ImportConvertCurrencyResponse>;

internal static class ImportJson
{
    public static DomainError Invalid(string message) => DomainError.Of(ModuleCode.POL, "VALIDATION", message);

    public static JsonElement Of(object value) => JsonSerializer.SerializeToElement(value, SharedKernelJson.Options);

    public static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>Shared run of the policy and term imports: source key, mode, idempotency by legacy number, dry run.</summary>
internal sealed class PolicyImportRunner(IEnumerable<IMigrationImporter> importers, PolicyDbContext db, RequestContext context, ILegalEntityDirectory legalEntities)
{
    public async Task<Result<JsonElement>> RunAsync(JsonElement? legacyPayload, string? sourceKey, Guid? batch, string? forcedMode, CancellationToken cancellationToken)
    {
        if (legacyPayload is not { ValueKind: JsonValueKind.Object } element)
        {
            return ImportJson.Invalid("legacyPayload (the legacy policy) is required.");
        }

        var payloadNumber = ImportJson.Text(element, "legacyNumber");
        if (!string.IsNullOrWhiteSpace(sourceKey) && !string.IsNullOrWhiteSpace(payloadNumber) && !string.Equals(sourceKey, payloadNumber, StringComparison.Ordinal))
        {
            return ImportJson.Invalid("sourceKey and legacyPayload.legacyNumber differ.");
        }

        var number = string.IsNullOrWhiteSpace(sourceKey) ? payloadNumber : sourceKey;
        if (string.IsNullOrWhiteSpace(number))
        {
            return ImportJson.Invalid("sourceKey (the legacy policy number) is required.");
        }

        if (batch == Guid.Empty)
        {
            return ImportJson.Invalid("batchId must not be empty.");
        }

        var node = JsonNode.Parse(element.GetRawText())!.AsObject();
        node["legacyNumber"] = number;
        if (forcedMode is not null)
        {
            if (node["mode"]?.GetValue<string>() is { } mode && !string.Equals(mode, forcedMode, StringComparison.Ordinal))
            {
                return ImportJson.Invalid($"pol.Import.term imports mode {forcedMode} only.");
            }

            node["mode"] = forcedMode;
        }

        // Importing twice answers the policy of the first import (idempotent by legacy number).
        var entity = JobSupport.LegalEntity(context, legalEntities);
        var existing = await db.MigrationImports.AsNoTracking().SingleOrDefaultAsync(m => m.LegalEntityId == entity && m.LegacyNumber == number, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return ImportJson.Of(new { status = "ALREADY_IMPORTED", legacyNumber = number, policyId = existing.PolicyId.Value, batchId = existing.BatchId, mode = existing.Mode });
        }

        var batchId = batch ?? Guid.NewGuid();
        var importer = importers.OfType<PolicyMigrationImporter>().Single();
        var item = new MigrationImportItem(PolicyImportModes.ObjectType, number, JsonSerializer.SerializeToElement(node));
        var outcome = await importer.ImportAsync(item, new MigrationImportContext(batchId, context.DryRun, null), cancellationToken).ConfigureAwait(false);
        if (outcome.Status != ImportStatus.Imported || (outcome.CoreId is null && !context.DryRun))
        {
            return ImportJson.Invalid($"{outcome.ErrorCode}: {outcome.Message}");
        }

        return context.DryRun
            ? ImportJson.Of(new { status = "WOULD_IMPORT", legacyNumber = number, batchId, message = outcome.Message })
            : ImportJson.Of(new { status = "IMPORTED", legacyNumber = number, policyId = outcome.CoreId, batchId, message = outcome.Message });
    }
}

internal sealed class ImportPolicyHandler(PolicyImportRunner runner) : ICommandHandler<ImportPolicy, ImportPolicyResponse>
{
    public async Task<Result<ImportPolicyResponse>> HandleAsync(ImportPolicy command, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(command.Request.LegacyPayload, command.Request.SourceKey, command.Request.BatchId, null, cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? result.Error! : new ImportPolicyResponse { Outcome = result.Value };
    }
}

internal sealed class ImportTermHandler(PolicyImportRunner runner) : ICommandHandler<ImportTerm, ImportTermResponse>
{
    public async Task<Result<ImportTermResponse>> HandleAsync(ImportTerm command, CancellationToken cancellationToken)
    {
        // TODO(hardening): importing a further term onto an already imported policy; today a term import creates the policy with its renewal term.
        var result = await runner.RunAsync(command.Request.LegacyPayload, command.Request.SourceKey, command.Request.BatchId, PolicyImportModes.RenewalBased, cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? result.Error! : new ImportTermResponse { Outcome = result.Value };
    }
}

internal sealed class ImportReverseHandler(IEnumerable<IMigrationReverser> reversers, RequestContext context) : ICommandHandler<ImportReverse, ImportReverseResponse>
{
    public async Task<Result<ImportReverseResponse>> HandleAsync(ImportReverse command, CancellationToken cancellationToken)
    {
        var reverser = reversers.OfType<PolicyMigrationReverser>().Single();
        var request = command.Request;
        IReadOnlyList<ReversalOutcome> outcomes;
        if (request.ImportBatchId is { } batchId && request.SourceKeys is null)
        {
            if (batchId == Guid.Empty)
            {
                return ImportJson.Invalid("importBatchId must not be empty.");
            }

            outcomes = await reverser.ReverseAsync(batchId, context.DryRun, cancellationToken).ConfigureAwait(false);
        }
        else if (request.ImportBatchId is null && request.SourceKeys is { ValueKind: JsonValueKind.Array } keys)
        {
            var legacy = keys.EnumerateArray().Select(k => k.ValueKind == JsonValueKind.String ? k.GetString() : null).ToList();
            if (legacy.Count == 0 || legacy.Any(string.IsNullOrWhiteSpace))
            {
                return ImportJson.Invalid("sourceKeys must be a non-empty array of legacy policy numbers.");
            }

            outcomes = await reverser.ReverseKeysAsync([.. legacy.Select(k => k!)], context.DryRun, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return ImportJson.Invalid("Exactly one of importBatchId or sourceKeys (an array) is required.");
        }

        // Per object: reversed, or refused with the reason (post-migration activity). A refused policy never stops the others.
        return new ImportReverseResponse
        {
            PerObjectOutcome = ImportJson.Of(new
            {
                dryRun = context.DryRun,
                reversed = outcomes.Count(o => o.Reversed),
                refused = outcomes.Count(o => !o.Reversed),
                policies = outcomes.Select(o => new { policyId = o.CoreId, reversed = o.Reversed, errorCode = o.ErrorCode, reason = o.Message }),
            }),
        };
    }
}

/// <summary>
/// Currency changeover plan (later markets): previews the written charge lines of every policy in the old currency converted at the plan's
/// rate. Nothing is posted or changed. TODO(hardening): stored plans (<c>planId</c>) and the apply step (paired lines per policy, set approval)
/// once a changeover market exists.
/// </summary>
internal sealed class ImportConvertCurrencyHandler(PolicyDbContext db, RequestContext context, ILegalEntityDirectory legalEntities)
    : ICommandHandler<ImportConvertCurrency, ImportConvertCurrencyResponse>
{
    public async Task<Result<ImportConvertCurrencyResponse>> HandleAsync(ImportConvertCurrency command, CancellationToken cancellationToken)
    {
        if (command.Request.Plan is not { ValueKind: JsonValueKind.Object } plan
            || !Currency.TryFromCode(ImportJson.Text(plan, "fromCurrency"), out var from) || !Currency.TryFromCode(ImportJson.Text(plan, "toCurrency"), out var to) || from == to
            || !plan.TryGetProperty("rate", out var rateElement) || !rateElement.TryGetDecimal(out var rate) || rate <= 0m)
        {
            return ImportJson.Invalid("plan (fromCurrency, a different toCurrency and a positive rate) is required; stored plans (planId) are not built yet.");
        }

        var entity = JobSupport.LegalEntity(context, legalEntities);
        var rows = await db.ChargeLines.AsNoTracking().Where(c => c.LegalEntityId == entity && c.Currency == from.Code)
            .GroupBy(c => c.PolicyId).Select(g => new { PolicyId = g.Key, Amount = g.Sum(c => c.Amount) }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var policies = rows.Where(r => r.Amount != 0m).OrderBy(r => r.PolicyId.Value)
            .Select(r => new { policyId = r.PolicyId.Value, before = r.Amount, after = DecimalRounding.RoundTo(r.Amount * rate, to.MinorUnits, DecimalRounding.DefaultMoneyMode) }).ToList();
        return new ImportConvertCurrencyResponse
        {
            ConversionReport = ImportJson.Of(new
            {
                fromCurrency = from.Code, toCurrency = to.Code, rate, applied = false, policyCount = policies.Count,
                totalBefore = policies.Sum(p => p.before), totalAfter = policies.Sum(p => p.after), policies,
            }),
        };
    }
}
