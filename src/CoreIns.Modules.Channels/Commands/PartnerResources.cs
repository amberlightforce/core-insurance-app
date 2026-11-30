using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Services;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Work.Contracts;
using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using PolicyApi = CoreIns.Modules.Policy.Contracts.Api;

namespace CoreIns.Modules.Channels.Commands;

/// <summary>What a priced quote version looks like to the partner, whichever call priced it.</summary>
internal sealed record PartnerQuoteSnapshot(
    JobId JobId, string? JobNumber, string ProducerCode, int VersionNo, string State, bool Referred, bool Bindable, Money Premium, Money Taxes, Money Total, Instant ValidUntil);

/// <summary>
/// Shared plumbing of the partner resources (BO-CHN-09): the caller's partner scope, the matrix on the partner channel, the quote (a POL job) of the
/// partner book and the owner calls that the portal and the partner API make the same way (REQ-CHN-051: the rules are applied once, in the owner).
/// A quote belongs to the partner when its POL job was started on the partner channel for one of the partner's producer codes; anything else is a 404.
/// </summary>
internal sealed class PartnerServicing(PartnerScope partners, PortalServicing portal, PermissionMatrixService matrix, IClock clock)
{
    /// <summary>The POL channel code of every job started through the partner API.</summary>
    public const string JobChannel = "PARTNER_API";

    private const string NewBusiness = "NEW_BUSINESS";

    public PartnerScope Partners => partners;

    public PortalServicing Portal => portal;

    public Instant Now => clock.Now;

    public Task<PartnerCaller?> CallerAsync(CancellationToken cancellationToken) => partners.ResolveAsync(cancellationToken);

    /// <summary>The matrix decision on the partner's channel. A matrix that cannot answer is a DENY (fail closed).</summary>
    public async Task<PermissionAnswer> EvaluateAsync(string transaction, decimal? amount, JsonElement? objectRef, bool raiseTicket, CancellationToken cancellationToken)
    {
        var answer = await matrix.EvaluateAsync(new PermissionCheck(transaction, partners.MatrixChannel, null, null, amount, objectRef, raiseTicket), cancellationToken).ConfigureAwait(false);
        return answer.IsSuccess ? answer.Value : new PermissionAnswer(new MatrixDecision(MatrixOutcomes.Deny, null, null, ["MATRIX_UNAVAILABLE"], "chn.permission.noEntry"), null, null);
    }

