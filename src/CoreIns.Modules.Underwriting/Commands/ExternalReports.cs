using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Underwriting.Contracts.Api;
using CoreIns.Modules.Underwriting.Contracts.Events;
using CoreIns.Modules.Underwriting.Domain;
using CoreIns.Modules.Underwriting.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Json;
using FluentValidation;
using Microsoft.Extensions.Configuration;

namespace CoreIns.Modules.Underwriting.Commands;

/// <summary><c>uw.ExternalReport.order</c>: order an external report from a provider, on the customer's recorded consent (REQ-UW-009, -185..199).</summary>
internal sealed record OrderExternalReport(ExternalReportOrderRequest Request) : ICommand<ExternalReportOrderResponse>;

/// <summary><c>uw.ExternalReport.reorder</c>: order a Failed report again, once.</summary>
internal sealed record ReorderExternalReport(ExternalReportReorderRequest Request) : ICommand<ExternalReportReorderResponse>;

/// <summary><c>uw.ExternalReport.cancel</c>: withdraw an order that was not delivered.</summary>
internal sealed record CancelExternalReport(ExternalReportCancelRequest Request) : ICommand<ExternalReportCancelResponse>;

internal sealed class OrderExternalReportValidator : AbstractValidator<OrderExternalReport>
{
    public OrderExternalReportValidator()
    {
        RuleFor(c => c.Request.JobRef.Value).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.ReportType).NotEmpty().Must(t => !string.IsNullOrWhiteSpace(t)).MaximumLength(128);
        RuleFor(c => c.Request.SubjectRef).NotEmpty().Must(t => !string.IsNullOrWhiteSpace(t)).MaximumLength(200);
        RuleFor(c => c.Request.Provider).NotEmpty().Must(t => !string.IsNullOrWhiteSpace(t)).MaximumLength(128);
        RuleFor(c => c.Request.ConsentRef).MaximumLength(200);
    }
}

internal sealed class ReorderExternalReportValidator : AbstractValidator<ReorderExternalReport>
{
    public ReorderExternalReportValidator()
    {
        RuleFor(c => c.Request.ReportId).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.Provider).MaximumLength(128);
    }
}

internal sealed class CancelExternalReportValidator : AbstractValidator<CancelExternalReport>
{
    public CancelExternalReportValidator()
    {
        RuleFor(c => c.Request.ReportId).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.Reason).NotEmpty().Must(t => !string.IsNullOrWhiteSpace(t)).MaximumLength(1000);
    }
}

