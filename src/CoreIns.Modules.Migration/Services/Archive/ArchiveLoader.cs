using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Migration.Domain;
using CoreIns.Modules.Migration.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CoreIns.Modules.Migration.Services.Archive;

/// <summary>
/// Loads legacy objects that were not converted (old closed claims, old policies, lapsed quotes) into the read-only legacy archive (BO-MIG-15, REQ-MIG-195).
/// The values are sealed into the document archive (<see cref="IDocumentArchiveService"/>) with their SHA-256 hash; <c>mig.archive_document</c> keeps the key,
/// the field names, the retention end and the hash. A sealed copy is never overwritten: other content under an archived key is a CONFLICT. No legacy system is called.
/// </summary>
internal sealed partial class ArchiveLoader(
    MigrationDbContext db, IDocumentArchiveService documents, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
{
    public const int MaxItems = 200;
    public const int MaxDataChars = 1_000_000;
    public const int MaxVerify = 200;

    private LegalEntityId LegalEntity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    [GeneratedRegex("^[A-Z0-9]{1,20}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex ModulePattern();

    [GeneratedRegex("^[A-Za-z0-9]{1,40}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex TypePattern();

    [GeneratedRegex("^[A-Za-z0-9._:/-]{1,100}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex KeyPattern();

    public async Task<Result<ArchiveLoadView>> LoadAsync(ArchiveLoadBody body, CancellationToken cancellationToken)
    {
        if (body.Items is not { Count: > 0 } || body.Items.Count > MaxItems)
        {
            return DomainError.Of(ModuleCode.MIG, MigrationErrors.Validation, $"Give between 1 and {MaxItems} objects.");
        }

        var legalEntity = LegalEntity;
        var outcomes = new List<ArchiveLoadOutcomeView>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in body.Items)
        {
            outcomes.Add(await LoadOneAsync(item, legalEntity, seen, cancellationToken).ConfigureAwait(false));
        }

        return new ArchiveLoadView(
            outcomes.Count(o => o.Outcome == "LOADED"), outcomes.Count(o => o.Outcome == "ALREADY_ARCHIVED"),
            outcomes.Count(o => o.Outcome == "CONFLICT"), outcomes.Count(o => o.Outcome == "REJECTED"), outcomes);
    }

    private static ArchiveLoadOutcomeView Rejected(ArchiveLoadItemBody item, string message) =>
        new(item.Module ?? string.Empty, item.ObjectType ?? string.Empty, MigrationArchiveReader.Mask(item.LegacyKey ?? string.Empty), "REJECTED", null, null, message);

    private async Task<ArchiveLoadOutcomeView> LoadOneAsync(ArchiveLoadItemBody item, LegalEntityId legalEntity, HashSet<string> seen, CancellationToken cancellationToken)
    {
        var module = item.Module?.Trim().ToUpperInvariant() ?? string.Empty;
        var type = item.ObjectType?.Trim() ?? string.Empty;
        var key = item.LegacyKey?.Trim() ?? string.Empty;
        var cls = item.RetentionClass?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!ModulePattern().IsMatch(module) || !TypePattern().IsMatch(type) || !KeyPattern().IsMatch(key))
        {
            return Rejected(item, "module, objectType and legacyKey are not valid.");
        }

        if (!ArchiveRetention.Years.TryGetValue(cls, out var years))
        {
            return Rejected(item, "retentionClass is CLAIM_CLOSED, POLICY_EXPIRED or QUOTE_LAPSED.");
        }

        if (!DateOnly.TryParseExact(item.ClosedOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var closedOn))
        {
            return Rejected(item, "closedOn is a date (yyyy-MM-dd).");
        }

        if (item.PartyId == Guid.Empty || item.Data is not { ValueKind: JsonValueKind.Object } data || data.GetRawText().Length > MaxDataChars)
        {
            return Rejected(item, "data is a JSON object of at most 1 MB and partyId is a core party id.");
        }

        if (!seen.Add($"{module}|{type}|{key}"))
        {
            return Rejected(item, "The key is given twice in this request.");
        }

        var masked = MigrationArchiveReader.Mask(key);
        var bytes = Canonical(module, type, key, closedOn, data);
        var hash = Sha256Hash.Compute(bytes).Value;
        var existing = await db.ArchiveDocuments.AsNoTracking().FirstOrDefaultAsync(
            d => d.LegalEntityId == legalEntity && d.ModuleName == module && d.ObjectType == type && d.LegacyKey == key, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return Existing(existing, hash, module, type, masked);
        }

        var retentionEnd = closedOn.AddYears(years);
        var blob = await documents.StoreAsync(bytes, "application/json", JsonSerializer.Serialize(new { source = "MIG_LEGACY_ARCHIVE", module, objectType = type, retentionClass = cls }), cancellationToken).ConfigureAwait(false);
        if (!string.Equals(blob.Hash, hash, StringComparison.Ordinal))
        {
            return Rejected(item, "The document archive returned a different hash; nothing was recorded.");
        }

        var row = new ArchiveDocumentRow
        {
            DocumentId = Guid.CreateVersion7(), LegalEntityId = legalEntity, ModuleName = module, ObjectType = type, LegacyKey = key, PartyId = item.PartyId,
            RetentionClass = cls, ClosedOn = closedOn, RetentionEnd = retentionEnd, RetentionLegalStatus = ArchiveRetention.LegalUnverified,
            ArchiveId = blob.ArchiveId, ContentHash = hash, FieldNames = JsonSerializer.Serialize(data.EnumerateObject().Select(p => p.Name).Take(100)),
            LoadedAt = clock.Now, LoadedBy = context.Actor.ToString(),
        };
        db.ArchiveDocuments.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent load of the same key won; report against it.
            db.ChangeTracker.Clear();
            var winner = await db.ArchiveDocuments.AsNoTracking().FirstAsync(
                d => d.LegalEntityId == legalEntity && d.ModuleName == module && d.ObjectType == type && d.LegacyKey == key, cancellationToken).ConfigureAwait(false);
            return Existing(winner, hash, module, type, masked);
        }

        return new ArchiveLoadOutcomeView(module, type, masked, "LOADED", row.DocumentId, Date(retentionEnd), null);
    }

    private static ArchiveLoadOutcomeView Existing(ArchiveDocumentRow existing, string hash, string module, string type, string masked) =>
        string.Equals(existing.ContentHash, hash, StringComparison.Ordinal)
            ? new ArchiveLoadOutcomeView(module, type, masked, "ALREADY_ARCHIVED", existing.DocumentId, Date(existing.RetentionEnd), null)
            : new ArchiveLoadOutcomeView(module, type, masked, "CONFLICT", existing.DocumentId, Date(existing.RetentionEnd), "The key is already archived with other content; the sealed copy is kept.");

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Re-reads unverified copies from the document archive and compares their hash with the sealed one (REQ-MIG-195).</summary>
    public async Task<Result<ArchiveVerifyView>> VerifyAsync(ArchiveVerifyBody body, CancellationToken cancellationToken)
    {
        if (body.Limit is < 1 or > MaxVerify)
        {
            return DomainError.Of(ModuleCode.MIG, MigrationErrors.Validation, $"limit is 1 to {MaxVerify}.");
        }

        var legalEntity = LegalEntity;
        var batch = await db.ArchiveDocuments.Where(d => d.LegalEntityId == legalEntity && d.VerifiedOk != true)
            .OrderBy(d => d.LoadedAt).ThenBy(d => d.DocumentId).Take(body.Limit ?? 100).ToListAsync(cancellationToken).ConfigureAwait(false);
        var verified = 0;
        var now = clock.Now;
        foreach (var row in batch)
        {
            var read = await documents.ReadAsync(row.ArchiveId, cancellationToken).ConfigureAwait(false);
            var ok = read is not null
                && string.Equals(read.Hash, row.ContentHash, StringComparison.Ordinal)
                && string.Equals(Sha256Hash.Compute(read.Content).Value, row.ContentHash, StringComparison.Ordinal);
            row.VerifiedAt = now;
            row.VerifiedOk = ok;
            verified += ok ? 1 : 0;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var remaining = await db.ArchiveDocuments.AsNoTracking().CountAsync(d => d.LegalEntityId == legalEntity && d.VerifiedOk != true, cancellationToken).ConfigureAwait(false);
        return new ArchiveVerifyView(batch.Count, verified, batch.Count - verified, remaining);
    }

    /// <summary>The sealed bytes: the identifying fields and the data with object properties in ordinal order, so equal content always hashes equally.</summary>
    internal static byte[] Canonical(string module, string type, string key, DateOnly closedOn, JsonElement data)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("module", module);
            writer.WriteString("objectType", type);
            writer.WriteString("legacyKey", key);
            writer.WriteString("closedOn", Date(closedOn));
            writer.WritePropertyName("data");
            WriteSorted(writer, data);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteSorted(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteSorted(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var child in element.EnumerateArray())
                {
                    WriteSorted(writer, child);
                }

                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    internal static string Utf8(byte[] bytes) => Encoding.UTF8.GetString(bytes);
}
