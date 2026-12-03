using CoreIns.Modules.Channels.Commands;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using CoreIns.SharedKernel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Channels.Api;

/// <summary>REST facade of <c>chn.PartnerProduct.*</c> (BO-CHN-09): describe and IPID of a product.</summary>
[ApiController]
[Route("api/chn/v1/products")]
internal sealed class PartnerProductsController(PartnerResourceReader reader) : ControllerBase
{
    /// <summary>chn.PartnerProduct.describe.</summary>
    [HttpGet("{code}/describe")]
    [Authorize(Policy = "chn.PartnerProduct.describe")]
    public async Task<IResult> DescribeAsync(string code, CancellationToken cancellationToken) =>
        await reader.DescribeProductAsync(code, Request.Headers.AcceptLanguage.ToString(), cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);

    /// <summary>chn.PartnerProduct.getIpid.</summary>
    [HttpGet("{code}/ipid")]
    [Authorize(Policy = "chn.PartnerProduct.getIpid")]
    public async Task<IResult> IpidAsync(string code, CancellationToken cancellationToken) =>
        await reader.GetIpidAsync(code, Request.Headers.AcceptLanguage.ToString(), cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);
}

/// <summary>REST facade of <c>chn.PartnerQuote.*</c> (BO-CHN-09). <c>?dryRun=true</c> on create and bind prices or checks without keeping anything.</summary>
[ApiController]
[Route("api/chn/v1/quotes")]
internal sealed class PartnerQuotesController(PartnerResourceReader reader) : ControllerBase
{
    /// <summary>chn.PartnerQuote.create.</summary>
    [HttpPost]
    [Authorize(Policy = "chn.PartnerQuote.create")]
    public async Task<IResult> CreateAsync(
        [FromBody] PartnerQuoteCreateRequest request, [FromServices] ICommandHandler<CreatePartnerQuote, PartnerQuoteCreateResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CreatePartnerQuote(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PartnerQuote.newVersion.</summary>
    [HttpPost("{id}/versions")]
    [Authorize(Policy = "chn.PartnerQuote.newVersion")]
    public async Task<IResult> NewVersionAsync(
        string id, [FromBody] PartnerQuoteNewVersionRequest request, [FromServices] ICommandHandler<NewPartnerQuoteVersion, PartnerQuoteNewVersionResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new NewPartnerQuoteVersion(id, request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PartnerQuote.compareVersions.</summary>
    [HttpGet("{id}/compare")]
    [Authorize(Policy = "chn.PartnerQuote.compareVersions")]
    public async Task<IResult> CompareAsync(string id, CancellationToken cancellationToken) =>
        await reader.CompareAsync(id, cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);

    /// <summary>chn.PartnerQuote.listIssues.</summary>
    [HttpGet("{id}/issues")]
    [Authorize(Policy = "chn.PartnerQuote.listIssues")]
    public async Task<IResult> IssuesAsync(string id, CancellationToken cancellationToken) =>
        await reader.IssuesAsync(id, cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);

    /// <summary>chn.PartnerQuote.requestReferral.</summary>
    [HttpPost("{id}/referral-requests")]
    [Authorize(Policy = "chn.PartnerQuote.requestReferral")]
    public async Task<IResult> ReferralAsync(
        string id, [FromBody] PartnerQuoteRequestReferralRequest request, [FromServices] ICommandHandler<RequestPartnerReferral, PartnerQuoteRequestReferralResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RequestPartnerReferral(id, request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PartnerQuote.bind.</summary>
    [HttpPost("{id}/bind")]
    [Authorize(Policy = "chn.PartnerQuote.bind")]
    public async Task<IResult> BindAsync(
        string id, [FromBody] PartnerQuoteBindRequest request, [FromServices] ICommandHandler<BindPartnerQuote, PartnerQuoteBindResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new BindPartnerQuote(id, request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>REST facade of <c>chn.PartnerPolicy.*</c> (BO-CHN-09).</summary>
[ApiController]
[Route("api/chn/v1/policies")]
internal sealed class PartnerPoliciesController(PartnerResourceReader reader) : ControllerBase
{
    /// <summary>chn.PartnerPolicy.get.</summary>
    [HttpGet("{no}")]
    [Authorize(Policy = "chn.PartnerPolicy.get")]
    public async Task<IResult> GetAsync(string no, CancellationToken cancellationToken) =>
        await reader.GetPolicyAsync(no, cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);

    /// <summary>chn.PartnerPolicy.getCoverNote.</summary>
    [HttpGet("{no}/cover-note")]
    [Authorize(Policy = "chn.PartnerPolicy.getCoverNote")]
    public async Task<IResult> CoverNoteAsync(string no, CancellationToken cancellationToken) =>
        await reader.CoverNoteAsync(no, cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);

    /// <summary>chn.PartnerPolicy.change: <c>?dryRun=true</c> previews the change.</summary>
    [HttpPost("{no}/changes")]
    [Authorize(Policy = "chn.PartnerPolicy.change")]
    public async Task<IResult> ChangeAsync(
        string no, [FromBody] PartnerPolicyChangeRequest request, [FromServices] ICommandHandler<ChangePartnerPolicy, PartnerPolicyChangeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ChangePartnerPolicy(no, request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PartnerPolicy.requestCancellation.</summary>
    [HttpPost("{no}/cancellation-requests")]
    [Authorize(Policy = "chn.PartnerPolicy.requestCancellation")]
    public async Task<IResult> CancellationAsync(
        string no, [FromBody] PartnerPolicyRequestCancellationRequest request, [FromServices] ICommandHandler<RequestPartnerCancellation, PartnerPolicyRequestCancellationResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RequestPartnerCancellation(no, request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>REST facade of <c>chn.PartnerDocument.*</c> (BO-CHN-09).</summary>
[ApiController]
[Route("api/chn/v1")]
internal sealed class PartnerDocumentsController(PartnerResourceReader reader) : ControllerBase
{
    /// <summary>chn.PartnerDocument.listForObject.</summary>
    [HttpGet("{object}/{id}/documents")]
    [Authorize(Policy = "chn.PartnerDocument.listForObject")]
    public async Task<IResult> ListAsync(string @object, string id, [FromQuery] string? cursor, [FromQuery] int? limit, CancellationToken cancellationToken) =>
        await reader.DocumentsAsync(@object, id, cursor, limit, cancellationToken).ConfigureAwait(false) is { } body ? Results.Ok(body) : PortalProblems.NotFound(HttpContext);

    /// <summary>chn.PartnerDocument.upload.</summary>
    [HttpPost("documents")]
    [Authorize(Policy = "chn.PartnerDocument.upload")]
    public async Task<IResult> UploadAsync(
        [FromBody] PartnerDocumentUploadRequest request, [FromServices] ICommandHandler<UploadPartnerDocument, PartnerDocumentUploadResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new UploadPartnerDocument(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>REST facade of the partner finance resources (BO-CHN-10): billing account, payment link, collection report, account current and commission statements.</summary>
[ApiController]
[Route("api/chn/v1")]
internal sealed class PartnerFinanceController(PartnerFinanceReader reader) : ControllerBase
{
    /// <summary>chn.PartnerBillingAccount.get.</summary>
    [HttpGet("billing-accounts/{no}")]
    [Authorize(Policy = "chn.PartnerBillingAccount.get")]
    public async Task<IResult> BillingAccountAsync(string no, CancellationToken cancellationToken) =>
        (await reader.GetBillingAccountAsync(no, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PartnerInvoice.createPaymentLink: <c>?dryRun=true</c> answers the same check (nothing is written).</summary>
    [HttpPost("invoices/{no}/payment-links")]
    [Authorize(Policy = "chn.PartnerInvoice.createPaymentLink")]
    public async Task<IResult> PaymentLinkAsync(
        string no, [FromBody] PartnerInvoiceCreatePaymentLinkRequest request, [FromServices] ICommandHandler<CreatePartnerPaymentLink, PartnerInvoiceCreatePaymentLinkResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CreatePartnerPaymentLink(no, request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PartnerCollection.report: <c>?dryRun=true</c> checks the lines and previews.</summary>
    [HttpPost("collections")]
    [Authorize(Policy = "chn.PartnerCollection.report")]
    public async Task<IResult> CollectionAsync(
        [FromBody] PartnerCollectionReportRequest request, [FromServices] ICommandHandler<ReportPartnerCollection, PartnerCollectionReportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ReportPartnerCollection(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PartnerAccountCurrent.get.</summary>
    [HttpGet("account-current")]
    [Authorize(Policy = "chn.PartnerAccountCurrent.get")]
    public async Task<IResult> AccountCurrentAsync([FromQuery] string? producerCode, [FromQuery] string? period, [FromQuery] string? currency, CancellationToken cancellationToken) =>
        (await reader.GetAccountCurrentAsync(producerCode, period, currency, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PartnerCommissionStatement.list.</summary>
    [HttpGet("commission-statements")]
    [Authorize(Policy = "chn.PartnerCommissionStatement.list")]
    public async Task<IResult> CommissionStatementsAsync(
        [FromQuery] string? producerCode, [FromQuery] string? period, [FromQuery] string? cursor, [FromQuery] int? limit, CancellationToken cancellationToken) =>
        (await reader.ListCommissionStatementsAsync(producerCode, period, cursor, limit, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>REST facade of <c>chn.PartnerBook.changes</c> and the vendor resources (BO-CHN-10).</summary>
[ApiController]
[Route("api/chn/v1")]
internal sealed class PartnerBookAndVendorController(PartnerFinanceReader reader) : ControllerBase
{
    /// <summary>chn.PartnerBook.changes: the cursor feed of changed policy versions of the partner book.</summary>
    [HttpGet("book/changes")]
    [Authorize(Policy = "chn.PartnerBook.changes")]
    public async Task<IResult> ChangesAsync([FromQuery] string? cursor, [FromQuery] int? limit, [FromQuery] DateTimeOffset? since, CancellationToken cancellationToken) =>
        (await reader.BookChangesAsync(cursor, limit, since is { } s ? Instant.FromDateTimeOffset(s) : null, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PartnerVendorService.request.</summary>
    [HttpPost("vendor/services")]
    [Authorize(Policy = "chn.PartnerVendorService.request")]
    public async Task<IResult> ServiceAsync(
        [FromBody] PartnerVendorServiceRequestRequest request, [FromServices] ICommandHandler<RequestPartnerVendorService, PartnerVendorServiceRequestResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RequestPartnerVendorService(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>chn.PartnerVendorInvoice.submit.</summary>
    [HttpPost("vendor/invoices")]
    [Authorize(Policy = "chn.PartnerVendorInvoice.submit")]
    public async Task<IResult> InvoiceAsync(
        [FromBody] PartnerVendorInvoiceSubmitRequest request, [FromServices] ICommandHandler<SubmitPartnerVendorInvoice, PartnerVendorInvoiceSubmitResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SubmitPartnerVendorInvoice(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
