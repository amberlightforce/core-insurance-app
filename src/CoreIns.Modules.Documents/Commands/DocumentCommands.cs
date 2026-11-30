using System.Text;
using System.Text.Json;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Documents.Contracts.Api;
using CoreIns.Modules.Documents.Contracts.Events;
using CoreIns.Modules.Documents.Domain;
using CoreIns.Modules.Documents.Persistence;
using CoreIns.Modules.Documents.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Modules.Documents.Services;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Contracts.Common;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Numbering;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Documents.Commands;

/// <summary>Documents settings: the legal entity's zone, which turns an instant into the business date of a proof.</summary>
public sealed class DocumentsOptions
{
    /// <summary>Configuration section.</summary>
    public const string Section = "Documents";

    /// <summary>IANA zone id of the legal entity (a stamp setting, not a regulatory value).</summary>
    public string TimeZone { get; set; } = "Europe/Athens";

    /// <summary>
    /// Retention classes the market pack defines for archived documents (BO-DOC-04). Empty until the pack supplies them (D-REG-07):
    /// <c>doc.Archive.setRetentionClass</c> rejects any class not listed and no duration is invented here.
    /// </summary>
    public string[] RetentionClasses { get; set; } = [];

    /// <summary>Most documents one evidence pack may hold; a larger scope is refused so the zip stays small (BO-DOC-04).</summary>
    public int EvidencePackMaxDocuments { get; set; } = 200;

    /// <summary>Most issued documents one completeness check inspects; the report says when it was cut off.</summary>
    public int CompletenessMaxDocuments { get; set; } = 2000;

    /// <summary>
    /// Base URL of Gotenberg for PDF rendering (BO-DOC-07). When empty, <c>DocRender:Url</c> (the local stack and bicep setting) is used;
    /// when both are empty a plain, non-PDF/A local fallback renders.
    /// </summary>
    public string? GotenbergUrl { get; set; }

    /// <summary>Most items one <c>doc.Document.requestBatch</c> call may carry (BO-DOC-09).</summary>
    public int BatchMaxItems { get; set; } = 100;

    /// <summary>Seconds before a Gotenberg call is abandoned.</summary>
    public int GotenbergTimeoutSeconds { get; set; } = 30;

    /// <summary>Code of the e-signature provider new envelopes use (BO-DOC-10); only the stub <c>stub-sign</c> exists.</summary>
    public string SignatureProvider { get; set; } = "stub-sign";

    /// <summary>
    /// Shared secret of the stub signature callbacks (HMAC-SHA256 in <c>X-Provider-Signature</c>). Empty by default: with no secret every
    /// <c>stub-sign</c> callback is refused (fail closed). Set it only in dev and test; it is never used in Production.
    /// </summary>
    public string? SignatureWebhookSecret { get; set; }

    /// <summary>Most reminders one signatory gets (BO-DOC-10).</summary>
    public int SignatureMaxReminders { get; set; } = 3;

    /// <summary>Hours that must pass before a signatory can be reminded again.</summary>
    public int SignatureReminderIntervalHours { get; set; } = 24;

    internal TimeZoneInfo Zone => TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
}

/// <summary><c>doc.Document.request</c>: render a letter from a template and hand it to the delivery channel.</summary>
internal sealed record RequestDocument(DocumentRequestSpec Spec) : ICommand<DocumentRequestOutcome>;

internal sealed class RequestDocumentValidator : AbstractValidator<RequestDocument>
{
    public RequestDocumentValidator()
    {
        RuleFor(c => c.Spec.TemplateKey).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Spec.RequestNo).NotEmpty().MaximumLength(128);
        RuleFor(c => c.Spec.Language).NotEmpty().MaximumLength(2);
    }
}

