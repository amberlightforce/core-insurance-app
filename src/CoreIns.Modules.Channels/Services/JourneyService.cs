using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Channels.Services;

/// <summary>
/// The bot-protection hook of anonymous journeys (REQ-CHN-084, BO-CHN-06). A real verifier (CAPTCHA or proof-of-work provider) replaces the default.
/// </summary>
public interface IBotProtection
{
    /// <summary>True when the token proves the caller is not a bot.</summary>
    Task<bool> VerifyAsync(string? token, CancellationToken cancellationToken);
}

/// <summary>
/// Default hook: nothing is enforced while <see cref="ChannelsOptions.BotProtectionRequired"/> is false; once it is true and no real verifier is
/// registered every anonymous start is refused (fail closed).
/// </summary>
internal sealed class DefaultBotProtection(IOptions<ChannelsOptions> options) : IBotProtection
{
    // TODO(hardening): plug a CAPTCHA / proof-of-work verifier; the token format is the provider's.
    public Task<bool> VerifyAsync(string? token, CancellationToken cancellationToken) => Task.FromResult(!options.Value.BotProtectionRequired);
}

/// <summary>
/// Plumbing of the quote-and-buy journeys (BO-CHN-06): who may use them, the channel session, finding a journey that belongs to the caller, the
/// retention rule and the API view. A journey belongs to the sign-in identity that started it; nobody else sees it (404).
/// </summary>
internal sealed class JourneyService(
    ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, PortalScope scope, IBotProtection bots, IOptions<ChannelsOptions> options)
{
    public const string AnonymousRole = "Anonymous.Prospect";
    private const int MaxContextBytes = 64 * 1024;

    public ChannelsOptions Options => options.Value;

    public LegalEntityId Entity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    public string Subject => context.Actor.ToString();

    public Instant Now => clock.Now;

    /// <summary>A signed-in customer or an anonymous prospect token. Staff and anything else cannot use the customer journeys.</summary>
    public bool MayUse =>
        !PortalScope.IsStaff(context) && context.Actor.Kind == ActorKind.User && context.LegalEntity is not null
        && (context.Roles.Contains("Customer.Portal") || context.Roles.Contains(AnonymousRole));

    /// <summary>The linked customer, or null for an anonymous prospect (or a customer identity that has no live link).</summary>
    public Task<PortalCaller?> CallerAsync(CancellationToken cancellationToken) => scope.ResolveAsync(cancellationToken);

    /// <summary>Anonymous callers must pass the bot hook; linked customers are already identified.</summary>
    public async Task<DomainError?> CheckBotAsync(PortalCaller? caller, string? token, CancellationToken cancellationToken) =>
        caller is null && !await bots.VerifyAsync(token, cancellationToken).ConfigureAwait(false)
            ? DomainError.Of(ModuleCode.CHN, "BOT-CHECK-FAILED", "The bot check was not passed.")
            : null;

    public static DomainError SignInRequired() => DomainError.Of(ModuleCode.CHN, "SIGN-IN-REQUIRED", "Sign in to get a price.");

    public static DomainError JourneyExpired() => DomainError.Of(ModuleCode.CHN, "JOURNEY-EXPIRED", "The journey can no longer be resumed; start a new one.");

    public static DomainError WrongState(string message) => DomainError.Of(ModuleCode.CHN, "WRONG-STATE", message);

    public static DomainError QuoteStale() => DomainError.Of(ModuleCode.CHN, "QUOTE-STALE", "The quote has lapsed; get a new price.");

    public static DomainError PriceChanged() => DomainError.Of(ModuleCode.CHN, "PRICE-CHANGED", "The price or version differs from the one that was shown.");

    public static DomainError NotFound() => DomainError.Of(ModuleCode.CHN, "NOT-FOUND", "Not found.");

    /// <summary>
    /// The caller's live session, renewed by this activity; an idle one is closed and a new one opened. The caller saves.
    /// </summary>
    public async Task<ChannelSessionRow> TouchSessionAsync(PortalCaller? caller, CancellationToken cancellationToken)
    {
        var now = clock.Now;
        var entity = Entity;
        var subject = Subject;
        var open = await db.ChannelSessions.Where(s => s.LegalEntityId == entity && s.Subject == subject && s.Status == SessionStatuses.Open)
            .OrderByDescending(s => s.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        ChannelSessionRow? live = null;
        foreach (var session in open)
        {
            if (live is null && session.ExpiresAt > now)
            {
                live = session;
            }
            else
            {
                session.Status = SessionStatuses.Expired;
            }
        }

        if (live is null)
        {
            live = new ChannelSessionRow
            {
                SessionId = Guid.CreateVersion7(), LegalEntityId = entity, Subject = subject, PartyId = caller?.PartyId.Value, Anonymous = caller is null,
                Channel = context.Channel ?? "WEB_DIRECT", CreatedAt = now,
            };
            db.ChannelSessions.Add(live);
        }

        live.LastActivityAt = now;
        live.ExpiresAt = now.Plus(TimeSpan.FromMinutes(Options.SessionIdleMinutes));
        return live;
    }

    /// <summary>The caller's journey, or null (unknown, or somebody else's).</summary>
    public Task<JourneyStateRow?> FindAsync(Guid journeyId, CancellationToken cancellationToken)
    {
        var entity = Entity;
        var subject = Subject;
        return db.Journeys.SingleOrDefaultAsync(j => j.LegalEntityId == entity && j.JourneyId == journeyId && j.Subject == subject, cancellationToken);
    }

    /// <summary>The caller's most recently touched resumable journey, optionally of one type.</summary>
    public async Task<JourneyStateRow?> FindLatestOpenAsync(string? journeyType, CancellationToken cancellationToken)
    {
        var entity = Entity;
        var subject = Subject;
        var now = clock.Now;
        var query = db.Journeys.Where(j => j.LegalEntityId == entity && j.Subject == subject && j.ResumeUntil >= now && (j.Status == JourneyStatuses.Draft || j.Status == JourneyStatuses.Quoted || j.Status == JourneyStatuses.PaymentPending));
        if (journeyType is not null)
        {
            query = query.Where(j => j.JourneyType == journeyType);
        }

        return await query.OrderByDescending(j => j.UpdatedAt).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Marks an open journey whose retention ran out as EXPIRED. True when it just expired (the caller saves).</summary>
    public bool ApplyRetention(JourneyStateRow row)
    {
        if (!JourneyStatuses.IsOpen(row.Status) || clock.Now <= row.ResumeUntil)
        {
            return false;
        }

        row.Status = JourneyStatuses.Expired;
        row.UpdatedAt = clock.Now;
        return true;
    }

    public JourneyStateRow NewJourney(ChannelSessionRow session, PortalCaller? caller, string journeyType, string context)
    {
        var now = clock.Now;
        return new JourneyStateRow
        {
            JourneyId = Guid.CreateVersion7(), LegalEntityId = Entity, SessionId = session.SessionId, Subject = Subject, PartyId = caller?.PartyId.Value, JourneyType = journeyType,
            Status = JourneyStatuses.Draft, Context = context, CreatedAt = now, UpdatedAt = now, ResumeUntil = now.Plus(TimeSpan.FromDays(Options.JourneyRetentionDays)),
        };
    }

    /// <summary>Extends the retention of a journey the customer just worked on.</summary>
    public void Touch(JourneyStateRow row)
    {
        row.UpdatedAt = clock.Now;
        row.ResumeUntil = clock.Now.Plus(TimeSpan.FromDays(Options.JourneyRetentionDays));
    }

    /// <summary>Forgets the quote: the answers changed, so the price shown no longer describes them.</summary>
    public static void ClearQuote(JourneyStateRow row)
    {
        row.JobId = null;
        row.JobNumber = null;
        row.VersionNo = null;
        row.QuotedPremium = null;
        row.QuotedTaxes = null;
        row.QuotedTotal = null;
        row.Currency = null;
        row.QuoteValidUntil = null;
        row.Bindable = false;
        row.UwReferred = false;
        row.PaymentLink = null;
        row.PaymentReference = null;
        row.Status = JourneyStatuses.Draft;
    }

    /// <summary>The answers object as stored text, or null when the JSON is not an object or is too large.</summary>
    public static string? NormaliseContext(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Object } v)
        {
            return value is null or { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } ? "{}" : null;
        }

        var text = v.GetRawText();
        return Encoding.UTF8.GetByteCount(text) <= MaxContextBytes ? text : null;
    }

    /// <summary>Shallow merge of new answers over the stored ones (a null value removes the answer).</summary>
    public static string MergeContext(string stored, string incoming)
    {
        var merged = JsonNode.Parse(stored) as JsonObject ?? [];
        if (JsonNode.Parse(incoming) is JsonObject patch)
        {
            foreach (var (key, value) in patch.ToList())
            {
                patch.Remove(key);
                if (value is null)
                {
                    merged.Remove(key);
                }
                else
                {
                    merged[key] = value;
                }
            }
        }

        return merged.ToJsonString();
    }

    /// <summary>A deterministic key per journey and step: whatever request repeats the step repeats the same owner call, which POL and BIL replay.</summary>
    public static CommandOptions Step(Guid journeyId, string step) =>
        new(IdempotencyKey.From(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("chn-journey:" + journeyId.ToString("N") + ":" + step))[..16])));

    public JourneyView View(JourneyStateRow row, ChannelSessionRow session) => new()
    {
        JourneyId = row.JourneyId, SessionId = session.SessionId,
        JourneyType = row.JourneyType == JourneyTypes.Home ? JourneyView.JourneyTypeValue.Home : JourneyView.JourneyTypeValue.Motor,
        Status = row.Status switch
        {
            JourneyStatuses.Quoted => JourneyView.StatusValue.Quoted,
            JourneyStatuses.PaymentPending => JourneyView.StatusValue.PaymentPending,
            JourneyStatuses.Referred => JourneyView.StatusValue.Referred,
            JourneyStatuses.Purchased => JourneyView.StatusValue.Purchased,
            JourneyStatuses.Abandoned => JourneyView.StatusValue.Abandoned,
            JourneyStatuses.Expired => JourneyView.StatusValue.Expired,
            _ => JourneyView.StatusValue.Draft,
        },
        Context = JsonDocument.Parse(row.Context).RootElement.Clone(),
        JobId = row.JobId is { } job ? new JobId(job) : null,
        VersionNo = row.VersionNo,
        QuotedTotal = row.QuotedTotal is { } total && row.Currency is { } currency ? Money.Of(total, currency) : null,
        ValidUntil = row.QuoteValidUntil,
        QuoteStale = JourneyStatuses.IsOpen(row.Status) && row.JobId is not null && row.QuoteValidUntil is { } until && clock.Now > until,
        ResumeUntil = row.ResumeUntil, SessionExpiresAt = session.ExpiresAt, PolicyNumber = row.PolicyNumber, PaymentLink = row.PaymentLink,
    };

    public async Task<ChannelSessionRow> SessionOfAsync(JourneyStateRow row, CancellationToken cancellationToken)
    {
        var entity = Entity;
        return await db.ChannelSessions.AsNoTracking().SingleAsync(s => s.LegalEntityId == entity && s.SessionId == row.SessionId, cancellationToken).ConfigureAwait(false);
    }
}
