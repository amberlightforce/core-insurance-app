using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Modules.Party.Persistence;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Party.MigrationImport;

/// <summary>
/// <c>IMigrationReverser</c> for module PTY (D-SL6-05). Removes only the parties and contact points stamped with the batch
/// (<c>source_channel = MIGRATION:{batch}:{legacyId}</c>, contact <c>source = MIGRATION:{batch}</c>). A party with a DSAR restriction,
/// an intermediary record or any change since the import (record version above 1) is blocked. The delete runs in
/// <c>pty.reverse_migrated</c> (SECURITY DEFINER): the app role has no DELETE grant.
/// </summary>
internal sealed class PartyMigrationReverser(PartyDbContext db, RequestContext context, ILegalEntityDirectory legalEntities) : IMigrationReverser
{
    public string ModuleName => "PTY";

    public async Task<IReadOnlyList<ReversalOutcome>> ReverseAsync(Guid batchId, bool dryRun, CancellationToken cancellationToken)
    {
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var outcomes = new List<ReversalOutcome>();
        var prefix = PartyImportMarks.PartyPrefix(batchId);
        var contactSource = PartyImportMarks.ContactSource(batchId);

        var contacts = await db.ContactPoints.AsNoTracking()
            .Where(c => c.LegalEntityId == legalEntity && c.Source == contactSource && c.RecordedTo == null)
            .Select(c => new { c.ContactPointId, c.PartyId }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var parties = await db.Parties.AsNoTracking()
            .Where(p => p.LegalEntityId == legalEntity && p.SourceChannel != null && p.SourceChannel.StartsWith(prefix))
            .Select(p => new { p.PartyId, p.RecordVersion, p.PartyType }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var batchPartyIds = parties.Select(p => p.PartyId).ToHashSet();

        // A contact of a batch party goes with the party; one added to an older party is removed on its own.
        foreach (var contact in contacts.Where(c => !batchPartyIds.Contains(c.PartyId)))
        {
            outcomes.Add(await ReverseOneAsync(PartyImportTypes.Contact, "CONTACT", batchId, contact.ContactPointId, null, dryRun, cancellationToken).ConfigureAwait(false));
        }

        var restricted = await db.DsarRestrictions.AsNoTracking().Where(r => batchPartyIds.Contains(r.PartyId)).Select(r => r.PartyId).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var party in parties)
        {
            var activity = restricted.Contains(party.PartyId) ? "The party is under a DSAR restriction and must be retained."
                : party.RecordVersion > 1 ? "The party has been changed since the import."
                : null;
            outcomes.Add(await ReverseOneAsync(party.PartyType == "PERSON" ? PartyImportTypes.Person : PartyImportTypes.Organisation, "PARTY", batchId, party.PartyId.Value, activity, dryRun, cancellationToken).ConfigureAwait(false));
        }

        return outcomes;
    }

    /// <summary>
    /// Reverses named parties and contact points (<c>pty.Import.reverse</c> with object ids): each must be an object a migration created, else
    /// it is listed as <c>PTY-ERR-NOT-MIGRATED</c>. Party activity rules are those of <see cref="ReverseAsync"/>; a contact of a named party goes with it.
    /// </summary>
    public async Task<IReadOnlyList<ReversalOutcome>> ReverseObjectsAsync(IReadOnlyList<Guid> objectIds, bool dryRun, CancellationToken cancellationToken)
    {
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var ids = objectIds.Distinct().ToList();
        var partyIds = ids.Select(id => new PartyId(id)).ToList();
        var parties = await db.Parties.AsNoTracking()
            .Where(p => p.LegalEntityId == legalEntity && partyIds.Contains(p.PartyId))
            .Select(p => new { p.PartyId, p.RecordVersion, p.PartyType, p.SourceChannel }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var contacts = await db.ContactPoints.AsNoTracking()
            .Where(c => c.LegalEntityId == legalEntity && ids.Contains(c.ContactPointId) && c.RecordedTo == null)
            .Select(c => new { c.ContactPointId, c.PartyId, c.Source }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var restricted = await db.DsarRestrictions.AsNoTracking().Where(r => partyIds.Contains(r.PartyId)).Select(r => r.PartyId).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var outcomes = new List<ReversalOutcome>();
        foreach (var id in ids)
        {
            var party = parties.FirstOrDefault(p => p.PartyId.Value == id);
            var contact = contacts.FirstOrDefault(c => c.ContactPointId == id);
            if (party is not null && TryBatch(party.SourceChannel, ':', out var partyBatch))
            {
                var activity = restricted.Contains(party.PartyId) ? "The party is under a DSAR restriction and must be retained."
                    : party.RecordVersion > 1 ? "The party has been changed since the import."
                    : null;
                outcomes.Add(await ReverseOneAsync(party.PartyType == "PERSON" ? PartyImportTypes.Person : PartyImportTypes.Organisation, "PARTY", partyBatch, id, activity, dryRun, cancellationToken).ConfigureAwait(false));
            }
            else if (contact is not null && TryBatch(contact.Source, null, out var contactBatch))
            {
                outcomes.Add(await ReverseOneAsync(PartyImportTypes.Contact, "CONTACT", contactBatch, id, null, dryRun, cancellationToken).ConfigureAwait(false));
            }
            else
            {
                outcomes.Add(new ReversalOutcome(party is not null ? PartyImportTypes.Person : contact is not null ? PartyImportTypes.Contact : "Unknown", id, false, "NOT-MIGRATED", "The object was not created by a migration."));
            }
        }

        return outcomes;
    }

    /// <summary>Reads the batch id out of <c>MIGRATION:{batch}[:{legacyId}]</c>.</summary>
    private static bool TryBatch(string? mark, char? legacySeparator, out Guid batch)
    {
        batch = Guid.Empty;
        const string Prefix = "MIGRATION:";
        if (mark is null || !mark.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = mark[Prefix.Length..];
        var end = legacySeparator is { } separator ? rest.IndexOf(separator, StringComparison.Ordinal) : rest.Length;
        return end > 0 && Guid.TryParse(rest.AsSpan(0, end), out batch);
    }

    private async Task<ReversalOutcome> ReverseOneAsync(string objectType, string kind, Guid batchId, Guid id, string? activity, bool dryRun, CancellationToken cancellationToken)
    {
        if (activity is not null)
        {
            return Blocked(objectType, id, activity);
        }

        if (dryRun)
        {
            return new ReversalOutcome(objectType, id, true);
        }

        var removed = (await db.Database.SqlQuery<bool>($"SELECT pty.reverse_migrated({kind}, {batchId}, {id}) AS \"Value\"").ToListAsync(cancellationToken).ConfigureAwait(false))[0];
        return removed ? new ReversalOutcome(objectType, id, true) : Blocked(objectType, id, "Activity appeared on the object after the migration.");
    }

    private static ReversalOutcome Blocked(string objectType, Guid id, string message) =>
        new(objectType, id, false, MigrationReversalCodes.Blocked, message);
}
