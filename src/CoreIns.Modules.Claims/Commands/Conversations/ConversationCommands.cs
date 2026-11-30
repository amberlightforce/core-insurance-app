using System.Text.Json;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Claims.Domain;
using CoreIns.Modules.Claims.Persistence;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Paging;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CoreIns.Modules.Claims.Commands.Conversations;

/// <summary>Errors, views and the shared send rules of claim conversations (BO-CLM-12).</summary>
internal sealed partial class ConversationSupport(
    ClaimsDbContext db, RequestContext context, IClock clock, ClaimProtection protection, IServiceProvider services, ILogger<ConversationSupport> logger)
{
    /// <summary>The only claim template today (its type is seeded by DOC); the contract enum lists the same set.</summary>
    public const string DefaultTemplate = "DT-CLM-MESSAGE";

    /// <summary>The PTY consent purpose a withdrawal or objection of claim messages is recorded under.</summary>
    public const string ConsentPurpose = "CLAIM_SERVICE";

    public const int MaxTextLength = 4000;

    public static DomainError ContactProhibited() =>
        DomainError.Of(ModuleCode.CLM, "CONTACT-PROHIBITED", "The claim file or the recipient is under a data-subject restriction; nothing was sent.");

    public static DomainError NoConsent() =>
        DomainError.Of(ModuleCode.CLM, "NO-CONSENT", "The recipient withdrew or objected to messages on this channel; nothing was sent.");

    public static DomainError Recipient(string message) => DomainError.Of(ModuleCode.CLM, "CONVERSATION-RECIPIENT", message);

    public static string ChannelCode(ConversationSendRequest.ChannelValue channel) => channel switch
    {
        ConversationSendRequest.ChannelValue.Email => "EMAIL",
        ConversationSendRequest.ChannelValue.Sms => "SMS",
        ConversationSendRequest.ChannelValue.Letter => "LETTER",
        _ => throw new ArgumentOutOfRangeException(nameof(channel)),
    };

    public static string ChannelCode(ConversationScheduleRequest.ChannelValue channel) => ChannelCode((ConversationSendRequest.ChannelValue)(int)channel);

    public static string LanguageCode(ConversationSendRequest.LanguageValue language) => language == ConversationSendRequest.LanguageValue.En ? "en" : "el";

    public static string LanguageCode(ConversationScheduleRequest.LanguageValue language) => language == ConversationScheduleRequest.LanguageValue.En ? "en" : "el";

    /// <summary>The DOC medium of a channel: a letter goes by registered post.</summary>
    public static string MediumOf(string channel) => channel switch
    {
        "EMAIL" => "EMAIL",
        "SMS" => "SMS",
        _ => "REGISTERED_POST",
    };

    /// <summary>True when the file of the claim's insured, or the recipient's, is under a data-subject restriction.</summary>
    public async Task<bool> IsRestrictedAsync(PartyId insured, PartyId recipient, CancellationToken cancellationToken) =>
        await db.Set<DsarRestrictionRow>().AnyAsync(
            d => d.RecordClass == DsarRetentionPolicy.ClaimFile && (d.SubjectPartyId == insured || d.SubjectPartyId == recipient), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The consent gate of a claim message, fail closed (D-USR-19): a withdrawal or objection of claim messages on the channel is
    /// CLM-ERR-NO-CONSENT; a consent service that is absent or refuses the lookup is CLM-ERR-DEPENDENCY-UNAVAILABLE (503), never a send. No consent
    /// record at all still allows the message (a claim message is servicing, not marketing). Null means allowed.
    /// </summary>
    public async Task<DomainError?> ConsentCheckAsync(PartyId recipient, string channel, CancellationToken cancellationToken)
    {
        if (services.GetService<IPartyConsentService>() is not { } consents)
        {
            return ConsentUnavailable();
        }

        try
        {
            var page = await consents.QueryAsync(recipient, purpose: ConsentPurpose, channel: channel, cancellationToken: cancellationToken).ConfigureAwait(false);
            return page.Items.Any(i => i.State is Party.Contracts.Api.ConsentQueryItem.StateValue.Withdrawn or Party.Contracts.Api.ConsentQueryItem.StateValue.Objected)
                ? NoConsent()
                : null;
        }
        catch (DomainException ex) when (ex.Error.Code.Module == ModuleCode.PTY)
        {
            LogConsentUnavailable(logger, ex.Error.Code.ToString());
            return ConsentUnavailable();
        }
    }

    public static DomainError ConsentUnavailable() =>
        DomainError.Of(ModuleCode.CLM, "DEPENDENCY-UNAVAILABLE", "The consent service is not available, so the message was not sent. Try again shortly.");

    /// <summary>True for the refusal that means "try again later" (nothing was decided about the recipient).</summary>
    public static bool IsUnavailable(DomainError error) => error.Code == ErrorCode.For(ModuleCode.CLM, "DEPENDENCY-UNAVAILABLE");

    /// <summary>The recipient must be the claim's insured or one of its claimants.</summary>
    public async Task<bool> IsPartyOfClaimAsync(ClaimRow claim, PartyId recipient, CancellationToken cancellationToken) =>
        claim.InsuredPartyId == recipient
        || await db.Claimants.AnyAsync(c => c.ClaimId == claim.ClaimId && c.PartyId == recipient, cancellationToken).ConfigureAwait(false);

    /// <summary>Everything a message needs before it is stored or sent; null means allowed.</summary>
    public async Task<DomainError?> CheckAsync(ClaimRow claim, PartyId recipient, string channel, CancellationToken cancellationToken)
    {
        if (claim.Status == ClaimStates.Draft)
        {
            return ClaimSupport.NotFound("claim");
        }

        if (!await IsPartyOfClaimAsync(claim, recipient, cancellationToken).ConfigureAwait(false))
        {
            return Recipient("The recipient is not a party of the claim.");
        }

        if (await IsRestrictedAsync(claim.InsuredPartyId, recipient, cancellationToken).ConfigureAwait(false))
        {
            return ContactProhibited();
        }

        return await ConsentCheckAsync(recipient, channel, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The row for a new message; the text is encrypted under the legal entity's key, bound to the message id.</summary>
    public async Task<ConversationRow> NewRowAsync(
        ClaimRow claim, PartyId recipient, string channel, string? template, string language, string text, Instant? scheduledFor, CancellationToken cancellationToken)
    {
        var now = clock.Now;
        var messageId = Guid.CreateVersion7();
        return new ConversationRow
        {
            MessageId = messageId,
            LegalEntityId = claim.LegalEntityId,
            Jurisdiction = claim.Jurisdiction,
            CreatedAt = now,
            CreatedBy = context.Actor.ToString(),
            ClaimId = claim.ClaimId,
            RecipientPartyId = recipient,
            Channel = channel,
            TemplateCode = template ?? DefaultTemplate,
            Language = language,
            Status = scheduledFor is null ? ConversationRow.Sent : ConversationRow.Scheduled,
            TextEncrypted = await protection.EncryptAsync(claim.LegalEntityId, ClaimProtection.ConversationTextField, messageId, text, cancellationToken).ConfigureAwait(false),
            ScheduledFor = scheduledFor,
            UpdatedAt = now,
        };
    }

    /// <summary>
    /// Hands the message to the DOC template engine (idempotent on template and message id: a repeat sends nothing again). Fills document id and
    /// sent-at on success; on a render failure returns the reason and leaves the row as it is.
    /// </summary>
    public async Task<string?> DeliverAsync(ConversationRow row, ClaimRow claim, CancellationToken cancellationToken)
    {
        if (services.GetService<IDocumentRequestService>() is not { } documents)
        {
            return "Document rendering is not available.";
        }

        var text = await protection.DecryptAsync(row.LegalEntityId, ClaimProtection.ConversationTextField, row.MessageId, row.TextEncrypted, cancellationToken).ConfigureAwait(false);
        try
        {
            var outcome = await documents.RequestAsync(
                new DocumentRequestSpec(
                    row.TemplateCode,
                    row.MessageId.ToString("D"),
                    new ObjectRef(ModuleCode.CLM, "Conversation", row.MessageId.ToString("D")),
                    row.RecipientPartyId,
                    row.Language,
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["claimNumber"] = claim.ClaimNumber.Value, ["content"] = text },
                    MediumOf(row.Channel)),
                cancellationToken).ConfigureAwait(false);
            if (string.Equals(outcome.Status, "Failed", StringComparison.OrdinalIgnoreCase))
            {
                return "The message could not be rendered.";
            }

            row.DocumentId = outcome.DocumentId.Value;
            row.Status = ConversationRow.Sent;
            row.SentAt = clock.Now;
            row.UpdatedAt = row.SentAt.Value;
            return null;
        }
        catch (DomainException ex) when (ex.Error.Code.Module == ModuleCode.DOC)
        {
            return ex.Error.Detail ?? ex.Error.Code.ToString();
        }
    }

    public async Task<ConversationMessageView> ViewAsync(ConversationRow row, bool hideText, CancellationToken cancellationToken)
    {
        string? text = null;
        if (!hideText)
        {
            text = await protection.DecryptAsync(row.LegalEntityId, ClaimProtection.ConversationTextField, row.MessageId, row.TextEncrypted, cancellationToken).ConfigureAwait(false);
        }

        return new ConversationMessageView
        {
            MessageId = row.MessageId,
            ClaimId = row.ClaimId,
            RecipientPartyId = row.RecipientPartyId,
            Channel = Enum.Parse<ConversationMessageView.ChannelValue>(row.Channel, ignoreCase: true),
            TemplateCode = row.TemplateCode,
            Language = row.Language == "en" ? ConversationMessageView.LanguageValue.En : ConversationMessageView.LanguageValue.El,
            Status = Enum.Parse<ConversationMessageView.StatusValue>(row.Status, ignoreCase: true),
            Text = text,
            ScheduledFor = row.ScheduledFor,
            SentAt = row.SentAt,
            DocumentId = row.DocumentId is { } id ? new DocumentId(id) : null,
            FailureReason = row.FailureReason,
            CreatedAt = row.CreatedAt,
            CreatedBy = row.CreatedBy,
        };
    }

    public static CommandAuditFacts Facts(ConversationMessageView view) =>
        new()
        {
            ObjectRef = new ObjectRef(ModuleCode.CLM, "Conversation", view.MessageId.ToString("D")),
            BusinessKeys = BusinessKeys.Empty.With("claimId", view.ClaimId.Value.ToString()).With("messageId", view.MessageId.ToString("D")),
            Changes = AuditDiff.Compute(null, new { channel = view.Channel.ToString(), status = view.Status.ToString(), recipientPartyId = view.RecipientPartyId }),
        };

    [LoggerMessage(Level = LogLevel.Warning, Message = "The consent service refused the lookup ({Code}); the claim message is refused (fail closed).")]
    private static partial void LogConsentUnavailable(ILogger logger, string code);
}

/// <summary><c>clm.Conversation.send</c>.</summary>
internal sealed record SendConversation(ConversationSendRequest Request) : ICommand<ConversationSendResponse>;

internal sealed class SendConversationValidator : AbstractValidator<SendConversation>
{
    public SendConversationValidator()
    {
        RuleFor(c => c.Request.Channel).IsInEnum();
        RuleFor(c => c.Request.Language).IsInEnum();
        RuleFor(c => c.Request.RecipientPartyId.Value).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.Text).NotEmpty().MaximumLength(ConversationSupport.MaxTextLength);
    }
}

/// <summary>
/// Sends a message now (REQ-CLM-181..184): the recipient must be a party of the claim, the claim file and the recipient must not be under a
/// data-subject restriction (CLM-ERR-CONTACT-PROHIBITED) and the recipient must not have withdrawn the channel (CLM-ERR-NO-CONSENT). The text is
/// stored encrypted and rendered through the DOC template engine; no event carries it.
/// TODO(hardening): per-template placeholders beyond the free text, attachments, and delivery-proof callbacks into the message status.
/// </summary>
internal sealed class SendConversationHandler(ClaimsDbContext db, RequestContext context, ClaimProtection protection, ConversationSupport support)
    : ICommandHandler<SendConversation, ConversationSendResponse>
{
    public async Task<Result<ConversationSendResponse>> HandleAsync(SendConversation command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var claim = await ClaimSupport.LoadAsync(db, protection.Current(context), request.ClaimId, cancellationToken).ConfigureAwait(false);
        if (claim is null)
        {
            return ClaimSupport.NotFound("claim");
        }

        var channel = ConversationSupport.ChannelCode(request.Channel);
        if (await support.CheckAsync(claim, request.RecipientPartyId, channel, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var row = await support.NewRowAsync(claim, request.RecipientPartyId, channel, request.TemplateCode is null ? null : ConversationSupport.DefaultTemplate, ConversationSupport.LanguageCode(request.Language), request.Text, null, cancellationToken).ConfigureAwait(false);
        if (await support.DeliverAsync(row, claim, cancellationToken).ConfigureAwait(false) is { } failure)
        {
            return DomainError.Of(ModuleCode.CLM, "DEPENDENCY-UNAVAILABLE", failure);
        }

        db.Conversations.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ConversationSendResponse { Message = await support.ViewAsync(row, hideText: false, cancellationToken).ConfigureAwait(false) };
    }
}

internal sealed class SendConversationAuditor : ICommandAuditor<SendConversation, ConversationSendResponse>
{
    public CommandAuditFacts Describe(SendConversation command, Result<ConversationSendResponse>? result) =>
        result is { IsSuccess: true } ok
            ? ConversationSupport.Facts(ok.Value.Message)
            : new CommandAuditFacts
            {
                ObjectRef = ObjectRef.For(ModuleCode.CLM, "Claim", command.Request.ClaimId),
                BusinessKeys = BusinessKeys.Empty.With("claimId", command.Request.ClaimId.Value.ToString()),
            };
}

/// <summary><c>clm.Conversation.schedule</c>.</summary>
internal sealed record ScheduleConversation(ConversationScheduleRequest Request) : ICommand<ConversationScheduleResponse>;

internal sealed class ScheduleConversationValidator : AbstractValidator<ScheduleConversation>
{
    public ScheduleConversationValidator()
    {
        RuleFor(c => c.Request.Channel).IsInEnum();
        RuleFor(c => c.Request.Language).IsInEnum();
        RuleFor(c => c.Request.RecipientPartyId.Value).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.Text).NotEmpty().MaximumLength(ConversationSupport.MaxTextLength);
    }
}

/// <summary>
/// Schedules a message for a later time (REQ-CLM-181..184). The same checks as a send run now and again when the message is due (the restriction or
/// the consent may change meanwhile; a message that is no longer allowed is cancelled, not sent). The sweeper sends each due message once.
/// </summary>
internal sealed class ScheduleConversationHandler(ClaimsDbContext db, RequestContext context, IClock clock, ClaimProtection protection, ConversationSupport support)
    : ICommandHandler<ScheduleConversation, ConversationScheduleResponse>
{
    public async Task<Result<ConversationScheduleResponse>> HandleAsync(ScheduleConversation command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (request.SendAt <= clock.Now)
        {
            return ConversationSupport.Recipient("The send time must be in the future.");
        }

        var claim = await ClaimSupport.LoadAsync(db, protection.Current(context), request.ClaimId, cancellationToken).ConfigureAwait(false);
        if (claim is null)
        {
            return ClaimSupport.NotFound("claim");
        }

        var channel = ConversationSupport.ChannelCode(request.Channel);
        if (await support.CheckAsync(claim, request.RecipientPartyId, channel, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var row = await support.NewRowAsync(claim, request.RecipientPartyId, channel, request.TemplateCode is null ? null : ConversationSupport.DefaultTemplate, ConversationSupport.LanguageCode(request.Language), request.Text, request.SendAt, cancellationToken).ConfigureAwait(false);
        db.Conversations.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ConversationScheduleResponse { Message = await support.ViewAsync(row, hideText: false, cancellationToken).ConfigureAwait(false) };
    }
}

internal sealed class ScheduleConversationAuditor : ICommandAuditor<ScheduleConversation, ConversationScheduleResponse>
{
    public CommandAuditFacts Describe(ScheduleConversation command, Result<ConversationScheduleResponse>? result) =>
        result is { IsSuccess: true } ok
            ? ConversationSupport.Facts(ok.Value.Message)
            : new CommandAuditFacts
            {
                ObjectRef = ObjectRef.For(ModuleCode.CLM, "Claim", command.Request.ClaimId),
                BusinessKeys = BusinessKeys.Empty.With("claimId", command.Request.ClaimId.Value.ToString()),
            };
}

/// <summary>Internal command of the sweeper: sends one due scheduled message. Returns the final status, or <see cref="Skipped"/>.</summary>
internal sealed record DeliverScheduledConversation(Guid MessageId) : ICommand<string>;

/// <summary>
/// Sends a due SCHEDULED message exactly once: the row is loaded and updated under the claim lock, the state moves SCHEDULED to SENT, CANCELLED or
/// FAILED in the same transaction as the DOC request, and DOC itself de-duplicates on the message id. A message that is no longer due or no longer
/// SCHEDULED is skipped. TODO(hardening): retry a FAILED message a bounded number of times before giving up.
/// </summary>
internal sealed class DeliverScheduledConversationHandler(ClaimsDbContext db, RequestContext context, IClock clock, ClaimProtection protection, ConversationSupport support)
    : ICommandHandler<DeliverScheduledConversation, string>
{
    public const string Skipped = "SKIPPED";

    public async Task<Result<string>> HandleAsync(DeliverScheduledConversation command, CancellationToken cancellationToken)
    {
        var legalEntity = protection.Current(context);
        var peek = await db.Conversations.AsNoTracking().Where(c => c.MessageId == command.MessageId && c.LegalEntityId == legalEntity)
            .Select(c => c.ClaimId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (peek == default)
        {
            return Skipped;
        }

        var claim = await ClaimSupport.LoadAsync(db, legalEntity, peek, cancellationToken).ConfigureAwait(false);
        var row = await db.Conversations.SingleOrDefaultAsync(c => c.MessageId == command.MessageId && c.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
        if (claim is null || row is not { Status: ConversationRow.Scheduled } || row.ScheduledFor is not { } due || due > clock.Now)
        {
            return Skipped;
        }

        var refused = await support.CheckAsync(claim, row.RecipientPartyId, row.Channel, cancellationToken).ConfigureAwait(false);
        if (refused is not null && ConversationSupport.IsUnavailable(refused))
        {
            return Skipped; // PTY is down: the message stays SCHEDULED and the next sweep retries it.
        }

        if (refused is not null)
        {
            row.Status = ConversationRow.Cancelled;
            row.FailureReason = refused.Code.ToString();
        }
        else if (await support.DeliverAsync(row, claim, cancellationToken).ConfigureAwait(false) is { } failure)
        {
            row.Status = ConversationRow.Failed;
            row.FailureReason = failure.Length > 200 ? failure[..200] : failure;
        }

        row.UpdatedAt = clock.Now;
        row.RecordVersion++;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return row.Status;
    }
}

/// <summary>Reads the conversation of a claim, newest first, keyset-paged on the message id (UUIDv7: creation order).</summary>
internal sealed class ConversationReader(ClaimsDbContext db, ConversationSupport support)
{
    public async Task<Result<ConversationListPage>> ListAsync(LegalEntityId legalEntity, ClaimId claimId, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (!KeysetPaging.TryTake(limit, KeysetPaging.DefaultPageSize, out var take))
        {
            return DomainError.Of(ModuleCode.CLM, "VALIDATION", $"The limit must be between 1 and {KeysetPaging.MaxPageSize}.");
        }

        if (!KeysetPaging.TryDecode(cursor, 1, out var parts) || (parts is not null && !Guid.TryParse(parts[0], out _)))
        {
            return DomainError.Of(ModuleCode.CLM, "VALIDATION", "The cursor is malformed.");
        }

        var insured = await db.Claims.AsNoTracking().Where(c => c.LegalEntityId == legalEntity && c.ClaimId == claimId && c.Status != ClaimStates.Draft)
            .Select(c => (PartyId?)c.InsuredPartyId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (insured is null)
        {
            return ClaimSupport.NotFound("claim");
        }

        var query = db.Conversations.AsNoTracking().Where(m => m.LegalEntityId == legalEntity && m.ClaimId == claimId);
        if (parts is not null)
        {
            var before = Guid.Parse(parts[0]);
            query = query.Where(m => m.MessageId.CompareTo(before) < 0);
        }

        var rows = await query.OrderByDescending(m => m.MessageId).Take(take + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var (page, next) = KeysetPaging.Slice(rows, take, m => KeysetPaging.Encode(KeysetPaging.Part(m.MessageId)));
        var restricted = await db.Set<DsarRestrictionRow>().AnyAsync(d => d.RecordClass == DsarRetentionPolicy.ClaimFile && d.SubjectPartyId == insured, cancellationToken).ConfigureAwait(false);
        var items = new List<ConversationMessageView>(page.Count);
        foreach (var row in page)
        {
            items.Add(await support.ViewAsync(row, restricted, cancellationToken).ConfigureAwait(false));
        }

        return new ConversationListPage { Items = items, NextCursor = next, Limit = take };
    }
}
