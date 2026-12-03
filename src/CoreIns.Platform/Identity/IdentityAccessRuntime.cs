using System.Security.Claims;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Telemetry;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CoreIns.Platform.Identity;

/// <summary>Claim types the elevation adds to the principal.</summary>
internal static class ElevationClaims
{
    /// <summary>Marks that the elevation lookup already ran for this principal (so it runs once per request).</summary>
    public const string Checked = "coreins:elevation-checked";

    /// <summary>One per elevated role, next to the ordinary role claim: tells apart a role from the identity provider from an elevation.</summary>
    public const string ElevatedRole = "coreins:elevated-role";

    /// <summary>The privileged-access record behind an elevated role.</summary>
    public const string AccessId = "coreins:elevation-access";

    private const string ObjectIdClaim = "http://schemas.microsoft.com/identity/claims/objectidentifier";

    /// <summary>The identity id of a principal, the same one <c>RequestContextMiddleware</c> uses as the actor id.</summary>
    public static string? IdOf(ClaimsPrincipal user) =>
        user.FindFirstValue(ObjectIdClaim) ?? user.FindFirstValue("oid") ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? user.FindFirstValue("sub") ?? user.Identity?.Name;

    public static bool IsApplication(ClaimsPrincipal user) => string.Equals(user.FindFirstValue("idtyp"), "app", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Adds the roles of an approved, unexpired privileged-access window to the signed-in person's principal, on every request, so
/// authorisation policies and the request context see them like token roles. The lookup is a database read per request: the
/// moment a window expires or is revoked, the next request has the roles no more. It fails closed: any error adds nothing.
/// </summary>
internal sealed partial class ElevationClaimsTransformation(
    NpgsqlDataSource dataSource, IClock clock, IOptions<StampOptions> stamp, ILogger<ElevationClaimsTransformation> logger) : IClaimsTransformation
{
    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Identity?.IsAuthenticated != true || principal.HasClaim(c => c.Type == ElevationClaims.Checked)
            || ElevationClaims.IsApplication(principal) || ElevationClaims.IdOf(principal) is not { Length: > 0 } oid
            || !LegalEntityCode.TryParse(stamp.Value.LegalEntity, out var legalEntity))
        {
            return principal;
        }

        var held = new HashSet<string>(principal.FindAll(ClaimTypes.Role).Concat(principal.FindAll("roles")).Select(c => c.Value), StringComparer.Ordinal);
        var identity = new ClaimsIdentity("CoreIns.Elevation", ClaimTypes.Name, ClaimTypes.Role);
        identity.AddClaim(new Claim(ElevationClaims.Checked, "1"));
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync().ConfigureAwait(false);
            foreach (var (accessId, role) in await IdentityAccessStore.ActiveElevationsAsync(connection, legalEntity.Value, oid, clock.Now, CancellationToken.None).ConfigureAwait(false))
            {
                if (held.Add(role))
                {
                    identity.AddClaim(new Claim(ClaimTypes.Role, role));
                    identity.AddClaim(new Claim(ElevationClaims.ElevatedRole, role));
                    identity.AddClaim(new Claim(ElevationClaims.AccessId, accessId.ToString("D")));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLookupFailed(logger, ex.GetType().Name);
            return principal;
        }

        var clone = principal.Clone();
        clone.AddIdentity(identity);
        return clone;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The privileged-access lookup failed ({Reason}); no elevated role is granted")]
    private static partial void LogLookupFailed(ILogger logger, string reason);
}

/// <summary>
/// Audits every request an elevated person makes while an elevation is in force (<c>plt.PrivilegedAccess.use</c>: who, which
/// elevation, which role, method and route template; never the path values or the body) and counts it on the elevation. The record
/// is written before the request runs and fails closed: when it cannot be written the request is not executed.
/// </summary>
public sealed class ElevationUseAuditMiddleware(RequestDelegate next)
{
    /// <summary>Runs the middleware.</summary>
    public async Task InvokeAsync(HttpContext http, NpgsqlDataSource dataSource, IClock clock, RequestContext context, IOptions<StampOptions> stamp)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(stamp);
        if (http.User.Identity?.IsAuthenticated == true && http.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && context.ElevatedRoles.Count > 0 && context.LegalEntity is { } legalEntity && context.Jurisdiction is { } jurisdiction)
        {
            var ids = http.User.FindAll(ElevationClaims.AccessId).Select(c => Guid.Parse(c.Value)).ToArray();
            var template = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)";
            var now = clock.Now;
            await using var connection = await dataSource.OpenConnectionAsync(http.RequestAborted).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(http.RequestAborted).ConfigureAwait(false);
            var records = ids.Select(id => new AuditRecord
            {
                Actor = context.Actor,
                OnBehalfOf = context.OnBehalfOf,
                Roles = [.. context.Roles],
                Operation = OperationName.Parse("plt.PrivilegedAccess.use"),
                Outcome = AuditOutcome.Succeeded,
                ObjectRef = PrivilegedAccess.Ref(id),
                Changes = [UserDirectory.Change("request", null, $"{http.Request.Method} {template}")],
                Reason = "elevated request",
                Channel = context.Channel,
                CorrelationId = context.CorrelationId,
                BusinessKeys = BusinessKeys.Empty.With("accessId", id.ToString("D")),
                LegalEntity = legalEntity,
                Jurisdiction = jurisdiction,
                OccurredAt = now,
            }).ToArray();
            await IdentityAccessStore.NoteUseAsync(connection, transaction, ids, now, http.RequestAborted).ConfigureAwait(false);
            await AuditStore.AppendAsync(connection, transaction, records, now, http.RequestAborted).ConfigureAwait(false);
            await transaction.CommitAsync(http.RequestAborted).ConfigureAwait(false);
        }

        await next(http).ConfigureAwait(false);
    }
}

