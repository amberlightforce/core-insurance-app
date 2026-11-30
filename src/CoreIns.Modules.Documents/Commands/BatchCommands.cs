using System.Globalization;
using System.Text;
using System.Text.Json;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Documents.Contracts.Api;
using CoreIns.Modules.Documents.Domain;
using CoreIns.Modules.Documents.Persistence;
using CoreIns.Modules.Documents.Queries;
using CoreIns.Modules.Documents.Rendering;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Numbering;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Documents.Commands;

/// <summary>Shared helpers of the batch, as-of and import commands (BO-DOC-09).</summary>
internal static class BatchSupport
{
    /// <summary>The request-number prefix of an as-of re-rendering; keeps its idempotency key apart from a normal request's.</summary>
    public const string AsOfPrefix = "ASOF-";

    /// <summary>The request-number prefix of an imported legacy document.</summary>
    public const string ImportPrefix = "IMPORT-";

    public static string LanguageOf(RequestContext context, string? overrideLanguage)
    {
        var language = overrideLanguage ?? context.Language.ToString().ToLowerInvariant();
        return Templates.IsLanguage(language) ? language : "el";
    }

    public static Instant StartOfDay(BusinessDate date, TimeZoneInfo zone)
    {
        var utc = TimeZoneInfo.ConvertTimeToUtc(date.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone);
        return Instant.FromUtc(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, utc.Second);
    }
}

/// <summary><c>doc.Document.requestBatch</c> (BO-DOC-09): many document requests in one call, each with its own idempotency key.</summary>
internal sealed record RequestBatch(DocumentRequestBatchRequest Request) : ICommand<DocumentRequestBatchResponse>;

