using System.Globalization;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Persistence;
using CoreIns.Modules.Billing.Queries;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Paging;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Billing.Services;

/// <summary>A calculated line before it is stored.</summary>
internal sealed record PlannedLine(
    string ProducerCode, string Period, string Currency, string Kind, Guid PolicyId, string? InvoiceNumber, Guid SourceId,
    decimal Base, decimal SharePct, decimal RatePct, decimal Commission, Guid? VersionId, IReadOnlyList<string> Explanation);

internal sealed record CommissionPlan(List<PlannedLine> Lines, List<string> Skipped);

/// <summary>
/// Commission calculation and statements (BO-BIL-16, REQ-BIL-249..268). The commission is earned on premium collected by the intermediary (the items of
/// the account-current statement of the month, BO-BIL-15b); the rate and the producer shares come from the policy commission agreement through the PTY
/// contract (BO-PTY-11). A cancellation credit note claws the commission back pro rata. Lines are stored once (unique per source and producer), so a repeat
/// run adds nothing; the statement total feeds the account-current commission figure.
/// TODO(hardening): post the commission accrual to FIN (accounting rows), basis NET_PREMIUM (the gross collected amount is used for both bases),
/// NEW_BUSINESS vs RENEWAL (every item is new business), dispute acceptance with an adjustment line and a review task.
/// </summary>
internal sealed class CommissionService(BillingDbContext db, AccountCurrentReader reader, LedgerWriter ledger, RequestContext context, IClock clock, IServiceProvider services)
{
    public static bool ValidInput(string? producerCode, string? period, string? currency) =>
        !string.IsNullOrWhiteSpace(producerCode) && producerCode.Length <= 128 && StatementRef.IsPeriod(period)
        && currency is { Length: 3 } && currency.All(char.IsAsciiLetterUpper);

    internal static DomainError InputError() => DomainError.Of(ModuleCode.BIL, "COMMISSION-INPUT", "The producer code, month (yyyy-MM) or currency is not valid.");