    /// <summary>The quote job of the partner book, or null (unknown id, another partner's quote, a staff or customer job: all the same answer).</summary>
    public async Task<PolicyApi.JobView?> FindQuoteAsync(PartnerCaller caller, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var guid))
        {
            return null;
        }

        try
        {
            var job = (await portal.Service<IPolicyJobService>().GetAsync(guid.ToString("D"), cancellationToken: cancellationToken).ConfigureAwait(false)).Job;
            return job.JobType == NewBusiness && job.Channel == JobChannel && job.ProducerCode is { } code && caller.ProducerCodes.Contains(code) ? job : null;
        }
        catch (DomainException)
        {
            return null;
        }
    }

    /// <summary>The partner's instructions as POL draft instructions (same member names and ops as POL's own); null when one does not map.</summary>
    public static List<PolicyApi.DraftInstruction>? Draft(IEnumerable<ChangeInstruction> instructions)
    {
        var draft = new List<PolicyApi.DraftInstruction>();
        foreach (var instruction in instructions)
        {
            if (JsonSerializer.Deserialize<PolicyApi.DraftInstruction>(JsonSerializer.Serialize(instruction)) is not { } mapped)
            {
                return null;
            }

            draft.Add(mapped);
        }

        return draft;
    }

    /// <summary>Edits the draft of one quote version and prices it.</summary>
    public async Task<PolicyApi.JobQuoteResponse> DraftAndQuoteAsync(JobId job, int versionNo, int expectedDraft, List<PolicyApi.DraftInstruction> draft, string stepPrefix, CancellationToken cancellationToken)
    {
        var jobs = portal.Service<IPolicyJobService>();
        var updated = await jobs.UpdateDraftAsync(
            new PolicyApi.JobUpdateDraftRequest { JobId = job, VersionNo = versionNo, ExpectedDraftVersion = expectedDraft, Instructions = draft }, portal.Step(stepPrefix + "draft"), cancellationToken)
            .ConfigureAwait(false);
        return await jobs.QuoteAsync(new PolicyApi.JobQuoteRequest { JobId = job, VersionNo = updated.VersionNo }, portal.Step(stepPrefix + "quote"), cancellationToken).ConfigureAwait(false);
    }

    public PartnerQuoteSnapshot Snapshot(JobId job, string? number, string producerCode, PolicyApi.JobQuoteResponse quote) => new(
        job, number, producerCode, quote.VersionNo, quote.State.ToString().ToUpperInvariant(), quote.Referred, quote.Bindable, quote.Premium, quote.Taxes, quote.Total,
        quote.ValidUntil ?? clock.Now.Plus(TimeSpan.FromHours(portal.Options.QuoteFallbackValidityHours)));

    /// <summary>A key per quote and step: a later call that repeats the step repeats the same owner call, which BIL and POL replay.</summary>
    public static CommandOptions QuoteStep(JobId job, string step) =>
        new(IdempotencyKey.From(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("chn-partner-quote:" + job.Value.ToString("N") + ":" + step))[..16])));

    public static PartnerQuoteCreateResponse CreateView(PartnerQuoteSnapshot s, bool dryRun) => new()
    {
        QuoteId = new QuoteId(s.JobId.Value), QuoteNumber = s.JobNumber, ProducerCode = s.ProducerCode, VersionNo = s.VersionNo, State = s.State, Referred = s.Referred, Bindable = s.Bindable,
        Premium = s.Premium, Taxes = s.Taxes, Total = s.Total, ValidUntil = s.ValidUntil, DryRun = dryRun,
    };

    public static PartnerQuoteNewVersionResponse NewVersionView(PartnerQuoteSnapshot s, bool dryRun) => new()
    {
        QuoteId = new QuoteId(s.JobId.Value), QuoteNumber = s.JobNumber, ProducerCode = s.ProducerCode, VersionNo = s.VersionNo, State = s.State, Referred = s.Referred, Bindable = s.Bindable,
        Premium = s.Premium, Taxes = s.Taxes, Total = s.Total, ValidUntil = s.ValidUntil, DryRun = dryRun,
    };

    public static bool TryPolicyNumber(string value, out PolicyNumber number) => PolicyNumber.TryParse(value, out number);
}

// ---- chn.PartnerQuote.create -----------------------------------------------------------------------------------------------------

internal sealed record CreatePartnerQuote(PartnerQuoteCreateRequest Request) : ICommand<PartnerQuoteCreateResponse>;

internal sealed class CreatePartnerQuoteValidator : AbstractValidator<CreatePartnerQuote>
{
    public CreatePartnerQuoteValidator()
    {
        RuleFor(c => c.Request.Product).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.ProducerCode).MaximumLength(32);
        RuleFor(c => c.Request.Instructions).NotEmpty().Must(i => i.Count <= 20).WithMessage("Give 1-20 instructions.");
    }
}

/// <summary>
/// A partner prices a risk for one of its producer codes: matrix <c>quote.start</c> on the partner channel, a POL submission (producer code and the
/// partner channel recorded on the job), the draft instructions, the quote. With <c>dryRun</c> the whole call is rolled back and nothing is kept.
/// TODO(hardening): check that the policyholder party is a client of the producer (BO-PTY-12 agency grants), not any PTY party.
/// </summary>
internal sealed class CreatePartnerQuoteHandler(PartnerServicing partner, RequestContext context) : ICommandHandler<CreatePartnerQuote, PartnerQuoteCreateResponse>
{
    public async Task<Result<PartnerQuoteCreateResponse>> HandleAsync(CreatePartnerQuote command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller)
        {
            return PortalServicing.NotFound();
        }

        var producer = request.ProducerCode ?? (caller.ProducerCodes.Count == 1 ? caller.ProducerCodes.Single() : null);
        if (producer is null)
        {
            return PortalServicing.Invalid("producerCode is required when the partner has several producer codes.");
        }

        if (!caller.ProducerCodes.Contains(producer))
        {
            return PortalServicing.NotFound();
        }

        var objectRef = JsonSerializer.SerializeToElement(new { product = request.Product, producerCode = producer });
        var answer = await partner.EvaluateAsync("quote.start", null, objectRef, false, cancellationToken).ConfigureAwait(false);
        if (answer.Decision.Outcome != MatrixOutcomes.Allow)
        {
            // A quote is only a price: REFER has no meaning for it, so anything but ALLOW stops here.
            return PortalServicing.NotPermitted();
        }

        if (PartnerServicing.Draft(request.Instructions) is not { } draft)
        {
            return PortalServicing.Invalid("The instruction is not valid.");
        }

