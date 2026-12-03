using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Documents.Contracts.Api;
using CoreIns.Modules.Documents.Contracts.Events;
using CoreIns.Modules.Documents.Domain;
using CoreIns.Modules.Documents.Persistence;
using CoreIns.Modules.Documents.Services;
using CoreIns.Modules.Documents.Services.Dsar;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts.Common;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Documents.Commands;

/// <summary>Stored form of an envelope document (the JSON in <c>signature_envelope.documents</c>).</summary>
internal sealed record StoredEnvelopeDocument(Guid DocumentId, string ContentHash, Guid? SignedArchiveId);

/// <summary>Shared rules of the e-signature commands (BO-DOC-10).</summary>
internal static class SignatureSupport
{
    public const string Simple = "SIMPLE";
    public const int MaxDocuments = 10;
    public const int MaxSignatories = 10;
    public const int MaxReason = 500;
    public const string RenditionKind = "SIGNED_STUB";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static List<StoredEnvelopeDocument> ReadDocuments(SignatureEnvelopeRow row) =>
        JsonSerializer.Deserialize<List<StoredEnvelopeDocument>>(row.Documents, Json) ?? [];

    public static string WriteDocuments(IEnumerable<StoredEnvelopeDocument> documents) => JsonSerializer.Serialize(documents, Json);

    /// <summary>AI agents hold no signature rights (REQ-DOC-273).</summary>
    public static DomainError? HumanOnly(RequestContext context) =>
        context.Actor.Kind == ActorKind.AiAgent
            ? DomainError.Of(ModuleCode.DOC, "HUMAN-SIGNATURE-REQUIRED", "Signature envelopes and signatures need a human actor; an AI agent cannot do this.")
            : null;

    public static DomainError NotFound() => DomainError.Of(ModuleCode.DOC, "NOT-FOUND", "The signature envelope does not exist in your legal entity.");

    public static DomainError Conflict(string detail) => DomainError.Of(ModuleCode.DOC, "INVALID-STATE-TRANSITION", detail);

    public static DomainError Unavailable(string detail) => DomainError.Of(ModuleCode.DOC, "PROVIDER-UNAVAILABLE", detail);

    public static string Mask(string identifier)
    {
        var at = identifier.IndexOf('@', StringComparison.Ordinal);
        return at <= 0 ? "***" : $"{identifier[0]}***{identifier[at..]}";
    }