/// <summary>
/// Renders and "sends" one letter. Idempotent on (template key, request number): a repeat returns the same document and
/// sends nothing again (REQ-DOC RT-11). The medium follows the <see cref="StatutoryDeliveryRule"/>; rendering is never
/// proof of delivery, so the delivery stays <c>Sent</c> until a provider callback (<see cref="ReceiveProviderEventHandler"/>).
/// </summary>
internal sealed class RequestDocumentHandler(
    DocumentsDbContext db,
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    IClock clock,
    IEventPublisher events,
    INumberingService numbering,
    TemplateCatalogue catalogue,
    IOptions<DocumentsOptions> options) : ICommandHandler<RequestDocument, DocumentRequestOutcome>
{
    public async Task<Result<DocumentRequestOutcome>> HandleAsync(RequestDocument command, CancellationToken cancellationToken)
    {
        var spec = command.Spec;
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

        var existing = await db.Documents.AsNoTracking()
            .SingleOrDefaultAsync(d => d.LegalEntityId == legalEntity && d.TemplateKey == spec.TemplateKey && d.RequestNo == spec.RequestNo, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return new DocumentRequestOutcome(existing.DocumentId, DocumentNumber.Parse(existing.DocumentNumber), existing.Status, existing.Medium, IsDuplicate: true);
        }

        var now = clock.Now;
        var today = now.ToBusinessDate(options.Value.Zone);
        var template = await catalogue.ResolveLetterAsync(new TemplateScope(spec.TemplateKey, today.Value), cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", $"Unknown template '{spec.TemplateKey}' or no approved version in force.");
        }

        if (!Templates.IsLanguage(spec.Language))
        {
            return DomainError.Of(ModuleCode.DOC, "LANGUAGE-NOT-APPROVED", $"Language '{spec.Language}' is not approved for this template (el, en).");
        }

        if (spec.Medium is not null && !Media.IsKnown(spec.Medium))
        {
            return DomainError.Of(ModuleCode.DOC, "CHANNEL-NOT-PERMITTED", $"Medium '{spec.Medium}' is not available.");
        }

        var missing = Templates.Missing(template, spec.Placeholders);
        if (missing.Count > 0)
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", $"Missing placeholders: {string.Join(", ", missing)}.");
        }

        var medium = StatutoryDeliveryRule.MediumFor(template, spec.Medium);
        var documentId = DocumentId.New();
        var keys = BusinessKeys.Empty.With("documentId", documentId.Value.ToString("D"));
        var documentType = template.Key;

        events.Publish(new OutgoingEvent(
            EventDescriptor.From(DocumentRequestedV1.Descriptor), "Document", documentId.Value.ToString("D"),
            new DocumentRequestedV1 { RequestId = Guid.CreateVersion7(), DocumentType = documentType, SubjectRef = spec.Subject, RequesterType = "MODULE" },
            keys.With("requestId", spec.RequestNo)) { OccurredAt = now });

        var html = Templates.Render(template, spec.Language, spec.Placeholders);
        var bytes = Encoding.UTF8.GetBytes(html);
        var hash = Sha256Hash.Compute(bytes);
        var number = await numbering.NextAsync(new NumberRequest("DOCUMENT", today), cancellationToken).ConfigureAwait(false);

        var archive = new ArchiveRow
        {
            ArchiveId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            ContentType = "text/html; charset=utf-8",
            Content = bytes,
            ContentHash = hash.Value,
            Metadata = JsonSerializer.Serialize(new { documentId = documentId.Value, template = template.Key, templateVersion = template.Version, language = spec.Language }),
            CreatedAt = now,
        };
        var document = new DocumentRow
        {
            DocumentId = documentId,
            LegalEntityId = legalEntity,
            DocumentNumber = number.Value,
            TemplateKey = template.Key,
            TemplateVersion = template.Version,
            RequestNo = spec.RequestNo,
            SubjectModule = spec.Subject.Module.ToString(),
            SubjectType = spec.Subject.Type,
            SubjectId = spec.Subject.Id,
            RecipientPartyId = spec.RecipientPartyId,
            Language = spec.Language,
            Status = nameof(DocumentState.Rendered),
            Medium = medium,
            ArchiveId = archive.ArchiveId,
            ContentHash = hash.Value,
            CreatedAt = now,
            CreatedBy = context.Actor.ToString(),
            RenderedAt = now,
        };
        db.Archives.Add(archive);
        db.Documents.Add(document);
        db.Deliveries.Add(NewDelivery(document, medium, now, isReprint: false));

        events.Publish(new OutgoingEvent(
            EventDescriptor.From(DocumentRenderedV1.Descriptor), "Document", documentId.Value.ToString("D"),
            new DocumentRenderedV1
            {
                DocumentNumber = DocumentNumber.Parse(number.Value),
                DocumentType = documentType,
                SubjectRef = spec.Subject,
                Language = spec.Language,
                Binding = template.Key == Templates.NonPayNotice,
                ContentHash = hash,
                ArchiveId = archive.ArchiveId.ToString("D"),
                Recipients = [new Recipient { Role = "ADDRESSEE", PartyId = spec.RecipientPartyId }],
            },
            keys) { OccurredAt = now });

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new DocumentRequestOutcome(documentId, DocumentNumber.Parse(number.Value), document.Status, medium, IsDuplicate: false);
    }

    internal static DeliveryRow NewDelivery(DocumentRow document, string medium, Instant now, bool isReprint) => new()
    {
        DeliveryId = DeliveryId.New(),
        DocumentId = document.DocumentId,
        RecipientPartyId = document.RecipientPartyId,
        Channel = Media.ChannelFor(medium),
        Medium = medium,
        Status = nameof(DeliveryState.Sent),
        IsReprint = isReprint,
        CreatedAt = now,
        UpdatedAt = now,
    };
}

