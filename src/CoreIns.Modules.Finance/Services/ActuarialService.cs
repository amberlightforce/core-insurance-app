using System.Globalization;
using System.Text;
using System.Text.Json;
using CoreIns.Modules.Finance.Commands;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Domain;
using CoreIns.Modules.Finance.Persistence;
using CoreIns.Modules.Finance.Posting;
using CoreIns.Platform.Context;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Dapper;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.Services;

/// <summary>The states of an actuarial result set (BO-FIN-14b).</summary>
internal static class ActuarialStatus
{
    public const string Invalid = "INVALID";
    public const string Validated = "VALIDATED";
    public const string Posted = "POSTED";
    public const string Rejected = "REJECTED";
}

/// <summary>A finding as stored (JSON in <c>fin.actuarial_result_set.findings</c>).</summary>
internal sealed record StoredFinding(string Code, string Severity, string Message, int? LineNo);

/// <summary>A result set after validation: the parsed figures and the findings.</summary>
internal sealed record CheckedResultSet(
    string Book, string Period, DateOnly Date, IReadOnlyList<ParsedActuarialLine> Lines, decimal Ibnr, decimal Lic, decimal DeclaredLrc, decimal DeclaredLic, IReadOnlyList<StoredFinding> Findings)
{
    public bool HasErrors => Findings.Any(f => f.Severity == "ERROR");
}

internal sealed record ParsedActuarialLine(int No, string Measure, string? GroupCode, decimal Amount);

