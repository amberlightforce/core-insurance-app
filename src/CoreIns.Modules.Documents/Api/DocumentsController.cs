using System.Text.Json;
using CoreIns.Modules.Documents.Commands;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Documents.Contracts.Api;
using CoreIns.Modules.Documents.Persistence;
using CoreIns.Modules.Documents.Queries;
using CoreIns.Modules.Documents.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Paging;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Documents.Api;

/// <summary>Permission names of the operations (<c>x-permission</c>).</summary>
internal static class DocumentsPermissions
{
    public const string DocumentRequest = "doc.Document.request";
    public const string DocumentGet = "doc.Document.get";
    public const string DocumentListForObject = "doc.Document.listForObject";
    public const string DocumentReprint = "doc.Document.reprint";
    public const string DocumentDecideReprint = "doc.Document.decideReprint";
    public const string DocumentRenderPdf = "doc.Document.renderPdf";
    public const string DocumentResend = "doc.Document.resend";
    public const string DocumentHide = "doc.Document.hide";
    public const string DocumentUnhide = "doc.Document.unhide";
    public const string DocumentSupersede = "doc.Document.supersede";
    public const string DocumentWithdraw = "doc.Document.withdraw";
    public const string DeliveryStatus = "doc.Delivery.status";
    public const string DeliveryEvidenceFor = "doc.Delivery.evidenceFor";
    public const string EvidencePackGet = "doc.EvidencePack.get";
    public const string ArchiveStore = "doc.Archive.store";
    public const string ArchiveGet = "doc.Archive.get";
    public const string ProviderEventReceive = "doc.ProviderEvent.receive";
    public const string DocumentTypeList = "doc.DocumentType.list";
    public const string TemplateList = "doc.Template.list";
    public const string ClauseGet = "doc.Clause.get";
    public const string BindingResolve = "doc.Binding.resolve";
    public const string DocumentPreview = "doc.Document.preview";
    public const string DocumentSearch = "doc.Document.search";
    public const string ArchiveVerify = "doc.Archive.verify";
    public const string ArchiveAddRendition = "doc.Archive.addRendition";
    public const string ArchiveSetRetentionClass = "doc.Archive.setRetentionClass";
    public const string ArchiveListForObject = "doc.Archive.listForObject";
    public const string ArchiveCompleteness = "doc.Archive.completeness";
    public const string ArchiveDownload = "doc.Archive.download";
    public const string EvidencePackExport = "doc.EvidencePack.export";
    public const string ProofOfCoverIssue = "doc.ProofOfCover.issue";
    public const string IpidGet = "doc.Ipid.get";
    public const string DocumentRequestBatch = "doc.Document.requestBatch";
    public const string DocumentRenderAsOf = "doc.Document.renderAsOf";
    public const string DocumentImport = "doc.Document.import";
    public const string SubjectExport = "doc.Subject.export";
    public const string SubjectRestrict = "doc.Subject.restrict";
    public const string SubjectErase = "doc.Subject.erase";
    public const string SignatureCreateEnvelope = "doc.Signature.createEnvelope";
    public const string SignatureSend = "doc.Signature.send";
    public const string SignatureRemind = "doc.Signature.remind";
    public const string SignatureVoid = "doc.Signature.void";
    public const string SignatureGet = "doc.Signature.get";
}

