using CoreIns.Modules.Data.Contracts.Api;
using CoreIns.Modules.Data.Services;
using CoreIns.Platform.Commands;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Data.Commands;

/// <summary><c>dat.PurposeGrant.request</c> (BO-DAT-07).</summary>
internal sealed record RequestPurposeGrant(PurposeGrantRequestRequest Request) : ICommand<PurposeGrantRequestResponse>;

internal sealed class RequestPurposeGrantHandler(PurposeGrants grants) : ICommandHandler<RequestPurposeGrant, PurposeGrantRequestResponse>
{
    public Task<Result<PurposeGrantRequestResponse>> HandleAsync(RequestPurposeGrant command, CancellationToken cancellationToken) => grants.RequestAsync(command.Request, cancellationToken);
}

/// <summary><c>dat.PurposeGrant.decide</c>: a second person approves or rejects.</summary>
internal sealed record DecidePurposeGrant(PurposeGrantDecideRequest Request) : ICommand<PurposeGrantDecideResponse>;

internal sealed class DecidePurposeGrantHandler(PurposeGrants grants) : ICommandHandler<DecidePurposeGrant, PurposeGrantDecideResponse>
{
    public Task<Result<PurposeGrantDecideResponse>> HandleAsync(DecidePurposeGrant command, CancellationToken cancellationToken) => grants.DecideAsync(command.Request, cancellationToken);
}

/// <summary><c>dat.PurposeGrant.revoke</c>.</summary>
internal sealed record RevokePurposeGrant(PurposeGrantRevokeRequest Request) : ICommand<PurposeGrantRevokeResponse>;

internal sealed class RevokePurposeGrantHandler(PurposeGrants grants) : ICommandHandler<RevokePurposeGrant, PurposeGrantRevokeResponse>
{
    public Task<Result<PurposeGrantRevokeResponse>> HandleAsync(RevokePurposeGrant command, CancellationToken cancellationToken) => grants.RevokeAsync(command.Request, cancellationToken);
}