    public static bool IsEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 254 || value.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var at = value.IndexOf('@', StringComparison.Ordinal);
        return at > 0 && at == value.LastIndexOf('@') && at < value.Length - 3 && value.IndexOf('.', at) > at + 1 && !value.EndsWith('.');
    }

    public static ISignatureProvider? ProviderFor(IEnumerable<ISignatureProvider> providers, string code) => providers.FirstOrDefault(p => p.Code == code);

    /// <summary>An overdue Sent envelope is Expired. Returns true when the row changed (the caller saves).</summary>
    public static bool ApplyExpiry(SignatureEnvelopeRow envelope, IReadOnlyList<SignerRow> signers, Instant now, IEventPublisher events)
    {
        if (envelope.Status != "Sent" || envelope.Deadline is not { } deadline || deadline > now)
        {
            return false;
        }

        envelope.Status = "Expired";
        envelope.RowVersion++;
        var open = signers.Where(s => s.Status is "Pending" or "Notified" or "Viewed").OrderBy(s => s.Order).FirstOrDefault();
        events.Publish(new OutgoingEvent(
            EventDescriptor.From(SignatureDeclinedV1.Descriptor), "SignatureEnvelope", envelope.EnvelopeId.ToString("D"),
            new SignatureDeclinedV1
            {
                SubjectRef = new ObjectRef(Enum.Parse<ModuleCode>(envelope.SubjectModule), envelope.SubjectType, envelope.SubjectId),
                Reason = SignatureDeclinedV1.ReasonValue.Expired,
                SignatoryRole = open?.Role ?? "UNKNOWN",
            },
            BusinessKeys.Empty.With("envelopeId", envelope.EnvelopeId.ToString("D"))) { OccurredAt = now });
        return true;
    }

    public static SignatureEnvelope ToApi(SignatureEnvelopeRow row, IReadOnlyList<SignerRow> signers, Instant now)
    {
        var status = row.Status == "Sent" && row.Deadline is { } d && d <= now ? "Expired" : row.Status;
        return new SignatureEnvelope
        {
            EnvelopeId = row.EnvelopeId,
            Status = Enum.Parse<SignatureEnvelope.StatusValue>(status),
            Level = row.Level,
            Provider = row.Provider,
            ProviderRef = row.ProviderRef,
            Subject = new ObjectRef(Enum.Parse<ModuleCode>(row.SubjectModule), row.SubjectType, row.SubjectId),
            Deadline = row.Deadline,
            Documents =
            [
                .. ReadDocuments(row).Select(d2 => new SignatureEnvelopeDocument
                {
                    DocumentId = new DocumentId(d2.DocumentId),
                    ContentHash = Sha256Hash.TryParse(d2.ContentHash, out var hash) ? hash : default,
                    SignedArchiveId = d2.SignedArchiveId,
                }),
            ],
            Signatories =
            [
                .. signers.OrderBy(s => s.Order).ThenBy(s => s.SignerId).Select(s => new SignatureSignatory
                {
                    SignerId = s.SignerId,
                    Role = s.Role,
                    PartyId = s.PartyId,
                    MaskedIdentifier = s.MaskedIdentifier,
                    Order = s.Order,
                    Status = Enum.Parse<SignatureSignatory.StatusValue>(s.Status),
                    ReminderCount = s.ReminderCount,
                    LastRemindedAt = s.LastRemindedAt,
                    SignedAt = s.SignedAt,
                }),
            ],
            CreatedAt = row.CreatedAt,
            SentAt = row.SentAt,
            CompletedAt = row.CompletedAt,
            VoidedAt = row.VoidedAt,
            VoidReason = row.VoidReason,
        };
    }

    /// <summary>Loads an envelope of the legal entity with its signatories (tracked).</summary>
    public static async Task<(SignatureEnvelopeRow? Envelope, List<SignerRow> Signers)> LoadAsync(
        DocumentsDbContext db, LegalEntityId entity, Guid envelopeId, CancellationToken cancellationToken)
    {
        var envelope = await db.SignatureEnvelopes.SingleOrDefaultAsync(e => e.EnvelopeId == envelopeId && e.LegalEntityId == entity, cancellationToken).ConfigureAwait(false);
        if (envelope is null)
        {
            return (null, []);
        }

        var signers = await db.Signers.Where(s => s.EnvelopeId == envelopeId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return (envelope, signers);
    }

    /// <summary>Saves; a concurrent change of the same envelope is a 409, never a 500 (pitfall 15).</summary>
    public static async Task<DomainError?> SaveAsync(DocumentsDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The envelope was changed by another request; read it again and retry.");
        }
    }

    /// <summary>Notifies the signatories of the lowest order that has not finished (Pending to Notified).</summary>
    public static void NotifyNextGroup(IReadOnlyList<SignerRow> signers)
    {
        var next = signers.Where(s => s.Status is "Pending" or "Notified" or "Viewed").Select(s => (int?)s.Order).Min();
        if (next is null)
        {
            return;
        }

        foreach (var s in signers.Where(s => s.Order == next && s.Status == "Pending"))
        {
            s.Status = "Notified";
        }
    }
}

/// <summary><c>doc.Signature.createEnvelope</c>: a Draft envelope of issued documents with its signatories (BO-DOC-10).</summary>
internal sealed record CreateEnvelope(SignatureCreateEnvelopeRequest Request) : ICommand<SignatureCreateEnvelopeResponse>;

