using System.Text.Json;
using CoreIns.Modules.Product.Contracts.Api;
using CoreIns.Modules.Product.Contracts.Events;
using CoreIns.Modules.Product.Domain;
using CoreIns.Modules.Product.Persistence;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Product.Commands;

/// <summary>Shared pieces of the product-governance (POG) commands, BO-PFC-06a (REQ-PFC-007, -148..-158).</summary>
internal static class PogSupport
{
    public const string Draft = "DRAFT";
    public const string Active = "ACTIVE";
    public const string Retired = "RETIRED";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ObjectRef Subject(Guid pogId) => new(ModuleCode.PFC, "Pog", pogId.ToString("D"));

    public static BusinessDate Today(IClock clock) => FallbackPlanner.AthensDate(clock.Now);

    public static string Serialize(PogMarket market) => JsonSerializer.Serialize(market, Json);

    public static PogMarket Market(string json) =>
        JsonSerializer.Deserialize<PogMarket>(json, Json) ?? new PogMarket { Summary = string.Empty, CustomerTypes = [] };

    public static bool ValidMarket(PogMarket? market) =>
        market is { Summary: { } summary, CustomerTypes: { } types }
        && !string.IsNullOrWhiteSpace(summary) && summary.Length <= 2000
        && types.Count <= 20 && types.All(t => !string.IsNullOrWhiteSpace(t) && t.Length <= 64);

    public static DomainError Invalid(string message) => DomainError.Of(ModuleCode.PFC, "INVALID-REQUEST", message);

    public static DomainError NotFound() => DomainError.Of(ModuleCode.PFC, "UNKNOWN-POG", "No POG record with this identifier.");

    public static string ReviewStatus(PogRow row, BusinessDate today) =>
        row.Status == Active && row.NextReviewDue < today ? "OVERDUE" : "CURRENT";

    public static PogRecord ToRecord(PogRow row, string productCode, BusinessDate today) => new()
    {
        PogId = row.PogId,
        ProductCode = productCode,
        Status = row.Status switch
        {
            Active => PogRecord.StatusValue.Active,
            Retired => PogRecord.StatusValue.Retired,
            _ => PogRecord.StatusValue.Draft,
        },
        TargetMarket = Market(row.TargetMarketJson),
        NegativeTargetMarket = Market(row.NegativeTargetMarketJson),
        DistributionStrategy = row.DistributionStrategy,
        ReviewCadenceMonths = row.ReviewCadenceMonths,
        LastReviewedOn = row.LastReviewedOn?.ToString(),
        NextReviewDue = row.NextReviewDue.ToString(),
        ReviewStatus = ReviewStatus(row, today) == "OVERDUE" ? PogRecord.ReviewStatusValue.Overdue : PogRecord.ReviewStatusValue.Current,
        RecordVersion = row.RecordVersion,
    };

    public static async Task<PogTestingSummary> TestingSummaryAsync(ProductDbContext db, Guid pogId, CancellationToken cancellationToken)
    {
        var tests = await db.PogTests.AsNoTracking().Where(t => t.PogId == pogId).Select(t => new { t.Result, t.TestedOn }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new PogTestingSummary
        {
            Total = tests.Count,
            Passed = tests.Count(t => t.Result == "PASS"),
            Failed = tests.Count(t => t.Result == "FAIL"),
            LastTestedOn = tests.Count == 0 ? null : tests.Max(t => t.TestedOn).ToString(),
        };
    }

    public static async Task<PogRow?> LockAsync(ProductDbContext db, Guid pogId, LegalEntityId legalEntity, CancellationToken cancellationToken) =>
        await db.Pogs
            .FromSql($"SELECT * FROM pfc.pog WHERE pog_id = {pogId} AND legal_entity_id = {legalEntity.Value} FOR UPDATE")
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public static async Task<DomainError?> TrySaveAsync(ProductDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return DomainError.Of(ModuleCode.PFC, "STALE", "The POG record changed meanwhile; reload and retry.");
        }
    }

    public static CommandAuditFacts Facts(Guid pogId, string productCode, object? before, object? after) => new()
    {
        ObjectRef = Subject(pogId),
        ObjectNumber = productCode,
        BusinessKeys = BusinessKeys.Empty.With("pogId", pogId.ToString("D")),
        Changes = after is null ? [] : AuditDiff.Compute(before, after),
    };