        try
        {
            var portal = partner.Portal;
            var now = partner.Now;
            var effectiveAt = request.EffectiveDate.StartOfDayIn(portal.Options.Zone);
            if (effectiveAt < now)
            {
                effectiveAt = now;
            }

            var created = await portal.Service<IPolicySubmissionService>().CreateAsync(
                new PolicyApi.SubmissionCreateRequest
                {
                    PolicyholderPartyId = request.PolicyholderPartyId, Product = request.Product, ProducerCode = producer, Channel = PartnerServicing.JobChannel, EffectiveAt = effectiveAt,
                    QuoteType = PolicyApi.SubmissionCreateRequest.QuoteTypeValue.Full,
                },
                portal.Step("create"), cancellationToken).ConfigureAwait(false);
            var quote = await partner.DraftAndQuoteAsync(created.JobId, created.VersionNo, 0, draft, string.Empty, cancellationToken).ConfigureAwait(false);
            if (quote.Decision == PolicyApi.JobQuoteResponse.DecisionValue.Decline)
            {
                return PortalServicing.Invalid("The risk cannot be quoted.");
            }

            return PartnerServicing.CreateView(partner.Snapshot(created.JobId, created.JobNumber.ToString(), producer, quote), context.DryRun);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }
}

internal sealed class CreatePartnerQuoteAuditor : ICommandAuditor<CreatePartnerQuote, PartnerQuoteCreateResponse>
{
    public CommandAuditFacts Describe(CreatePartnerQuote command, Result<PartnerQuoteCreateResponse>? result) =>
        new() { BusinessKeys = result is { IsSuccess: true } r ? BusinessKeys.Empty.With("quoteId", r.Value.QuoteId.Value.ToString("D")) : BusinessKeys.Empty };
}

// ---- chn.PartnerQuote.newVersion -------------------------------------------------------------------------------------------------

internal sealed record NewPartnerQuoteVersion(string QuoteId, PartnerQuoteNewVersionRequest Request) : ICommand<PartnerQuoteNewVersionResponse>;

internal sealed class NewPartnerQuoteVersionValidator : AbstractValidator<NewPartnerQuoteVersion>
{
    public NewPartnerQuoteVersionValidator()
    {
        RuleFor(c => c.QuoteId).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.SourceVersion).GreaterThanOrEqualTo(1);
        RuleFor(c => c.Request.Instructions).NotEmpty().Must(i => i.Count <= 20).WithMessage("Give 1-20 instructions.");
    }
}

/// <summary>Starts a new version of an open quote of the partner book from a given version, applies the edits and prices it. A bound or closed quote cannot be versioned (409).</summary>
internal sealed class NewPartnerQuoteVersionHandler(PartnerServicing partner, RequestContext context) : ICommandHandler<NewPartnerQuoteVersion, PartnerQuoteNewVersionResponse>
{
    public async Task<Result<PartnerQuoteNewVersionResponse>> HandleAsync(NewPartnerQuoteVersion command, CancellationToken cancellationToken)
    {
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await partner.FindQuoteAsync(caller, command.QuoteId, cancellationToken).ConfigureAwait(false) is not { } job)
        {
            return PortalServicing.NotFound();
        }

        if (job.State is not (PolicyApi.JobStateCode.Draft or PolicyApi.JobStateCode.Quoted))
        {
            return JourneyService.WrongState("The quote is closed.");
        }

        if (PartnerServicing.Draft(command.Request.Instructions) is not { } draft)
        {
            return PortalServicing.Invalid("The instruction is not valid.");
        }

        try
        {
            var portal = partner.Portal;
            var version = await portal.Service<IPolicyJobService>().NewVersionAsync(
                new PolicyApi.JobNewVersionRequest { JobId = job.JobId, SourceVersion = command.Request.SourceVersion, ExpectedRecordVersion = job.RecordVersion ?? 1 },
                portal.Step("version"), cancellationToken).ConfigureAwait(false);
            var quote = await partner.DraftAndQuoteAsync(job.JobId, version.VersionNo, version.DraftVersion, draft, "v-", cancellationToken).ConfigureAwait(false);
            if (quote.Decision == PolicyApi.JobQuoteResponse.DecisionValue.Decline)
            {
                return PortalServicing.Invalid("The risk cannot be quoted.");
            }

            return PartnerServicing.NewVersionView(partner.Snapshot(job.JobId, job.JobNumber.ToString(), job.ProducerCode!, quote), context.DryRun);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }
}

