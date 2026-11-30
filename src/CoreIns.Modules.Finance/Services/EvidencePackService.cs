using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Domain;
using CoreIns.Modules.Finance.Persistence;
using CoreIns.Modules.Finance.Queries;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.Services;

/// <summary>
/// The close evidence pack (BO-FIN-05, REQ-FIN-007): the trial balance, task sign-offs, reconciliation runs and breaks and manual journals of a SOFT_CLOSED or LOCKED
/// period, sealed into a ZIP in the document archive. Unchanged evidence gives the same bytes and hash, so a repeat call returns the pack that exists; changed evidence
/// (after a reopen and new sign-offs) gives a new pack and keeps the old one.
/// </summary>
internal sealed class EvidencePackService(
    FinanceDbContext db, FinanceOpsReader trialBalance, IDocumentArchiveService archive, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
{
    // The archive entry holds at most 5 MB; larger evidence is refused rather than truncated.
    private const int MaxBytes = 5 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<Result<CloseEvidencePackResponse>> SealAsync(string period, string? reason, CancellationToken cancellationToken)
    {
        if (context.LegalEntity is not { } code)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity is not served by this stamp.");
        }

        LegalEntityId legalEntity;
        try
        {
            legalEntity = legalEntities.Resolve(code);
        }
        catch (InvalidOperationException)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity is not served by this stamp.");
        }

        var row = await db.Periods.AsNoTracking().SingleOrDefaultAsync(p => p.LegalEntityId == legalEntity.Value && p.PeriodCode == period, cancellationToken).ConfigureAwait(false);
        if (row is null || row.Status == PeriodClose.Open)
        {
            return DomainError.Of(ModuleCode.FIN, "GATES-FAILED", $"Period {period} is {row?.Status ?? PeriodClose.Open}; the evidence pack is made after the soft close.");
        }

        var built = EvidencePackBuilder.Build(await CollectAsync(legalEntity, period, row.PeriodId, cancellationToken).ConfigureAwait(false));
        var state = row.Status == PeriodClose.Locked ? CloseEvidencePackResponse.StateValue.Locked : CloseEvidencePackResponse.StateValue.SoftClosed;
        var existing = await db.EvidencePacks.AsNoTracking().SingleOrDefaultAsync(p => p.LegalEntityId == legalEntity.Value && p.PeriodCode == period && p.Sha256 == built.Sha256, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return new CloseEvidencePackResponse { State = state, Created = false, Pack = ToView(existing) };
        }

        if (built.Content.Length > MaxBytes)
        {
            // TODO(hardening): split a pack beyond the archive entry size into parts instead of refusing it.
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "The evidence of the period exceeds the archive entry size (5 MB).");
        }

        var stored = await archive.StoreAsync(built.Content, EvidencePackBuilder.ContentType, JsonSerializer.Serialize(new { kind = "FIN_CLOSE_EVIDENCE", period, sha256 = built.Sha256 }), cancellationToken).ConfigureAwait(false);
        var pack = new EvidencePackRow
        {
            PackId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity.Value,
            PeriodCode = period,
            ArchiveId = stored.ArchiveId,
            FileName = EvidenceArchive.FileName(period),
            ContentType = EvidencePackBuilder.ContentType,
            Sha256 = built.Sha256,
            SizeBytes = built.Content.Length,
            Entries = JsonSerializer.Serialize(built.Entries.Select(e => new { name = e.Name, sha256 = e.Sha256, rows = e.Rows })),
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            CreatedBy = context.Actor.Id,
            CreatedAt = clock.Now,
        };
        db.EvidencePacks.Add(pack);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CloseEvidencePackResponse { State = state, Created = true, Pack = ToView(pack) };
    }

    private static string Money(decimal amount) => amount.ToString("0.00##", CultureInfo.InvariantCulture);

    private static CloseEvidencePackView ToView(EvidencePackRow r) => new()
    {
        PackId = r.PackId,
        ArchiveId = r.ArchiveId,
        Period = r.PeriodCode,
        FileName = r.FileName,
        ContentType = r.ContentType,
        Sha256 = r.Sha256,
        SizeBytes = r.SizeBytes,
        Entries = [.. JsonSerializer.Deserialize<List<EntryJson>>(r.Entries, JsonOptions)!.Select(e => new CloseEvidencePackEntry { Name = e.Name, Sha256 = e.Sha256, Rows = e.Rows })],
        Reason = r.Reason,
        CreatedAt = r.CreatedAt,
        CreatedBy = r.CreatedBy,
    };

    private async Task<EvidenceInput> CollectAsync(LegalEntityId legalEntity, string period, Guid periodId, CancellationToken cancellationToken)
    {
        var tb = await trialBalance.TrialBalanceAsync(legalEntity, period, null, cancellationToken).ConfigureAwait(false);
        var signs = await db.PeriodCloseTasks.AsNoTracking().Where(t => t.PeriodId == periodId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var runs = await db.ReconRuns.AsNoTracking().Where(r => r.LegalEntityId == legalEntity.Value && r.PeriodCode == period).ToListAsync(cancellationToken).ConfigureAwait(false);
        var breaks = await db.ReconBreaks.AsNoTracking().Where(b => b.LegalEntityId == legalEntity.Value && b.PeriodCode == period).ToListAsync(cancellationToken).ConfigureAwait(false);

        // TODO(hardening): filter by accounting date in SQL once BusinessDate comparisons translate; the journals of one legal entity are loaded here.
        var journals = (await db.ManualJournals.AsNoTracking().Where(m => m.LegalEntityId == legalEntity.Value).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Where(m => m.AccountingDate.ToString().StartsWith(period, StringComparison.Ordinal)).ToList();
        var ids = journals.Select(m => m.ManualJournalId).ToList();
        var lines = await db.ManualJournalLines.AsNoTracking().Where(l => ids.Contains(l.ManualJournalId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var journalLines = journals.SelectMany(m => lines.Where(l => l.ManualJournalId == m.ManualJournalId).Select(l => new EvidenceManualJournalLine(
            m.Number, m.Status, m.Book, m.AccountingDate.ToString(), m.Currency, m.Description, m.EvidenceRef, m.CreatedBy, m.CreatedAt.ToString(),
            m.DecidedBy, m.DecidedAt?.ToString(), m.DecisionReason, l.LineNo, l.AccountCode, l.Side, Money(l.Amount)))).ToList();

        return new EvidenceInput(
            period,
            tb.Currency,
            [.. tb.Balances.Select(b => new EvidenceBalance(b.Book, b.Account, b.Debit, b.Credit, b.Balance))],
            [.. signs.Select(s => new EvidenceSignOff(s.TaskCode, s.Status, s.SignedOffBy, s.SignedOffAt?.ToString(), s.Reason, s.BreakAccepted))],
            [.. runs.Select(r => new EvidenceReconRun(r.DefinitionCode, r.RunNo, r.State, r.RanBy, r.RanAt.ToString(), r.OpenBreaks, r.Totals))],
            [.. breaks.Select(b => new EvidenceReconBreak(b.DefinitionCode, b.Currency, b.Kind, b.State, Money(b.SourceAmount), Money(b.LedgerAmount), b.CreatedAt.ToString(), b.DecidedBy, b.DecidedAt?.ToString(), b.Reason, b.Resolution))],
            journalLines);
    }

    private sealed record EntryJson(string Name, string Sha256, int Rows);
}
