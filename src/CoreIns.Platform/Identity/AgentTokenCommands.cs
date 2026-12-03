using CoreIns.Platform.Audit;
using CoreIns.Platform.Authorization;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.Extensions.Options;

namespace CoreIns.Platform.Identity;

/// <summary>Which scopes an agent may ever hold (D-ARC-03, REQ-PLT-111: an agent never holds authority of its own).</summary>
internal static class AgentScopes
{
    private static readonly HashSet<string> ForbiddenVerbs = new(StringComparer.Ordinal)
    {
        "approve", "decide", "grant", "revoke", "exchange", "grantAgentScope", "register", "verifyForExecution", "invite", "link", "recover",
    };

    private static readonly HashSet<string> ForbiddenPltResources = new(StringComparer.Ordinal)
    {
        "PrivilegedAccess", "Token", "RoleAssignment", "ExternalUser", "User", "ApprovalType", "AuthorityType", "AiToggle", "FeatureFlag", "DevClock",
    };

    /// <summary>True when the scope (a permission name <c>mod.Resource.verb</c>) can approve, decide, grant, register or administer.</summary>
    public static bool IsForbidden(string scope)
    {
        var parts = scope.Split('.');
        return parts.Length != 3
               || ForbiddenVerbs.Contains(parts[2])
               || (string.Equals(parts[0], "plt", StringComparison.Ordinal) && ForbiddenPltResources.Contains(parts[1]));
    }
}

// ---- plt.Token.grantAgentScope -----------------------------------------------------------------------------------

internal sealed record GrantAgentScope(TokenGrantAgentScopeRequest Request) : ICommand<TokenGrantAgentScopeResponse>;

internal sealed class GrantAgentScopeValidator : AbstractValidator<GrantAgentScope>
{
    public GrantAgentScopeValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.Client).NotEmpty().MaximumLength(128).When(c => c.Request is not null);
        RuleFor(c => c.Request.Scope).NotEmpty().MaximumLength(128).When(c => c.Request is not null);
    }
}

/// <summary>
/// <c>plt.Token.grantAgentScope</c>: the scope gate over the registered agent clients. The client must be registered
/// (<c>Platform:IdentityAccess:AgentClients</c>), the scope must be an existing permission, and approve/decide/grant/administer
/// scopes are refused for every agent, so an agent-scope token can never approve anything.
/// TODO(hardening): revoking a scope grant, and a second approver for scopes that touch money.
/// </summary>
internal sealed class GrantAgentScopeHandler(
    DbSession session, RequestContext context, IClock clock, IOptionsMonitor<IdentityAccessOptions> options, IOptionsMonitor<PermissionOptions> permissions)
    : ICommandHandler<GrantAgentScope, TokenGrantAgentScopeResponse>
{
    public async Task<Result<TokenGrantAgentScopeResponse>> HandleAsync(GrantAgentScope command, CancellationToken cancellationToken)
    {
        var client = command.Request.Client.Trim();
        var scope = command.Request.Scope.Trim();
        if (!options.CurrentValue.AgentClients.Contains(client, StringComparer.Ordinal))
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.AgentClientNotRegistered, "The client is not a registered agent application.");
        }

        if (!permissions.CurrentValue.Grants.ContainsKey(scope))
        {
            return Refused(client, scope, "UNKNOWN_SCOPE");
        }

        if (AgentScopes.IsForbidden(scope))
        {
            return Refused(client, scope, "SCOPE_FORBIDDEN_FOR_AGENTS");
        }

        var now = clock.Now;
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await IdentityAccessStore.TryInsertScopeGrantAsync(connection, session.Transaction, UserDirectory.LegalEntityOf(context), client, scope, context.Actor.Id, now, cancellationToken).ConfigureAwait(false);
        return new TokenGrantAgentScopeResponse { Outcome = TokenGrantAgentScopeResponse.OutcomeValue.Granted, Client = client, Scope = scope, GrantedAt = now };
    }

    private static TokenGrantAgentScopeResponse Refused(string client, string scope, string reason) =>
        new() { Outcome = TokenGrantAgentScopeResponse.OutcomeValue.Refused, Reason = reason, Client = client, Scope = scope };
}

internal sealed class GrantAgentScopeAuditor : ICommandAuditor<GrantAgentScope, TokenGrantAgentScopeResponse>
{
    public CommandAuditFacts Describe(GrantAgentScope command, Result<TokenGrantAgentScopeResponse>? result) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.PLT, "AgentClient", command.Request?.Client ?? "unknown"),
        Changes = result is { IsSuccess: true } ok
            ? [UserDirectory.Change("scope", null, $"{ok.Value.Scope}:{ok.Value.Outcome}" + (ok.Value.Reason is { } reason ? ":" + reason : string.Empty))]
            : [],
    };
}

