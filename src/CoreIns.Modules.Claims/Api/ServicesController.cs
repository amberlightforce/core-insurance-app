using CoreIns.Modules.Claims.Commands;
using CoreIns.Modules.Claims.Commands.Vendors;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Claims.Persistence;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Claims.Api;

/// <summary>REST facade of <c>clm.Service.*</c> (BO-CLM-09): vendor service requests on a claim.</summary>
[ApiController]
[Route("api/clm/v1")]
internal sealed class ServicesController : ControllerBase
{
    /// <summary>clm.Service.request.</summary>
    [HttpPost("services/request")]
    [Authorize(Policy = "clm.Service.request")]
    public async Task<IResult> RequestAsync(
        [FromBody] ServiceRequestRequest request, [FromServices] ICommandHandler<RequestService, ServiceRequestResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RequestService(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>clm.Service.update (PATCH).</summary>
    [HttpPatch("services/{id}")]
    [Authorize(Policy = "clm.Service.update")]
    public async Task<IResult> UpdateAsync(
        string id, [FromBody] ServiceUpdateRequest request, [FromServices] ICommandHandler<UpdateService, ServiceUpdateResponse> handler, CancellationToken cancellationToken) =>
        Guid.TryParse(id, out var serviceId)
            ? (await handler.HandleAsync(new UpdateService(serviceId, request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext)
            : HttpResults.Problem(ClaimSupport.NotFound("service request"), HttpContext);

    /// <summary>clm.Service.cancel.</summary>
    [HttpPost("services/cancel")]
    [Authorize(Policy = "clm.Service.cancel")]
    public async Task<IResult> CancelAsync(
        [FromBody] ServiceCancelRequest request, [FromServices] ICommandHandler<CancelService, ServiceCancelResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CancelService(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>clm.Service.list: the service requests of one claim, oldest first; vendor names are null on a restricted claim.</summary>
    [HttpGet("claims/{id}/services")]
    [Authorize(Policy = "clm.Service.list")]
    public async Task<IResult> ListAsync(string id, [FromServices] ClaimsDbContext db, [FromServices] ServiceSupport support, CancellationToken cancellationToken)
    {
        var legalEntity = ClaimsQueryContext.LegalEntity(HttpContext.RequestServices);
        var claimId = Guid.TryParse(id, out var guid) ? new ClaimId(guid) : (ClaimId?)null;
        var claim = claimId is null
            ? null
            : await db.Claims.AsNoTracking().Where(c => c.LegalEntityId == legalEntity && c.ClaimId == claimId.Value)
                .Select(c => new { c.ClaimId, c.InsuredPartyId }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (claim is null)
        {
            return HttpResults.Problem(ClaimSupport.NotFound("claim"), HttpContext);
        }

        var rows = await db.ServiceRequests.AsNoTracking().Where(s => s.LegalEntityId == legalEntity && s.ClaimId == claim.ClaimId)
            .OrderBy(s => s.RequestedAt).ThenBy(s => s.ServiceId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Results.Ok(new ServiceListPage { Items = await support.ViewsAsync(rows, claim.InsuredPartyId, cancellationToken).ConfigureAwait(false), NextCursor = null, Limit = 200 });
    }

    /// <summary>clm.VendorInvoice.submit.</summary>
    [HttpPost("vendor-invoices/submit")]
    [Authorize(Policy = "clm.VendorInvoice.submit")]
    public async Task<IResult> SubmitInvoiceAsync(
        [FromBody] VendorInvoiceSubmitRequest request, [FromServices] ICommandHandler<SubmitVendorInvoice, VendorInvoiceSubmitResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SubmitVendorInvoice(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>clm.VendorInvoice.decide.</summary>
    [HttpPost("vendor-invoices/decide")]
    [Authorize(Policy = "clm.VendorInvoice.decide")]
    public async Task<IResult> DecideInvoiceAsync(
        [FromBody] VendorInvoiceDecideRequest request, [FromServices] ICommandHandler<DecideVendorInvoice, VendorInvoiceDecideResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DecideVendorInvoice(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
