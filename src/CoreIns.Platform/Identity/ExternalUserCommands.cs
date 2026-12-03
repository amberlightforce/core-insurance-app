using System.Security.Cryptography;
using System.Text.Json.Nodes;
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
using Npgsql;

namespace CoreIns.Platform.Identity;

/// <summary>Error names of external users, privileged access and agent delegation (PLT-ERR-*).</summary>
internal static class IdentityAccessErrors
{
    public const string VerificationFailed = "VERIFICATION-FAILED";
    public const string ExternalUserExists = "EXTERNAL-USER-EXISTS";
    public const string ExternalRoleNotAllowed = "EXTERNAL-ROLE-NOT-ALLOWED";
    public const string ReviewerConflict = "REVIEWER-CONFLICT";
    public const string ApproverNotBaseRole = "APPROVER-NOT-BASE-ROLE";
    public const string RoleNotElevatable = "PRIVILEGED-ROLE-NOT-ELEVATABLE";
    public const string RoleAlreadyHeld = "PRIVILEGED-ROLE-ALREADY-HELD";
    public const string AccessOpen = "PRIVILEGED-ACCESS-OPEN";
    public const string AgentClientNotRegistered = "AGENT-CLIENT-NOT-REGISTERED";
    public const string AgentInvalidScope = "AGENT-INVALID-SCOPE";
    public const string AgentActorRequired = "AGENT-ACTOR-REQUIRED";
    public const string DelegationInvalid = "DELEGATION-INVALID";

    public static DomainError Of(string name, string detail) => DomainError.Of(ModuleCode.PLT, name, detail);

    public static DomainError Invalid(string detail) => DomainError.Of(ModuleCode.PLT, PlatformErrors.Validation, detail);
}

/// <summary>Shared pieces of the external-user commands.</summary>
internal static class ExternalUsers
{
    /// <summary>The roles an invitation may hand out: customer and agency roles only, never staff or administrator roles (fail closed).</summary>
    public static readonly IReadOnlySet<string> AllowedRoles = new HashSet<string>(StringComparer.Ordinal)
    {
        "Customer.Portal", "Agency.Administrator", "Agency.Agent", "Agency.OfficeManager",
    };

    /// <summary>A new one-time code: 256 random bits, URL-safe. Only its hash is stored.</summary>
    public static string NewCode() => "cx-" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string HashOf(string code) => Sha256Hash.ComputeUtf8(code.Trim()).Value;

    public static ObjectRef UserRef(Guid id) => new(ModuleCode.PLT, "ExternalUser", id.ToString("D"));

    public static ObjectRef InvitationRef(Guid id) => new(ModuleCode.PLT, "ExternalInvitation", id.ToString("D"));

    public static async Task<ExternalUserView> ViewAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, ExternalUserRow user, CancellationToken cancellationToken)
    {
        var links = await IdentityAccessStore.LinksOfAsync(connection, transaction, user.ExternalUserId, cancellationToken).ConfigureAwait(false);
        return user.ToView([.. links.Select(l => l.ToView())]);
    }

    public static AuditChange Change(string field, string? before, string? after) => UserDirectory.Change(field, before, after);
}

// ---- plt.ExternalUser.invite -------------------------------------------------------------------------------------

internal sealed record InviteExternalUser(ExternalUserInviteRequest Request) : ICommand<ExternalUserInviteResponse>;

internal sealed class InviteExternalUserValidator : AbstractValidator<InviteExternalUser>
{
    public InviteExternalUserValidator()
    {
        RuleFor(c => c.Request).NotNull();
        When(c => c.Request is not null, () =>
        {
            RuleFor(c => c.Request.ContactPoint).NotEmpty().MaximumLength(320).Must(v => v is not null && v.Contains('@', StringComparison.Ordinal) && !v.Any(char.IsWhiteSpace))
                .WithMessage("contactPoint must be an e-mail address.");
            RuleFor(c => c.Request.Roles).NotEmpty().Must(r => r.Count <= 8);
            RuleForEach(c => c.Request.Roles).NotEmpty().MaximumLength(128);
            RuleFor(c => c.Request).Must(r => (r.PartyRef is not null) ^ (r.IntermediaryRef is not null)).WithMessage("Exactly one of partyRef and intermediaryRef is required.");
            RuleFor(c => c.Request.PartyRef).Must(IsRef).When(c => c.Request.PartyRef is not null).WithMessage("partyRef has 1-64 letters, digits, ':', '_' or '-'.");
            RuleFor(c => c.Request.IntermediaryRef).Must(IsRef).When(c => c.Request.IntermediaryRef is not null).WithMessage("intermediaryRef has 1-64 letters, digits, ':', '_' or '-'.");
            RuleFor(c => c.Request.Scope).MaximumLength(128);
        });
    }

