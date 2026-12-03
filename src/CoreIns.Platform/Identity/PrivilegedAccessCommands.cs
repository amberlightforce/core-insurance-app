using CoreIns.Platform.Approvals;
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

/// <summary>Shared pieces of the privileged-access commands.</summary>
internal static class PrivilegedAccess
{
    public const string ApprovePermission = "plt.PrivilegedAccess.approve";

    public static ObjectRef Ref(Guid id) => new(ModuleCode.PLT, "PrivilegedAccess", id.ToString("D"));

    public static CommandAuditFacts Facts(Guid? id, params AuditChange[] changes) => new()
    {
        ObjectRef = id is { } key ? Ref(key) : null,
        Changes = changes,
        BusinessKeys = id is { } business ? BusinessKeys.Empty.With("accessId", business.ToString("D")) : BusinessKeys.Empty,
    };

    /// <summary>
    /// The roles the caller holds from the identity provider alone. An elevation never counts here: nobody approves, or rejects
    /// somebody else's, request on the strength of an elevation (no chains of self-granted authority).
    /// </summary>
    public static IEnumerable<string> BaseRoles(RequestContext context) => context.Roles.Except(context.ElevatedRoles, StringComparer.Ordinal);

    public static bool IsPerson(RequestContext context) => context.Actor.Kind == ActorKind.User && context.OnBehalfOf is null;
}

// ---- plt.PrivilegedAccess.request --------------------------------------------------------------------------------

internal sealed record RequestPrivilegedAccess(PrivilegedAccessRequestRequest Request) : ICommand<PrivilegedAccessRequestResponse>;

internal sealed class RequestPrivilegedAccessValidator : AbstractValidator<RequestPrivilegedAccess>
{
    public RequestPrivilegedAccessValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.Role).NotEmpty().MaximumLength(128).When(c => c.Request is not null);
        RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(1024).When(c => c.Request is not null);
        RuleFor(c => c.Request.DurationMinutes).InclusiveBetween(1, 1440).When(c => c.Request is not null);
    }
}

/// <summary>
/// <c>plt.PrivilegedAccess.request</c>: the caller asks to hold an elevatable role for a limited time. Nothing changes until a
/// second person approves. Only a signed-in person asks (never a service or an agent acting for someone), only for a role on the
/// configured list, never for a role they already hold, and one open request per role.
/// </summary>
internal sealed class RequestPrivilegedAccessHandler(DbSession session, RequestContext context, IClock clock, IOptionsMonitor<IdentityAccessOptions> options)
    : ICommandHandler<RequestPrivilegedAccess, PrivilegedAccessRequestResponse>
{
    public async Task<Result<PrivilegedAccessRequestResponse>> HandleAsync(RequestPrivilegedAccess command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (!PrivilegedAccess.IsPerson(context))
        {
            return UserErrors.Of(UserErrors.Sod, "Only a signed-in person requests privileged access.");
        }

        var settings = options.CurrentValue;
        var role = request.Role.Trim();
        if (!settings.ElevatableRoles.Contains(role, StringComparer.Ordinal))
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.RoleNotElevatable, $"{role} cannot be held through an elevation.");
        }

        if (request.DurationMinutes > Math.Min(settings.MaxElevationMinutes, 1440))
        {
            return IdentityAccessErrors.Invalid($"durationMinutes is above the allowed {Math.Min(settings.MaxElevationMinutes, 1440)}.");
        }

        if (context.Roles.Contains(role, StringComparer.Ordinal))
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.RoleAlreadyHeld, $"You already hold {role}.");
        }

        var row = new PrivilegedAccessRow
        {
            AccessId = Guid.CreateVersion7(),
            LegalEntity = UserDirectory.LegalEntityOf(context),
            Role = role,
            Reason = request.Reason.Trim(),
            DurationMinutes = request.DurationMinutes,
            Status = "Requested",
            RequestedBy = context.Actor.Id,
            RequestedAt = clock.Now,
            UseCount = 0,
        };
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (!await IdentityAccessStore.TryInsertAccessAsync(connection, session.Transaction, row, cancellationToken).ConfigureAwait(false))
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.AccessOpen, $"There is already an open request or elevation to {role}.");
        }

        context.Reason = row.Reason;
        return new PrivilegedAccessRequestResponse { PrivilegedAccess = row.ToView() };
    }
}

