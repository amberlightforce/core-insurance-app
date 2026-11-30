using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Underwriting.Contracts.Api;
using CoreIns.Modules.Underwriting.Contracts.Events;
using CoreIns.Modules.Underwriting.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using FluentValidation;

namespace CoreIns.Modules.Underwriting.Commands;

/// <summary><c>uw.Inspection.order</c>: an inspection of the risk of a job (REQ-UW-200..207).</summary>
internal sealed record OrderInspection(InspectionOrderRequest Request) : ICommand<InspectionOrderResponse>;

/// <summary><c>uw.Inspection.submitResult</c>: the inspector's result for an Ordered inspection.</summary>
internal sealed record SubmitInspectionResult(InspectionSubmitResultRequest Request) : ICommand<InspectionSubmitResultResponse>;

/// <summary><c>uw.Inspection.complete</c>: an underwriter accepts the submitted result (<c>InspectionCompleted</c>).</summary>
internal sealed record CompleteInspection(InspectionCompleteRequest Request) : ICommand<InspectionCompleteResponse>;

internal sealed class OrderInspectionValidator : AbstractValidator<OrderInspection>
{
    public OrderInspectionValidator()
    {
        RuleFor(c => c.Request.JobRef.Value).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.TermRef).Must(t => t is null || t != Guid.Empty);
        RuleFor(c => c.Request.InspectionType).NotEmpty().Must(t => !string.IsNullOrWhiteSpace(t)).MaximumLength(128);
        RuleFor(c => c.Request.Inspector).MaximumLength(200);
        RuleFor(c => c.Request.Instructions).MaximumLength(2000);
    }
}

internal sealed class SubmitInspectionResultValidator : AbstractValidator<SubmitInspectionResult>
{
    public SubmitInspectionResultValidator()
    {
        RuleFor(c => c.Request.InspectionId).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.ConditionRatingCode).NotEmpty().Must(t => !string.IsNullOrWhiteSpace(t)).MaximumLength(128);
        RuleFor(c => c.Request.ResultRef).NotEmpty().Must(t => !string.IsNullOrWhiteSpace(t)).MaximumLength(500);
        RuleFor(c => c.Request.Findings).MaximumLength(4000);
    }
}

internal sealed class CompleteInspectionValidator : AbstractValidator<CompleteInspection>
{
    public CompleteInspectionValidator()
    {
        RuleFor(c => c.Request.InspectionId).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.Note).MaximumLength(1000);
    }
}

/// <summary>Shared steps of the inspection commands and reads: the legal entity, the JSON view and the completed event.</summary>
internal sealed class InspectionSupport(InspectionStore store, RequestContext context, ILegalEntityDirectory legalEntities, IEventPublisher events)
{
    public const string Ordered = "Ordered";
    public const string ResultSubmitted = "ResultSubmitted";
    public const string Completed = "Completed";

    public InspectionStore Store => store;

    public string Me => context.Actor.ToString();

    public Guid LegalEntity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity.")).Value;

    public DomainError? RequireHuman(string what) =>
        context.Actor.Kind == ActorKind.User ? null : DomainError.Of(ModuleCode.UW, "HUMAN-DECISION-REQUIRED", $"Only a person may {what}.");

    public static DomainError NotFound(Guid id) => DomainError.Of(ModuleCode.UW, "INSPECTION-NOT-FOUND", $"Inspection {id:D} was not found.");

    public static DomainError State(string message) => DomainError.Of(ModuleCode.UW, "STATE", message);

    public void PublishCompleted(InspectionRecord r) =>
        events.Publish(new OutgoingEvent(
            EventDescriptor.From(InspectionCompletedV1.Descriptor), "Job", r.JobId.ToString("D"),
            new InspectionCompletedV1
            {
                InspectionId = r.InspectionId,
                JobId = new JobId(r.JobId),
                TermId = r.TermId is { } t ? new PolicyTermId(t) : null,
                ConditionRatingCode = r.ConditionRatingCode!,
                ResultRef = r.ResultRef!,
            },
            BusinessKeys.Empty.With("jobId", r.JobId.ToString("D")).With("inspectionId", r.InspectionId.ToString("D"))));

    public static JsonElement View(InspectionRecord r) => JsonSerializer.SerializeToElement(new
    {
        id = r.InspectionId,
        jobRef = r.JobId,
        termRef = r.TermId,
        inspectionType = r.InspectionType,
        inspector = r.Inspector,
        scheduledDate = Day(r.ScheduledDate),
        instructions = r.Instructions,
        status = r.Status,
        conditionRatingCode = r.ConditionRatingCode,
        resultRef = r.ResultRef,
        findings = r.Findings,
        inspectedOn = Day(r.InspectedOn),
        resultSubmittedAt = Iso(r.ResultSubmittedAt),
        resultSubmittedBy = r.ResultSubmittedBy,
        completedAt = Iso(r.CompletedAt),
        completedBy = r.CompletedBy,
        completionNote = r.CompletionNote,
        orderedAt = Iso(r.OrderedAt),
        orderedBy = r.OrderedBy,
        recordVersion = r.RecordVersion,
    }, SharedKernelJson.Options);