    private static bool IsRef(string? value) => value is { Length: >= 1 and <= 64 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '_' or '-');
}

/// <summary>
/// <c>plt.ExternalUser.invite</c>: records an invitation pre-linked to one party or intermediary and returns its one-time code
/// (only the hash is stored). The roles are checked against the external role list, so an invitation can never hand out a staff
/// or administrator role. Delivery to the contact point is outside PLT (D-ARC-03: Entra External ID owns the sign-up).
/// TODO(hardening): confirm that the party or intermediary exists through the PTY contract, and let an agency administrator
/// invite only into their own intermediary (out-of-org scope check).
/// </summary>
internal sealed class InviteExternalUserHandler(DbSession session, RequestContext context, IClock clock, IOptionsMonitor<IdentityAccessOptions> options)
    : ICommandHandler<InviteExternalUser, ExternalUserInviteResponse>
{
    public async Task<Result<ExternalUserInviteResponse>> HandleAsync(InviteExternalUser command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var roles = request.Roles.Select(r => r.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        var refused = roles.FirstOrDefault(r => !ExternalUsers.AllowedRoles.Contains(r));
        if (refused is not null)
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.ExternalRoleNotAllowed, $"{refused} is not an external role.");
        }

        var now = clock.Now;
        var code = ExternalUsers.NewCode();
        var row = new InvitationRow
        {
            InvitationId = Guid.CreateVersion7(),
            LegalEntity = UserDirectory.LegalEntityOf(context),
            Kind = "Register",
            CodeHash = ExternalUsers.HashOf(code),
            PartyRef = request.PartyRef,
            IntermediaryRef = request.IntermediaryRef,
            ContactPoint = request.ContactPoint.Trim(),
            Roles = roles,
            Scope = string.IsNullOrWhiteSpace(request.Scope) ? null : request.Scope.Trim(),
            Status = "Pending",
            CreatedBy = context.Actor.Id,
            CreatedAt = now,
            ExpiresAt = now.Plus(TimeSpan.FromDays(Math.Max(1, options.CurrentValue.InvitationDays))),
        };
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await IdentityAccessStore.InsertInvitationAsync(connection, session.Transaction, row, cancellationToken).ConfigureAwait(false);
        return new ExternalUserInviteResponse { Invitation = row.ToView(now), RedemptionCode = code };
    }
}

internal sealed class InviteExternalUserAuditor : ICommandAuditor<InviteExternalUser, ExternalUserInviteResponse>
{
    // The contact point and the code never reach the audit trail (P2 / secret).
    public CommandAuditFacts Describe(InviteExternalUser command, Result<ExternalUserInviteResponse>? result) => result is { IsSuccess: true } ok
        ? new CommandAuditFacts
        {
            ObjectRef = ExternalUsers.InvitationRef(ok.Value.Invitation.InvitationId),
            Changes =
            [
                ExternalUsers.Change("invitation", null, "Pending"),
                ExternalUsers.Change("link", null, ok.Value.Invitation.PartyRef is { } party ? "party:" + party : "intermediary:" + ok.Value.Invitation.IntermediaryRef),
                ExternalUsers.Change("roles", null, string.Join(',', ok.Value.Invitation.Roles)),
            ],
            BusinessKeys = BusinessKeys.Empty.With("invitationId", ok.Value.Invitation.InvitationId.ToString("D")),
        }
        : new CommandAuditFacts();
}

// ---- plt.ExternalUser.register / link ----------------------------------------------------------------------------

internal sealed record RegisterExternalUser(ExternalUserRegisterRequest Request) : ICommand<ExternalUserRegisterResponse>;

internal sealed record LinkExternalUser(ExternalUserLinkRequest Request) : ICommand<ExternalUserLinkResponse>;

internal sealed class RegisterExternalUserValidator : AbstractValidator<RegisterExternalUser>
{
    public RegisterExternalUserValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.RedemptionCode).NotEmpty().MinimumLength(20).MaximumLength(200).When(c => c.Request is not null);
        RuleFor(c => c.Request.DisplayName).MaximumLength(200).When(c => c.Request is not null);
    }
}