/// <summary>
/// Honours <c>X-Delegation-Id</c> (plt.Token.exchange): a registered agent or service client that presents a live delegation acts
/// for the delegation's subject, but only on operations whose permission is one of the delegated scopes. A header from a person, a
/// client other than the delegate, an expired or unknown delegation, a subject that is no longer active, or an operation outside the
/// scopes is refused with 403 PLT-ERR-DELEGATION-INVALID (fail closed). Without the header nothing changes.
/// </summary>
public sealed class AgentDelegationMiddleware(RequestDelegate next)
{
    /// <summary>The request header that carries the delegation id.</summary>
    public const string Header = "X-Delegation-Id";

    /// <summary>Runs the middleware.</summary>
    public async Task InvokeAsync(HttpContext http, NpgsqlDataSource dataSource, IClock clock, RequestContext context, ProblemDetailsMapper problems)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(problems);
        if (!http.Request.Headers.TryGetValue(Header, out var header))
        {
            await next(http).ConfigureAwait(false);
            return;
        }

        var refusal = await CheckAsync(http, header, dataSource, clock, context).ConfigureAwait(false);
        if (refusal is not null)
        {
            await problems.WriteAsync(DomainError.Of(ModuleCode.PLT, IdentityAccessErrors.DelegationInvalid, refusal), http).ConfigureAwait(false);
            return;
        }