internal sealed class RequestPrivilegedAccessAuditor : ICommandAuditor<RequestPrivilegedAccess, PrivilegedAccessRequestResponse>
{
    public CommandAuditFacts Describe(RequestPrivilegedAccess command, Result<PrivilegedAccessRequestResponse>? result) => result is { IsSuccess: true } ok
        ? PrivilegedAccess.Facts(ok.Value.PrivilegedAccess.AccessId,
            UserDirectory.Change("status", null, "Requested"), UserDirectory.Change("role", null, ok.Value.PrivilegedAccess.Role),
            UserDirectory.Change("durationMinutes", null, ok.Value.PrivilegedAccess.DurationMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)))
        : PrivilegedAccess.Facts(null);
}

// ---- plt.PrivilegedAccess.approve --------------------------------------------------------------------------------

internal sealed record ApprovePrivilegedAccess(PrivilegedAccessApproveRequest Request) : ICommand<PrivilegedAccessApproveResponse>;

internal sealed class ApprovePrivilegedAccessValidator : AbstractValidator<ApprovePrivilegedAccess>
{
    public ApprovePrivilegedAccessValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.Comment).MaximumLength(1024).When(c => c.Request is not null);
    }
}

/// <summary>
/// <c>plt.PrivilegedAccess.approve</c>: a second person starts the window. Refused: the requester themselves (four eyes), any
/// service or AI agent (also one acting through a delegation), anyone whose approving authority rests only on an elevation, a
/// request that is no longer open, and a role that is no longer on the elevatable list. The window starts at the approval and the
/// database refuses to move or extend it afterwards.
/// </summary>
internal sealed class ApprovePrivilegedAccessHandler(
    DbSession session, RequestContext context, IClock clock, IPermissionEvaluator permissions, IOptionsMonitor<IdentityAccessOptions> options)
    : ICommandHandler<ApprovePrivilegedAccess, PrivilegedAccessApproveResponse>
{
    public async Task<Result<PrivilegedAccessApproveResponse>> HandleAsync(ApprovePrivilegedAccess command, CancellationToken cancellationToken)
    {
        if (!PrivilegedAccess.IsPerson(context))
        {
            return UserErrors.Of(ApprovalErrors.CheckerMustBeHuman, "Services and AI agents never approve privileged access.");
        }

        if (!permissions.Has(PrivilegedAccess.BaseRoles(context), PrivilegedAccess.ApprovePermission))
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.ApproverNotBaseRole, "Approval must rest on a role from the identity provider, not on an elevation.");
        }

        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await IdentityAccessStore.FindAccessAsync(connection, session.Transaction, UserDirectory.LegalEntityOf(context), command.Request.AccessId, forUpdate: true, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return UserErrors.NotFound("privileged access request");
        }

        if (string.Equals(row.RequestedBy, context.Actor.Id, StringComparison.OrdinalIgnoreCase))
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.ReviewerConflict, "You cannot approve your own request.");
        }

        var now = clock.Now;
        var settings = options.CurrentValue;
        if (row.Status != "Requested" || row.RequestedAt.Plus(TimeSpan.FromMinutes(settings.RequestTtlMinutes)) <= now)
        {
            return UserErrors.Of(UserErrors.InvalidTransition, $"A {row.Status} request cannot be approved" + (row.Status == "Requested" ? " (it waited too long)." : "."));
        }

        if (!settings.ElevatableRoles.Contains(row.Role, StringComparer.Ordinal))
        {
            return IdentityAccessErrors.Of(IdentityAccessErrors.RoleNotElevatable, $"{row.Role} cannot be held through an elevation.");
        }

        if (!await IdentityAccessStore.TryApproveAsync(connection, session.Transaction, row.AccessId, context.Actor.Id, now, cancellationToken).ConfigureAwait(false))
        {
            return UserErrors.Of(UserErrors.InvalidTransition, "The request is no longer open.");
        }

        context.Reason = command.Request.Comment;
        var approved = await IdentityAccessStore.FindAccessAsync(connection, session.Transaction, row.LegalEntity, row.AccessId, forUpdate: false, cancellationToken).ConfigureAwait(false);
        return new PrivilegedAccessApproveResponse { PrivilegedAccess = approved!.ToView() };
    }
}

