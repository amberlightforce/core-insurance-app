using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Market.Contracts.Localisation;
using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Modules.Work.Domain;
using CoreIns.Modules.Work.Notes;
using CoreIns.Modules.Work.Persistence;
using CoreIns.Modules.Work.Queries;
using CoreIns.Platform.Authorization;
using CoreIns.Platform.Context;
using CoreIns.Platform.Search;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CoreIns.Modules.Work.Search;

/// <summary>Request of <c>wrk.Search.global</c>.</summary>
internal sealed record GlobalSearchBody(string? Query, string? Context, int? LimitPerSource);

/// <summary>
/// <c>wrk.Search.global</c> (BO-WRK-14): asks every module's search source the caller may read, one after the other, with a cap per source.
/// A source the caller has no permission for is not asked and not named in the answer; a source that fails is reported as unavailable and
/// does not fail the search. Hits carry display names and business numbers only (P2); the query is never logged.
/// </summary>
internal sealed partial class GlobalSearchService(
    IEnumerable<IGlobalSearchSource> sources, IPermissionEvaluator permissions, RequestContext context, ILogger<GlobalSearchService> logger)
{
    public const int MinQueryLength = 2;

    public const int MaxQueryLength = 200;
    public const int DefaultPerSource = 5;
    public const int MaxPerSource = 20;

    public async Task<Result<SearchGlobalResponse>> SearchAsync(GlobalSearchBody body, CancellationToken cancellationToken)
    {
        var query = body.Query?.Trim();
        if (query is null || query.Length < MinQueryLength || query.Length > MaxQueryLength || query.Any(char.IsControl))
        {
            return WorkErrors.Invalid($"query is {MinQueryLength}..{MaxQueryLength} characters.");
        }

        if (body.LimitPerSource is < 1 or > MaxPerSource)
        {
            return WorkErrors.Invalid($"limitPerSource is 1..{MaxPerSource}.");
        }

        var kinds = body.Context?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(k => k.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        var cap = body.LimitPerSource ?? DefaultPerSource;
        var groups = new List<object>();
        foreach (var source in Permitted(sources, permissions, context).Where(s => kinds is null or { Count: 0 } || kinds.Contains(s.Kind)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var hits = await source.SearchAsync(query, cap + 1, cancellationToken).ConfigureAwait(false);
                groups.Add(new
                {
                    kind = source.Kind,
                    module = source.Owner.ToString(),
                    available = true,
                    hasMore = hits.Count > cap,
                    items = hits.Take(cap).Select(h => new { id = h.Id, title = h.Title, subtitle = h.Subtitle, status = h.Status, objectRef = $"{h.Target.Module}/{h.Target.Type}/{h.Target.Id}" }).ToList(),
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One module failing must not blank the others; the text of the query stays out of the log.
                LogSourceFailed(logger, ex, source.Kind);
                groups.Add(new { kind = source.Kind, module = source.Owner.ToString(), available = false, hasMore = false, items = Array.Empty<object>() });
            }
        }

        return new SearchGlobalResponse { GroupedResults = JsonSerializer.SerializeToElement(groups, SharedKernelJson.Options) };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Global search source {Kind} failed.")]
    private static partial void LogSourceFailed(ILogger logger, Exception exception, string kind);

    /// <summary>The sources whose read permission the caller holds.</summary>
    public static IEnumerable<IGlobalSearchSource> Permitted(IEnumerable<IGlobalSearchSource> all, IPermissionEvaluator permissions, RequestContext context) =>
        all.Where(s => permissions.Has(context, s.ReadPermission)).OrderBy(s => s.Kind, StringComparer.Ordinal);
}

/// <summary>Palette entries registered in-process (<c>wrk.CommandRegistry.register</c>) next to those modules add at startup.</summary>
internal sealed class PaletteRegistry
{
    private readonly object _gate = new();
    private readonly List<PaletteCommand> _extra = [];

    public void Register(PaletteCommand command)
    {
        lock (_gate)
        {
            _extra.RemoveAll(c => c.Id == command.Id);
            _extra.Add(command);
        }
    }

    public IReadOnlyList<PaletteCommand> Snapshot()
    {
        lock (_gate)
        {
            return [.. _extra];
        }
    }
}

/// <summary><c>wrk.Palette.query</c> (BO-WRK-14): navigation entries and commands the caller's roles may use, filtered by Greek-folded text.</summary>
internal sealed class PaletteService(
    IEnumerable<PaletteCommand> registered, PaletteRegistry registry, IPermissionEvaluator permissions, RequestContext context, ILanguageRuleSet language)
{
    public const int DefaultLimit = 25;
    public const int MaxLimit = 100;

    public Result<PaletteQueryPage> Query(string? q, string? cursor, int? limit)
    {
        var skip = 0;
        if (limit is < 1 or > MaxLimit || (cursor is not null && (!int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out skip) || skip < 0))
            || (q is { Length: > 100 }))
        {
            return WorkErrors.Invalid($"cursor is malformed, limit is outside 1..{MaxLimit} or q is longer than 100 characters.");
        }

        var key = string.IsNullOrWhiteSpace(q) ? null : language.SearchKey(q.Trim());
        var take = limit ?? DefaultLimit;
        var all = registered.Concat(registry.Snapshot()).GroupBy(c => c.Id, StringComparer.Ordinal).Select(g => g.Last())
            .Where(c => c.Permission is null || permissions.Has(context, c.Permission))
            .Where(c => key is null || language.SearchKey($"{c.Title} {c.Id} {string.Join(' ', c.Keywords ?? [])}").Contains(key, StringComparison.Ordinal))
            .OrderBy(c => c.Section, StringComparer.Ordinal).ThenBy(c => c.Title, StringComparer.CurrentCulture).ThenBy(c => c.Id, StringComparer.Ordinal)
            .Skip(skip).Take(take + 1).ToList();
        return new PaletteQueryPage
        {
            Items = [.. all.Take(take).Select(c => new PaletteQueryItem { Id = c.Id, Module = c.Module.ToString(), Title = c.Title, Route = c.Route, Section = c.Section })],
            NextCursor = all.Count > take ? (skip + take).ToString(CultureInfo.InvariantCulture) : null,
            Limit = take,
        };
    }
}

/// <summary><c>wrk.RecentItem.list</c> and <c>.record</c> (BO-WRK-14): the objects the caller opened lately.</summary>
internal sealed class RecentItemService(
    WorkDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, WorkCatalogue catalogue,
    IEnumerable<IGlobalSearchSource> sources, IPermissionEvaluator permissions)
{
    public const int ListSize = 20;

    private LegalEntityId LegalEntity =>
        legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    public async Task<Result<RecentItemRecordResponse>> RecordAsync(string? objectRef, string? label, CancellationToken cancellationToken)
    {
        var obj = NoteService.ParseObject(objectRef);
        if (obj.IsFailure)
        {
            return obj.Error!;
        }

        var cleanLabel = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        if (cleanLabel is { Length: > 80 } || (cleanLabel?.Any(char.IsControl) ?? false))
        {
            return WorkErrors.Invalid("label is at most 80 characters, without control characters.");
        }

        var actor = await catalogue.ActorAsync(cancellationToken).ConfigureAwait(false);
        if (actor.UserId is not { } user)
        {
            return new RecentItemRecordResponse { Recorded = false }; // a service has no recent list
        }

        var (le, module, type, id, now) = (LegalEntity, obj.Value.Module.ToString(), obj.Value.Type, obj.Value.Id, clock.Now);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var row = await db.RecentItems.SingleOrDefaultAsync(
                r => r.LegalEntityId == le && r.UserId == user && r.ObjectModule == module && r.ObjectType == type && r.ObjectId == id, cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                db.RecentItems.Add(new RecentItemRow { LegalEntityId = le, UserId = user, ObjectModule = module, ObjectType = type, ObjectId = id, Label = cleanLabel, ViewedAt = now });
            }
            else
            {
                row.ViewedAt = now;
                row.Label = cleanLabel ?? row.Label;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return new RecentItemRecordResponse { Recorded = true };
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                // Two views of the same object raced on the insert: the second pass updates the row.
                db.ChangeTracker.Clear();
            }
        }

        return new RecentItemRecordResponse { Recorded = false };
    }

    /// <summary>The caller's newest items, minus objects of a module whose read permission the caller lost.</summary>
    public async Task<IReadOnlyList<RecentItemView>> ListAsync(int size, CancellationToken cancellationToken)
    {
        var actor = await catalogue.ActorAsync(cancellationToken).ConfigureAwait(false);
        if (actor.UserId is not { } user)
        {
            return [];
        }

        var le = LegalEntity;
        var rows = await db.RecentItems.AsNoTracking().Where(r => r.LegalEntityId == le && r.UserId == user)
            .OrderByDescending(r => r.ViewedAt).Take(ListSize * 3).ToListAsync(cancellationToken).ConfigureAwait(false);
        var guarded = sources.GroupBy(s => s.Owner.ToString()).ToDictionary(g => g.Key, g => g.Select(s => s.ReadPermission).ToList());
        return [.. rows
            .Where(r => !guarded.TryGetValue(r.ObjectModule, out var needed) || needed.Any(p => permissions.Has(context, p)))
            .Take(size)
            .Select(r => new RecentItemView($"{r.ObjectModule}/{r.ObjectType}/{r.ObjectId}", r.Label, r.ViewedAt))];
    }
}

/// <summary>A recent item on the wire.</summary>
internal sealed record RecentItemView(string ObjectRef, string? Label, Instant ViewedAt);

/// <summary>Global search source over notes (the notes the caller may read, Greek-folded text). The hit names the object, never the text.</summary>
internal sealed class NoteGlobalSearchSource(NoteService notes) : IGlobalSearchSource
{
    public string Kind => "NOTE";

    public ModuleCode Owner => ModuleCode.WRK;

    public string ReadPermission => "wrk.Note.search";

    public async Task<IReadOnlyList<GlobalSearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        var page = await notes.ListAsync(null, query, null, Math.Min(limit, NoteService.MaxLimit), cancellationToken).ConfigureAwait(false);
        if (page.IsFailure)
        {
            return [];
        }

        var hits = new List<GlobalSearchHit>();
        foreach (var note in page.Value.Items)
        {
            var target = NoteService.ParseObject(note.ObjectRef);
            if (target.IsSuccess)
            {
                hits.Add(new GlobalSearchHit(note.Id.ToString(), note.ObjectRef, null, note.Visibility, target.Value));
            }
        }

        return hits;
    }
}

/// <summary>Global search over activities by number prefix, among the activities the caller may see.</summary>
internal sealed class ActivityGlobalSearchSource(
    WorkDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, WorkCatalogue catalogue) : IGlobalSearchSource
{
    public string Kind => "ACTIVITY";

    public ModuleCode Owner => ModuleCode.WRK;

    public string ReadPermission => "wrk.Activity.list";

    public async Task<IReadOnlyList<GlobalSearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        var actor = await catalogue.ActorAsync(cancellationToken).ConfigureAwait(false);
        var le = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var like = query.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
        var rows = await db.Activities.AsNoTracking().Where(a => a.LegalEntityId == le && EF.Functions.ILike(a.Number, like))
            .OrderByDescending(a => a.CreatedAt).ThenBy(a => a.ActivityId).Take(limit * 4).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Where(r => Commands.ActivityEngine.IsVisible(r, actor)).Take(limit).Select(r => new GlobalSearchHit(
            r.ActivityId.ToString(), r.Number, r.Title, r.State, new ObjectRef(ModuleCode.WRK, "Activity", r.ActivityId.ToString())))];
    }
}