    public static object Snapshot(PogRow row) => new
    {
        status = row.Status,
        distributionStrategy = row.DistributionStrategy,
        reviewCadenceMonths = row.ReviewCadenceMonths,
        nextReviewDue = row.NextReviewDue.ToString(),
        lastReviewedOn = row.LastReviewedOn?.ToString(),
    };
}

/// <summary><c>pfc.Pog.update</c>: merge patch of the POG (record_version checked). A retired POG is final.</summary>
internal sealed record UpdatePog(Guid PogId, PogUpdateRequest Request) : ICommand<PogUpdateResponse>;

internal sealed class UpdatePogHandler(ProductDbContext db, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities)
    : ICommandHandler<UpdatePog, PogUpdateResponse>
{
    public async Task<Result<PogUpdateResponse>> HandleAsync(UpdatePog command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (request.RecordVersion < 1
            || request.TargetMarket is { } t && !PogSupport.ValidMarket(t)
            || request.NegativeTargetMarket is { } n && !PogSupport.ValidMarket(n)
            || request.DistributionStrategy is { } s && (string.IsNullOrWhiteSpace(s) || s.Length > 2000)
            || request.ReviewCadenceMonths is { } c && c is < 1 or > 60)
        {
            return PogSupport.Invalid("The POG patch has an invalid market, strategy, cadence or record version.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var row = await PogSupport.LockAsync(db, command.PogId, legalEntity, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return PogSupport.NotFound();
        }

        if (row.RecordVersion != request.RecordVersion)
        {
            return DomainError.Of(ModuleCode.PFC, "STALE", "The POG record changed meanwhile; reload and retry.");
        }

        if (row.Status == PogSupport.Retired)
        {
            return DomainError.Of(ModuleCode.PFC, "POG-STATE", "A retired POG cannot be changed.");
        }

        var newStatus = request.Status switch
        {
            PogUpdateRequest.StatusValue.Active => PogSupport.Active,
            PogUpdateRequest.StatusValue.Retired => PogSupport.Retired,
            PogUpdateRequest.StatusValue.Draft => PogSupport.Draft,
            _ => row.Status,
        };

        var before = PogSupport.Snapshot(row);
        if (request.TargetMarket is { } tm)
        {
            row.TargetMarketJson = PogSupport.Serialize(tm);
        }

        if (request.NegativeTargetMarket is { } nm)
        {
            row.NegativeTargetMarketJson = PogSupport.Serialize(nm);
        }

        if (request.DistributionStrategy is { } ds)
        {
            row.DistributionStrategy = ds.Trim();
        }

        if (request.ReviewCadenceMonths is { } cadence && cadence != row.ReviewCadenceMonths)
        {
            row.ReviewCadenceMonths = cadence;
            row.NextReviewDue = (row.LastReviewedOn ?? FallbackPlanner.AthensDate(row.CreatedAt)).AddMonths(cadence);
        }

        row.Status = newStatus;
        row.RecordVersion++;
        row.UpdatedAt = clock.Now;
        row.UpdatedBy = context.Actor.ToString();
        if (await PogSupport.TrySaveAsync(db, cancellationToken).ConfigureAwait(false) is { } error)
        {
            return error;
        }

        var productCode = await db.Products.AsNoTracking().Where(p => p.ProductId == row.ProductId).Select(p => p.Code).SingleAsync(cancellationToken).ConfigureAwait(false);
        return new PogUpdateResponse { Record = PogSupport.ToRecord(row, productCode, PogSupport.Today(clock)) };
    }
}

internal sealed class UpdatePogAuditor :ICommandAuditor<UpdatePog, PogUpdateResponse>
{
    public CommandAuditFacts Describe(UpdatePog command, Result<PogUpdateResponse>? result) =>
        PogSupport.Facts(command.PogId, result is { IsSuccess: true } ? result.Value.Value.Record.ProductCode : string.Empty, null,
            result is { IsSuccess: true } ? new { status = result.Value.Value.Record.Status.ToString(), strategy = result.Value.Value.Record.DistributionStrategy, cadence = result.Value.Value.Record.ReviewCadenceMonths, version = result.Value.Value.Record.RecordVersion } : null);
}

/// <summary><c>pfc.Pog.recordReview</c>: appends a review. CONFIRMED sets the next due date from the cadence; CHANGES_REQUIRED sends the POG back to DRAFT.</summary>
internal sealed record RecordPogReview(PogRecordReviewRequest Request) : ICommand<PogRecordReviewResponse>;

internal sealed class RecordPogReviewHandler(ProductDbContext db, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities)
    : ICommandHandler<RecordPogReview, PogRecordReviewResponse>
{
    public async Task<Result<PogRecordReviewResponse>> HandleAsync(RecordPogReview command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var today = PogSupport.Today(clock);
        if (request.RecordVersion < 1 || string.IsNullOrWhiteSpace(request.Notes) || request.Notes.Length > 2000
            || !BusinessDate.TryParse(request.ReviewedOn, out var reviewedOn) || reviewedOn > today)
        {
            return PogSupport.Invalid("A review needs notes, a record version and a review date that is not in the future.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var row = await PogSupport.LockAsync(db, request.PogId, legalEntity, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return PogSupport.NotFound();
        }

        if (row.RecordVersion != request.RecordVersion)
        {
            return DomainError.Of(ModuleCode.PFC, "STALE", "The POG record changed meanwhile; reload and retry.");
        }

        if (row.Status == PogSupport.Retired)
        {
            return DomainError.Of(ModuleCode.PFC, "POG-STATE", "A retired POG cannot be reviewed.");
        }

        var confirmed = request.Outcome == PogRecordReviewRequest.OutcomeValue.Confirmed;
        var review = new PogReviewRow
        {
            ReviewId = Guid.CreateVersion7(),
            PogId = row.PogId,
            ReviewedOn = reviewedOn,
            Outcome = confirmed ? "CONFIRMED" : "CHANGES_REQUIRED",
            Notes = request.Notes.Trim(),
            CreatedAt = clock.Now,
            CreatedBy = context.Actor.ToString(),
        };
        db.PogReviews.Add(review);

        if (row.LastReviewedOn is null || reviewedOn > row.LastReviewedOn)
        {
            row.LastReviewedOn = reviewedOn;
        }

        if (confirmed)
        {
            row.NextReviewDue = reviewedOn.AddMonths(row.ReviewCadenceMonths);
        }
        else
        {
            // Changes are required: the POG is not approved again until it is confirmed (fail closed); the due date stays so the alert keeps firing.
            row.Status = PogSupport.Draft;
        }

        row.RecordVersion++;
        row.UpdatedAt = clock.Now;
        row.UpdatedBy = context.Actor.ToString();
        if (await PogSupport.TrySaveAsync(db, cancellationToken).ConfigureAwait(false) is { } error)
        {
            return error;
        }

        var productCode = await db.Products.AsNoTracking().Where(p => p.ProductId == row.ProductId).Select(p => p.Code).SingleAsync(cancellationToken).ConfigureAwait(false);
        return new PogRecordReviewResponse { ReviewId = review.ReviewId, Record = PogSupport.ToRecord(row, productCode, today) };
    }
}

internal sealed class RecordPogReviewAuditor : ICommandAuditor<RecordPogReview, PogRecordReviewResponse>
{
    public CommandAuditFacts Describe(RecordPogReview command, Result<PogRecordReviewResponse>? result) =>
        PogSupport.Facts(command.Request.PogId, result is { IsSuccess: true } ? result.Value.Value.Record.ProductCode : string.Empty, null,
            result is { IsSuccess: true } ? new { outcome = command.Request.Outcome.ToString(), reviewedOn = command.Request.ReviewedOn, nextReviewDue = result.Value.Value.Record.NextReviewDue } : null);
}

/// <summary><c>pfc.Pog.recordTest</c>: appends one product test result.</summary>
internal sealed record RecordPogTest(PogRecordTestRequest Request) : ICommand<PogRecordTestResponse>;

internal sealed class RecordPogTestHandler(ProductDbContext db, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities)
    : ICommandHandler<RecordPogTest, PogRecordTestResponse>
{
    public async Task<Result<PogRecordTestResponse>> HandleAsync(RecordPogTest command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (string.IsNullOrWhiteSpace(request.Scenario) || request.Scenario.Length > 500 || request.Notes is { Length: > 2000 }
            || !BusinessDate.TryParse(request.TestedOn, out var testedOn) || testedOn > PogSupport.Today(clock))
        {
            return PogSupport.Invalid("A test needs a scenario and a test date that is not in the future.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var status = await db.Pogs.AsNoTracking().Where(p => p.PogId == request.PogId && p.LegalEntityId == legalEntity).Select(p => p.Status).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (status is null)
        {
            return PogSupport.NotFound();
        }

        if (status == PogSupport.Retired)
        {
            return DomainError.Of(ModuleCode.PFC, "POG-STATE", "A retired POG cannot be tested.");
        }

        var test = new PogTestRow
        {
            TestId = Guid.CreateVersion7(),
            PogId = request.PogId,
            TestedOn = testedOn,
            Scenario = request.Scenario.Trim(),
            Result = request.Result == PogRecordTestRequest.ResultValue.Pass ? "PASS" : "FAIL",
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            CreatedAt = clock.Now,
            CreatedBy = context.Actor.ToString(),
        };
        db.PogTests.Add(test);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new PogRecordTestResponse { TestId = test.TestId, TestingSummary = await PogSupport.TestingSummaryAsync(db, request.PogId, cancellationToken).ConfigureAwait(false) };
    }
}

internal sealed class RecordPogTestAuditor : ICommandAuditor<RecordPogTest, PogRecordTestResponse>
{
    public CommandAuditFacts Describe(RecordPogTest command, Result<PogRecordTestResponse>? result) =>
        PogSupport.Facts(command.Request.PogId, string.Empty, null,
            result is { IsSuccess: true } ? new { result = command.Request.Result.ToString(), testedOn = command.Request.TestedOn, scenario = command.Request.Scenario } : null);
}

/// <summary>A POG to load (the seed): no REST route. Created DRAFT; a product keeps one POG, a second load is a no-op.</summary>
public sealed record PogSeed(
    string Jurisdiction, string ProductCode, PogMarket TargetMarket, PogMarket NegativeTargetMarket, string DistributionStrategy, int ReviewCadenceMonths);

internal sealed record LoadPog(PogSeed Seed) : ICommand<string>;

internal sealed class LoadPogHandler(ProductDbContext db, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities) : ICommandHandler<LoadPog, string>
{
    public const string Created = "CREATED";
    public const string Unchanged = "UNCHANGED";

    public async Task<Result<string>> HandleAsync(LoadPog command, CancellationToken cancellationToken)
    {
        var seed = command.Seed;
        if (!PogSupport.ValidMarket(seed.TargetMarket) || !PogSupport.ValidMarket(seed.NegativeTargetMarket)
            || string.IsNullOrWhiteSpace(seed.DistributionStrategy) || seed.ReviewCadenceMonths is < 1 or > 60)
        {
            return PogSupport.Invalid("A POG needs target and negative target markets, a strategy and a review cadence of 1 to 60 months.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.LegalEntityId == legalEntity && p.Code == seed.ProductCode, cancellationToken).ConfigureAwait(false);
        if (product is null)
        {
            return DomainError.Of(ModuleCode.PFC, "UNKNOWN-PRODUCT", $"Product '{seed.ProductCode}' does not exist.");
        }

        if (await db.Pogs.AnyAsync(p => p.ProductId == product.ProductId, cancellationToken).ConfigureAwait(false))
        {
            return Unchanged;
        }

        var now = clock.Now;
        db.Pogs.Add(new PogRow
        {
            PogId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            Jurisdiction = seed.Jurisdiction,
            ProductId = product.ProductId,
            Status = PogSupport.Draft,
            TargetMarketJson = PogSupport.Serialize(seed.TargetMarket),
            NegativeTargetMarketJson = PogSupport.Serialize(seed.NegativeTargetMarket),
            DistributionStrategy = seed.DistributionStrategy.Trim(),
            ReviewCadenceMonths = seed.ReviewCadenceMonths,
            NextReviewDue = PogSupport.Today(clock).AddMonths(seed.ReviewCadenceMonths),
            RecordVersion = 1,
            CreatedAt = now,
            CreatedBy = context.Actor.ToString(),
            UpdatedAt = now,
            UpdatedBy = context.Actor.ToString(),
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Created;
    }
}

/// <summary>A regulatory code of a product coverage to load (REQ-PFC-005). Only <c>Settled</c> values are served in Production.</summary>
public sealed record RegulatoryMappingInput(
    string ProductCode, string CoverageCode, string Regime, string CodeList, string TaxonomyVersion, string Code, string LegalStatus);

/// <summary>Loads regulatory mappings for the caller's legal entity; an existing key (product, coverage, regime, list, version) is left as is.</summary>
internal sealed record LoadRegulatoryMappings(string Jurisdiction, IReadOnlyList<RegulatoryMappingInput> Items) : ICommand<int>;

internal sealed class LoadRegulatoryMappingsHandler(ProductDbContext db, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities)
    : ICommandHandler<LoadRegulatoryMappings, int>
{
    private static readonly string[] Statuses = ["Settled", "PendingOpinion", "Unverified"];

    public async Task<Result<int>> HandleAsync(LoadRegulatoryMappings command, CancellationToken cancellationToken)
    {
        if (command.Items.Any(i => new[] { i.ProductCode, i.CoverageCode, i.Regime, i.CodeList, i.TaxonomyVersion, i.Code }.Any(string.IsNullOrWhiteSpace) || !Statuses.Contains(i.LegalStatus)))
        {
            return PogSupport.Invalid("Every mapping needs product, coverage, regime, code list, version, code and a legal status of Settled, PendingOpinion or Unverified.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var known = (await db.RegulatoryMappings.Where(m => m.LegalEntityId == legalEntity)
                .Select(m => new { m.ProductCode, m.CoverageCode, m.Regime, m.CodeList, m.TaxonomyVersion }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(m => (m.ProductCode, m.CoverageCode, m.Regime, m.CodeList, m.TaxonomyVersion)).ToHashSet();
        var added = 0;
        foreach (var item in command.Items)
        {
            if (!known.Add((item.ProductCode, item.CoverageCode, item.Regime, item.CodeList, item.TaxonomyVersion)))
            {
                continue;
            }

            db.RegulatoryMappings.Add(new RegulatoryMappingRow
            {
                MappingId = Guid.CreateVersion7(),
                LegalEntityId = legalEntity,
                Jurisdiction = command.Jurisdiction,
                ProductCode = item.ProductCode,
                CoverageCode = item.CoverageCode,
                Regime = item.Regime,
                CodeList = item.CodeList,
                TaxonomyVersion = item.TaxonomyVersion,
                Code = item.Code,
                LegalStatus = item.LegalStatus,
                CreatedAt = clock.Now,
                CreatedBy = context.Actor.ToString(),
            });
            added++;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return added;
    }
}

/// <summary>
/// The overdue-review job step: for every ACTIVE POG whose next review date has passed and that has not been alerted for that date,
/// emits <c>ProductRegulatoryAlertRaisedV1</c> once. Returns how many alerts were raised. At-least-once safe (rows are locked and re-checked).
/// </summary>
internal sealed record RaisePogReviewAlerts : ICommand<int>;

internal sealed class RaisePogReviewAlertsHandler(
    ProductDbContext db, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities, IEventPublisher events)
    : ICommandHandler<RaisePogReviewAlerts, int>
{
    public const string AlertList = "POG-REVIEW";

    public async Task<Result<int>> HandleAsync(RaisePogReviewAlerts command, CancellationToken cancellationToken)
    {
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var today = PogSupport.Today(clock);
        var overdue = await db.Pogs
            .FromSql($"SELECT * FROM pfc.pog WHERE legal_entity_id = {legalEntity.Value} AND status = 'ACTIVE' AND next_review_due < {today.Value} AND (alert_raised_for IS NULL OR alert_raised_for <> next_review_due) FOR UPDATE")
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var pog in overdue)
        {
            var product = await db.Products.AsNoTracking().SingleAsync(p => p.ProductId == pog.ProductId, cancellationToken).ConfigureAwait(false);
            var versions = await db.Versions.AsNoTracking().Where(v => v.ProductId == pog.ProductId && v.Status == "LOCKED")
                .OrderBy(v => v.Major).ThenBy(v => v.Minor).Select(v => new { v.Major, v.Minor }).ToListAsync(cancellationToken).ConfigureAwait(false);
            events.Publish(new OutgoingEvent(
                EventDescriptor.From(ProductRegulatoryAlertRaisedV1.Descriptor),
                "Product",
                product.ProductId.Value.ToString(),
                new ProductRegulatoryAlertRaisedV1
                {
                    ProductCode = product.Code,
                    Versions = [.. versions.Select(v => new ProductVersionNumber(v.Major, v.Minor))],
                    KeyOrCodeList = AlertList,
                    EffectiveDate = pog.NextReviewDue,
                    ViolationCount = 1,
                },
                BusinessKeys.Empty.With("productId", product.ProductId.Value.ToString())));
            pog.AlertRaisedFor = pog.NextReviewDue;
        }

        if (overdue.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return overdue.Count;
    }
}
