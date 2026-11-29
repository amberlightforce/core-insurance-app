using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoreIns.Modules.Underwriting.Contracts.Api;
using CoreIns.Modules.Underwriting.Contracts.Events;
using CoreIns.Modules.Underwriting.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using FluentValidation;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Underwriting.Commands;

/// <summary><c>uw.RenewalDirection.set</c>: renew, renew with conditions or non-renew one policy term (REQ-UW-260..267).</summary>
internal sealed record SetRenewalDirection(RenewalDirectionSetRequest Request) : ICommand<RenewalDirectionSetResponse>;

/// <summary><c>uw.RenewalDirection.bulkSet</c>: the same direction for many terms; each term succeeds or fails on its own.</summary>
internal sealed record BulkSetRenewalDirection(RenewalDirectionBulkSetRequest Request) : ICommand<RenewalDirectionBulkSetResponse>;

internal static partial class RenewalInput
{
    public const string Renew = "RENEW";
    public const string RenewWithConditions = "RENEW_WITH_CONDITIONS";
    public const string NonRenew = "NON_RENEW";

    [GeneratedRegex("^[A-Z][A-Z0-9_-]{1,63}$", RegexOptions.CultureInvariant)]
    public static partial Regex CodePattern();

    public static string Direction(RenewalDirectionSetRequest.DirectionValue d) => d switch
    {
        RenewalDirectionSetRequest.DirectionValue.Renew => Renew,
        RenewalDirectionSetRequest.DirectionValue.RenewWithConditions => RenewWithConditions,
        _ => NonRenew,
    };

    public static string Direction(RenewalDirectionBulkSetRequest.DirectionValue d) => d switch
    {
        RenewalDirectionBulkSetRequest.DirectionValue.Renew => Renew,
        RenewalDirectionBulkSetRequest.DirectionValue.RenewWithConditions => RenewWithConditions,
        _ => NonRenew,
    };

    /// <summary>The shape rules of a direction: conditions only with RENEW_WITH_CONDITIONS, a reason with it and with NON_RENEW. Null when fine.</summary>
    public static string? Shape(string direction, IReadOnlyList<RenewalChange>? changes, string? reasonCode, string? reason)
    {
        var count = changes?.Count ?? 0;
        if (direction == RenewWithConditions && count == 0)
        {
            return "RENEW_WITH_CONDITIONS needs at least one change.";
        }

        if (direction != RenewWithConditions && count > 0)
        {
            return "changes are only allowed with RENEW_WITH_CONDITIONS.";
        }

        if (changes is not null && (changes.Select(c => c.Code).Distinct(StringComparer.Ordinal).Count() != count || changes.Any(c => !CodePattern().IsMatch(c.Code))))
        {
            return "Each change needs a distinct upper-case code.";
        }

        if (direction != Renew && (string.IsNullOrWhiteSpace(reasonCode) || string.IsNullOrWhiteSpace(reason)))
        {
            return "reasonCode and reason are required unless the direction is RENEW.";
        }

        if (!string.IsNullOrEmpty(reasonCode) && !CodePattern().IsMatch(reasonCode))
        {
            return "reasonCode must be an upper-case code.";
        }

        return null;
    }
}

internal sealed class SetRenewalDirectionValidator : AbstractValidator<SetRenewalDirection>
{
    public SetRenewalDirectionValidator()
    {
        RuleFor(c => c.Request.TermRef).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.Direction).IsInEnum();
        RuleFor(c => c.Request).Custom((r, context) =>
        {
            if (RenewalInput.Shape(RenewalInput.Direction(r.Direction), r.Changes, r.ReasonCode, r.Reason) is { } problem)
            {
                context.AddFailure("direction", problem);
            }
        });
    }
}

internal sealed class BulkSetRenewalDirectionValidator : AbstractValidator<BulkSetRenewalDirection>
{
    public BulkSetRenewalDirectionValidator()
    {
        RuleFor(c => c.Request.Terms).NotEmpty().Must(t => t.Count <= 500).WithMessage("At most 500 terms per request.");
        RuleFor(c => c.Request.Terms).Must(t => t.Select(x => x.TermRef).Distinct().Count() == t.Count && t.All(x => x.TermRef != Guid.Empty)).WithMessage("Terms must be distinct uuids.");
        RuleFor(c => c.Request.Direction).IsInEnum();
        RuleFor(c => c.Request).Custom((r, context) =>
        {
            if (RenewalInput.Shape(RenewalInput.Direction(r.Direction), r.Changes, r.ReasonCode, r.Reason) is { } problem)
            {
                context.AddFailure("direction", problem);
            }
        });
    }
}

