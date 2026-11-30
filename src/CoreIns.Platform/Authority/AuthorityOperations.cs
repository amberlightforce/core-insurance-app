using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Platform.Approvals;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Authorization;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Contracts.Common;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Identity;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using ApiCheckRequest = CoreIns.Platform.Contracts.Api.AuthorityCheckRequest;

namespace CoreIns.Platform.Authority;

/// <summary>Permission names (<c>x-permission</c>) of the authority operations (BO-PLT-03), granted in <c>Platform:Permissions</c>.</summary>
internal static class AuthorityPermissions
{
    public const string Check = "plt.Authority.check";
    public const string AttachDecision = "plt.Authority.attachDecision";
    public const string WhoCanApprove = "plt.Authority.whoCanApprove";
    public const string RegisterType = "plt.AuthorityType.register";
    public const string PolicyEvaluate = "plt.Policy.evaluate";
}

/// <summary>Error names of the authority operations.</summary>
internal static class AuthorityApiErrors
{
    public const string CheckExpired = "CHECK-EXPIRED";
    public const string CheckAttached = "CHECK-ATTACHED";
    public const string CheckNotAllowed = "CHECK-NOT-ALLOWED";

    public static DomainError Of(string name, string detail) => DomainError.Of(ModuleCode.PLT, name, detail);

    public static DomainError Invalid(string detail) => DomainError.Of(ModuleCode.PLT, PlatformErrors.Validation, detail);
}

/// <summary>Shared parsing and role resolution of the authority operations.</summary>
internal static class AuthorityApi
{
    /// <summary>How long a stored check can be attached to a decision.</summary>
    public static readonly TimeSpan CheckLifetime = TimeSpan.FromHours(1);

    /// <summary><c>validAt</c> (query): null = now, a date = the end of that Athens business day (D-SLC-13), an instant as given.</summary>
    public static bool TryValidAt(string? text, Instant now, out Instant validAt)
    {
        validAt = now;
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        if (BusinessDate.TryParse(text, out var date))
        {
            var next = date.AddDays(1).StartOfDayIn(BusinessTimeZone.Athens);
            validAt = next - TimeSpan.FromSeconds(1);
            return true;
        }

        return Instant.TryParse(text, out validAt);
    }

    public static ActorRef ToActorRef(Actor actor) => new(actor.Kind switch
    {
        Actor.KindValue.User => ActorKind.User,
        Actor.KindValue.Service => ActorKind.Service,
        _ => ActorKind.AiAgent,
    }, actor.Id);

    /// <summary>
    /// The roles of an actor: the caller's token roles when it is the caller, otherwise the roles of the user directory
    /// (null when the person is unknown; empty for services and AI agents, who hold no roles).
    /// TODO(hardening): directory roles do not include Entra app roles of people who have not signed in through a grant.
    /// </summary>
    public static async Task<(IReadOnlyCollection<string>? Roles, DirectoryUser? User)> RolesOfAsync(
        ActorRef actor, RequestContext context, IUserDirectoryReader directory, CancellationToken cancellationToken)
    {
        if (actor == context.Actor)
        {
            return (context.Roles, null);
        }

        if (actor.Kind != ActorKind.User)
        {
            return ([], null);
        }

        var user = await directory.FindByOidAsync(actor.Id, cancellationToken).ConfigureAwait(false);
        return (user?.Roles, user);
    }

    /// <summary>The dimension values of a check, typed by the registered definition; the problem when one does not fit.</summary>
    public static string? TryDimensions(
        AuthorityTypeDefinition definition, IReadOnlyDictionary<string, JsonElement> raw, out Dictionary<string, DimensionValue> dimensions)
    {
        dimensions = new Dictionary<string, DimensionValue>(StringComparer.Ordinal);
        foreach (var (name, element) in raw)
        {
            var declared = definition.Dimensions.FirstOrDefault(d => d.Name == name);
            if (declared is null)
            {
                return $"Authority type {definition.Code} has no dimension '{name}'.";
            }

            try
            {
                dimensions[name] = declared.Kind switch
                {
                    DimensionKind.Money when element.ValueKind == JsonValueKind.Object => DimensionValue.Of(element.Deserialize<Money>()),
                    DimensionKind.Number when element.ValueKind == JsonValueKind.String && DecimalText.TryParse(element.GetString(), out var number) => DimensionValue.Of(number),
                    DimensionKind.Code when element.ValueKind == JsonValueKind.String && element.GetString() is { Length: > 0 } code => DimensionValue.OfCodes(code),
                    DimensionKind.Flag when element.ValueKind is JsonValueKind.True or JsonValueKind.False => DimensionValue.Of(element.GetBoolean()),
                    _ => throw new FormatException(),
                };
            }
            catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException or OverflowException)
            {
                return $"Dimension '{name}' of {definition.Code} must be a {declared.Kind} value.";
            }
        }

