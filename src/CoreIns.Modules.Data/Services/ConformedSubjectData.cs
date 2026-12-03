using CoreIns.Modules.Data.Persistence;
using CoreIns.Platform.Time;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Data.Services;

/// <summary>
/// Reaches the <c>rpt_conformed</c> rows of a data subject (BO-DAT-07). The conformed layer holds no name or address; it holds the policy, invoice and
/// claim ids the subject is linked to (<c>dat.subject_link</c>). Erasure anonymises: the ids (and the postcode area) of the linked rows are replaced by
/// fresh random ids, the same per entity so the bitemporal chains stay intact, and the raw ledger events behind them lose their aggregate id and payload.
/// Amounts stay (financial reporting is a legal obligation), so a mart re-run keeps its totals but no row, lineage trace or export leads back to the subject.
/// Restriction flags the links: restricted rows are left out of row-level reads (lineage). No row is deleted.
/// </summary>
internal sealed class ConformedSubjectData(DataDbContext db, IClock clock)
{
    public const string Policy = "POLICY";
    public const string Invoice = "INVOICE";
    public const string Claim = "CLAIM";

    /// <summary>Links a subject to a conformed business id (feed or seeding). Idempotent.</summary>
    public async Task LinkAsync(string subjectToken, string legalEntity, string kind, Guid businessId, CancellationToken ct)
    {
        var exists = await db.SubjectLinks.AnyAsync(l => l.SubjectToken == subjectToken && l.LegalEntity == legalEntity && l.Kind == kind && l.BusinessId == businessId, ct).ConfigureAwait(false);
        if (exists)
        {
            return;
        }

        db.SubjectLinks.Add(new SubjectLinkRow { LinkId = Guid.CreateVersion7(), SubjectToken = subjectToken, LegalEntity = legalEntity, Kind = kind, BusinessId = businessId, CreatedAt = clock.Now });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Conformed rows still linked to the subject (not yet anonymised).</summary>
    public async Task<int> CountAsync(string subjectToken, CancellationToken ct)
    {
        var links = await db.SubjectLinks.AsNoTracking().Where(l => l.SubjectToken == subjectToken && l.AnonymisedAt == null).ToListAsync(ct).ConfigureAwait(false);
        var total = 0;
        foreach (var link in links)
        {
            total += await CountRowsAsync(link, ct).ConfigureAwait(false);
        }

        return total;
    }

    /// <summary>Flags the subject's links restricted and returns the rows covered.</summary>
    public async Task<int> RestrictAsync(string subjectToken, CancellationToken ct)
    {
        var now = clock.Now;
        var links = await db.SubjectLinks.Where(l => l.SubjectToken == subjectToken && l.AnonymisedAt == null).ToListAsync(ct).ConfigureAwait(false);
        var total = 0;
        foreach (var link in links)
        {
            link.RestrictedAt ??= now;
            total += await CountRowsAsync(link, ct).ConfigureAwait(false);
        }

        return total;
    }

    /// <summary>Anonymises the rows of every link of the subject and returns the conformed rows changed. The caller saves and owns the transaction.</summary>
    public async Task<int> AnonymiseAsync(string subjectToken, CancellationToken ct)
    {
        var now = clock.Now;
        var links = await db.SubjectLinks.Where(l => l.SubjectToken == subjectToken && l.AnonymisedAt == null).ToListAsync(ct).ConfigureAwait(false);
        var changed = 0;
        foreach (var link in links)
        {
            var le = link.LegalEntity;
            var id = link.BusinessId;
            changed += await CountRowsAsync(link, ct).ConfigureAwait(false); // the subject's own rows, as export counts them
            var events = new HashSet<Guid>();
            switch (link.Kind)
            {
                case Policy:
                    await AnonymisePolicyAsync(le, id, events, ct).ConfigureAwait(false);
                    break;
                case Invoice:
                    events.UnionWith(await db.FactPremiums.AsNoTracking().Where(f => f.LegalEntity == le && f.InvoiceId == id).Select(f => f.SourceEventId).ToListAsync(ct).ConfigureAwait(false));
                    var invoice = Guid.CreateVersion7();
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE rpt_conformed.fact_premium SET invoice_id = {invoice}, term_id = NULL WHERE legal_entity = {le} AND invoice_id = {id}", ct).ConfigureAwait(false);
                    break;
                case Claim:
                    events.UnionWith(await db.FactClaimMovements.AsNoTracking().Where(f => f.LegalEntity == le && f.ClaimId == id).Select(f => f.SourceEventId).ToListAsync(ct).ConfigureAwait(false));
                    var claim = Guid.CreateVersion7();
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE rpt_conformed.fact_claim_movement SET claim_id = {claim}, policy_term_id = NULL WHERE legal_entity = {le} AND claim_id = {id}", ct).ConfigureAwait(false);
                    break;
                default:
                    break;
            }

            await ScrubLedgerAsync(le, [.. events], ct).ConfigureAwait(false);
            link.AnonymisedAt = now;
        }

        return changed;
    }

    private async Task AnonymisePolicyAsync(string le, Guid policyId, HashSet<Guid> events, CancellationToken ct)
    {
        var terms = await db.FactPolicyTerms.AsNoTracking().Where(f => f.LegalEntity == le && f.PolicyId == policyId).Select(f => f.TermId).Distinct().ToListAsync(ct).ConfigureAwait(false);
        events.UnionWith(await db.FactPolicyTerms.AsNoTracking().Where(f => f.LegalEntity == le && f.PolicyId == policyId).Select(f => f.SourceEventId).ToListAsync(ct).ConfigureAwait(false));
        var newPolicy = Guid.CreateVersion7();
        foreach (var term in terms)
        {
            var newTerm = Guid.CreateVersion7();
            events.UnionWith(await db.FactPremiums.AsNoTracking().Where(f => f.LegalEntity == le && f.TermId == term).Select(f => f.SourceEventId).ToListAsync(ct).ConfigureAwait(false));
            events.UnionWith(await db.FactClaimMovements.AsNoTracking().Where(f => f.LegalEntity == le && f.PolicyTermId == term).Select(f => f.SourceEventId).ToListAsync(ct).ConfigureAwait(false));
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE rpt_conformed.fact_policy_term SET policy_id = {newPolicy}, term_id = {newTerm}, postcode_area = NULL, reason = NULL WHERE legal_entity = {le} AND policy_id = {policyId} AND term_id = {term}", ct).ConfigureAwait(false);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE rpt_conformed.fact_premium SET term_id = {newTerm} WHERE legal_entity = {le} AND term_id = {term}", ct).ConfigureAwait(false);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE rpt_conformed.fact_claim_movement SET policy_term_id = {newTerm} WHERE legal_entity = {le} AND policy_term_id = {term}", ct).ConfigureAwait(false);
        }
    }