/// <summary>Body of a provider callback.</summary>
public sealed record ProviderEventBody
{
    /// <summary>The provider's own event id (idempotency key of the callback).</summary>
    public string? ProviderEventId { get; init; }

    /// <summary>The delivery the callback is about.</summary>
    public Guid? DeliveryId { get; init; }

    /// <summary><c>SENT</c>, <c>DELIVERED</c>, <c>RETURNED</c> or <c>BOUNCED</c>.</summary>
    public string? EventType { get; init; }

    /// <summary>The date the provider proves delivery (registered-post proof of delivery).</summary>
    public DateOnly? ProofDate { get; init; }

    /// <summary>The provider's proof reference.</summary>
    public string? ProofReference { get; init; }

    /// <summary>E-signature callbacks (<c>stub-sign</c>): the envelope the event is about.</summary>
    public Guid? EnvelopeId { get; init; }

    /// <summary>E-signature callbacks: the signatory the event is about.</summary>
    public Guid? SignerId { get; init; }
}

/// <summary>Result of a provider callback.</summary>
/// <param name="Outcome"><c>APPLIED</c>, <c>DUPLICATE</c>, <c>IGNORED_TERMINAL</c>, <c>IGNORED_TERMINAL_CONFLICT</c> or <c>REJECTED_NO_PROOF</c>.</param>
/// <param name="DeliveryStatus">Delivery status after the callback.</param>
public sealed record ProviderEventResult(string Outcome, string DeliveryStatus);

/// <summary><c>doc.ProviderEvent.receive</c>: dev and stub provider callbacks (D-SL6-11); never served in Production. <paramref name="SignatureVerified"/> is set by the controller after checking the HMAC (e-signature providers).</summary>
internal sealed record ReceiveProviderEvent(string Provider, ProviderEventBody Body, bool SignatureVerified = false) : ICommand<ProviderEventResult>;

internal sealed class ReceiveProviderEventValidator : AbstractValidator<ReceiveProviderEvent>
{
    public ReceiveProviderEventValidator()
    {
        RuleFor(c => c.Provider).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Body.ProviderEventId).NotEmpty().MaximumLength(200);
        RuleFor(c => c.Body.DeliveryId).NotNull().When(c => c.Provider != StubSignatureProvider.ProviderCode);
        RuleFor(c => c.Body.EventType).Must(t => t is "SENT" or "DELIVERED" or "RETURNED" or "BOUNCED").When(c => c.Provider != StubSignatureProvider.ProviderCode).WithMessage("eventType must be SENT, DELIVERED, RETURNED or BOUNCED.");
    }
}