        return null;
    }
}

/// <summary><c>plt.Authority.check</c> over HTTP (BO-PLT-03): the decision is stored (one hour) so the executed decision can be attached.</summary>
internal sealed record CheckAuthority(ApiCheckRequest Request, string? ValidAt) : ICommand<AuthorityCheckResponse>;

internal sealed class CheckAuthorityValidator : AbstractValidator<CheckAuthority>
{
    public CheckAuthorityValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.AuthorityType).NotEmpty().MaximumLength(128).When(c => c.Request is not null);
        RuleFor(c => c.Request.Actor).NotNull().When(c => c.Request is not null);
        RuleFor(c => c.Request.Actor.Id).NotEmpty().MaximumLength(200).When(c => c.Request?.Actor is not null);
        RuleFor(c => c.Request.Dimensions).NotNull().When(c => c.Request is not null);
    }
}

internal sealed class CheckAuthorityHandler(
    DbSession session, RequestContext context, IClock clock, IAuthorityService authority, IAuthorityTypeRegistry registry, IUserDirectoryReader directory)
    : ICommandHandler<CheckAuthority, AuthorityCheckResponse>
{
    public async Task<Result<AuthorityCheckResponse>> HandleAsync(CheckAuthority command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (!AuthorityTypeCode.TryParse(request.AuthorityType, out var code) || !registry.TryGet(code, out var definition))
        {
            return DomainError.Of(ModuleCode.PLT, PlatformErrors.UnknownAuthorityType, $"Authority type {request.AuthorityType} is not registered.");
        }

        var now = clock.Now;
        if (!AuthorityApi.TryValidAt(command.ValidAt, now, out var validAt))
        {
            return AuthorityApiErrors.Invalid("validAt must be a date (yyyy-MM-dd) or an RFC 3339 UTC instant.");
        }

        if (AuthorityApi.TryDimensions(definition, request.Dimensions, out var dimensions) is { } problem)
        {
            return AuthorityApiErrors.Invalid(problem);
        }

        var actor = AuthorityApi.ToActorRef(request.Actor);
        var (roles, _) = await AuthorityApi.RolesOfAsync(actor, context, directory, cancellationToken).ConfigureAwait(false);
        var result = await authority.CheckAsync(
            new AuthorityCheckRequest(actor, roles ?? [], code, dimensions, request.ObjectRef, validAt), cancellationToken).ConfigureAwait(false);

        var legalEntity = UserDirectory.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var sql = new NpgsqlCommand(
            """
            INSERT INTO plt.authority_check (check_id, legal_entity, authority_type, actor_kind, actor_id, requested_by_kind, requested_by_id, decision, reason_code, source_grant,
              object_module, object_type, object_id, valid_at, checked_at)
            VALUES (@id, @le, @type, @akind, @aid, @rkind, @rid, @decision, @reason, @grant, @om, @ot, @oi, @valid, @checked)
            """,
            connection, session.Transaction);
        sql.Parameters.AddWithValue("id", result.CheckId.Value);
        sql.Parameters.AddWithValue("le", legalEntity);
        sql.Parameters.AddWithValue("type", code.Value);
        sql.Parameters.AddWithValue("akind", actor.KindCode);
        sql.Parameters.AddWithValue("aid", actor.Id);
        sql.Parameters.AddWithValue("rkind", context.Actor.KindCode);
        sql.Parameters.AddWithValue("rid", context.Actor.Id);
        sql.Parameters.AddWithValue("decision", result.Decision.ToString().ToUpperInvariant());
        sql.Parameters.AddWithValue("reason", result.ReasonCode);
        sql.Parameters.AddWithValue("grant", (object?)result.SourceGrant ?? DBNull.Value);
        sql.Parameters.AddWithValue("om", request.ObjectRef is { } o ? o.Module.ToString() : DBNull.Value);
        sql.Parameters.AddWithValue("ot", (object?)request.ObjectRef?.Type ?? DBNull.Value);
        sql.Parameters.AddWithValue("oi", (object?)request.ObjectRef?.Id ?? DBNull.Value);
        sql.Parameters.AddWithValue("valid", result.ValidAt.ToUtcDateTime());
        sql.Parameters.AddWithValue("checked", result.CheckedAt.ToUtcDateTime());
        await sql.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return new AuthorityCheckResponse
        {
            Decision = result.Decision switch
            {
                AuthorityDecision.Allow => AuthorityCheckResponse.DecisionValue.Allow,
                AuthorityDecision.Refer => AuthorityCheckResponse.DecisionValue.Refer,
                _ => AuthorityCheckResponse.DecisionValue.Deny,
            },
            ReasonCode = result.ReasonCode,
            Limit = LimitOf(result),
            SourceGrantId = null,
            ReferralTargets = result.ReferralTargets.Count == 0
                ? null
                : [.. result.ReferralTargets.Select(t => t.Kind == "ROLE"
                    ? new AuthorityCheckResponse.ReferralTargetItem { RoleCode = t.Id }
                    : new AuthorityCheckResponse.ReferralTargetItem { UserId = Guid.TryParse(t.Id, out var user) ? UserId.From(user) : null })],
            CheckId = result.CheckId.Value,
        };
    }

    // TODO(hardening): the grant ids are configuration names, not UUIDs, so SourceGrantId stays empty and the grant is only stored on the check row.
    private static MoneyOrDecimal? LimitOf(AuthorityCheckResult result) =>
        result.ApplicableLimits.FirstOrDefault(l => l.Value is { Kind: DimensionKind.Money or DimensionKind.Number })?.Value is { } v
            ? v.Money is { } money ? MoneyOrDecimal.From(money) : MoneyOrDecimal.From(v.Number!.Value)
            : null;
}

