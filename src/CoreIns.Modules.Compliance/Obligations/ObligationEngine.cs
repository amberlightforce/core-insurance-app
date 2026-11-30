using System.Globalization;
using System.Text.RegularExpressions;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Modules.Compliance.Contracts.Events;
using CoreIns.Modules.Compliance.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CoreIns.Modules.Compliance.Obligations;

/// <summary>
/// Obligations register, control registry and regulatory change intake and triage (BO-CMP-13, REQ-CMP-006, REQ-CMP-226..236).
/// The register is also the registry the evidence endpoint checks requirement and control ids against (<see cref="CheckEvidenceReferencesAsync"/>).
/// </summary>
internal sealed partial class ObligationEngine(ComplianceDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IEventPublisher events)
{
    public const int MaxLinks = 200;

    public static readonly string[] LinkTypes = ["REQ", "BR", "NFR", "CLOCK", "PACK_RULE", "CONTROL"];

    private static readonly string[] Frequencies = ["CONTINUOUS", "MONTHLY", "QUARTERLY", "ANNUAL", "ON_EVENT"];

    private static readonly string[] Moscows = ["MUST", "SHOULD", "COULD", "WONT"];

    private static readonly string[] Impacts = ["LOW", "MEDIUM", "HIGH"];

    [GeneratedRegex("^REQ-[A-Z]{2,5}-[0-9]{1,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex RequirementPattern();

    [GeneratedRegex("^(BR|NFR)-[A-Z]{2,5}-[0-9]{1,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex RulePattern();

    [GeneratedRegex("^[A-Z][A-Z0-9_.-]{1,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    private LegalEntityId LegalEntity =>
        legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    private static DomainError Err(string code, string message) => DomainError.Of(ModuleCode.CMP, code, message);

    // ---- obligations ----

    public async Task<Result<ObligationView>> CreateObligationAsync(ObligationCreateRequest request, CancellationToken ct)
    {
        if (!ObligationCode.TryParse(request.Code?.Trim(), out var code))
        {
            return Err("VALIDATION", "The obligation code must look like OBL-GDPR.");
        }

        var bad = CheckText(request.Title, 300, true, "title") ?? CheckText(request.Source, 500, true, "source") ?? CheckText(request.Description, 4000, false, "description")
            ?? CheckText(request.OwnerRole, 100, false, "ownerRole") ?? CheckText(request.Jurisdiction, 64, false, "jurisdiction");
        if (bad is not null)
        {
            return bad;
        }

        var status = string.IsNullOrWhiteSpace(request.Status) ? "ACTIVE" : request.Status.Trim().ToUpperInvariant();
        if (status is not ("DRAFT" or "ACTIVE"))
        {
            return Err("VALIDATION", "A new obligation is DRAFT or ACTIVE.");
        }

        var le = LegalEntity;
        if (await db.Set<ObligationRow>().AnyAsync(o => o.LegalEntityId == le && o.Code == code.Value, ct).ConfigureAwait(false))
        {
            return Err("OBLIGATION-EXISTS", $"Obligation {code} is already in the register.");
        }

        var links = await ValidateLinksAsync(le, request.Links, ct).ConfigureAwait(false);
        if (links.IsFailure)
        {
            return links.Error!;
        }

        var now = clock.Now;
        var row = new ObligationRow
        {
            LegalEntityId = le,
            Code = code.Value,
            Title = request.Title.Trim(),
            Source = request.Source.Trim(),
            Description = Blank(request.Description),
            OwnerRole = Blank(request.OwnerRole),
            Jurisdiction = Blank(request.Jurisdiction),
            Status = status,
            CreatedBy = context.Actor.Id,
            CreatedAt = now,
            UpdatedAt = now,
            RecordVersion = 1,
        };
        db.Add(row);
        AddLinks(le, row.Code, links.Value);
        PublishChanged(row.Code, "CREATED", now);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Err("OBLIGATION-EXISTS", $"Obligation {code} is already in the register.");
        }

        return ToView(row, links.Value);
    }

    public async Task<Result<ObligationView>> UpdateObligationAsync(ObligationUpdateRequest request, CancellationToken ct)
    {
        var le = LegalEntity;
        var row = await db.Set<ObligationRow>().SingleOrDefaultAsync(o => o.LegalEntityId == le && o.Code == request.Code, ct).ConfigureAwait(false);
        if (row is null)
        {
            return Err("NOT-FOUND", $"Obligation {request.Code} is not in the register.");
        }

        if (row.RecordVersion != request.ExpectedVersion)
        {
            return Err("STALE-VERSION", $"Obligation {row.Code} is at version {row.RecordVersion}, not {request.ExpectedVersion}; reload it and retry.");
        }

        var bad = CheckText(request.Title, 300, false, "title") ?? CheckText(request.Source, 500, false, "source") ?? CheckText(request.Description, 4000, false, "description")
            ?? CheckText(request.OwnerRole, 100, false, "ownerRole") ?? CheckText(request.Jurisdiction, 64, false, "jurisdiction") ?? CheckText(request.Reason, 500, false, "reason");
        if (bad is not null)
        {
            return bad;
        }

        var change = "UPDATED";
        if (request.Status is { } wanted)
        {
            var status = wanted.Trim().ToUpperInvariant();
            if (status is not ("DRAFT" or "ACTIVE" or "RETIRED"))
            {
                return Err("VALIDATION", "The status is DRAFT, ACTIVE or RETIRED.");
            }

            if (status != row.Status)
            {
                if (row.Status == "RETIRED" || (status == "DRAFT" && row.Status == "ACTIVE"))
                {
                    return Err("VALIDATION", $"An obligation cannot move from {row.Status} to {status}.");
                }

                if (status == "RETIRED" && string.IsNullOrWhiteSpace(request.Reason))
                {
                    return Err("VALIDATION", "Retiring an obligation needs a reason.");
                }

                row.Status = status;
                change = status == "RETIRED" ? "RETIRED" : "ACTIVATED";
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Title)) { row.Title = request.Title.Trim(); }
        if (!string.IsNullOrWhiteSpace(request.Source)) { row.Source = request.Source.Trim(); }
        if (request.Description is not null) { row.Description = Blank(request.Description); }
        if (request.OwnerRole is not null) { row.OwnerRole = Blank(request.OwnerRole); }
        if (request.Jurisdiction is not null) { row.Jurisdiction = Blank(request.Jurisdiction); }

        IReadOnlyList<ObligationLinkRow> links;
        if (request.Links is not null)
        {
            var validated = await ValidateLinksAsync(le, request.Links, ct).ConfigureAwait(false);
            if (validated.IsFailure)
            {
                return validated.Error!;
            }

            var existing = await db.Set<ObligationLinkRow>().Where(l => l.LegalEntityId == le && l.ObligationCode == row.Code).ToListAsync(ct).ConfigureAwait(false);
            var target = validated.Value.ToDictionary(l => l.TargetType + "|" + l.TargetId, StringComparer.Ordinal);
            // Links are end-dated (Active = false), never deleted: the application role has no DELETE grant.
            foreach (var old in existing)
            {
                if (target.TryGetValue(old.TargetType + "|" + old.TargetId, out var keep))
                {
                    old.Active = true;
                    old.TargetMoscow = keep.TargetMoscow;
                    old.TargetPhase = keep.TargetPhase;
                    target.Remove(old.TargetType + "|" + old.TargetId);
                }
                else
                {
                    old.Active = false;
                }
            }

            AddLinks(le, row.Code, target.Values);
            links = [.. existing.Where(e => e.Active), .. target.Values];
        }
        else
        {
            links = await db.Set<ObligationLinkRow>().AsNoTracking().Where(l => l.LegalEntityId == le && l.Active && l.ObligationCode == row.Code).ToListAsync(ct).ConfigureAwait(false);
        }

        var now = clock.Now;
        row.UpdatedAt = now;
        row.RecordVersion++;
        PublishChanged(row.Code, change, now);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Err("STALE-VERSION", $"Obligation {row.Code} was changed by someone else; reload it and retry.");
        }

        return ToView(row, links);
    }

    public async Task<Result<ObligationView>> GetObligationAsync(string code, CancellationToken ct)
    {
        var le = LegalEntity;
        var row = await db.Set<ObligationRow>().AsNoTracking().SingleOrDefaultAsync(o => o.LegalEntityId == le && o.Code == code, ct).ConfigureAwait(false);
        if (row is null)
        {
            return Err("NOT-FOUND", $"Obligation {code} is not in the register.");
        }

        var links = await db.Set<ObligationLinkRow>().AsNoTracking().Where(l => l.LegalEntityId == le && l.Active && l.ObligationCode == code).ToListAsync(ct).ConfigureAwait(false);
        return ToView(row, links);
    }

    public async Task<Result<ObligationListPage>> ListObligationsAsync(string? cursor, int? limit, string? status, string? targetId, CancellationToken ct)
    {
        var le = LegalEntity;
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var query = db.Set<ObligationRow>().AsNoTracking().Where(o => o.LegalEntityId == le);
        if (!string.IsNullOrWhiteSpace(status))
        {
            var wanted = status.Trim().ToUpperInvariant();
            if (wanted is not ("DRAFT" or "ACTIVE" or "RETIRED"))
            {
                return Err("VALIDATION", "The status filter is DRAFT, ACTIVE or RETIRED.");
            }

            query = query.Where(o => o.Status == wanted);
        }

        if (!string.IsNullOrWhiteSpace(targetId))
        {
            var target = targetId.Trim();
            query = query.Where(o => db.Set<ObligationLinkRow>().Any(l => l.LegalEntityId == le && l.Active && l.ObligationCode == o.Code && l.TargetId == target));
        }

        if (!string.IsNullOrEmpty(cursor))
        {
            query = query.Where(o => o.Code.CompareTo(cursor) > 0);
        }

        var rows = await query.OrderBy(o => o.Code).Take(take + 1).ToListAsync(ct).ConfigureAwait(false);
        var page = rows.Take(take).ToList();
        var codes = page.Select(o => o.Code).ToList();
        var links = await db.Set<ObligationLinkRow>().AsNoTracking().Where(l => l.LegalEntityId == le && l.Active && codes.Contains(l.ObligationCode)).ToListAsync(ct).ConfigureAwait(false);
        return new ObligationListPage
        {
            Items = [.. page.Select(o => ToView(o, links.Where(l => l.ObligationCode == o.Code).ToList()))],
            NextCursor = rows.Count > take ? page[^1].Code : null,
            Limit = take,
        };
    }

    // ---- controls ----

    public async Task<Result<ControlView>> CreateControlAsync(ControlCreateRequest request, CancellationToken ct)
    {
        var controlId = request.ControlId?.Trim() ?? string.Empty;
        if (!CodePattern().IsMatch(controlId))
        {
            return Err("VALIDATION", "The control id is a code of capitals, digits, '-', '_' or '.', for example CTL-CMP-001.");
        }

        var bad = CheckText(request.Title, 300, true, "title") ?? CheckText(request.Description, 4000, false, "description") ?? CheckText(request.OwnerRole, 100, false, "ownerRole");
        if (bad is not null)
        {
            return bad;
        }

        var frequency = request.Frequency?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!Frequencies.Contains(frequency))
        {
            return Err("VALIDATION", $"The frequency is one of {string.Join(", ", Frequencies)}.");
        }

        var requirements = (request.RequirementIds ?? []).Select(r => r.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (requirements.Count > MaxLinks)
        {
            return Err("VALIDATION", $"A control addresses at most {MaxLinks} requirements.");
        }

        var unknown = requirements.FirstOrDefault(r => !RequirementPattern().IsMatch(r));
        if (unknown is not null)
        {
            return Err("REQ-UNKNOWN", $"'{unknown}' is not a requirement id (REQ-<MODULE>-<number>).");
        }

        var le = LegalEntity;
        if (await db.Set<ControlRow>().AnyAsync(c => c.LegalEntityId == le && c.ControlId == controlId, ct).ConfigureAwait(false))
        {
            return Err("CONTROL-EXISTS", $"Control {controlId} is already registered.");
        }

        var row = new ControlRow
        {
            LegalEntityId = le,
            ControlId = controlId,
            Title = request.Title.Trim(),
            Description = Blank(request.Description),
            OwnerRole = Blank(request.OwnerRole),
            Frequency = frequency,
            Status = "ACTIVE",
            RequirementIds = [.. requirements],
            CreatedBy = context.Actor.Id,
            CreatedAt = clock.Now,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Err("CONTROL-EXISTS", $"Control {controlId} is already registered.");
        }

        return ToView(row);
    }

    public async Task<Result<ControlListPage>> ListControlsAsync(string? cursor, int? limit, CancellationToken ct)
    {
        var le = LegalEntity;
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var query = db.Set<ControlRow>().AsNoTracking().Where(c => c.LegalEntityId == le);
        if (!string.IsNullOrEmpty(cursor))
        {
            query = query.Where(c => c.ControlId.CompareTo(cursor) > 0);
        }

        var rows = await query.OrderBy(c => c.ControlId).Take(take + 1).ToListAsync(ct).ConfigureAwait(false);
        var page = rows.Take(take).ToList();
        return new ControlListPage { Items = [.. page.Select(ToView)], NextCursor = rows.Count > take ? page[^1].ControlId : null, Limit = take };
    }

    // ---- regulatory change ----

    public async Task<Result<RegulatoryChangeView>> IntakeChangeAsync(RegulatoryChangeIntakeRequest request, CancellationToken ct)
    {
        var bad = CheckText(request.Title, 300, true, "title") ?? CheckText(request.Source, 500, true, "source") ?? CheckText(request.Reference, 200, false, "reference")
            ?? CheckText(request.Summary, 4000, false, "summary") ?? CheckText(request.Jurisdiction, 64, false, "jurisdiction");
        if (bad is not null)
        {
            return bad;
        }

        string? effective = null;
        if (!string.IsNullOrWhiteSpace(request.EffectiveDate))
        {
            if (!DateOnly.TryParseExact(request.EffectiveDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                return Err("VALIDATION", "The effective date is YYYY-MM-DD.");
            }

            effective = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        var le = LegalEntity;
        var codes = await CheckObligationCodesAsync(le, request.ObligationCodes, ct).ConfigureAwait(false);
        if (codes.IsFailure)
        {
            return codes.Error!;
        }

        var row = new RegulatoryChangeRow
        {
            ChangeId = Guid.CreateVersion7(),
            LegalEntityId = le,
            Title = request.Title.Trim(),
            Source = request.Source.Trim(),
            Reference = Blank(request.Reference),
            Summary = Blank(request.Summary),
            EffectiveDate = effective,
            Jurisdiction = Blank(request.Jurisdiction),
            Status = "NEW",
            ObligationCodes = [.. codes.Value],
            RaisedBy = context.Actor.Id,
            RaisedAt = clock.Now,
            RecordVersion = 1,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ToView(row);
    }

    public async Task<Result<RegulatoryChangeView>> TriageChangeAsync(RegulatoryChangeTriageRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(request.ChangeId, out var changeId))
        {
            return Err("NOT-FOUND", "The change item is not known.");
        }

        var le = LegalEntity;
        var row = await db.Set<RegulatoryChangeRow>().SingleOrDefaultAsync(c => c.LegalEntityId == le && c.ChangeId == changeId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return Err("NOT-FOUND", "The change item is not known.");
        }

        var decision = request.Decision?.Trim().ToUpperInvariant() ?? string.Empty;
        var impact = string.IsNullOrWhiteSpace(request.ImpactLevel) ? null : request.ImpactLevel.Trim().ToUpperInvariant();
        var bad = CheckText(request.Assessment, 4000, false, "assessment");
        if (bad is not null)
        {
            return bad;
        }

        if (impact is not null && !Impacts.Contains(impact))
        {
            return Err("VALIDATION", "The impact level is LOW, MEDIUM or HIGH.");
        }

        var next = decision switch
        {
            "START_ASSESSMENT" when row.Status == "NEW" => "IN_ASSESSMENT",
            "ASSESSED" when row.Status == "IN_ASSESSMENT" => "ASSESSED",
            "NOT_APPLICABLE" when row.Status is "NEW" or "IN_ASSESSMENT" => "NOT_APPLICABLE",
            _ => null,
        };
        if (next is null)
        {
            return Err(decision is "START_ASSESSMENT" or "ASSESSED" or "NOT_APPLICABLE" ? "CHANGE-STATE" : "VALIDATION",
                decision is "START_ASSESSMENT" or "ASSESSED" or "NOT_APPLICABLE" ? $"A change item that is {row.Status} cannot take the decision {decision}." : "The decision is START_ASSESSMENT, ASSESSED or NOT_APPLICABLE.");
        }

        if (next is "ASSESSED" or "NOT_APPLICABLE" && string.IsNullOrWhiteSpace(request.Assessment))
        {
            return Err("VALIDATION", "An assessment text is required to close a change item.");
        }

        if (next == "ASSESSED" && impact is null)
        {
            return Err("VALIDATION", "An assessed change item needs an impact level.");
        }

        if (request.ObligationCodes is not null)
        {
            var codes = await CheckObligationCodesAsync(le, request.ObligationCodes, ct).ConfigureAwait(false);
            if (codes.IsFailure)
            {
                return codes.Error!;
            }

            row.ObligationCodes = [.. codes.Value];
        }

        var now = clock.Now;
        row.Status = next;
        row.ImpactLevel = impact ?? row.ImpactLevel;
        if (!string.IsNullOrWhiteSpace(request.Assessment))
        {
            row.Assessment = request.Assessment.Trim();
        }

        if (next != "IN_ASSESSMENT")
        {
            row.AssessedBy = context.Actor.Id;
            row.AssessedAt = now;
        }

        row.RecordVersion++;
        if (next == "ASSESSED")
        {
            foreach (var code in row.ObligationCodes)
            {
                PublishChanged(code, "REGULATORY_CHANGE_ASSESSED", now);
            }
        }

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Err("CHANGE-STATE", "The change item was changed by someone else; reload it and retry.");
        }

        return ToView(row);
    }

    public async Task<Result<RegulatoryChangeListPage>> ListChangesAsync(string? cursor, int? limit, string? status, CancellationToken ct)
    {
        var le = LegalEntity;
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var query = db.Set<RegulatoryChangeRow>().AsNoTracking().Where(c => c.LegalEntityId == le);
        if (!string.IsNullOrWhiteSpace(status))
        {
            var wanted = status.Trim().ToUpperInvariant();
            if (wanted is not ("NEW" or "IN_ASSESSMENT" or "ASSESSED" or "NOT_APPLICABLE"))
            {
                return Err("VALIDATION", "The status filter is NEW, IN_ASSESSMENT, ASSESSED or NOT_APPLICABLE.");
            }

            query = query.Where(c => c.Status == wanted);
        }

        if (!string.IsNullOrEmpty(cursor))
        {
            if (!Guid.TryParse(cursor, out var after))
            {
                return Err("VALIDATION", "The cursor is not valid.");
            }

            query = query.Where(c => c.ChangeId.CompareTo(after) > 0);
        }

        var rows = await query.OrderBy(c => c.ChangeId).Take(take + 1).ToListAsync(ct).ConfigureAwait(false);
        var page = rows.Take(take).ToList();
        return new RegulatoryChangeListPage
        {
            Items = [.. page.Select(ToView)],
            NextCursor = rows.Count > take ? page[^1].ChangeId.ToString("D", CultureInfo.InvariantCulture) : null,
            Limit = take,
        };
    }

    // ---- registry lookups for the evidence endpoint ----

    /// <summary>
    /// The register is the registry evidence is checked against, but only once it holds entries: with no REQ link and no control registered
    /// the evidence endpoint keeps its form-only check (TODO(hardening): make this strict once the register is seeded in every environment).
    /// </summary>
    public async Task<Result<bool>> CheckEvidenceReferencesAsync(LegalEntityId le, IReadOnlyCollection<string> requirementIds, IReadOnlyCollection<string> controlIds, CancellationToken ct)
    {
        var linked = await db.Set<ObligationLinkRow>().AsNoTracking().Where(l => l.LegalEntityId == le && l.Active && l.TargetType == "REQ").Select(l => l.TargetId).Distinct().ToListAsync(ct).ConfigureAwait(false);
        var fromControls = await db.Set<ControlRow>().AsNoTracking().Where(c => c.LegalEntityId == le).Select(c => c.RequirementIds).ToListAsync(ct).ConfigureAwait(false);
        var known = new HashSet<string>(linked.Concat(fromControls.SelectMany(r => r)), StringComparer.Ordinal);
        if (known.Count > 0)
        {
            var missing = requirementIds.FirstOrDefault(r => !known.Contains(r));
            if (missing is not null)
            {
                return Err("REQ-UNKNOWN", $"Requirement {missing} is not linked to any obligation or control in the register.");
            }
        }

        if (await db.Set<ControlRow>().AsNoTracking().AnyAsync(c => c.LegalEntityId == le, ct).ConfigureAwait(false))
        {
            var knownControls = await db.Set<ControlRow>().AsNoTracking().Where(c => c.LegalEntityId == le && controlIds.Contains(c.ControlId)).Select(c => c.ControlId).ToListAsync(ct).ConfigureAwait(false);
            var missingControl = controlIds.FirstOrDefault(c => !knownControls.Contains(c));
            if (missingControl is not null)
            {
                return Err("CONTROL-UNKNOWN", $"Control {missingControl} is not in the control register.");
            }
        }

        return true;
    }

    // ---- helpers ----

    private async Task<Result<IReadOnlyList<ObligationLinkRow>>> ValidateLinksAsync(LegalEntityId le, IReadOnlyList<ObligationLink>? input, CancellationToken ct)
    {
        var links = new List<ObligationLinkRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in input ?? [])
        {
            var type = link.TargetType?.Trim().ToUpperInvariant() ?? string.Empty;
            var id = link.TargetId?.Trim() ?? string.Empty;
            if (!LinkTypes.Contains(type) || id.Length is 0 or > 64)
            {
                return Err("VALIDATION", $"A link needs a targetType of {string.Join(", ", LinkTypes)} and a targetId of up to 64 characters.");
            }

            var ok = type switch
            {
                "REQ" => RequirementPattern().IsMatch(id),
                "BR" or "NFR" => RulePattern().IsMatch(id) && id.StartsWith(type + "-", StringComparison.Ordinal),
                _ => CodePattern().IsMatch(id),
            };
            if (!ok)
            {
                return type == "REQ" ? Err("REQ-UNKNOWN", $"'{id}' is not a requirement id (REQ-<MODULE>-<number>).") : Err("VALIDATION", $"'{id}' is not a valid {type} id.");
            }

            var moscow = string.IsNullOrWhiteSpace(link.TargetMoscow) ? null : link.TargetMoscow.Trim().ToUpperInvariant();
            if (moscow is not null && !Moscows.Contains(moscow))
            {
                return Err("VALIDATION", "targetMoscow is MUST, SHOULD, COULD or WONT.");
            }

            if (link.TargetPhase is { Length: > 32 })
            {
                return Err("VALIDATION", "targetPhase is at most 32 characters.");
            }

            if (seen.Add(type + "|" + id))
            {
                links.Add(new ObligationLinkRow { LegalEntityId = le, Active = true, TargetType = type, TargetId = id, TargetMoscow = moscow, TargetPhase = Blank(link.TargetPhase) });
            }
        }

        if (links.Count > MaxLinks)
        {
            return Err("VALIDATION", $"An obligation has at most {MaxLinks} links.");
        }

        var controlIds = links.Where(l => l.TargetType == "CONTROL").Select(l => l.TargetId).ToList();
        if (controlIds.Count > 0)
        {
            var known = await db.Set<ControlRow>().AsNoTracking().Where(c => c.LegalEntityId == le && controlIds.Contains(c.ControlId)).Select(c => c.ControlId).ToListAsync(ct).ConfigureAwait(false);
            var missing = controlIds.FirstOrDefault(c => !known.Contains(c));
            if (missing is not null)
            {
                return Err("CONTROL-UNKNOWN", $"Control {missing} is not in the control register.");
            }
        }

        // TODO(hardening): check CLOCK targets against cmp.ClockDef and PACK_RULE targets against the market pack; BR and NFR ids against the requirement catalogue.
        return Result.Success<IReadOnlyList<ObligationLinkRow>>(links);
    }

    private void AddLinks(LegalEntityId le, string code, IEnumerable<ObligationLinkRow> links)
    {
        foreach (var link in links)
        {
            link.LegalEntityId = le;
            link.ObligationCode = code;
            db.Add(link);
        }
    }

    private async Task<Result<IReadOnlyList<string>>> CheckObligationCodesAsync(LegalEntityId le, IReadOnlyList<string>? input, CancellationToken ct)
    {
        var codes = (input ?? []).Select(c => c.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (codes.Count > 50)
        {
            return Err("VALIDATION", "A change item names at most 50 obligations.");
        }

        if (codes.Count == 0)
        {
            return Result.Success<IReadOnlyList<string>>(codes);
        }

        var known = await db.Set<ObligationRow>().AsNoTracking().Where(o => o.LegalEntityId == le && codes.Contains(o.Code)).Select(o => o.Code).ToListAsync(ct).ConfigureAwait(false);
        var missing = codes.FirstOrDefault(c => !known.Contains(c));
        return missing is not null ? Err("OBLIGATION-UNKNOWN", $"Obligation {missing} is not in the register.") : Result.Success<IReadOnlyList<string>>(codes);
    }

    private void PublishChanged(string code, string change, Instant now) =>
        events.Publish(new OutgoingEvent(
            EventDescriptor.From(ObligationChangedV1.Descriptor), "Obligation", code,
            new ObligationChangedV1 { ObligationCode = ObligationCode.Parse(code), Change = change },
            BusinessKeys.Empty.With("obligationCode", code)) { OccurredAt = now });

    private static DomainError? CheckText(string? value, int max, bool required, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return required ? Err("VALIDATION", $"{name} is required.") : null;
        }

        return value.Trim().Length > max ? Err("VALIDATION", $"{name} is at most {max} characters.") : null;
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static ObligationView ToView(ObligationRow o, IEnumerable<ObligationLinkRow> links) => new()
    {
        Code = o.Code,
        Title = o.Title,
        Source = o.Source,
        Description = o.Description,
        OwnerRole = o.OwnerRole,
        Status = o.Status,
        Jurisdiction = o.Jurisdiction,
        Links = [.. links.OrderBy(l => l.TargetType, StringComparer.Ordinal).ThenBy(l => l.TargetId, StringComparer.Ordinal)
            .Select(l => new ObligationLink { TargetType = l.TargetType, TargetId = l.TargetId, TargetMoscow = l.TargetMoscow, TargetPhase = l.TargetPhase })],
        RecordVersion = o.RecordVersion,
        CreatedBy = o.CreatedBy,
        CreatedAt = o.CreatedAt,
        UpdatedAt = o.UpdatedAt,
    };

    private static ControlView ToView(ControlRow c) => new()
    {
        ControlId = c.ControlId,
        Title = c.Title,
        Description = c.Description,
        OwnerRole = c.OwnerRole,
        Frequency = c.Frequency,
        Status = c.Status,
        RequirementIds = [.. c.RequirementIds],
        CreatedBy = c.CreatedBy,
        CreatedAt = c.CreatedAt,
    };

    private static RegulatoryChangeView ToView(RegulatoryChangeRow c) => new()
    {
        ChangeId = c.ChangeId.ToString("D", CultureInfo.InvariantCulture),
        Title = c.Title,
        Source = c.Source,
        Reference = c.Reference,
        Summary = c.Summary,
        EffectiveDate = c.EffectiveDate,
        Jurisdiction = c.Jurisdiction,
        Status = c.Status,
        ImpactLevel = c.ImpactLevel,
        Assessment = c.Assessment,
        ObligationCodes = [.. c.ObligationCodes],
        RaisedBy = c.RaisedBy,
        RaisedAt = c.RaisedAt,
        AssessedBy = c.AssessedBy,
        AssessedAt = c.AssessedAt,
        RecordVersion = c.RecordVersion,
    };
}