/// <summary>
/// Applies a provider callback to a delivery. Delivery proof is a DELIVERED callback with a proof date; for registered
/// post (the non-payment notice) a DELIVERED without a proof date is recorded as evidence but proves nothing, so no
/// <c>DocumentDelivered</c> and no notification date follow (D-SL6-03). RETURNED publishes <c>DeliveryFailed</c>.
/// </summary>
internal sealed class ReceiveProviderEventHandler(
    DocumentsDbContext db,
    IClock clock,
    IEventPublisher events,
    IHostEnvironment environment,
    IOptions<DocumentsOptions> options,
    DocWorkTasks workTasks,
    ReceiveSignatureEventHandler signatureEvents) : ICommandHandler<ReceiveProviderEvent, ProviderEventResult>
{
    public async Task<Result<ProviderEventResult>> HandleAsync(ReceiveProviderEvent command, CancellationToken cancellationToken)
    {
        var body = command.Body;
        if (command.Provider == StubSignatureProvider.ProviderCode)
        {
            return await signatureEvents.HandleAsync(command.Provider, body, command.SignatureVerified, cancellationToken).ConfigureAwait(false);
        }

        if (environment.IsProduction() || !Media.IsStubProvider(command.Provider))
        {
            return DomainError.Of(ModuleCode.DOC, "NOT-FOUND", $"Provider '{command.Provider}' is not available.");
        }

        var eventId = body.ProviderEventId!;
        var seen = await db.Evidence.AsNoTracking()
            .AnyAsync(e => e.Provider == command.Provider && e.ProviderEventId == eventId, cancellationToken).ConfigureAwait(false);
        var deliveryId = new DeliveryId(body.DeliveryId!.Value);
        var delivery = await db.Deliveries.SingleOrDefaultAsync(d => d.DeliveryId == deliveryId, cancellationToken).ConfigureAwait(false);
        if (delivery is null)
        {
            return DomainError.Of(ModuleCode.DOC, "NOT-FOUND", "The delivery does not exist.");
        }

        if (seen)
        {
            return new ProviderEventResult("DUPLICATE", delivery.Status);
        }

        if (Media.ChannelFor(delivery.Medium) != command.Provider)
        {
            return DomainError.Of(ModuleCode.DOC, "CHANNEL-NOT-PERMITTED", $"Provider '{command.Provider}' does not carry this delivery.");
        }

        var now = clock.Now;
        var today = now.ToBusinessDate(options.Value.Zone);
        var proofDate = body.ProofDate is { } p ? new BusinessDate(p) : (BusinessDate?)null;
        var outcome = "APPLIED";
        var keys = BusinessKeys.Empty
            .With("documentId", delivery.DocumentId.Value.ToString("D"))
            .With("deliveryId", delivery.DeliveryId.Value.ToString("D"));

        var terminal = delivery.Status is nameof(DeliveryState.Delivered) or nameof(DeliveryState.Failed) or nameof(DeliveryState.Bounced);
        if (terminal)
        {
            // A conflicting event after a terminal state (RETURNED after DELIVERED, or the reverse) never flips the delivery; it is kept
            // as evidence and flagged for a human decision: a WRK activity is raised below (BO-DOC-03).
            var wasDelivered = delivery.Status == nameof(DeliveryState.Delivered);
            var conflicting = wasDelivered ? body.EventType is "RETURNED" or "BOUNCED" : body.EventType == "DELIVERED";
            outcome = conflicting ? "IGNORED_TERMINAL_CONFLICT" : "IGNORED_TERMINAL";
        }
        else if (body.EventType == "DELIVERED")
        {
            // Fail closed: registered post needs a proof date, and a proof cannot lie in the future.
            if ((delivery.Medium == Media.RegisteredPost && proofDate is null) || (proofDate is { } d && d.Value > today.Value))
            {
                outcome = "REJECTED_NO_PROOF";
            }
            else
            {
                var notification = proofDate ?? today;
                delivery.Status = nameof(DeliveryState.Delivered);
                delivery.NotificationDate = notification;
                delivery.ProofLevel = StatutoryDeliveryRule.ProofLevel(delivery.Medium);
                delivery.UpdatedAt = now;
                events.Publish(new OutgoingEvent(
                    EventDescriptor.From(DocumentDeliveredV1.Descriptor), "Document", delivery.DocumentId.Value.ToString("D"),
                    new DocumentDeliveredV1
                    {
                        DeliveryId = delivery.DeliveryId,
                        RecipientRole = delivery.RecipientRole,
                        RecipientPartyId = delivery.RecipientPartyId,
                        Channel = delivery.Channel,
                        Medium = delivery.Medium,
                        ProofLevel = delivery.ProofLevel,
                        NotificationDate = notification,
                        EvidencePackId = delivery.DocumentId.Value,
                    },
                    keys) { OccurredAt = now });
            }
        }
        else if (body.EventType is "RETURNED" or "BOUNCED")
        {
            var returned = body.EventType == "RETURNED";
            delivery.Status = returned ? nameof(DeliveryState.Failed) : nameof(DeliveryState.Bounced);
            delivery.FailureReason = returned ? "ReturnedMail" : "HardBounce";
            delivery.UpdatedAt = now;
            events.Publish(new OutgoingEvent(
                EventDescriptor.From(DeliveryFailedV1.Descriptor), "Document", delivery.DocumentId.Value.ToString("D"),
                new DeliveryFailedV1
                {
                    DeliveryId = delivery.DeliveryId,
                    RecipientRole = delivery.RecipientRole,
                    RecipientPartyId = delivery.RecipientPartyId,
                    Channel = delivery.Channel,
                    Reason = returned ? DeliveryFailedV1.ReasonValue.ReturnedMail : DeliveryFailedV1.ReasonValue.HardBounce,
                },
                keys) { OccurredAt = now });
        }

        db.Evidence.Add(new EvidenceRow
        {
            EvidenceId = Guid.CreateVersion7(),
            DeliveryId = delivery.DeliveryId,
            DocumentId = delivery.DocumentId,
            Provider = command.Provider,
            ProviderEventId = eventId,
            EventType = body.EventType!,
            ProofDate = proofDate,
            ProofReference = body.ProofReference,
            Outcome = outcome,
            ReceivedAt = now,
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (outcome == "IGNORED_TERMINAL_CONFLICT")
        {
            // One open activity per delivery: the idempotency key and the Work duplicate rule absorb repeated conflicting callbacks.
            await workTasks.RaiseDeliveryConflictAsync(delivery.DocumentId, delivery.DeliveryId, cancellationToken).ConfigureAwait(false);
        }

        return new ProviderEventResult(outcome, delivery.Status);
    }
}

/// <summary>
/// <c>doc.Document.reprint</c>: a new delivery of the same archived document (same content, same hash). A statutory notice (non-payment)
/// needs a reason and a second person: the call opens a <c>plt.Approval</c> request and returns <c>PENDING_APPROVAL</c> without any delivery
/// (REQ-DOC-205, BO-DOC-03); <see cref="DecideReprintHandler"/> creates the delivery once a checker other than the maker approves.
/// </summary>
internal sealed record ReprintDocument(DocumentId DocumentId, string? Reason) : ICommand<ReprintResult>;

internal sealed record ReprintResult(DocumentId DocumentId, DeliveryId? DeliveryId, string Medium, string Status = "REPRINTED", Guid? ApprovalRequestId = null);

/// <summary>The approval type of a statutory reprint: the owner decides it through <c>doc.Document.decideReprint</c>.</summary>
internal static class ReprintApproval
{
    public const string Type = "DOC.STATUTORY_REPRINT";
    public const string Authority = "DOC_STATUTORY_REPRINT";
    public const string ReferralRole = "Platform.Admin";
    public const string Pending = "PENDING_APPROVAL";

    public static ObjectRef Subject(DocumentId documentId) => new(ModuleCode.DOC, "Document", documentId.Value.ToString("D"));

    /// <summary>The checker approves exactly this document and this reason.</summary>
    public static Sha256Hash Hash(DocumentId documentId, string reason) =>
        Sha256Hash.ComputeUtf8($"{Type}|{documentId.Value:D}|{reason}");
}

internal sealed class ReprintDocumentHandler(DocumentsDbContext db, IClock clock, IServiceProvider services) : ICommandHandler<ReprintDocument, ReprintResult>
{
    public async Task<Result<ReprintResult>> HandleAsync(ReprintDocument command, CancellationToken cancellationToken)
    {
        var document = await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.DocumentId == command.DocumentId, cancellationToken).ConfigureAwait(false);
        if (document is null)
        {
            return DomainError.Of(ModuleCode.DOC, "NOT-FOUND", "The document does not exist.");
        }

        if (document.TemplateKey == Templates.NonPayNotice)
        {
            // Fail closed: a statutory reprint carries a reason and a second approver.
            if (string.IsNullOrWhiteSpace(command.Reason))
            {
                return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "A reprint of a statutory notice needs a reason.");
            }

            var reason = command.Reason.Trim();
            if (reason.Length > 900)
            {
                return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "The reason is at most 900 characters.");
            }

            if (services.GetService<IPlatformApprovalService>() is not { } approvals)
            {
                return DomainError.Of(ModuleCode.DOC, "APPROVAL-UNAVAILABLE", "The approval service is not available; the statutory reprint cannot be requested.");
            }

            try
            {
                var response = await approvals.RequestAsync(
                    new ApprovalRequestRequest
                    {
                        Type = ReprintApproval.Type,
                        ObjectRef = ReprintApproval.Subject(document.DocumentId),
                        PayloadHash = ReprintApproval.Hash(document.DocumentId, reason),
                        Authority = new ApprovalAuthority
                        {
                            Type = ReprintApproval.Authority,
                            Codes = new Dictionary<string, string> { ["template"] = document.TemplateKey },
                        },
                        ReferralRole = ReprintApproval.ReferralRole,
                        Reason = reason,
                    },
                    CommandOptions.New(),
                    cancellationToken).ConfigureAwait(false);
                return new ReprintResult(document.DocumentId, null, document.Medium, ReprintApproval.Pending, response.Request.RequestId);
            }
            catch (DomainException ex)
            {
                return ex.Error;
            }
        }

        var delivery = RequestDocumentHandler.NewDelivery(document, document.Medium, clock.Now, isReprint: true);
        db.Deliveries.Add(delivery);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ReprintResult(document.DocumentId, delivery.DeliveryId, document.Medium);
    }
}