/// <summary>
/// Actuarial inputs and results (BO-FIN-14b, REQ-FIN-009, -273..-279). The extract is the ledger's policy and claim view up to a valuation date with control totals; a result set
/// is checked against the ledger (declared totals, the LRC and LIC balances the actuary valued against, groups, period, run) before it can be approved.
/// </summary>
internal sealed class ActuarialService(
    FinanceDbContext db, DbSession session, ReferenceData reference, FinancePeriods periods, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
{
    private static readonly DomainError NoEntity = DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity is not served by this stamp.");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static bool TryAmount(string? text, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(text) || !decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        // At most two decimals and a sane size; nothing is rounded here.
        return Math.Abs(value) < 1_000_000_000_000m && (value * 100m) % 1m == 0m;
    }

    public static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    public static T Parse<T>(string value)
        where T : struct, System.Enum => System.Enum.Parse<T>(value.Replace("_", string.Empty, StringComparison.Ordinal), ignoreCase: true);

    // ---------------------------------------------------------------------------------------------------------------- validation

    /// <summary>Checks a result set against the ledger. Fails only when it is incomplete (no lines) or the legal entity is not served; everything else is a finding.</summary>
    public async Task<Result<CheckedResultSet>> CheckAsync(ActuarialResultSetInput input, Guid? excludeResultSetId, CancellationToken cancellationToken)
    {
        if (input is null || input.Lines is null || input.Lines.Count == 0 || input.ControlTotals is null)
        {
            return DomainError.Of(ModuleCode.FIN, "RESULTSET-INCOMPLETE", "A result set needs its control totals and at least one line.");
        }

        if (ManualJournalScope.Of(context, legalEntities) is not var (entity, code))
        {
            return NoEntity;
        }

        var profile = await reference.BookProfileAsync(code.Value, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity has no book profile.");
        }

        var findings = new List<StoredFinding>();
        void Error(string c, string m, int? line = null) => findings.Add(new StoredFinding(c, "ERROR", m, line));

        var book = string.IsNullOrWhiteSpace(input.Book) ? profile.StatutoryBook : input.Book.Trim();
        var bookOk = profile.ActiveBooks.Contains(book, StringComparer.Ordinal);
        if (!bookOk)
        {
            Error("BOOK_INVALID", $"The book '{book}' is not an active book of the legal entity.");
        }

        var date = input.ValuationDate.Value;
        var period = FinancePeriods.CodeOf(input.ValuationDate);
        var lines = new List<ParsedActuarialLine>();
        var no = 0;
        foreach (var line in input.Lines)
        {
            no++;
            var measure = line.Measure == ActuarialResultLine.MeasureValue.Ibnr ? "IBNR" : "LIC_ADJUSTMENT";
            if (!TryAmount(line.Amount, out var amount))
            {
                Error("AMOUNT_INVALID", $"Line {no}: the amount must be a number with at most 2 decimals.", no);
                continue;
            }

            lines.Add(new ParsedActuarialLine(no, measure, string.IsNullOrWhiteSpace(line.GroupCode) ? null : line.GroupCode.Trim().ToUpperInvariant(), amount));
        }

        var groups = lines.Where(l => l.GroupCode is not null).Select(l => l.GroupCode!).Distinct(StringComparer.Ordinal).ToList();
        if (groups.Count > 0)
        {
            var known = await db.Ifrs17Groups.AsNoTracking().Where(g => g.LegalEntityId == entity.Value && groups.Contains(g.GroupCode)).Select(g => g.GroupCode).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var line in lines.Where(l => l.GroupCode is not null && !known.Contains(l.GroupCode)))
            {
                Error("GROUP_UNKNOWN", $"Line {line.No}: the IFRS 17 group {line.GroupCode} does not exist.", line.No);
            }
        }

        var ibnr = lines.Where(l => l.Measure == "IBNR").Sum(l => l.Amount);
        var lic = lines.Where(l => l.Measure == "LIC_ADJUSTMENT").Sum(l => l.Amount);
        if (!TryAmount(input.IbnrTotal, out var declaredIbnr) || declaredIbnr != ibnr)
        {
            Error("TOTAL_MISMATCH_IBNR", $"The declared IBNR total {input.IbnrTotal} does not equal the sum of the IBNR lines {Money(ibnr)}.");
        }

        if (!TryAmount(input.LicAdjustmentTotal, out var declaredLic) || declaredLic != lic)
        {
            Error("TOTAL_MISMATCH_LIC", $"The declared LIC adjustment total {input.LicAdjustmentTotal} does not equal the sum of the LIC adjustment lines {Money(lic)}.");
        }

        if (lines.Count == input.Lines.Count && ibnr == 0m && lic == 0m)
        {
            Error("NOTHING_TO_POST", "Every adjustment is zero; there is nothing to post.");
        }

        var declaredLrc = 0m;
        var declaredLicBalance = 0m;
        if (!TryAmount(input.ControlTotals.LrcBalance, out declaredLrc) || !TryAmount(input.ControlTotals.LicBalance, out declaredLicBalance))
        {
            Error("CONTROL_TOTALS_INVALID", "The control totals must be numbers with at most 2 decimals.");
        }
        else if (bookOk)
        {
            var ledger = await BalancesAsync(entity.Value, book, date, cancellationToken).ConfigureAwait(false);
            if (ledger.Lrc != declaredLrc)
            {
                Error("LRC_MISMATCH", $"The LRC balance the result was valued against ({Money(declaredLrc)}) differs from the ledger at {date:yyyy-MM-dd} ({Money(ledger.Lrc)}).");
            }

            if (ledger.Lic != declaredLicBalance)
            {
                Error("LIC_MISMATCH", $"The LIC case reserve balance the result was valued against ({Money(declaredLicBalance)}) differs from the ledger at {date:yyyy-MM-dd} ({Money(ledger.Lic)}).");
            }
        }

        if (await periods.StateAsync(entity.Value, period, cancellationToken).ConfigureAwait(false) != FinancePeriods.Open)
        {
            Error("PERIOD_NOT_OPEN", $"The accounting period {period} is not open; the adjustments cannot be posted.");
        }

        if (await db.ActuarialResultSets.AsNoTracking().AnyAsync(r => r.LegalEntityId == entity.Value && r.RunId == input.RunId && r.Status == ActuarialStatus.Posted && r.ResultSetId != excludeResultSetId, cancellationToken).ConfigureAwait(false))
        {
            Error("RUN_ALREADY_POSTED", "A result set of this run has already been posted.");
        }

        if (input.ExtractId is { } extractId)
        {
            var extract = await db.ActuarialExtracts.AsNoTracking().Where(e => e.LegalEntityId == entity.Value && e.ExtractId == extractId).Select(e => (DateOnly?)e.ValuationDate).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (extract is null)
            {
                Error("EXTRACT_UNKNOWN", "The extract the run was valued on does not exist.");
            }
            else if (extract != date)
            {
                Error("EXTRACT_DATE_MISMATCH", $"The extract was taken at {extract:yyyy-MM-dd}, not at the valuation date.");
            }
        }

        return new CheckedResultSet(book, period, date, lines, ibnr, lic, declaredLrc, declaredLicBalance, findings);
    }

    public async Task<(decimal Lrc, decimal Lic)> BalancesAsync(Guid legalEntity, string book, DateOnly at, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new { le = legalEntity, book });
        args.Add("at", at, System.Data.DbType.Date);
        var rows = (await connection.QueryAsync<(string Account, decimal Net)>(new CommandDefinition(
            """
            SELECT l.account_code AS Account, COALESCE(SUM(CASE WHEN l.side = 'CREDIT' THEN l.amount_functional ELSE -l.amount_functional END), 0) AS Net
              FROM fin.journal_line l JOIN fin.journal_entry j ON j.journal_id = l.journal_id
             WHERE j.legal_entity_id = @le AND l.book = @book AND j.accounting_date <= @at AND l.account_code IN ('GL-2110', 'GL-2210')
             GROUP BY l.account_code
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
        return (Reconciliation.Money(rows.Where(r => r.Account == "GL-2110").Sum(r => r.Net)), Reconciliation.Money(rows.Where(r => r.Account == "GL-2210").Sum(r => r.Net)));
    }

    // ---------------------------------------------------------------------------------------------------------------- views

    public static string FindingsJson(IReadOnlyList<StoredFinding> findings) => JsonSerializer.Serialize(findings, Json);

    public static IReadOnlyList<ActuarialFinding> FindingViews(string json) =>
        [.. (JsonSerializer.Deserialize<List<StoredFinding>>(json, Json) ?? []).Select(f => new ActuarialFinding
        {
            Code = f.Code, Severity = Parse<ActuarialFinding.SeverityValue>(f.Severity), Message = f.Message, LineNo = f.LineNo,
        })];

    public static IReadOnlyList<StoredFinding> StoredFindings(string json) => JsonSerializer.Deserialize<List<StoredFinding>>(json, Json) ?? [];

    public static ActuarialResultSetView ToView(ActuarialResultSetRow row, IEnumerable<ActuarialResultLineRow> lines) => new()
    {
        ResultSetId = row.ResultSetId,
        RunId = row.RunId,
        ValuationDate = new BusinessDate(row.ValuationDate),
        Period = row.PeriodCode,
        Book = row.Book,
        ExtractId = row.ExtractId,
        Status = Parse<ActuarialResultSetView.StatusValue>(row.Status),
        IbnrTotal = Money(row.IbnrTotal),
        LicAdjustmentTotal = Money(row.LicAdjustmentTotal),
        ControlTotals = new ActuarialControlTotals { LrcBalance = Money(row.LrcBalance), LicBalance = Money(row.LicBalance) },
        Lines = [.. lines.OrderBy(l => l.LineNo).Select(l => new ActuarialResultLine
        {
            Measure = l.Measure == "IBNR" ? ActuarialResultLine.MeasureValue.Ibnr : ActuarialResultLine.MeasureValue.LicAdjustment, GroupCode = l.GroupCode, Amount = Money(l.Amount),
        })],
        SubmittedBy = row.SubmittedBy,
        SubmittedAt = row.SubmittedAt,
        DecidedBy = row.DecidedBy,
        DecidedAt = row.DecidedAt,
        DecisionReason = row.DecisionReason,
        PostedJournalIds = row.PostedJournalIds,
    };

    public async Task<Result<ActuarialResultsGetResponse>> GetAsync(string id, CancellationToken cancellationToken)
    {
        if (ManualJournalScope.Of(context, legalEntities) is not var (entity, _) || !Guid.TryParse(id, out var guid))
        {
            return DomainError.Of(ModuleCode.FIN, "NOT-FOUND", "There is no such actuarial result set.");
        }

        var row = await db.ActuarialResultSets.AsNoTracking().SingleOrDefaultAsync(r => r.ResultSetId == guid && r.LegalEntityId == entity.Value, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return DomainError.Of(ModuleCode.FIN, "NOT-FOUND", "There is no such actuarial result set.");
        }

        var lines = await db.ActuarialResultLines.AsNoTracking().Where(l => l.ResultSetId == guid).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ActuarialResultsGetResponse { ResultSet = ToView(row, lines), ValidationFindings = FindingViews(row.Findings), Status = Parse<ActuarialResultsGetResponse.StatusValue>(row.Status) };
    }

    public async Task<Result<ActuarialResultsValidateResponse>> ValidateAsync(ActuarialResultsValidateRequest request, CancellationToken cancellationToken)
    {
        var checkedSet = await CheckAsync(request.ResultSet, null, cancellationToken).ConfigureAwait(false);
        if (checkedSet.IsFailure)
        {
            return checkedSet.Error;
        }

        return new ActuarialResultsValidateResponse
        {
            ValidationFindings = FindingViews(FindingsJson(checkedSet.Value.Findings)),
            Status = checkedSet.Value.HasErrors ? ActuarialResultsValidateResponse.StatusValue.Invalid : ActuarialResultsValidateResponse.StatusValue.Validated,
        };
    }

    // ---------------------------------------------------------------------------------------------------------------- extract

    /// <summary>
    /// <c>fin.ActuarialInputs.extract</c>: the policy file (net ledger amount per policy, term, IFRS 17 group and account) and the claim file (per claim and account) of the journals
    /// dated up to the valuation date, in the functional currency, with row counts, nets and the LRC and LIC balances as control totals. The same ledger state returns the stored extract.
    /// </summary>
    public async Task<Result<ActuarialInputsExtractResponse>> ExtractAsync(ActuarialInputsExtractRequest request, CancellationToken cancellationToken)
    {
        if (request?.ValuationDate is not { } valuation)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "valuationDate is required.");
        }

        if (ManualJournalScope.Of(context, legalEntities) is not var (entity, code))
        {
            return NoEntity;
        }

        var profile = await reference.BookProfileAsync(code.Value, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity has no book profile.");
        }

        var date = valuation.Value;
        var book = profile.StatutoryBook;
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new { le = entity.Value, book, term = Ifrs17.SubjectTerm });
        args.Add("at", date, System.Data.DbType.Date);
        var policyRows = (await connection.QueryAsync<PolicyRecord>(new CommandDefinition(
            """
            WITH cur AS (
              SELECT DISTINCT ON (subject_id) subject_id, group_id, entry_kind
                FROM fin.ifrs17_assignment WHERE legal_entity_id = @le AND subject_kind = @term ORDER BY subject_id, version DESC)
            SELECT COALESCE(l.policy_number, '') AS PolicyNumber, l.policy_id AS PolicyId, l.policy_term_id AS TermId, COALESCE(g.group_code, '') AS GroupCode, l.account_code AS Account,
                   COALESCE(SUM(CASE WHEN l.side = 'CREDIT' THEN l.amount_functional ELSE -l.amount_functional END), 0) AS Net
              FROM fin.journal_line l
              JOIN fin.journal_entry j ON j.journal_id = l.journal_id
              LEFT JOIN cur ON cur.subject_id = l.policy_term_id AND cur.entry_kind = 'ASSIGNMENT'
              LEFT JOIN fin.ifrs17_group g ON g.group_id = cur.group_id
             WHERE j.legal_entity_id = @le AND l.book = @book AND j.accounting_date <= @at AND l.policy_id IS NOT NULL
             GROUP BY l.policy_number, l.policy_id, l.policy_term_id, g.group_code, l.account_code
             ORDER BY l.policy_number, l.policy_id, l.policy_term_id, l.account_code
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
        var claimRows = (await connection.QueryAsync<ClaimRecord>(new CommandDefinition(
            """
            SELECT l.claim_id AS ClaimId, l.account_code AS Account, COALESCE(SUM(CASE WHEN l.side = 'CREDIT' THEN l.amount_functional ELSE -l.amount_functional END), 0) AS Net
              FROM fin.journal_line l JOIN fin.journal_entry j ON j.journal_id = l.journal_id
             WHERE j.legal_entity_id = @le AND l.book = @book AND j.accounting_date <= @at AND l.claim_id IS NOT NULL
             GROUP BY l.claim_id, l.account_code ORDER BY l.claim_id, l.account_code
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var policy = new StringBuilder("policyNumber,policyId,termId,ifrs17Group,account,net\n");
        var policyNet = 0m;
        foreach (var r in policyRows)
        {
            var net = Reconciliation.Money(r.Net);
            policyNet += net;
            policy.Append(Csv(r.PolicyNumber)).Append(',').Append(r.PolicyId).Append(',').Append(r.TermId?.ToString("D") ?? string.Empty).Append(',')
                .Append(Csv(r.GroupCode)).Append(',').Append(r.Account).Append(',').Append(Money(net)).Append('\n');
        }

        var claim = new StringBuilder("claimId,account,net\n");
        var claimNet = 0m;
        foreach (var r in claimRows)
        {
            var net = Reconciliation.Money(r.Net);
            claimNet += net;
            claim.Append(r.ClaimId).Append(',').Append(r.Account).Append(',').Append(Money(net)).Append('\n');
        }

        var (lrc, lic) = await BalancesAsync(entity.Value, book, date, cancellationToken).ConfigureAwait(false);
        var policyContent = policy.ToString();
        var claimContent = claim.ToString();
        var hash = Sha256Hash.ComputeUtf8($"{policyContent}\u001e{claimContent}\u001e{Money(lrc)}\u001e{Money(lic)}").Value;
        var existing = await db.ActuarialExtracts.AsNoTracking().Where(e => e.LegalEntityId == entity.Value && e.ValuationDate == date && e.ContentHash == hash).OrderBy(e => e.SequenceNo).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var row = existing;
        if (row is null)
        {
            var next = (await db.ActuarialExtracts.AsNoTracking().Where(e => e.LegalEntityId == entity.Value && e.ValuationDate == date).Select(e => (int?)e.SequenceNo).MaxAsync(cancellationToken).ConfigureAwait(false) ?? 0) + 1;
            var stamp = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            row = new ActuarialExtractRow
            {
                ExtractId = Guid.CreateVersion7(), LegalEntityId = entity.Value, ValuationDate = date, SequenceNo = next, Currency = profile.FunctionalCurrency.Code,
                LrcBalance = lrc, LicBalance = lic, PolicyRowCount = policyRows.Count, ClaimRowCount = claimRows.Count, PolicyNet = policyNet, ClaimNet = claimNet,
                PolicyFileName = $"policy-extract-{stamp}-{next}.csv", PolicySha256 = Sha256Hash.ComputeUtf8(policyContent).Value, PolicyContent = policyContent,
                ClaimFileName = $"claim-extract-{stamp}-{next}.csv", ClaimSha256 = Sha256Hash.ComputeUtf8(claimContent).Value, ClaimContent = claimContent,
                ContentHash = hash, CreatedBy = context.Actor.Id, CreatedAt = clock.Now,
            };
            db.ActuarialExtracts.Add(row);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new ActuarialInputsExtractResponse
        {
            ExtractId = row.ExtractId,
            ValuationDate = new BusinessDate(row.ValuationDate),
            Currency = row.Currency.Trim(),
            ExtractControlTotals = new ActuarialControlTotals
            {
                LrcBalance = Money(row.LrcBalance), LicBalance = Money(row.LicBalance), PolicyRowCount = row.PolicyRowCount, ClaimRowCount = row.ClaimRowCount,
                PolicyNetAmount = Money(row.PolicyNet), ClaimNetAmount = Money(row.ClaimNet),
            },
            PolicyFile = new ActuarialExtractFile { FileName = row.PolicyFileName, ContentType = "text/csv; charset=utf-8", Sha256 = row.PolicySha256.Trim(), RowCount = row.PolicyRowCount, Content = row.PolicyContent },
            ClaimFile = new ActuarialExtractFile { FileName = row.ClaimFileName, ContentType = "text/csv; charset=utf-8", Sha256 = row.ClaimSha256.Trim(), RowCount = row.ClaimRowCount, Content = row.ClaimContent },
        };
    }

    private static string Csv(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;

    private sealed class PolicyRecord
    {
        public string PolicyNumber { get; set; } = string.Empty;

        public Guid PolicyId { get; set; }

        public Guid? TermId { get; set; }

        public string GroupCode { get; set; } = string.Empty;

        public string Account { get; set; } = string.Empty;

        public decimal Net { get; set; }
    }

    private sealed class ClaimRecord
    {
        public Guid ClaimId { get; set; }

        public string Account { get; set; } = string.Empty;

        public decimal Net { get; set; }
    }
}