internal sealed class CreateEnvelopeHandler(
    DocumentsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IEnumerable<ISignatureProvider> providers, IOptions<DocumentsOptions> options)
    : ICommandHandler<CreateEnvelope, SignatureCreateEnvelopeResponse>
{
    public async Task<Result<SignatureCreateEnvelopeResponse>> HandleAsync(CreateEnvelope command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (SignatureSupport.HumanOnly(context) is { } ai)
        {
            return ai;
        }

        var level = request.Level is { } l ? l.ToString().ToUpperInvariant() : SignatureSupport.Simple;
        var provider = SignatureSupport.ProviderFor(providers, options.Value.SignatureProvider);
        if (provider is null || !provider.IsAvailable)
        {
            return SignatureSupport.Unavailable("No e-signature provider is available.");
        }

        if (!provider.SupportsLevel(level))
        {
            return SignatureSupport.Unavailable($"The provider does not offer {level} signatures.");
        }

        var documentIds = request.DocumentIds?.Distinct().ToList() ?? [];
        var inputs = request.Signatories ?? [];
        if (documentIds.Count is < 1 or > SignatureSupport.MaxDocuments || documentIds.Count != request.DocumentIds!.Count)
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", $"An envelope holds 1 to {SignatureSupport.MaxDocuments} different documents.");
        }

        if (inputs.Count is < 1 or > SignatureSupport.MaxSignatories)
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", $"An envelope has 1 to {SignatureSupport.MaxSignatories} signatories.");
        }

        foreach (var input in inputs)
        {
            if (!SignatureSupport.IsEmail(input.Identifier))
            {
                return DomainError.Of(ModuleCode.DOC, "SIGNATORY-IDENTIFIER-MISSING", "Every signatory needs a valid email address as identifier.");
            }

            if (string.IsNullOrWhiteSpace(input.Role) || input.Role.Length > 64 || input.Order is < 1)
            {
                return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "Every signatory needs a role (at most 64 characters) and an order of 1 or more.");
            }
        }

        if (inputs.Select(i => i.PartyId).Distinct().Count() != inputs.Count)
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "A party can sign an envelope only once.");
        }

        var now = clock.Now;
        if (request.Deadline is { } deadline && deadline <= now)
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "The deadline must lie in the future.");
        }

        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var documents = await db.Documents.AsNoTracking().Where(d => documentIds.Contains(d.DocumentId) && d.LegalEntityId == entity).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (documents.Count != documentIds.Count)
        {
            return DomainError.Of(ModuleCode.DOC, "NOT-FOUND", "A document does not exist in your legal entity.");
        }

        if (documents.Any(d => d.Status != nameof(DocumentState.Rendered)))
        {
            return SignatureSupport.Conflict("Only rendered documents can be signed.");
        }

        var first = documents[0];
        if (documents.Any(d => d.SubjectModule != first.SubjectModule || d.SubjectType != first.SubjectType || d.SubjectId != first.SubjectId))
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "All documents of an envelope must be about the same subject.");
        }

        foreach (var input in inputs)
        {
            if (await DsarRestrictions.IsRestrictedAsync(db, input.PartyId, DocumentsDsarParticipant.Delivery, cancellationToken).ConfigureAwait(false))
            {
                return DomainError.Of(ModuleCode.DOC, "DSAR-RESTRICTED", "A signatory's data is restricted (DSAR); no envelope is created.");
            }
        }

        var envelope = new SignatureEnvelopeRow
        {
            EnvelopeId = Guid.CreateVersion7(),
            LegalEntityId = entity,
            SubjectModule = first.SubjectModule,
            SubjectType = first.SubjectType,
            SubjectId = first.SubjectId,
            Level = level,
            Provider = provider.Code,
            Status = "Draft",
            Deadline = request.Deadline,
            Documents = SignatureSupport.WriteDocuments(documentIds.Select(id => new StoredEnvelopeDocument(id.Value, documents.Single(d => d.DocumentId == id).ContentHash, null))),
            CreatedAt = now,
            CreatedBy = context.Actor.ToString(),
        };
        var signers = inputs.Select((input, index) => new SignerRow
        {
            SignerId = Guid.CreateVersion7(),
            EnvelopeId = envelope.EnvelopeId,
            Role = input.Role.Trim(),
            PartyId = input.PartyId,
            MaskedIdentifier = SignatureSupport.Mask(input.Identifier),
            IdentifierHash = Sha256Hash.ComputeUtf8(input.Identifier.Trim().ToLowerInvariant()).Value,
            Order = input.Order ?? index + 1,
            Status = "Pending",
        }).ToList();

        // TODO(hardening): keep the clear identifier encrypted (PRD "Identifier encrypted") once a real provider needs it to notify the signatory.
        db.SignatureEnvelopes.Add(envelope);
        db.Signers.AddRange(signers);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new SignatureCreateEnvelopeResponse { Envelope = SignatureSupport.ToApi(envelope, signers, now) };
    }
}