/// <summary><c>doc.Document.decideReprint</c>: the checker's decision on a pending statutory reprint.</summary>
internal sealed record DecideReprint(Guid ApprovalRequestId, bool Approve, string? Comment) : ICommand<DecideReprintResult>;

internal sealed record DecideReprintResult(string Status, DocumentId DocumentId, DeliveryId? DeliveryId);

/// <summary>
/// Segregation of duties is <c>plt.Approval.decide</c>'s: the maker (and anyone acting for them) is refused with PLT-ERR-SELF-APPROVAL, the checker
/// must hold the <c>DOC_STATUTORY_REPRINT</c> authority. Approval creates the delivery after the decision is verified for exactly this document and reason.
/// </summary>
internal sealed class DecideReprintHandler(DocumentsDbContext db, IClock clock, IServiceProvider services) : ICommandHandler<DecideReprint, DecideReprintResult>
{
    public async Task<Result<DecideReprintResult>> HandleAsync(DecideReprint command, CancellationToken cancellationToken)
    {
        if (services.GetService<IPlatformApprovalService>() is not { } approvals)
        {
            return DomainError.Of(ModuleCode.DOC, "APPROVAL-UNAVAILABLE", "The approval service is not available; the reprint cannot be decided.");
        }

        try
        {
            var found = await approvals.GetAsync(command.ApprovalRequestId.ToString("D"), cancellationToken).ConfigureAwait(false);
            var request = found.Request;
            if (request.Type != ReprintApproval.Type || request.ObjectRef.Module != ModuleCode.DOC || !Guid.TryParse(request.ObjectRef.Id, out var documentGuid))
            {
                return DomainError.Of(ModuleCode.DOC, "NOT-FOUND", "The reprint request does not exist.");
            }

            var documentId = new DocumentId(documentGuid);
            var document = await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.DocumentId == documentId, cancellationToken).ConfigureAwait(false);
            if (document is null)
            {
                return DomainError.Of(ModuleCode.DOC, "NOT-FOUND", "The document does not exist.");
            }

            var hash = ReprintApproval.Hash(documentId, request.Reason ?? string.Empty);
            if (request.PayloadHash != hash)
            {
                return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "The reprint request does not match its approval.");
            }