/// <summary><c>plt.Authority.attachDecision</c>: links an ALLOW check to the decision that was executed under it.</summary>
internal sealed record AttachAuthorityDecision(AuthorityAttachDecisionRequest Request) : ICommand<AuthorityAttachDecisionResponse>;

internal sealed class AttachAuthorityDecisionValidator : AbstractValidator<AttachAuthorityDecision>
{
    public AttachAuthorityDecisionValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.CheckId).NotEmpty().When(c => c.Request is not null);
        RuleFor(c => c.Request.DecisionRef).NotNull().When(c => c.Request is not null);
    }
}

internal sealed class AttachAuthorityDecisionHandler(DbSession session, RequestContext context, IClock clock)
    : ICommandHandler<AttachAuthorityDecision, AuthorityAttachDecisionResponse>
{
    public async Task<Result<AuthorityAttachDecisionResponse>> HandleAsync(AttachAuthorityDecision command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var legalEntity = UserDirectory.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var find = new NpgsqlCommand(
            """
            SELECT decision, checked_at, decision_module, decision_type, decision_id, attached_at FROM plt.authority_check
            WHERE check_id = @id AND legal_entity = @le AND requested_by_kind = @kind AND requested_by_id = @actor FOR UPDATE
            """,
            connection, session.Transaction);
        find.Parameters.AddWithValue("id", request.CheckId);
        find.Parameters.AddWithValue("le", legalEntity);
        find.Parameters.AddWithValue("kind", context.Actor.KindCode);
        find.Parameters.AddWithValue("actor", context.Actor.Id);
        string decision;
        Instant checkedAt;
        string? module, type, id;
        Instant? attachedAt;
        await using (var reader = await find.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                // Another caller's check is "not found" too: a check can only be attached by the one who ran it.
                return DomainError.Of(ModuleCode.PLT, PlatformErrors.NotFound, "The authority check does not exist.");
            }

            decision = reader.GetString(0);
            checkedAt = Instant.FromUtcDateTime(reader.GetFieldValue<DateTime>(1));
            module = reader.IsDBNull(2) ? null : reader.GetString(2);
            type = reader.IsDBNull(3) ? null : reader.GetString(3);
            id = reader.IsDBNull(4) ? null : reader.GetString(4);
            attachedAt = reader.IsDBNull(5) ? null : Instant.FromUtcDateTime(reader.GetFieldValue<DateTime>(5));
        }

        var now = clock.Now;
        var wanted = request.DecisionRef;
        if (attachedAt is { } already)
        {
            // Same decision again: the same answer (idempotent); another decision: refused.
            return module == wanted.Module.ToString() && type == wanted.Type && id == wanted.Id
                ? new AuthorityAttachDecisionResponse { CheckId = request.CheckId, DecisionRef = wanted, AttachedAt = already }
                : AuthorityApiErrors.Of(AuthorityApiErrors.CheckAttached, "The check is already attached to another decision.");
        }

        if (decision != "ALLOW")
        {
            return AuthorityApiErrors.Of(AuthorityApiErrors.CheckNotAllowed, $"Only an ALLOW check can be attached to an executed decision (this one is {decision}).");
        }

        if (now - checkedAt > AuthorityApi.CheckLifetime)
        {
            return AuthorityApiErrors.Of(AuthorityApiErrors.CheckExpired, "The check is older than one hour; check again before executing.");
        }

        await using var update = new NpgsqlCommand(
            "UPDATE plt.authority_check SET decision_module = @m, decision_type = @t, decision_id = @i, attached_at = @now WHERE check_id = @id",
            connection, session.Transaction);
        update.Parameters.AddWithValue("m", wanted.Module.ToString());
        update.Parameters.AddWithValue("t", wanted.Type);
        update.Parameters.AddWithValue("i", wanted.Id);
        update.Parameters.AddWithValue("now", now.ToUtcDateTime());
        update.Parameters.AddWithValue("id", request.CheckId);
        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return new AuthorityAttachDecisionResponse { CheckId = request.CheckId, DecisionRef = wanted, AttachedAt = now };
    }
}

