using System.Globalization;
using CoreIns.Modules.Compliance.Clocks;
using CoreIns.Modules.Compliance.Contracts;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Paging;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence = CoreIns.Modules.Compliance.Persistence;

namespace CoreIns.Modules.Compliance.Returns;

/// <summary>
/// ENFIA confirmations (BO-CMP-10, REQ-CMP-185..188, BR-CMP-041): import the authority's match requests, propose a match against the residential policies
/// (cover days of the reference year, required risks), let an analyst decide, and have a different person transmit. The cover rule is checked by
/// the system on every CONFIRM; an analyst cannot override it. Rules are Unverified (see <see cref="ReturnRules"/>): transmission is refused in Production until Settled.
/// </summary>
internal sealed class EnfiaEngine(
    Persistence.ComplianceDbContext db,
    ClockEngine clocks,
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    IHostEnvironment environment,
    IConfiguration configuration,
    IServiceProvider services)
{
    private Instant Now => clocks.Now;

    private string Actor => context.Actor.Id;

    private LegalEntityId LegalEntity => ClockLookup.LegalEntity(context, legalEntities);

    private ReturnRules Rules => ReturnRules.From(configuration);

    private static DomainError Err(string code, string message) => DomainError.Of(ModuleCode.CMP, code, message);

    private static EnfiaConfirmationView View(EnfiaConfirmationRow r) => new()
    {
        ConfirmationId = r.ConfirmationId,
        BatchId = r.BatchId,
        ReferenceYear = r.ReferenceYear,
        TaxpayerAfmMasked = AnnualReturnEngine.Mask(r.TaxpayerAfm),
        PropertyId = r.PropertyId,
        DeclaredPolicyNumber = r.DeclaredPolicyNumber,
        Status = Enum.Parse<EnfiaConfirmationView.StatusValue>(r.Status, ignoreCase: true),
        Proposal = Enum.Parse<EnfiaConfirmationView.ProposalValue>(r.Proposal, ignoreCase: true),
        ProposalReason = r.ProposalReason,
        MatchedPolicyNumber = r.MatchedPolicyNumber,
        CoverDays = r.CoverDays,
        RequiredCoverDays = r.RequiredCoverDays,
        Decision = r.Decision is null ? null : Enum.Parse<EnfiaConfirmationView.DecisionValue>(r.Decision, ignoreCase: true),
        DecisionReason = r.DecisionReason,
        DecidedBy = r.DecidedBy,
        DecidedAt = r.DecidedAt,
        TransmittedBy = r.TransmittedBy,
        TransmittedAt = r.TransmittedAt,
        TransmissionChannel = r.TransmissionChannel,
        AcknowledgementReference = r.AcknowledgementReference,
        RulesLegalStatus = Enum.Parse<EnfiaConfirmationView.RulesLegalStatusValue>(r.RulesLegalStatus, ignoreCase: true),
        DueDate = r.DueDate,
        CreatedAt = r.CreatedAt,
        RecordVersion = r.RecordVersion,
    };

    public async Task<(IReadOnlyList<EnfiaConfirmationView> Items, string? Next, int Limit)> QueryAsync(
        string? cursor, int? limit, string? status, string? referenceYear, string? batchId, CancellationToken ct)
    {
        var take = KeysetPaging.Clamp(limit);
        var after = Dsar.DsarReader.Cursor(cursor);
        var legalEntity = LegalEntity;
        var query = db.Set<EnfiaConfirmationRow>().AsNoTracking().Where(r => r.LegalEntityId == legalEntity);
        if (!string.IsNullOrWhiteSpace(status))
        {
            var wanted = status.Trim().ToUpperInvariant();
            query = query.Where(r => r.Status == wanted);
        }

        if (int.TryParse(referenceYear, NumberStyles.None, CultureInfo.InvariantCulture, out var year))
        {
            query = query.Where(r => r.ReferenceYear == year);
        }

        if (Guid.TryParse(batchId, out var batch))
        {
            query = query.Where(r => r.BatchId == batch);
        }

        var allIds = await query.Select(r => r.ConfirmationId).ToListAsync(ct).ConfigureAwait(false);
        var pageIds = KeysetPaging.IdsAfter(allIds, after, take + 1).ToList();
        var rows = (await query.Where(r => pageIds.Contains(r.ConfirmationId)).ToListAsync(ct).ConfigureAwait(false)).OrderBy(r => r.ConfirmationId).ToList();
        var (page, next) = KeysetPaging.Slice(rows, take, r => KeysetPaging.Encode(KeysetPaging.Part(r.ConfirmationId)));
        return ([.. page.Select(View)], next, take);
    }

    private async Task<Result<List<EnfiaConfirmationRow>>> LoadAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        var legalEntity = LegalEntity;
        var rows = await db.Set<EnfiaConfirmationRow>().Where(r => r.LegalEntityId == legalEntity && distinct.Contains(r.ConfirmationId)).ToListAsync(ct).ConfigureAwait(false);
        return rows.Count != distinct.Count
            ? Err("NOT-FOUND", "At least one confirmation does not exist in your legal entity.")
            : rows;
    }

    private async Task<Result<IReadOnlyList<EnfiaConfirmationView>>> SaveAsync(List<EnfiaConfirmationRow> rows, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            row.RecordVersion++;
        }

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Err("ENFIA-STATE", "A confirmation changed meanwhile; reload and try again.");
        }

        return rows.OrderBy(r => r.ConfirmationId).Select(View).ToList();
    }

    // --- import ---

    public async Task<Result<EnfiaConfirmationImportResponse>> ImportAsync(EnfiaConfirmationImportRequest request, CancellationToken ct)
    {
        var rules = Rules;
        var validator = services.GetService<IIdValidator>();
        var problems = new List<string>();
        var items = new List<(string Afm, string Property, string? Policy)>();
        for (var i = 0; i < request.Items.Count; i++)
        {
            var item = request.Items[i];
            var afm = item.TaxpayerAfm.Trim();
            var property = item.PropertyId.Trim();
            if (afm.Length == 0 || property.Length == 0)
            {
                problems.Add($"item {i + 1}: taxpayerAfm and propertyId are required");
            }
            else if (!await AfmValidAsync(validator, afm, ct).ConfigureAwait(false))
            {
                problems.Add($"item {i + 1}: the tax number fails the check-digit validation");
            }
            else
            {
                items.Add((afm, property, string.IsNullOrWhiteSpace(item.DeclaredPolicyNumber) ? null : item.DeclaredPolicyNumber.Trim()));
            }

            if (problems.Count >= 5)
            {
                break;
            }
        }

        if (problems.Count > 0)
        {
            return Err("VALIDATION-BLOCKING", "The import was refused: " + string.Join("; ", problems) + ".");
        }

        var legalEntity = LegalEntity;
        var year = request.ReferenceYear;
        var existing = (await db.Set<EnfiaConfirmationRow>().AsNoTracking().Where(r => r.LegalEntityId == legalEntity && r.ReferenceYear == year)
            .Select(r => new { r.TaxpayerAfm, r.PropertyId }).ToListAsync(ct).ConfigureAwait(false)).Select(r => (r.TaxpayerAfm, r.PropertyId)).ToHashSet();
        var batch = Guid.NewGuid();
        var created = new List<EnfiaConfirmationRow>();
        var duplicates = 0;
        foreach (var (afm, property, policy) in items)
        {
            if (!existing.Add((afm, property)))
            {
                duplicates++;
                continue;
            }

            created.Add(new EnfiaConfirmationRow
            {
                ConfirmationId = Guid.NewGuid(),
                LegalEntityId = legalEntity,
                BatchId = batch,
                ReferenceYear = year,
                TaxpayerAfm = afm,
                PropertyId = property,
                DeclaredPolicyNumber = policy,
                RulesLegalStatus = rules.Status,
                DueDate = rules.EnfiaDue(year),
                CreatedAt = Now,
                RecordVersion = 1,
            });
        }

        db.AddRange(created);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new EnfiaConfirmationImportResponse { BatchId = batch, Confirmations = [.. created.Select(View)], DuplicateCount = duplicates };
    }

    private static async Task<bool> AfmValidAsync(IIdValidator? validator, string afm, CancellationToken ct)
    {
        if (validator is null)
        {
            return false;
        }

        try
        {
            return (await validator.ValidateAsync(new IdScheme("AFM"), afm, IdValidationContext.None, ct).ConfigureAwait(false)).Status == IdValidationStatus.Valid;
        }
        catch (SpiException)
        {
            return false;
        }
    }

    // --- matching ---

    private sealed record Outcome(string Proposal, string Reason, string? PolicyNumber, int? Days);

    /// <summary>Days of the reference year covered by the policies that hold every required risk (union, so renewals do not double count).</summary>
    private static (int Days, string? PolicyNumber, bool AnyRiskHolder) Cover(IEnumerable<ResidentialPropertyPolicy> candidates, int year, ReturnRules rules)
    {
        var first = new DateOnly(year, 1, 1);
        var last = new DateOnly(year, 12, 31);
        var required = rules.EnfiaRequiredRisks.Select(r => r.ToUpperInvariant()).ToList();
        var days = new HashSet<int>();
        string? number = null;
        var anyHolder = false;
        foreach (var p in candidates.OrderBy(p => p.CoverStart).ThenBy(p => p.PolicyNumber, StringComparer.Ordinal))
        {
            var risks = p.CoveredRisks.Select(r => r.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
            if (!required.All(risks.Contains))
            {
                continue;
            }

            anyHolder = true;
            number ??= p.PolicyNumber;
            var start = p.CoverStart > first ? p.CoverStart : first;
            var end = p.CoverEnd < last ? p.CoverEnd : last;
            for (var d = start.DayNumber; d <= end.DayNumber; d++)
            {
                days.Add(d);
            }
        }

        return (days.Count, number, anyHolder);
    }

    private static Outcome Evaluate(List<ResidentialPropertyPolicy> candidates, int year, ReturnRules rules)
    {
        if (candidates.Count == 0)
        {
            return new Outcome("NONE", "No policy of this owner matches the property.", null, null);
        }

        var (days, number, anyHolder) = Cover(candidates, year, rules);
        if (!anyHolder)
        {
            return new Outcome("DECLINE", $"No matching policy holds all required risks ({string.Join(", ", rules.EnfiaRequiredRisks)}).", candidates[0].PolicyNumber, 0);
        }

        return days >= rules.EnfiaMinCoverDays
            ? new Outcome("CONFIRM", $"{days} cover days in {year} (at least {rules.EnfiaMinCoverDays} required).", number, days)
            : new Outcome("DECLINE", $"{days} cover days in {year}; at least {rules.EnfiaMinCoverDays} are required.", number, days);
    }

    private static List<ResidentialPropertyPolicy> Candidates(IReadOnlyList<ResidentialPropertyPolicy> policies, EnfiaConfirmationRow row) =>
        [.. policies.Where(p => p.HolderAfm == row.TaxpayerAfm
            && ((!string.IsNullOrEmpty(row.DeclaredPolicyNumber) && p.PolicyNumber == row.DeclaredPolicyNumber)
                || (!string.IsNullOrEmpty(p.PropertyId) && p.PropertyId == row.PropertyId)))];

    private Result<IResidentialPropertyPolicySource> Source()
    {
        if (services.GetService<IResidentialPropertyPolicySource>() is { } source)
        {
            return Result.Success(source);
        }

        return Err("RETURN-SOURCE-UNAVAILABLE", "No residential property policy source is bound; matches cannot be proposed (fail closed).");
    }

    public async Task<Result<EnfiaConfirmationProposeResponse>> ProposeAsync(EnfiaConfirmationProposeRequest request, CancellationToken ct)
    {
        List<EnfiaConfirmationRow> rows;
        if (request.Ids is { Count: > 0 } ids)
        {
            var loaded = await LoadAsync(ids, ct).ConfigureAwait(false);
            if (loaded.IsFailure)
            {
                return loaded.Error!;
            }

            rows = loaded.Value;
        }
        else if (request.BatchId is { } batch)
        {
            var legalEntity = LegalEntity;
            rows = await db.Set<EnfiaConfirmationRow>().Where(r => r.LegalEntityId == legalEntity && r.BatchId == batch).ToListAsync(ct).ConfigureAwait(false);
            if (rows.Count == 0)
            {
                return Err("NOT-FOUND", "The batch has no confirmations in your legal entity.");
            }
        }
        else
        {
            return Err("ENFIA-STATE", "Give a batchId or the ids to propose.");
        }

        if (rows.Any(r => r.Status is EnfiaStatuses.Decided or EnfiaStatuses.Transmitted))
        {
            return Err("ENFIA-STATE", "A confirmation that is already decided or transmitted cannot be proposed again.");
        }

        var rules = Rules;
        var source = Source();
        if (source.IsFailure)
        {
            return source.Error!;
        }

        foreach (var group in rows.GroupBy(r => r.ReferenceYear))
        {
            var policies = await source.Value.ListAsync(new DateOnly(group.Key, 1, 1), new DateOnly(group.Key, 12, 31), ct).ConfigureAwait(false);
            foreach (var row in group)
            {
                var outcome = rules.EnfiaRulesComplete
                    ? Evaluate(Candidates(policies, row), group.Key, rules)
                    : new Outcome("NONE", "The ENFIA rules (risks, minimum cover days or deadline) are empty; no proposal is made.", null, null);
                row.Status = EnfiaStatuses.Proposed;
                row.Proposal = outcome.Proposal;
                row.ProposalReason = outcome.Reason;
                row.MatchedPolicyNumber = outcome.PolicyNumber;
                row.CoverDays = outcome.Days;
                row.RequiredCoverDays = rules.EnfiaMinCoverDays;
                row.RulesLegalStatus = rules.Status;
                row.DueDate = rules.EnfiaDue(group.Key);
            }
        }

        var saved = await SaveAsync(rows, ct).ConfigureAwait(false);
        return saved.IsFailure ? saved.Error! : new EnfiaConfirmationProposeResponse { Confirmations = saved.Value };
    }

    // --- decide ---

    public async Task<Result<EnfiaConfirmationDecideResponse>> DecideAsync(EnfiaConfirmationDecideRequest request, CancellationToken ct)
    {
        var ids = request.Decisions.Select(d => d.Id).ToList();
        if (ids.Distinct().Count() != ids.Count)
        {
            return Err("VALIDATION-BLOCKING", "A confirmation can be decided once per call.");
        }

        var loaded = await LoadAsync(ids, ct).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var rows = loaded.Value.ToDictionary(r => r.ConfirmationId);
        if (rows.Values.Any(r => r.Status != EnfiaStatuses.Proposed))
        {
            return Err("ENFIA-STATE", "Only PROPOSED confirmations can be decided.");
        }

        var rules = Rules;
        IResidentialPropertyPolicySource? source = null;
        foreach (var decision in request.Decisions)
        {
            var row = rows[decision.Id];
            if (decision.Decision == EnfiaConfirmationDecision.DecisionValue.Decline)
            {
                if (string.IsNullOrWhiteSpace(decision.Reason))
                {
                    return Err("VALIDATION-BLOCKING", "A decline needs a reason.");
                }

                row.Decision = "DECLINE";
                row.DecisionReason = decision.Reason.Trim();
            }
            else
            {
                if (!rules.EnfiaRulesComplete)
                {
                    return Err("VALIDATION-BLOCKING", "The ENFIA rules are empty; a confirmation cannot be given (fail closed).");
                }

                if (string.IsNullOrWhiteSpace(decision.PolicyNumber))
                {
                    if (row.Proposal != "CONFIRM")
                    {
                        return Err("VALIDATION-BLOCKING", $"Confirmation {row.ConfirmationId} has no confirming proposal; name the policy that covers the property, or decline.");
                    }
                }
                else
                {
                    var found = Source();
                    if (found.IsFailure)
                    {
                        return found.Error!;
                    }

                    source ??= found.Value;
                    var policies = await source.ListAsync(new DateOnly(row.ReferenceYear, 1, 1), new DateOnly(row.ReferenceYear, 12, 31), ct).ConfigureAwait(false);
                    var chosen = policies.Where(p => p.HolderAfm == row.TaxpayerAfm && p.PolicyNumber == decision.PolicyNumber.Trim()).ToList();
                    var outcome = Evaluate(chosen, row.ReferenceYear, rules);
                    if (outcome.Proposal != "CONFIRM")
                    {
                        return Err("VALIDATION-BLOCKING", $"Policy {decision.PolicyNumber.Trim()} cannot confirm confirmation {row.ConfirmationId}: {outcome.Reason}");
                    }

                    row.MatchedPolicyNumber = outcome.PolicyNumber;
                    row.CoverDays = outcome.Days;
                    row.RequiredCoverDays = rules.EnfiaMinCoverDays;
                }

                row.Decision = "CONFIRM";
                row.DecisionReason = string.IsNullOrWhiteSpace(decision.Reason) ? null : decision.Reason.Trim();
            }

            row.Status = EnfiaStatuses.Decided;
            row.DecidedBy = Actor;
            row.DecidedAt = Now;
        }

        var saved = await SaveAsync([.. rows.Values], ct).ConfigureAwait(false);
        return saved.IsFailure ? saved.Error! : new EnfiaConfirmationDecideResponse { Confirmations = saved.Value };
    }

    // --- transmit ---

    public async Task<Result<EnfiaConfirmationTransmitResponse>> TransmitAsync(EnfiaConfirmationTransmitRequest request, CancellationToken ct)
    {
        var loaded = await LoadAsync(request.Ids, ct).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var rows = loaded.Value;
        if (rows.Any(r => r.Status != EnfiaStatuses.Decided))
        {
            return Err("ENFIA-STATE", "Only DECIDED confirmations can be transmitted.");
        }

        var me = new HashSet<string>(StringComparer.Ordinal) { Actor };
        if (context.OnBehalfOf is { } principal)
        {
            me.Add(principal.Id);
        }

        if (rows.Any(r => r.DecidedBy is not null && me.Contains(r.DecidedBy)))
        {
            return Err("APPROVAL-SAME-USER", "The person who decided a confirmation cannot transmit it (maker is not checker).");
        }

        if (environment.IsProduction() && (!Rules.IsSettled || rows.Any(r => r.RulesLegalStatus != ReturnRules.Settled)))
        {
            return Err("RETURN-RULES-UNVERIFIED", "The ENFIA rules are not Settled; Production refuses to transmit confirmations (D-USR-19).");
        }

        var now = Now;
        foreach (var row in rows)
        {
            row.Status = EnfiaStatuses.Transmitted;
            row.TransmittedBy = Actor;
            row.TransmittedAt = now;
            row.TransmissionChannel = request.Channel.Trim();
            row.AcknowledgementReference = string.IsNullOrWhiteSpace(request.AcknowledgementReference) ? null : request.AcknowledgementReference.Trim();
        }

        var saved = await SaveAsync(rows, ct).ConfigureAwait(false);
        return saved.IsFailure ? saved.Error! : new EnfiaConfirmationTransmitResponse { Confirmations = saved.Value };
    }
}
