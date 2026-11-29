using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Underwriting.Contracts.Api;
using CoreIns.Modules.Underwriting.Contracts.Events;
using CoreIns.Modules.Underwriting.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Rules;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Paging;
using FluentValidation;

namespace CoreIns.Modules.Underwriting.Commands;

/// <summary><c>uw.DisclosureFinding.record</c>: a non-disclosure or aggravation finding on a term or a claim (REQ-UW-270).</summary>
internal sealed record RecordDisclosureFinding(DisclosureFindingRecordRequest Request) : ICommand<DisclosureFindingRecordResponse>;

/// <summary><c>uw.DisclosureFinding.decide</c>: the decision on a finding and its consequence (REQ-UW-271..274).</summary>
internal sealed record DecideDisclosureFinding(DisclosureFindingDecideRequest Request) : ICommand<DisclosureFindingDecideResponse>;

internal sealed class RecordDisclosureFindingValidator : AbstractValidator<RecordDisclosureFinding>
{
    public RecordDisclosureFindingValidator()
    {
        RuleFor(c => c.Request.Kind).IsInEnum();
        RuleFor(c => c.Request.Evidence).NotEmpty().Must(e => !string.IsNullOrWhiteSpace(e)).MaximumLength(4000);
        RuleFor(c => c.Request).Must(r => (r.TermRef is { } t && t != Guid.Empty) != (r.ClaimRef is { } c && c != Guid.Empty) && (r.TermRef is null || r.ClaimRef is null))
            .WithMessage("Give exactly one of termRef or claimRef.");
    }
}

internal sealed class DecideDisclosureFindingValidator : AbstractValidator<DecideDisclosureFinding>
{
    public DecideDisclosureFindingValidator()
    {
        RuleFor(c => c.Request.FindingId).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.Decision).IsInEnum();
        RuleFor(c => c.Request.Reason).NotEmpty().Must(r => !string.IsNullOrWhiteSpace(r)).MaximumLength(2000).WithErrorCode("REASON");
        RuleFor(c => c.Request).Custom((r, context) =>
        {
            var reduction = r.Decision == DisclosureFindingDecideRequest.DecisionValue.ProportionalReduction;
            if (reduction)
            {
                if (r.PremiumCharged is not > 0m || r.PremiumDue is not > 0m || r.PremiumDue < r.PremiumCharged)
                {
                    context.AddFailure("premiumDue", "A proportional reduction needs premiumCharged above zero and premiumDue at least premiumCharged.");
                }
            }
            else if (r.PremiumCharged is not null || r.PremiumDue is not null)
            {
                context.AddFailure("premiumCharged", "premiumCharged and premiumDue apply only to PROPORTIONAL_REDUCTION.");
            }
        });
    }
}

/// <summary>Shared steps of the finding commands and reads.</summary>
internal sealed class DisclosureFindingSupport(DisclosureFindingStore store, RequestContext context, ILegalEntityDirectory legalEntities, IEventPublisher events)
{
    public DisclosureFindingStore Store => store;

    public string Me => context.Actor.ToString();

    public Guid LegalEntity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity.")).Value;

    public DomainError? RequireHuman(string what) =>
        context.Actor.Kind == ActorKind.User ? null : DomainError.Of(ModuleCode.UW, "HUMAN-DECISION-REQUIRED", $"Only a person may {what}.");

    public static DomainError NotFound(Guid id) => DomainError.Of(ModuleCode.UW, "FINDING-NOT-FOUND", $"Disclosure finding {id:D} was not found.");

    public static string Decision(DisclosureFindingDecideRequest.DecisionValue d) => d switch
    {
        DisclosureFindingDecideRequest.DecisionValue.NoAction => "NO_ACTION",
        DisclosureFindingDecideRequest.DecisionValue.PremiumAdjustment => "PREMIUM_ADJUSTMENT",
        DisclosureFindingDecideRequest.DecisionValue.ProportionalReduction => "PROPORTIONAL_REDUCTION",
        _ => "RESCIND_COVER",
    };

    /// <summary>The proportion of the claim that stays payable: premium charged over the premium the true facts would have earned, six decimals.</summary>
    public static decimal ReductionFactor(decimal charged, decimal due) =>
        DecimalRounding.RoundTo(charged / due, 6, DecimalRounding.DefaultMoneyMode);

