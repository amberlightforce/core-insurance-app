using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Modules.Channels.Services;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PolicyApi = CoreIns.Modules.Policy.Contracts.Api;

namespace CoreIns.Modules.Channels.Commands;

internal static class JourneyAudit
{
    public static CommandAuditFacts Facts(Guid? journeyId) =>
        new() { BusinessKeys = journeyId is { } id ? BusinessKeys.Empty.With("journeyId", id.ToString("D")) : BusinessKeys.Empty };
}

// ---- chn.Journey.start ------------------------------------------------------------------------------------------------------------

internal sealed record StartJourney(JourneyStartRequest Request) : ICommand<JourneyStartResponse>;

internal sealed class StartJourneyValidator : AbstractValidator<StartJourney>
{
    public StartJourneyValidator()
    {
        RuleFor(c => c.Request.Context).Must(c => JourneyService.NormaliseContext(c) is not null).WithMessage("The context is a JSON object of at most 64 KB.");
    }
}

/// <summary>
/// Opens a journey for the caller (a linked customer or an anonymous prospect behind the bot hook) in their live channel session; the session is
/// opened when there is none. The journey keeps the answers until it expires (retention days) or is abandoned.
/// </summary>
internal sealed class StartJourneyHandler(JourneyService journeys, ChannelsDbContext db) : ICommandHandler<StartJourney, JourneyStartResponse>
{
    public async Task<Result<JourneyStartResponse>> HandleAsync(StartJourney command, CancellationToken cancellationToken)
    {
        if (!journeys.MayUse)
        {
            return JourneyService.NotFound();
        }

        var caller = await journeys.CallerAsync(cancellationToken).ConfigureAwait(false);
        if (await journeys.CheckBotAsync(caller, command.Request.BotToken, cancellationToken).ConfigureAwait(false) is { } botError)
        {
            return botError;
        }

        var session = await journeys.TouchSessionAsync(caller, cancellationToken).ConfigureAwait(false);
        var type = command.Request.JourneyType == JourneyStartRequest.JourneyTypeValue.Home ? JourneyTypes.Home : JourneyTypes.Motor;
        var row = journeys.NewJourney(session, caller, type, JourneyService.NormaliseContext(command.Request.Context)!);
        db.Journeys.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new JourneyStartResponse { Journey = journeys.View(row, session) };
    }
}

internal sealed class StartJourneyAuditor : ICommandAuditor<StartJourney, JourneyStartResponse>
{
    public CommandAuditFacts Describe(StartJourney command, Result<JourneyStartResponse>? result) => JourneyAudit.Facts(result is { IsSuccess: true } r ? r.Value.Journey.JourneyId : null);
}

// ---- chn.Journey.save -------------------------------------------------------------------------------------------------------------

internal sealed record SaveJourney(JourneySaveRequest Request) : ICommand<JourneySaveResponse>;

internal sealed class SaveJourneyValidator : AbstractValidator<SaveJourney>
{
    public SaveJourneyValidator()
    {
        RuleFor(c => c.Request.JourneyId).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.Context).Must(c => JourneyService.NormaliseContext(c) is not null).WithMessage("The context is a JSON object of at most 64 KB.");
    }
}