internal sealed class LinkExternalUserValidator : AbstractValidator<LinkExternalUser>
{
    public LinkExternalUserValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.RedemptionCode).NotEmpty().MinimumLength(20).MaximumLength(200).When(c => c.Request is not null);
    }
}

/// <summary>
/// The signed-in External ID identity redeems an invitation: the identity is the caller's own (never a body field), so a code
/// stolen from a mailbox still needs a valid sign-in, and one code serves exactly one identity once. An invalid, used or expired
/// code is one and the same answer (verification failed).
/// </summary>
internal sealed class ExternalIdentityRedemption(DbSession session, RequestContext context, IClock clock)
{
    public async Task<Result<(ExternalUserRow User, InvitationRow Invitation)>> RegisterAsync(string code, string? displayName, CancellationToken cancellationToken)
    {
        if (context.Actor.Kind != ActorKind.User || context.OnBehalfOf is not null)
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.VerificationFailed, "Only the signed-in person redeems an invitation.");
        }

        var legalEntity = UserDirectory.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (await IdentityAccessStore.FindExternalByOidAsync(connection, session.Transaction, legalEntity, context.Actor.Id, cancellationToken).ConfigureAwait(false) is not null)
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.ExternalUserExists, "This identity is already registered; use link for a further invitation.");
        }

        var now = clock.Now;
        var invitation = await IdentityAccessStore.TryRedeemAsync(connection, session.Transaction, legalEntity, "Register", ExternalUsers.HashOf(code), context.Actor.Id, now, cancellationToken).ConfigureAwait(false);
        if (invitation is null)
        {
            return Failed();
        }

        var user = new ExternalUserRow
        {
            ExternalUserId = Guid.CreateVersion7(),
            LegalEntity = legalEntity,
            ExternalOid = context.Actor.Id,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            Status = "Active",
            CreatedAt = now,
            UpdatedAt = now,
        };
        if (!await IdentityAccessStore.TryInsertExternalAsync(connection, session.Transaction, user, cancellationToken).ConfigureAwait(false))
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.ExternalUserExists, "This identity is already registered; use link for a further invitation.");
        }

        await AddLinkAsync(connection, user.ExternalUserId, invitation, now, cancellationToken).ConfigureAwait(false);
        return (user, invitation);
    }

    public async Task<Result<(ExternalUserRow User, InvitationRow Invitation)>> LinkAsync(string code, CancellationToken cancellationToken)
    {
        if (context.Actor.Kind != ActorKind.User || context.OnBehalfOf is not null)
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.VerificationFailed, "Only the signed-in person redeems an invitation.");
        }

        var legalEntity = UserDirectory.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var user = await IdentityAccessStore.FindExternalByOidAsync(connection, session.Transaction, legalEntity, context.Actor.Id, cancellationToken).ConfigureAwait(false);
        if (user is not { Status: "Active" })
        {
            return Failed();
        }

        var now = clock.Now;
        var invitation = await IdentityAccessStore.TryRedeemAsync(connection, session.Transaction, legalEntity, "Register", ExternalUsers.HashOf(code), context.Actor.Id, now, cancellationToken).ConfigureAwait(false);
        if (invitation is null)
        {
            return Failed();
        }

        await AddLinkAsync(connection, user.ExternalUserId, invitation, now, cancellationToken).ConfigureAwait(false);
        return (user, invitation);
    }

    private async Task AddLinkAsync(NpgsqlConnection connection, Guid userId, InvitationRow invitation, Instant now, CancellationToken cancellationToken) =>
        await IdentityAccessStore.InsertLinkAsync(
            connection, session.Transaction,
            new LinkRow
            {
                LinkId = Guid.CreateVersion7(),
                ExternalUserId = userId,
                PartyRef = invitation.PartyRef,
                IntermediaryRef = invitation.IntermediaryRef,
                Roles = invitation.Roles,
                Scope = invitation.Scope,
                InvitationId = invitation.InvitationId,
                LinkedAt = now,
            },
            cancellationToken).ConfigureAwait(false);

    internal static DomainError Failed() => IdentityAccessErrors.Of(IdentityAccessErrors.VerificationFailed, "The code is not valid.");
}

