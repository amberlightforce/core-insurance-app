using System.Text.Json;
using CoreIns.Modules.Work.Contracts;
using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Modules.Work.Domain;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Work.Requests;

/// <summary>
/// The in-process contract <see cref="IWorkRequestService"/> (D-ARC-16) for CHN and UW: the same commands as HTTP, bodies passed as JSON.
/// TODO(hardening): the caller's role is not checked here (HTTP does it through the permission policy); callers are trusted modules.
/// </summary>
internal sealed class WorkRequestService(
    RequestContext context,
    RequestService requests,
    ICommandHandler<SubmitRequest, RequestSubmitResponse> submit,
    ICommandHandler<ReplyRequest, RequestReplyResponse> reply,
    ICommandHandler<RequestInfoRequest, RequestRequestInfoResponse> requestInfo,
    ICommandHandler<WithdrawRequest, RequestWithdrawResponse> withdraw,
    ICommandHandler<CloseRequest, RequestCloseResponse> close,
    ICommandHandler<ToComplaintRequest, RequestToComplaintResponse> toComplaint) : IWorkRequestService
{
    public Task<RequestSubmitResponse> SubmitAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(submit, new SubmitRequest(Body<RequestSubmitBody>(request)), options, cancellationToken);

    public Task<RequestReplyResponse> ReplyAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(reply, new ReplyRequest(Body<RequestTextBody>(request)), options, cancellationToken);

    public Task<RequestRequestInfoResponse> RequestInfoAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(requestInfo, new RequestInfoRequest(Body<RequestTextBody>(request)), options, cancellationToken);

    public Task<RequestWithdrawResponse> WithdrawAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(withdraw, new WithdrawRequest(Body<RequestTextBody>(request)), options, cancellationToken);

    public Task<RequestCloseResponse> CloseAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(close, new CloseRequest(Body<RequestTextBody>(request)), options, cancellationToken);

    public Task<RequestToComplaintResponse> ToComplaintAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(toComplaint, new ToComplaintRequest(Body<RequestToComplaintBody>(request)), options, cancellationToken);

    public async Task<RequestGetResponse> GetAsync(string id, CancellationToken cancellationToken = default) =>
        new() { Request = Unwrap(await requests.GetAsync(id, cancellationToken).ConfigureAwait(false)).ToElement() };

    public async Task<RequestListPage> ListAsync(string? cursor = null, int? limit = null, CancellationToken cancellationToken = default)
    {
        var page = Unwrap(await requests.ListAsync(cursor, limit, null, null, cancellationToken).ConfigureAwait(false));
        return new RequestListPage { Items = [.. page.Items.Select(r => new RequestListItem { Request = r.ToElement() })], NextCursor = page.NextCursor, Limit = page.Limit };
    }

    private static T Body<T>(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object
            ? element.Deserialize<T>(SharedKernelJson.Options) ?? throw new DomainException(WorkErrors.Invalid("The request body is empty."))
            : throw new DomainException(WorkErrors.Invalid("The request body must be a JSON object."));

    private async Task<TResponse> RunAsync<TCommand, TResponse>(ICommandHandler<TCommand, TResponse> handler, TCommand command, CommandOptions options, CancellationToken cancellationToken)
        where TCommand : ICommand<TResponse>
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            return Unwrap(await handler.HandleAsync(command, cancellationToken).ConfigureAwait(false));
        }
    }

    private static T Unwrap<T>(Result<T> result) => result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
}