internal sealed class NewPartnerQuoteVersionAuditor : ICommandAuditor<NewPartnerQuoteVersion, PartnerQuoteNewVersionResponse>
{
    public CommandAuditFacts Describe(NewPartnerQuoteVersion command, Result<PartnerQuoteNewVersionResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("quoteId", command.QuoteId) };
}

// ---- chn.PartnerQuote.requestReferral --------------------------------------------------------------------------------------------

internal sealed record RequestPartnerReferral(string QuoteId, PartnerQuoteRequestReferralRequest Request) : ICommand<PartnerQuoteRequestReferralResponse>;

internal sealed class RequestPartnerReferralValidator : AbstractValidator<RequestPartnerReferral>
{
    public RequestPartnerReferralValidator()
    {
        RuleFor(c => c.QuoteId).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.Comment).NotEmpty().MaximumLength(1000);
    }
}

/// <summary>
/// The partner asks underwriting to look at an open quote of its book. A ticket carries the request to staff; nothing is decided or bound here.
/// TODO(hardening): call uw.Referral.request in-process once UW exposes it to CHN.
/// </summary>
internal sealed class RequestPartnerReferralHandler(PartnerServicing partner) : ICommandHandler<RequestPartnerReferral, PartnerQuoteRequestReferralResponse>
{
    public async Task<Result<PartnerQuoteRequestReferralResponse>> HandleAsync(RequestPartnerReferral command, CancellationToken cancellationToken)
    {
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await partner.FindQuoteAsync(caller, command.QuoteId, cancellationToken).ConfigureAwait(false) is not { } job)
        {
            return PortalServicing.NotFound();
        }

        if (job.State is not (PolicyApi.JobStateCode.Draft or PolicyApi.JobStateCode.Quoted))
        {
            return JourneyService.WrongState("The quote is closed.");
        }

        var ticket = await partner.Portal.RaiseTicketAsync(
            "partner.quote.referral", new { quoteId = job.JobId.Value, producerCode = job.ProducerCode, comment = command.Request.Comment }, cancellationToken).ConfigureAwait(false);
        return new PartnerQuoteRequestReferralResponse { QuoteId = new QuoteId(job.JobId.Value), Outcome = PartnerQuoteRequestReferralResponse.OutcomeValue.Requested, TicketId = ticket };
    }
}

internal sealed class RequestPartnerReferralAuditor : ICommandAuditor<RequestPartnerReferral, PartnerQuoteRequestReferralResponse>
{
    public CommandAuditFacts Describe(RequestPartnerReferral command, Result<PartnerQuoteRequestReferralResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("quoteId", command.QuoteId) };
}

// ---- chn.PartnerQuote.bind -------------------------------------------------------------------------------------------------------

internal sealed record BindPartnerQuote(string QuoteId, PartnerQuoteBindRequest Request) : ICommand<PartnerQuoteBindResponse>;

internal sealed class BindPartnerQuoteValidator : AbstractValidator<BindPartnerQuote>
{
    public BindPartnerQuoteValidator()
    {
        RuleFor(c => c.QuoteId).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.VersionNo).GreaterThanOrEqualTo(1);
        RuleFor(c => c.Request.Confirmation).Equal(true).WithMessage("The customer must confirm the purchase.");
        RuleFor(c => c.Request.PaymentPlanOption).MaximumLength(32);
        RuleFor(c => c.Request.PaymentMethod).MaximumLength(32);
    }
}

/// <summary>
/// Binds a quote of the partner book, in the same order as the customer purchase (<c>chn.Purchase.confirm</c>): the quote is open, current and is
/// the version and total the partner showed; the matrix (<c>policy.bind</c> on the partner channel) and underwriting referral hand it to staff
/// (nothing is bound); the BIL down payment (a pay link first: PAYMENT_PENDING until BIL says it is cleared, not required or deferred); then POL
/// binds exactly the quoted version. A repeat of a finished bind returns it and binds nothing more. With <c>dryRun</c> the owner calls run as
/// dry runs and nothing is kept.
/// </summary>
internal sealed class BindPartnerQuoteHandler(PartnerServicing partner, RequestContext context) : ICommandHandler<BindPartnerQuote, PartnerQuoteBindResponse>
{
    public async Task<Result<PartnerQuoteBindResponse>> HandleAsync(BindPartnerQuote command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await partner.FindQuoteAsync(caller, command.QuoteId, cancellationToken).ConfigureAwait(false) is not { } job)
        {
            return PortalServicing.NotFound();
        }