    private static string? Day(DateTime? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Iso(DateTime? utc) => utc is { } d ? DateTime.SpecifyKind(d, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture) : null;
}

internal sealed class OrderInspectionHandler(InspectionSupport support) : ICommandHandler<OrderInspection, InspectionOrderResponse>
{
    public async Task<Result<InspectionOrderResponse>> HandleAsync(OrderInspection command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        // TODO(hardening): check that the job (and term) exists and belongs to the legal entity through POL; today the reference is taken as given.
        var row = new InspectionRecord
        {
            InspectionId = Guid.CreateVersion7(),
            LegalEntityId = support.LegalEntity,
            JobId = r.JobRef.Value,
            TermId = r.TermRef,
            InspectionType = r.InspectionType.Trim().ToUpperInvariant(),
            Inspector = string.IsNullOrWhiteSpace(r.Inspector) ? null : r.Inspector.Trim(),
            Instructions = string.IsNullOrWhiteSpace(r.Instructions) ? null : r.Instructions.Trim(),
            OrderedAt = support.Store.Now,
            OrderedBy = support.Me,
        };
        await support.Store.InsertAsync(row, r.ScheduledDate?.Value, cancellationToken).ConfigureAwait(false);
        var stored = (await support.Store.GetAsync(row.LegalEntityId, row.InspectionId, forUpdate: false, cancellationToken).ConfigureAwait(false))!;
        return new InspectionOrderResponse { Inspection = InspectionSupport.View(stored) };
    }
}

internal sealed class SubmitInspectionResultHandler(InspectionSupport support) : ICommandHandler<SubmitInspectionResult, InspectionSubmitResultResponse>
{
    public async Task<Result<InspectionSubmitResultResponse>> HandleAsync(SubmitInspectionResult command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        if (await support.Store.GetAsync(support.LegalEntity, r.InspectionId, forUpdate: true, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return InspectionSupport.NotFound(r.InspectionId);
        }

        if (row.Status != InspectionSupport.Ordered)
        {
            return InspectionSupport.State($"A result is submitted for an Ordered inspection; this one is {row.Status}.");
        }

        await support.Store.SubmitResultAsync(
            row.InspectionId, r.ConditionRatingCode.Trim().ToUpperInvariant(), r.ResultRef.Trim(), string.IsNullOrWhiteSpace(r.Findings) ? null : r.Findings.Trim(),
            r.InspectedOn?.Value ?? support.Store.Today, support.Me, cancellationToken).ConfigureAwait(false);
        var stored = (await support.Store.GetAsync(row.LegalEntityId, row.InspectionId, forUpdate: false, cancellationToken).ConfigureAwait(false))!;
        return new InspectionSubmitResultResponse { Inspection = InspectionSupport.View(stored) };
    }
}

internal sealed class CompleteInspectionHandler(InspectionSupport support) : ICommandHandler<CompleteInspection, InspectionCompleteResponse>
{
    public async Task<Result<InspectionCompleteResponse>> HandleAsync(CompleteInspection command, CancellationToken cancellationToken)
    {
        if (support.RequireHuman("complete an inspection") is { } notHuman)
        {
            return notHuman;
        }

        var r = command.Request;
        if (await support.Store.GetAsync(support.LegalEntity, r.InspectionId, forUpdate: true, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return InspectionSupport.NotFound(r.InspectionId);
        }

        if (row.Status != InspectionSupport.ResultSubmitted)
        {
            return InspectionSupport.State($"An inspection is completed once its result is submitted; this one is {row.Status}.");
        }

        await support.Store.CompleteAsync(row.InspectionId, support.Me, string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim(), cancellationToken).ConfigureAwait(false);
        var stored = (await support.Store.GetAsync(row.LegalEntityId, row.InspectionId, forUpdate: false, cancellationToken).ConfigureAwait(false))!;
        support.PublishCompleted(stored);
        return new InspectionCompleteResponse { Inspection = InspectionSupport.View(stored) };
    }
}

/// <summary>Audit facts of the inspection commands: the inspection and the action.</summary>
internal sealed class InspectionAuditor<TCommand, TResult> : ICommandAuditor<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public CommandAuditFacts Describe(TCommand command, Result<TResult>? result)
    {
        Guid? id = command switch
        {
            SubmitInspectionResult c => c.Request.InspectionId,
            CompleteInspection c => c.Request.InspectionId,
            _ => null,
        };
        JsonElement? view = result is { IsSuccess: true } ok ? ok.Value switch { InspectionOrderResponse r => r.Inspection, _ => null } : null;
        if (view is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty("id", out var p) && p.TryGetGuid(out var known))
        {
            id = known;
        }

        var action = command switch
        {
            OrderInspection => "ORDER",
            SubmitInspectionResult => "SUBMIT_RESULT",
            _ => "COMPLETE",
        };
        return new CommandAuditFacts
        {
            ObjectRef = id is { } oid ? new ObjectRef(ModuleCode.UW, "Inspection", oid.ToString("D")) : null,
            BusinessKeys = id is { } key ? BusinessKeys.Empty.With("inspectionId", key.ToString("D")) : BusinessKeys.Empty,
            Changes = Platform.Audit.AuditDiff.Compute(new { }, new { action }),
        };
    }
}
