using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Migration.Commands;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Modules.Migration.Domain;
using CoreIns.Modules.Migration.Persistence;
using CoreIns.Modules.Migration.Services.Archive;
using CoreIns.Modules.Migration.Services.Dsar;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Migration.Services;

/// <summary>A masked archive record: the legacy key is partly hidden and the payload is never returned, only its field names.</summary>
internal sealed record ArchiveRecordView(
    Guid Id, Guid BatchId, string Module, string ObjectType, string LegacyKeyMasked, string Outcome, Guid? CoreId, bool Restricted, IReadOnlyList<string> PayloadFields,
    string Source = "BATCH_ITEM", string? RetentionClass = null, string? RetentionEnd = null, string? RetentionLegalStatus = null, string? ContentHash = null, int NoteCount = 0);

internal sealed record ArchiveRecordPage(IReadOnlyList<ArchiveRecordView> Items, string? NextCursor, int Limit);

internal sealed record ArchiveRecordsResponse(IReadOnlyList<ArchiveRecordView> Records);

/// <summary>A master mark of one object in the unified enquiry.</summary>
internal sealed record EnquiryMark(string ObjectType, string Key, string Master, string? ValidFrom, string? ValidTo, Guid? CoreId, string? Source);

internal sealed record EnquiryFreshness(string AnsweredAt, string? LastMigratedAt);

/// <summary>Masked, read-only legacy view of a policy or claim (the holder name is never returned in full).</summary>
internal sealed record EnquiryLegacySummary(
    string ObjectType, string Key, string SourceSystem, string AnsweredAt, string Status, string? Description, string? HolderMasked,
    string? EffectiveFrom, string? EffectiveTo, string? Amount, string? Currency);

internal sealed record EnquiryResponse(
    IReadOnlyList<EnquiryMark> SummaryMasterMarks, EnquiryFreshness Freshness, IReadOnlyList<EnquiryLegacySummary> LegacySummaries, bool Degraded, string? DegradedReason);

/// <summary>Read side of the migration archive (masked) and of the unified cross-system enquiry.</summary>
internal sealed class MigrationArchiveReader(MigrationDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, MigrationReader reader, IClock clock, IEnumerable<ILegacyEnquiryAdapter> legacyAdapters)
{
    /// <summary>How long one legacy read may take before the enquiry answers degraded.</summary>
    internal static readonly TimeSpan LegacyTimeout = TimeSpan.FromSeconds(3);

    internal const string LegacyUnavailable = "LEGACY-UNAVAILABLE";

    private const int MaxKeys = 50;
    private const int MaxKeyLength = 200;

    private LegalEntityId LegalEntity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    /// <summary>Hides the middle of a key; short keys are hidden entirely.</summary>
    internal static string Mask(string key) =>
        key.Length <= 6 ? new string('*', key.Length) : string.Concat(key.AsSpan(0, 2), new string('*', key.Length - 4), key.AsSpan(key.Length - 2));

