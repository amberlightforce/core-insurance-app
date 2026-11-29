using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Contracts.Events;
using CoreIns.Modules.Finance.Domain;
using CoreIns.Modules.Finance.Persistence;
using CoreIns.Modules.Finance.Posting;
using CoreIns.Modules.Finance.Queries;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.Services;

/// <summary>
/// Writes IFRS 17 groups and assignments (BO-FIN-14a, REQ-FIN-011, -126). FIN is the system of record (R-52): a term is assigned once, when POL
/// reports it bound; versions are immutable, and a correction appends a REVERSAL of the current version and then a new ASSIGNMENT. Everything
/// runs inside the caller's transaction (an event handler or a command) and publishes <c>Ifrs17GroupAssigned</c> per stored assignment.
/// </summary>
internal sealed class Ifrs17Assigner(FinanceDbContext db, ReferenceData reference, IEventPublisher events, IClock clock, RequestContext context)
{
    /// <summary>Assigns a term to its group by the default decision table; a term that has an assignment is left alone (stable per policy). Null when nothing was stored.</summary>
    public async Task<Ifrs17AssignmentRow?> AssignTermAsync(
        Guid legalEntityId, string legalEntityCode, Guid termId, string productCode, DateOnly start, DateOnly end, CancellationToken cancellationToken)
    {
        var profile = await reference.BookProfileAsync(legalEntityCode, cancellationToken).ConfigureAwait(false);
        if (profile is null || !profile.ActiveBooks.Contains(Ifrs17.Book, StringComparer.Ordinal) || end <= start || string.IsNullOrWhiteSpace(productCode))
        {
            return null;
        }

        await reference.LockAsync($"ifrs17:subject:{termId:N}", cancellationToken).ConfigureAwait(false);
        if (await db.Ifrs17Assignments.AsNoTracking().AnyAsync(a => a.LegalEntityId == legalEntityId && a.SubjectKind == Ifrs17.SubjectTerm && a.SubjectId == termId, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var paa = Ifrs17.PaaEligible(start, end);
        var group = await GroupAsync(
            legalEntityId, Ifrs17.Issued, Ifrs17.PortfolioOfProduct(productCode), Ifrs17.Cohort(start), Ifrs17.NoSignificantPossibility, Ifrs17.ModelOf(paa),
            profile.FunctionalCurrency.Code, paa, start, end, cancellationToken).ConfigureAwait(false);
        var row = NewRow(legalEntityId, Ifrs17.SubjectTerm, termId, 1, Ifrs17.AssignmentEntry, group.GroupId, start, Ifrs17.DefaultRuleId, Ifrs17.DefaultDecisionTable);
        db.Ifrs17Assignments.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        Publish(row, group);
        return row;
    }

    /// <summary>Creates the reinsurance-held group of an activated RI contract (one group per contract, REQ-FIN-139) and its assignment; idempotent.</summary>
    public async Task<Ifrs17AssignmentRow?> AssignRiContractAsync(
        Guid legalEntityId, string legalEntityCode, Guid riContractId, string contractNumber, string contractType, DateOnly start, DateOnly end, string currency,
        CancellationToken cancellationToken)
    {
        var profile = await reference.BookProfileAsync(legalEntityCode, cancellationToken).ConfigureAwait(false);
        if (profile is null || !profile.ActiveBooks.Contains(Ifrs17.Book, StringComparer.Ordinal) || end <= start)
        {
            return null;
        }

        await reference.LockAsync($"ifrs17:subject:{riContractId:N}", cancellationToken).ConfigureAwait(false);
        if (await db.Ifrs17Assignments.AsNoTracking().AnyAsync(a => a.LegalEntityId == legalEntityId && a.SubjectKind == Ifrs17.SubjectRiContract && a.SubjectId == riContractId, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        // TODO(hardening): the section or layer split of a reinsurance contract (sectionId) and the loss-recovery component on the linked issued groups (REQ-FIN-142).
        var paa = Ifrs17.PaaEligible(start, end);
        var group = await GroupAsync(
            legalEntityId, Ifrs17.ReinsuranceHeld, Ifrs17.PortfolioOfRiContract(string.IsNullOrWhiteSpace(contractNumber) ? contractType : contractNumber), Ifrs17.Cohort(start),
            Ifrs17.Remaining, Ifrs17.ModelOf(paa), string.IsNullOrWhiteSpace(currency) ? profile.FunctionalCurrency.Code : currency, paa, start, end, cancellationToken).ConfigureAwait(false);
        var row = NewRow(legalEntityId, Ifrs17.SubjectRiContract, riContractId, 1, Ifrs17.AssignmentEntry, group.GroupId, start, Ifrs17.DefaultRuleId, Ifrs17.DefaultDecisionTable);
        db.Ifrs17Assignments.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        Publish(row, group);
        return row;
    }

    /// <summary>
    /// <c>fin.Ifrs17Group.correctAssignment</c>: documented correction of a term's group. Appends a REVERSAL of the current version and a new ASSIGNMENT
    /// in the target group (created when missing). A dry run stores nothing.
    /// TODO(hardening): FIN-ERR-APPROVAL-REQUIRED, the two approvals of a correction (actuary and controller) through plt.Approval; today the permission is the only gate.
    /// </summary>
    public async Task<Result<Ifrs17GroupCorrectAssignmentResponse>> CorrectAsync(
        Guid legalEntityId, Ifrs17GroupCorrectAssignmentRequest request, bool dryRun, CancellationToken cancellationToken)
    {
        var target = request.TargetGroup;
        var profitability = ToCode(target.ProfitabilityGroup.ToString());
        if (string.IsNullOrWhiteSpace(request.Reason) || string.IsNullOrWhiteSpace(request.Evidence) || string.IsNullOrWhiteSpace(target.Portfolio) || string.IsNullOrWhiteSpace(target.Cohort))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "A correction needs a reason, evidence and a target portfolio and cohort.");
        }

        var termId = request.TermId.Value;
        await reference.LockAsync($"ifrs17:subject:{termId:N}", cancellationToken).ConfigureAwait(false);
        var versions = await db.Ifrs17Assignments.Where(a => a.LegalEntityId == legalEntityId && a.SubjectKind == Ifrs17.SubjectTerm && a.SubjectId == termId)
            .OrderBy(a => a.Version).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (versions.Count == 0)
        {
            return DomainError.Of(ModuleCode.FIN, "NOT-FOUND", "The term has no IFRS 17 assignment yet; there is nothing to correct.");
        }

        var current = versions[^1];
        if (current.EntryKind != Ifrs17.AssignmentEntry)
        {
            return DomainError.Of(ModuleCode.FIN, "STATE", "The latest version of the assignment is a reversal; the term is not in a group now.");
        }

        var from = await db.Ifrs17Groups.AsNoTracking().SingleAsync(g => g.GroupId == current.GroupId, cancellationToken).ConfigureAwait(false);
        var portfolio = target.Portfolio.Trim();
        var cohort = target.Cohort.Trim();
        var code = Ifrs17.GroupCode(portfolio, cohort, profitability, from.Model);
        if (string.Equals(code, from.GroupCode, StringComparison.Ordinal))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "The term is already in that group.");
        }

        var reversedVersion = current.Version;
        var nextVersion = current.Version + 2;
        if (dryRun)
        {
            var existing = await db.Ifrs17Groups.AsNoTracking().FirstOrDefaultAsync(g => g.LegalEntityId == legalEntityId && g.GroupCode == code, cancellationToken).ConfigureAwait(false);
            var preview = NewRow(legalEntityId, Ifrs17.SubjectTerm, termId, nextVersion, Ifrs17.AssignmentEntry, existing?.GroupId ?? Guid.Empty, current.RecognitionDate.Value, Ifrs17.CorrectionRuleId, Ifrs17.DefaultDecisionTable);
            return Response(preview, code, reversedVersion, dryRun: true);
        }

        var group = await GroupAsync(
            legalEntityId, from.Kind, portfolio, cohort, profitability, from.Model, from.Currency.Trim(), from.PaaEligible,
            from.CoverageStart?.Value, from.CoverageEnd?.Value, cancellationToken).ConfigureAwait(false);
        var reversal = NewRow(legalEntityId, Ifrs17.SubjectTerm, termId, current.Version + 1, Ifrs17.ReversalEntry, current.GroupId, current.RecognitionDate.Value, Ifrs17.CorrectionRuleId, Ifrs17.DefaultDecisionTable);
        reversal.CorrectionReason = request.Reason.Trim();
        reversal.CorrectionEvidence = request.Evidence.Trim();
        var assignment = NewRow(legalEntityId, Ifrs17.SubjectTerm, termId, nextVersion, Ifrs17.AssignmentEntry, group.GroupId, current.RecognitionDate.Value, Ifrs17.CorrectionRuleId, Ifrs17.DefaultDecisionTable);
        assignment.CorrectionReason = reversal.CorrectionReason;
        assignment.CorrectionEvidence = reversal.CorrectionEvidence;
        db.Ifrs17Assignments.AddRange(reversal, assignment);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        Publish(assignment, group);
        return Response(assignment, group.GroupCode, reversedVersion, dryRun: false);
    }