internal sealed class RegisterExternalUserHandler(ExternalIdentityRedemption redemption, DbSession session) : ICommandHandler<RegisterExternalUser, ExternalUserRegisterResponse>
{
    public async Task<Result<ExternalUserRegisterResponse>> HandleAsync(RegisterExternalUser command, CancellationToken cancellationToken)
    {
        var result = await redemption.RegisterAsync(command.Request.RedemptionCode, command.Request.DisplayName, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error;
        }

        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return new ExternalUserRegisterResponse { ExternalUser = await ExternalUsers.ViewAsync(connection, session.Transaction, result.Value.User, cancellationToken).ConfigureAwait(false) };
    }
}

internal sealed class LinkExternalUserHandler(ExternalIdentityRedemption redemption, DbSession session) : ICommandHandler<LinkExternalUser, ExternalUserLinkResponse>
{
    public async Task<Result<ExternalUserLinkResponse>> HandleAsync(LinkExternalUser command, CancellationToken cancellationToken)
    {
        var result = await redemption.LinkAsync(command.Request.RedemptionCode, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error;
        }

        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return new ExternalUserLinkResponse { ExternalUser = await ExternalUsers.ViewAsync(connection, session.Transaction, result.Value.User, cancellationToken).ConfigureAwait(false) };
    }
}

