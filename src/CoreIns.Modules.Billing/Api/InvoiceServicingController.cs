using CoreIns.Modules.Billing.Commands;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Billing.Api;

/// <summary>Permission names of invoice servicing (<c>x-permission</c>).</summary>
internal static class InvoiceServicingPermissions
{
    public const string SendCopy = "bil.Invoice.sendCopy";
    public const string Dispute = "bil.Invoice.dispute";
}

/// <summary>REST facade of invoice copy and dispute (BO-BIL-05, contracts/openapi/bil.yaml). <c>get</c> and <c>list</c> stay on the read controllers.</summary>
[ApiController]
[Route("api/bil/v1")]
internal sealed class InvoiceServicingController : ControllerBase
{
    /// <summary>bil.Invoice.sendCopy.</summary>
    [HttpPost("invoices/send-copy")]
    [Authorize(Policy = InvoiceServicingPermissions.SendCopy)]
    public async Task<IResult> SendCopyAsync(
        [FromBody] InvoiceSendCopyRequest request, [FromServices] ICommandHandler<SendInvoiceCopy, InvoiceSendCopyResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SendInvoiceCopy(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>bil.Invoice.dispute.</summary>
    [HttpPost("invoices/dispute")]
    [Authorize(Policy = InvoiceServicingPermissions.Dispute)]
    public async Task<IResult> DisputeAsync(
        [FromBody] InvoiceDisputeRequest request, [FromServices] ICommandHandler<DisputeInvoice, InvoiceDisputeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DisputeInvoice(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