        if (job.State == PolicyApi.JobStateCode.Bound && job.PolicyNumber is not null)
        {
            var version = job.Versions.FirstOrDefault(v => v.VersionNo == job.CurrentVersionNo);
            return Response(job, PartnerQuoteBindResponse.OutcomeValue.Purchased, version?.Total ?? request.AcknowledgedTotal) with { PolicyNumber = job.PolicyNumber };
        }

        if (job.State != PolicyApi.JobStateCode.Quoted)
        {
            return JourneyService.WrongState("Get a price before binding.");
        }

        var quoted = job.Versions.FirstOrDefault(v => v.VersionNo == request.VersionNo);
        if (quoted is not { Total: { } total } || request.VersionNo != job.CurrentVersionNo)
        {
            return JourneyService.PriceChanged();
        }

        // The price shown is the price bound: the acknowledged total must be exactly the stored quote's.
        if (request.AcknowledgedTotal.Amount != total.Amount || request.AcknowledgedTotal.Currency.Code != total.Currency.Code)
        {
            return JourneyService.PriceChanged();
        }

        if (quoted.ValidUntil is { } until && partner.Now > until)
        {
            return JourneyService.QuoteStale();
        }

        var objectRef = JsonSerializer.SerializeToElement(new { quoteId = job.JobId.Value.ToString("D"), producerCode = job.ProducerCode });
        var answer = await partner.EvaluateAsync("policy.bind", total.Amount, objectRef, true, cancellationToken).ConfigureAwait(false);
        if (answer.Decision.Outcome == MatrixOutcomes.Deny)
        {
            return PortalServicing.NotPermitted();
        }

        var referReason = answer.Decision.Outcome == MatrixOutcomes.Refer ? "MATRIX_REFER" : job.Referred ? "UNDERWRITING_REFERRAL" : null;
        var portal = partner.Portal;
        if (referReason is not null)
        {
            var ticket = answer.TicketId ?? await portal.RaiseTicketAsync("partner.quote.refer", new { quoteId = job.JobId.Value, jobId = job.JobId.Value, reason = referReason }, cancellationToken).ConfigureAwait(false);
            return Response(job, PartnerQuoteBindResponse.OutcomeValue.Referred, total) with { TicketId = ticket };
        }

        try
        {
            var plan = string.IsNullOrWhiteSpace(request.PaymentPlanOption) ? "ANNUAL" : request.PaymentPlanOption.Trim();
            var method = string.IsNullOrWhiteSpace(request.PaymentMethod) ? "PAY_LINK" : request.PaymentMethod.Trim();
            var billing = portal.Service<IBillingDownPaymentService>();
            var initiated = await billing.InitiateAsync(
                new DownPaymentInitiateRequest { JobId = job.JobId, Method = method, PaymentPlanOption = plan }, PartnerServicing.QuoteStep(job.JobId, "down-payment") with { DryRun = context.DryRun }, cancellationToken)
                .ConfigureAwait(false);
            // The initiation replays on a repeat of the bind; the status is always read fresh.
            var downStatus = context.DryRun
                ? initiated.Status.ToString()
                : (await billing.StatusAsync(jobId: job.JobId, cancellationToken: cancellationToken).ConfigureAwait(false)).Status.ToString();
            if (downStatus == nameof(DownPaymentStatusResponse.StatusValue.Pending))
            {
                return Response(job, PartnerQuoteBindResponse.OutcomeValue.PaymentPending, total) with { PaymentLink = initiated.PaymentLink, PaymentReference = initiated.PaymentReference };
            }

            var bound = await portal.Service<IPolicyJobService>().BindAsync(
                new PolicyApi.JobBindRequest { JobId = job.JobId, VersionNo = quoted.VersionNo, PaymentPlanOption = plan, PaymentMethod = method, Confirmation = true },
                PartnerServicing.QuoteStep(job.JobId, "bind") with { DryRun = context.DryRun }, cancellationToken).ConfigureAwait(false);
            if (bound.PolicyId is null || bound.PolicyNumber is null || bound.GateResults.Any(g => !g.Passed && g.Severity == PolicyApi.JobBindResponse.GateResultItem.SeverityValue.Block))
            {
                return Response(job, PartnerQuoteBindResponse.OutcomeValue.GatesFailed, total) with
                {
                    Gates = [.. bound.GateResults.Select(g => new PartnerBindGate { Gate = g.Gate, Passed = g.Passed, Severity = g.Severity.ToString().ToUpperInvariant(), Reason = g.Reason })],
                };
            }

            return Response(job, PartnerQuoteBindResponse.OutcomeValue.Purchased, total) with { PolicyNumber = bound.PolicyNumber, CoverNoteDocumentId = bound.CoverNoteDocumentId };
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }

    private PartnerQuoteBindResponse Response(PolicyApi.JobView job, PartnerQuoteBindResponse.OutcomeValue outcome, Money total) =>
        new() { Outcome = outcome, QuoteId = new QuoteId(job.JobId.Value), Total = total, DryRun = context.DryRun };
}

internal sealed class BindPartnerQuoteAuditor : ICommandAuditor<BindPartnerQuote, PartnerQuoteBindResponse>
{
    public CommandAuditFacts Describe(BindPartnerQuote command, Result<PartnerQuoteBindResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("quoteId", command.QuoteId) };
}

// ---- chn.PartnerPolicy.change ----------------------------------------------------------------------------------------------------

internal sealed record ChangePartnerPolicy(string PolicyNumber, PartnerPolicyChangeRequest Request) : ICommand<PartnerPolicyChangeResponse>;

internal sealed class ChangePartnerPolicyValidator : AbstractValidator<ChangePartnerPolicy>
{
    public ChangePartnerPolicyValidator()
    {
        RuleFor(c => c.PolicyNumber).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.Instructions).NotEmpty().Must(i => i.Count <= 20).WithMessage("Give 1-20 instructions.");
    }
}

/// <summary>
/// A change of a policy of the partner book, in the order of the customer's change (<c>chn.Change.preview</c> then <c>confirm</c>): the matrix is
/// asked without an amount (DENY stops before any job exists), POL creates the change job, edits and prices it, the matrix is asked again with the
/// quoted total change. ALLOW binds exactly the quoted version, REFER (or an underwriting referral) leaves the quoted job and raises a ticket.
/// With <c>dryRun</c> the change is priced and everything is rolled back; nothing is bound.
/// </summary>
internal sealed class ChangePartnerPolicyHandler(PartnerServicing partner, RequestContext context) : ICommandHandler<ChangePartnerPolicy, PartnerPolicyChangeResponse>
{
    public async Task<Result<PartnerPolicyChangeResponse>> HandleAsync(ChangePartnerPolicy command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (!PartnerServicing.TryPolicyNumber(command.PolicyNumber, out var number)
            || await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await partner.Partners.FindPolicyAsync(caller, number, cancellationToken).ConfigureAwait(false) is not { } policy)
        {
            return PortalServicing.NotFound();
        }

        var objectRef = JsonSerializer.SerializeToElement(new { policyNumber = policy.PolicyNumber.Value });
        var first = await partner.EvaluateAsync("policy.change", null, objectRef, false, cancellationToken).ConfigureAwait(false);
        if (first.Decision.Outcome == MatrixOutcomes.Deny)
        {
            return PortalServicing.NotPermitted();
        }

        if (PartnerServicing.Draft(request.Instructions) is not { } draft)
        {
            return PortalServicing.Invalid("The instruction is not valid.");
        }

        try
        {
            var portal = partner.Portal;
            var current = await portal.Service<IPolicyPolicyService>().GetAsync(policy.PolicyId.Value.ToString("D"), cancellationToken: cancellationToken).ConfigureAwait(false);
            var now = partner.Now;
            var effectiveAt = request.EffectiveDate is { } date ? date.StartOfDayIn(portal.Options.Zone) : now;
            if (effectiveAt < now)
            {
                effectiveAt = now;
            }

            var created = await portal.Service<IPolicyPolicyChangeService>().CreateAsync(
                new PolicyApi.PolicyChangeCreateRequest { PolicyId = policy.PolicyId, EffectiveAt = effectiveAt, Description = "Partner API change" }, portal.Step("create"), cancellationToken)
                .ConfigureAwait(false);
            var quote = await partner.DraftAndQuoteAsync(created.JobId, 1, 0, draft, string.Empty, cancellationToken).ConfigureAwait(false);

            var servicing = quote.ServicingPreview;
            var total = servicing?.TotalChange ?? Money.Of(0m, quote.Total.Currency.Code);
            var amount = Math.Abs(total.Amount);
            var second = await partner.EvaluateAsync("policy.change", amount, objectRef, true, cancellationToken).ConfigureAwait(false);
            if (second.Decision.Outcome == MatrixOutcomes.Deny)
            {
                return PortalServicing.NotPermitted();
            }

            var reasons = second.Decision.Reasons.ToList();
            var refer = second.Decision.Outcome == MatrixOutcomes.Refer;
            if (quote.Referred || !quote.Bindable)
            {
                refer = true;
                reasons.Add(quote.Referred ? "UNDERWRITING_REFERRAL" : "NOT_BINDABLE");
            }

            var response = new PartnerPolicyChangeResponse
            {
                Outcome = refer ? PartnerPolicyChangeResponse.OutcomeValue.Referred : PartnerPolicyChangeResponse.OutcomeValue.Applied, PolicyNumber = policy.PolicyNumber, JobId = created.JobId,
                VersionNo = quote.VersionNo, EffectiveAt = effectiveAt, PremiumChange = servicing?.PremiumChange ?? quote.Premium, TaxChange = servicing?.TaxChange ?? quote.Taxes, TotalChange = total,
                AdditionalDue = servicing?.AdditionalDue, RefundDue = servicing?.RefundDue, Reasons = reasons, DryRun = context.DryRun,
            };
            if (refer)
            {
                var ticket = second.TicketId ?? await portal.RaiseTicketAsync(
                    "partner.change.refer", new { policyId = policy.PolicyId.Value, jobId = created.JobId.Value, producerCode = policy.ProducerCode }, cancellationToken).ConfigureAwait(false);
                return response with { TicketId = ticket };
            }

            if (!context.DryRun)
            {
                await portal.Service<IPolicyJobService>().BindAsync(
                    new PolicyApi.JobBindRequest { JobId = created.JobId, VersionNo = quote.VersionNo, PaymentPlanOption = current.Term?.PaymentPlanRef ?? string.Empty, Confirmation = true },
                    portal.Step("bind"), cancellationToken).ConfigureAwait(false);
            }

            return response;
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }
}

internal sealed class ChangePartnerPolicyAuditor : ICommandAuditor<ChangePartnerPolicy, PartnerPolicyChangeResponse>
{
    public CommandAuditFacts Describe(ChangePartnerPolicy command, Result<PartnerPolicyChangeResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("policyNumber", command.PolicyNumber) };
}

// ---- chn.PartnerPolicy.requestCancellation ---------------------------------------------------------------------------------------

internal sealed record RequestPartnerCancellation(string PolicyNumber, PartnerPolicyRequestCancellationRequest Request) : ICommand<PartnerPolicyRequestCancellationResponse>;

internal sealed class RequestPartnerCancellationValidator : AbstractValidator<RequestPartnerCancellation>
{
    public RequestPartnerCancellationValidator()
    {
        RuleFor(c => c.PolicyNumber).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.ReasonCode).NotEmpty().Matches("^[A-Z][A-Z0-9_]{0,63}$");
    }
}