/// <summary><c>doc.Signature.send</c>: hands a Draft envelope to the provider.</summary>
internal sealed record SendEnvelope(Guid EnvelopeId) : ICommand<SignatureSendResponse>;

internal sealed class SendEnvelopeHandler(
    DocumentsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IEventPublisher events, IEnumerable<ISignatureProvider> providers)
    : ICommandHandler<SendEnvelope, SignatureSendResponse>
{
    public async Task<Result<SignatureSendResponse>> HandleAsync(SendEnvelope command, CancellationToken cancellationToken)
    {
        if (SignatureSupport.HumanOnly(context) is { } ai)
        {
            return ai;
        }

        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var (envelope, signers) = await SignatureSupport.LoadAsync(db, entity, command.EnvelopeId, cancellationToken).ConfigureAwait(false);
        if (envelope is null)
        {
            return SignatureSupport.NotFound();
        }

        var now = clock.Now;
        if (SignatureSupport.ApplyExpiry(envelope, signers, now, events))
        {
            if (await SignatureSupport.SaveAsync(db, cancellationToken).ConfigureAwait(false) is { } lost)
            {
                return lost;
            }
        }

        if (envelope.Status == "Sent")
        {
            return new SignatureSendResponse { Envelope = SignatureSupport.ToApi(envelope, signers, now) };
        }

        if (envelope.Status != "Draft")
        {
            return SignatureSupport.Conflict($"A {envelope.Status} envelope cannot be sent.");
        }

        var provider = SignatureSupport.ProviderFor(providers, envelope.Provider);
        if (provider is null || !provider.IsAvailable)
        {
            return SignatureSupport.Unavailable("The e-signature provider is not available.");
        }

        if (envelope.Deadline is { } deadline && deadline <= now)
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "The deadline has passed; create a new envelope.");
        }

        var dispatch = new SignatureDispatch(
            envelope.EnvelopeId, envelope.Level, envelope.Deadline,
            [.. SignatureSupport.ReadDocuments(envelope).Select(d => new SignatureDispatchDocument(d.DocumentId, d.ContentHash))],
            [.. signers.Select(s => new SignatureDispatchSigner(s.SignerId, s.Role, s.Order, s.MaskedIdentifier))]);
        envelope.ProviderRef = await provider.SendAsync(dispatch, cancellationToken).ConfigureAwait(false);
        envelope.Status = "Sent";
        envelope.SentAt = now;
        envelope.RowVersion++;
        SignatureSupport.NotifyNextGroup(signers);
        if (await SignatureSupport.SaveAsync(db, cancellationToken).ConfigureAwait(false) is { } error)
        {
            return error;
        }

        return new SignatureSendResponse { Envelope = SignatureSupport.ToApi(envelope, signers, now) };
    }
}

/// <summary><c>doc.Signature.remind</c>: reminds the notified signatories of a Sent envelope.</summary>
internal sealed record RemindEnvelope(Guid EnvelopeId, Guid? SignerId) : ICommand<SignatureRemindResponse>;

