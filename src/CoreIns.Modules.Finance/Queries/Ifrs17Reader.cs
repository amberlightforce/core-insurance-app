using System.Globalization;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Domain;
using CoreIns.Modules.Finance.Persistence;
using CoreIns.Modules.Reinsurance.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Dapper;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.Queries;

/// <summary>Maps stored IFRS 17 rows to the contract views.</summary>
internal static class Ifrs17Views
{
    /// <summary>"REINSURANCE_HELD" to the generated enum member name "ReinsuranceHeld".</summary>
    public static T EnumOf<T>(string code) where T : struct, Enum =>
        Enum.Parse<T>(string.Concat(code.Split('_').Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant())));

    public static Ifrs17GroupView Group(Ifrs17GroupRow g, int termCount) => new()
    {
        GroupId = g.GroupId, GroupCode = g.GroupCode, Kind = EnumOf<Ifrs17GroupView.KindValue>(g.Kind), Portfolio = g.Portfolio, Cohort = g.Cohort,
        ProfitabilityGroup = EnumOf<Ifrs17GroupView.ProfitabilityGroupValue>(g.ProfitabilityGroup), Model = EnumOf<Ifrs17GroupView.ModelValue>(g.Model),
        State = EnumOf<Ifrs17GroupView.StateValue>(g.State), Currency = CoreIns.SharedKernel.Currency.FromCode(g.Currency.Trim()), PaaEligible = g.PaaEligible,
        LegalStatus = EnumOf<Ifrs17GroupView.LegalStatusValue>(g.LegalStatus), TermCount = termCount, CoverageStart = g.CoverageStart, CoverageEnd = g.CoverageEnd,
    };

    public static Ifrs17AssignmentView Assignment(Ifrs17AssignmentRow a, string groupCode) => new()
    {
        AssignmentId = a.AssignmentId, SubjectKind = EnumOf<Ifrs17AssignmentView.SubjectKindValue>(a.SubjectKind),
        TermId = a.SubjectKind == Ifrs17.SubjectTerm ? new PolicyTermId(a.SubjectId) : null,
        RiContractId = a.SubjectKind == Ifrs17.SubjectRiContract ? new RiContractId(a.SubjectId) : null,
        GroupId = a.GroupId, GroupCode = groupCode, Version = a.Version, EntryKind = EnumOf<Ifrs17AssignmentView.EntryKindValue>(a.EntryKind), RecognitionDate = a.RecognitionDate,
        RuleId = a.RuleId, DecisionTableVersion = a.DecisionTableVersion, CorrectionReason = a.CorrectionReason, CorrectionEvidence = a.CorrectionEvidence, RecordedAt = a.RecordedAt,
    };
}

/// <summary>
/// Read side of the IFRS 17 groups (BO-FIN-14a): assignment by term and by RI contract, the group registry, and the LRC movement tables derived from the
/// IFRS17 book journals (GL-2110; the earning run's release is the insurance revenue line). Scoped to the caller's legal entity.
/// </summary>
internal sealed class Ifrs17Reader(FinanceDbContext db, DbSession session, IReinsuranceContractService reinsurance)
{
    private const string CurrentCte = """
        WITH cur AS (
          SELECT DISTINCT ON (subject_kind, subject_id) subject_kind, subject_id, group_id, entry_kind
            FROM fin.ifrs17_assignment WHERE legal_entity_id = @le ORDER BY subject_kind, subject_id, version DESC)
        """;

    /// <summary>The assignment of a term as at <paramref name="validAt"/> (now when null), or pending while FIN has not assigned it.</summary>
    public async Task<Ifrs17GroupAssignmentResponse> AssignmentAsync(Guid legalEntity, Guid termId, Instant? validAt, CancellationToken cancellationToken)
    {
        var current = await CurrentAsync(legalEntity, Ifrs17.SubjectTerm, termId, validAt, cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            return new Ifrs17GroupAssignmentResponse { Pending = true, TermId = new PolicyTermId(termId) };
        }

        var group = await db.Ifrs17Groups.AsNoTracking().SingleAsync(g => g.GroupId == current.GroupId, cancellationToken).ConfigureAwait(false);
        return new Ifrs17GroupAssignmentResponse
        {
            Pending = false, TermId = new PolicyTermId(termId), GroupId = group.GroupId, GroupCode = group.GroupCode, Portfolio = group.Portfolio, Cohort = group.Cohort,
            ProfitabilityGroup = group.ProfitabilityGroup, Model = group.Model, RecognitionDate = current.RecognitionDate, Version = current.Version,
            Assignment = Ifrs17Views.Assignment(current, group.GroupCode),
        };
    }

