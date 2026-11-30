using System.Data;
using System.Globalization;
using System.Text;
using CoreIns.Modules.Finance.Commands;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Domain;
using CoreIns.Modules.Finance.Persistence;
using CoreIns.Modules.Finance.Posting;
using CoreIns.Modules.Finance.Queries;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace CoreIns.Modules.Finance.Services;

/// <summary>
/// FX revaluation and translation (BO-FIN-12, REQ-FIN-006, -205..-211).
/// <para>
/// Revaluation: the monetary accounts (asset, liability, clearing) that hold foreign-currency lines are restated to the period-end rate (the MKT rule's rate type for
/// <c>revaluation</c>, read from <c>fin.fx_rate</c>); the difference to what the ledger already carries for the foreign part is posted per book as one journal dated the last day
/// of the period, against the unrealised FX gain/loss account, in an open period only. It is cumulative like the earning run: a rerun posts only the difference, and a rerun that
/// finds nothing to post returns the earlier run. Nothing is posted for a functional-currency-only ledger.
/// </para>
/// <para>Translation: the period's trial balance per book restated in the presentation currency (USD by default) at the stored group month-end rate; it posts nothing and reports the translation difference.</para>
/// </summary>
internal sealed class FxService(
    FinanceDbContext db, DbSession session, ReferenceData reference, FinancePeriods periods, JournalWriter writer, IEventPublisher events, FxRateSource rates,
    FinanceOpsReader trialBalance, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IHostEnvironment environment)
{
    private static readonly DomainError NoEntity = DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity is not served by this stamp.");

    public async Task<Result<FxRevalueResponse>> RevalueAsync(FxRevalueRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = await ScopeAsync(request.Entity, request.PeriodEnd, request.Books, cancellationToken).ConfigureAwait(false);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        var (entity, code, profile, books, end) = scope.Value;
        var period = request.PeriodEnd;
        if (await periods.StateAsync(entity.Value, period, cancellationToken).ConfigureAwait(false) != FinancePeriods.Open)
        {
            return DomainError.Of(ModuleCode.FIN, "PERIOD-LOCKED", $"Period {period} is not open; revaluation is posted into an open period only.");
        }

        // One FX run at a time per legal entity and period until commit, so two requests cannot both post the same difference.
        await reference.LockAsync($"fx:{entity.Value:N}:{period}", cancellationToken).ConfigureAwait(false);
        var functional = profile.FunctionalCurrency.Code;
        var policy = await rates.PolicyAsync("revaluation", cancellationToken).ConfigureAwait(false);
        var accounts = await BalancesAsync(entity, books, functional, end, cancellationToken).ConfigureAwait(false);

        var used = new Dictionary<Guid, FxRateRow>();
        var lines = new List<RunLine>();
        foreach (var account in accounts)
        {
            var target = 0m;
            foreach (var foreign in account.Foreign.Where(f => f.Original != 0m))
            {
                var rate = await rates.FindAsync(entity, foreign.Currency, functional, policy.RateType, end, policy.MaxAgeDays, cancellationToken).ConfigureAwait(false);
                if (rate is null)
                {
                    return DomainError.Of(ModuleCode.FIN, "RATE-MISSING", $"No {policy.RateType} rate {foreign.Currency}/{functional} within {policy.MaxAgeDays} days up to {end:yyyy-MM-dd}; record one with fin.Fx.recordRate.");
                }

                used[rate.RateId] = rate;
                target += Reconciliation.Money(foreign.Original * rate.Rate);
            }

            var booked = account.Foreign.Sum(f => f.Functional) + account.AdjustmentFunctional;
            var single = account.Foreign.Where(f => f.Original != 0m).ToList();
            var onlyRate = single.Count == 1 ? used.Values.First(r => r.BaseCurrency.Trim() == single[0].Currency && r.QuoteCurrency.Trim() == functional && r.RateType == policy.RateType) : null;
            lines.Add(new RunLine(
                account.Book, account.Account, single.Count == 1 ? single[0].Currency : single.Count == 0 ? functional : "XXX",
                single.Count == 1 ? single[0].Original : null, onlyRate?.Rate, Reconciliation.Money(booked), Reconciliation.Money(target), Reconciliation.Money(target - booked)));
        }

        var legalStatus = used.Values.All(r => r.LegalStatus == "Settled") ? "Settled" : "Unverified";
        var adjusting = lines.Where(l => l.Difference != 0m).ToList();
        if (adjusting.Count > 0 && legalStatus == "Unverified" && environment.IsProduction())
        {
            return DomainError.Of(ModuleCode.FIN, "SPI-UNBOUND", "The FX rates are not from a verified source (legal status Unverified); Production refuses a revaluation until they are.");
        }

        var booksKey = string.Join(',', books);
        var latest = await LatestAsync(entity, "REVALUATION", period, booksKey, null, cancellationToken).ConfigureAwait(false);
        if (adjusting.Count == 0 && latest is not null)
        {
            return await ReplayAsync(latest, cancellationToken).ConfigureAwait(false) is { } again ? new FxRevalueResponse { Run = again.Run with { Replayed = true }, Lines = again.Lines, Journals = [.. latest.JournalIds] } : NoEntity;
        }

        var runId = Guid.CreateVersion7();
        var journalIds = new List<Guid>();
        foreach (var book in books.Where(b => adjusting.Any(l => l.Book == b)))
        {
            var posted = await PostAsync(entity, code.Value, profile, book, end, runId, period, adjusting.Where(l => l.Book == book).ToList(), cancellationToken).ConfigureAwait(false);
            if (posted.IsFailure)
            {
                return posted.Error;
            }

            journalIds.Add(posted.Value);
        }

        var net = lines.Sum(l => l.Difference);
        var row = new FxRunRow
        {
            RunId = runId,
            LegalEntityId = entity.Value,
            Kind = "REVALUATION",
            PeriodCode = period,
            BooksKey = booksKey,
            FunctionalCurrency = functional,
            SequenceNo = (latest?.SequenceNo ?? 0) + 1,
            LineCount = lines.Count,
            NetAmount = Reconciliation.Money(net),
            RateIds = [.. used.Keys.Order()],
            JournalIds = [.. journalIds],
            LegalStatus = legalStatus,
            ContentHash = Hash(lines, used.Values),
            CreatedBy = context.Actor.Id,
            CreatedAt = clock.Now,
        };
        await AddRunAsync(row, lines, cancellationToken).ConfigureAwait(false);
        return new FxRevalueResponse { Run = ToView(row, used.Values, false), Lines = [.. lines.Select(ToView)], Journals = [.. journalIds] };
    }

    public async Task<Result<FxTranslateResponse>> TranslateAsync(FxTranslateRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = await ScopeAsync(request.Entity, request.PeriodEnd, request.Books, cancellationToken).ConfigureAwait(false);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        var (entity, _, profile, books, end) = scope.Value;
        var period = request.PeriodEnd;
        var functional = profile.FunctionalCurrency.Code;
        var policy = await rates.PolicyAsync("group-reporting", cancellationToken).ConfigureAwait(false);
        var presentation = string.IsNullOrWhiteSpace(request.Currency) ? policy.GroupCurrency : request.Currency.Trim().ToUpperInvariant();
        if (!FxRateSource.IsCurrency(presentation) || presentation == functional)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "currency must be a three-letter capital code other than the functional currency.");
        }

        var rate = await rates.FindAsync(entity, functional, presentation, policy.RateType, end, policy.MaxAgeDays, cancellationToken).ConfigureAwait(false);
        if (rate is null)
        {
            return DomainError.Of(ModuleCode.FIN, "RATE-MISSING", $"No {policy.RateType} rate {functional}/{presentation} within {policy.MaxAgeDays} days up to {end:yyyy-MM-dd}; record one with fin.Fx.recordRate.");
        }

        if (rate.LegalStatus != "Settled" && environment.IsProduction())
        {
            return DomainError.Of(ModuleCode.FIN, "SPI-UNBOUND", "The FX rate is not from a verified source (legal status Unverified); Production refuses a translation until it is.");
        }

        await reference.LockAsync($"fx:{entity.Value:N}:{period}", cancellationToken).ConfigureAwait(false);
        var lines = new List<RunLine>();
        foreach (var book in books)
        {
            var tb = await trialBalance.TrialBalanceAsync(entity, period, book, cancellationToken).ConfigureAwait(false);
            foreach (var b in tb.Balances.OrderBy(b => b.Account, StringComparer.Ordinal))
            {
                var net = decimal.Parse(b.Debit, NumberStyles.Number, CultureInfo.InvariantCulture) - decimal.Parse(b.Credit, NumberStyles.Number, CultureInfo.InvariantCulture);
                var translated = Reconciliation.Money(net * rate.Rate);
                lines.Add(new RunLine(book, b.Account, functional, null, rate.Rate, Reconciliation.Money(net), translated, Reconciliation.Money(translated - net)));
            }
        }

        var booksKey = string.Join(',', books);
        var hash = Hash(lines, [rate]);
        var latest = await LatestAsync(entity, "TRANSLATION", period, booksKey, presentation, cancellationToken).ConfigureAwait(false);
        if (latest is not null && latest.ContentHash.Trim() == hash)
        {
            return await ReplayAsync(latest, cancellationToken).ConfigureAwait(false) is { } again ? new FxTranslateResponse { Run = again.Run with { Replayed = true }, Lines = again.Lines, Journals = [] } : NoEntity;
        }

        var row = new FxRunRow
        {
            RunId = Guid.CreateVersion7(),
            LegalEntityId = entity.Value,
            Kind = "TRANSLATION",
            PeriodCode = period,
            BooksKey = booksKey,
            FunctionalCurrency = functional,
            PresentationCurrency = presentation,
            SequenceNo = (latest?.SequenceNo ?? 0) + 1,
            LineCount = lines.Count,
            NetAmount = Reconciliation.Money(lines.Sum(l => l.After)),
            RateIds = [rate.RateId],
            JournalIds = [],
            LegalStatus = rate.LegalStatus,
            ContentHash = hash,
            CreatedBy = context.Actor.Id,
            CreatedAt = clock.Now,
        };
        await AddRunAsync(row, lines, cancellationToken).ConfigureAwait(false);
        return new FxTranslateResponse { Run = ToView(row, [rate], false), Lines = [.. lines.Select(ToView)], Journals = [] };
    }

    public async Task<Result<FxRunsPage>> RunsAsync(string? kind, string? period, string? cursor, int limit, CancellationToken cancellationToken)
    {
        if ((kind is not null && kind is not ("REVALUATION" or "TRANSLATION")) || (period is not null && !PeriodClose.IsPeriodCode(period)))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "kind must be REVALUATION or TRANSLATION and period yyyy-MM.");
        }

        Guid? before = null;
        if (cursor is not null)
        {
            if (!Guid.TryParse(cursor, out var g))
            {
                return DomainError.Of(ModuleCode.FIN, "VALIDATION", "cursor is malformed.");
            }

            before = g;
        }

        if (Entity() is not { } entity)
        {
            return new FxRunsPage { Items = [], NextCursor = null, Limit = limit };
        }

        var query = db.FxRuns.AsNoTracking().Where(r => r.LegalEntityId == entity.Value);
        if (kind is not null)
        {
            query = query.Where(r => r.Kind == kind);
        }

        if (period is not null)
        {
            query = query.Where(r => r.PeriodCode == period);
        }

        if (before is { } id)
        {
            query = query.Where(r => r.RunId.CompareTo(id) < 0);
        }

        var runs = await query.OrderByDescending(r => r.RunId).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var page = runs.Take(limit).ToList();
        var ids = page.SelectMany(r => r.RateIds).Distinct().ToList();
        var rateRows = ids.Count == 0 ? [] : await db.FxRates.AsNoTracking().Where(r => ids.Contains(r.RateId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new FxRunsPage
        {
            Items = [.. page.Select(r => new FxRunsItem { Run = ToView(r, rateRows.Where(x => r.RateIds.Contains(x.RateId)), false) })],
            NextCursor = runs.Count > limit ? page[^1].RunId.ToString("D") : null,
            Limit = limit,
        };
    }

    private async Task<Result<(LegalEntityId Id, LegalEntityCode Code, BookProfile Profile, IReadOnlyList<string> Books, DateOnly End)>> ScopeAsync(
        string? entityCode, string periodEnd, IReadOnlyList<string>? requested, CancellationToken cancellationToken)
    {
        if (!PeriodClose.IsPeriodCode(periodEnd))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "periodEnd must be a period code yyyy-MM.");
        }

        if (ManualJournalScope.Of(context, legalEntities) is not { } scope)
        {
            return NoEntity;
        }

        if (entityCode is not null && !string.Equals(entityCode, scope.Code.Value, StringComparison.Ordinal))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "entity must be the legal entity of the caller.");
        }

        var profile = await reference.BookProfileAsync(scope.Code.Value, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity has no book profile.");
        }

        var books = (requested is { Count: > 0 } ? requested : profile.ActiveBooks).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (books.Any(b => !profile.ActiveBooks.Contains(b, StringComparer.Ordinal)))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "books must be active books of the legal entity.");
        }

        var first = DateOnly.ParseExact(periodEnd + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return (scope.Id, scope.Code, profile, books, first.AddMonths(1).AddDays(-1));
    }

    private async Task<List<AccountBalance>> BalancesAsync(LegalEntityId entity, IReadOnlyList<string> books, string functional, DateOnly end, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new { le = entity.Value, books = books.ToArray(), functional, rule = FxAccounts.RuleCode });
        args.Add("end", end, DbType.Date);
        var rows = (await connection.QueryAsync<BalanceRecord>(new CommandDefinition(
            """
            SELECT l.book AS Book, l.account_code AS Account, trim(l.currency) AS Currency,
                   COALESCE(SUM(CASE WHEN l.side = 'DEBIT' THEN l.amount ELSE -l.amount END), 0) AS Original,
                   COALESCE(SUM(CASE WHEN l.side = 'DEBIT' THEN l.amount_functional ELSE -l.amount_functional END), 0) AS Functional
              FROM fin.journal_line l
              JOIN fin.journal_entry j ON j.journal_id = l.journal_id
              JOIN fin.gl_account a ON a.legal_entity_code = j.legal_entity_code AND a.book = l.book AND a.account_code = l.account_code
             WHERE j.legal_entity_id = @le AND l.book = ANY(@books) AND j.accounting_date <= @end
               AND a.account_type IN ('ASSET', 'LIABILITY', 'CLEARING')
               AND (trim(l.currency) <> @functional OR l.rule_code = @rule)
             GROUP BY l.book, l.account_code, trim(l.currency)
             ORDER BY l.book, l.account_code, trim(l.currency)
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
        return [.. rows.GroupBy(r => (r.Book, r.Account)).Select(g => new AccountBalance(
            g.Key.Book, g.Key.Account,
            [.. g.Where(r => r.Currency != functional).Select(r => new ForeignBalance(r.Currency, r.Original, r.Functional))],
            g.Where(r => r.Currency == functional).Sum(r => r.Functional)))];
    }

    private async Task<Result<Guid>> PostAsync(
        LegalEntityId entity, string code, BookProfile profile, string book, DateOnly end, Guid runId, string period, IReadOnlyList<RunLine> adjustments, CancellationToken cancellationToken)
    {
        var date = new BusinessDate(end);
        var setup = await reference.BookSetupAsync(profile, book, date, cancellationToken).ConfigureAwait(false);
        if (setup is null || !setup.Accounts.TryGetValue(FxAccounts.GainLoss, out var fx) || !fx.Active)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", $"Book {book} has no rule set or no active {FxAccounts.GainLoss} account to post the revaluation against.");
        }

        if (context.Jurisdiction is not { } jurisdiction)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "The request has no jurisdiction.");
        }

        var currency = profile.FunctionalCurrency.Code;
        var lines = new List<JournalLineDraft>();
        foreach (var adjustment in adjustments.OrderBy(a => a.Account, StringComparer.Ordinal))
        {
            var money = Money.Of(Math.Abs(adjustment.Difference), currency);
            lines.Add(new JournalLineDraft(lines.Count + 1, adjustment.Account, adjustment.Difference > 0m ? Sides.Debit : Sides.Credit, money, money, FxAccounts.RuleCode, LineDimensions.None));
        }

        var net = adjustments.Sum(a => a.Difference);
        if (net != 0m)
        {
            var money = Money.Of(Math.Abs(net), currency);
            lines.Add(new JournalLineDraft(lines.Count + 1, FxAccounts.GainLoss, net > 0m ? Sides.Credit : Sides.Debit, money, money, FxAccounts.RuleCode, LineDimensions.None));
        }

        var draft = new JournalDraft(book, date, date, SourceTypes.Event, setup.RuleSet.RuleSetId, setup.RuleSet.Version, [FxAccounts.RuleCode], lines);
        var source = new JournalSource(entity, code, jurisdiction.Value, "FIN", FxAccounts.SourceEventType, [runId], $"fx:{period}:{runId:N}:{book}");
        var written = await writer.WriteAsync(draft, source, profile.FunctionalCurrency, null, null, cancellationToken).ConfigureAwait(false);
        events.Publish(written.Posted);
        return written.JournalId;
    }

    private async Task AddRunAsync(FxRunRow row, IReadOnlyList<RunLine> lines, CancellationToken cancellationToken)
    {
        db.FxRuns.Add(row);
        var no = 0;
        foreach (var l in lines)
        {
            db.FxRunLines.Add(new FxRunLineRow
            {
                RunId = row.RunId, LineNo = ++no, Book = l.Book, AccountCode = l.Account, Currency = l.Currency, Original = l.Original, Rate = l.Rate,
                BeforeAmount = l.Before, AfterAmount = l.After, Difference = l.Difference,
            });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private Task<FxRunRow?> LatestAsync(LegalEntityId entity, string kind, string period, string booksKey, string? presentation, CancellationToken cancellationToken) =>
        db.FxRuns.AsNoTracking()
            .Where(r => r.LegalEntityId == entity.Value && r.Kind == kind && r.PeriodCode == period && r.BooksKey == booksKey && r.PresentationCurrency == presentation)
            .OrderByDescending(r => r.SequenceNo)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<(FxRunView Run, IReadOnlyList<FxRunLineView> Lines)?> ReplayAsync(FxRunRow run, CancellationToken cancellationToken)
    {
        var lineRows = await db.FxRunLines.AsNoTracking().Where(l => l.RunId == run.RunId).OrderBy(l => l.LineNo).ToListAsync(cancellationToken).ConfigureAwait(false);
        var rateRows = await db.FxRates.AsNoTracking().Where(r => run.RateIds.Contains(r.RateId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return (ToView(run, rateRows, true),
            [.. lineRows.Select(l => ToView(new RunLine(l.Book, l.AccountCode, l.Currency.Trim(), l.Original, l.Rate, l.BeforeAmount, l.AfterAmount, l.Difference)))]);
    }

    private static FxRunView ToView(FxRunRow r, IEnumerable<FxRateRow> rateRows, bool replayed) => new()
    {
        Id = r.RunId,
        Kind = r.Kind == "TRANSLATION" ? FxRunView.KindValue.Translation : FxRunView.KindValue.Revaluation,
        Period = r.PeriodCode,
        Books = [.. r.BooksKey.Split(',', StringSplitOptions.RemoveEmptyEntries)],
        FunctionalCurrency = r.FunctionalCurrency.Trim(),
        PresentationCurrency = r.PresentationCurrency?.Trim(),
        Sequence = r.SequenceNo,
        LineCount = r.LineCount,
        NetAmount = Reconciliation.Text(r.NetAmount),
        Rates = [.. rateRows.OrderBy(x => x.RateId).Select(FxRateSource.ToView)],
        JournalIds = [.. r.JournalIds.Select(j => new JournalId(j))],
        LegalStatus = r.LegalStatus == "Settled" ? FxRunView.LegalStatusValue.Settled : FxRunView.LegalStatusValue.Unverified,
        Replayed = replayed ? true : null,
        CreatedAt = r.CreatedAt,
        CreatedBy = r.CreatedBy,
    };

    private static FxRunLineView ToView(RunLine l) => new()
    {
        Book = l.Book,
        Account = l.Account,
        Currency = l.Currency,
        Original = l.Original is { } o ? Reconciliation.Text(o) : null,
        Rate = l.Rate?.ToString("0.########", CultureInfo.InvariantCulture),
        Before = Reconciliation.Text(l.Before),
        After = Reconciliation.Text(l.After),
        Difference = Reconciliation.Text(l.Difference),
    };

    private static string Hash(IEnumerable<RunLine> lines, IEnumerable<FxRateRow> used)
    {
        var text = new StringBuilder();
        foreach (var r in used.OrderBy(r => r.RateId))
        {
            text.Append(r.RateId.ToString("N")).Append(':').Append(r.Rate.ToString("0.########", CultureInfo.InvariantCulture)).Append('\n');
        }

        foreach (var l in lines)
        {
            text.Append(l.Book).Append('|').Append(l.Account).Append('|').Append(l.Currency).Append('|').Append(Reconciliation.Text(l.Before)).Append('|').Append(Reconciliation.Text(l.After)).Append('\n');
        }

        return GlExtractBuilder.Hash(new UTF8Encoding(false).GetBytes(text.ToString()));
    }

    private LegalEntityId? Entity() => ManualJournalScope.Of(context, legalEntities)?.Id;

    private sealed record RunLine(string Book, string Account, string Currency, decimal? Original, decimal? Rate, decimal Before, decimal After, decimal Difference);

    private sealed record ForeignBalance(string Currency, decimal Original, decimal Functional);

    private sealed record AccountBalance(string Book, string Account, IReadOnlyList<ForeignBalance> Foreign, decimal AdjustmentFunctional);

    private sealed class BalanceRecord
    {
        public string Book { get; set; } = string.Empty;

        public string Account { get; set; } = string.Empty;

        public string Currency { get; set; } = string.Empty;

        public decimal Original { get; set; }

        public decimal Functional { get; set; }
    }
}