internal sealed class RemindEnvelopeHandler(
    DocumentsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IEventPublisher events,
    IEnumerable<ISignatureProvider> providers, IOptions<DocumentsOptions> options) : ICommandHandler<RemindEnvelope, SignatureRemindResponse>
{
    public async Task<Result<SignatureRemindResponse>> HandleAsync(RemindEnvelope command, CancellationToken cancellationToken)
    {
        if (SignatureSupport.HumanOnly(context) is { } ai)
        {
            return ai;
        }

        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var (envelope, signers) = await SignatureSupport.LoadAsync(db, entity, command.EnvelopeId, cancellationToken).ConfigureAwait(false);
        if (envelope is null)
        {
            return SignatureSupport.NotFound();
        }

        var now = clock.Now;
        if (SignatureSupport.ApplyExpiry(envelope, signers, now, events)
            && await SignatureSupport.SaveAsync(db, cancellationToken).ConfigureAwait(false) is { } lost)
        {
            return lost;
        }

        if (envelope.Status != "Sent")
        {
            return SignatureSupport.Conflict($"Only a sent envelope can be reminded; this one is {envelope.Status}.");
        }

        var interval = TimeSpan.FromHours(Math.Max(1, options.Value.SignatureReminderIntervalHours));
        var max = Math.Max(1, options.Value.SignatureMaxReminders);
        var candidates = signers.Where(s => s.Status is "Notified" or "Viewed" && (command.SignerId is null || s.SignerId == command.SignerId)).ToList();
        if (command.SignerId is { } wanted && signers.All(s => s.SignerId != wanted))
        {
            return DomainError.Of(ModuleCode.DOC, "NOT-FOUND", "The signatory does not belong to this envelope.");
        }

        var due = candidates.Where(s => s.ReminderCount < max && (s.LastRemindedAt is not { } last || now - last >= interval)).ToList();
        if (due.Count == 0)
        {
            return SignatureSupport.Conflict("No signatory can be reminded now (not notified, reminded within the interval, or the reminder limit is reached).");
        }

        var provider = SignatureSupport.ProviderFor(providers, envelope.Provider);
        if (provider is null || !provider.IsAvailable)
        {
            return SignatureSupport.Unavailable("The e-signature provider is not available.");
        }

        await provider.RemindAsync(envelope.ProviderRef ?? string.Empty, [.. due.Select(s => s.SignerId)], cancellationToken).ConfigureAwait(false);
        foreach (var s in due)
        {
            s.ReminderCount++;
            s.LastRemindedAt = now;
        }

        envelope.RowVersion++;
        if (await SignatureSupport.SaveAsync(db, cancellationToken).ConfigureAwait(false) is { } error)
        {
            return error;
        }

        return new SignatureRemindResponse { Envelope = SignatureSupport.ToApi(envelope, signers, now), RemindedCount = due.Count };
    }
}

/// <summary><c>doc.Signature.void</c>: cancels a Draft or Sent envelope.</summary>
internal sealed record VoidEnvelope(Guid EnvelopeId, string? Reason) : ICommand<SignatureVoidResponse>;

internal sealed class VoidEnvelopeHandler(
    DocumentsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IEventPublisher events, IEnumerable<ISignatureProvider> providers)
    : ICommandHandler<VoidEnvelope, SignatureVoidResponse>
{
    public async Task<Result<SignatureVoidResponse>> HandleAsync(VoidEnvelope command, CancellationToken cancellationToken)
    {
        if (SignatureSupport.HumanOnly(context) is { } ai)
        {
            return ai;
        }

        if (string.IsNullOrWhiteSpace(command.Reason) || command.Reason.Trim().Length > SignatureSupport.MaxReason)
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", $"A reason (at most {SignatureSupport.MaxReason} characters) is required.");
        }

        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var (envelope, signers) = await SignatureSupport.LoadAsync(db, entity, command.EnvelopeId, cancellationToken).ConfigureAwait(false);
        if (envelope is null)
        {
            return SignatureSupport.NotFound();
        }

        var now = clock.Now;
        if (SignatureSupport.ApplyExpiry(envelope, signers, now, events)
            && await SignatureSupport.SaveAsync(db, cancellationToken).ConfigureAwait(false) is { } lost)
        {
            return lost;
        }

        if (envelope.Status == "Voided")
        {
            return new SignatureVoidResponse { Envelope = SignatureSupport.ToApi(envelope, signers, now) };
        }

        if (envelope.Status is not ("Draft" or "Sent"))
        {
            return SignatureSupport.Conflict($"A {envelope.Status} envelope cannot be voided.");
        }

        if (envelope.Status == "Sent" && SignatureSupport.ProviderFor(providers, envelope.Provider) is { IsAvailable: true } provider)
        {
            await provider.VoidAsync(envelope.ProviderRef ?? string.Empty, command.Reason.Trim(), cancellationToken).ConfigureAwait(false);
        }

        envelope.Status = "Voided";
        envelope.VoidedAt = now;
        envelope.VoidReason = command.Reason.Trim();
        envelope.RowVersion++;
        if (await SignatureSupport.SaveAsync(db, cancellationToken).ConfigureAwait(false) is { } error)
        {
            return error;
        }

        return new SignatureVoidResponse { Envelope = SignatureSupport.ToApi(envelope, signers, now) };
    }
}