internal sealed class ApprovePrivilegedAccessAuditor : ICommandAuditor<ApprovePrivilegedAccess, PrivilegedAccessApproveResponse>
{
    public CommandAuditFacts Describe(ApprovePrivilegedAccess command, Result<PrivilegedAccessApproveResponse>? result) => result is { IsSuccess: true } ok
        ? PrivilegedAccess.Facts(ok.Value.PrivilegedAccess.AccessId,
            UserDirectory.Change("status", "Requested", "Approved"), UserDirectory.Change("role", null, ok.Value.PrivilegedAccess.Role),
            UserDirectory.Change("expiresAt", null, ok.Value.PrivilegedAccess.ExpiresAt?.ToString()))
        : PrivilegedAccess.Facts(command.Request?.AccessId);
}

// ---- plt.PrivilegedAccess.revoke ---------------------------------------------------------------------------------

internal sealed record RevokePrivilegedAccess(PrivilegedAccessRevokeRequest Request) : ICommand<PrivilegedAccessRevokeResponse>;

internal sealed class RevokePrivilegedAccessValidator : AbstractValidator<RevokePrivilegedAccess>
{
    public RevokePrivilegedAccessValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(1024).When(c => c.Request is not null);
    }
}

/// <summary>
/// <c>plt.PrivilegedAccess.revoke</c>: ends an approved elevation at once, or rejects a pending request. The requester may end
/// their own; anyone else needs the approving authority from the identity provider. Ending access is always safe, so no second
/// person is needed. It takes effect on the very next request (the roles are read per request).
/// </summary>
internal sealed class RevokePrivilegedAccessHandler(DbSession session, RequestContext context, IClock clock, IPermissionEvaluator permissions)
    : ICommandHandler<RevokePrivilegedAccess, PrivilegedAccessRevokeResponse>
{
    public async Task<Result<PrivilegedAccessRevokeResponse>> HandleAsync(RevokePrivilegedAccess command, CancellationToken cancellationToken)
    {
        if (!PrivilegedAccess.IsPerson(context))
        {
            return UserErrors.Of(UserErrors.Sod, "Only a signed-in person ends privileged access.");
        }

        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await IdentityAccessStore.FindAccessAsync(connection, session.Transaction, UserDirectory.LegalEntityOf(context), command.Request.AccessId, forUpdate: true, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return UserErrors.NotFound("privileged access request");
        }

        var own = string.Equals(row.RequestedBy, context.Actor.Id, StringComparison.OrdinalIgnoreCase);
        if (!own && !permissions.Has(PrivilegedAccess.BaseRoles(context), PrivilegedAccess.ApprovePermission))
        {
            return UserErrors.Of(UserErrors.Sod, "Only the requester or an administrator ends privileged access.");
        }

        var to = row.Status switch
        {
            "Requested" => "Rejected",
            "Approved" => "Revoked",
            _ => null,
        };
        var now = clock.Now;
        if (to is null || !await IdentityAccessStore.TryEndAsync(connection, session.Transaction, row.AccessId, row.Status, to, context.Actor.Id, command.Request.Reason.Trim(), now, cancellationToken).ConfigureAwait(false))
        {
            return UserErrors.Of(UserErrors.InvalidTransition, $"A {row.Status} request cannot be revoked.");
        }

        context.Reason = command.Request.Reason;
        return new PrivilegedAccessRevokeResponse
        {
            PrivilegedAccess = (row with { Status = to, EndedAt = now, EndedBy = context.Actor.Id, EndReason = command.Request.Reason.Trim() }).ToView(),
        };
    }
}

internal sealed class RevokePrivilegedAccessAuditor : ICommandAuditor<RevokePrivilegedAccess, PrivilegedAccessRevokeResponse>
{
    public CommandAuditFacts Describe(RevokePrivilegedAccess command, Result<PrivilegedAccessRevokeResponse>? result) => result is { IsSuccess: true } ok
        ? PrivilegedAccess.Facts(ok.Value.PrivilegedAccess.AccessId, UserDirectory.Change("status", null, ok.Value.PrivilegedAccess.Status.ToString()))
        : PrivilegedAccess.Facts(command.Request?.AccessId);
}