        await next(http).ConfigureAwait(false);
    }

    private static async Task<string?> CheckAsync(HttpContext http, Microsoft.Extensions.Primitives.StringValues header, NpgsqlDataSource dataSource, IClock clock, RequestContext context)
    {
        if (http.User.Identity?.IsAuthenticated != true || context.Actor.Kind is not (ActorKind.Service or ActorKind.AiAgent) || context.OnBehalfOf is not null)
        {
            return "Only a registered agent client presents a delegation.";
        }

        if (header.Count != 1 || !Guid.TryParse(header[0], out var id) || context.LegalEntity is not { } legalEntity)
        {
            return "The delegation id is not valid.";
        }

        DelegationRow? row;
        await using (var connection = await dataSource.OpenConnectionAsync(http.RequestAborted).ConfigureAwait(false))
        {
            row = await IdentityAccessStore.FindDelegationAsync(connection, legalEntity.Value, id, http.RequestAborted).ConfigureAwait(false);
        }

        if (row is null || !string.Equals(row.ClientId, context.Actor.Id, StringComparison.Ordinal) || row.ExpiresAt <= clock.Now || row.SubjectStatus != UserDirectoryStore.Active)
        {
            return "The delegation is unknown, expired or not yours.";
        }

        var policies = http.GetEndpoint()?.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).Where(p => p is not null).ToArray() ?? [];
        if (policies.Length == 0 || policies.Any(p => !row.Scopes.Contains(p, StringComparer.Ordinal)))
        {
            return "The operation is outside the delegated scopes.";
        }

        context.OnBehalfOf = ActorRef.User(row.SubjectOid);
        return null;
    }
}

/// <summary>
/// One pass of the elevation sweeper: marks approved elevations whose window elapsed, and requests that waited past their time to
/// live, as Expired, and audits each as the service <c>plt-privileged-sweeper</c>. Enforcement never depends on this pass (the roles
/// are only granted inside the window), so a late sweep leaves no one elevated. At-least-once safe: rows are locked and re-checked.
/// </summary>
internal sealed class PrivilegedAccessSweepRunner(NpgsqlDataSource dataSource, IClock clock, IOptions<StampOptions> stamp, IOptionsMonitor<IdentityAccessOptions> options)
{
    public const string ActorId = "plt-privileged-sweeper";

    /// <summary>Runs one pass; returns how many elevations or requests were expired.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var jurisdiction = Jurisdiction.Parse(stamp.Value.Country ?? throw new InvalidOperationException("Stamp:Country is not configured."));
        var now = clock.Now;
        var cutoff = now.Minus(TimeSpan.FromMinutes(options.CurrentValue.RequestTtlMinutes));
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var due = await IdentityAccessStore.DueAsync(connection, transaction, now, cutoff, 200, cancellationToken).ConfigureAwait(false);
        var records = new List<AuditRecord>();
        foreach (var (accessId, from, _, role, legalEntity) in due)
        {
            if (!await IdentityAccessStore.TryEndAsync(connection, transaction, accessId, from, "Expired", ActorId, from == "Approved" ? "window elapsed" : "request not answered in time", now, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            records.Add(new AuditRecord
            {
                Actor = ActorRef.Service(ActorId),
                Operation = OperationName.Parse("plt.PrivilegedAccess.expire"),
                Outcome = AuditOutcome.Succeeded,
                ObjectRef = PrivilegedAccess.Ref(accessId),
                Changes = [UserDirectory.Change("status", from, "Expired"), UserDirectory.Change("role", role, null)],
                Reason = from == "Approved" ? "window elapsed" : "request not answered in time",
                CorrelationId = CorrelationId.New(),
                BusinessKeys = BusinessKeys.Empty.With("accessId", accessId.ToString("D")),
                LegalEntity = LegalEntityCode.Parse(legalEntity),
                Jurisdiction = jurisdiction,
                OccurredAt = now,
            });
        }

        if (records.Count > 0)
        {
            await AuditStore.AppendAsync(connection, transaction, records, now, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return records.Count;
    }
}

/// <summary>The hosted job: runs <see cref="PrivilegedAccessSweepRunner"/> every <see cref="IdentityAccessOptions.SweepIntervalSeconds"/> seconds (worker role only).</summary>
internal sealed partial class PrivilegedAccessSweeper(PrivilegedAccessSweepRunner runner, IOptionsMonitor<IdentityAccessOptions> options, ILogger<PrivilegedAccessSweeper> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.CurrentValue.SweepIntervalSeconds)));
        do
        {
            try
            {
                await runner.RunAsync(stoppingToken).ConfigureAwait(false);
                CoreInsMetrics.SweeperSucceeded("privileged-access");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRunFailed(logger, ex);
                CoreInsMetrics.SweeperFailed("privileged-access");
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The privileged-access sweep failed")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}