    /// <summary>
    /// Works out the commission lines of the month. <paramref name="onlyNew"/> leaves out the items already calculated; <paramref name="draftRatePct"/> replaces the
    /// agreed rate of the producer (simulation).
    /// </summary>
    public async Task<Result<CommissionPlan>> PlanAsync(string producerCode, string period, string currency, bool onlyNew, decimal? draftRatePct, CancellationToken cancellationToken)
    {
        if (services.GetService<IPartyCommissionAgreementService>() is not { } agreements)
        {
            return DomainError.Of(ModuleCode.BIL, "COMMISSION-UNAVAILABLE", "The commission agreement service is not available.");
        }

        var legalEntity = ledger.LegalEntityId;
        var plan = new CommissionPlan([], []);
        var loaded = await reader.LoadAsync(new StatementRef(null, producerCode, period, currency), cancellationToken).ConfigureAwait(false);
        var items = loaded?.Items.Where(i => i.Status == CollectionLineStates.Applied && i.InvoiceNumber != null && i.Collected > 0m).ToList() ?? [];
        var itemIds = items.Select(i => i.ItemId).ToList();
        var done = items.Count == 0 || !onlyNew
            ? []
            : (await db.CommissionLines.AsNoTracking().Where(l => l.LegalEntityId == legalEntity && l.Kind == CommissionLineKinds.Commission && itemIds.Contains(l.SourceId))
                .Select(l => l.SourceId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var numbers = items.Select(i => i.InvoiceNumber!).Distinct().ToList();
        var invoices = numbers.Count == 0
            ? []
            : await db.Invoices.AsNoTracking().Where(i => i.LegalEntityId == legalEntity && i.Kind == "INVOICE" && numbers.Contains(i.InvoiceNumber))
                .ToDictionaryAsync(i => i.InvoiceNumber, cancellationToken).ConfigureAwait(false);
        var resolved = new Dictionary<(Guid, BusinessDate), CommissionAgreementResolveResponse>();
        foreach (var item in items.Where(i => !done.Contains(i.ItemId)))
        {
            if (!invoices.TryGetValue(item.InvoiceNumber!, out var invoice))
            {
                plan.Skipped.Add($"{item.InvoiceNumber}: NO_INVOICE");
                continue;
            }

            if (!resolved.TryGetValue((invoice.PolicyId.Value, invoice.IssueDate), out var answer))
            {
                try
                {
                    answer = await agreements.ResolveAsync(
                        new CommissionAgreementResolveRequest
                        {
                            PolicyId = invoice.PolicyId,
                            Date = invoice.IssueDate,
                            BusinessType = CommissionAgreementResolveRequest.BusinessTypeValue.NewBusiness,
                            Basis = CommissionAgreementResolveRequest.BasisValue.GrossPremium,
                        },
                        cancellationToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // A policy whose agreement cannot be resolved carries no commission this run; it is listed as skipped.
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    plan.Skipped.Add($"{item.InvoiceNumber}: AGREEMENT_ERROR {ex.GetType().Name}");
                    continue;
                }

                resolved[(invoice.PolicyId.Value, invoice.IssueDate)] = answer;
            }

            var usable = answer.Producers.Where(p => p.Resolved && p.RateLine is not null).ToList();
            if (answer.Outcome != CommissionAgreementResolveResponse.OutcomeValue.Resolved || usable.Count == 0)
            {
                plan.Skipped.Add($"{item.InvoiceNumber}: {(answer.Reason?.ToString() ?? "NoCommission")}");
                continue;
            }

            var shares = new List<CommissionShare>();
            foreach (var p in usable)
            {
                // A producer without a producer code is the reporting intermediary only when it is the sole producer.
                var code = p.ProducerCode ?? (usable.Count == 1 ? producerCode : null);
                if (code is null)
                {
                    plan.Skipped.Add($"{item.InvoiceNumber}: NO_PRODUCER_CODE");
                    continue;
                }

                var rate = draftRatePct is { } draft && code == producerCode ? draft : p.RateLine!.RatePct;
                shares.Add(new CommissionShare(code, p.SharePct, rate, p.VersionId, p.Explanation));
            }

            var amounts = CommissionCalculator.Earn(item.Collected, shares);
            for (var i = 0; i < shares.Count; i++)
            {
                var s = shares[i];
                plan.Lines.Add(new PlannedLine(
                    s.ProducerCode, period, currency, CommissionLineKinds.Commission, invoice.PolicyId.Value, item.InvoiceNumber, item.ItemId,
                    item.Collected, s.SharePct, s.RatePct, amounts[i], s.VersionId, s.Explanation));
            }
        }

        if (draftRatePct is null)
        {
            await AddClawbacksAsync(plan, producerCode, period, currency, cancellationToken).ConfigureAwait(false);
        }

        return plan;
    }

    /// <summary>Credit notes issued in the month claw back the commission the producer holds on the policy, pro rata to the premium credited.</summary>
    private async Task AddClawbacksAsync(CommissionPlan plan, string producerCode, string period, string currency, CancellationToken cancellationToken)
    {
        var legalEntity = ledger.LegalEntityId;
        var first = new BusinessDate(int.Parse(period[..4], CultureInfo.InvariantCulture), int.Parse(period[5..], CultureInfo.InvariantCulture), 1);
        var last = first.AddMonths(1).AddDays(-1);
        var credits = await db.Invoices.AsNoTracking()
            .Where(i => i.LegalEntityId == legalEntity && i.Kind == "CREDIT_NOTE" && i.Currency == currency && i.IssueDate >= first && i.IssueDate <= last)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var credit in credits)
        {
            var policy = credit.PolicyId.Value;
            var creditId = credit.InvoiceId.Value;
            if (await db.CommissionLines.AsNoTracking().AnyAsync(l => l.LegalEntityId == legalEntity && l.Kind == CommissionLineKinds.Clawback && l.SourceId == creditId && l.ProducerCode == producerCode, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            var held = await db.CommissionLines.AsNoTracking()
                .Where(l => l.LegalEntityId == legalEntity && l.PolicyId == policy && l.ProducerCode == producerCode && l.Currency == currency)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var original = held.Where(l => l.Kind == CommissionLineKinds.Commission).Sum(l => l.Commission);
            if (original <= 0m)
            {
                continue;
            }

            var invoiced = await db.Invoices.AsNoTracking()
                .Where(i => i.LegalEntityId == legalEntity && i.Kind == "INVOICE" && i.PolicyId == credit.PolicyId && i.TermId == credit.TermId)
                .SumAsync(i => i.Total, cancellationToken).ConfigureAwait(false);
            var credited = Math.Abs(credit.Total);
            var amount = CommissionCalculator.Clawback([original], [held.Sum(l => l.Commission)], credited, invoiced)[0];
            if (amount == 0m)
            {
                continue;
            }

            var firstLine = held.First(l => l.Kind == CommissionLineKinds.Commission);
            plan.Lines.Add(new PlannedLine(
                producerCode, period, currency, CommissionLineKinds.Clawback, policy, credit.InvoiceNumber, creditId,
                credited, firstLine.SharePct, firstLine.RatePct, amount, firstLine.AgreementVersionId,
                [$"Credit note {credit.InvoiceNumber} of {credited.ToString(CultureInfo.InvariantCulture)} against {invoiced.ToString(CultureInfo.InvariantCulture)} invoiced: commission taken back pro rata."]));
        }
    }

    /// <summary>Stores the new lines and refreshes the statements they belong to.</summary>
    public async Task<(List<CommissionStatementRow> Statements, List<CommissionLineRow> Added)> StoreAsync(CommissionPlan plan, CancellationToken cancellationToken)
    {
        var legalEntity = ledger.LegalEntityId;
        var now = clock.Now;
        var actor = context.Actor.ToString();
        var statements = new Dictionary<string, CommissionStatementRow>();
        var added = new List<CommissionLineRow>();
        foreach (var line in plan.Lines)
        {
            var key = line.ProducerCode + "|" + line.Period + "|" + line.Currency;
            if (!statements.TryGetValue(key, out var statement))
            {
                statement = await db.CommissionStatements.FirstOrDefaultAsync(
                    s => s.LegalEntityId == legalEntity && s.ProducerCode == line.ProducerCode && s.Period == line.Period && s.Currency == line.Currency, cancellationToken).ConfigureAwait(false);
                if (statement is null)
                {
                    statement = new CommissionStatementRow
                    {
                        StatementId = Guid.CreateVersion7(), LegalEntityId = legalEntity, ProducerCode = line.ProducerCode, Period = line.Period, Currency = line.Currency, CalculatedAt = now,
                    };
                    db.CommissionStatements.Add(statement);
                }

                statements[key] = statement;
            }

            var row = new CommissionLineRow
            {
                LineId = Guid.CreateVersion7(), LegalEntityId = legalEntity, StatementId = statement.StatementId, ProducerCode = line.ProducerCode, Period = line.Period,
                Currency = line.Currency, Kind = line.Kind, PolicyId = line.PolicyId, InvoiceNumber = line.InvoiceNumber, SourceId = line.SourceId, Base = line.Base,
                SharePct = line.SharePct, RatePct = line.RatePct, Commission = line.Commission, AgreementVersionId = line.VersionId,
                Explanation = string.Join('\n', line.Explanation), CalculatedAt = now, CalculatedBy = actor,
            };
            db.CommissionLines.Add(row);
            added.Add(row);
            if (line.Kind == CommissionLineKinds.Commission)
            {
                statement.Earned += line.Commission;
            }
            else
            {
                statement.ClawedBack += -line.Commission;
            }

            statement.Commission = statement.Earned - statement.ClawedBack;

            // A new line was not part of what the second person approved: the statement needs a new approval (BO-BIL-17).
            statement.State = CommissionStatementStates.Calculated;
            statement.ApprovedBy = null;
            statement.ApprovedAt = null;
            statement.LineCount++;
            statement.CalculatedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ([.. statements.Values], added);
    }

    public async Task<Result<(List<CommissionLine> Page, string? Next)>> LinesAsync(string? producerCode, string? period, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if ((period is not null && !StatementRef.IsPeriod(period)) || !KeysetPaging.TryTake(limit, KeysetPaging.DefaultPageSize, out var take) || !KeysetPaging.TryDecode(cursor, 1, out var parts))
        {
            return InputError();
        }

        var legalEntity = ledger.LegalEntityId;
        var query = db.CommissionLines.AsNoTracking().Where(l => l.LegalEntityId == legalEntity);
        if (producerCode is not null)
        {
            query = query.Where(l => l.ProducerCode == producerCode);
        }

        if (period is not null)
        {
            query = query.Where(l => l.Period == period);
        }

        if (parts is not null)
        {
            if (!Guid.TryParse(parts[0], out var after))
            {
                return InputError();
            }

            query = query.Where(l => l.LineId.CompareTo(after) > 0);
        }

        var rows = await query.OrderBy(l => l.LineId).Take(take + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var (pageRows, next) = KeysetPaging.Slice(rows, take, r => KeysetPaging.Encode(KeysetPaging.Part(r.LineId)));
        return (await MapLinesAsync(pageRows, cancellationToken).ConfigureAwait(false), next);
    }

    public async Task<Result<(List<CommissionStatementsItem> Page, string? Next)>> StatementsAsync(string? producerCode, string? period, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if ((period is not null && !StatementRef.IsPeriod(period)) || !KeysetPaging.TryTake(limit, KeysetPaging.DefaultPageSize, out var take) || !KeysetPaging.TryDecode(cursor, 1, out var parts))
        {
            return InputError();
        }

        var legalEntity = ledger.LegalEntityId;
        var query = db.CommissionStatements.AsNoTracking().Where(s => s.LegalEntityId == legalEntity);
        if (producerCode is not null)
        {
            query = query.Where(s => s.ProducerCode == producerCode);
        }

        if (period is not null)
        {
            query = query.Where(s => s.Period == period);
        }

        if (parts is not null)
        {
            if (!Guid.TryParse(parts[0], out var after))
            {
                return InputError();
            }

            query = query.Where(s => s.StatementId.CompareTo(after) > 0);
        }

        var rows = await query.OrderBy(s => s.StatementId).Take(take + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var (pageRows, next) = KeysetPaging.Slice(rows, take, r => KeysetPaging.Encode(KeysetPaging.Part(r.StatementId)));
        var ids = pageRows.Select(r => r.StatementId).ToList();
        var lines = await db.CommissionLines.AsNoTracking().Where(l => ids.Contains(l.StatementId)).OrderBy(l => l.LineId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var mapped = await MapLinesAsync(lines, cancellationToken).ConfigureAwait(false);
        var byStatement = lines.Zip(mapped).GroupBy(p => p.First.StatementId).ToDictionary(g => g.Key, g => g.Select(p => p.Second).ToList());
        return ([.. pageRows.Select(r => new CommissionStatementsItem { Statement = Map(r), Lines = byStatement.GetValueOrDefault(r.StatementId) ?? [] })], next);
    }

    public async Task<List<CommissionLine>> MapLinesAsync(List<CommissionLineRow> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(r => r.LineId).ToList();
        var disputed = ids.Count == 0
            ? []
            : (await db.CommissionDisputeLines.AsNoTracking().Where(d => ids.Contains(d.LineId)).Select(d => d.LineId).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        return [.. rows.Select(r => MapLine(r, disputed.Contains(r.LineId)))];
    }

    public static CommissionLine MapLine(CommissionLineRow r, bool disputed)
    {
        var currency = Currency.FromCode(r.Currency);
        return new CommissionLine
        {
            LineId = r.LineId,
            Kind = r.Kind == CommissionLineKinds.Commission ? CommissionLine.KindValue.Commission : CommissionLine.KindValue.Clawback,
            ProducerCode = r.ProducerCode,
            Period = r.Period,
            Currency = r.Currency,
            PolicyId = new PolicyId(r.PolicyId),
            InvoiceNumber = r.InvoiceNumber,
            SourceId = r.SourceId,
            Base = new Money(r.Base, currency),
            SharePct = r.SharePct,
            RatePct = r.RatePct,
            Commission = new Money(r.Commission, currency),
            AgreementVersionId = r.AgreementVersionId,
            Explanation = r.Explanation.Length == 0 ? [] : r.Explanation.Split('\n'),
            Disputed = disputed,
        };
    }

    public static CommissionStatement Map(CommissionStatementRow r)
    {
        var currency = Currency.FromCode(r.Currency);
        return new CommissionStatement
        {
            StatementId = r.StatementId,
            ProducerCode = r.ProducerCode,
            Period = r.Period,
            Currency = r.Currency,
            Commission = new Money(r.Commission, currency),
            Earned = new Money(r.Earned, currency),
            ClawedBack = new Money(r.ClawedBack, currency),
            LineCount = r.LineCount,
            State = r.State == CommissionStatementStates.Approved ? CommissionStatement.StateValue.Approved : CommissionStatement.StateValue.Calculated,
            CalculatedAt = r.CalculatedAt,
            ApprovedBy = r.ApprovedBy,
            ApprovedAt = r.ApprovedAt,
            Paid = new Money(r.Paid, currency),
        };
    }

    /// <summary><c>bil.Commission.simulate</c>: the collected premium of the month re-priced at a draft rate. Nothing is stored.</summary>
    public async Task<Result<CommissionSimulateResponse>> SimulateAsync(CommissionSimulateRequest request, CancellationToken cancellationToken)
    {
        if (!ValidInput(request.ProducerCode, request.Period, request.Currency) || request.DraftRatePct < 0m || request.DraftRatePct > 100m)
        {
            return InputError();
        }

        var current = await PlanAsync(request.ProducerCode, request.Period, request.Currency, onlyNew: false, draftRatePct: null, cancellationToken).ConfigureAwait(false);
        if (current.IsFailure)
        {
            return current.Error!;
        }

        var draft = await PlanAsync(request.ProducerCode, request.Period, request.Currency, onlyNew: false, request.DraftRatePct, cancellationToken).ConfigureAwait(false);
        if (draft.IsFailure)
        {
            return draft.Error!;
        }

        bool Mine(PlannedLine l) => l.ProducerCode == request.ProducerCode && l.Kind == CommissionLineKinds.Commission;
        var currency = Currency.FromCode(request.Currency);
        var now = current.Value.Lines.Where(Mine).ToList();
        var then = draft.Value.Lines.Where(Mine).ToList();
        var currentTotal = now.Sum(l => l.Commission);
        var draftTotal = then.Sum(l => l.Commission);
        return new CommissionSimulateResponse
        {
            Base = new Money(now.Sum(l => l.Base * l.SharePct / 100m), currency),
            CurrentCommission = new Money(currentTotal, currency),
            DraftCommission = new Money(draftTotal, currency),
            Difference = new Money(draftTotal - currentTotal, currency),
            ItemCount = now.Count,
        };
    }

    /// <summary>The commission total of the producer month from its stored statement (zero when it was not calculated), for the account-current statement.</summary>
    public static async Task<decimal> TotalAsync(BillingDbContext db, LegalEntityId legalEntity, string producerCode, string period, string currency, CancellationToken cancellationToken) =>
        await db.CommissionStatements.AsNoTracking()
            .Where(s => s.LegalEntityId == legalEntity && s.ProducerCode == producerCode && s.Period == period && s.Currency == currency)
            .Select(s => s.Commission).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
}