    public static JsonElement View(DisclosureFindingRecord r) => JsonSerializer.SerializeToElement(new
    {
        id = r.FindingId,
        kind = r.Kind,
        termRef = r.TermId,
        claimRef = r.ClaimId,
        evidence = r.Evidence,
        status = r.Status,
        decision = r.Decision,
        decisionReason = r.DecisionReason,
        premiumCharged = r.PremiumCharged?.ToString("0.00", CultureInfo.InvariantCulture),
        premiumDue = r.PremiumDue?.ToString("0.00", CultureInfo.InvariantCulture),
        recordedBy = r.RecordedBy,
        recordedAt = DateTime.SpecifyKind(r.RecordedAt, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture),
        decidedBy = r.DecidedBy,
        decidedAt = r.DecidedAt is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture) : null,
        recordVersion = r.RecordVersion,
    }, SharedKernelJson.Options);

    public void PublishDecided(DisclosureFindingRecord r)
    {
        // TODO(hardening): the event is keyed by policy term; a finding on a claim alone has none, so it publishes nothing until CLM gives the term.
        if (r.TermId is not { } term)
        {
            return;
        }

        events.Publish(new OutgoingEvent(
            EventDescriptor.From(DisclosureFindingDecidedV1.Descriptor), "PolicyTerm", term.ToString("D"),
            new DisclosureFindingDecidedV1
            {
                FindingId = r.FindingId,
                Kind = r.Kind == "NON_DISCLOSURE" ? DisclosureFindingDecidedV1.KindValue.NonDisclosure : DisclosureFindingDecidedV1.KindValue.Aggravation,
                Decision = r.Decision!,
            },
            BusinessKeys.Empty.With("policyTermId", term.ToString("D")).With("findingId", r.FindingId.ToString("D"))));
    }
}

internal sealed class RecordDisclosureFindingHandler(DisclosureFindingSupport support) : ICommandHandler<RecordDisclosureFinding, DisclosureFindingRecordResponse>
{
    public async Task<Result<DisclosureFindingRecordResponse>> HandleAsync(RecordDisclosureFinding command, CancellationToken cancellationToken)
    {
        if (support.RequireHuman("record a disclosure finding") is { } notHuman)
        {
            return notHuman;
        }

        var r = command.Request;
        var row = await support.Store.InsertAsync(
            support.LegalEntity, r.Kind == DisclosureFindingRecordRequest.KindValue.NonDisclosure ? "NON_DISCLOSURE" : "AGGRAVATION", r.TermRef, r.ClaimRef,
            r.Evidence.Trim(), support.Me, cancellationToken).ConfigureAwait(false);
        return new DisclosureFindingRecordResponse { Finding = DisclosureFindingSupport.View(row) };
    }
}

internal sealed class DecideDisclosureFindingHandler(DisclosureFindingSupport support) : ICommandHandler<DecideDisclosureFinding, DisclosureFindingDecideResponse>
{
    public async Task<Result<DisclosureFindingDecideResponse>> HandleAsync(DecideDisclosureFinding command, CancellationToken cancellationToken)
    {
        if (support.RequireHuman("decide a disclosure finding") is { } notHuman)
        {
            return notHuman;
        }

        var r = command.Request;
        if (await support.Store.GetAsync(support.LegalEntity, r.FindingId, forUpdate: true, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return DisclosureFindingSupport.NotFound(r.FindingId);
        }

        if (row.Status != "Recorded")
        {
            return DomainError.Of(ModuleCode.UW, "FINDING-STATE", "The finding has been decided already.");
        }

        if (r.RecordVersion is { } expected && expected != row.RecordVersion)
        {
            return new DomainError(ErrorCode.For(ModuleCode.UW, "STALE"), "The finding changed since it was read; reload it and try again.");
        }

        var decision = DisclosureFindingSupport.Decision(r.Decision);
        decimal? factor = decision == "PROPORTIONAL_REDUCTION" ? DisclosureFindingSupport.ReductionFactor(r.PremiumCharged!.Value, r.PremiumDue!.Value) : null;
        var decided = await support.Store.DecideAsync(row.FindingId, decision, r.Reason.Trim(), r.PremiumCharged, r.PremiumDue, factor, support.Me, cancellationToken).ConfigureAwait(false);
        support.PublishDecided(decided);
        return new DisclosureFindingDecideResponse { Finding = DisclosureFindingSupport.View(decided), ReductionFactor = decided.ReductionFactor };
    }
}

/// <summary>Finding reads: <c>uw.DisclosureFinding.get</c> and <c>uw.DisclosureFinding.list</c>.</summary>
internal sealed class DisclosureFindingQueries(DisclosureFindingSupport support)
{
    public async Task<Result<DisclosureFindingGetResponse>> GetAsync(string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var findingId))
        {
            return DomainError.Of(ModuleCode.UW, "VALIDATION", "The finding id must be a uuid.");
        }

