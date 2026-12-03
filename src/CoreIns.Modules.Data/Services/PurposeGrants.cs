using System.Text.RegularExpressions;
using CoreIns.Modules.Data.Commands;
using CoreIns.Modules.Data.Contracts.Api;
using CoreIns.Modules.Data.Domain;
using CoreIns.Modules.Data.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Data.Services;

/// <summary>
/// Purpose-based access (BO-DAT-07, REQ-DAT-264): request, decide (a second person) and revoke a grant, and the gate that reads of personal
/// columns pass. Fail closed: no ACTIVE, unexpired grant of the caller for the purpose that covers the columns means no access (DAT-ERR-062).
/// </summary>
internal sealed partial class PurposeGrants(DataDbContext db, RequestContext context, IClock clock)
{
    private const int MaxExpiryDays = 365;

    [GeneratedRegex("^(USER|SERVICE|AI_AGENT):[^\\s,]{1,100}$")]
    private static partial Regex GranteePattern();

    private static DomainError Invalid(string message) => DomainError.Of(ModuleCode.DAT, PlatformErrors.Validation, message);

    private static DomainError NoScope() => DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "No legal entity in scope.");

    private static string Wire(PurposeGrantRequestRequest.PurposeValue purpose) => purpose switch
    {
        PurposeGrantRequestRequest.PurposeValue.ActuarialAnalysis => PurposeCatalogue.ActuarialAnalysis,
        PurposeGrantRequestRequest.PurposeValue.RegulatoryReporting => PurposeCatalogue.RegulatoryReporting,
        PurposeGrantRequestRequest.PurposeValue.FinancialClose => PurposeCatalogue.FinancialClose,
        PurposeGrantRequestRequest.PurposeValue.Audit => PurposeCatalogue.Audit,
        _ => string.Empty,
    };

    public async Task<Result<PurposeGrantRequestResponse>> RequestAsync(PurposeGrantRequestRequest request, CancellationToken ct)
    {
        if (context.LegalEntity?.Value is not { } entity)
        {
            return NoScope();
        }

        var purpose = Wire(request.Purpose);
        var dataSet = request.DataSet?.Trim() ?? string.Empty;
        var grantee = request.Grantee?.Trim() ?? string.Empty;
        if (!PurposeCatalogue.IsPurpose(purpose) || !GranteePattern().IsMatch(grantee))
        {
            return Invalid("purpose must be a known purpose and grantee an actor key such as USER:alice.");
        }

        var known = PurposeCatalogue.ColumnsOf(dataSet);
        var columns = (request.Columns ?? []).Select(c => c?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (known is null || columns.Count == 0 || columns.Count > 50 || columns.Any(c => !known.Contains(c, StringComparer.Ordinal)))
        {
            return DomainError.Of(ModuleCode.DAT, "061", "The data set or a column is not in the catalogue; a grant covers catalogued columns only.");
        }

        var refused = columns.Where(c => !PurposeCatalogue.Allows(dataSet, c, purpose)).ToList();
        if (refused.Count > 0)
        {
            return DomainError.Of(ModuleCode.DAT, "061", $"The purpose {purpose} is not allowed for the columns: {string.Join(", ", refused)}.");
        }

        var now = clock.Now;
        if (request.Expiry <= now || request.Expiry > now.Plus(TimeSpan.FromDays(MaxExpiryDays)))
        {
            return Invalid($"expiry must be in the future and at most {MaxExpiryDays} days ahead.");
        }

        var row = new PurposeGrantRow
        {
            GrantId = Guid.CreateVersion7(),
            LegalEntity = entity,
            Purpose = purpose,
            DataSet = dataSet,
            Columns = string.Join(',', columns),
            Grantee = grantee,
            ExpiresAt = request.Expiry,
            Status = "REQUESTED",
            RequestedBy = MartActors.Keys(context)[0],
            RequestedOnBehalfOf = context.OnBehalfOf is { } principal ? $"{principal.KindCode}:{principal.Id}" : null,
            RequestedAt = now,
        };
        db.PurposeGrants.Add(row);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new PurposeGrantRequestResponse { Grant = Map(row) };
    }

    public async Task<Result<PurposeGrantDecideResponse>> DecideAsync(PurposeGrantDecideRequest request, CancellationToken ct)
    {
        if (context.LegalEntity?.Value is not { } entity)
        {
            return NoScope();
        }

        var note = request.Note?.Trim();
        if (note is { Length: > 1000 })
        {
            return Invalid("note must be at most 1000 characters.");
        }

        var row = await db.PurposeGrants.FirstOrDefaultAsync(g => g.GrantId == request.GrantId && g.LegalEntity == entity, ct).ConfigureAwait(false);
        if (row is null)
        {
            return NotFound();
        }

        if (row.Status != "REQUESTED")
        {
            return DomainError.Of(ModuleCode.DAT, "STALE", "The grant has already been decided or revoked.");
        }

        // A second person decides: not the requester (nor whoever they acted for) and not the grantee.
        var actors = MartActors.Keys(context);
        if (actors.Any(a => a == row.RequestedBy || a == row.RequestedOnBehalfOf || a == row.Grantee))
        {
            return DomainError.Of(ModuleCode.DAT, "063", "The decider requested this grant or is its grantee; a second person must decide.");
        }

        var now = clock.Now;
        var approve = request.Decision == PurposeGrantDecideRequest.DecisionValue.Approve;
        if (approve && row.ExpiresAt <= now)
        {
            return DomainError.Of(ModuleCode.DAT, "STALE", "The requested expiry has passed; request the grant again.");
        }

        row.Status = approve ? "ACTIVE" : "REJECTED";
        row.DecidedBy = actors[0];
        row.DecidedAt = now;
        row.DecisionNote = note;
        row.RecordVersion++;
        if (await SaveAsync(ct).ConfigureAwait(false) is { } stale)
        {
            return stale;
        }

        return new PurposeGrantDecideResponse { Grant = Map(row) };
    }

    public async Task<Result<PurposeGrantRevokeResponse>> RevokeAsync(PurposeGrantRevokeRequest request, CancellationToken ct)
    {
        if (context.LegalEntity?.Value is not { } entity)
        {
            return NoScope();
        }

        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 1000)
        {
            return Invalid("reason is required (at most 1000 characters).");
        }

        var row = await db.PurposeGrants.FirstOrDefaultAsync(g => g.GrantId == request.GrantId && g.LegalEntity == entity, ct).ConfigureAwait(false);
        if (row is null)
        {
            return NotFound();
        }

        if (row.Status != "ACTIVE")
        {
            return DomainError.Of(ModuleCode.DAT, "STALE", "Only an active grant can be revoked.");
        }

        row.Status = "REVOKED";
        row.RevokedBy = MartActors.Keys(context)[0];
        row.RevokedAt = clock.Now;
        row.RevokeReason = reason;
        row.RecordVersion++;
        if (await SaveAsync(ct).ConfigureAwait(false) is { } stale)
        {
            return stale;
        }

        return new PurposeGrantRevokeResponse { Grant = Map(row) };
    }

    /// <summary>
    /// The gate: the caller needs, for each required data set, ACTIVE unexpired grants of this purpose that together cover the columns.
    /// A missing or unknown purpose, no legal entity or no grant all refuse (DAT-ERR-062).
    /// </summary>
    public async Task<DomainError?> RequireAsync(string? purpose, IReadOnlyList<(string DataSet, IReadOnlyList<string> Columns)> needs, CancellationToken ct)
    {
        const string Refusal = "No active purpose grant covers this read: request a grant (dat.PurposeGrant.request) for the purpose and have a second person approve it.";
        var wanted = purpose?.Trim().ToUpperInvariant();
        if (context.LegalEntity?.Value is not { } entity || !PurposeCatalogue.IsPurpose(wanted))
        {
            return DomainError.Of(ModuleCode.DAT, "062", "A valid purpose is required: " + string.Join(", ", PurposeCatalogue.Purposes) + ".");
        }

        var grantee = MartActors.Keys(context)[0];
        var now = clock.Now;
        var active = (await db.PurposeGrants.AsNoTracking()
                .Where(g => g.LegalEntity == entity && g.Grantee == grantee && g.Status == "ACTIVE" && g.Purpose == wanted).ToListAsync(ct).ConfigureAwait(false))
            .Where(g => g.ExpiresAt > now).ToList();
        foreach (var (dataSet, columns) in needs)
        {
            var covered = active.Where(g => g.DataSet == dataSet).SelectMany(g => g.Columns.Split(',')).ToHashSet(StringComparer.Ordinal);
            if (columns.Any(c => !covered.Contains(c)))
            {
                return DomainError.Of(ModuleCode.DAT, "062", Refusal);
            }
        }

        return null;
    }

    private static DomainError NotFound() => DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "The purpose grant does not exist.");

    private async Task<DomainError?> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return DomainError.Of(ModuleCode.DAT, "STALE", "The grant changed meanwhile.");
        }
    }

    private static PurposeGrant Map(PurposeGrantRow g) => new()
    {
        GrantId = g.GrantId,
        Status = g.Status switch
        {
            "ACTIVE" => PurposeGrant.StatusValue.Active,
            "REJECTED" => PurposeGrant.StatusValue.Rejected,
            "REVOKED" => PurposeGrant.StatusValue.Revoked,
            _ => PurposeGrant.StatusValue.Requested,
        },
        Purpose = g.Purpose switch
        {
            PurposeCatalogue.RegulatoryReporting => PurposeGrant.PurposeValue.RegulatoryReporting,
            PurposeCatalogue.FinancialClose => PurposeGrant.PurposeValue.FinancialClose,
            PurposeCatalogue.Audit => PurposeGrant.PurposeValue.Audit,
            _ => PurposeGrant.PurposeValue.ActuarialAnalysis,
        },
        DataSet = g.DataSet,
        Columns = g.Columns.Split(','),
        Grantee = g.Grantee,
        ExpiresAt = g.ExpiresAt,
        RequestedBy = g.RequestedBy,
        RequestedAt = g.RequestedAt,
        DecidedBy = g.DecidedBy,
        DecidedAt = g.DecidedAt,
        DecisionNote = g.DecisionNote,
        RevokedBy = g.RevokedBy,
        RevokedAt = g.RevokedAt,
        RevokeReason = g.RevokeReason,
        RecordVersion = g.RecordVersion,
    };
}
