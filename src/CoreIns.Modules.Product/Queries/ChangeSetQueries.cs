using CoreIns.Modules.Product.Commands;
using CoreIns.Modules.Product.Contracts.Api;
using CoreIns.Modules.Product.Persistence;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Product.Queries;

/// <summary>Read of one change set (BO-PFC-11): the draft, its edit log and its lint findings, so the editor can open a draft by id.</summary>
internal sealed class ChangeSetQueries(ProductDbContext db, RequestContext context, ILegalEntityDirectory legalEntities)
{
    public async Task<Result<ChangeSetCreateResponse>> GetAsync(Guid changeSetId, CancellationToken cancellationToken)
    {
        var caller = context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity.");
        var legalEntity = legalEntities.Resolve(caller);
        var row = await db.ChangeSets.AsNoTracking()
            .FirstOrDefaultAsync(c => c.ChangeSetId == changeSetId && c.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return DomainError.Of(ModuleCode.PFC, "CHANGE-SET-NOT-FOUND", "The change set does not exist.");
        }

        var code = await db.Products.AsNoTracking().Where(p => p.ProductId == row.ProductId).Select(p => p.Code).FirstAsync(cancellationToken).ConfigureAwait(false);
        return await ChangeSetSupport.ViewAsync(db, row, code, cancellationToken).ConfigureAwait(false);
    }
}