// ---- plt.Token.exchange ------------------------------------------------------------------------------------------

internal sealed record ExchangeToken(TokenExchangeRequest Request) : ICommand<TokenExchangeResponse>;

internal sealed class ExchangeTokenValidator : AbstractValidator<ExchangeToken>
{
    public ExchangeTokenValidator()
    {
        RuleFor(c => c.Request).NotNull();
        When(c => c.Request is not null, () =>
        {
            RuleFor(c => c.Request.Scopes).NotEmpty().Must(s => s.Count <= 20);
            RuleForEach(c => c.Request.Scopes).NotEmpty().MaximumLength(128);
            RuleFor(c => c.Request.LifetimeSeconds).InclusiveBetween(60, 900).When(c => c.Request.LifetimeSeconds is not null);
        });
    }
}

/// <summary>
/// <c>plt.Token.exchange</c> (D-ARC-03: Entra offers no RFC 8693 exchange): a registered agent or service client, authenticated
/// as itself, records a short delegation to act for one active user, limited to scopes that were granted to the client and never an
/// approve/decide/administer scope. The result is an audited, opaque record, not a signed token; the agent presents its id in
/// <c>X-Delegation-Id</c> and <see cref="AgentDelegationMiddleware"/> then limits the request to the delegated scopes.
/// </summary>
internal sealed class ExchangeTokenHandler(DbSession session, RequestContext context, IClock clock, IOptionsMonitor<IdentityAccessOptions> options)
    : ICommandHandler<ExchangeToken, TokenExchangeResponse>
{
    public async Task<Result<TokenExchangeResponse>> HandleAsync(ExchangeToken command, CancellationToken cancellationToken)
    {
        if (context.Actor.Kind is not (ActorKind.Service or ActorKind.AiAgent) || context.OnBehalfOf is not null)
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.AgentActorRequired, "Only a registered agent or service client exchanges for a delegation.");
        }

        var settings = options.CurrentValue;
        var client = context.Actor.Id;
        if (!settings.AgentClients.Contains(client, StringComparer.Ordinal))
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.AgentClientNotRegistered, "The caller is not a registered agent application.");
        }

        var legalEntity = UserDirectory.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var subject = await UserDirectoryStore.FindAsync(connection, session.Transaction, legalEntity, command.Request.SubjectUserId, cancellationToken).ConfigureAwait(false);
        if (subject is null)
        {
            return UserErrors.NotFound("subject user");
        }

        if (subject.Status != UserDirectoryStore.Active)
        {
            return UserErrors.Of(UserErrors.InvalidTransition, $"An agent cannot act for a {subject.Status} user.");
        }

        var scopes = command.Request.Scopes.Select(s => s.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        var granted = await IdentityAccessStore.ScopesOfClientAsync(connection, session.Transaction, legalEntity, client, cancellationToken).ConfigureAwait(false);
        var invalid = scopes.FirstOrDefault(s => AgentScopes.IsForbidden(s) || !granted.Contains(s));
        if (invalid is not null)
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.AgentInvalidScope, $"The scope {invalid} was not granted to the client (invalid_scope).");
        }

        var now = clock.Now;
        var lifetime = TimeSpan.FromSeconds(Math.Min(command.Request.LifetimeSeconds ?? settings.MaxDelegationSeconds, Math.Max(60, settings.MaxDelegationSeconds)));
        var id = Guid.CreateVersion7();
        await IdentityAccessStore.InsertDelegationAsync(connection, session.Transaction, legalEntity, id, client, subject.UserId, scopes, now, now.Plus(lifetime), cancellationToken).ConfigureAwait(false);
        return new TokenExchangeResponse
        {
            Delegation = new AgentDelegationView
            {
                DelegationId = id,
                ClientId = client,
                SubjectUserId = subject.UserId,
                Scopes = scopes,
                IssuedAt = now,
                ExpiresAt = now.Plus(lifetime),
            },
        };
    }
}

internal sealed class ExchangeTokenAuditor : ICommandAuditor<ExchangeToken, TokenExchangeResponse>
{
    public CommandAuditFacts Describe(ExchangeToken command, Result<TokenExchangeResponse>? result) => result is { IsSuccess: true } ok
        ? new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.PLT, "AgentDelegation", ok.Value.Delegation.DelegationId.ToString("D")),
            Changes =
            [
                UserDirectory.Change("subjectUserId", null, ok.Value.Delegation.SubjectUserId.ToString("D")),
                UserDirectory.Change("scopes", null, string.Join(',', ok.Value.Delegation.Scopes)),
                UserDirectory.Change("expiresAt", null, ok.Value.Delegation.ExpiresAt.ToString()),
            ],
            BusinessKeys = BusinessKeys.Empty.With("delegationId", ok.Value.Delegation.DelegationId.ToString("D")),
        }
        : new CommandAuditFacts();
}