    /// <summary>The raw events behind erased rows keep their id and type (the ledger is evidence) but lose the aggregate id and the whole payload.</summary>
    private async Task ScrubLedgerAsync(string le, Guid[] eventIds, CancellationToken ct)
    {
        if (eventIds.Length == 0)
        {
            return;
        }

        var aggregate = Guid.CreateVersion7().ToString("D");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE rpt_raw.event_ledger SET aggregate_id = {aggregate}, envelope = jsonb_build_object('erased', true, 'registry', registry_name)
            WHERE legal_entity = {le} AND event_id = ANY({eventIds})
            """, ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE rpt_raw.quarantine SET envelope = jsonb_build_object('erased', true, 'registry', registry_name)
            WHERE event_id = ANY({eventIds})
            """, ct).ConfigureAwait(false);
    }

    private Task<int> CountRowsAsync(SubjectLinkRow link, CancellationToken ct) => link.Kind switch
    {
        Policy => db.FactPolicyTerms.AsNoTracking().CountAsync(f => f.LegalEntity == link.LegalEntity && f.PolicyId == link.BusinessId, ct),
        Invoice => db.FactPremiums.AsNoTracking().CountAsync(f => f.LegalEntity == link.LegalEntity && f.InvoiceId == link.BusinessId, ct),
        Claim => db.FactClaimMovements.AsNoTracking().CountAsync(f => f.LegalEntity == link.LegalEntity && f.ClaimId == link.BusinessId, ct),
        _ => Task.FromResult(0),
    };
}