/// <summary>
/// Merges answers into an open journey. When the journey already has a price, changed answers drop it (back to DRAFT): the price shown must
/// always describe the answers that are bound.
/// </summary>
internal sealed class SaveJourneyHandler(JourneyService journeys, ChannelsDbContext db) : ICommandHandler<SaveJourney, JourneySaveResponse>
{
    public async Task<Result<JourneySaveResponse>> HandleAsync(SaveJourney command, CancellationToken cancellationToken)
    {
        if (!journeys.MayUse || await journeys.FindAsync(command.Request.JourneyId, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return JourneyService.NotFound();
        }

        if (journeys.ApplyRetention(row))
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return JourneyService.JourneyExpired();
        }

        if (!JourneyStatuses.IsOpen(row.Status))
        {
            return row.Status == JourneyStatuses.Expired ? JourneyService.JourneyExpired() : JourneyService.WrongState("The journey is closed.");
        }

        var caller = await journeys.CallerAsync(cancellationToken).ConfigureAwait(false);
        var session = await journeys.TouchSessionAsync(caller, cancellationToken).ConfigureAwait(false);
        var merged = JourneyService.MergeContext(row.Context, JourneyService.NormaliseContext(command.Request.Context)!);
        if (merged != row.Context)
        {
            row.Context = merged;
            if (row.JobId is not null)
            {
                // TODO(hardening): withdraw the POL job of the dropped quote.
                JourneyService.ClearQuote(row);
            }
        }

        row.SessionId = session.SessionId;
        journeys.Touch(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new JourneySaveResponse { Journey = journeys.View(row, session) };
    }
}

internal sealed class SaveJourneyAuditor : ICommandAuditor<SaveJourney, JourneySaveResponse>
{
    public CommandAuditFacts Describe(SaveJourney command, Result<JourneySaveResponse>? result) => JourneyAudit.Facts(command.Request.JourneyId);
}

// ---- chn.Journey.resume -----------------------------------------------------------------------------------------------------------

internal sealed record ResumeJourney(JourneyResumeRequest Request) : ICommand<JourneyResumeResponse>;

/// <summary>
/// Picks a journey up again: a given one, or the caller's latest open one. An idle session is replaced by a new one; a journey past its
/// retention is EXPIRED (410). A quote whose validity ended comes back with quoteStale: the answers are kept, the price must be redone.
/// </summary>
internal sealed class ResumeJourneyHandler(JourneyService journeys, ChannelsDbContext db) : ICommandHandler<ResumeJourney, JourneyResumeResponse>
{
    public async Task<Result<JourneyResumeResponse>> HandleAsync(ResumeJourney command, CancellationToken cancellationToken)
    {
        if (!journeys.MayUse)
        {
            return JourneyService.NotFound();
        }

        var row = command.Request.JourneyId is { } id
            ? await journeys.FindAsync(id, cancellationToken).ConfigureAwait(false)
            : await journeys.FindLatestOpenAsync(command.Request.JourneyType switch
            {
                JourneyResumeRequest.JourneyTypeValue.Motor => JourneyTypes.Motor,
                JourneyResumeRequest.JourneyTypeValue.Home => JourneyTypes.Home,
                _ => null,
            }, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return JourneyService.NotFound();
        }

        if (journeys.ApplyRetention(row))
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (row.Status == JourneyStatuses.Expired)
        {
            return JourneyService.JourneyExpired();
        }

        var caller = await journeys.CallerAsync(cancellationToken).ConfigureAwait(false);
        var session = await journeys.TouchSessionAsync(caller, cancellationToken).ConfigureAwait(false);
        if (JourneyStatuses.IsOpen(row.Status))
        {
            row.SessionId = session.SessionId;
            journeys.Touch(row);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new JourneyResumeResponse { Journey = journeys.View(row, session) };
    }
}

internal sealed class ResumeJourneyAuditor : ICommandAuditor<ResumeJourney, JourneyResumeResponse>
{
    public CommandAuditFacts Describe(ResumeJourney command, Result<JourneyResumeResponse>? result) => JourneyAudit.Facts(result is { IsSuccess: true } r ? r.Value.Journey.JourneyId : command.Request.JourneyId);
}

// ---- chn.Journey.abandon ----------------------------------------------------------------------------------------------------------

internal sealed record AbandonJourney(JourneyAbandonRequest Request) : ICommand<JourneyAbandonResponse>;

/// <summary>Closes a journey and withdraws its POL job (best effort). Abandoning an abandoned journey repeats the answer; a purchased one cannot be abandoned.</summary>
internal sealed class AbandonJourneyHandler(JourneyService journeys, PortalServicing portal, ChannelsDbContext db) : ICommandHandler<AbandonJourney, JourneyAbandonResponse>
{
    public async Task<Result<JourneyAbandonResponse>> HandleAsync(AbandonJourney command, CancellationToken cancellationToken)
    {
        if (!journeys.MayUse || await journeys.FindAsync(command.Request.JourneyId, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return JourneyService.NotFound();
        }

        if (row.Status == JourneyStatuses.Purchased)
        {
            return JourneyService.WrongState("The journey was already bought.");
        }

        var caller = await journeys.CallerAsync(cancellationToken).ConfigureAwait(false);
        var session = await journeys.TouchSessionAsync(caller, cancellationToken).ConfigureAwait(false);
        if (row.Status != JourneyStatuses.Abandoned)
        {
            var withdraw = row is { JobId: not null } && JourneyStatuses.IsOpen(row.Status);
            row.Status = JourneyStatuses.Abandoned;
            journeys.Touch(row);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (withdraw)
            {
                await TryWithdrawAsync(row, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new JourneyAbandonResponse { Journey = journeys.View(row, session) };
    }

    private async Task TryWithdrawAsync(JourneyStateRow row, CancellationToken cancellationToken)
    {
        try
        {
            await portal.Service<IPolicyJobService>().WithdrawAsync(
                new PolicyApi.JobWithdrawRequest
                {
                    JobId = new JobId(row.JobId!.Value), ReasonCode = JsonSerializer.SerializeToElement("CUSTOMER_ABANDONED"), Text = JsonSerializer.SerializeToElement("The customer abandoned the online journey."),
                },
                JourneyService.Step(row.JourneyId, "withdraw"), cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException)
        {
            // TODO(hardening): retry the withdrawal from a sweep; an unwithdrawn draft job lapses by itself when its validity ends.
        }
    }
}

internal sealed class AbandonJourneyAuditor : ICommandAuditor<AbandonJourney, JourneyAbandonResponse>
{
    public CommandAuditFacts Describe(AbandonJourney command, Result<JourneyAbandonResponse>? result) => JourneyAudit.Facts(command.Request.JourneyId);
}

// ---- chn.Quote.startMotor / startHome ---------------------------------------------------------------------------------------------

/// <summary>What a quote start returns, whichever product line it was.</summary>
internal sealed record QuoteResult(
    Guid JourneyId, JobId JobId, string? JobNumber, int VersionNo, string State, bool Referred, bool Bindable, JsonElement? DescribeModel, Money Total, Money Premium, Money Taxes, Instant? ValidUntil);

/// <summary>
/// The shared quote start of <c>chn.Quote.startMotor</c> and <c>startHome</c>: matrix <c>quote.start</c>, a POL submission for the caller's
/// party, the answers as draft instructions, the quote. The total of that quote version is stored on the journey; the purchase binds exactly it.
/// </summary>
internal sealed class QuoteStarter(JourneyService journeys, PortalServicing portal, ChannelsDbContext db)
{
    public async Task<Result<QuoteResult>> StartAsync(
        string journeyType, string product, BusinessDate effectiveDate, Guid? journeyId, IReadOnlyList<ChangeInstruction> instructions, string? botToken, CancellationToken cancellationToken)
    {
        if (!journeys.MayUse)
        {
            return JourneyService.NotFound();
        }

        var caller = await journeys.CallerAsync(cancellationToken).ConfigureAwait(false);
        if (await journeys.CheckBotAsync(caller, botToken, cancellationToken).ConfigureAwait(false) is { } botError)
        {
            return botError;
        }

        var party = caller?.PartyId.Value ?? journeys.Options.AnonymousPolicyholderPartyId;
        if (party is null)
        {
            return JourneyService.SignInRequired();
        }

        var objectRef = JsonSerializer.SerializeToElement(new { product, journeyType });
        var decision = await portal.EvaluateAsync("quote.start", null, objectRef, false, cancellationToken).ConfigureAwait(false);
        if (decision.Decision.Outcome != MatrixOutcomes.Allow)
        {
            // A quote is only a price: REFER has no meaning for it, so anything but ALLOW stops here.
            return PortalServicing.NotPermitted();
        }

        var draft = new List<PolicyApi.DraftInstruction>();
        foreach (var instruction in instructions)
        {
            if (JsonSerializer.Deserialize<PolicyApi.DraftInstruction>(JsonSerializer.Serialize(instruction)) is not { } mapped)
            {
                return PortalServicing.Invalid("The instruction is not valid.");
            }

            draft.Add(mapped);
        }

        JourneyStateRow row;
        ChannelSessionRow session = await journeys.TouchSessionAsync(caller, cancellationToken).ConfigureAwait(false);
        if (journeyId is { } existing)
        {
            if (await journeys.FindAsync(existing, cancellationToken).ConfigureAwait(false) is not { } found || found.JourneyType != journeyType)
            {
                return JourneyService.NotFound();
            }

            if (journeys.ApplyRetention(found))
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return JourneyService.JourneyExpired();
            }

            if (found.Status is not (JourneyStatuses.Draft or JourneyStatuses.Quoted))
            {
                return found.Status == JourneyStatuses.Expired ? JourneyService.JourneyExpired() : JourneyService.WrongState("The journey cannot be quoted in its current state.");
            }

            row = found;
        }
        else
        {
            row = journeys.NewJourney(session, caller, journeyType, "{}");
            db.Journeys.Add(row);
        }

        try
        {
            var now = journeys.Now;
            var effectiveAt = effectiveDate.StartOfDayIn(portal.Options.Zone);
            if (effectiveAt < now)
            {
                effectiveAt = now;
            }

            var created = await portal.Service<IPolicySubmissionService>().CreateAsync(
                new PolicyApi.SubmissionCreateRequest
                {
                    PolicyholderPartyId = new PartyId(party.Value), Product = product, Channel = PortalServicing.Channel, EffectiveAt = effectiveAt, QuoteType = PolicyApi.SubmissionCreateRequest.QuoteTypeValue.Full,
                },
                portal.Step("create"), cancellationToken).ConfigureAwait(false);
            var jobs = portal.Service<IPolicyJobService>();
            var updated = await jobs.UpdateDraftAsync(
                new PolicyApi.JobUpdateDraftRequest { JobId = created.JobId, VersionNo = created.VersionNo, ExpectedDraftVersion = 0, Instructions = draft }, portal.Step("draft"), cancellationToken).ConfigureAwait(false);
            var quote = await jobs.QuoteAsync(new PolicyApi.JobQuoteRequest { JobId = created.JobId, VersionNo = updated.VersionNo }, portal.Step("quote"), cancellationToken).ConfigureAwait(false);
            if (quote.Decision == PolicyApi.JobQuoteResponse.DecisionValue.Decline)
            {
                return PortalServicing.Invalid("The risk cannot be quoted online.");
            }

            row.PartyId = party;
            row.Product = product;
            row.JobId = created.JobId.Value;
            row.JobNumber = created.JobNumber.ToString();
            row.VersionNo = quote.VersionNo;
            row.QuotedPremium = quote.Premium.Amount;
            row.QuotedTaxes = quote.Taxes.Amount;
            row.QuotedTotal = quote.Total.Amount;
            row.Currency = quote.Total.Currency.Code;
            row.QuoteValidUntil = quote.ValidUntil ?? now.Plus(TimeSpan.FromHours(journeys.Options.QuoteFallbackValidityHours));
            row.Bindable = quote.Bindable;
            row.UwReferred = quote.Referred;
            row.PaymentLink = null;
            row.PaymentReference = null;
            row.Status = JourneyStatuses.Quoted;
            row.SessionId = session.SessionId;
            journeys.Touch(row);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new QuoteResult(row.JourneyId, created.JobId, row.JobNumber, quote.VersionNo, quote.State.ToString(), quote.Referred, quote.Bindable, created.DescribeModel, quote.Total, quote.Premium, quote.Taxes, row.QuoteValidUntil);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }
}

internal sealed record StartMotorQuote(QuoteStartMotorRequest Request) : ICommand<QuoteStartMotorResponse>;

internal sealed class StartMotorQuoteValidator : AbstractValidator<StartMotorQuote>
{
    public StartMotorQuoteValidator()
    {
        RuleFor(c => c.Request.Product).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.Instructions).NotEmpty().Must(i => i.Count <= 20).WithMessage("Give 1-20 instructions.");
    }
}

internal sealed class StartMotorQuoteHandler(QuoteStarter starter) : ICommandHandler<StartMotorQuote, QuoteStartMotorResponse>
{
    public async Task<Result<QuoteStartMotorResponse>> HandleAsync(StartMotorQuote command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        var result = await starter.StartAsync(JourneyTypes.Motor, r.Product, r.EffectiveDate, r.JourneyId, r.Instructions, r.BotToken, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? new QuoteStartMotorResponse
            {
                JourneyId = result.Value.JourneyId, JobId = result.Value.JobId, JobNumber = result.Value.JobNumber, VersionNo = result.Value.VersionNo, State = result.Value.State, Referred = result.Value.Referred,
                Bindable = result.Value.Bindable, DescribeModel = result.Value.DescribeModel, IndicativePrice = result.Value.Total, Premium = result.Value.Premium, Taxes = result.Value.Taxes, ValidUntil = result.Value.ValidUntil,
            }
            : result.Error;
    }
}

internal sealed class StartMotorQuoteAuditor : ICommandAuditor<StartMotorQuote, QuoteStartMotorResponse>
{
    public CommandAuditFacts Describe(StartMotorQuote command, Result<QuoteStartMotorResponse>? result) => JourneyAudit.Facts(result is { IsSuccess: true } r ? r.Value.JourneyId : command.Request.JourneyId);
}

internal sealed record StartHomeQuote(QuoteStartHomeRequest Request) : ICommand<QuoteStartHomeResponse>;

internal sealed class StartHomeQuoteValidator : AbstractValidator<StartHomeQuote>
{
    public StartHomeQuoteValidator()
    {
        RuleFor(c => c.Request.Product).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.Instructions).NotEmpty().Must(i => i.Count <= 20).WithMessage("Give 1-20 instructions.");
    }
}

internal sealed class StartHomeQuoteHandler(QuoteStarter starter) : ICommandHandler<StartHomeQuote, QuoteStartHomeResponse>
{
    public async Task<Result<QuoteStartHomeResponse>> HandleAsync(StartHomeQuote command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        var result = await starter.StartAsync(JourneyTypes.Home, r.Product, r.EffectiveDate, r.JourneyId, r.Instructions, r.BotToken, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? new QuoteStartHomeResponse
            {
                JourneyId = result.Value.JourneyId, JobId = result.Value.JobId, JobNumber = result.Value.JobNumber, VersionNo = result.Value.VersionNo, State = result.Value.State, Referred = result.Value.Referred,
                Bindable = result.Value.Bindable, DescribeModel = result.Value.DescribeModel, IndicativePrice = result.Value.Total, Premium = result.Value.Premium, Taxes = result.Value.Taxes, ValidUntil = result.Value.ValidUntil,
            }
            : result.Error;
    }
}

internal sealed class StartHomeQuoteAuditor : ICommandAuditor<StartHomeQuote, QuoteStartHomeResponse>
{
    public CommandAuditFacts Describe(StartHomeQuote command, Result<QuoteStartHomeResponse>? result) => JourneyAudit.Facts(result is { IsSuccess: true } r ? r.Value.JourneyId : command.Request.JourneyId);
}

// ---- chn.Purchase.confirm ---------------------------------------------------------------------------------------------------------

internal sealed record ConfirmPurchase(PurchaseConfirmRequest Request) : ICommand<PurchaseConfirmResponse>;

internal sealed class ConfirmPurchaseValidator : AbstractValidator<ConfirmPurchase>
{
    public ConfirmPurchaseValidator()
    {
        RuleFor(c => c.Request.JourneyId).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.VersionNo).GreaterThanOrEqualTo(1);
        RuleFor(c => c.Request.Confirmation).Equal(true).WithMessage("The customer must confirm the purchase.");
        RuleFor(c => c.Request.PaymentPlanOption).MaximumLength(32);
        RuleFor(c => c.Request.PaymentMethod).MaximumLength(32);
    }
}

/// <summary>
/// Buys a quoted journey. Order: ownership (a linked customer who owns the journey, else 404), the quote is current and is the one the customer
/// saw (version and total; otherwise 409), underwriting referral / matrix REFER / vulnerable customer hand it to staff (nothing is bound), the
/// BIL down payment (a pay link first: PAYMENT_PENDING until BIL says it is cleared, not required or deferred), then POL bind of exactly the
/// quoted version. A repeat of a finished purchase returns it and binds nothing more.
/// </summary>
internal sealed class ConfirmPurchaseHandler(JourneyService journeys, PortalServicing portal, ChannelsDbContext db) : ICommandHandler<ConfirmPurchase, PurchaseConfirmResponse>
{
    public async Task<Result<PurchaseConfirmResponse>> HandleAsync(ConfirmPurchase command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (!journeys.MayUse || await journeys.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await journeys.FindAsync(request.JourneyId, cancellationToken).ConfigureAwait(false) is not { } row || row.PartyId != caller.PartyId.Value)
        {
            return JourneyService.NotFound();
        }

        if (row.Status == JourneyStatuses.Purchased)
        {
            return Purchased(row);
        }

        if (row.Status == JourneyStatuses.Referred)
        {
            return Referred(row);
        }

        if (journeys.ApplyRetention(row))
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return JourneyService.JourneyExpired();
        }

        if (!JourneyStatuses.IsOpen(row.Status))
        {
            return row.Status == JourneyStatuses.Expired ? JourneyService.JourneyExpired() : JourneyService.WrongState("The journey is closed.");
        }

        if (row is not { JobId: not null, QuotedTotal: not null, Currency: not null, VersionNo: not null })
        {
            return JourneyService.WrongState("Get a price before buying.");
        }

        var now = journeys.Now;
        if (row.QuoteValidUntil is { } until && now > until)
        {
            return JourneyService.QuoteStale();
        }

        // The price shown is the price bound: the customer's acknowledged version and total must be exactly the stored quote's.
        if (request.VersionNo != row.VersionNo || request.AcknowledgedTotal.Amount != row.QuotedTotal || request.AcknowledgedTotal.Currency.Code != row.Currency)
        {
            return JourneyService.PriceChanged();
        }

        var session = await journeys.TouchSessionAsync(caller, cancellationToken).ConfigureAwait(false);
        row.SessionId = session.SessionId;
        journeys.Touch(row);

        var objectRef = JsonSerializer.SerializeToElement(new { journeyId = row.JourneyId.ToString("D"), jobId = row.JobId.Value.ToString("D") });
        var answer = await portal.EvaluateAsync("policy.bind", row.QuotedTotal, objectRef, true, cancellationToken).ConfigureAwait(false);
        if (answer.Decision.Outcome == MatrixOutcomes.Deny)
        {
            return PortalServicing.NotPermitted();
        }

        var referReason = answer.Decision.Outcome == MatrixOutcomes.Refer ? "MATRIX_REFER" : row.UwReferred ? "UNDERWRITING_REFERRAL" : !row.Bindable ? "NOT_BINDABLE" : null;
        if (referReason is null && await portal.IsVulnerableAsync(caller.PartyId, cancellationToken).ConfigureAwait(false))
        {
            referReason = "VULNERABLE_CUSTOMER";
        }

        if (referReason is not null)
        {
            row.Status = JourneyStatuses.Referred;
            row.TicketId = answer.TicketId ?? await portal.RaiseTicketAsync("portal.purchase.refer", new { journeyId = row.JourneyId, jobId = row.JobId.Value, reason = referReason }, cancellationToken).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Referred(row);
        }

        try
        {
            var plan = string.IsNullOrWhiteSpace(request.PaymentPlanOption) ? row.PaymentPlanOption ?? "ANNUAL" : request.PaymentPlanOption.Trim();
            var method = string.IsNullOrWhiteSpace(request.PaymentMethod) ? row.PaymentMethod ?? "PAY_LINK" : request.PaymentMethod.Trim();
            var jobId = new JobId(row.JobId.Value);
            var billing = portal.Service<IBillingDownPaymentService>();
            string downStatus;
            if (row.Status == JourneyStatuses.PaymentPending)
            {
                downStatus = (await billing.StatusAsync(jobId: jobId, cancellationToken: cancellationToken).ConfigureAwait(false)).Status.ToString();
            }
            else
            {
                var initiated = await billing.InitiateAsync(
                    new DownPaymentInitiateRequest { JobId = jobId, Method = method, PaymentPlanOption = plan }, JourneyService.Step(row.JourneyId, "down-payment"), cancellationToken).ConfigureAwait(false);
                downStatus = initiated.Status.ToString();
                row.PaymentLink = initiated.PaymentLink;
                row.PaymentReference = initiated.PaymentReference;
            }

            row.PaymentPlanOption = plan;
            row.PaymentMethod = method;
            if (downStatus == nameof(DownPaymentStatusResponse.StatusValue.Pending))
            {
                row.Status = JourneyStatuses.PaymentPending;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return Response(row, PurchaseConfirmResponse.OutcomeValue.PaymentPending);
            }

            var bound = await portal.Service<IPolicyJobService>().BindAsync(
                new PolicyApi.JobBindRequest { JobId = jobId, VersionNo = row.VersionNo.Value, PaymentPlanOption = plan, PaymentMethod = method, Confirmation = true },
                JourneyService.Step(row.JourneyId, "bind"), cancellationToken).ConfigureAwait(false);
            if (bound.PolicyId is null || bound.PolicyNumber is null || bound.GateResults.Any(g => !g.Passed && g.Severity == PolicyApi.JobBindResponse.GateResultItem.SeverityValue.Block))
            {
                // The gates refused it: the job stays Quoted in POL and the journey stays open so the customer can fix the cause.
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return Response(row, PurchaseConfirmResponse.OutcomeValue.GatesFailed) with
                {
                    Gates = [.. bound.GateResults.Select(g => new PurchaseConfirmResponse.GateItem { Gate = g.Gate, Passed = g.Passed, Severity = g.Severity.ToString().ToUpperInvariant(), Reason = g.Reason })],
                };
            }

            row.Status = JourneyStatuses.Purchased;
            row.PolicyId = bound.PolicyId.Value.Value;
            row.PolicyNumber = bound.PolicyNumber.Value.ToString();
            row.CoverNoteDocumentId = bound.CoverNoteDocumentId?.Value;
            row.TransactionId = bound.TransactionId?.Value;
            journeys.Touch(row);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Purchased(row);
        }
        catch (DomainException ex)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return ex.Error;
        }
    }

    private static PurchaseConfirmResponse Response(JourneyStateRow row, PurchaseConfirmResponse.OutcomeValue outcome) => new()
    {
        Outcome = outcome, JourneyId = row.JourneyId, Total = Money.Of(row.QuotedTotal!.Value, row.Currency!), PaymentLink = row.PaymentLink, PaymentReference = row.PaymentReference,
        PolicyId = row.PolicyId is { } p ? new PolicyId(p) : null, PolicyNumber = row.PolicyNumber, CoverNoteDocumentId = row.CoverNoteDocumentId is { } d ? new DocumentId(d) : null, TicketId = row.TicketId,
    };

    private static PurchaseConfirmResponse Purchased(JourneyStateRow row) => Response(row, PurchaseConfirmResponse.OutcomeValue.Purchased);

    private static PurchaseConfirmResponse Referred(JourneyStateRow row) => Response(row, PurchaseConfirmResponse.OutcomeValue.Referred);
}

internal sealed class ConfirmPurchaseAuditor : ICommandAuditor<ConfirmPurchase, PurchaseConfirmResponse>
{
    public CommandAuditFacts Describe(ConfirmPurchase command, Result<PurchaseConfirmResponse>? result) => JourneyAudit.Facts(command.Request.JourneyId);
}