internal sealed class AttachAuthorityDecisionAuditor : ICommandAuditor<AttachAuthorityDecision, AuthorityAttachDecisionResponse>
{
    public CommandAuditFacts Describe(AttachAuthorityDecision command, Result<AuthorityAttachDecisionResponse>? result) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.PLT, "AuthorityCheck", command.Request?.CheckId.ToString("D") ?? "unknown"),
        Changes = result is { IsSuccess: true } ok
            ? [new AuditChange("decisionRef", null, JsonValue.Create(ok.Value.DecisionRef.ToString()))]
            : [],
    };
}

/// <summary><c>plt.AuthorityType.register</c>: registers an authority type at run time (administrator only).</summary>
internal sealed record RegisterAuthorityType(AuthorityTypeRegisterRequest Request) : ICommand<AuthorityTypeRegisterResponse>;

internal sealed class RegisterAuthorityTypeValidator : AbstractValidator<RegisterAuthorityType>
{
    public RegisterAuthorityTypeValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.Code).NotEmpty().Matches(@"^[A-Z]{2,3}\.[A-Z0-9_]{2,64}$").When(c => c.Request is not null);
        RuleFor(c => c.Request.NameEl).NotEmpty().MaximumLength(200).When(c => c.Request is not null);
        RuleFor(c => c.Request.NameEn).NotEmpty().MaximumLength(200).When(c => c.Request is not null);
        RuleFor(c => c.Request.Dimensions).NotNull().Must(d => d.Count <= 20).When(c => c.Request is not null);
        RuleForEach(c => c.Request.Dimensions).ChildRules(d => d.RuleFor(x => x.Name).NotEmpty().Matches("^[a-z][A-Za-z0-9]{0,63}$"))
            .When(c => c.Request?.Dimensions is not null);
        RuleFor(c => c.Request.Dimensions)
            .Must(d => d.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() == d.Count)
            .WithMessage("Dimension names must be unique.")
            .When(c => c.Request?.Dimensions is not null);
    }
}