    /// <summary>Gets or creates a group (idempotent per legal entity and code); an existing group's coverage span widens to the new contract.</summary>
    public async Task<Ifrs17GroupRow> GroupAsync(
        Guid legalEntityId, string kind, string portfolio, string cohort, string profitabilityGroup, string model, string currency, bool paaEligible,
        DateOnly? coverageStart, DateOnly? coverageEnd, CancellationToken cancellationToken)
    {
        var code = Ifrs17.GroupCode(portfolio, cohort, profitabilityGroup, model);
        await reference.LockAsync($"ifrs17:group:{legalEntityId:N}:{code}", cancellationToken).ConfigureAwait(false);
        var group = await db.Ifrs17Groups.FirstOrDefaultAsync(g => g.LegalEntityId == legalEntityId && g.GroupCode == code, cancellationToken).ConfigureAwait(false);
        if (group is null)
        {
            group = new Ifrs17GroupRow
            {
                GroupId = Guid.CreateVersion7(), LegalEntityId = legalEntityId, GroupCode = code, Kind = kind, Portfolio = portfolio.ToUpperInvariant(), Cohort = cohort.ToUpperInvariant(),
                ProfitabilityGroup = profitabilityGroup, Model = model, State = Ifrs17.Open, Currency = currency, PaaEligible = paaEligible, LegalStatus = Ifrs17.Unverified,
                CoverageStart = coverageStart is { } s ? new BusinessDate(s) : null, CoverageEnd = coverageEnd is { } e ? new BusinessDate(e) : null, CreatedAt = clock.Now,
            };
            db.Ifrs17Groups.Add(group);
        }
        else
        {
            if (coverageStart is { } start && (group.CoverageStart is null || start < group.CoverageStart.Value.Value))
            {
                group.CoverageStart = new BusinessDate(start);
            }

            if (coverageEnd is { } end && (group.CoverageEnd is null || end > group.CoverageEnd.Value.Value))
            {
                group.CoverageEnd = new BusinessDate(end);
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return group;
    }

    public Ifrs17AssignmentRow NewRow(Guid legalEntityId, string subjectKind, Guid subjectId, int version, string entryKind, Guid groupId, DateOnly recognition, string ruleId, string table) => new()
    {
        AssignmentId = Guid.CreateVersion7(), LegalEntityId = legalEntityId, SubjectKind = subjectKind, SubjectId = subjectId, Version = version, EntryKind = entryKind, GroupId = groupId,
        RecognitionDate = new BusinessDate(recognition), RuleId = ruleId, DecisionTableVersion = table, RecordedBy = context.Actor.Id, RecordedAt = clock.Now,
    };

    public void Publish(Ifrs17AssignmentRow row, Ifrs17GroupRow group) =>
        events.Publish(new OutgoingEvent(
            EventDescriptor.From(Ifrs17GroupAssignedV1.Descriptor), "Ifrs17AssignmentSubject", row.SubjectId.ToString("D"),
            new Ifrs17GroupAssignedV1
            {
                SubjectKind = row.SubjectKind == Ifrs17.SubjectTerm ? Ifrs17GroupAssignedV1.SubjectKindValue.Term : Ifrs17GroupAssignedV1.SubjectKindValue.RiContract,
                TermId = row.SubjectKind == Ifrs17.SubjectTerm ? new PolicyTermId(row.SubjectId) : null,
                RiContractId = row.SubjectKind == Ifrs17.SubjectRiContract ? new RiContractId(row.SubjectId) : null,
                GroupId = group.GroupId, GroupCode = group.GroupCode, Portfolio = group.Portfolio, Cohort = group.Cohort, ProfitabilityGroup = group.ProfitabilityGroup, Model = group.Model,
                RecognitionDate = row.RecognitionDate, Version = row.Version,
            },
            BusinessKeys.Empty.With("assignmentSubjectId", row.SubjectId.ToString("D")).With("groupId", group.GroupId.ToString("D"))));

    private static Ifrs17GroupCorrectAssignmentResponse Response(Ifrs17AssignmentRow assignment, string groupCode, int reversedVersion, bool dryRun) => new()
    {
        NewAssignmentVersion = assignment.Version,
        ReversedVersion = reversedVersion,
        DryRun = dryRun,
        Assignment = Ifrs17Views.Assignment(assignment, groupCode),
        ApprovalRef = null,
    };

    /// <summary>"NO_SIGNIFICANT_POSSIBILITY" from the generated enum name "NoSignificantPossibility".</summary>
    private static string ToCode(string pascal) =>
        string.Concat(pascal.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + c : c.ToString())).ToUpperInvariant();
}
