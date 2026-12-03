using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Modules.Rating.Commands;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Platform.Context;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using Dapper;

namespace CoreIns.Modules.Rating.MigrationImport;

/// <summary>
/// <c>IMigrationImporter</c> for module RAT (BO-RAT-13): stores the legacy rating of a migrated policy (legacy premium, per-coverage split,
/// factors) as a read-only <c>rat.legacy_rating</c> record, origin=MIGRATION, for the renewal comparison. Nothing is re-rated: amounts are taken
/// as given and must already be at the currency's minor units. A repeated legacy number is refused (the unique index; the framework's xref
/// normally answers it first). The object type is <c>LegacyRating</c>, the legacy id the legacy policy number.
/// </summary>
internal sealed class RatingMigrationImporter(DbSession session, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock) : IMigrationImporter
{
    public const string ObjectType = "LegacyRating";
    private const string Validation = "MIG-ERR-VALIDATION";

    public string ModuleName => "RAT";

    public async Task<ImportOutcome> ImportAsync(MigrationImportItem item, MigrationImportContext importContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(importContext);
        if (!string.Equals(item.ObjectType, ObjectType, StringComparison.Ordinal))
        {
            return Failed(Validation, $"RAT imports object type {ObjectType}, not '{item.ObjectType}'.");
        }

        LegacyRatingBreakdown? payload;
        try
        {
            payload = item.Payload.Deserialize<LegacyRatingBreakdown>(SharedKernelJson.Options);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException)
        {
            return Failed(Validation, "The legacy rating is not valid: " + ex.Message);
        }

        if (payload is null)
        {
            return Failed(Validation, "The legacy rating payload is empty.");
        }

        if (Validate(payload, item.LegacyId) is { } problem)
        {
            return Failed(Validation, problem);
        }

        if (importContext.DryRun)
        {
            return new ImportOutcome(ImportStatus.Imported, null, null, "Would store the legacy rating.");
        }

        var id = EntityIds.NewGuid();
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var written = await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO rat.legacy_rating (legacy_rating_id, legal_entity_id, source_key, policy_id, product_code, currency, rated_on, legacy_premium, legacy_tax_total,
                                           coverages, factors, batch_id, origin, imported_at, imported_by)
            VALUES (@id, @entity, @key, @policy, @product, @currency, @ratedOn, @premium, @tax, @coverages::jsonb, @factors::jsonb, @batch, 'MIGRATION', @now, @actor)
            ON CONFLICT (legal_entity_id, source_key) DO NOTHING
            """,
            new
            {
                id,
                entity = LifecycleSupport.LegalEntityOf(context, legalEntities),
                key = payload.SourceKey,
                policy = payload.PolicyId?.Value,
                product = payload.ProductCode,
                currency = payload.LegacyPremium.Currency.Code,
                ratedOn = payload.RatedOn?.Value.ToDateTime(TimeOnly.MinValue),
                premium = payload.LegacyPremium.Amount,
                tax = payload.LegacyTaxTotal?.Amount,
                coverages = JsonSerializer.Serialize((payload.Coverages ?? []).Select(c => new { coverageCode = c.CoverageCode, amount = Text(c.Premium.Amount) })),
                factors = JsonSerializer.Serialize((payload.Factors ?? []).Select(f => new { code = f.Code, value = Text(f.Value), label = f.Label })),
                batch = importContext.BatchId,
                now = clock.Now.ToUtcDateTime(),
                actor = context.Actor.ToString(),
            }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return written == 0
            ? Failed("MIG-ERR-DUPLICATE", $"A legacy rating for '{payload.SourceKey}' already exists.")
            : new ImportOutcome(ImportStatus.Imported, id);
    }

    /// <summary>Checks one breakdown; the reason it is refused, or null. Money is exact: nothing is rounded or defaulted.</summary>
    internal static string? Validate(LegacyRatingBreakdown payload, string? legacyId)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (string.IsNullOrWhiteSpace(payload.SourceKey) || string.IsNullOrWhiteSpace(payload.ProductCode))
        {
            return "sourceKey (the legacy policy number) and productCode are required.";
        }

        if (!string.IsNullOrEmpty(legacyId) && !string.Equals(legacyId, payload.SourceKey, StringComparison.Ordinal))
        {
            return $"sourceKey '{payload.SourceKey}' differs from the legacy id '{legacyId}'.";
        }

        if (payload.PolicyId is { } policy && policy.Value == Guid.Empty)
        {
            return $"{payload.SourceKey}: policyId must not be empty.";
        }

        var premium = payload.LegacyPremium;
        if (premium.IsNegative || !premium.IsRoundedToMinorUnits)
        {
            return $"{payload.SourceKey}: legacyPremium must be zero or more, at the currency's minor units.";
        }

        if (payload.LegacyTaxTotal is { } tax && (tax.Currency != premium.Currency || tax.IsNegative || !tax.IsRoundedToMinorUnits))
        {
            return $"{payload.SourceKey}: legacyTaxTotal must be zero or more, in the premium's currency, at its minor units.";
        }

        if (payload.Coverages is { Count: > 0 } coverages)
        {
            if (coverages.Any(c => string.IsNullOrWhiteSpace(c.CoverageCode) || c.Premium.Currency != premium.Currency || c.Premium.IsNegative || !c.Premium.IsRoundedToMinorUnits))
            {
                return $"{payload.SourceKey}: every coverage needs a code and a non-negative premium in the premium's currency, at its minor units.";
            }

            if (coverages.Select(c => c.CoverageCode).Distinct(StringComparer.Ordinal).Count() != coverages.Count)
            {
                return $"{payload.SourceKey}: a coverage code appears twice.";
            }

            if (coverages.Sum(c => c.Premium.Amount) != premium.Amount)
            {
                return $"{payload.SourceKey}: the coverages do not add up to legacyPremium.";
            }
        }

        if (payload.Factors is { Count: > 0 } factors && (factors.Any(f => string.IsNullOrWhiteSpace(f.Code)) || factors.Select(f => f.Code).Distinct(StringComparer.Ordinal).Count() != factors.Count))
        {
            return $"{payload.SourceKey}: every factor needs a distinct code.";
        }

        return null;
    }

    private static string Text(decimal amount) => amount.ToString(CultureInfo.InvariantCulture);

    private static ImportOutcome Failed(string code, string message) => new(ImportStatus.Failed, null, code, message);
}