/// <summary>
/// Registers into the in-memory registry, so a type registered over HTTP is gone after a restart.
/// TODO(hardening): persist runtime types and load them at start; one API node learns of a type only through its own call.
/// </summary>
internal sealed class RegisterAuthorityTypeHandler(IAuthorityTypeRegistry registry) : ICommandHandler<RegisterAuthorityType, AuthorityTypeRegisterResponse>
{
    public Task<Result<AuthorityTypeRegisterResponse>> HandleAsync(RegisterAuthorityType command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var code = AuthorityTypeCode.Parse(request.Code);
        var definition = new AuthorityTypeDefinition(
            code, request.OwningModule, new LocalizedText(request.NameEl, request.NameEn),
            [.. request.Dimensions.Select(d => new AuthorityDimensionDefinition(d.Name, d.Kind switch
            {
                AuthorityTypeRegisterRequest.DimensionItem.KindValue.Money => DimensionKind.Money,
                AuthorityTypeRegisterRequest.DimensionItem.KindValue.Number => DimensionKind.Number,
                AuthorityTypeRegisterRequest.DimensionItem.KindValue.Code => DimensionKind.Code,
                _ => DimensionKind.Flag,
            }))]);
        var existed = registry.TryGet(code, out _);
        try
        {
            registry.Register(definition);
        }
        catch (DomainException ex)
        {
            return Task.FromResult<Result<AuthorityTypeRegisterResponse>>(ex.Error);
        }

        return Task.FromResult<Result<AuthorityTypeRegisterResponse>>(
            new AuthorityTypeRegisterResponse { Code = code.Value, OwningModule = request.OwningModule, AlreadyRegistered = existed });
    }
}

internal sealed class RegisterAuthorityTypeAuditor : ICommandAuditor<RegisterAuthorityType, AuthorityTypeRegisterResponse>
{
    public CommandAuditFacts Describe(RegisterAuthorityType command, Result<AuthorityTypeRegisterResponse>? result) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.PLT, "AuthorityType", command.Request?.Code ?? "unknown"),
        Changes = result is { IsSuccess: true } ok
            ? [new AuditChange("owningModule", null, JsonValue.Create(ok.Value.OwningModule.ToString())), new AuditChange("alreadyRegistered", null, JsonValue.Create(ok.Value.AlreadyRegistered))]
            : [],
    };
}

