using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Persistence;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Market.Commands;

internal sealed record ProposeTerm(TerminologyProposeRequest Request) : ICommand<TerminologyProposeResponse>;

internal sealed record ApproveTerm(TerminologyApproveRequest Request) : ICommand<TerminologyApproveResponse>;

/// <summary>
/// Maker-checker terminology base of record (BO-MKT-07, REQ-MKT-342). A proposal carries the Greek and English wording of a term and waits
/// PENDING_APPROVAL; a different person approves or rejects it. The proposer, and the principal of an AI or service proposer, can never decide it
/// (PITFALLS 5). One proposal per term waits at a time. Approving a version supersedes the earlier approved one. Rows are never deleted.
/// </summary>
internal sealed class TerminologyEngine(MarketDbContext db, RequestContext context, IClock clock)
{
    private const string Pending = "PENDING_APPROVAL";
    private static readonly string[] RequiredLanguages = ["el", "en"];

    private static DomainException Refuse(string code, string detail) => new(DomainError.Of(ModuleCode.MKT, code, detail));

    private static string Actor(ActorRef actor) => $"{actor.KindCode}:{actor.Id}";

    internal static TerminologyListItem View(TerminologyEntryRow row) => new()
    {
        EntryId = row.Id, Term = row.Term, Version = row.Version, Status = row.Status switch
        {
            "PENDING_APPROVAL" => TerminologyStatus.PendingApproval,
            "APPROVED" => TerminologyStatus.Approved,
            "REJECTED" => TerminologyStatus.Rejected,
            _ => TerminologyStatus.Superseded,
        },
        Renderings = JsonSerializer.Deserialize<Dictionary<string, string>>(row.RenderingsJson) ?? [],
        ProposedAt = row.ProposedAt, DecidedAt = row.DecidedAt,
    };

    private void EnsurePerson()
    {
        if (context.Actor.Kind != ActorKind.User)
        {
            throw Refuse("SOD-VIOLATION", "A person must take terminology changes.");
        }
    }

    public async Task<TerminologyProposeResponse> ProposeAsync(TerminologyProposeRequest r, CancellationToken ct)
    {
        EnsurePerson();
        var term = r.Term?.Trim() ?? string.Empty;
        if (term.Length is < 1 or > 120)
        {
            throw Refuse("TERM-VALIDATION", "A term of 1 to 120 characters is required.");
        }

        var renderings = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (language, text) in r.Renderings ?? new Dictionary<string, string>())
        {
            var trimmed = text?.Trim() ?? string.Empty;
            if (trimmed.Length is < 1 or > 500)
            {
                throw Refuse("TERM-VALIDATION", $"The wording in '{language}' must be 1 to 500 characters.");
            }

            renderings[language.Trim().ToLowerInvariant()] = trimmed;
        }

        if (RequiredLanguages.Any(l => !renderings.ContainsKey(l)))
        {
            throw Refuse("TERM-VALIDATION", "A wording in both el and en is required.");
        }

        var key = term.ToLowerInvariant();
        if (await db.TerminologyEntries.AnyAsync(e => e.TermKey == key && e.Status == Pending, ct).ConfigureAwait(false))
        {
            throw Refuse("STALE", "A proposal of this term is already waiting for approval.");
        }

        var latest = await db.TerminologyEntries.Where(e => e.TermKey == key).MaxAsync(e => (int?)e.Version, ct).ConfigureAwait(false) ?? 0;
        var row = new TerminologyEntryRow
        {
            Id = Guid.CreateVersion7(), TermKey = key, Term = term, Version = latest + 1, Status = Pending,
            RenderingsJson = JsonSerializer.Serialize(renderings), ProposedBy = Actor(context.Actor),
            ProposedPrincipal = context.OnBehalfOf is { } principal ? Actor(principal) : null, ProposedAt = clock.Now,
        };
        if (!context.DryRun)
        {
            db.TerminologyEntries.Add(row);
            await SaveAsync(ct).ConfigureAwait(false);
        }