    /// <summary>The reinsurance-held group of an RI contract (R-52) with the issued groups it covers; pending while the contract is not active or not yet assigned.</summary>
    public async Task<Result<Ifrs17GroupRiHeldAssignmentResponse>> RiHeldAsync(Guid legalEntity, Guid riContractId, Instant? validAt, CancellationToken cancellationToken)
    {
        var current = await CurrentAsync(legalEntity, Ifrs17.SubjectRiContract, riContractId, validAt, cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            // The RI registry tells a contract that does not exist (404) from one that is not active yet (pending).
            try
            {
                await reinsurance.GetAsync(riContractId.ToString("D"), cancellationToken).ConfigureAwait(false);
            }
            catch (DomainException ex)
            {
                return ex.Error;
            }

            return new Ifrs17GroupRiHeldAssignmentResponse { Pending = true, LinksIssuedGroups = [] };
        }

        var group = await db.Ifrs17Groups.AsNoTracking().SingleAsync(g => g.GroupId == current.GroupId, cancellationToken).ConfigureAwait(false);
        var links = await LinksAsync(legalEntity, [group.GroupId], cancellationToken).ConfigureAwait(false);
        return new Ifrs17GroupRiHeldAssignmentResponse
        {
            Pending = false, Group = Ifrs17Views.Group(group, (await TermCountsAsync(legalEntity, cancellationToken).ConfigureAwait(false)).GetValueOrDefault(group.GroupId)),
            Assignment = Ifrs17Views.Assignment(current, group.GroupCode),
            LinksIssuedGroups = [.. links.Where(l => l.Held == group.GroupId).Select(l => l.Link).Where(l => l.Kind == Ifrs17GroupLink.KindValue.Issued)],
        };
    }

    /// <summary>One group by id or by code.</summary>
    public async Task<Ifrs17GroupGetResponse?> GetAsync(Guid legalEntity, string idOrCode, CancellationToken cancellationToken)
    {
        var groups = db.Ifrs17Groups.AsNoTracking().Where(g => g.LegalEntityId == legalEntity);
        var upper = idOrCode.ToUpperInvariant();
        var group = Guid.TryParse(idOrCode, out var id)
            ? await groups.SingleOrDefaultAsync(g => g.GroupId == id, cancellationToken).ConfigureAwait(false)
            : await groups.SingleOrDefaultAsync(g => g.GroupCode == upper, cancellationToken).ConfigureAwait(false);
        if (group is null)
        {
            return null;
        }

        var item = (await ItemsAsync(legalEntity, [group], cancellationToken).ConfigureAwait(false))[0];
        return new Ifrs17GroupGetResponse { Group = item.Group, Status = item.Status, Links = item.Links };
    }