            await approvals.DecideAsync(
                new ApprovalDecideRequest
                {
                    RequestId = command.ApprovalRequestId,
                    PayloadHash = hash,
                    Decision = command.Approve ? ApprovalDecideRequest.DecisionValue.Approve : ApprovalDecideRequest.DecisionValue.Reject,
                    Comment = string.IsNullOrWhiteSpace(command.Comment) ? null : command.Comment,
                },
                CommandOptions.New(),
                cancellationToken).ConfigureAwait(false);
            if (!command.Approve)
            {
                return new DecideReprintResult("REJECTED", documentId, null);
            }

            var verified = await approvals.VerifyForExecutionAsync(
                new ApprovalVerifyForExecutionRequest { RequestId = command.ApprovalRequestId, Hash = hash, Type = ReprintApproval.Type, ObjectRef = ReprintApproval.Subject(documentId) },
                cancellationToken).ConfigureAwait(false);
            if (!verified.Ok)
            {
                return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "The approval does not cover this reprint; nothing is sent that was not approved.");
            }

            var delivery = RequestDocumentHandler.NewDelivery(document, document.Medium, clock.Now, isReprint: true);
            db.Deliveries.Add(delivery);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new DecideReprintResult("APPROVED", documentId, delivery.DeliveryId);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }
}