/// <summary>Reads one envelope (an overdue Sent envelope shows as Expired; nothing is written).</summary>
internal sealed class SignatureReader(DocumentsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
{
    public async Task<SignatureEnvelope?> GetAsync(Guid envelopeId, CancellationToken cancellationToken)
    {
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var envelope = await db.SignatureEnvelopes.AsNoTracking().SingleOrDefaultAsync(e => e.EnvelopeId == envelopeId && e.LegalEntityId == entity, cancellationToken).ConfigureAwait(false);
        if (envelope is null)
        {
            return null;
        }

        var signers = await db.Signers.AsNoTracking().Where(s => s.EnvelopeId == envelopeId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return SignatureSupport.ToApi(envelope, signers, clock.Now);
    }
}

/// <summary>Verifies the HMAC-SHA256 a provider puts on its callback (fail closed: no secret configured means every callback is refused).</summary>
internal static class SignatureWebhook
{
    public const string Header = "X-Provider-Signature";

    public static string Canonical(ProviderEventBody body) =>
        $"{body.ProviderEventId}|{body.EnvelopeId:D}|{body.SignerId:D}|{body.EventType}";

    public static string Sign(string secret, ProviderEventBody body) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(Canonical(body))));

    public static bool Verify(string? secret, string? header, ProviderEventBody body)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(header))
        {
            return false;
        }

        var expected = Encoding.ASCII.GetBytes(Sign(secret, body));
        var actual = Encoding.ASCII.GetBytes(header.Trim().ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }
}

