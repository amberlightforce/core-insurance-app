using CoreIns.Platform.Commands;
using CoreIns.Platform.Contracts.Api;
using CoreIns.SharedKernel.Results;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Platform.Identity;

/// <summary>
/// REST facade of external users, privileged access and agent tokens (BO-PLT-06). Entra ID and Entra External ID stay the identity
/// sources (D-ARC-03); these operations keep the links, invitations, elevations and delegations.
/// </summary>
[ApiController]
[Route("api/plt/v1")]
internal sealed class IdentityAccessController : ControllerBase
{
    /// <summary>plt.ExternalUser.invite. The response carries a one-time code, so it is never stored for replay.</summary>
    [HttpPost("external-users/invite")]
    [Authorize(Policy = "plt.ExternalUser.invite")]
    [SkipIdempotency]
    public async Task<IResult> InviteAsync(
        [FromBody] ExternalUserInviteRequest body, [FromServices] ICommandHandler<InviteExternalUser, ExternalUserInviteResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new InviteExternalUser(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.ExternalUser.register: the signed-in External ID identity redeems an invitation.</summary>
    [HttpPost("external-users/register")]
    [Authorize(Policy = "plt.ExternalUser.register")]
    public async Task<IResult> RegisterAsync(
        [FromBody] ExternalUserRegisterRequest body, [FromServices] ICommandHandler<RegisterExternalUser, ExternalUserRegisterResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RegisterExternalUser(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.ExternalUser.link: a registered identity redeems a further invitation.</summary>
    [HttpPost("external-users/link")]
    [Authorize(Policy = "plt.ExternalUser.link")]
    public async Task<IResult> LinkAsync(
        [FromBody] ExternalUserLinkRequest body, [FromServices] ICommandHandler<LinkExternalUser, ExternalUserLinkResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new LinkExternalUser(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.ExternalUser.recover: an administrator issues a recovery code, the new identity redeems it. The issue response carries a one-time code, so it is never stored for replay.</summary>
    [HttpPost("external-users/recover")]
    [Authorize(Policy = "plt.ExternalUser.recover")]
    [SkipIdempotency]
    public async Task<IResult> RecoverAsync(
        [FromBody] ExternalUserRecoverRequest body, [FromServices] ICommandHandler<RecoverExternalUser, ExternalUserRecoverResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RecoverExternalUser(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.PrivilegedAccess.request.</summary>
    [HttpPost("privileged-accesses/request")]
    [Authorize(Policy = "plt.PrivilegedAccess.request")]
    public async Task<IResult> RequestAccessAsync(
        [FromBody] PrivilegedAccessRequestRequest body, [FromServices] ICommandHandler<RequestPrivilegedAccess, PrivilegedAccessRequestResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RequestPrivilegedAccess(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.PrivilegedAccess.approve: a second person starts the time-boxed window.</summary>
    [HttpPost("privileged-accesses/approve")]
    [Authorize(Policy = "plt.PrivilegedAccess.approve")]
    public async Task<IResult> ApproveAsync(
        [FromBody] PrivilegedAccessApproveRequest body, [FromServices] ICommandHandler<ApprovePrivilegedAccess, PrivilegedAccessApproveResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ApprovePrivilegedAccess(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.PrivilegedAccess.revoke.</summary>
    [HttpPost("privileged-accesses/revoke")]
    [Authorize(Policy = "plt.PrivilegedAccess.revoke")]
    public async Task<IResult> RevokeAsync(
        [FromBody] PrivilegedAccessRevokeRequest body, [FromServices] ICommandHandler<RevokePrivilegedAccess, PrivilegedAccessRevokeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RevokePrivilegedAccess(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Token.exchange: an agent or service client records a delegation to act for a user.</summary>
    [HttpPost("tokens/exchange")]
    [Authorize(Policy = "plt.Token.exchange")]
    public async Task<IResult> ExchangeAsync(
        [FromBody] TokenExchangeRequest body, [FromServices] ICommandHandler<ExchangeToken, TokenExchangeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ExchangeToken(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Token.grantAgentScope.</summary>
    [HttpPost("tokens/grant-agent-scope")]
    [Authorize(Policy = "plt.Token.grantAgentScope")]
    public async Task<IResult> GrantAgentScopeAsync(
        [FromBody] TokenGrantAgentScopeRequest body, [FromServices] ICommandHandler<GrantAgentScope, TokenGrantAgentScopeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new GrantAgentScope(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
