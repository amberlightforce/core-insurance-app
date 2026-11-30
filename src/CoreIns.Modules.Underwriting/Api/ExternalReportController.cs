using CoreIns.Modules.Underwriting.Commands;
using CoreIns.Modules.Underwriting.Contracts.Api;
using CoreIns.Modules.Underwriting.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Underwriting.Api;

/// <summary>REST facade of external reports, inspections and valuation (BO-UW-10).</summary>
[ApiController]
[Route("api/uw/v1")]
#pragma warning disable CA1822 // MVC does not treat static methods as actions.
internal sealed class ExternalReportController : ControllerBase
{
    /// <summary>uw.ExternalReport.order: order a report from a provider on the customer's consent.</summary>
    [HttpPost("external-reports/order")]
    [Authorize(Policy = "uw.ExternalReport.order")]
    public Task<IResult> OrderAsync(
        [FromBody] ExternalReportOrderRequest request, [FromServices] ICommandHandler<OrderExternalReport, ExternalReportOrderResponse> handler, CancellationToken cancellationToken) =>
        RunAsync(handler, new OrderExternalReport(request), cancellationToken);

    /// <summary>uw.ExternalReport.reorder: order a Failed report again.</summary>
    [HttpPost("external-reports/reorder")]
    [Authorize(Policy = "uw.ExternalReport.reorder")]
    public Task<IResult> ReorderAsync(
        [FromBody] ExternalReportReorderRequest request, [FromServices] ICommandHandler<ReorderExternalReport, ExternalReportReorderResponse> handler, CancellationToken cancellationToken) =>
        RunAsync(handler, new ReorderExternalReport(request), cancellationToken);

    /// <summary>uw.ExternalReport.cancel: withdraw an order that was not delivered.</summary>
    [HttpPost("external-reports/cancel")]
    [Authorize(Policy = "uw.ExternalReport.cancel")]
    public Task<IResult> CancelAsync(
        [FromBody] ExternalReportCancelRequest request, [FromServices] ICommandHandler<CancelExternalReport, ExternalReportCancelResponse> handler, CancellationToken cancellationToken) =>
        RunAsync(handler, new CancelExternalReport(request), cancellationToken);

    /// <summary>uw.ExternalReport.get: one order with its result.</summary>
    [HttpGet("external-reports/{id:guid}")]
    [Authorize(Policy = "uw.ExternalReport.get")]
    public async Task<IResult> GetAsync(Guid id, [FromServices] ExternalReportQueries queries, CancellationToken cancellationToken)
    {
        var result = await queries.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok(result.Value) : Problem(result.Error, HttpContext);
    }

    /// <summary>uw.ExternalReport.list: the orders, newest first, by job, status or type.</summary>
    [HttpGet("external-reports")]
    [Authorize(Policy = "uw.ExternalReport.list")]
    public async Task<IResult> ListAsync(
        [FromQuery] string? jobRef, [FromQuery] string? status, [FromQuery] string? reportType, [FromQuery] string? cursor, [FromQuery] int? limit,
        [FromServices] ExternalReportQueries queries, CancellationToken cancellationToken)
    {
        var result = await queries.ListAsync(jobRef, status, reportType, cursor, limit, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok(result.Value) : Problem(result.Error, HttpContext);
    }

    /// <summary>uw.Inspection.order: order an inspection of a job's risk.</summary>
    [HttpPost("inspections/order")]
    [Authorize(Policy = "uw.Inspection.order")]
    public Task<IResult> OrderInspectionAsync(
        [FromBody] InspectionOrderRequest request, [FromServices] ICommandHandler<OrderInspection, InspectionOrderResponse> handler, CancellationToken cancellationToken) =>
        RunAsync(handler, new OrderInspection(request), cancellationToken);

    /// <summary>uw.Inspection.submitResult: the inspector's result.</summary>
    [HttpPost("inspections/submit-result")]
    [Authorize(Policy = "uw.Inspection.submitResult")]
    public Task<IResult> SubmitResultAsync(
        [FromBody] InspectionSubmitResultRequest request, [FromServices] ICommandHandler<SubmitInspectionResult, InspectionSubmitResultResponse> handler, CancellationToken cancellationToken) =>
        RunAsync(handler, new SubmitInspectionResult(request), cancellationToken);

    /// <summary>uw.Inspection.complete: an underwriter accepts the result.</summary>
    [HttpPost("inspections/complete")]
    [Authorize(Policy = "uw.Inspection.complete")]
    public Task<IResult> CompleteInspectionAsync(
        [FromBody] InspectionCompleteRequest request, [FromServices] ICommandHandler<CompleteInspection, InspectionCompleteResponse> handler, CancellationToken cancellationToken) =>
        RunAsync(handler, new CompleteInspection(request), cancellationToken);

    /// <summary>uw.Inspection.get: one inspection.</summary>
    [HttpGet("inspections/{id:guid}")]
    [Authorize(Policy = "uw.Inspection.get")]
    public async Task<IResult> GetInspectionAsync(Guid id, [FromServices] InspectionQueries queries, CancellationToken cancellationToken)
    {
        var result = await queries.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok(result.Value) : Problem(result.Error, HttpContext);
    }

    /// <summary>uw.Valuation.compute: the value of a vehicle from the reference tables.</summary>
    [HttpPost("valuation/compute")]
    [Authorize(Policy = "uw.Valuation.compute")]
    public Task<IResult> ComputeValuationAsync(
        [FromBody] ValuationComputeRequest request, [FromServices] ICommandHandler<ComputeValuation, ValuationComputeResponse> handler, CancellationToken cancellationToken) =>
        RunAsync(handler, new ComputeValuation(request), cancellationToken);

    private async Task<IResult> RunAsync<TCommand, TResult>(ICommandHandler<TCommand, TResult> handler, TCommand command, CancellationToken cancellationToken)
        where TCommand : ICommand<TResult>
    {
        var result = await handler.HandleAsync(command, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok(result.Value) : Problem(result.Error, HttpContext);
    }

    private static IResult Problem(DomainError error, HttpContext http) =>
        http.RequestServices.GetRequiredService<ProblemDetailsMapper>().ToResult(error, http);
}
