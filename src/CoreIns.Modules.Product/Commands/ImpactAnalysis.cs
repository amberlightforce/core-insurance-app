using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Product.Contracts.Api;
using CoreIns.Modules.Product.Persistence;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Product.Commands;

/// <summary>
/// <c>pfc.ImpactAnalysis.run</c> (BO-PFC-08): counts the policies and open quotes pinned to each Locked version of a change set's product.
/// Read only: nothing is written and no policy is touched. The counts come from POL through <see cref="IPolicyProductVersionQuery"/>.
/// <para>TODO(hardening): the run is not stored (the id is not retrievable later); the rating impact (BO-RAT-12) is not wired yet.</para>
/// </summary>
internal sealed record RunImpactAnalysis(ImpactAnalysisRunRequest Request) : ICommand<ImpactAnalysisRunResponse>;

internal sealed class RunImpactAnalysisValidator : AbstractValidator<RunImpactAnalysis>
{
    public RunImpactAnalysisValidator() => RuleFor(c => c.Request.ChangeSetId).NotEmpty();
}

internal sealed class RunImpactAnalysisHandler(
    ProductDbContext db,
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    IPolicyProductVersionQuery policies) : ICommandHandler<RunImpactAnalysis, ImpactAnalysisRunResponse>
{
    public async Task<Result<ImpactAnalysisRunResponse>> HandleAsync(RunImpactAnalysis command, CancellationToken cancellationToken)
    {
        var caller = context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity.");
        var legalEntity = legalEntities.Resolve(caller);
        var changeSet = await db.ChangeSets.AsNoTracking()
            .FirstOrDefaultAsync(c => c.ChangeSetId == command.Request.ChangeSetId && c.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
        if (changeSet is null)
        {
            return DomainError.Of(ModuleCode.PFC, "CHANGE-SET-NOT-FOUND", "The change set does not exist.");
        }

        var productCode = await db.Products.AsNoTracking().Where(p => p.ProductId == changeSet.ProductId).Select(p => p.Code).FirstAsync(cancellationToken).ConfigureAwait(false);
        var baseVersion = await db.Versions.AsNoTracking().Where(v => v.ProductVersionId == changeSet.BaseVersionId)
            .Select(v => new { v.Major, v.Minor }).FirstAsync(cancellationToken).ConfigureAwait(false);
        var locked = (await db.Versions.AsNoTracking().Where(v => v.ProductId == changeSet.ProductId && v.Status == "LOCKED")
            .Select(v => new { v.Major, v.Minor }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(v => new ProductVersionNumber(v.Major, v.Minor)).ToList();
        var baseNumber = new ProductVersionNumber(baseVersion.Major, baseVersion.Minor);
        if (!locked.Contains(baseNumber))
        {
            locked.Add(baseNumber);
        }

        locked.Sort();
        IReadOnlyDictionary<string, ProductVersionUsage> usage;
        try
        {
            usage = await policies.CountAsync(productCode, locked.Select(v => v.ToString()).ToList(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return DomainError.Of(ModuleCode.PFC, "DATA-UNAVAILABLE", "The policies could not be read for the impact analysis.");
        }

        var versions = locked.Select(v =>
        {
            var counts = usage.GetValueOrDefault(v.ToString()) ?? new ProductVersionUsage(0, 0);
            return new ImpactVersionCount { Version = v, IsBase = v == baseNumber, Policies = counts.Policies, Quotes = counts.OpenQuotes };
        }).ToList();
        var onBase = versions.First(v => v.IsBase);
        return new ImpactAnalysisRunResponse
        {
            RunId = Guid.CreateVersion7(),
            Status = ImpactAnalysisRunResponse.StatusValue.Completed,
            ProductCode = productCode,
            BaseVersion = baseNumber,
            Versions = versions,
            TotalPolicies = onBase.Policies,
            TotalQuotes = onBase.Quotes,
            RatingImpactAvailable = false,
        };
    }
}