    /// <summary>The group registry, filtered by <c>groupId</c> or <c>filters</c> (<c>portfolio=..,cohort=..,kind=..,profitabilityGroup=..,state=..</c>), by group code, cursor paged.</summary>
    public async Task<Result<Ifrs17GroupListPage>> ListAsync(Guid legalEntity, Guid? groupId, string? filters, string? cursor, int limit, CancellationToken cancellationToken)
    {
        var offset = 0;
        if (cursor is not null && !int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out offset))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "The cursor is not valid.");
        }

        var query = db.Ifrs17Groups.AsNoTracking().Where(g => g.LegalEntityId == legalEntity);
        if (groupId is { } id)
        {
            query = query.Where(g => g.GroupId == id);
        }

        foreach (var part in (filters ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
            var value = pair.Length == 2 ? pair[1].ToUpperInvariant() : string.Empty;
            switch (pair[0].ToLowerInvariant())
            {
                case "portfolio" when value.Length > 0:
                    query = query.Where(g => g.Portfolio == value);
                    break;
                case "cohort" when value.Length > 0:
                    query = query.Where(g => g.Cohort == value);
                    break;
                case "kind" when value.Length > 0:
                    query = query.Where(g => g.Kind == value);
                    break;
                case "profitabilitygroup" when value.Length > 0:
                    query = query.Where(g => g.ProfitabilityGroup == value);
                    break;
                case "state" when value.Length > 0:
                    query = query.Where(g => g.State == value);
                    break;
                default:
                    return DomainError.Of(ModuleCode.FIN, "VALIDATION", $"Unknown or empty filter '{part}'. Use portfolio, cohort, kind, profitabilityGroup or state as key=value.");
            }
        }

        var rows = await query.OrderBy(g => g.GroupCode).Skip(offset).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var more = rows.Count > limit;
        var items = await ItemsAsync(legalEntity, [.. rows.Take(limit)], cancellationToken).ConfigureAwait(false);
        return new Ifrs17GroupListPage { Items = items, NextCursor = more ? (offset + limit).ToString(CultureInfo.InvariantCulture) : null, Limit = limit };
    }

    /// <summary>
    /// LRC (excluding loss component) roll-forward per issued group for an accounting period: opening, premiums written, adjustments (credits), insurance revenue
    /// (the earning run's release) and closing, from the IFRS17 book's GL-2110 lines of the terms currently assigned to the group.
    /// TODO(hardening): loss component, LIC (needs grouped claim reserves) and the PREMIUMS_RECEIVED presentation basis; the ledger posts LRC at written premium.
    /// </summary>
    public async Task<Result<Ifrs17MovementsResponse>> MovementsAsync(Guid legalEntity, string? groupPortfolio, string? period, string functionalCurrency, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(period) || Ifrs17.Period(period) is not var (from, to))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "period (yyyy-MM) is required.");
        }

        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new { le = legalEntity, account = Earning.LrcAccount, earning = Earning.SourceEventType, book = Ifrs17.Book, filter = groupPortfolio?.Trim().ToUpperInvariant() });
        args.Add("from", from, System.Data.DbType.Date);
        args.Add("to", to, System.Data.DbType.Date);
        var rows = (await connection.QueryAsync<MovementRecord>(new CommandDefinition(
            CurrentCte + """

            SELECT g.group_id AS GroupId, g.group_code AS GroupCode, g.portfolio AS Portfolio, g.cohort AS Cohort,
              coalesce(sum(CASE WHEN j.accounting_date < @from THEN (CASE l.side WHEN 'CREDIT' THEN l.amount_functional ELSE -l.amount_functional END) END), 0) AS Opening,
              coalesce(sum(CASE WHEN j.accounting_date >= @from AND j.source_event_type <> @earning AND l.side = 'CREDIT' THEN l.amount_functional END), 0) AS Written,
              coalesce(sum(CASE WHEN j.accounting_date >= @from AND j.source_event_type <> @earning AND l.side = 'DEBIT' THEN -l.amount_functional END), 0) AS Adjustments,
              coalesce(sum(CASE WHEN j.accounting_date >= @from AND j.source_event_type = @earning THEN (CASE l.side WHEN 'CREDIT' THEN l.amount_functional ELSE -l.amount_functional END) END), 0) AS Revenue
              FROM fin.journal_line l
              JOIN fin.journal_entry j ON j.journal_id = l.journal_id
              JOIN cur ON cur.subject_kind = 'TERM' AND cur.subject_id = l.policy_term_id AND cur.entry_kind = 'ASSIGNMENT'
              JOIN fin.ifrs17_group g ON g.group_id = cur.group_id
             WHERE l.legal_entity_id = @le AND l.account_code = @account AND l.book = @book AND j.accounting_date < @to
               AND (@filter::text IS NULL OR g.portfolio = @filter OR g.group_code = @filter OR g.group_id::text = lower(@filter))
             GROUP BY g.group_id, g.group_code, g.portfolio, g.cohort
             ORDER BY g.group_code
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        Money M(decimal amount) => Money.Of(amount, functionalCurrency);
        var tables = rows.Select(r => new Ifrs17MovementTable
        {
            GroupId = r.GroupId, GroupCode = r.GroupCode, Portfolio = r.Portfolio, Cohort = r.Cohort, Period = period,
            LrcExcludingLossComponent =
            [
                Line(Ifrs17MovementLine.CodeValue.Opening, "Opening LRC", M(r.Opening)),
                Line(Ifrs17MovementLine.CodeValue.PremiumsWritten, "Premiums written", M(r.Written)),
                Line(Ifrs17MovementLine.CodeValue.PremiumAdjustments, "Premium refunds and adjustments", M(r.Adjustments)),
                Line(Ifrs17MovementLine.CodeValue.InsuranceRevenue, "Insurance revenue (earned premium)", M(r.Revenue)),
                Line(Ifrs17MovementLine.CodeValue.Closing, "Closing LRC", M(r.Opening + r.Written + r.Adjustments + r.Revenue)),
            ],
            LossComponent = [],
            Lic = [],
        }).ToList();
        return new Ifrs17MovementsResponse
        {
            Period = period, Book = Ifrs17.Book, LrcPremiumBasis = Ifrs17.LrcPremiumBasis, LegalStatus = Ifrs17MovementsResponse.LegalStatusValue.Unverified, Tables = tables,
        };
    }

    private static Ifrs17MovementLine Line(Ifrs17MovementLine.CodeValue code, string label, Money amount) => new() { Code = code, Label = label, Amount = amount };

    private async Task<Ifrs17AssignmentRow?> CurrentAsync(Guid legalEntity, string kind, Guid subjectId, Instant? validAt, CancellationToken cancellationToken)
    {
        var versions = await db.Ifrs17Assignments.AsNoTracking().Where(a => a.LegalEntityId == legalEntity && a.SubjectKind == kind && a.SubjectId == subjectId)
            .OrderBy(a => a.Version).ToListAsync(cancellationToken).ConfigureAwait(false);
        var known = validAt is { } at ? versions.Where(v => v.RecordedAt <= at).ToList() : versions;
        return known.Count > 0 && known[^1].EntryKind == Ifrs17.AssignmentEntry ? known[^1] : null;
    }

    private async Task<Dictionary<Guid, int>> TermCountsAsync(Guid legalEntity, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<CountRecord>(new CommandDefinition(
            CurrentCte + " SELECT group_id AS GroupId, count(*)::int AS Count FROM cur WHERE entry_kind = 'ASSIGNMENT' GROUP BY group_id",
            new { le = legalEntity }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToDictionary(r => r.GroupId, r => r.Count);
    }

    /// <summary>Held-to-issued links derived from the ledger: an RI recovery line that carries both the RI contract and the policy term links their groups.</summary>
    private async Task<List<(Guid Held, Ifrs17GroupLink Link)>> LinksAsync(Guid legalEntity, IReadOnlyCollection<Guid> groupIds, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var pairs = (await connection.QueryAsync<LinkRecord>(new CommandDefinition(
            CurrentCte + """

            SELECT DISTINCT h.group_id AS HeldId, i.group_id AS IssuedId, ig.group_code AS IssuedCode, hg.group_code AS HeldCode
              FROM fin.journal_line l
              JOIN cur h ON h.subject_kind = 'RI_CONTRACT' AND h.subject_id = l.ri_contract_id AND h.entry_kind = 'ASSIGNMENT'
              JOIN cur i ON i.subject_kind = 'TERM' AND i.subject_id = l.policy_term_id AND i.entry_kind = 'ASSIGNMENT'
              JOIN fin.ifrs17_group ig ON ig.group_id = i.group_id
              JOIN fin.ifrs17_group hg ON hg.group_id = h.group_id
             WHERE l.legal_entity_id = @le AND l.ri_contract_id IS NOT NULL AND l.policy_term_id IS NOT NULL
            """, new { le = legalEntity }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
        var links = new List<(Guid, Ifrs17GroupLink)>();
        foreach (var p in pairs)
        {
            if (groupIds.Contains(p.HeldId))
            {
                links.Add((p.HeldId, new Ifrs17GroupLink { Kind = Ifrs17GroupLink.KindValue.Issued, GroupId = p.IssuedId, GroupCode = p.IssuedCode }));
            }

            if (groupIds.Contains(p.IssuedId))
            {
                links.Add((p.IssuedId, new Ifrs17GroupLink { Kind = Ifrs17GroupLink.KindValue.ReinsuranceHeld, GroupId = p.HeldId, GroupCode = p.HeldCode }));
            }
        }

        return links;
    }

    private async Task<IReadOnlyList<Ifrs17GroupListItem>> ItemsAsync(Guid legalEntity, IReadOnlyList<Ifrs17GroupRow> groups, CancellationToken cancellationToken)
    {
        var counts = await TermCountsAsync(legalEntity, cancellationToken).ConfigureAwait(false);
        var links = await LinksAsync(legalEntity, [.. groups.Select(g => g.GroupId)], cancellationToken).ConfigureAwait(false);
        return [.. groups.Select(g => new Ifrs17GroupListItem
        {
            Group = Ifrs17Views.Group(g, counts.GetValueOrDefault(g.GroupId)),
            Status = g.State,
            Links = [.. links.Where(l => l.Held == g.GroupId).Select(l => l.Link).DistinctBy(l => l.GroupId)],
        })];
    }

    private sealed class CountRecord
    {
        public Guid GroupId { get; set; }

        public int Count { get; set; }
    }

    private sealed class LinkRecord
    {
        public Guid HeldId { get; set; }

        public Guid IssuedId { get; set; }

        public string IssuedCode { get; set; } = string.Empty;

        public string HeldCode { get; set; } = string.Empty;
    }

    private sealed class MovementRecord
    {
        public Guid GroupId { get; set; }

        public string GroupCode { get; set; } = string.Empty;

        public string Portfolio { get; set; } = string.Empty;

        public string Cohort { get; set; } = string.Empty;

        public decimal Opening { get; set; }

        public decimal Written { get; set; }

        public decimal Adjustments { get; set; }

        public decimal Revenue { get; set; }
    }
}