/// <summary>
/// A request to cancel a policy of the partner book (matrix <c>policy.cancel</c> on the partner channel). It never cancels: staff are given a ticket
/// and act on it (the same path as the customer's request). DENY refuses; ALLOW and REFER both raise the request.
/// TODO(hardening): call pol.Cancellation.create / wrk.Request.submit in-process once POL and WRK expose them to CHN.
/// </summary>
internal sealed class RequestPartnerCancellationHandler(PartnerServicing partner, RequestContext context) : ICommandHandler<RequestPartnerCancellation, PartnerPolicyRequestCancellationResponse>
{
    public async Task<Result<PartnerPolicyRequestCancellationResponse>> HandleAsync(RequestPartnerCancellation command, CancellationToken cancellationToken)
    {
        if (!PartnerServicing.TryPolicyNumber(command.PolicyNumber, out var number)
            || await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await partner.Partners.FindPolicyAsync(caller, number, cancellationToken).ConfigureAwait(false) is not { } policy)
        {
            return PortalServicing.NotFound();
        }

        var objectRef = JsonSerializer.SerializeToElement(new { policyNumber = policy.PolicyNumber.Value });
        var answer = await partner.EvaluateAsync("policy.cancel", null, objectRef, true, cancellationToken).ConfigureAwait(false);
        if (answer.Decision.Outcome == MatrixOutcomes.Deny)
        {
            return PortalServicing.NotPermitted();
        }

        var ticket = answer.TicketId ?? await partner.Portal.RaiseTicketAsync(
            "partner.cancellation.request",
            new { policyId = policy.PolicyId.Value, producerCode = policy.ProducerCode, effectiveDate = command.Request.EffectiveDate?.ToString(), reasonCode = command.Request.ReasonCode.ToString() },
            cancellationToken).ConfigureAwait(false);
        return new PartnerPolicyRequestCancellationResponse
        {
            PolicyNumber = policy.PolicyNumber, Outcome = PartnerPolicyRequestCancellationResponse.OutcomeValue.Requested, TicketId = ticket, DryRun = context.DryRun,
        };
    }
}