/// <summary>Shared steps of the direction commands: the legal entity, notice deadline, the JSON view and the event.</summary>
internal sealed class RenewalDirectionSupport(
    RenewalDirectionStore store, RequestContext context, ILegalEntityDirectory legalEntities, IEventPublisher events, IOptions<UnderwritingOptions> options, IClock clock)
{
    public RenewalDirectionStore Store => store;

    public string Me => context.Actor.ToString();

    public Guid LegalEntity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity.")).Value;

    public DateOnly Today => clock.Now.ToBusinessDate(legalEntities.TimeZoneOf(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."))).Value;

    public DomainError? RequireHuman() =>
        context.Actor.Kind == ActorKind.User ? null : DomainError.Of(ModuleCode.UW, "HUMAN-DECISION-REQUIRED", "Only a person may set a renewal direction.");

    public static DomainError NotFound(Guid termId) => DomainError.Of(ModuleCode.UW, "RENEWAL-DIRECTION-NOT-FOUND", $"No renewal direction is set for term {termId:D}.");

    /// <summary>A non-renewal needs notice: the last day to give it is <c>NonRenewalNoticeDays</c> before the term ends.</summary>
    public bool NoticeDeadlinePassed(DateOnly? termEnd) => termEnd is { } end && Today > end.AddDays(-options.Value.NonRenewalNoticeDays);

    public static JsonElement View(RenewalDirectionRecord r) => JsonSerializer.SerializeToElement(new
    {
        termRef = r.TermId,
        direction = r.Direction,
        reasonCode = r.ReasonCode,
        reason = r.Reason,
        changes = JsonSerializer.Deserialize<JsonElement>(r.Changes),
        termEndDate = r.TermEndDate is { } end ? DateOnly.FromDateTime(end).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
        lateNoticeAcknowledged = r.LateNoticeAcknowledged,
        setBy = r.SetBy,
        setAt = DateTime.SpecifyKind(r.SetAt, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture),
        recordVersion = r.RecordVersion,
    }, SharedKernelJson.Options);

    /// <summary>Applies one direction to one term. A late non-renewal is refused unless acknowledged, then it carries a warning.</summary>
    public async Task<Result<(RenewalDirectionRecord Row, bool Late)>> ApplyAsync(
        Guid termId, DateOnly? termEnd, string direction, IReadOnlyList<RenewalChange>? changes, string? reasonCode, string? reason, bool acknowledge, CancellationToken cancellationToken)
    {
        var late = direction == RenewalInput.NonRenew && NoticeDeadlinePassed(termEnd);
        if (late && !acknowledge)
        {
            return DomainError.Of(
                ModuleCode.UW, "NOTICE-DEADLINE-PASSED",
                $"The notice period for a non-renewal has passed for term {termId:D}; acknowledge the late notice to set it anyway.");
        }

        var json = JsonSerializer.Serialize((changes ?? []).Select(c => new { code = c.Code, text = c.Text }), SharedKernelJson.Options);
        var row = await store.UpsertAsync(
            LegalEntity, termId, direction, string.IsNullOrWhiteSpace(reasonCode) ? null : reasonCode, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(), json, termEnd,
            late, Me, cancellationToken).ConfigureAwait(false);
        events.Publish(new OutgoingEvent(
            EventDescriptor.From(RenewalDirectionSetV1.Descriptor), "PolicyTerm", termId.ToString("D"),
            new RenewalDirectionSetV1
            {
                TermId = PolicyTermId.From(termId),
                Direction = direction,
                ReasonCode = row.ReasonCode ?? "NONE",
                ChangeCodes = [.. (changes ?? []).Select(c => c.Code)],
            },
            BusinessKeys.Empty.With("policyTermId", termId.ToString("D"))));
        return (row, late);
    }
}

internal sealed class SetRenewalDirectionHandler(RenewalDirectionSupport support) : ICommandHandler<SetRenewalDirection, RenewalDirectionSetResponse>
{
    public async Task<Result<RenewalDirectionSetResponse>> HandleAsync(SetRenewalDirection command, CancellationToken cancellationToken)
    {
        if (support.RequireHuman() is { } notHuman)
        {
            return notHuman;
        }

        var r = command.Request;
        var result = await support.ApplyAsync(
            r.TermRef, r.TermEndDate?.Value, RenewalInput.Direction(r.Direction), r.Changes, r.ReasonCode, r.Reason, r.AcknowledgeLateNotice == true, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error!;
        }

        return new RenewalDirectionSetResponse
        {
            Direction = RenewalDirectionSupport.View(result.Value.Row),
            Warnings = result.Value.Late ? ["UW-WARN-NOTICE-DEADLINE-PASSED"] : null,
        };
    }
}

internal sealed class BulkSetRenewalDirectionHandler(RenewalDirectionSupport support) : ICommandHandler<BulkSetRenewalDirection, RenewalDirectionBulkSetResponse>
{
    public async Task<Result<RenewalDirectionBulkSetResponse>> HandleAsync(BulkSetRenewalDirection command, CancellationToken cancellationToken)
    {
        if (support.RequireHuman() is { } notHuman)
        {
            return notHuman;
        }

        var r = command.Request;
        var direction = RenewalInput.Direction(r.Direction);
        var items = new List<RenewalDirectionBulkItem>();
        foreach (var target in r.Terms)
        {
            var result = await support.ApplyAsync(
                target.TermRef, target.TermEndDate?.Value, direction, r.Changes, r.ReasonCode, r.Reason, r.AcknowledgeLateNotice == true, cancellationToken).ConfigureAwait(false);
            items.Add(result.IsSuccess
                ? new RenewalDirectionBulkItem { TermRef = target.TermRef, Outcome = RenewalDirectionBulkItem.OutcomeValue.Set, Direction = RenewalDirectionSupport.View(result.Value.Row) }
                : new RenewalDirectionBulkItem
                {
                    TermRef = target.TermRef, Outcome = RenewalDirectionBulkItem.OutcomeValue.Rejected, ErrorCode = result.Error!.Code.ToString(), Message = result.Error.Detail,
                });
        }

        return new RenewalDirectionBulkSetResponse
        {
            Results = items,
            SetCount = items.Count(i => i.Outcome == RenewalDirectionBulkItem.OutcomeValue.Set),
            RejectedCount = items.Count(i => i.Outcome == RenewalDirectionBulkItem.OutcomeValue.Rejected),
        };
    }
}

/// <summary><c>uw.RenewalDirection.get</c>: the direction of a term, for the POL renewal job and the workbench.</summary>
internal sealed class RenewalDirectionQueries(RenewalDirectionSupport support)
{
    public async Task<Result<RenewalDirectionGetResponse>> GetAsync(string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var termId))
        {
            return DomainError.Of(ModuleCode.UW, "VALIDATION", "The term reference must be a uuid.");
        }

        return await support.Store.GetAsync(support.LegalEntity, termId, cancellationToken).ConfigureAwait(false) is { } row
            ? new RenewalDirectionGetResponse { Direction = RenewalDirectionSupport.View(row) }
            : RenewalDirectionSupport.NotFound(termId);
    }
}

/// <summary>Audit facts of the direction commands: the term(s), direction and reason.</summary>
internal sealed class RenewalDirectionAuditor<TCommand, TResult> : ICommandAuditor<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public CommandAuditFacts Describe(TCommand command, Result<TResult>? result)
    {
        Guid? term = command is SetRenewalDirection s ? s.Request.TermRef : null;
        var (direction, reason, count) = command switch
        {
            SetRenewalDirection c => (RenewalInput.Direction(c.Request.Direction), c.Request.ReasonCode, 1),
            BulkSetRenewalDirection c => (RenewalInput.Direction(c.Request.Direction), c.Request.ReasonCode, c.Request.Terms.Count),
            _ => (string.Empty, null, 0),
        };
        return new CommandAuditFacts
        {
            ObjectRef = term is { } t ? new ObjectRef(ModuleCode.UW, "PolicyTerm", t.ToString("D")) : null,
            BusinessKeys = term is { } k ? BusinessKeys.Empty.With("policyTermId", k.ToString("D")) : BusinessKeys.Empty,
            Changes = Platform.Audit.AuditDiff.Compute(new { }, new { direction, reason, terms = count }),
        };
    }
}
