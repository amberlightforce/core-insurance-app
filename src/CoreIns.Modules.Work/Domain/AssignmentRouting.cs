using System.Security.Cryptography;
using System.Text;
using CoreIns.Modules.Work.Persistence;
using CoreIns.Modules.Work.Queries;
using CoreIns.Platform.Context;
using CoreIns.Platform.Identity;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Work.Domain;

/// <summary>A staff member as the assignment rules see them.</summary>
internal sealed record WorkUser(string UserId, string DisplayName, IReadOnlySet<string> Roles, IReadOnlySet<string> Skills, bool Active);

/// <summary>
/// The user directory port of the Work core (BO-WRK-02). Existence, status and roles come from the platform user directory (BO-PLT-05:
/// <c>plt.user_profile</c> and the roles in force of <c>plt.role_assignment</c>); <c>wrk.assignee_profile</c> adds Work specific data (skills) and extra
/// roles, and is the only source for a user the platform directory does not know (fallback). Fail closed: a suspended or disabled platform user, or an
/// inactive profile, is never eligible. Users are keyed by their Entra object id (the token actor id).
/// </summary>
internal interface IWorkUserDirectory
{
    Task<WorkUser?> FindAsync(string userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkUser>> AllAsync(CancellationToken cancellationToken);
}

internal sealed class PlatformWorkUserDirectory(WorkDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IUserDirectoryReader platform) : IWorkUserDirectory
{
    public async Task<WorkUser?> FindAsync(string userId, CancellationToken cancellationToken)
    {
        var legalEntity = Current();
        var profile = await db.AssigneeProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.LegalEntityId == legalEntity && p.UserId == userId, cancellationToken).ConfigureAwait(false);
        var user = await platform.FindByOidAsync(userId, cancellationToken).ConfigureAwait(false);
        return Merge(userId, user, profile);
    }

    public async Task<IReadOnlyList<WorkUser>> AllAsync(CancellationToken cancellationToken)
    {
        var legalEntity = Current();
        var profiles = await db.AssigneeProfiles.AsNoTracking().Where(p => p.LegalEntityId == legalEntity).ToDictionaryAsync(p => p.UserId, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        var users = (await platform.AllAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(u => u.EntraOid, StringComparer.Ordinal);
        return [.. users.Keys.Union(profiles.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(id => Merge(id, users.GetValueOrDefault(id), profiles.GetValueOrDefault(id))!)];
    }

    private LegalEntityId Current() =>
        legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    private static WorkUser? Merge(string id, DirectoryUser? user, AssigneeProfileRow? profile)
    {
        if (user is null && profile is null)
        {
            return null;
        }

        var roles = new HashSet<string>(user is null ? [] : user.Roles, StringComparer.Ordinal);
        roles.UnionWith(Split(profile?.Roles ?? string.Empty));
        var name = user?.DisplayName ?? profile!.DisplayName;
        var active = (user?.IsActive ?? true) && (profile?.Active ?? true);
        return new WorkUser(id, name, roles, Split(profile?.Skills ?? string.Empty), active);
    }

    private static HashSet<string> Split(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
}

internal sealed record RejectedCandidate(string UserId, string Reason);

internal sealed record RuleStep(string Rule, string Outcome);

/// <summary>The routing answer: a user (with the rule that chose them) or the queue, plus how it was reached.</summary>
internal sealed record RoutingDecision(string? UserId, string QueueCode, string? RuleCode, IReadOnlyList<RuleStep> RulePath, IReadOnlyList<RejectedCandidate> Rejected);

/// <summary>
/// Rule based assignment (REQ-WRK-131): the queue's active rules run in priority order; the first rule with an eligible candidate wins and
/// picks the candidate with the fewest open activities (ties: lowest user id, so the choice is deterministic). No rule or no candidate: the queue.
/// </summary>
internal sealed class AssignmentRouter(WorkDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IWorkUserDirectory directory, WorkCatalogue catalogue)
{
    public async Task<RoutingDecision> RouteAsync(string patternCode, string queueCode, CancellationToken cancellationToken)
    {
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var queue = (await catalogue.GetAsync(cancellationToken).ConfigureAwait(false)).Queue(queueCode);
        var rules = await db.AssignmentRules.AsNoTracking()
            .Where(r => r.LegalEntityId == legalEntity && r.Active && r.QueueCode == queueCode && (r.PatternCode == null || r.PatternCode == patternCode))
            .OrderBy(r => r.Priority).ThenBy(r => r.Code).ToListAsync(cancellationToken).ConfigureAwait(false);
        var path = new List<RuleStep>();
        var rejected = new List<RejectedCandidate>();
        if (queue is null || rules.Count == 0)
        {
            path.Add(new RuleStep("-", rules.Count == 0 ? "NO_RULE" : "QUEUE_UNKNOWN"));
            return new RoutingDecision(null, queueCode, null, path, rejected);
        }

        var users = await directory.AllAsync(cancellationToken).ConfigureAwait(false);
        var open = await db.Activities.AsNoTracking()
            .Where(a => a.LegalEntityId == legalEntity && a.State == ActivityRow.Open && a.AssigneeType == ActivityRow.User)
            .GroupBy(a => a.AssigneeId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        foreach (var rule in rules)
        {
            var eligible = new List<WorkUser>();
            foreach (var user in users)
            {
                var reason = Reject(user, queue, rule);
                if (reason is null)
                {
                    eligible.Add(user);
                }
                else if (!rejected.Any(r => r.UserId == user.UserId))
                {
                    rejected.Add(new RejectedCandidate(user.UserId, $"{rule.Code}:{reason}"));
                }
            }

            if (eligible.Count == 0)
            {
                path.Add(new RuleStep(rule.Code, "NO_CANDIDATE"));
                continue;
            }

            var chosen = eligible.OrderBy(u => open.GetValueOrDefault(u.UserId)).ThenBy(u => u.UserId, StringComparer.Ordinal).First();
            path.Add(new RuleStep(rule.Code, $"MATCHED:{chosen.UserId}:open={open.GetValueOrDefault(chosen.UserId)}"));
            rejected.RemoveAll(r => r.UserId == chosen.UserId);
            return new RoutingDecision(chosen.UserId, queueCode, rule.Code, path, rejected);
        }

        return new RoutingDecision(null, queueCode, null, path, rejected);
    }

    /// <summary>Why a user may not take work from the queue, or null. Also the check for an explicit assignment.</summary>
    internal static string? Reject(WorkUser user, WorkQueue queue, AssignmentRuleRow? rule)
    {
        if (!user.Active)
        {
            return "INACTIVE";
        }

        if (!user.Roles.Overlaps(queue.Roles))
        {
            return "CANNOT_SEE_QUEUE";
        }

        if (rule?.RequiredRole is { Length: > 0 } role && !user.Roles.Contains(role))
        {
            return "MISSING_ROLE";
        }

        if (rule?.RequiredSkill is { Length: > 0 } skill && !user.Skills.Contains(skill))
        {
            return "MISSING_SKILL";
        }

        return null;
    }
}

/// <summary>User ids on the wire: contracts type a user as a UUID, assignee ids are directory strings, so the id is derived from the string.</summary>
internal static class WorkUserIds
{
    public static UserId For(string userId) => new(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("coreins.wrk.user:" + userId))[..16]));
}
