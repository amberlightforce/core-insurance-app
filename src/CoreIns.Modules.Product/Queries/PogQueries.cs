using CoreIns.Modules.Product.Commands;
using CoreIns.Modules.Product.Contracts.Api;
using CoreIns.Modules.Product.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace CoreIns.Modules.Product.Queries;

/// <summary>
/// <c>pfc.Pog.get</c> (REQ-PFC-007) and <c>pfc.RegulatoryMapping.get</c> (REQ-PFC-005). Every query is filtered by the caller's legal
/// entity. Regulatory mappings that are not Settled are refused in Production (PITFALLS 36: the gate is <c>== Settled</c>).
/// </summary>
internal sealed class PogQueries(ProductDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IHostEnvironment environment)
{
    public async Task<Result<PogGetResponse>> GetPogAsync(string? product, string? includeDistributorPack, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(product))
        {
            return DomainError.Of(ModuleCode.PFC, "INVALID-REQUEST", "The product code is required.");
        }

        var legalEntity = LegalEntity();
        var productRow = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.LegalEntityId == legalEntity && p.Code == product, cancellationToken).ConfigureAwait(false);
        if (productRow is null)
        {
            return DomainError.Of(ModuleCode.PFC, "UNKNOWN-PRODUCT", $"Product '{product}' does not exist.");
        }

        var pog = await db.Pogs.AsNoTracking().FirstOrDefaultAsync(p => p.ProductId == productRow.ProductId, cancellationToken).ConfigureAwait(false);
        if (pog is null)
        {
            return PogSupport.NotFound();
        }

        var today = PogSupport.Today(clock);
        var record = PogSupport.ToRecord(pog, productRow.Code, today);
        var wantsPack = string.Equals(includeDistributorPack, "true", StringComparison.OrdinalIgnoreCase);
        return new PogGetResponse
        {
            Pog = record,
            TestingSummary = await PogSupport.TestingSummaryAsync(db, pog.PogId, cancellationToken).ConfigureAwait(false),
            DistributorPack = wantsPack
                ? new PogDistributorPack
                {
                    TargetMarket = record.TargetMarket,
                    NegativeTargetMarket = record.NegativeTargetMarket,
                    DistributionStrategy = record.DistributionStrategy,
                    ReviewStatus = record.ReviewStatus == PogRecord.ReviewStatusValue.Overdue ? PogDistributorPack.ReviewStatusValue.Overdue : PogDistributorPack.ReviewStatusValue.Current,
                }
                : null,
        };
    }

    /// <summary>The regulatory codes of the product behind artefact hash <paramref name="hash"/>, optionally for one coverage, regime or code list version.</summary>
    public async Task<Result<RegulatoryMappingGetResponse>> GetMappingAsync(
        string hash, string? coverage, string? regime, string? taxonomyVersion, CancellationToken cancellationToken)
    {
        var legalEntity = LegalEntity();
        var normalised = hash?.Trim().ToLowerInvariant() ?? string.Empty;
        var productCode = await (from v in db.Versions.AsNoTracking()
                                 join p in db.Products.AsNoTracking() on v.ProductId equals p.ProductId
                                 where p.LegalEntityId == legalEntity && v.ArtefactHash == normalised
                                 select p.Code).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (productCode is null)
        {
            return DomainError.Of(ModuleCode.PFC, "UNKNOWN-HASH", "No product version has this artefact hash.");
        }

        var rows = await db.RegulatoryMappings.AsNoTracking()
            .Where(m => m.LegalEntityId == legalEntity && m.ProductCode == productCode
                && (coverage == null || m.CoverageCode == coverage) && (regime == null || m.Regime == regime) && (taxonomyVersion == null || m.TaxonomyVersion == taxonomyVersion))
            .OrderBy(m => m.CoverageCode).ThenBy(m => m.Regime).ThenBy(m => m.CodeList).ThenBy(m => m.TaxonomyVersion)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // PITFALLS 36: only Settled is accepted in Production, never "not in the pending set".
        if (environment.IsProduction() && rows.Any(m => m.LegalStatus != "Settled"))
        {
            return DomainError.Of(ModuleCode.PFC, "REGULATORY-UNSETTLED", "Some regulatory mappings are not Settled; they are not served in Production.");
        }

        return new RegulatoryMappingGetResponse
        {
            ProductCode = productCode,
            Hash = Sha256Hash.Parse(normalised),
            CodesListVersions =
            [
                .. rows.Select(m => new RegulatoryMappingItem
                {
                    Coverage = m.CoverageCode,
                    Regime = m.Regime,
                    CodeList = m.CodeList,
                    TaxonomyVersion = m.TaxonomyVersion,
                    Code = m.Code,
                    LegalStatus = m.LegalStatus switch
                    {
                        "Settled" => RegulatoryMappingItem.LegalStatusValue.Settled,
                        "PendingOpinion" => RegulatoryMappingItem.LegalStatusValue.PendingOpinion,
                        _ => RegulatoryMappingItem.LegalStatusValue.Unverified,
                    },
                }),
            ],
        };
    }

    private LegalEntityId LegalEntity() =>
        legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
}