/// <summary>Reads of the authority API: <c>plt.Authority.whoCanApprove</c> and <c>plt.Policy.evaluate</c>.</summary>
internal sealed class AuthorityQueries(
    DbSession session, RequestContext context, IClock clock, IAuthorityTypeRegistry registry, IAuthorityGrantReader grants,
    IUserDirectoryReader directory, IPermissionEvaluator permissions, IOptionsMonitor<PermissionOptions> permissionOptions)
{
    /// <summary>
    /// The active directory users whose grants of the type cover the dimensions of the approval request (all grants of the type
    /// without a request); the maker, editors and their principals are left out (REQ-PLT-115).
    /// </summary>
    public async Task<Result<AuthorityWhoCanApproveResponse>> WhoCanApproveAsync(
        string? authorityType, Guid? approvalRequestId, string? validAtText, CancellationToken cancellationToken)
    {
        if (!AuthorityTypeCode.TryParse(authorityType ?? string.Empty, out var code) || !registry.TryGet(code, out _))
        {
            return DomainError.Of(ModuleCode.PLT, PlatformErrors.UnknownAuthorityType, $"Authority type {authorityType} is not registered.");
        }

        var now = clock.Now;
        if (!AuthorityApi.TryValidAt(validAtText, now, out var validAt))
        {
            return AuthorityApiErrors.Invalid("validAt must be a date (yyyy-MM-dd) or an RFC 3339 UTC instant.");
        }

        Dictionary<string, DimensionValue>? dimensions = null;
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        if (approvalRequestId is { } requestId)
        {
            var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var row = await ApprovalStore.FindAsync(connection, session.Transaction, UserDirectory.LegalEntityOf(context), requestId, cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                return DomainError.Of(ModuleCode.PLT, PlatformErrors.NotFound, "The approval request does not exist.");
            }

            if (row.AuthorityType != code.Value)
            {
                return AuthorityApiErrors.Invalid($"The approval request needs authority {row.AuthorityType}, not {code}.");
            }

            dimensions = ApprovalDimensions.Of(row.AuthorityAmount, row.AuthorityCodes);
            excluded.UnionWith(row.MakerKeys);
            excluded.UnionWith(row.Editors);
        }

        var covering = grants.GrantsOf(code, validAt, dimensions);
        var users = (await directory.AllAsync(cancellationToken).ConfigureAwait(false)).Where(u => u.IsActive).ToList();
        var approvers = new List<AuthorityWhoCanApproveResponse.ApproverItem>();
        foreach (var grant in covering)
        {
            var holders = grant.Role is { } role
                ? users.Where(u => u.Roles.Contains(role))
                : users.Where(u => string.Equals(u.EntraOid, grant.User, StringComparison.Ordinal));
            foreach (var holder in holders.Where(u => !excluded.Contains($"USER:{u.EntraOid}")))
            {
                approvers.Add(new AuthorityWhoCanApproveResponse.ApproverItem
                {
                    UserId = holder.EntraOid, DisplayName = holder.DisplayName, GrantId = grant.Id, RoleCode = grant.Role,
                });
            }
        }

        return new AuthorityWhoCanApproveResponse
        {
            AuthorityType = code.Value,
            Approvers = approvers,
            ReferralRoles = [.. covering.Where(g => g.Role is not null).Select(g => g.Role!).Distinct(StringComparer.Ordinal)],
        };
    }

    /// <summary>RBAC from the permission catalogue and one attribute rule: a <c>legalEntity</c> attribute must be the caller's legal entity.</summary>
    public async Task<PolicyEvaluateResponse> EvaluateAsync(PolicyEvaluateRequest request, CancellationToken cancellationToken)
    {
        var grantedRoles = permissionOptions.CurrentValue.Grants.TryGetValue(request.Action, out var held) ? held : null;
        var version = Version(request.Action, grantedRoles);
        PolicyEvaluateResponse Answer(bool permit, string reason) => new()
        {
            Decision = permit ? PolicyEvaluateResponse.DecisionValue.Permit : PolicyEvaluateResponse.DecisionValue.Deny,
            Reason = reason,
            PolicyVersion = version,
        };

        if (grantedRoles is null)
        {
            return Answer(false, "UNKNOWN_PERMISSION");
        }

        if (request.ResourceAttributes is { } attributes
            && attributes.TryGetValue("legalEntity", out var legalEntity)
            && (legalEntity.ValueKind != JsonValueKind.String || legalEntity.GetString() != UserDirectory.LegalEntityOf(context)))
        {
            return Answer(false, "LEGAL_ENTITY_MISMATCH");
        }

        var principal = AuthorityApi.ToActorRef(request.Principal);
        var (roles, user) = await AuthorityApi.RolesOfAsync(principal, context, directory, cancellationToken).ConfigureAwait(false);
        if (roles is null)
        {
            return Answer(false, "PRINCIPAL_UNKNOWN");
        }

        if (user is { IsActive: false })
        {
            return Answer(false, "PRINCIPAL_NOT_ACTIVE");
        }

        // AI agents never hold a permission through roles (REQ-PLT-111).
        var permit = principal.Kind != ActorKind.AiAgent && permissions.Has(roles, request.Action);
        return Answer(permit, permit ? "PERMISSION_HELD" : "NO_PERMISSION");
    }

    private static string Version(string action, string[]? roles)
    {
        var text = action + "|" + string.Join(',', (roles ?? []).Order(StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
    }
}

/// <summary>REST facade of the authority operations (BO-PLT-03).</summary>
[ApiController]
[Route("api/plt/v1")]
internal sealed class AuthorityController : ControllerBase
{
    /// <summary>plt.Authority.check.</summary>
    [HttpPost("authorities/check")]
    [Authorize(Policy = AuthorityPermissions.Check)]
    public async Task<IResult> CheckAsync(
        [FromBody] ApiCheckRequest body, [FromQuery] string? validAt, [FromServices] ICommandHandler<CheckAuthority, AuthorityCheckResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CheckAuthority(body, validAt), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Authority.attachDecision.</summary>
    [HttpPost("authorities/attach-decision")]
    [Authorize(Policy = AuthorityPermissions.AttachDecision)]
    public async Task<IResult> AttachDecisionAsync(
        [FromBody] AuthorityAttachDecisionRequest body, [FromServices] ICommandHandler<AttachAuthorityDecision, AuthorityAttachDecisionResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new AttachAuthorityDecision(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Authority.whoCanApprove.</summary>
    [HttpGet("authorities/who-can-approve")]
    [Authorize(Policy = AuthorityPermissions.WhoCanApprove)]
    public async Task<IResult> WhoCanApproveAsync(
        [FromQuery] string? authorityType, [FromQuery] Guid? approvalRequestId, [FromQuery] string? validAt, [FromServices] AuthorityQueries queries,
        CancellationToken cancellationToken) =>
        (await queries.WhoCanApproveAsync(authorityType, approvalRequestId, validAt, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.AuthorityType.register.</summary>
    [HttpPost("authority-types/register")]
    [Authorize(Policy = AuthorityPermissions.RegisterType)]
    public async Task<IResult> RegisterTypeAsync(
        [FromBody] AuthorityTypeRegisterRequest body, [FromServices] ICommandHandler<RegisterAuthorityType, AuthorityTypeRegisterResponse> handler,
        CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RegisterAuthorityType(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Policy.evaluate.</summary>
    [HttpPost("policies/evaluate")]
    [Authorize(Policy = AuthorityPermissions.PolicyEvaluate)]
    public async Task<ActionResult<PolicyEvaluateResponse>> EvaluateAsync([FromBody] PolicyEvaluateRequest body, [FromServices] AuthorityQueries queries, CancellationToken cancellationToken) =>
        Ok(await queries.EvaluateAsync(body, cancellationToken).ConfigureAwait(false));
}

/// <summary>Registration of the authority operations (BO-PLT-03).</summary>
internal static class AuthorityOperationsModule
{
    public static IServiceCollection AddAuthorityOperations(this IServiceCollection services)
    {
        services.AddScoped<AuthorityQueries>();
        services.AddScoped<IValidator<CheckAuthority>, CheckAuthorityValidator>();
        // A check is a read with a stored result: no idempotency key, never replayed from the idempotency store, not audited (the audit record of the action carries the check id).
        services.AddCommand<CheckAuthority, AuthorityCheckResponse, CheckAuthorityHandler>(
            CommandDescriptor.For("plt.Authority.check") with { RequiresIdempotencyKey = false, Idempotent = false, Audited = false });
        services.AddScoped<IValidator<AttachAuthorityDecision>, AttachAuthorityDecisionValidator>();
        services.AddCommandAuditor<AttachAuthorityDecision, AuthorityAttachDecisionResponse, AttachAuthorityDecisionAuditor>();
        services.AddCommand<AttachAuthorityDecision, AuthorityAttachDecisionResponse, AttachAuthorityDecisionHandler>(CommandDescriptor.For("plt.Authority.attachDecision"));
        services.AddScoped<IValidator<RegisterAuthorityType>, RegisterAuthorityTypeValidator>();
        services.AddCommandAuditor<RegisterAuthorityType, AuthorityTypeRegisterResponse, RegisterAuthorityTypeAuditor>();
        services.AddCommand<RegisterAuthorityType, AuthorityTypeRegisterResponse, RegisterAuthorityTypeHandler>(CommandDescriptor.For("plt.AuthorityType.register"));
        services.AddErrorDefinitions(
            ErrorDefinition.For(ModuleCode.PLT, AuthorityApiErrors.CheckExpired, 422, "Ο έλεγχος εξουσιοδότησης έχει λήξει", "The authority check has expired")
                .Describe("Ο έλεγχος έγινε πριν από περισσότερο από μία ώρα· ελέγξτε ξανά πριν εκτελέσετε.", "The check ran more than an hour ago; check again before executing."),
            ErrorDefinition.For(ModuleCode.PLT, AuthorityApiErrors.CheckAttached, 409, "Ο έλεγχος είναι ήδη συνδεδεμένος με άλλη απόφαση", "The check is already attached to a decision")
                .Describe("Ένας έλεγχος συνδέεται με μία μόνο εκτελεσμένη απόφαση.", "A check is attached to one executed decision only."),
            ErrorDefinition.For(ModuleCode.PLT, AuthorityApiErrors.CheckNotAllowed, 422, "Ο έλεγχος δεν επέτρεψε την ενέργεια", "The check did not allow the action")
                .Describe("Μόνο έλεγχος με αποτέλεσμα ALLOW μπορεί να συνδεθεί με εκτελεσμένη απόφαση.", "Only a check that came out ALLOW can be attached to an executed decision."));
        return services;
    }
}
