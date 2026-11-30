using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Modules.Channels.Services;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Channels.Commands;

/// <summary>Code handling shared by the co-view commands (REQ-CHN-307, BO-CHN-11).</summary>
internal static class CoViewSupport
{
    /// <summary>The code as the agent typed it: a 6-digit string (a JSON number is accepted too). Null when it is not a code.</summary>
    public static string? ParseCode(JsonElement? value)
    {
        var text = value switch
        {
            { ValueKind: JsonValueKind.String } v => v.GetString(),
            { ValueKind: JsonValueKind.Number } v => v.GetRawText(),
            _ => null,
        };
        text = text?.Trim();
        return text is { Length: 6 } && text.All(char.IsAsciiDigit) ? text : null;
    }

    public static string Hash(LegalEntityId legalEntity, string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(legalEntity.Value.ToString("N", CultureInfo.InvariantCulture) + ":" + code)));

    public static string NewCode() => RandomNumberGenerator.GetInt32(100_000, 1_000_000).ToString(CultureInfo.InvariantCulture);

    public static DomainError CodeLocked() => DomainError.Of(ModuleCode.CHN, "CODE-LOCKED", "Too many wrong consent codes; try again in a few minutes.");

    public static DomainError CodeExpired() => DomainError.Of(ModuleCode.CHN, "CODE-EXPIRED", "The consent code is not valid or has expired.");

    public static JsonElement Session(CoViewSessionRow row, object? screen = null) => JsonSerializer.SerializeToElement(new
    {
        sessionId = row.SessionId,
        partyId = row.PartyId.Value,
        state = row.State,
        readOnly = true,
        consentMethod = row.ConsentMethod,
        staffActor = row.StaffActor,
        startedAt = row.StartedAt?.ToString(),
        expiresAt = row.ExpiresAt?.ToString(),
        endedAt = row.EndedAt?.ToString(),
        screen,
    });

    public static CommandAuditFacts Facts(JsonElement? session) =>
        new()
        {
            BusinessKeys = session is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("sessionId", out var id) && s.TryGetProperty("partyId", out var party)
                ? BusinessKeys.Empty.With("coViewSessionId", id.ToString()).With("partyId", party.ToString())
                : BusinessKeys.Empty,
        };
}

// ---- chn.CoView.consent ----------------------------------------------------------------------------------------------------------

internal sealed record IssueCoViewConsent : ICommand<CoViewConsentResponse>;

/// <summary>
/// The customer's consent: a one-time 6-digit code, valid 10 minutes, that they read out to the agent. Only its hash is stored. A new code withdraws
/// the customer's earlier unused one.
/// </summary>
internal sealed class IssueCoViewConsentHandler(PortalScope scope, ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
    : ICommandHandler<IssueCoViewConsent, CoViewConsentResponse>
{
    public async Task<Result<CoViewConsentResponse>> HandleAsync(IssueCoViewConsent command, CancellationToken cancellationToken)
    {
        if (await scope.ResolveAsync(cancellationToken).ConfigureAwait(false) is not { } caller)
        {
            return PortalEngagementSupport.NotFound();
        }

        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var now = clock.Now;
        var open = await db.CoViewSessions.Where(s => s.LegalEntityId == entity && s.PartyId == caller.PartyId && s.State == CoViewStates.Offered)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var earlier in open)
        {
            earlier.State = CoViewStates.Withdrawn;
        }

        string code;
        string hash;
        do
        {
            code = CoViewSupport.NewCode();
            hash = CoViewSupport.Hash(entity, code);
        }
        while (await db.CoViewSessions.AsNoTracking().AnyAsync(s => s.LegalEntityId == entity && s.CodeHash == hash && s.State == CoViewStates.Offered, cancellationToken).ConfigureAwait(false));

        var row = new CoViewSessionRow
        {
            SessionId = Guid.CreateVersion7(), LegalEntityId = entity, PartyId = caller.PartyId, CodeHash = hash, State = CoViewStates.Offered,
            OfferedAt = now, OfferExpiresAt = now.Plus(CoViewRules.ConsentLifetime),
        };
        db.CoViewSessions.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CoViewConsentResponse { ConsentCode = code, ExpiresAt = row.OfferExpiresAt.ToString() };
    }
}

internal sealed class IssueCoViewConsentAuditor : ICommandAuditor<IssueCoViewConsent, CoViewConsentResponse>
{
    // The code itself is never audited.
    public CommandAuditFacts Describe(IssueCoViewConsent command, Result<CoViewConsentResponse>? result) => new();
}

// ---- chn.CoView.start / end -----------------------------------------------------------------------------------------------------

internal sealed record StartCoView(CoViewStartRequest Request) : ICommand<CoViewStartResponse>;

internal sealed class StartCoViewValidator : AbstractValidator<StartCoView>
{
    public StartCoViewValidator()
    {
        RuleFor(c => c.Request.ConsentCode).Must(c => CoViewSupport.ParseCode(c) is not null).WithMessage("The consent code has 6 digits.");
    }
}

