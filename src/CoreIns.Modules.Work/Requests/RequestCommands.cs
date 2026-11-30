using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Work.Requests;

/// <summary><c>wrk.Request.submit</c>.</summary>
internal sealed record SubmitRequest(RequestSubmitBody Request) : ICommand<RequestSubmitResponse>;

internal sealed class SubmitRequestHandler(RequestService requests) : ICommandHandler<SubmitRequest, RequestSubmitResponse>
{
    public async Task<Result<RequestSubmitResponse>> HandleAsync(SubmitRequest command, CancellationToken cancellationToken)
    {
        var row = await requests.SubmitAsync(command.Request, cancellationToken).ConfigureAwait(false);
        return row.IsFailure ? row.Error! : new RequestSubmitResponse { Request = (await requests.ViewAsync(row.Value, withMessages: true, cancellationToken).ConfigureAwait(false)).ToElement() };
    }
}

internal sealed class SubmitRequestAuditor : ICommandAuditor<SubmitRequest, RequestSubmitResponse>
{
    public CommandAuditFacts Describe(SubmitRequest command, Result<RequestSubmitResponse>? result) =>
        new() { ObjectRef = null };
}

/// <summary><c>wrk.Request.reply</c>.</summary>
internal sealed record ReplyRequest(RequestTextBody Request) : ICommand<RequestReplyResponse>;

internal sealed class ReplyRequestHandler(RequestService requests) : ICommandHandler<ReplyRequest, RequestReplyResponse>
{
    public async Task<Result<RequestReplyResponse>> HandleAsync(ReplyRequest command, CancellationToken cancellationToken)
    {
        var row = await requests.ReplyAsync(command.Request, cancellationToken).ConfigureAwait(false);
        return row.IsFailure ? row.Error! : new RequestReplyResponse { Request = (await requests.ViewAsync(row.Value, withMessages: true, cancellationToken).ConfigureAwait(false)).ToElement() };
    }
}

internal sealed class ReplyRequestAuditor : ICommandAuditor<ReplyRequest, RequestReplyResponse>
{
    public CommandAuditFacts Describe(ReplyRequest command, Result<RequestReplyResponse>? result) =>
        new() { ObjectRef = new ObjectRef(ModuleCode.WRK, "Request", (command.Request.Id ?? Guid.Empty).ToString("D")) };
}

/// <summary><c>wrk.Request.requestInfo</c>.</summary>
internal sealed record RequestInfoRequest(RequestTextBody Request) : ICommand<RequestRequestInfoResponse>;

internal sealed class RequestInfoRequestHandler(RequestService requests) : ICommandHandler<RequestInfoRequest, RequestRequestInfoResponse>
{
    public async Task<Result<RequestRequestInfoResponse>> HandleAsync(RequestInfoRequest command, CancellationToken cancellationToken)
    {
        var row = await requests.RequestInfoAsync(command.Request, cancellationToken).ConfigureAwait(false);
        return row.IsFailure ? row.Error! : new RequestRequestInfoResponse { Request = (await requests.ViewAsync(row.Value, withMessages: true, cancellationToken).ConfigureAwait(false)).ToElement() };
    }
}

internal sealed class RequestInfoRequestAuditor : ICommandAuditor<RequestInfoRequest, RequestRequestInfoResponse>
{
    public CommandAuditFacts Describe(RequestInfoRequest command, Result<RequestRequestInfoResponse>? result) =>
        new() { ObjectRef = new ObjectRef(ModuleCode.WRK, "Request", (command.Request.Id ?? Guid.Empty).ToString("D")) };
}

/// <summary><c>wrk.Request.withdraw</c>.</summary>
internal sealed record WithdrawRequest(RequestTextBody Request) : ICommand<RequestWithdrawResponse>;

internal sealed class WithdrawRequestHandler(RequestService requests) : ICommandHandler<WithdrawRequest, RequestWithdrawResponse>
{
    public async Task<Result<RequestWithdrawResponse>> HandleAsync(WithdrawRequest command, CancellationToken cancellationToken)
    {
        var row = await requests.WithdrawAsync(command.Request, cancellationToken).ConfigureAwait(false);
        return row.IsFailure ? row.Error! : new RequestWithdrawResponse { Request = (await requests.ViewAsync(row.Value, withMessages: true, cancellationToken).ConfigureAwait(false)).ToElement() };
    }
}

internal sealed class WithdrawRequestAuditor : ICommandAuditor<WithdrawRequest, RequestWithdrawResponse>
{
    public CommandAuditFacts Describe(WithdrawRequest command, Result<RequestWithdrawResponse>? result) =>
        new() { ObjectRef = new ObjectRef(ModuleCode.WRK, "Request", (command.Request.Id ?? Guid.Empty).ToString("D")) };
}

/// <summary><c>wrk.Request.close</c>.</summary>
internal sealed record CloseRequest(RequestTextBody Request) : ICommand<RequestCloseResponse>;

internal sealed class CloseRequestHandler(RequestService requests) : ICommandHandler<CloseRequest, RequestCloseResponse>
{
    public async Task<Result<RequestCloseResponse>> HandleAsync(CloseRequest command, CancellationToken cancellationToken)
    {
        var row = await requests.CloseAsync(command.Request, cancellationToken).ConfigureAwait(false);
        return row.IsFailure ? row.Error! : new RequestCloseResponse { Request = (await requests.ViewAsync(row.Value, withMessages: true, cancellationToken).ConfigureAwait(false)).ToElement() };
    }
}

internal sealed class CloseRequestAuditor : ICommandAuditor<CloseRequest, RequestCloseResponse>
{
    public CommandAuditFacts Describe(CloseRequest command, Result<RequestCloseResponse>? result) =>
        new() { ObjectRef = new ObjectRef(ModuleCode.WRK, "Request", (command.Request.Id ?? Guid.Empty).ToString("D")) };
}

/// <summary><c>wrk.Request.toComplaint</c>.</summary>
internal sealed record ToComplaintRequest(RequestToComplaintBody Request) : ICommand<RequestToComplaintResponse>;

internal sealed class ToComplaintRequestHandler(RequestService requests) : ICommandHandler<ToComplaintRequest, RequestToComplaintResponse>
{
    public async Task<Result<RequestToComplaintResponse>> HandleAsync(ToComplaintRequest command, CancellationToken cancellationToken)
    {
        var row = await requests.ToComplaintAsync(command.Request, cancellationToken).ConfigureAwait(false);
        return row.IsFailure ? row.Error! : new RequestToComplaintResponse { Request = (await requests.ViewAsync(row.Value, withMessages: true, cancellationToken).ConfigureAwait(false)).ToElement() };
    }
}

internal sealed class ToComplaintRequestAuditor : ICommandAuditor<ToComplaintRequest, RequestToComplaintResponse>
{
    public CommandAuditFacts Describe(ToComplaintRequest command, Result<RequestToComplaintResponse>? result) =>
        new() { ObjectRef = new ObjectRef(ModuleCode.WRK, "Request", (command.Request.Id ?? Guid.Empty).ToString("D")) };
}