/// <summary>
/// Runs every item through <c>doc.Document.request</c>, which is idempotent on (document type, itemKey). An item that fails is reported
/// as REJECTED and never stops the others. The batch row stores the outcomes: a repeated batch key with the same content returns them
/// (<c>replay</c>); the same key with other content is an idempotency mismatch.
/// </summary>
internal sealed class RequestBatchHandler(
    DocumentsDbContext db,
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    IClock clock,
    IServiceProvider services,
    IOptions<DocumentsOptions> options) : ICommandHandler<RequestBatch, DocumentRequestBatchResponse>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<Result<DocumentRequestBatchResponse>> HandleAsync(RequestBatch command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var max = Math.Max(1, options.Value.BatchMaxItems);
        if (string.IsNullOrWhiteSpace(request.BatchKey) || request.BatchKey.Length > 128)
        {
            return DomainError.Of(ModuleCode.DOC, "BATCH-INVALID", "batchKey is required (at most 128 characters).");
        }

        if (request.Items is not { Count: > 0 } items || items.Count > max)
        {
            return DomainError.Of(ModuleCode.DOC, "BATCH-INVALID", $"A batch holds 1 to {max} items.");
        }

        var duplicateKey = items.GroupBy(i => (i.DocumentType, i.ItemKey)).FirstOrDefault(g => g.Count() > 1);
        if (duplicateKey is not null)
        {
            return DomainError.Of(ModuleCode.DOC, "BATCH-INVALID", $"Item key '{duplicateKey.Key.ItemKey}' is used twice for {duplicateKey.Key.DocumentType}.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var hash = Sha256Hash.ComputeUtf8(JsonSerializer.Serialize(items, Json)).Value;
        var existing = await db.Batches.AsNoTracking()
            .SingleOrDefaultAsync(b => b.LegalEntityId == legalEntity && b.BatchKey == request.BatchKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.RequestHash != hash)
            {
                return DomainError.Of(ModuleCode.DOC, PlatformErrors.IdempotencyMismatch, "This batch key was used with different items.");
            }

            var stored = JsonSerializer.Deserialize<List<DocumentBatchItemOutcome>>(existing.Outcomes, Json) ?? [];
            return Response(existing.BatchId, stored, replay: true);
        }

        // The item handler is used directly, not through the command pipeline: its idempotency decorator would apply the batch's single
        // Idempotency-Key to every item. Each item is idempotent on (document type, itemKey) by itself.
        var requests = ActivatorUtilities.CreateInstance<RequestDocumentHandler>(services);
        var outcomes = new List<DocumentBatchItemOutcome>(items.Count);
        foreach (var item in items)
        {
            outcomes.Add(await RunItemAsync(requests, item, cancellationToken).ConfigureAwait(false));
        }

        var batchId = Guid.CreateVersion7();
        db.Batches.Add(new BatchRow
        {
            BatchId = batchId,
            LegalEntityId = legalEntity,
            BatchKey = request.BatchKey,
            RequestHash = hash,
            ItemCount = items.Count,
            Outcomes = JsonSerializer.Serialize(outcomes, Json),
            CreatedAt = clock.Now,
            CreatedBy = context.Actor.ToString(),
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Response(batchId, outcomes, replay: false);
    }

    private async Task<DocumentBatchItemOutcome> RunItemAsync(RequestDocumentHandler requests, DocumentBatchItem item, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(item.ItemKey) || item.ItemKey.Length > 128 || string.IsNullOrWhiteSpace(item.DocumentType))
        {
            return Rejected(item, "PAYLOAD-INVALID", "itemKey and documentType are required.");
        }

        var placeholders = item.Placeholders is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(item.Placeholders, StringComparer.Ordinal);
        var spec = new DocumentRequestSpec(
            item.DocumentType, item.ItemKey, item.Subject, item.RecipientPartyId, BatchSupport.LanguageOf(context, item.LanguageOverride), placeholders,
            item.Channel is { Length: > 0 } channel ? channel : null);
        try
        {
            var result = await requests.HandleAsync(new RequestDocument(spec), cancellationToken).ConfigureAwait(false);
            if (result.IsFailure)
            {
                return Rejected(item, result.Error!.Code.ToString(), result.Error.Detail);
            }

            return new DocumentBatchItemOutcome
            {
                ItemKey = item.ItemKey,
                Outcome = result.Value.IsDuplicate ? DocumentBatchItemOutcome.OutcomeValue.Duplicate : DocumentBatchItemOutcome.OutcomeValue.Created,
                DocumentId = result.Value.DocumentId,
                DocumentNumber = result.Value.DocumentNumber,
            };
        }
        catch (DomainException ex)
        {
            return Rejected(item, ex.Error.Code.ToString(), ex.Error.Detail);
        }
    }

    private static DocumentBatchItemOutcome Rejected(DocumentBatchItem item, string code, string? detail) =>
        new() { ItemKey = item.ItemKey ?? string.Empty, Outcome = DocumentBatchItemOutcome.OutcomeValue.Rejected, ErrorCode = code, Detail = detail };

    private static Result<DocumentRequestBatchResponse> Response(Guid batchId, List<DocumentBatchItemOutcome> outcomes, bool replay) =>
        new DocumentRequestBatchResponse
        {
            BatchId = batchId,
            Replay = replay,
            ItemCount = outcomes.Count,
            CreatedCount = outcomes.Count(o => o.Outcome == DocumentBatchItemOutcome.OutcomeValue.Created),
            DuplicateCount = outcomes.Count(o => o.Outcome == DocumentBatchItemOutcome.OutcomeValue.Duplicate),
            RejectedCount = outcomes.Count(o => o.Outcome == DocumentBatchItemOutcome.OutcomeValue.Rejected),
            Outcomes = outcomes,
        };
}

/// <summary><c>doc.Document.renderAsOf</c> (BO-DOC-09): a letter rendered again with the template version of a past date.</summary>
internal sealed record RenderAsOf(DocumentRenderAsOfRequest Request, BusinessDate? ValidAt, string? KnownAt) : ICommand<DocumentRenderAsOfResponse>;

/// <summary>
/// Stores a new document composed from the template version that was in force at <c>validAt</c> (wording mode AS_OF) or the version the subject's
/// latest document of that type was rendered from (ORIGINAL). Only APPROVED versions are used. Nothing is delivered and no event is published:
/// the copy is a reconstruction, not a new communication. Idempotent on (document type, requestNo).
/// </summary>
internal sealed class RenderAsOfHandler(
    DocumentsDbContext db,
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    IClock clock,
    INumberingService numbering,
    TemplateCatalogue catalogue,
    IOptions<DocumentsOptions> options) : ICommandHandler<RenderAsOf, DocumentRenderAsOfResponse>
{
    public async Task<Result<DocumentRenderAsOfResponse>> HandleAsync(RenderAsOf command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (string.IsNullOrWhiteSpace(request.RequestNo) || request.RequestNo.Length > 100 || string.IsNullOrWhiteSpace(request.Type))
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "requestNo and type are required.");
        }

        if (!Templates.IsLanguage(request.Language))
        {
            return DomainError.Of(ModuleCode.DOC, "LANGUAGE-NOT-APPROVED", $"Language '{request.Language}' is not approved for this template (el, en).");
        }

        if (command.KnownAt is not null)
        {
            return DomainError.Of(ModuleCode.DOC, "ASOF-UNSUPPORTED", "knownAt (what was known at a date) is not supported; use validAt.");
        }

        var mode = request.WordingMode ?? DocumentRenderAsOfRequest.WordingModeValue.AsOf;
        var zone = options.Value.Zone;
        var now = clock.Now;
        var today = now.ToBusinessDate(zone);
        var validAt = command.ValidAt ?? today;
        if (validAt.Value > today.Value)
        {
            return DomainError.Of(ModuleCode.DOC, "ASOF-UNSUPPORTED", "validAt lies in the future; an as-of rendering looks back.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var requestNo = BatchSupport.AsOfPrefix + request.RequestNo;
        var existing = await db.Documents.AsNoTracking()
            .SingleOrDefaultAsync(d => d.LegalEntityId == legalEntity && d.TemplateKey == request.Type && d.RequestNo == requestNo, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return new DocumentRenderAsOfResponse
            {
                DocumentId = existing.DocumentId,
                DocumentNumber = DocumentNumber.Parse(existing.DocumentNumber),
                TemplateVersion = existing.TemplateVersion,
                Duplicate = true,
            };
        }

        var type = await db.DocumentTypes.AsNoTracking().SingleOrDefaultAsync(t => t.DocumentType == request.Type, cancellationToken).ConfigureAwait(false);
        if (type is null)
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", $"Unknown document type '{request.Type}'.");
        }

        var template = mode == DocumentRenderAsOfRequest.WordingModeValue.Original
            ? await OriginalTemplateAsync(legalEntity, request, cancellationToken).ConfigureAwait(false)
            : await catalogue.ResolveAsync(new TemplateScope(request.Type, validAt.Value), cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            return DomainError.Of(ModuleCode.DOC, "BINDING-MISSING", mode == DocumentRenderAsOfRequest.WordingModeValue.Original
                ? "The subject has no earlier document of this type whose approved template version can be used."
                : "No approved template version was in force at validAt.");
        }

        var el = request.Language == "el";
        var clauses = await catalogue.ApprovedClausesAsync(cancellationToken).ConfigureAwait(false);
        var composed = TemplateComposer.Compose(
            template.DocumentType, request.Language, el ? template.TitleEl : template.TitleEn, el ? template.BodyEl : template.BodyEn,
            request.Payload, clauses, zone);
        if (!composed.IsSuccess)
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", string.Join(" ", composed.Problems));
        }

        var documentId = DocumentId.New();
        var bytes = Encoding.UTF8.GetBytes(composed.Html!);
        var hash = Sha256Hash.Compute(bytes);
        var number = await numbering.NextAsync(new NumberRequest("DOCUMENT", today), cancellationToken).ConfigureAwait(false);
        var archive = new ArchiveRow
        {
            ArchiveId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            ContentType = "text/html; charset=utf-8",
            Content = bytes,
            ContentHash = hash.Value,
            Metadata = JsonSerializer.Serialize(new
            {
                documentId = documentId.Value,
                template = template.DocumentType,
                templateVersion = template.Version,
                language = request.Language,
                asOf = new { validAt = validAt.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), wordingMode = mode.ToString().ToUpperInvariant() },
            }),
            CreatedAt = now,
        };
        db.Archives.Add(archive);
        db.Documents.Add(new DocumentRow
        {
            DocumentId = documentId,
            LegalEntityId = legalEntity,
            DocumentNumber = number.Value,
            TemplateKey = template.DocumentType,
            TemplateVersion = template.Version,
            RequestNo = requestNo,
            SubjectModule = request.Subject.Module.ToString(),
            SubjectType = request.Subject.Type,
            SubjectId = request.Subject.Id,
            RecipientPartyId = request.RecipientPartyId,
            Language = request.Language,
            Status = nameof(DocumentState.Rendered),
            Medium = type.DefaultMedium,
            ArchiveId = archive.ArchiveId,
            ContentHash = hash.Value,
            CreatedAt = now,
            CreatedBy = context.Actor.ToString(),
            RenderedAt = now,
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new DocumentRenderAsOfResponse
        {
            DocumentId = documentId,
            DocumentNumber = DocumentNumber.Parse(number.Value),
            TemplateVersion = template.Version,
            Duplicate = false,
        };
    }

    /// <summary>The APPROVED template version the subject's latest document of this type was rendered from.</summary>
    private async Task<TemplateRow?> OriginalTemplateAsync(LegalEntityId legalEntity, DocumentRenderAsOfRequest request, CancellationToken cancellationToken)
    {
        var module = request.Subject.Module.ToString();
        var version = await db.Documents.AsNoTracking()
            .Where(d => d.LegalEntityId == legalEntity && d.TemplateKey == request.Type && d.SubjectModule == module
                && d.SubjectType == request.Subject.Type && d.SubjectId == request.Subject.Id && d.TemplateVersion != null)
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => d.TemplateVersion)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return null;
        }

        return await db.Templates.AsNoTracking()
            .SingleOrDefaultAsync(t => t.DocumentType == request.Type && t.Version == version && t.Status == "APPROVED", cancellationToken).ConfigureAwait(false);
    }
}