/// <summary>
/// <c>chn.CoView.start</c>: a staff member enters the code the customer read out. A valid, unused, unexpired code opens a read-only session of 30
/// minutes and returns the customer's portal state. Nothing in a session can act in the customer's name (no write endpoint takes a session).
/// </summary>
internal sealed class StartCoViewHandler(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IOptions<ChannelsOptions> options, CoViewAttemptRecorder attempts)
    : ICommandHandler<StartCoView, CoViewStartResponse>
{
    public async Task<Result<CoViewStartResponse>> HandleAsync(StartCoView command, CancellationToken cancellationToken)
    {
        if (!PortalScope.IsStaff(context) || context.Actor.Kind != ActorKind.User)
        {
            return PortalEngagementSupport.NotPermitted();
        }

        var code = CoViewSupport.ParseCode(command.Request.ConsentCode);
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var now = clock.Now;
        var hash = CoViewSupport.Hash(entity, code!);

        // A 6-digit code with a 10-minute life is only as strong as the limit on wrong guesses: one agent gets a few wrong codes per code lifetime, and
        // the legal entity as a whole gets more (guessing spread over many agents). Past either, even a correct code is refused until the window moves on.
        var actor = context.Actor.ToString();
        var since = now.Minus(CoViewRules.ConsentLifetime);
        var agentFailures = await db.CoViewAttempts.AsNoTracking().CountAsync(a => a.LegalEntityId == entity && a.Actor == actor && a.AttemptedAt > since, cancellationToken).ConfigureAwait(false);
        var entityFailures = agentFailures >= options.Value.CoViewMaxFailedPerAgent
            ? agentFailures
            : await db.CoViewAttempts.AsNoTracking().CountAsync(a => a.LegalEntityId == entity && a.AttemptedAt > since, cancellationToken).ConfigureAwait(false);
        if (agentFailures >= options.Value.CoViewMaxFailedPerAgent || entityFailures >= options.Value.CoViewMaxFailedPerEntity)
        {
            return CoViewSupport.CodeLocked();
        }

        var row = await db.CoViewSessions.SingleOrDefaultAsync(s => s.LegalEntityId == entity && s.CodeHash == hash && s.State == CoViewStates.Offered, cancellationToken).ConfigureAwait(false);
        if (row is null || now > row.OfferExpiresAt)
        {
            // TODO(hardening): purge old attempt rows (no DELETE grant: a retention job must archive them); lock the customer's offer after a near-miss pattern.
            // The command fails, which rolls this transaction back; the recorder writes the attempt afterwards in a transaction of its own.
            attempts.Record(new CoViewAttemptRow { AttemptId = Guid.CreateVersion7(), LegalEntityId = entity, Actor = actor, AttemptedAt = now });
            return CoViewSupport.CodeExpired();
        }

        row.State = CoViewStates.Active;
        row.StaffActor = actor;
        row.StartedAt = now;
        row.ExpiresAt = now.Plus(CoViewRules.SessionLifetime);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // TODO(hardening): the screen is a summary of the customer's portal; render the real portal pages (PortalReader) for the consenting party.
        var screen = new
        {
            unreadNotifications = await db.Notifications.AsNoTracking().CountAsync(n => n.LegalEntityId == entity && n.PartyId == row.PartyId && n.ReadAt == null, cancellationToken).ConfigureAwait(false),
            messageThreads = await db.Messages.AsNoTracking().Where(m => m.LegalEntityId == entity && m.PartyId == row.PartyId).Select(m => m.ThreadId).Distinct().CountAsync(cancellationToken).ConfigureAwait(false),
            claimReports = await db.ClaimReports.AsNoTracking().CountAsync(r => r.LegalEntityId == entity && r.PartyId == row.PartyId, cancellationToken).ConfigureAwait(false),
            pendingChanges = await db.PortalChanges.AsNoTracking().CountAsync(c => c.LegalEntityId == entity && c.PartyId == row.PartyId && c.Status == PortalChangeStatuses.Previewed, cancellationToken).ConfigureAwait(false),
        };
        return new CoViewStartResponse { ReadOnlySession = CoViewSupport.Session(row, screen) };
    }
}

internal sealed class StartCoViewAuditor : ICommandAuditor<StartCoView, CoViewStartResponse>
{
    public CommandAuditFacts Describe(StartCoView command, Result<CoViewStartResponse>? result) =>
        CoViewSupport.Facts(result is { IsSuccess: true } r ? r.Value.ReadOnlySession : null);
}

internal sealed record EndCoView(CoViewEndRequest Request) : ICommand<CoViewEndResponse>;

internal sealed class EndCoViewValidator : AbstractValidator<EndCoView>
{
    public EndCoViewValidator()
    {
        RuleFor(c => c.Request.ConsentCode).Must(c => CoViewSupport.ParseCode(c) is not null).WithMessage("The consent code has 6 digits.");
    }
}

/// <summary><c>chn.CoView.end</c>: the agent who started a session ends it with the same code. A session that has already run out is ended as it is.</summary>
internal sealed class EndCoViewHandler(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
    : ICommandHandler<EndCoView, CoViewEndResponse>
{
    public async Task<Result<CoViewEndResponse>> HandleAsync(EndCoView command, CancellationToken cancellationToken)
    {
        if (!PortalScope.IsStaff(context) || context.Actor.Kind != ActorKind.User)
        {
            return PortalEngagementSupport.NotPermitted();
        }

        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var hash = CoViewSupport.Hash(entity, CoViewSupport.ParseCode(command.Request.ConsentCode)!);
        var actor = context.Actor.ToString();
        var row = await db.CoViewSessions.SingleOrDefaultAsync(
            s => s.LegalEntityId == entity && s.CodeHash == hash && s.State == CoViewStates.Active && s.StaffActor == actor, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return CoViewSupport.CodeExpired();
        }

        row.State = CoViewStates.Ended;
        row.EndedAt = clock.Now;
        row.EndedBy = actor;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CoViewEndResponse { ReadOnlySession = CoViewSupport.Session(row) };
    }
}

internal sealed class EndCoViewAuditor : ICommandAuditor<EndCoView, CoViewEndResponse>
{
    public CommandAuditFacts Describe(EndCoView command, Result<CoViewEndResponse>? result) =>
        CoViewSupport.Facts(result is { IsSuccess: true } r ? r.Value.ReadOnlySession : null);
}