        return new TerminologyProposeResponse { Entry = View(row) };
    }

    public async Task<TerminologyApproveResponse> ApproveAsync(TerminologyApproveRequest r, CancellationToken ct)
    {
        EnsurePerson();
        var row = await db.TerminologyEntries.SingleOrDefaultAsync(e => e.Id == r.EntryId, ct).ConfigureAwait(false)
            ?? throw Refuse("TERM-NOT-FOUND", "No such proposal exists.");
        if (row.Status != Pending)
        {
            throw Refuse("STALE", "The proposal is no longer pending.");
        }

        var mine = new HashSet<string> { Actor(context.Actor) };
        if (context.OnBehalfOf is { } me)
        {
            mine.Add(Actor(me));
        }

        if (mine.Contains(row.ProposedBy) || (row.ProposedPrincipal is not null && mine.Contains(row.ProposedPrincipal)))
        {
            throw Refuse("SOD-VIOLATION", "The person who proposed the term cannot approve it.");
        }

        var approve = r.Decision == TerminologyApproveRequest.DecisionValue.Approve;
        row.Status = approve ? "APPROVED" : "REJECTED";
        row.DecidedBy = Actor(context.Actor);
        row.DecidedPrincipal = context.OnBehalfOf is { } principal ? Actor(principal) : null;
        row.DecidedAt = clock.Now;
        row.RecordVersion++;
        if (approve)
        {
            foreach (var old in await db.TerminologyEntries.Where(e => e.TermKey == row.TermKey && e.Status == "APPROVED" && e.Id != row.Id).ToListAsync(ct).ConfigureAwait(false))
            {
                old.Status = "SUPERSEDED";
                old.RecordVersion++;
            }
        }

        await SaveAsync(ct).ConfigureAwait(false);
        return new TerminologyApproveResponse { Entry = View(row) };
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Refuse("STALE", "The proposal was decided by someone else.");
        }
        catch (DbUpdateException)
        {
            throw Refuse("STALE", "Another proposal of this term is already waiting for approval.");
        }
    }
}

internal sealed class ProposeTermHandler(TerminologyEngine engine) : ICommandHandler<ProposeTerm, TerminologyProposeResponse>
{
    public async Task<Result<TerminologyProposeResponse>> HandleAsync(ProposeTerm c, CancellationToken ct)
    {
        try { return await engine.ProposeAsync(c.Request, ct).ConfigureAwait(false); }
        catch (DomainException ex) { return ex.Error; }
    }
}

internal sealed class ApproveTermHandler(TerminologyEngine engine) : ICommandHandler<ApproveTerm, TerminologyApproveResponse>
{
    public async Task<Result<TerminologyApproveResponse>> HandleAsync(ApproveTerm c, CancellationToken ct)
    {
        try { return await engine.ApproveAsync(c.Request, ct).ConfigureAwait(false); }
        catch (DomainException ex) { return ex.Error; }
    }
}

internal sealed class ProposeTermAuditor : ICommandAuditor<ProposeTerm, TerminologyProposeResponse>
{
    public CommandAuditFacts Describe(ProposeTerm c, Result<TerminologyProposeResponse>? result) => new()
    {
        ObjectRef = result is { IsSuccess: true } ok ? new ObjectRef(ModuleCode.MKT, "Terminology", ok.Value.Entry.EntryId.ToString("D")) : new ObjectRef(ModuleCode.MKT, "Terminology", "unknown"),
        BusinessKeys = BusinessKeys.Empty,
        Changes = result is { IsSuccess: true } ok2 ? AuditDiff.Compute(new { status = "NONE" }, new { status = ok2.Value.Entry.Status.ToString(), version = ok2.Value.Entry.Version }) : [],
    };
}

internal sealed class ApproveTermAuditor : ICommandAuditor<ApproveTerm, TerminologyApproveResponse>
{
    public CommandAuditFacts Describe(ApproveTerm c, Result<TerminologyApproveResponse>? result) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.MKT, "Terminology", c.Request.EntryId.ToString("D")),
        BusinessKeys = BusinessKeys.Empty,
        Changes = result is { IsSuccess: true } ok ? AuditDiff.Compute(new { status = "PENDING_APPROVAL" }, new { status = ok.Value.Entry.Status.ToString() }) : [],
    };
}