        return await support.Store.GetAsync(support.LegalEntity, findingId, forUpdate: false, cancellationToken).ConfigureAwait(false) is { } row
            ? new DisclosureFindingGetResponse { Finding = DisclosureFindingSupport.View(row), ReductionFactor = row.ReductionFactor }
            : DisclosureFindingSupport.NotFound(findingId);
    }

    public async Task<Result<DisclosureFindingListPage>> ListAsync(
        string? termRef, string? claimRef, string? status, string? kind, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        Guid? term = null, claim = null;
        if (termRef is not null)
        {
            if (!Guid.TryParse(termRef, out var t))
            {
                return DomainError.Of(ModuleCode.UW, "VALIDATION", "termRef must be a uuid.");
            }

            term = t;
        }

        if (claimRef is not null)
        {
            if (!Guid.TryParse(claimRef, out var c))
            {
                return DomainError.Of(ModuleCode.UW, "VALIDATION", "claimRef must be a uuid.");
            }

            claim = c;
        }

        if ((status is not null and not ("Recorded" or "Decided")) || (kind is not null and not ("NON_DISCLOSURE" or "AGGRAVATION")))
        {
            return DomainError.Of(ModuleCode.UW, "VALIDATION", "status must be Recorded or Decided; kind NON_DISCLOSURE or AGGRAVATION.");
        }

        (DateTime, Guid)? after = null;
        if (!KeysetPaging.TryTake(limit, 50, out var size) || !KeysetPaging.TryDecode(cursor, 2, out var parts))
        {
            return DomainError.Of(ModuleCode.UW, "VALIDATION", "cursor is malformed or limit is outside 1..200.");
        }

        if (parts is not null)
        {
            if (!KeysetPaging.TryLong(parts[0], out var ticks) || ticks <= 0 || ticks > DateTime.MaxValue.Ticks || !Guid.TryParseExact(parts[1], "D", out var last))
            {
                return DomainError.Of(ModuleCode.UW, "VALIDATION", "cursor is malformed or limit is outside 1..200.");
            }

            after = (new DateTime(ticks, DateTimeKind.Utc), last);
        }

        var rows = await support.Store.ListAsync(support.LegalEntity, new DisclosureFindingFilter(term, claim, status, kind), after, size + 1, cancellationToken).ConfigureAwait(false);
        var (page, next) = KeysetPaging.Slice(rows, size, l => KeysetPaging.Encode(KeysetPaging.Part(DateTime.SpecifyKind(l.RecordedAt, DateTimeKind.Utc).Ticks), KeysetPaging.Part(l.FindingId)));
        return new DisclosureFindingListPage
        {
            Items = [.. page.Select(f => new DisclosureFindingListItem { Finding = DisclosureFindingSupport.View(f), ReductionFactor = f.ReductionFactor })],
            NextCursor = next,
            Limit = size,
        };
    }
}

/// <summary>Audit facts of the finding commands.</summary>
internal sealed class DisclosureFindingAuditor<TCommand, TResult> : ICommandAuditor<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public CommandAuditFacts Describe(TCommand command, Result<TResult>? result)
    {
        Guid? id = command is DecideDisclosureFinding d ? d.Request.FindingId : null;
        if (result is { IsSuccess: true } ok && ok.Value is DisclosureFindingRecordResponse rec && rec.Finding.TryGetProperty("id", out var p) && p.TryGetGuid(out var known))
        {
            id = known;
        }

        var (action, reason) = command is DecideDisclosureFinding dd
            ? (DisclosureFindingSupport.Decision(dd.Request.Decision), dd.Request.Reason)
            : ("RECORD", (string?)null);
        return new CommandAuditFacts
        {
            ObjectRef = id is { } oid ? new ObjectRef(ModuleCode.UW, "DisclosureFinding", oid.ToString("D")) : null,
            BusinessKeys = id is { } key ? BusinessKeys.Empty.With("findingId", key.ToString("D")) : BusinessKeys.Empty,
            Changes = Platform.Audit.AuditDiff.Compute(new { }, new { action, reason }),
        };
    }
}