/// <summary><c>wrk.Desktop.get</c> (BO-WRK-14): my counters, what is due soon and the recent items; only the caller's own activities.</summary>
internal sealed class DesktopService(
    WorkDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, WorkCatalogue catalogue, RecentItemService recent)
{
    public const int DueSoonSize = 5;
    public const int RecentSize = 5;
    private static readonly TimeSpan DueSoonWindow = TimeSpan.FromHours(48);

    public async Task<DesktopGetResponse> GetAsync(CancellationToken cancellationToken)
    {
        var actor = await catalogue.ActorAsync(cancellationToken).ConfigureAwait(false);
        var le = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var me = actor.UserId ?? "\u0000none";
        var now = clock.Now;
        var dayStart = Instant.FromUtcDateTime(now.ToUtcDateTime().Date);
        var dayEnd = Instant.FromUtcDateTime(now.ToUtcDateTime().Date.AddTicks(TimeSpan.TicksPerDay));
        var horizon = Instant.FromUtcDateTime(now.ToUtcDateTime().Add(DueSoonWindow));
        var mine = db.Activities.AsNoTracking().Where(a => a.LegalEntityId == le && a.State == ActivityRow.Open && a.AssigneeType == ActivityRow.User && a.AssigneeId == me);
        var queues = actor.VisibleQueues;
        var counters = new
        {
            myOpen = await mine.CountAsync(cancellationToken).ConfigureAwait(false),
            myDueToday = await mine.CountAsync(a => a.TargetAt != null && a.TargetAt >= dayStart && a.TargetAt < dayEnd, cancellationToken).ConfigureAwait(false),
            myOverdue = await mine.CountAsync(a => a.BreachedAt != null, cancellationToken).ConfigureAwait(false),
            queueUnassigned = await db.Activities.AsNoTracking().CountAsync(
                a => a.LegalEntityId == le && a.State == ActivityRow.Open && a.AssigneeType == ActivityRow.Queue && queues.Contains(a.QueueCode), cancellationToken).ConfigureAwait(false),
        };
        var due = await mine.Where(a => a.TargetAt != null && a.TargetAt < horizon).OrderBy(a => a.TargetAt).ThenBy(a => a.ActivityId).Take(DueSoonSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var widgets = new
        {
            dueSoon = due.Select(a => new
            {
                id = a.ActivityId, number = a.Number, title = a.Title, priority = a.Priority, targetAt = a.TargetAt, slaBreached = a.BreachedAt != null,
                objectRef = $"{a.PrimaryModule}/{a.PrimaryType}/{a.PrimaryId}",
            }).ToList(),
            recent = (await recent.ListAsync(RecentSize, cancellationToken).ConfigureAwait(false)).Select(r => new { objectRef = r.ObjectRef, label = r.Label, viewedAt = r.ViewedAt }).ToList(),
        };
        return new DesktopGetResponse
        {
            Counters = JsonSerializer.SerializeToElement(new { asOf = now, counters.myOpen, counters.myDueToday, counters.myOverdue, counters.queueUnassigned }, SharedKernelJson.Options),
            Widgets = JsonSerializer.SerializeToElement(widgets, SharedKernelJson.Options),
        };
    }
}
