using System.Globalization;
using CoreIns.Modules.Billing.Commands;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Persistence;
using CoreIns.Modules.Billing.Services;
using CoreIns.Modules.Finance.Contracts;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Paging;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Billing.Queries;

/// <summary>A statement as addressed by a caller: a frozen statement id, or an open period (<c>producerCode~yyyy-MM~CUR</c>).</summary>
internal readonly record struct StatementRef(Guid? FrozenId, string ProducerCode, string Period, string Currency)
{
    public const char Separator = '~';

    public static bool TryParse(string? id, out StatementRef reference)
    {
        reference = default;
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        if (Guid.TryParse(id, out var guid))
        {
            reference = new StatementRef(guid, string.Empty, string.Empty, string.Empty);
            return true;
        }

        // producerCode~yyyy-MM~CUR: split from the right (a producer code may itself hold the separator).
        var last = id.LastIndexOf(Separator);
        var prior = last > 0 ? id.LastIndexOf(Separator, last - 1) : -1;
        if (prior <= 0)
        {
            return false;
        }

        var period = id[(prior + 1)..last];
        var currency = id[(last + 1)..];
        if (!IsPeriod(period) || currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
        {
            return false;
        }

        reference = new StatementRef(null, id[..prior], period, currency);
        return true;
    }

    public static bool IsPeriod(string? value) =>
        value is { Length: 7 } && value[4] == '-' && int.TryParse(value.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y >= 2000
        && int.TryParse(value.AsSpan(5, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m is >= 1 and <= 12;

    public static string OpenId(string producerCode, string period, string currency) => producerCode + Separator + period + Separator + currency;
}

/// <summary>One statement with its items, before it is mapped to the contract.</summary>
internal sealed record StatementData(
    string ProducerCode, string Period, string Currency, BusinessDate From, BusinessDate To,
    decimal PremiumBilled, decimal Commission, decimal Collected, List<StatementItemData> Items);

internal sealed record StatementItemData(Guid ItemId, string? InvoiceNumber, BusinessDate? CollectedOn, decimal Billed, decimal Collected, string Status);

/// <summary>
/// <c>bil.AccountCurrent.get/list</c> (BO-BIL-15b, REQ-BIL-238..247): the statement of an intermediary for one month and currency. The figures are
/// derived from the intermediary's collection reports (BO-BIL-15a: each applied or suspended line is a receipt in the ledger) and the invoices they
/// were allocated to. While the FIN period of the month end can still post, the statement is live; the first read after the period is closed stores it
/// (statement, items) and from then on every read returns the stored figures, whatever happens to the ledger later.
/// TODO(hardening): the invoice has no producer code yet (the intermediary is known only from its reports), so premium billed covers the invoices the
/// intermediary reported on; commission is the stored BO-BIL-16 statement total (zero until the month is calculated); freeze on the period-close event instead of on first read; emit AccountCurrentIssued
/// (needs the PTY intermediary id of the producer code); page the list in the database instead of in memory.
/// </summary>
internal sealed class AccountCurrentReader(BillingDbContext db, LedgerWriter ledger, RequestContext context, IClock clock, IServiceProvider services)
{
    public async Task<Result<(AccountCurrentStatement Statement, List<AccountCurrentItem> Items)>> GetAsync(string id, CancellationToken cancellationToken)
    {
        if (!StatementRef.TryParse(id, out var reference))
        {
            return DomainError.Of(ModuleCode.BIL, "STATEMENT-ID", "The statement id is neither a statement id nor producerCode~yyyy-MM~CUR.");
        }

        var loaded = await LoadAsync(reference, cancellationToken).ConfigureAwait(false);
        if (loaded is null)
        {
            return BillingErrors.NotFound("statement");
        }

        var disputed = await DisputedAsync(loaded.Items.Select(i => i.ItemId).ToList(), cancellationToken).ConfigureAwait(false);
        return (Map(loaded.Id, loaded.Frozen, loaded.FrozenAt, loaded.Data, disputed), [.. loaded.Data.Items.Select(i => MapItem(i, loaded.Data.Currency, disputed))]);
    }

    public async Task<Result<(List<AccountCurrentStatement> Page, string? NextCursor)>> ListAsync(
        string? producerCode, string? period, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (period is not null && !StatementRef.IsPeriod(period))
        {
            return DomainError.Of(ModuleCode.BIL, "STATEMENT-ID", "The period must be yyyy-MM.");
        }

        if (!KeysetPaging.TryTake(limit, KeysetPaging.DefaultPageSize, out var take))
        {
            return DomainError.Of(ModuleCode.BIL, "STATEMENT-ID", $"The limit must be between 1 and {KeysetPaging.MaxPageSize}.");
        }

        if (!KeysetPaging.TryDecode(cursor, 1, out var parts))
        {
            return DomainError.Of(ModuleCode.BIL, "STATEMENT-ID", "The cursor is malformed.");
        }

        var legalEntity = ledger.LegalEntityId;
        var reports = db.IntermediaryCollections.AsNoTracking().Where(c => c.LegalEntityId == legalEntity);
        if (producerCode is not null)
        {
            reports = reports.Where(c => c.ProducerCode == producerCode);
        }

        var dates = await reports.Select(c => new { c.ProducerCode, c.Currency, c.ReportDate }).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        var keys = dates
            .Select(d => (d.ProducerCode, Period: d.ReportDate.Year.ToString("D4", CultureInfo.InvariantCulture) + "-" + d.ReportDate.Month.ToString("D2", CultureInfo.InvariantCulture), d.Currency))
            .Where(k => period is null || k.Period == period)
            .Distinct()
            // Newest month first, then producer code and currency; the cursor holds the open id of the last row.
            .OrderByDescending(k => k.Period, StringComparer.Ordinal).ThenBy(k => k.ProducerCode, StringComparer.Ordinal).ThenBy(k => k.Currency, StringComparer.Ordinal)
            .Select(k => (Key: k.Period + "|" + k.ProducerCode + "|" + k.Currency, k.ProducerCode, k.Period, k.Currency))
            .ToList();
        if (parts is not null)
        {
            // Rows are ordered period DESC, producer ASC, currency ASC: skip until the cursor row has passed.
            var after = parts[0];
            var index = keys.FindIndex(k => k.Key == after);
            keys = index >= 0 ? keys.Skip(index + 1).ToList() : keys.Where(k => Compare(k.Key, after) > 0).ToList();
        }

        var page = new List<AccountCurrentStatement>();
        string? next = null;
        var lastKey = string.Empty;
        foreach (var key in keys)
        {
            if (page.Count == take)
            {
                next = KeysetPaging.Encode(lastKey);
                break;
            }

            var loaded = await LoadAsync(new StatementRef(null, key.ProducerCode, key.Period, key.Currency), cancellationToken).ConfigureAwait(false);
            if (loaded is null)
            {
                continue;
            }

            var disputed = await DisputedAsync(loaded.Items.Select(i => i.ItemId).ToList(), cancellationToken).ConfigureAwait(false);
            page.Add(Map(loaded.Id, loaded.Frozen, loaded.FrozenAt, loaded.Data, disputed));
            lastKey = key.Key;
        }

        return (page, next);

        static int Compare(string left, string right)
        {
            // The same order as the listing: period descending, then the rest ascending.
            var l = left.Split('|');
            var r = right.Split('|');
            var byPeriod = string.CompareOrdinal(r[0], l[0]);
            return byPeriod != 0 ? byPeriod : string.CompareOrdinal(left[(l[0].Length + 1)..], right[(r[0].Length + 1)..]);
        }
    }

    /// <summary>The statement (frozen row when there is one, else live; frozen on the way when the FIN period is closed). Null when the intermediary has no item in the month.</summary>
    internal async Task<Loaded?> LoadAsync(StatementRef reference, CancellationToken cancellationToken)
    {
        var legalEntity = ledger.LegalEntityId;
        AccountCurrentRow? frozen;
        if (reference.FrozenId is { } frozenId)
        {
            frozen = await db.AccountCurrents.AsNoTracking().FirstOrDefaultAsync(s => s.LegalEntityId == legalEntity && s.StatementId == frozenId, cancellationToken).ConfigureAwait(false);
            if (frozen is null)
            {
                return null;
            }

            reference = new StatementRef(null, frozen.ProducerCode, frozen.Period, frozen.Currency);
        }
        else
        {
            frozen = await db.AccountCurrents.AsNoTracking()
                .FirstOrDefaultAsync(s => s.LegalEntityId == legalEntity && s.ProducerCode == reference.ProducerCode && s.Period == reference.Period && s.Currency == reference.Currency, cancellationToken)
                .ConfigureAwait(false);
        }

        if (frozen is not null)
        {
            var items = await db.AccountCurrentItems.AsNoTracking().Where(i => i.StatementId == frozen.StatementId).OrderBy(i => i.ItemId).ToListAsync(cancellationToken).ConfigureAwait(false);
            var data = new StatementData(
                frozen.ProducerCode, frozen.Period, frozen.Currency, frozen.PeriodFrom, frozen.PeriodTo, frozen.PremiumBilled, frozen.Commission, frozen.Collected,
                [.. items.Select(i => new StatementItemData(i.ItemId, i.InvoiceNumber, i.CollectedOn, i.Billed, i.Collected, i.Status))]);
            return new Loaded(frozen.StatementId.ToString("D"), true, frozen.FrozenAt, data, data.Items);
        }

        var live = await DeriveAsync(reference.ProducerCode, reference.Period, reference.Currency, cancellationToken).ConfigureAwait(false);
        if (live is null)
        {
            return null;
        }

        if (!await PeriodClosedAsync(live.To, cancellationToken).ConfigureAwait(false))
        {
            return new Loaded(StatementRef.OpenId(live.ProducerCode, live.Period, live.Currency), false, null, live, live.Items);
        }

        var stored = await FreezeAsync(live, cancellationToken).ConfigureAwait(false);
        return new Loaded(stored.StatementId.ToString("D"), true, stored.FrozenAt, live, live.Items);
    }

    internal sealed record Loaded(string Id, bool Frozen, Instant? FrozenAt, StatementData Data, List<StatementItemData> Items);

    /// <summary>Derives the statement from the collection lines of the month (live figures).</summary>
    private async Task<StatementData?> DeriveAsync(string producerCode, string period, string currency, CancellationToken cancellationToken)
    {
        var legalEntity = ledger.LegalEntityId;
        var first = new BusinessDate(int.Parse(period[..4], CultureInfo.InvariantCulture), int.Parse(period[5..], CultureInfo.InvariantCulture), 1);
        var last = first.AddMonths(1).AddDays(-1);
        var lines = await (
            from l in db.IntermediaryCollectionLines.AsNoTracking()
            join c in db.IntermediaryCollections.AsNoTracking() on l.CollectionId equals c.CollectionId
            where c.LegalEntityId == legalEntity && c.ProducerCode == producerCode && c.Currency == currency && c.ReportDate >= first && c.ReportDate <= last
                && (l.Status == CollectionLineStates.Applied || l.Status == CollectionLineStates.Suspense)
            orderby l.LineId
            select new { l.LineId, l.InvoiceNumber, l.CollectedOn, l.Amount, l.Status, c.ReportDate }).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (lines.Count == 0)
        {
            return null;
        }

        var numbers = lines.Where(l => l.Status == CollectionLineStates.Applied && l.InvoiceNumber != null).Select(l => l.InvoiceNumber!).Distinct().ToList();
        var totals = numbers.Count == 0
            ? []
            : await db.Invoices.AsNoTracking().Where(i => i.LegalEntityId == legalEntity && i.Kind == "INVOICE" && numbers.Contains(i.InvoiceNumber))
                .ToDictionaryAsync(i => i.InvoiceNumber, i => i.Total, cancellationToken).ConfigureAwait(false);
        var items = new List<StatementItemData>(lines.Count);
        foreach (var l in lines)
        {
            var billed = 0m;
            if (l.Status == CollectionLineStates.Applied && l.InvoiceNumber is not null)
            {
                totals.TryGetValue(l.InvoiceNumber, out billed);
            }

            items.Add(new StatementItemData(l.LineId, l.InvoiceNumber, l.CollectedOn ?? l.ReportDate, billed, l.Amount, l.Status));
        }

        var commission = await CommissionService.TotalAsync(db, legalEntity, producerCode, period, currency, cancellationToken).ConfigureAwait(false);
        return new StatementData(producerCode, period, currency, first, last, items.Sum(i => i.Billed), commission, items.Sum(i => i.Collected), items);
    }

    private async Task<AccountCurrentRow> FreezeAsync(StatementData data, CancellationToken cancellationToken)
    {
        var legalEntity = ledger.LegalEntityId;
        var row = new AccountCurrentRow
        {
            StatementId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            ProducerCode = data.ProducerCode,
            Period = data.Period,
            Currency = data.Currency,
            PeriodFrom = data.From,
            PeriodTo = data.To,
            PremiumBilled = data.PremiumBilled,
            Commission = data.Commission,
            Collected = data.Collected,
            Balance = data.PremiumBilled - data.Commission - data.Collected,
            ItemCount = data.Items.Count,
            FrozenAt = clock.Now,
            FrozenBy = context.Actor.ToString(),
        };
        db.AccountCurrents.Add(row);
        foreach (var i in data.Items)
        {
            db.AccountCurrentItems.Add(new AccountCurrentItemRow
            {
                ItemId = i.ItemId, StatementId = row.StatementId, LegalEntityId = legalEntity, InvoiceNumber = i.InvoiceNumber, CollectedOn = i.CollectedOn,
                Billed = i.Billed, Collected = i.Collected, Status = i.Status,
            });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return row;
        }
        catch (DbUpdateException)
        {
            // A concurrent read froze it first: the stored statement stands.
            db.ChangeTracker.Clear();
            return await db.AccountCurrents.AsNoTracking()
                .FirstAsync(s => s.LegalEntityId == legalEntity && s.ProducerCode == data.ProducerCode && s.Period == data.Period && s.Currency == data.Currency, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>True when FIN has closed the accounting period of the date for posting. Without FIN (or a legal entity) nothing is closed.</summary>
    private async Task<bool> PeriodClosedAsync(BusinessDate date, CancellationToken cancellationToken)
    {
        if (services.GetService<IFinancePeriodService>() is not { } periods || context.LegalEntity is not { } legalEntity)
        {
            return false;
        }

        var status = await periods.StatusAsync(legalEntity.Value, ValidAt.From(date), cancellationToken).ConfigureAwait(false);
        return status.ClosedForPosting == true;
    }

    private async Task<HashSet<Guid>> DisputedAsync(List<Guid> itemIds, CancellationToken cancellationToken) =>
        itemIds.Count == 0
            ? []
            : [.. await db.AccountCurrentDisputeItems.AsNoTracking().Where(d => itemIds.Contains(d.ItemId)).Select(d => d.ItemId).ToListAsync(cancellationToken).ConfigureAwait(false)];

    private static AccountCurrentStatement Map(string id, bool frozen, Instant? frozenAt, StatementData d, HashSet<Guid> disputed)
    {
        var currency = Currency.FromCode(d.Currency);
        return new AccountCurrentStatement
        {
            StatementId = id,
            ProducerCode = d.ProducerCode,
            Period = d.Period,
            PeriodFrom = d.From,
            PeriodTo = d.To,
            Currency = d.Currency,
            State = frozen ? AccountCurrentStatement.StateValue.Frozen : AccountCurrentStatement.StateValue.Open,
            FrozenAt = frozenAt,
            PremiumBilled = new Money(d.PremiumBilled, currency),
            Commission = new Money(d.Commission, currency),
            Collected = new Money(d.Collected, currency),
            Balance = new Money(d.PremiumBilled - d.Commission - d.Collected, currency),
            ItemCount = d.Items.Count,
            DisputedCount = d.Items.Count(i => disputed.Contains(i.ItemId)),
        };
    }

    private static AccountCurrentItem MapItem(StatementItemData i, string currencyCode, HashSet<Guid> disputed)
    {
        var currency = Currency.FromCode(currencyCode);
        return new AccountCurrentItem
        {
            ItemId = i.ItemId,
            Kind = AccountCurrentItem.KindValue.Collection,
            InvoiceNumber = i.InvoiceNumber,
            CollectedOn = i.CollectedOn,
            Billed = new Money(i.Billed, currency),
            Collected = new Money(i.Collected, currency),
            Status = i.Status == CollectionLineStates.Applied ? AccountCurrentItem.StatusValue.Applied : AccountCurrentItem.StatusValue.Suspense,
            Disputed = disputed.Contains(i.ItemId),
        };
    }
}