/// <summary>Shared steps of the report commands: provider lookup, the call to the provider, the JSON view and the received event.</summary>
internal sealed class ExternalReportSupport(
    ExternalReportStore store, RequestContext context, ILegalEntityDirectory legalEntities, IEventPublisher events,
    IEnumerable<IExternalReportProvider> providers, IConfiguration configuration)
{
    public ExternalReportStore Store => store;

    public string Me => context.Actor.ToString();

    public Guid LegalEntity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity.")).Value;

    public static DomainError NotFound(Guid id) => DomainError.Of(ModuleCode.UW, "REPORT-NOT-FOUND", $"External report {id:D} was not found.");

    public static DomainError State(string message) => DomainError.Of(ModuleCode.UW, "STATE", message);

    public static DomainError ConsentMissing() =>
        DomainError.Of(ModuleCode.UW, "CONSENT-MISSING", "An external report needs the reference of the customer's consent to the enquiry.");

    /// <summary>The connector for the code when it exists and is active (<c>Underwriting:ExternalReports:Providers:{CODE}:Active</c>, default true).</summary>
    public (IExternalReportProvider? Provider, DomainError? Error) Resolve(string code)
    {
        var upper = code.Trim().ToUpperInvariant();
        var provider = providers.FirstOrDefault(p => string.Equals(p.Code, upper, StringComparison.Ordinal));
        return provider is not null && configuration.GetValue($"Underwriting:ExternalReports:Providers:{upper}:Active", true)
            ? (provider, null)
            : (null, DomainError.Of(ModuleCode.UW, "PROVIDER-INACTIVE", $"The report provider {upper} is not available."));
    }

    /// <summary>Inserts the order, asks the provider and stores its answer; a Delivered or Failed answer raises <c>ExternalReportReceived</c>.</summary>
    public async Task<ExternalReportRecord> PlaceAsync(ExternalReportRecord row, IExternalReportProvider provider, CancellationToken cancellationToken)
    {
        await store.InsertAsync(row, cancellationToken).ConfigureAwait(false);
        ProviderOutcome outcome;
        try
        {
            outcome = await provider.OrderAsync(new ProviderOrder(row.ReportType, row.SubjectRef, row.ConsentRef, store.Today), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // TODO(hardening): keep the provider's error detail in a log with the trace id; the register shows a fixed text.
            outcome = ProviderOutcome.Failed("The provider call failed (" + ex.GetType().Name + ").");
        }

        switch (outcome.Kind)
        {
            case ExternalReportStatus.Delivered:
                await store.DeliverAsync(row.ReportId, outcome.Result!.Value.GetRawText(), outcome.Expiry, cancellationToken).ConfigureAwait(false);
                break;
            case ExternalReportStatus.Failed:
                await store.FailAsync(row.ReportId, outcome.FailureReason ?? "The provider failed.", cancellationToken).ConfigureAwait(false);
                break;
        }

        var stored = (await store.GetAsync(LegalEntity, row.ReportId, forUpdate: false, cancellationToken).ConfigureAwait(false))!;
        if (stored.Status is ExternalReportStatus.Delivered or ExternalReportStatus.Failed)
        {
            PublishReceived(stored);
        }

        return stored;
    }

    public static BusinessKeys Keys(ExternalReportRecord r) =>
        BusinessKeys.Empty.With("jobId", r.JobId.ToString("D")).With("orderId", r.ReportId.ToString("D"));

    private void PublishReceived(ExternalReportRecord r) =>
        events.Publish(new OutgoingEvent(
            EventDescriptor.From(ExternalReportReceivedV1.Descriptor), "Job", r.JobId.ToString("D"),
            new ExternalReportReceivedV1
            {
                OrderId = r.ReportId,
                JobId = new CoreIns.SharedKernel.Identifiers.JobId(r.JobId),
                ReportType = r.ReportType,
                Status = r.Status,
                Expiry = r.ExpiryDate is { } e ? new BusinessDate(e) : null,
            },
            Keys(r)));

    public static JsonElement View(ExternalReportRecord r) => JsonSerializer.SerializeToElement(new
    {
        id = r.ReportId,
        jobRef = r.JobId,
        reportType = r.ReportType,
        subjectRef = r.SubjectRef,
        provider = r.ProviderCode,
        consentRef = r.ConsentRef,
        status = r.Status,
        attempt = r.Attempt,
        reorderedFrom = r.ReorderedFrom,
        supersededBy = r.SupersededBy,
        orderedAt = Iso(r.OrderedAt),
        orderedBy = r.OrderedBy,
        deliveredAt = r.DeliveredAt is { } d ? Iso(d) : null,
        expiry = r.ExpiryDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        result = r.Result is { } json ? JsonDocument.Parse(json).RootElement.Clone() : (JsonElement?)null,
        failureReason = r.FailureReason,
        cancelledAt = r.CancelledAt is { } c ? Iso(c) : null,
        cancelledBy = r.CancelledBy,
        cancelReason = r.CancelReason,
        recordVersion = r.RecordVersion,
    }, SharedKernelJson.Options);

    private static string Iso(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);
}

internal sealed class OrderExternalReportHandler(ExternalReportSupport support) : ICommandHandler<OrderExternalReport, ExternalReportOrderResponse>
{
    public async Task<Result<ExternalReportOrderResponse>> HandleAsync(OrderExternalReport command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        if (string.IsNullOrWhiteSpace(r.ConsentRef))
        {
            return ExternalReportSupport.ConsentMissing();
        }

        // TODO(hardening): check the consent reference with PTY consent records (IPartyConsentService) instead of trusting the caller's reference.
        var (provider, error) = support.Resolve(r.Provider);
        if (provider is null)
        {
            return error!;
        }

        var row = new ExternalReportRecord
        {
            ReportId = Guid.CreateVersion7(),
            LegalEntityId = support.LegalEntity,
            JobId = r.JobRef.Value,
            ReportType = r.ReportType.Trim().ToUpperInvariant(),
            SubjectRef = r.SubjectRef.Trim(),
            ProviderCode = provider.Code,
            ConsentRef = r.ConsentRef.Trim(),
            Attempt = 1,
            OrderedAt = support.Store.Now,
            OrderedBy = support.Me,
        };
        return new ExternalReportOrderResponse { Order = ExternalReportSupport.View(await support.PlaceAsync(row, provider, cancellationToken).ConfigureAwait(false)) };
    }
}

internal sealed class ReorderExternalReportHandler(ExternalReportSupport support) : ICommandHandler<ReorderExternalReport, ExternalReportReorderResponse>
{
    public async Task<Result<ExternalReportReorderResponse>> HandleAsync(ReorderExternalReport command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        if (await support.Store.GetAsync(support.LegalEntity, r.ReportId, forUpdate: true, cancellationToken).ConfigureAwait(false) is not { } original)
        {
            return ExternalReportSupport.NotFound(r.ReportId);
        }

        if (original.Status != ExternalReportStatus.Failed)
        {
            return ExternalReportSupport.State($"Only a Failed report is ordered again; this one is {original.Status}.");
        }

        if (original.SupersededBy is not null)
        {
            return ExternalReportSupport.State("This report was ordered again already.");
        }

        var (provider, error) = support.Resolve(string.IsNullOrWhiteSpace(r.Provider) ? original.ProviderCode : r.Provider);
        if (provider is null)
        {
            return error!;
        }

        var row = new ExternalReportRecord
        {
            ReportId = Guid.CreateVersion7(),
            LegalEntityId = original.LegalEntityId,
            JobId = original.JobId,
            ReportType = original.ReportType,
            SubjectRef = original.SubjectRef,
            ProviderCode = provider.Code,
            ConsentRef = original.ConsentRef,
            Attempt = original.Attempt + 1,
            ReorderedFrom = original.ReportId,
            OrderedAt = support.Store.Now,
            OrderedBy = support.Me,
        };
        var placed = await support.PlaceAsync(row, provider, cancellationToken).ConfigureAwait(false);
        await support.Store.SupersedeAsync(original.ReportId, placed.ReportId, cancellationToken).ConfigureAwait(false);
        return new ExternalReportReorderResponse { Order = ExternalReportSupport.View(placed) };
    }
}

internal sealed class CancelExternalReportHandler(ExternalReportSupport support) : ICommandHandler<CancelExternalReport, ExternalReportCancelResponse>
{
    public async Task<Result<ExternalReportCancelResponse>> HandleAsync(CancelExternalReport command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        if (await support.Store.GetAsync(support.LegalEntity, r.ReportId, forUpdate: true, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return ExternalReportSupport.NotFound(r.ReportId);
        }

        if (row.Status != ExternalReportStatus.Ordered)
        {
            return ExternalReportSupport.State(row.Status == ExternalReportStatus.Delivered
                ? "The report was delivered; it can no longer be cancelled."
                : $"Only an Ordered report is cancelled; this one is {row.Status}.");
        }

        await support.Store.CancelAsync(row.ReportId, support.Me, r.Reason.Trim(), cancellationToken).ConfigureAwait(false);
        var cancelled = (await support.Store.GetAsync(support.LegalEntity, row.ReportId, forUpdate: false, cancellationToken).ConfigureAwait(false))!;
        return new ExternalReportCancelResponse { Order = ExternalReportSupport.View(cancelled) };
    }
}

/// <summary>Audit facts of the report commands: the report and the action.</summary>
internal sealed class ExternalReportAuditor<TCommand, TResult> : ICommandAuditor<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public CommandAuditFacts Describe(TCommand command, Result<TResult>? result)
    {
        Guid? id = command switch
        {
            ReorderExternalReport c => c.Request.ReportId,
            CancelExternalReport c => c.Request.ReportId,
            _ => null,
        };
        JsonElement? view = result is { IsSuccess: true } ok
            ? ok.Value switch
            {
                ExternalReportOrderResponse r => r.Order,
                _ => null,
            }
            : null;
        if (view is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty("id", out var p) && p.TryGetGuid(out var known))
        {
            id = known;
        }

        var action = command switch
        {
            OrderExternalReport => "ORDER",
            ReorderExternalReport => "REORDER",
            _ => "CANCEL",
        };
        return new CommandAuditFacts
        {
            ObjectRef = id is { } oid ? new ObjectRef(ModuleCode.UW, "ExternalReport", oid.ToString("D")) : null,
            BusinessKeys = id is { } key ? BusinessKeys.Empty.With("reportId", key.ToString("D")) : BusinessKeys.Empty,
            Changes = Platform.Audit.AuditDiff.Compute(new { }, new { action }),
        };
    }
}