/// <summary>
/// Applies a verified <c>stub-sign</c> callback (SIGNED, DECLINED, VIEWED) to an envelope. Idempotent on the provider event id; an event
/// that does not fit the envelope state is recorded and ignored, never applied. A completed envelope stores one signed rendition per
/// document and publishes <c>SignatureCompleted</c>; a decline publishes <c>SignatureDeclined</c>.
/// </summary>
internal sealed class ReceiveSignatureEventHandler(
    DocumentsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IEventPublisher events, IHostEnvironment environment)
{
    public async Task<Result<ProviderEventResult>> HandleAsync(string provider, ProviderEventBody body, bool signatureVerified, CancellationToken cancellationToken)
    {
        if (environment.IsProduction() || provider != StubSignatureProvider.ProviderCode)
        {
            return DomainError.Of(ModuleCode.DOC, "NOT-FOUND", $"Provider '{provider}' is not available.");
        }

        if (!signatureVerified)
        {
            return DomainError.Of(ModuleCode.DOC, "FORBIDDEN", "The provider signature is missing or invalid.");
        }

        if (SignatureSupport.HumanOnly(context) is { } ai)
        {
            return ai;
        }

        if (string.IsNullOrWhiteSpace(body.ProviderEventId) || body.ProviderEventId.Length > 200 || body.EnvelopeId is null
            || body.EventType is not ("SIGNED" or "DECLINED" or "VIEWED") || (body.SignerId is null))
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "providerEventId, envelopeId, signerId and eventType (SIGNED, DECLINED, VIEWED) are required.");
        }

        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var (envelope, signers) = await SignatureSupport.LoadAsync(db, entity, body.EnvelopeId.Value, cancellationToken).ConfigureAwait(false);
        if (envelope is null)
        {
            return SignatureSupport.NotFound();
        }

        if (await db.SignatureEvents.AsNoTracking().AnyAsync(e => e.Provider == provider && e.ProviderEventId == body.ProviderEventId, cancellationToken).ConfigureAwait(false))
        {
            return new ProviderEventResult("DUPLICATE", envelope.Status);
        }

        var now = clock.Now;
        SignatureSupport.ApplyExpiry(envelope, signers, now, events);
        var signer = signers.SingleOrDefault(s => s.SignerId == body.SignerId);
        var outcome = "APPLIED";
        if (signer is null)
        {
            outcome = "IGNORED_UNKNOWN_SIGNER";
        }
        else if (envelope.Status != "Sent")
        {
            outcome = "IGNORED_NOT_SENT";
        }
        else if (signer.Status is not ("Notified" or "Viewed"))
        {
            outcome = "IGNORED_NOT_NOTIFIED";
        }
        else if (body.EventType == "VIEWED")
        {
            signer.Status = "Viewed";
        }
        else if (body.EventType == "DECLINED")
        {
            signer.Status = "Declined";
            envelope.Status = "Declined";
            envelope.RowVersion++;
            events.Publish(new OutgoingEvent(
                EventDescriptor.From(SignatureDeclinedV1.Descriptor), "SignatureEnvelope", envelope.EnvelopeId.ToString("D"),
                new SignatureDeclinedV1
                {
                    SubjectRef = new ObjectRef(Enum.Parse<ModuleCode>(envelope.SubjectModule), envelope.SubjectType, envelope.SubjectId),
                    Reason = SignatureDeclinedV1.ReasonValue.Declined,
                    SignatoryRole = signer.Role,
                },
                BusinessKeys.Empty.With("envelopeId", envelope.EnvelopeId.ToString("D"))) { OccurredAt = now });
        }
        else
        {
            signer.Status = "Signed";
            signer.SignedAt = now;
            envelope.RowVersion++;
            if (signers.All(s => s.Status == "Signed"))
            {
                await CompleteAsync(envelope, signers, now, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                SignatureSupport.NotifyNextGroup(signers);
            }
        }

        db.SignatureEvents.Add(new SignatureEventRow
        {
            SignatureEventId = Guid.CreateVersion7(),
            EnvelopeId = envelope.EnvelopeId,
            SignerId = body.SignerId,
            Provider = provider,
            ProviderEventId = body.ProviderEventId,
            EventType = body.EventType,
            Outcome = outcome,
            ReceivedAt = now,
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return SignatureSupport.Conflict("The envelope was changed by another request; the callback can be sent again.");
        }
        catch (DbUpdateException)
        {
            // The same provider event id arrived twice at once: the unique key let the other one win.
            return new ProviderEventResult("DUPLICATE", envelope.Status);
        }

        return new ProviderEventResult(outcome, envelope.Status);
    }

    private async Task CompleteAsync(SignatureEnvelopeRow envelope, List<SignerRow> signers, Instant now, CancellationToken cancellationToken)
    {
        var stored = SignatureSupport.ReadDocuments(envelope);
        var signed = new List<StoredEnvelopeDocument>();
        foreach (var item in stored)
        {
            var documentId = new DocumentId(item.DocumentId);
            var document = await db.Documents.AsNoTracking().SingleAsync(d => d.DocumentId == documentId, cancellationToken).ConfigureAwait(false);
            var original = await db.Archives.AsNoTracking().SingleAsync(a => a.ArchiveId == document.ArchiveId, cancellationToken).ConfigureAwait(false);

            // The stub "signs" by storing a copy of the archived content next to it; a real provider returns the sealed file.
            var rendition = new ArchiveRow
            {
                ArchiveId = Guid.CreateVersion7(),
                LegalEntityId = original.LegalEntityId,
                ContentType = original.ContentType,
                Content = original.Content,
                ContentHash = original.ContentHash,
                Metadata = JsonSerializer.Serialize(new { envelopeId = envelope.EnvelopeId, provider = envelope.Provider, level = envelope.Level, stub = true }),
                CreatedAt = now,
                ParentArchiveId = original.ParentArchiveId ?? original.ArchiveId,
                RenditionKind = SignatureSupport.RenditionKind,
                RetentionClass = original.RetentionClass,
            };
            db.Archives.Add(rendition);
            signed.Add(item with { SignedArchiveId = rendition.ArchiveId });
        }

        envelope.Documents = SignatureSupport.WriteDocuments(signed);
        envelope.Status = "Completed";
        envelope.CompletedAt = now;
        events.Publish(new OutgoingEvent(
            EventDescriptor.From(SignatureCompletedV1.Descriptor), "SignatureEnvelope", envelope.EnvelopeId.ToString("D"),
            new SignatureCompletedV1
            {
                SubjectRef = new ObjectRef(Enum.Parse<ModuleCode>(envelope.SubjectModule), envelope.SubjectType, envelope.SubjectId),
                Documents = [.. signed.Select(s => new SignedDocument { DocumentId = new DocumentId(s.DocumentId), SignedArchiveId = s.SignedArchiveId!.Value.ToString("D") })],
                SignatoryRoles = [.. signers.Select(s => s.Role).Distinct()],
                Provider = envelope.Provider,
                Level = envelope.Level,
                CompletedAt = now,
            },
            BusinessKeys.Empty.With("envelopeId", envelope.EnvelopeId.ToString("D"))) { OccurredAt = now });
    }
}