/// <summary>REST facade of the SL6-DOC-CORE operations (contracts/openapi/doc.yaml).</summary>
[ApiController]
[Route("api/doc/v1")]
internal sealed class DocumentsController : ControllerBase
{
    /// <summary>doc.Document.request. The template key is <c>documentType</c>; the request number and placeholders ride in <c>payloadSupplement</c>.</summary>
    [HttpPost("documents/request")]
    [Authorize(Policy = DocumentsPermissions.DocumentRequest)]
    public async Task<IResult> RequestAsync(
        [FromBody] DocumentRequestRequest request,
        [FromServices] ICommandHandler<RequestDocument, DocumentRequestOutcome> handler,
        [FromServices] RequestContext context,
        CancellationToken cancellationToken)
    {
        var supplement = request.PayloadSupplement;
        var requestNo = supplement is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("requestNo", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        var placeholders = new Dictionary<string, string>(StringComparer.Ordinal);
        if (supplement is { ValueKind: JsonValueKind.Object } sup && sup.TryGetProperty("placeholders", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in p.EnumerateObject())
            {
                placeholders[property.Name] = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() ?? string.Empty : property.Value.GetRawText();
            }
        }

        PartyId? recipient = request.Recipients is { Count: > 0 } r
            && r[0].ValueKind == JsonValueKind.Object && r[0].TryGetProperty("partyId", out var pid) && Guid.TryParse(pid.GetString(), out var guid)
                ? new PartyId(guid)
                : null;
        if (requestNo is null || recipient is null)
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "payloadSupplement.requestNo and recipients[0].partyId are required."));
        }

        var language = request.LanguageOverride ?? context.Language.ToString().ToLowerInvariant();
        var medium = request.DeliveryInstruction.Channel is { Length: > 0 } c ? c : null;
        var spec = new DocumentRequestSpec(request.DocumentType, requestNo, request.Subject, recipient.Value, language, placeholders, medium);
        var result = await handler.HandleAsync(new RequestDocument(spec), cancellationToken).ConfigureAwait(false);
        return result.IsFailure
            ? Problem(result.Error!)
            : Results.Ok(new DocumentRequestResponse
            {
                DocumentId = result.Value.DocumentId,
                DocumentNumber = result.Value.DocumentNumber,
                Status = result.Value.Status,
                Channels = [result.Value.Medium],
            });
    }

    /// <summary>doc.Document.requestBatch: many requests, one outcome per item.</summary>
    [HttpPost("documents/request-batch")]
    [Authorize(Policy = DocumentsPermissions.DocumentRequestBatch)]
    public async Task<IResult> RequestBatchAsync(
        [FromBody] DocumentRequestBatchRequest request,
        [FromServices] ICommandHandler<RequestBatch, DocumentRequestBatchResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RequestBatch(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Document.renderAsOf: a letter rendered with the template version of a past date.</summary>
    [HttpPost("documents/render-as-of")]
    [Authorize(Policy = DocumentsPermissions.DocumentRenderAsOf)]
    public async Task<IResult> RenderAsOfAsync(
        [FromBody] DocumentRenderAsOfRequest request,
        [FromQuery] string? validAt,
        [FromQuery] string? knownAt,
        [FromServices] ICommandHandler<RenderAsOf, DocumentRenderAsOfResponse> handler,
        CancellationToken cancellationToken)
    {
        BusinessDate? valid = null;
        if (validAt is { Length: > 0 })
        {
            if (!DateOnly.TryParse(validAt.Length >= 10 ? validAt[..10] : validAt, System.Globalization.CultureInfo.InvariantCulture, out var date))
            {
                return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "validAt must be a date."));
            }

            valid = new BusinessDate(date);
        }

        return (await handler.HandleAsync(new RenderAsOf(request, valid, knownAt), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
    }

    /// <summary>doc.Document.import: a legacy file becomes an archive entry and a document.</summary>
    [HttpPost("documents/import")]
    [Authorize(Policy = DocumentsPermissions.DocumentImport)]
    public async Task<IResult> ImportAsync(
        [FromBody] DocumentImportRequest request,
        [FromServices] ICommandHandler<ImportDocument, DocumentImportResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportDocument(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.ProofOfCover.issue: the cover note of a bound transaction, idempotent per policy and term.</summary>
    [HttpPost("proof-of-covers/issue")]
    [Authorize(Policy = DocumentsPermissions.ProofOfCoverIssue)]
    public async Task<IResult> IssueProofOfCoverAsync(
        [FromBody] ProofOfCoverIssueRequest request,
        [FromServices] ICommandHandler<IssueProofOfCover, DocumentRequestOutcome> handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new IssueProofOfCover(request.TransactionId), cancellationToken).ConfigureAwait(false);
        return result.IsFailure
            ? Problem(result.Error!)
            : Results.Ok(new ProofOfCoverIssueResponse { DocumentId = result.Value.DocumentId, DocumentNumber = result.Value.DocumentNumber });
    }

    /// <summary>doc.Ipid.get: the current IPID of a product version as an archive link.</summary>
    [HttpGet("ipids/get")]
    [Authorize(Policy = DocumentsPermissions.IpidGet)]
    public async Task<IResult> GetIpidAsync(
        [FromQuery] string productVersion, [FromQuery] string product, [FromQuery] string offering, [FromQuery] string language,
        [FromServices] ICommandHandler<PublishIpid, IpidGetResponse> handler,
        CancellationToken cancellationToken)
    {
        if (!ProductVersionNumber.TryParse(productVersion, out var version))
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "productVersion must be major.minor."));
        }

        return (await handler.HandleAsync(new PublishIpid(version, product ?? string.Empty, offering ?? string.Empty, language ?? string.Empty), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
    }

    /// <summary>doc.Document.get.</summary>
    [HttpGet("documents/{id}")]
    [Authorize(Policy = DocumentsPermissions.DocumentGet)]
    public async Task<IResult> GetAsync(string id, [FromServices] DocumentReader reader, CancellationToken cancellationToken)
    {
        var found = Guid.TryParse(id, out var guid) ? await reader.GetAsync(new DocumentId(guid), cancellationToken).ConfigureAwait(false) : null;
        return found is null ? NotFoundProblem("The document does not exist in your legal entity.") : Results.Ok(found);
    }

    /// <summary>doc.Document.search: the document library, newest first, keyset-paged; scoped to the caller's legal entity.</summary>
    [HttpGet("documents/search")]
    [Authorize(Policy = DocumentsPermissions.DocumentSearch)]
    public async Task<IResult> SearchAsync(
        [FromQuery] string? cursor, [FromQuery] int? limit, [FromQuery] string? templateKey, [FromQuery] string? status, [FromQuery] string? medium,
        [FromQuery] string? subjectModule, [FromQuery] string? subjectType, [FromQuery] string? subjectId, [FromQuery] Guid? recipientPartyId,
        [FromQuery] string? createdFrom, [FromQuery] string? createdTo, [FromQuery] string? q, [FromQuery] bool? includeHidden, [FromServices] DocumentReader reader, CancellationToken cancellationToken)
    {
        if (!KeysetPaging.TryTake(limit, KeysetPaging.DefaultPageSize, out var take))
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", $"limit must be between 1 and {KeysetPaging.MaxPageSize}."));
        }

        DateOnly? from = null;
        DateOnly? to = null;
        if ((createdFrom is { Length: > 0 } && !TryDate(createdFrom, out from)) || (createdTo is { Length: > 0 } && !TryDate(createdTo, out to)))
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "createdFrom and createdTo must be dates (yyyy-MM-dd)."));
        }

        var filter = new DocumentSearchFilter(templateKey, status, medium, subjectModule, subjectType, subjectId, recipientPartyId, from, to, q?.Trim(), includeHidden ?? false);
        var page = await reader.SearchAsync(filter, cursor, take, cancellationToken).ConfigureAwait(false);
        return page is null
            ? Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "The cursor is malformed."))
            : Results.Ok(new { items = page.Value.Items.Select(ToSearchItem), nextCursor = page.Value.NextCursor, limit = page.Value.Limit });
    }

    private static bool TryDate(string? text, out DateOnly? date)
    {
        if (text is null)
        {
            date = null;
            return false;
        }

        var ok = DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed);
        date = ok ? parsed : null;
        return ok;
    }

    private static object ToSearchItem(DocumentView d) => new
    {
        d.DocumentId, d.DocumentNumber, d.DocumentType, d.RequestNo, d.Subject, d.RecipientPartyId, d.Language, d.Status, d.Medium, d.ArchiveId, d.ContentHash, d.CreatedAt, d.CustomerVisible, d.Hidden, supersededByDocumentId = d.SupersededByDocumentId, d.WithdrawnReason,
        latestDeliveryStatus = d.Deliveries.Count == 0 ? null : d.Deliveries[^1].Status,
        d.Deliveries,
    };

    /// <summary>doc.Document.listForObject (<c>objectRef</c> is <c>MOD/Type/id</c>).</summary>
    [HttpGet("documents/list-for-object")]
    [Authorize(Policy = DocumentsPermissions.DocumentListForObject)]
    public async Task<IResult> ListForObjectAsync([FromQuery] string objectRef, [FromServices] DocumentReader reader, CancellationToken cancellationToken)
    {
        if (!TryParseObjectRef(objectRef, out var subject))
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "objectRef must be MODULE/Type/id."));
        }

        var items = await reader.ListForObjectAsync(subject, 200, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new { items, nextCursor = (string?)null });
    }

    /// <summary>doc.Document.renderPdf: PDF (PDF/A-3b when Gotenberg is configured) rendition of the archived letter; idempotent per document.</summary>
    [HttpPost("documents/render-pdf")]
    [Authorize(Policy = DocumentsPermissions.DocumentRenderPdf)]
    public async Task<IResult> RenderPdfAsync(
        [FromBody] DocumentRenderPdfRequest request,
        [FromServices] ICommandHandler<RenderDocumentPdf, DocumentRenderPdfResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RenderDocumentPdf(request.DocumentId), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Document.reprint.</summary>
    [HttpPost("documents/reprint")]
    [Authorize(Policy = DocumentsPermissions.DocumentReprint)]
    public async Task<IResult> ReprintAsync(
        [FromBody] DocumentReprintRequest request,
        [FromServices] ICommandHandler<ReprintDocument, ReprintResult> handler,
        CancellationToken cancellationToken)
    {
        if (request.DocumentId is not { } documentId)
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "documentId is required."));
        }

        var result = await handler.HandleAsync(new ReprintDocument(documentId, request.Reason?.ToString()), cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? Problem(result.Error!) : Results.Ok(new DocumentReprintResponse { Link = DocumentReader.ToJson(result.Value) });
    }

    /// <summary>doc.Document.decideReprint.</summary>
    [HttpPost("documents/decide-reprint")]
    [Authorize(Policy = DocumentsPermissions.DocumentDecideReprint)]
    public async Task<IResult> DecideReprintAsync(
        [FromBody] DocumentDecideReprintRequest request,
        [FromServices] ICommandHandler<DecideReprint, DecideReprintResult> handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new DecideReprint(request.ApprovalRequestId.Value, request.Decision == DocumentDecideReprintRequest.DecisionValue.Approve, request.Comment), cancellationToken).ConfigureAwait(false);
        return result.IsFailure
            ? Problem(result.Error!)
            : Results.Ok(new DocumentDecideReprintResponse { Status = result.Value.Status, DocumentId = result.Value.DocumentId, DeliveryId = result.Value.DeliveryId });
    }

    /// <summary>doc.Document.resend: a new delivery of the stored document (reason required).</summary>
    [HttpPost("documents/resend")]
    [Authorize(Policy = DocumentsPermissions.DocumentResend)]
    public async Task<IResult> ResendAsync(
        [FromBody] DocumentResendRequest request, [FromServices] ICommandHandler<ResendDocument, ResendResult> handler, CancellationToken cancellationToken)
    {
        if (request.DocumentId is not { } documentId)
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "documentId is required."));
        }

        var result = await handler.HandleAsync(new ResendDocument(documentId, request.Recipient is { } r ? new PartyId(r) : null, request.Channel, request.Reason), cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? Problem(result.Error!) : Results.Ok(new DocumentResendResponse { DeliveryId = result.Value.DeliveryId, Medium = result.Value.Medium });
    }

    /// <summary>doc.Document.hide: hide a document from the default library lists (the document is kept).</summary>
    [HttpPost("documents/hide")]
    [Authorize(Policy = DocumentsPermissions.DocumentHide)]
    public async Task<IResult> HideAsync(
        [FromBody] DocumentHideRequest request, [FromServices] ICommandHandler<SetDocumentHidden, HiddenResult> handler, CancellationToken cancellationToken)
    {
        if (request.DocumentId is not { } documentId)
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "documentId is required."));
        }

        var result = await handler.HandleAsync(new SetDocumentHidden(documentId, true, request.Reason), cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? Problem(result.Error!) : Results.Ok(new DocumentHideResponse { Status = result.Value.Status, Hidden = result.Value.Hidden });
    }

    /// <summary>doc.Document.unhide.</summary>
    [HttpPost("documents/unhide")]
    [Authorize(Policy = DocumentsPermissions.DocumentUnhide)]
    public async Task<IResult> UnhideAsync(
        [FromBody] DocumentUnhideRequest request, [FromServices] ICommandHandler<SetDocumentHidden, HiddenResult> handler, CancellationToken cancellationToken)
    {
        if (request.DocumentId is not { } documentId)
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "documentId is required."));
        }

        var result = await handler.HandleAsync(new SetDocumentHidden(documentId, false, request.Reason), cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? Problem(result.Error!) : Results.Ok(new DocumentUnhideResponse { Status = result.Value.Status, Hidden = result.Value.Hidden });
    }

    /// <summary>doc.Document.supersede: link the document to the one that replaces it.</summary>
    [HttpPost("documents/supersede")]
    [Authorize(Policy = DocumentsPermissions.DocumentSupersede)]
    public async Task<IResult> SupersedeAsync(
        [FromBody] DocumentSupersedeRequest request, [FromServices] ICommandHandler<SupersedeDocument, SupersedeResult> handler, CancellationToken cancellationToken)
    {
        if (request.DocumentId is not { } documentId || request.ReplacementDocumentId is not { } replacement)
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "documentId and replacementDocumentId are required."));
        }

        var result = await handler.HandleAsync(new SupersedeDocument(documentId, new DocumentId(replacement), request.Reason), cancellationToken).ConfigureAwait(false);
        return result.IsFailure
            ? Problem(result.Error!)
            : Results.Ok(new DocumentSupersedeResponse { Status = result.Value.Status, SupersededByDocumentId = result.Value.SupersededBy!.Value });
    }

    /// <summary>doc.Document.withdraw: take a document out of use with a reason (archive and delivery evidence are kept).</summary>
    [HttpPost("documents/withdraw")]
    [Authorize(Policy = DocumentsPermissions.DocumentWithdraw)]
    public async Task<IResult> WithdrawAsync(
        [FromBody] DocumentWithdrawRequest request, [FromServices] ICommandHandler<SupersedeDocument, SupersedeResult> handler, CancellationToken cancellationToken)
    {
        if (request.DocumentId is not { } documentId)
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "documentId is required."));
        }

        var result = await handler.HandleAsync(new SupersedeDocument(documentId, null, request.Reason), cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? Problem(result.Error!) : Results.Ok(new DocumentWithdrawResponse { Status = result.Value.Status, WithdrawnReason = result.Value.Reason });
    }

    /// <summary>doc.Delivery.status.</summary>
    [HttpGet("deliveries/status")]
    [Authorize(Policy = DocumentsPermissions.DeliveryStatus)]
    public async Task<IResult> StatusAsync(
        [FromQuery] Guid? documentId, [FromQuery] string? subject, [FromServices] DocumentReader reader, CancellationToken cancellationToken)
    {
        var found = await StatusOrNullAsync(documentId, subject, reader, cancellationToken).ConfigureAwait(false);
        return found is null
            ? NotFoundProblem("No such document or subject.")
            : Results.Ok(new DeliveryStatusResponse { Statuses = DocumentReader.ToJson(found.Value.Statuses), Completeness = DocumentReader.ToJson(new { complete = found.Value.Complete }) });
    }

    /// <summary>doc.Delivery.evidenceFor: the statuses plus the provider evidence of the document.</summary>
    [HttpGet("deliveries/evidence-for")]
    [Authorize(Policy = DocumentsPermissions.DeliveryEvidenceFor)]
    public async Task<IResult> EvidenceForAsync(
        [FromQuery] Guid? documentId, [FromQuery] string? subject, [FromServices] DocumentReader reader, CancellationToken cancellationToken)
    {
        var found = await StatusOrNullAsync(documentId, subject, reader, cancellationToken).ConfigureAwait(false);
        if (found is null || documentId is null)
        {
            return NotFoundProblem("evidence-for needs an existing documentId.");
        }

        var evidence = await reader.EvidenceAsync(new DocumentId(documentId.Value), cancellationToken).ConfigureAwait(false);
        return Results.Ok(new DeliveryEvidenceForResponse
        {
            Statuses = DocumentReader.ToJson(new { deliveries = found.Value.Statuses, evidence }),
            Completeness = DocumentReader.ToJson(new { complete = found.Value.Complete }),
        });
    }

    /// <summary>doc.EvidencePack.get: the document, its deliveries and every provider callback, with the content hash.</summary>
    [HttpGet("evidence-packs/{id}")]
    [Authorize(Policy = DocumentsPermissions.EvidencePackGet)]
    public async Task<IResult> EvidencePackAsync(string id, [FromServices] DocumentReader reader, CancellationToken cancellationToken)
    {
        var document = Guid.TryParse(id, out var guid) ? await reader.GetAsync(new DocumentId(guid), cancellationToken).ConfigureAwait(false) : null;
        if (document is null)
        {
            return NotFoundProblem("The evidence pack does not exist in your legal entity.");
        }

        var evidence = await reader.EvidenceAsync(new DocumentId(guid), cancellationToken).ConfigureAwait(false);
        var final = document.Deliveries.All(d => d.Status is "Delivered" or "Failed" or "Bounced");
        return Results.Ok(new EvidencePackGetResponse { SealedArchive = DocumentReader.ToJson(new { document, evidence, final }) });
    }

    /// <summary>doc.Archive.store.</summary>
    [HttpPost("archives/store")]
    [Authorize(Policy = DocumentsPermissions.ArchiveStore)]
    public async Task<IResult> StoreArchiveAsync(
        [FromBody] ArchiveStoreRequest request, [FromServices] ICommandHandler<StoreArchive, ArchiveStoreResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new StoreArchive(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Archive.verify: recompute the hash of the stored bytes (OK or TAMPERED).</summary>
    [HttpPost("archives/verify")]
    [Authorize(Policy = DocumentsPermissions.ArchiveVerify)]
    public async Task<IResult> VerifyArchiveAsync(
        [FromBody] ArchiveVerifyRequest request, [FromServices] ICommandHandler<VerifyArchive, ArchiveVerifyResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new VerifyArchive(request.ArchiveId), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Archive.addRendition: another artefact (e.g. the PDF) of an archive entry.</summary>
    [HttpPost("archives/add-rendition")]
    [Authorize(Policy = DocumentsPermissions.ArchiveAddRendition)]
    public async Task<IResult> AddRenditionAsync(
        [FromBody] ArchiveAddRenditionRequest request, [FromServices] ICommandHandler<AddRendition, ArchiveAddRenditionResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new AddRendition(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Archive.setRetentionClass: class from the market pack list only.</summary>
    [HttpPost("archives/set-retention-class")]
    [Authorize(Policy = DocumentsPermissions.ArchiveSetRetentionClass)]
    public async Task<IResult> SetRetentionClassAsync(
        [FromBody] ArchiveSetRetentionClassRequest request, [FromServices] ICommandHandler<SetRetentionClass, ArchiveSetRetentionClassResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SetRetentionClass(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Archive.listForObject (<c>objectRef</c> is <c>MOD/Type/id</c>).</summary>
    [HttpGet("archives/list-for-object")]
    [Authorize(Policy = DocumentsPermissions.ArchiveListForObject)]
    public async Task<IResult> ListArchivesForObjectAsync([FromQuery] string objectRef, [FromServices] DocumentReader reader, CancellationToken cancellationToken)
    {
        if (!TryParseObjectRef(objectRef, out var subject))
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "objectRef must be MODULE/Type/id."));
        }

        var items = await reader.ListArchivesForObjectAsync(subject, 200, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new { items, nextCursor = (string?)null });
    }

    /// <summary>doc.Archive.completeness: read-only gaps report per UTC month (missing archive, hash mismatch, orphans).</summary>
    [HttpGet("archives/completeness")]
    [Authorize(Policy = DocumentsPermissions.ArchiveCompleteness)]
    public async Task<IResult> CompletenessAsync([FromQuery] string? from, [FromQuery] string? to, [FromServices] ArchiveCompleteness completeness, CancellationToken cancellationToken)
    {
        if (!TryDate(from, out var start) || !TryDate(to, out var end) || start is null || end is null || end < start || end.Value.DayNumber - start.Value.DayNumber > 366)
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "from and to must be dates (yyyy-MM-dd), to not before from, at most 366 days apart."));
        }

        return Results.Ok(await completeness.ReportAsync(start.Value, end.Value, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>doc.Archive.download: the stored bytes with their media type and hash.</summary>
    [HttpGet("archives/{id}/content")]
    [Authorize(Policy = DocumentsPermissions.ArchiveDownload)]
    public async Task<IResult> DownloadArchiveAsync(string id, [FromServices] DocumentReader reader, CancellationToken cancellationToken)
    {
        var found = Guid.TryParse(id, out var guid) ? await reader.DownloadAsync(guid, cancellationToken).ConfigureAwait(false) : null;
        if (found is null)
        {
            return NotFoundProblem("The archive does not exist in your legal entity.");
        }

        HttpContext.Response.Headers["X-Content-SHA256"] = found.Value.Hash;
        return Results.File(found.Value.Content, found.Value.ContentType);
    }

    /// <summary>doc.EvidencePack.export: a deterministic zip with manifest and delivery evidence, stored as an archive entry.</summary>
    [HttpPost("evidence-packs/export")]
    [Authorize(Policy = DocumentsPermissions.EvidencePackExport)]
    public async Task<IResult> ExportEvidencePackAsync(
        [FromBody] EvidencePackExportRequest request, [FromServices] ICommandHandler<ExportEvidencePack, EvidencePackExportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ExportEvidencePack(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Archive.get.</summary>
    [HttpGet("archives/{id}")]
    [Authorize(Policy = DocumentsPermissions.ArchiveGet)]
    public async Task<IResult> GetArchiveAsync(string id, [FromServices] DocumentReader reader, CancellationToken cancellationToken)
    {
        var found = Guid.TryParse(id, out var guid) ? await reader.GetArchiveAsync(guid, cancellationToken).ConfigureAwait(false) : null;
        return found is null ? NotFoundProblem("The archive does not exist in your legal entity.") : Results.Ok(found);
    }

    /// <summary>doc.ProviderEvent.receive: stub provider callbacks (<c>stub-post</c>, <c>stub-email</c>); refused in Production.</summary>
    [HttpPost("provider-events/{provider}")]
    [Authorize(Policy = DocumentsPermissions.ProviderEventReceive)]
    public async Task<IResult> ReceiveProviderEventAsync(
        string provider,
        [FromBody] ProviderEventBody body,
        [FromServices] ICommandHandler<ReceiveProviderEvent, ProviderEventResult> handler,
        [FromServices] Microsoft.Extensions.Options.IOptions<DocumentsOptions> options,
        CancellationToken cancellationToken)
    {
        var verified = false;
        if (provider == StubSignatureProvider.ProviderCode)
        {
            // Fail closed: a signature provider callback needs the HMAC of its canonical fields; no configured secret refuses every callback.
            verified = SignatureWebhook.Verify(options.Value.SignatureWebhookSecret, Request.Headers[SignatureWebhook.Header].ToString(), body);
            if (!verified)
            {
                return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid provider signature", detail: "The provider signature is missing or invalid.");
            }
        }

        var result = await handler.HandleAsync(new ReceiveProviderEvent(provider, body, verified), cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? Problem(result.Error!) : Results.Json(result.Value, statusCode: StatusCodes.Status202Accepted);
    }

    /// <summary>doc.Signature.createEnvelope (BO-DOC-10).</summary>
    [HttpPost("signatures/create-envelope")]
    [Authorize(Policy = DocumentsPermissions.SignatureCreateEnvelope)]
    public async Task<IResult> CreateEnvelopeAsync(
        [FromBody] SignatureCreateEnvelopeRequest request,
        [FromServices] ICommandHandler<CreateEnvelope, SignatureCreateEnvelopeResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CreateEnvelope(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Signature.send: hands the envelope to the provider.</summary>
    [HttpPost("signatures/send")]
    [Authorize(Policy = DocumentsPermissions.SignatureSend)]
    public async Task<IResult> SendEnvelopeAsync(
        [FromBody] SignatureSendRequest request,
        [FromServices] ICommandHandler<SendEnvelope, SignatureSendResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SendEnvelope(request.EnvelopeId), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Signature.remind: reminds the notified signatories.</summary>
    [HttpPost("signatures/remind")]
    [Authorize(Policy = DocumentsPermissions.SignatureRemind)]
    public async Task<IResult> RemindEnvelopeAsync(
        [FromBody] SignatureRemindRequest request,
        [FromServices] ICommandHandler<RemindEnvelope, SignatureRemindResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RemindEnvelope(request.EnvelopeId, request.SignerId), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Signature.void: cancels a Draft or Sent envelope.</summary>
    [HttpPost("signatures/void")]
    [Authorize(Policy = DocumentsPermissions.SignatureVoid)]
    public async Task<IResult> VoidEnvelopeAsync(
        [FromBody] SignatureVoidRequest request,
        [FromServices] ICommandHandler<VoidEnvelope, SignatureVoidResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new VoidEnvelope(request.EnvelopeId, request.Reason), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Signature.get: one envelope.</summary>
    [HttpGet("signatures/{id}")]
    [Authorize(Policy = DocumentsPermissions.SignatureGet)]
    public async Task<IResult> GetEnvelopeAsync(string id, [FromServices] SignatureReader reader, CancellationToken cancellationToken)
    {
        var found = Guid.TryParse(id, out var guid) ? await reader.GetAsync(guid, cancellationToken).ConfigureAwait(false) : null;
        return found is null ? NotFoundProblem("The signature envelope does not exist in your legal entity.") : Results.Ok(new SignatureGetResponse { Envelope = found });
    }

    /// <summary>doc.DocumentType.list: the document type catalogue (BO-DOC-05).</summary>
    [HttpGet("document-types")]
    [Authorize(Policy = DocumentsPermissions.DocumentTypeList)]
    public async Task<IResult> ListTypesAsync([FromServices] TemplateCatalogue catalogue)
    {
        var types = await catalogue.ListTypesAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        var items = types.Select(t => new DocumentTypeListItem
        {
            DocumentType = t.DocumentType, DefaultMedium = t.DefaultMedium, TitleEl = t.TitleEl, TitleEn = t.TitleEn, RequiredFields = t.RequiredFields, CustomerVisible = t.CustomerVisible,
        }).ToList();
        return Results.Ok(new DocumentTypeListPage { Items = items, NextCursor = null });
    }

    /// <summary>doc.Template.list: template versions; <c>filters</c> is <c>documentType</c> or <c>documentType:status</c> (e.g. <c>DT-REFUND-ADVICE:APPROVED</c>).</summary>
    [HttpGet("templates")]
    [Authorize(Policy = DocumentsPermissions.TemplateList)]
    public async Task<IResult> ListTemplatesAsync([FromQuery] string? filters, [FromServices] TemplateCatalogue catalogue)
    {
        var parts = filters?.Split(':', 2);
        var templates = await catalogue.ListTemplatesAsync(parts is { Length: > 0 } ? parts[0] : null, parts is { Length: 2 } ? parts[1] : null, HttpContext.RequestAborted).ConfigureAwait(false);
        var items = templates.Select(t => new TemplateListItem
        {
            TemplateId = new TemplateId(t.TemplateId), DocumentType = t.DocumentType, Version = t.Version, Status = t.Status,
            ValidFrom = new BusinessDate(t.ValidFrom),
            ValidTo = t.ValidTo is { } to ? new BusinessDate(to) : null,
            ProductCode = t.ProductCode, LineOfBusiness = t.LineOfBusiness, Jurisdiction = t.Jurisdiction, TitleEl = t.TitleEl, TitleEn = t.TitleEn,
        }).ToList();
        return Results.Ok(new TemplateListPage { Items = items, NextCursor = null });
    }

    /// <summary>doc.Clause.get (by clause id or code).</summary>
    [HttpGet("clauses/{id}")]
    [Authorize(Policy = DocumentsPermissions.ClauseGet)]
    public async Task<IResult> GetClauseAsync(string id, [FromServices] TemplateCatalogue catalogue, CancellationToken cancellationToken)
    {
        var clause = await catalogue.GetClauseAsync(id, cancellationToken).ConfigureAwait(false);
        return clause is null
            ? NotFoundProblem("The clause does not exist.")
            : Results.Ok(new ClauseGetResponse
            {
                ClauseId = new ClauseId(clause.ClauseId), Code = clause.Code, TitleEl = clause.TitleEl, TextEl = clause.TextEl, TitleEn = clause.TitleEn, TextEn = clause.TextEn, Status = clause.Status,
            });
    }

    /// <summary>doc.Binding.resolve: the approved template version in force at <c>validAt</c> (default today, UTC).</summary>
    [HttpPost("bindings/resolve")]
    [Authorize(Policy = DocumentsPermissions.BindingResolve)]
    public async Task<IResult> ResolveBindingAsync(
        [FromBody] BindingResolveRequest request, [FromQuery] string? validAt, [FromServices] TemplateCatalogue catalogue, [FromServices] IClock clock, [FromServices] RequestContext context, CancellationToken cancellationToken)
    {
        var at = clock.Now.ToBusinessDate(TimeZoneInfo.Utc).Value;
        if (validAt is { Length: > 0 } && !DateOnly.TryParse(validAt.Length >= 10 ? validAt[..10] : validAt, System.Globalization.CultureInfo.InvariantCulture, out at))
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "validAt must be a date."));
        }

        var template = await catalogue.ResolveAsync(new TemplateScope(request.DocumentType, at, request.ProductCode, request.LineOfBusiness, request.Jurisdiction), cancellationToken).ConfigureAwait(false);
        return template is null
            ? Problem(DomainError.Of(ModuleCode.DOC, "BINDING-MISSING", "No approved template version is in force for this document type and scope."))
            : Results.Ok(new BindingResolveResponse { TemplateId = new TemplateId(template.TemplateId), DocumentType = template.DocumentType, Version = template.Version, Language = request.Language });
    }

    /// <summary>
    /// doc.Document.preview: composes a template with a payload and returns the HTML. Reads only; no document, archive, number
    /// or event is created. Without <c>templateId</c> the approved version in force at <c>validAt</c> (default: today in the legal entity's zone) is used.
    /// </summary>
    [HttpPost("documents/preview")]
    [Authorize(Policy = DocumentsPermissions.DocumentPreview)]
    public async Task<IResult> PreviewAsync(
        [FromBody] DocumentPreviewRequest request,
        [FromServices] TemplateCatalogue catalogue,
        [FromServices] IClock clock,
        [FromServices] Microsoft.Extensions.Options.IOptions<DocumentsOptions> options,
        CancellationToken cancellationToken)
    {
        var zone = options.Value.Zone;
        var language = request.Language.ToString();
        if (!Domain.Templates.IsLanguage(language))
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "LANGUAGE-NOT-APPROVED", $"Language '{language}' is not approved for this template (el, en)."));
        }

        TemplateRow? template;
        if (request.TemplateId is { } templateId)
        {
            template = await catalogue.GetTemplateAsync(templateId.Value, cancellationToken).ConfigureAwait(false);
            if (template is not null && template.DocumentType != request.DocumentType)
            {
                template = null;
            }
        }
        else
        {
            var at = request.ValidAt?.Value ?? clock.Now.ToBusinessDate(zone).Value;
            template = await catalogue.ResolveAsync(new TemplateScope(request.DocumentType, at, request.ProductCode, request.LineOfBusiness, request.Jurisdiction), cancellationToken).ConfigureAwait(false);
        }

        if (template is null)
        {
            return Problem(DomainError.Of(ModuleCode.DOC, "BINDING-MISSING", "No template version matches the document type and scope."));
        }

        var el = language == "el";
        var clauses = await catalogue.ApprovedClausesAsync(cancellationToken).ConfigureAwait(false);
        var composed = Rendering.TemplateComposer.Compose(
            template.DocumentType, language, el ? template.TitleEl : template.TitleEn, el ? template.BodyEl : template.BodyEn,
            request.Payload ?? new Dictionary<string, string>(), clauses, zone);
        return composed.IsSuccess
            ? Results.Ok(new DocumentPreviewResponse
            {
                DocumentType = template.DocumentType, TemplateId = new TemplateId(template.TemplateId), TemplateVersion = template.Version, TemplateStatus = template.Status,
                Language = request.Language, Title = el ? template.TitleEl : template.TitleEn, Html = composed.Html!,
            })
            : Problem(DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", string.Join(" ", composed.Problems)));
    }

    internal static bool TryParseObjectRef(string? text, out ObjectRef subject)
    {
        subject = null!;
        var parts = text?.Split('/', 3);
        if (parts is not { Length: 3 } || !Enum.TryParse<ModuleCode>(parts[0], ignoreCase: false, out var module) || parts[1].Length == 0 || parts[2].Length == 0)
        {
            return false;
        }

        subject = new ObjectRef(module, parts[1], parts[2]);
        return true;
    }

    private static Task<(IReadOnlyList<DeliveryView> Statuses, bool Complete)?> StatusOrNullAsync(
        Guid? documentId, string? subject, DocumentReader reader, CancellationToken cancellationToken) =>
        reader.StatusAsync(documentId is { } id ? new DocumentId(id) : null, TryParseObjectRef(subject, out var parsed) ? parsed : null, cancellationToken);

    private IResult NotFoundProblem(string detail) => Problem(DomainError.Of(ModuleCode.DOC, "NOT-FOUND", detail));

    private IResult Problem(DomainError error) =>
        HttpContext.RequestServices.GetRequiredService<ProblemDetailsMapper>().ToResult(error, HttpContext);

    /// <summary>doc.Subject.export (BO-DOC-11): the DOC data package of a party.</summary>
    [HttpPost("subject/export")]
    [Authorize(Policy = DocumentsPermissions.SubjectExport)]
    public async Task<IResult> SubjectExportAsync(
        [FromBody] SubjectExportRequest request,
        [FromServices] ICommandHandler<ExportSubject, SubjectExportResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ExportSubject(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Subject.restrict (BO-DOC-11).</summary>
    [HttpPost("subject/restrict")]
    [Authorize(Policy = DocumentsPermissions.SubjectRestrict)]
    public async Task<IResult> SubjectRestrictAsync(
        [FromBody] SubjectRestrictRequest request,
        [FromServices] ICommandHandler<RestrictSubject, SubjectRestrictResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RestrictSubject(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>doc.Subject.erase (BO-DOC-11): statutory records are restricted (tombstone), never deleted.</summary>
    [HttpPost("subject/erase")]
    [Authorize(Policy = DocumentsPermissions.SubjectErase)]
    public async Task<IResult> SubjectEraseAsync(
        [FromBody] SubjectEraseRequest request,
        [FromServices] ICommandHandler<EraseSubject, SubjectEraseResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new EraseSubject(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
