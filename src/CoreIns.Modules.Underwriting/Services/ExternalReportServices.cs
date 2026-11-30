using CoreIns.Modules.Underwriting.Commands;
using CoreIns.Modules.Underwriting.Contracts;
using CoreIns.Modules.Underwriting.Contracts.Api;
using CoreIns.Modules.Underwriting.Domain;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Paging;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Underwriting.Services;

/// <summary><c>uw.ExternalReport.get</c> and <c>uw.ExternalReport.list</c> (REQ-UW-009): the orders of a job with status, expiry and result.</summary>
internal sealed class ExternalReportQueries(ExternalReportSupport support)
{
    public async Task<Result<ExternalReportGetResponse>> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await support.Store.GetAsync(support.LegalEntity, id, forUpdate: false, cancellationToken).ConfigureAwait(false) is { } row
            ? new ExternalReportGetResponse { Order = ExternalReportSupport.View(row) }
            : ExternalReportSupport.NotFound(id);

    public async Task<Result<ExternalReportListPage>> ListAsync(string? jobRef, string? status, string? reportType, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        Guid? job = null;
        if (jobRef is not null)
        {
            if (!Guid.TryParse(jobRef, out var parsed))
            {
                return DomainError.Of(ModuleCode.UW, "VALIDATION", "jobRef must be a uuid.");
            }

            job = parsed;
        }

        if (status is not null && !ExternalReportStatus.All.Contains(status, StringComparer.Ordinal))
        {
            return DomainError.Of(ModuleCode.UW, "VALIDATION", "status must be Ordered, Delivered, Failed or Cancelled.");
        }

        if (reportType is not null && (reportType.Length is 0 or > 128))
        {
            return DomainError.Of(ModuleCode.UW, "VALIDATION", "reportType must be 1..128 characters.");
        }

        if (!KeysetPaging.TryTake(limit, 50, out var size) || !TryDecode(cursor, out var after))
        {
            return DomainError.Of(ModuleCode.UW, "VALIDATION", "cursor is malformed or limit is outside 1..200.");
        }

        var rows = await support.Store.ListAsync(support.LegalEntity, new Queries.ExternalReportFilter(job, status, reportType?.ToUpperInvariant()), after, size + 1, cancellationToken).ConfigureAwait(false);
        var (page, next) = KeysetPaging.Slice(rows, size, last => KeysetPaging.Encode(KeysetPaging.Part(DateTime.SpecifyKind(last.OrderedAt, DateTimeKind.Utc).Ticks), KeysetPaging.Part(last.ReportId)));
        return new ExternalReportListPage
        {
            Items = [.. page.Select(r => new ExternalReportListItem { Order = ExternalReportSupport.View(r) })],
            NextCursor = next,
            Limit = size,
        };
    }

    private static bool TryDecode(string? cursor, out (DateTime OrderedAt, Guid Id)? after)
    {
        after = null;
        if (!KeysetPaging.TryDecode(cursor, 2, out var parts))
        {
            return false;
        }

        if (parts is null)
        {
            return true;
        }

        if (!KeysetPaging.TryLong(parts[0], out var ticks) || ticks <= 0 || ticks > DateTime.MaxValue.Ticks || !Guid.TryParseExact(parts[1], "D", out var id))
        {
            return false;
        }

        after = (new DateTime(ticks, DateTimeKind.Utc), id);
        return true;
    }
}

/// <summary><c>uw.Inspection.get</c> (REQ-UW-200..207).</summary>
internal sealed class InspectionQueries(InspectionSupport support)
{
    public async Task<Result<InspectionGetResponse>> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await support.Store.GetAsync(support.LegalEntity, id, forUpdate: false, cancellationToken).ConfigureAwait(false) is { } row
            ? new InspectionGetResponse { Inspection = InspectionSupport.View(row) }
            : InspectionSupport.NotFound(id);
}

/// <summary><c>uw.ExternalReport.order</c> in-process for POL (D-ARC-16): through the command pipeline with the caller's options.</summary>
internal sealed class UnderwritingExternalReportService(RequestContext context, ICommandHandler<OrderExternalReport, ExternalReportOrderResponse> order) : IUnderwritingExternalReportService
{
    public async Task<ExternalReportOrderResponse> OrderAsync(ExternalReportOrderRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            var result = await order.HandleAsync(new OrderExternalReport(request), cancellationToken).ConfigureAwait(false);
            return result.IsSuccess ? result.Value : throw new DomainException(result.Error);
        }
    }
}
