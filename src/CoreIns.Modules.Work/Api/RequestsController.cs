using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Modules.Work.Requests;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Work.Api;

/// <summary>REST facade of <c>wrk.Request.*</c> (contracts/openapi/wrk.yaml): back-office requests, each tracked by an activity with an SLA.</summary>
[ApiController]
[Route("api/wrk/v1")]
internal sealed class RequestsController : ControllerBase
{
    public const string SubmitPermission = "wrk.Request.submit";
    public const string GetPermission = "wrk.Request.get";
    public const string ListPermission = "wrk.Request.list";
    public const string ReplyPermission = "wrk.Request.reply";
    public const string RequestInfoPermission = "wrk.Request.requestInfo";
    public const string WithdrawPermission = "wrk.Request.withdraw";
    public const string ClosePermission = "wrk.Request.close";
    public const string ToComplaintPermission = "wrk.Request.toComplaint";

    /// <summary>wrk.Request.submit (dry-run validates only).</summary>
    [HttpPost("requests/submit")]
    [Authorize(Policy = SubmitPermission)]
    public async Task<IResult> SubmitAsync(
        [FromBody] RequestSubmitBody request, [FromServices] ICommandHandler<SubmitRequest, RequestSubmitResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SubmitRequest(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>wrk.Request.list: newest first; optional <c>status</c> and <c>objectRef</c> (MOD/Type/id) filters.</summary>
    [HttpGet("requests")]
    [Authorize(Policy = ListPermission)]
    public async Task<IResult> ListAsync(
        [FromQuery] string? cursor, [FromQuery] int? limit, [FromQuery] string? status, [FromQuery] string? objectRef, [FromServices] RequestService requests,
        CancellationToken cancellationToken)
    {
        var page = await requests.ListAsync(cursor, limit, status, objectRef, cancellationToken).ConfigureAwait(false);
        return page.Map(p => new RequestListPage { Items = [.. p.Items.Select(r => new RequestListItem { Request = r.ToElement() })], NextCursor = p.NextCursor, Limit = p.Limit })
            .ToHttpResult(HttpContext);
    }

    /// <summary>wrk.Request.get: with the message thread.</summary>
    [HttpGet("requests/{id}")]
    [Authorize(Policy = GetPermission)]
    public async Task<IResult> GetAsync(string id, [FromServices] RequestService requests, CancellationToken cancellationToken) =>
        (await requests.GetAsync(id, cancellationToken).ConfigureAwait(false)).Map(r => new RequestGetResponse { Request = r.ToElement() }).ToHttpResult(HttpContext);

    /// <summary>wrk.Request.reply.</summary>
    [HttpPost("requests/reply")]
    [Authorize(Policy = ReplyPermission)]
    public async Task<IResult> ReplyAsync(
        [FromBody] RequestTextBody request, [FromServices] ICommandHandler<ReplyRequest, RequestReplyResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ReplyRequest(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>wrk.Request.requestInfo.</summary>
    [HttpPost("requests/request-info")]
    [Authorize(Policy = RequestInfoPermission)]
    public async Task<IResult> RequestInfoAsync(
        [FromBody] RequestTextBody request, [FromServices] ICommandHandler<RequestInfoRequest, RequestRequestInfoResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RequestInfoRequest(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>wrk.Request.withdraw.</summary>
    [HttpPost("requests/withdraw")]
    [Authorize(Policy = WithdrawPermission)]
    public async Task<IResult> WithdrawAsync(
        [FromBody] RequestTextBody request, [FromServices] ICommandHandler<WithdrawRequest, RequestWithdrawResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new WithdrawRequest(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>wrk.Request.close.</summary>
    [HttpPost("requests/close")]
    [Authorize(Policy = ClosePermission)]
    public async Task<IResult> CloseAsync(
        [FromBody] RequestTextBody request, [FromServices] ICommandHandler<CloseRequest, RequestCloseResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CloseRequest(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>wrk.Request.toComplaint.</summary>
    [HttpPost("requests/to-complaint")]
    [Authorize(Policy = ToComplaintPermission)]
    public async Task<IResult> ToComplaintAsync(
        [FromBody] RequestToComplaintBody request, [FromServices] ICommandHandler<ToComplaintRequest, RequestToComplaintResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ToComplaintRequest(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