/// <summary><c>doc.Document.import</c> (BO-DOC-09): a legacy file becomes an archive entry and a document row (migration).</summary>
internal sealed record ImportDocument(DocumentImportRequest Request) : ICommand<DocumentImportResponse>;

/// <summary>
/// Stores the file as-is (no template, no delivery, no event) with the legacy reference in the archive metadata. Idempotent on (document type,
/// legacyRef); a repeat with different content is refused. Fails closed on a content type outside the allow list, content that does not match its
/// declared type, an unknown document type or a hash that differs from the declared one.
/// </summary>
internal sealed class ImportDocumentHandler(
    DocumentsDbContext db,
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    IClock clock,
    INumberingService numbering,
    IOptions<DocumentsOptions> options) : ICommandHandler<ImportDocument, DocumentImportResponse>
{
    private static readonly HashSet<string> ContentTypes = new(StringComparer.Ordinal)
    {
        "application/pdf", "text/html", "text/plain", "image/png", "image/jpeg",
    };

    public async Task<Result<DocumentImportResponse>> HandleAsync(ImportDocument command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (string.IsNullOrWhiteSpace(request.LegacyRef) || request.LegacyRef.Length > 100 || string.IsNullOrWhiteSpace(request.DocumentType))
        {
            return DomainError.Of(ModuleCode.DOC, "IMPORT-INVALID", "legacyRef (at most 100 characters) and documentType are required.");
        }

        if (!ContentTypes.Contains(request.ContentType))
        {
            return DomainError.Of(ModuleCode.DOC, "IMPORT-INVALID", "contentType must be application/pdf, text/html, text/plain, image/png or image/jpeg.");
        }

        if (!Templates.IsLanguage(request.Language))
        {
            return DomainError.Of(ModuleCode.DOC, "LANGUAGE-NOT-APPROVED", $"Language '{request.Language}' is not approved (el, en).");
        }

        if (!StoreArchiveHandler.TryDecode(request.Binary, out var bytes) || bytes.Length == 0)
        {
            return DomainError.Of(ModuleCode.DOC, "IMPORT-INVALID", "binary must be a non-empty base64 string of at most 5 MB.");
        }

        if (!MatchesType(request.ContentType, bytes))
        {
            return DomainError.Of(ModuleCode.DOC, "IMPORT-INVALID", "The file content does not match its contentType.");
        }

        var hash = Sha256Hash.Compute(bytes);
        if (request.DeclaredHash is { } declared && declared.Value != hash.Value)
        {
            return DomainError.Of(ModuleCode.DOC, "HASH-MISMATCH", "The declared hash does not match the content.");
        }

        var zone = options.Value.Zone;
        var now = clock.Now;
        var today = now.ToBusinessDate(zone);
        if (request.IssuedOn is { } issuedOn && issuedOn.Value > today.Value)
        {
            return DomainError.Of(ModuleCode.DOC, "IMPORT-INVALID", "issuedOn lies in the future.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var requestNo = BatchSupport.ImportPrefix + request.LegacyRef;
        var existing = await db.Documents.AsNoTracking()
            .SingleOrDefaultAsync(d => d.LegalEntityId == legalEntity && d.TemplateKey == request.DocumentType && d.RequestNo == requestNo, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return existing.ContentHash == hash.Value
                ? new DocumentImportResponse
                {
                    ArchiveIds = [existing.ArchiveId],
                    DocumentIds = [existing.DocumentId],
                    DocumentNumber = DocumentNumber.Parse(existing.DocumentNumber),
                    Duplicate = true,
                }
                : DomainError.Of(ModuleCode.DOC, PlatformErrors.IdempotencyMismatch, "This legacyRef was imported with different content.");
        }

        var type = await db.DocumentTypes.AsNoTracking().SingleOrDefaultAsync(t => t.DocumentType == request.DocumentType, cancellationToken).ConfigureAwait(false);
        if (type is null)
        {
            return DomainError.Of(ModuleCode.DOC, "IMPORT-INVALID", $"Unknown document type '{request.DocumentType}'.");
        }

        var documentId = DocumentId.New();
        var number = await numbering.NextAsync(new NumberRequest("DOCUMENT", today), cancellationToken).ConfigureAwait(false);
        var archive = new ArchiveRow
        {
            ArchiveId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            ContentType = request.ContentType,
            Content = bytes,
            ContentHash = hash.Value,
            Metadata = JsonSerializer.Serialize(new
            {
                documentId = documentId.Value,
                imported = true,
                legacyRef = request.LegacyRef,
                issuedOn = request.IssuedOn?.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                source = request.Metadata is { ValueKind: JsonValueKind.Object } m ? m : (JsonElement?)null,
            }),
            CreatedAt = now,
        };
        db.Archives.Add(archive);
        db.Documents.Add(new DocumentRow
        {
            DocumentId = documentId,
            LegalEntityId = legalEntity,
            DocumentNumber = number.Value,
            TemplateKey = request.DocumentType,
            TemplateVersion = null,
            RequestNo = requestNo,
            SubjectModule = request.Subject.Module.ToString(),
            SubjectType = request.Subject.Type,
            SubjectId = request.Subject.Id,
            RecipientPartyId = request.RecipientPartyId,
            Language = request.Language,
            Status = nameof(DocumentState.Rendered),
            Medium = type.DefaultMedium,
            ArchiveId = archive.ArchiveId,
            ContentHash = hash.Value,
            CreatedAt = now,
            CreatedBy = context.Actor.ToString(),
            RenderedAt = request.IssuedOn is { } issued ? BatchSupport.StartOfDay(issued, zone) : now,
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new DocumentImportResponse
        {
            ArchiveIds = [archive.ArchiveId],
            DocumentIds = [documentId],
            DocumentNumber = DocumentNumber.Parse(number.Value),
            Duplicate = false,
        };
    }

    /// <summary>Magic-number check so a file cannot claim a type it is not. TODO(hardening): virus scan and deeper format validation.</summary>
    private static bool MatchesType(string contentType, byte[] bytes) => contentType switch
    {
        "application/pdf" => bytes.AsSpan().StartsWith("%PDF-"u8),
        "image/png" => bytes.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 }),
        "image/jpeg" => bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }),
        _ => !bytes.AsSpan().Contains((byte)0),
    };
}
