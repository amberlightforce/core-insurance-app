using CoreIns.Modules.Migration.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CoreIns.Modules.Migration.Services.Archive;

/// <summary>
/// Persists rectification notes of data subjects against the archive (REQ-MIG-198, GDPR Art. 16). A note never alters a sealed copy: it is stored next to the
/// records, returned with the subject's export and counted on the archive views. One note per DSAR task and subject; repeating the task returns the first note.
/// </summary>
internal sealed class ArchiveNotes(MigrationDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
{
    public async Task<ArchiveNoteRow> RecordAsync(Guid dsarId, Guid taskId, Guid partyId, string note, int recordCount, CancellationToken cancellationToken)
    {
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var existing = await FindAsync(legalEntity, dsarId, taskId, partyId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        var row = new ArchiveNoteRow
        {
            NoteId = Guid.CreateVersion7(), LegalEntityId = legalEntity, DsarId = dsarId, TaskId = taskId, PartyId = partyId, Note = note,
            RecordCount = recordCount, CreatedAt = clock.Now, CreatedBy = context.Actor.ToString(),
        };
        db.ArchiveNotes.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return (await FindAsync(legalEntity, dsarId, taskId, partyId, cancellationToken).ConfigureAwait(false))!;
        }

        return row;
    }

    private Task<ArchiveNoteRow?> FindAsync(LegalEntityId legalEntity, Guid dsarId, Guid taskId, Guid partyId, CancellationToken cancellationToken) =>
        db.ArchiveNotes.AsNoTracking().FirstOrDefaultAsync(
            n => n.LegalEntityId == legalEntity && n.DsarId == dsarId && n.TaskId == taskId && n.PartyId == partyId, cancellationToken);
}