    private static IReadOnlyList<string> Fields(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? [.. doc.RootElement.EnumerateObject().Select(p => p.Name).Take(50)] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string[] NameList(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task<List<ArchiveRecordView>> ViewsAsync(List<BatchItemRow> rows, CancellationToken cancellationToken)
    {
        var cores = rows.Where(r => r.CoreId is not null).Select(r => r.CoreId!.Value).Distinct().ToList();
        var restricted = cores.Count == 0
            ? []
            : await db.Set<DsarRestrictionRow>().AsNoTracking()
                .Where(r => cores.Contains(r.PartyId) && r.RecordClass == MigrationDsarParticipant.Archive)
                .Select(r => r.PartyId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => new ArchiveRecordView(
            r.ItemId, r.BatchId, r.ModuleName, r.ObjectType, Mask(r.LegacyId), r.Outcome, r.CoreId, r.CoreId is { } c && restricted.Contains(c), Fields(r.Payload)))];
    }

    /// <summary>Masked views of sealed archive documents (BO-MIG-15): key partly hidden, field names only, retention end and hash, rectification notes counted.</summary>
    private async Task<List<ArchiveRecordView>> DocumentViewsAsync(List<ArchiveDocumentRow> rows, CancellationToken cancellationToken)
    {
        var parties = rows.Where(r => r.PartyId is not null).Select(r => r.PartyId!.Value).Distinct().ToList();
        var restricted = parties.Count == 0
            ? []
            : await db.Set<DsarRestrictionRow>().AsNoTracking()
                .Where(r => parties.Contains(r.PartyId) && r.RecordClass == MigrationDsarParticipant.ArchiveDocument)
                .Select(r => r.PartyId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var noteCounts = parties.Count == 0
            ? []
            : await db.ArchiveNotes.AsNoTracking().Where(n => parties.Contains(n.PartyId)).GroupBy(n => n.PartyId).Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => new ArchiveRecordView(
            r.DocumentId, Guid.Empty, r.ModuleName, r.ObjectType, Mask(r.LegacyKey), "ARCHIVED", r.PartyId, r.PartyId is { } p && restricted.Contains(p),
            NameList(r.FieldNames),
            "ARCHIVE_DOCUMENT", r.RetentionClass, r.RetentionEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), r.RetentionLegalStatus, r.ContentHash,
            r.PartyId is { } q && noteCounts.TryGetValue(q, out var count) ? count : 0))];
    }

    /// <summary>Searches migrated items and sealed archive documents by legacy key or core id. Keys are required (comma separated): the archive is never listed whole.</summary>
    public async Task<Result<ArchiveRecordPage>> SearchAsync(string? keys, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var list = (keys ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();
        if (list.Count is 0 or > MaxKeys || list.Any(k => k.Length > MaxKeyLength))
        {
            return DomainError.Of(ModuleCode.MIG, MigrationErrors.Validation, $"Give between 1 and {MaxKeys} keys.");
        }

        var ids = list.Select(k => Guid.TryParse(k, out var g) ? g : (Guid?)null).Where(g => g is not null).Select(g => g!.Value).ToList();
        var legalEntity = LegalEntity;
        var size = Math.Clamp(limit ?? 50, 1, 200);
        var offset = BatchCursor.Decode(cursor);
        var batchIds = db.Batches.AsNoTracking().Where(b => b.LegalEntityId == legalEntity).Select(b => b.BatchId);
        // Two sources, one ordered list: migrated items first, then sealed archive documents.
        var window = offset + size + 1;
        var itemRows = await db.Items.AsNoTracking()
            .Where(i => batchIds.Contains(i.BatchId) && (list.Contains(i.LegacyId) || (i.CoreId != null && ids.Contains(i.CoreId.Value))))
            .OrderBy(i => i.BatchId).ThenBy(i => i.Seq).Take(window).ToListAsync(cancellationToken).ConfigureAwait(false);
        var docRows = await db.ArchiveDocuments.AsNoTracking()
            .Where(d => d.LegalEntityId == legalEntity && (list.Contains(d.LegacyKey) || (d.PartyId != null && ids.Contains(d.PartyId.Value))))
            .OrderBy(d => d.ModuleName).ThenBy(d => d.ObjectType).ThenBy(d => d.LegacyKey).Take(window).ToListAsync(cancellationToken).ConfigureAwait(false);
        var views = (await ViewsAsync(itemRows, cancellationToken).ConfigureAwait(false)).Concat(await DocumentViewsAsync(docRows, cancellationToken).ConfigureAwait(false)).Skip(offset).Take(size + 1).ToList();
        return new ArchiveRecordPage([.. views.Take(size)], views.Count > size ? (offset + size).ToString(CultureInfo.InvariantCulture) : null, size);
    }

    public async Task<Result<ArchiveRecordsResponse>> GetAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var legalEntity = LegalEntity;
        var batchIds = db.Batches.AsNoTracking().Where(b => b.LegalEntityId == legalEntity).Select(b => b.BatchId);
        var row = await db.Items.AsNoTracking().SingleOrDefaultAsync(i => i.ItemId == itemId && batchIds.Contains(i.BatchId), cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            var document = await db.ArchiveDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.DocumentId == itemId && d.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
            return document is null
                ? MigrationErrors.NotFound("The archive record")
                : new ArchiveRecordsResponse(await DocumentViewsAsync([document], cancellationToken).ConfigureAwait(false));
        }

        return new ArchiveRecordsResponse(await ViewsAsync([row], cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Unified summary of one party, policy or claim: who is master of each object today and how fresh the migrated data is.</summary>
    public async Task<Result<EnquiryResponse>> EnquireAsync(string? party, string? policyKey, string? claimKey, CancellationToken cancellationToken)
    {
        var requested = new List<(string ObjectType, string Key)>();
        foreach (var (type, key) in new[] { ("Party", party), ("Policy", policyKey), ("Claim", claimKey) })
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            if (key.Length > MaxKeyLength)
            {
                return DomainError.Of(ModuleCode.MIG, MigrationErrors.Validation, "A key is too long.");
            }

            requested.Add((type, key.Trim()));
        }

        if (requested.Count == 0)
        {
            return DomainError.Of(ModuleCode.MIG, MigrationErrors.Validation, "Give a party, policyKey or claimKey.");
        }

        var legalEntity = LegalEntity;
        var now = clock.Now.ToDateTimeOffset();
        var today = new BusinessDate(DateOnly.FromDateTime(now.UtcDateTime));
        var marks = new List<EnquiryMark>();
        var legacy = new List<EnquiryLegacySummary>();
        var degraded = false;
        Instant? last = null;
        foreach (var (type, key) in requested)
        {
            var route = (await reader.ResolveRouteAsync(type, key, today, cancellationToken).ConfigureAwait(false)).Value;
            var asGuid = Guid.TryParse(key, out var parsedKey) ? parsedKey : Guid.Empty;
            var xref = await db.Xrefs.AsNoTracking()
                .Where(x => x.LegalEntityId == legalEntity && x.ObjectType == type && x.Status == "ACTIVE" && (x.LegacyKey == key || x.CoreId == asGuid))
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (xref is not null && (last is null || xref.CreatedAt.ToDateTimeOffset() > last.Value.ToDateTimeOffset()))
            {
                last = xref.CreatedAt;
            }

            marks.Add(new EnquiryMark(type, key, route.MasterState, route.ValidFrom, route.ValidTo, xref?.CoreId, xref?.Source));

            // A core-mastered object has no legacy view; parties have no legacy summary. The legacy read is best effort.
            if (route.MasterState != RouteState.Core && type is "Policy" or "Claim")
            {
                var (summary, failed) = await ReadLegacyAsync(type, key, cancellationToken).ConfigureAwait(false);
                degraded |= failed;
                if (summary is not null)
                {
                    legacy.Add(summary);
                }
            }
        }

        return new EnquiryResponse(
            marks, new EnquiryFreshness(now.ToString("O", CultureInfo.InvariantCulture), last?.ToDateTimeOffset().ToString("O", CultureInfo.InvariantCulture)),
            legacy, degraded, degraded ? ModuleCode.MIG.ToString() + "-ERR-" + LegacyUnavailable : null);
    }

    private async Task<(EnquiryLegacySummary? Summary, bool Failed)> ReadLegacyAsync(string type, string key, CancellationToken cancellationToken)
    {
        var adapter = legacyAdapters.FirstOrDefault();
        if (adapter is null)
        {
            return (null, true);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(LegacyTimeout);
        try
        {
            var raw = await adapter.GetSummaryAsync(new LegacyEnquiryRequest(type, key), timeout.Token).ConfigureAwait(false);
            return (raw is null ? null : new EnquiryLegacySummary(
                type, key, raw.SourceSystem, raw.AnsweredAt.ToString("O", CultureInfo.InvariantCulture), raw.Status, raw.Description,
                MaskName(raw.HolderName), raw.EffectiveFrom, raw.EffectiveTo, raw.Amount, raw.Currency), false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The legacy system is slow or down: the enquiry still answers with its marks (degraded), never with the legacy detail.
            return (null, true);
        }
    }

    /// <summary>Keeps the first letter of each word of a name; everything else is hidden.</summary>
    internal static string? MaskName(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => string.Concat(w.AsSpan(0, 1), new string('*', Math.Min(w.Length - 1, 6)))));
}