internal sealed class RequestPartnerCancellationAuditor : ICommandAuditor<RequestPartnerCancellation, PartnerPolicyRequestCancellationResponse>
{
    public CommandAuditFacts Describe(RequestPartnerCancellation command, Result<PartnerPolicyRequestCancellationResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("policyNumber", command.PolicyNumber) };
}

// ---- chn.PartnerDocument.upload --------------------------------------------------------------------------------------------------

internal sealed record UploadPartnerDocument(PartnerDocumentUploadRequest Request) : ICommand<PartnerDocumentUploadResponse>;

internal sealed class UploadPartnerDocumentValidator : AbstractValidator<UploadPartnerDocument>
{
    private static readonly string[] ContentTypes = ["application/pdf", "image/jpeg", "image/png", "image/tiff"];

    public UploadPartnerDocumentValidator()
    {
        RuleFor(c => c.Request.Files).NotEmpty().Must(f => f.Count <= 5).WithMessage("Send 1-5 files.");
        RuleForEach(c => c.Request.Files).ChildRules(file =>
        {
            file.RuleFor(f => f.FileName).NotEmpty().MaximumLength(200);
            file.RuleFor(f => f.ContentType).Must(t => ContentTypes.Contains(t, StringComparer.OrdinalIgnoreCase)).WithMessage("Send a PDF, JPEG, PNG or TIFF file.");
            file.RuleFor(f => f.Content).NotEmpty().MaximumLength(8_000_000);
        });
        RuleFor(c => c.Request.DocumentClass).Must(c => c is null || System.Text.RegularExpressions.Regex.IsMatch(c.ToString(), "^[A-Z][A-Z0-9_]{0,63}$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(2)));
    }
}

/// <summary>
/// A partner sends documents for a policy of its book. The files go to WRK as an inbound envelope on the partner channel, linked to the policy, where
/// the malware scan and the triage run; nothing is shown to a customer from here.
/// </summary>
internal sealed class UploadPartnerDocumentHandler(PartnerServicing partner) : ICommandHandler<UploadPartnerDocument, PartnerDocumentUploadResponse>
{
    public async Task<Result<PartnerDocumentUploadResponse>> HandleAsync(UploadPartnerDocument command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await partner.Partners.FindPolicyAsync(caller, request.PolicyNumber, cancellationToken).ConfigureAwait(false) is not { } policy)
        {
            return PortalServicing.NotFound();
        }

        try
        {
            var submit = new InboundDocumentSubmitRequest
            {
                Files = JsonSerializer.SerializeToElement(request.Files.Select(f => new { fileName = f.FileName, contentType = f.ContentType, content = f.Content })),
                Channel = JsonSerializer.SerializeToElement(PartnerServicing.JobChannel),
                Sender = JsonSerializer.SerializeToElement(new { partnerId = caller.PartnerId, clientId = caller.ClientId, producerCode = policy.ProducerCode }),
                EnvelopeMetadata = JsonSerializer.SerializeToElement(new { source = "partner-api" }),
                SuggestedClass = request.DocumentClass is { } c ? JsonSerializer.SerializeToElement(c.ToString()) : null,
                Link = JsonSerializer.SerializeToElement("POL/Policy/" + policy.PolicyId.Value.ToString("D")),
            };
            var result = await partner.Portal.Service<IWorkInboundDocumentService>().SubmitAsync(submit, partner.Portal.Step("upload"), cancellationToken).ConfigureAwait(false);
            return new PartnerDocumentUploadResponse
            {
                EnvelopeId = result.EnvelopeId ?? Guid.Empty, DocumentIds = [.. result.DocumentIds ?? []], Status = PartnerDocumentUploadResponse.StatusValue.Received,
            };
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }
}

internal sealed class UploadPartnerDocumentAuditor : ICommandAuditor<UploadPartnerDocument, PartnerDocumentUploadResponse>
{
    public CommandAuditFacts Describe(UploadPartnerDocument command, Result<PartnerDocumentUploadResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("policyNumber", command.Request.PolicyNumber.Value) };
}