internal sealed class RegisterExternalUserAuditor : ICommandAuditor<RegisterExternalUser, ExternalUserRegisterResponse>
{
    public CommandAuditFacts Describe(RegisterExternalUser command, Result<ExternalUserRegisterResponse>? result) => result is { IsSuccess: true } ok
        ? new CommandAuditFacts
        {
            ObjectRef = ExternalUsers.UserRef(ok.Value.ExternalUser.ExternalUserId),
            Changes = [ExternalUsers.Change("externalUser", null, "Active"), ExternalUsers.Change("links", null, ok.Value.ExternalUser.Links.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            BusinessKeys = BusinessKeys.Empty.With("externalUserId", ok.Value.ExternalUser.ExternalUserId.ToString("D")),
        }
        : new CommandAuditFacts();
}

internal sealed class LinkExternalUserAuditor : ICommandAuditor<LinkExternalUser, ExternalUserLinkResponse>
{
    public CommandAuditFacts Describe(LinkExternalUser command, Result<ExternalUserLinkResponse>? result) => result is { IsSuccess: true } ok
        ? new CommandAuditFacts
        {
            ObjectRef = ExternalUsers.UserRef(ok.Value.ExternalUser.ExternalUserId),
            Changes = [ExternalUsers.Change("links", null, ok.Value.ExternalUser.Links.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            BusinessKeys = BusinessKeys.Empty.With("externalUserId", ok.Value.ExternalUser.ExternalUserId.ToString("D")),
        }
        : new CommandAuditFacts();
}

// ---- plt.ExternalUser.recover ------------------------------------------------------------------------------------

internal sealed record RecoverExternalUser(ExternalUserRecoverRequest Request) : ICommand<ExternalUserRecoverResponse>;

internal sealed class RecoverExternalUserValidator : AbstractValidator<RecoverExternalUser>
{
    public RecoverExternalUserValidator()
    {
        RuleFor(c => c.Request).NotNull();
        When(c => c.Request is not null, () =>
        {
            RuleFor(c => c.Request).Must(r => (r.ExternalUserId is not null) ^ (r.RedemptionCode is not null))
                .WithMessage("Give either externalUserId and reason (issue) or redemptionCode (redeem).");
            RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(1024).When(c => c.Request.ExternalUserId is not null);
            RuleFor(c => c.Request.RedemptionCode).MinimumLength(20).MaximumLength(200).When(c => c.Request.RedemptionCode is not null);
        });
    }
}

/// <summary>
/// <c>plt.ExternalUser.recover</c>. Issue (an administrator, the same permission as an invitation) creates a one-hour recovery
/// code for the existing external user; redeem (the caller, signed in with the NEW External ID identity) rebinds the external user
/// to the caller. The code is never returned to an anonymous caller, so recovery cannot be started by whoever merely knows an
/// e-mail address (account takeover). TODO(hardening): disable the previous identity in Entra External ID through Graph in the same
/// step; PLT only rebinds its own link.
/// </summary>
internal sealed class RecoverExternalUserHandler(
    DbSession session, RequestContext context, IClock clock, IPermissionEvaluator permissions, IOptionsMonitor<IdentityAccessOptions> options)
    : ICommandHandler<RecoverExternalUser, ExternalUserRecoverResponse>
{
    public async Task<Result<ExternalUserRecoverResponse>> HandleAsync(RecoverExternalUser command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        return request.ExternalUserId is { } id
            ? await IssueAsync(id, request.Reason!.Trim(), cancellationToken).ConfigureAwait(false)
            : await RedeemAsync(request.RedemptionCode!, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<ExternalUserRecoverResponse>> IssueAsync(Guid id, string reason, CancellationToken cancellationToken)
    {
        // The route is open to the sign-in journeys (redeem); issuing is an administrator's act.
        if (context.Actor.Kind != ActorKind.User || context.OnBehalfOf is not null || !permissions.Has(context.Roles, "plt.ExternalUser.invite"))
        {
            return DomainError.Of(ModuleCode.PLT, PlatformErrors.AuthorityDenied, "Only an administrator issues a recovery code.");
        }

        var legalEntity = UserDirectory.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var user = await IdentityAccessStore.FindExternalAsync(connection, session.Transaction, legalEntity, id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return DomainError.Of(ModuleCode.PLT, PlatformErrors.NotFound, "The external user does not exist.");
        }

        if (user.Status != "Active")
        {
            return UserErrors.Of(UserErrors.InvalidTransition, $"A {user.Status} external user cannot be recovered.");
        }

        var now = clock.Now;
        var code = ExternalUsers.NewCode();
        var row = new InvitationRow
        {
            InvitationId = Guid.CreateVersion7(),
            LegalEntity = legalEntity,
            Kind = "Recover",
            CodeHash = ExternalUsers.HashOf(code),
            Roles = [],
            ExternalUserId = user.ExternalUserId,
            Reason = reason,
            Status = "Pending",
            CreatedBy = context.Actor.Id,
            CreatedAt = now,
            ExpiresAt = now.Plus(TimeSpan.FromMinutes(Math.Max(5, options.CurrentValue.RecoveryMinutes))),
        };
        await IdentityAccessStore.InsertInvitationAsync(connection, session.Transaction, row, cancellationToken).ConfigureAwait(false);
        context.Reason = reason;
        return new ExternalUserRecoverResponse { Status = ExternalUserRecoverResponse.StatusValue.Issued, RecoveryCode = code, Invitation = row.ToView(now) };
    }

    private async Task<Result<ExternalUserRecoverResponse>> RedeemAsync(string code, CancellationToken cancellationToken)
    {
        if (context.Actor.Kind != ActorKind.User || context.OnBehalfOf is not null)
        {
            return ExternalIdentityRedemption.Failed();
        }

        var legalEntity = UserDirectory.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.Now;
        var invitation = await IdentityAccessStore.TryRedeemAsync(connection, session.Transaction, legalEntity, "Recover", ExternalUsers.HashOf(code), context.Actor.Id, now, cancellationToken).ConfigureAwait(false);
        if (invitation?.ExternalUserId is not { } userId
            || !await IdentityAccessStore.TryRebindAsync(connection, session.Transaction, userId, context.Actor.Id, now, cancellationToken).ConfigureAwait(false))
        {
            return ExternalIdentityRedemption.Failed();
        }

        var user = await IdentityAccessStore.FindExternalAsync(connection, session.Transaction, legalEntity, userId, cancellationToken).ConfigureAwait(false)
                   ?? throw new InvalidOperationException("The recovered external user vanished.");
        return new ExternalUserRecoverResponse
        {
            Status = ExternalUserRecoverResponse.StatusValue.Recovered,
            ExternalUser = await ExternalUsers.ViewAsync(connection, session.Transaction, user, cancellationToken).ConfigureAwait(false),
        };
    }
}

internal sealed class RecoverExternalUserAuditor : ICommandAuditor<RecoverExternalUser, ExternalUserRecoverResponse>
{
    public CommandAuditFacts Describe(RecoverExternalUser command, Result<ExternalUserRecoverResponse>? result)
    {
        if (result is not { IsSuccess: true } ok)
        {
            return new CommandAuditFacts();
        }

        var issued = ok.Value.Status == ExternalUserRecoverResponse.StatusValue.Issued;
        var userId = ok.Value.Invitation?.ExternalUserId ?? ok.Value.ExternalUser?.ExternalUserId;
        return new CommandAuditFacts
        {
            ObjectRef = userId is { } id ? ExternalUsers.UserRef(id) : null,
            Changes = [ExternalUsers.Change("recovery", null, issued ? "Issued" : "Recovered")],
            BusinessKeys = userId is { } key ? BusinessKeys.Empty.With("externalUserId", key.ToString("D")) : BusinessKeys.Empty,
        };
    }
}