/// <summary><c>doc.Archive.store</c>: stores bytes with a declared hash.</summary>
internal sealed record StoreArchive(ArchiveStoreRequest Request) : ICommand<ArchiveStoreResponse>;

internal sealed class StoreArchiveHandler(DocumentsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
    : ICommandHandler<StoreArchive, ArchiveStoreResponse>
{
    private const int MaxBytes = 5 * 1024 * 1024;

    public async Task<Result<ArchiveStoreResponse>> HandleAsync(StoreArchive command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (request.BinaryStream is not { ValueKind: JsonValueKind.String } stream || !TryDecode(stream.GetString(), out var bytes))
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "binaryStream must be a base64 string of at most 5 MB.");
        }

        var hash = Sha256Hash.Compute(bytes);
        if (request.DeclaredHash is { } declared && declared.Value != hash.Value)
        {
            return DomainError.Of(ModuleCode.DOC, "HASH-MISMATCH", "The declared hash does not match the content.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var archive = new ArchiveRow
        {
            ArchiveId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            ContentType = "application/octet-stream",
            Content = bytes,
            ContentHash = hash.Value,
            Metadata = request.Metadata is { ValueKind: JsonValueKind.Object } m ? m.GetRawText() : "{}",
            CreatedAt = clock.Now,
        };
        db.Archives.Add(archive);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ArchiveStoreResponse { ArchiveId = archive.ArchiveId, Hash = hash };
    }

    internal static bool TryDecode(string? text, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(text) || text.Length > MaxBytes * 4 / 3 + 4)
        {
            return false;
        }

        try
        {
            bytes = Convert.FromBase64String(text);
            return bytes.Length <= MaxBytes;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
