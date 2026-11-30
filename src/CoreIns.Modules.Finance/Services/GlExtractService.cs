using System.Globalization;
using System.Text;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Domain;
using CoreIns.Modules.Finance.Persistence;
using CoreIns.Modules.Finance.Queries;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace CoreIns.Modules.Finance.Services;

/// <summary>
/// GL extracts and the group pack (BO-FIN-13, REQ-FIN-006, -008, -261..-268). An extract is the summarised ledger (per book and account, functional currency) of one LOCKED
/// period for a target; its totals are the trial balance of the period. The bytes are stored, so a replay returns them unchanged. A corrective extract carries only what
/// the ledger holds beyond the earlier extracts and is allowed only after the period was reopened and locked again. The target system's answer is recorded as an acknowledgement;
/// a rejected extract is replaced by a new one. A target whose layout is not verified is refused in Production.
/// </summary>
internal sealed class GlExtractService(FinanceDbContext db, FinanceOpsReader trialBalance, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IHostEnvironment environment)
{
    private const string AllBooks = "*";
    private static readonly DomainError NoEntity = DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity is not served by this stamp.");
    private static readonly DomainError NotFound = DomainError.Of(ModuleCode.FIN, "NOT-FOUND", "There is no such GL extract.");

    public async Task<Result<GLExtractGenerateResponse>> GenerateAsync(string period, string target, string? book, CancellationToken cancellationToken)
    {
        if (Validate(period, target, book) is { } invalid)
        {
            return invalid;
        }

        if (ResolveEntity() is not { } legalEntity)
        {
            return NoEntity;
        }

        var (periodRow, error) = await LockedPeriodAsync(legalEntity, period, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        if (LegalGate(target) is { } refused)
        {
            return refused;
        }

        var key = book ?? AllBooks;
        var series = await SeriesAsync(legalEntity, period, target, key, cancellationToken).ConfigureAwait(false);
        var live = series.FirstOrDefault(e => e.Kind == "INITIAL" && e.Status != "REJECTED");
        if (live is not null)
        {
            // Generate is idempotent: the extract of the period and target is returned again, never made twice.
            return new GLExtractGenerateResponse { Extract = ToView(live, withContent: true), Status = ToStatus(live.Status) };
        }

        var tb = await trialBalance.TrialBalanceAsync(legalEntity, period, book, cancellationToken).ConfigureAwait(false);
        var lines = tb.Balances.Select(b => new GlLine(b.Book, b.Account, Parse(b.Debit), Parse(b.Credit))).Where(l => l.Debit != 0m || l.Credit != 0m).ToList();
        if (lines.Count == 0)
        {
            return DomainError.Of(ModuleCode.FIN, "EXTRACT-STATE", $"Period {period} has no postings to extract.");
        }

        var row = Add(legalEntity, periodRow!, target, key, series.Count == 0 ? 1 : series.Max(e => e.SequenceNo) + 1, "INITIAL", tb.Currency, lines, null);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new GLExtractGenerateResponse { Extract = ToView(row, withContent: true), Status = ToStatus(row.Status) };
    }

    public async Task<Result<GLExtractCorrectiveResponse>> CorrectiveAsync(string period, string target, string? book, string reason, CancellationToken cancellationToken)
    {
        if (Validate(period, target, book) is { } invalid)
        {
            return invalid;
        }

        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "A reason of at most 1000 characters is required.");
        }

        if (ResolveEntity() is not { } legalEntity)
        {
            return NoEntity;
        }

        var (periodRow, error) = await LockedPeriodAsync(legalEntity, period, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        if (LegalGate(target) is { } refused)
        {
            return refused;
        }

        var key = book ?? AllBooks;
        var series = await SeriesAsync(legalEntity, period, target, key, cancellationToken).ConfigureAwait(false);
        var live = series.Where(e => e.Status != "REJECTED").ToList();
        if (!live.Any(e => e.Kind == "INITIAL"))
        {
            return DomainError.Of(ModuleCode.FIN, "EXTRACT-STATE", "There is no extract of this period and target to correct; generate it first.");
        }

        if (live.Max(e => e.LockCount) >= periodRow!.LockCount)
        {
            return DomainError.Of(ModuleCode.FIN, "EXTRACT-STATE", $"Period {period} was not reopened since its last extract; a corrective extract follows a reopen and a new lock.");
        }

        // What the earlier extracts carried, net per book and account; the corrective extract is the rest.
        var ids = live.Select(e => e.ExtractId).ToList();
        var carried = (await db.GlExtractLines.AsNoTracking().Where(l => ids.Contains(l.ExtractId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .GroupBy(l => (l.Book, l.AccountCode)).ToDictionary(g => g.Key, g => g.Sum(l => l.Debit - l.Credit));
        var tb = await trialBalance.TrialBalanceAsync(legalEntity, period, book, cancellationToken).ConfigureAwait(false);
        var now = tb.Balances.ToDictionary(b => (b.Book, b.Account), b => Parse(b.Debit) - Parse(b.Credit));
        var lines = new List<GlLine>();
        foreach (var k in now.Keys.Union(carried.Keys))
        {
            var delta = Reconciliation.Money(now.GetValueOrDefault(k) - carried.GetValueOrDefault(k));
            if (delta != 0m)
            {
                lines.Add(new GlLine(k.Item1, k.Item2, delta > 0m ? delta : 0m, delta < 0m ? -delta : 0m));
            }
        }

        if (lines.Count == 0)
        {
            return DomainError.Of(ModuleCode.FIN, "EXTRACT-STATE", $"The ledger of period {period} equals what the earlier extracts carried; there is nothing to correct.");
        }

        var row = Add(legalEntity, periodRow, target, key, series.Max(e => e.SequenceNo) + 1, "CORRECTIVE", tb.Currency, lines, reason.Trim());
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new GLExtractCorrectiveResponse { Extract = ToView(row, withContent: true), Status = GLExtractCorrectiveResponse.StatusValue.Generated };
    }

    public async Task<Result<GLExtractReplayResponse>> ReplayAsync(Guid extractId, CancellationToken cancellationToken)
    {
        if (await FindAsync(extractId, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return NotFound;
        }

        return new GLExtractReplayResponse { Extract = ToView(row, withContent: true), Status = ToReplayStatus(row.Status) };
    }

    public async Task<Result<GLExtractAcknowledgeResponse>> AcknowledgeAsync(Guid extractId, bool accepted, string? reference, string? message, CancellationToken cancellationToken)
    {
        reference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        message = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        if ((accepted && reference is null) || reference?.Length > 200 || message?.Length > 1000)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "An accepted extract needs the target system's reference (at most 200 characters); the message has at most 1000.");
        }

        if (await FindAsync(extractId, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return NotFound;
        }

        var outcome = accepted ? "ACKNOWLEDGED" : "REJECTED";
        if (row.Status == outcome && row.AckReference == reference)
        {
            return ToAck(row);
        }

        if (row.Status != "GENERATED")
        {
            return DomainError.Of(ModuleCode.FIN, "EXTRACT-STATE", $"The extract is {row.Status}; only a generated extract is acknowledged.");
        }

        row.Status = outcome;
        row.AckReference = reference;
        row.AckMessage = message;
        row.AckedBy = context.Actor.Id;
        row.AckedAt = clock.Now;
        row.RecordVersion++;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ToAck(row);
    }

    public async Task<Result<GLExtractListPage>> ListAsync(string? period, string? target, string? status, string? cursor, int limit, CancellationToken cancellationToken)
    {
        if ((period is not null && !PeriodClose.IsPeriodCode(period)) || (target is not null && GlTargets.LegalStatusOf(target) is null)
            || (status is not null && status is not ("GENERATED" or "ACKNOWLEDGED" or "REJECTED")))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "period must be yyyy-MM, target a known target and status GENERATED, ACKNOWLEDGED or REJECTED.");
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

        if (ResolveEntity() is not { } legalEntity)
        {
            return new GLExtractListPage { Items = [], NextCursor = null, Limit = limit };
        }

        var query = db.GlExtracts.AsNoTracking().Where(r => r.LegalEntityId == legalEntity.Value);
        if (period is not null)
        {
            query = query.Where(r => r.PeriodCode == period);
        }

        if (target is not null)
        {
            query = query.Where(r => r.Target == target);
        }

        if (status is not null)
        {
            query = query.Where(r => r.Status == status);
        }

        if (before is { } id)
        {
            query = query.Where(r => r.ExtractId.CompareTo(id) < 0);
        }

        var rows = await query.OrderByDescending(r => r.ExtractId).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var page = rows.Take(limit).ToList();
        return new GLExtractListPage { Items = [.. page.Select(r => ToView(r, withContent: false))], NextCursor = rows.Count > limit ? page[^1].ExtractId.ToString("D") : null, Limit = limit };
    }

    private GlExtractRow Add(LegalEntityId legalEntity, FinancialPeriodRow period, string target, string book, int sequence, string kind, string currency, List<GlLine> lines, string? reason)
    {
        var content = GlExtractBuilder.Build(target, period.PeriodCode, kind, sequence, currency, lines);
        var row = new GlExtractRow
        {
            ExtractId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity.Value,
            PeriodCode = period.PeriodCode,
            Target = target,
            Book = book,
            SequenceNo = sequence,
            Kind = kind,
            Status = "GENERATED",
            Currency = currency,
            LineCount = lines.Count,
            TotalDebit = lines.Sum(l => l.Debit),
            TotalCredit = lines.Sum(l => l.Credit),
            FileName = GlExtractBuilder.FileName(target, period.PeriodCode, kind, sequence),
            ContentType = GlTargets.ContentTypeOf(target),
            Sha256 = GlExtractBuilder.Hash(content),
            Content = content,
            LegalStatus = GlTargets.LegalStatusOf(target)!,
            Reason = reason,
            LockCount = period.LockCount,
            GeneratedBy = context.Actor.Id,
            GeneratedAt = clock.Now,
        };
        db.GlExtracts.Add(row);
        var no = 0;
        foreach (var l in lines.OrderBy(l => l.Book, StringComparer.Ordinal).ThenBy(l => l.Account, StringComparer.Ordinal))
        {
            db.GlExtractLines.Add(new GlExtractLineRow { ExtractId = row.ExtractId, LineNo = ++no, Book = l.Book, AccountCode = l.Account, Debit = l.Debit, Credit = l.Credit });
        }

        return row;
    }

    private async Task<(FinancialPeriodRow? Row, DomainError? Error)> LockedPeriodAsync(LegalEntityId legalEntity, string period, CancellationToken cancellationToken)
    {
        var row = await db.Periods.AsNoTracking().SingleOrDefaultAsync(p => p.LegalEntityId == legalEntity.Value && p.PeriodCode == period, cancellationToken).ConfigureAwait(false);
        return row?.Status == PeriodClose.Locked
            ? (row, null)
            : (null, DomainError.Of(ModuleCode.FIN, "EXTRACT-STATE", $"Period {period} is {row?.Status ?? PeriodClose.Open}; extracts are made from a locked period only."));
    }

    private DomainError? LegalGate(string target) =>
        GlTargets.LegalStatusOf(target) != GlTargets.NotExternal && environment.IsProduction()
            ? DomainError.Of(ModuleCode.FIN, "SPI-UNBOUND", $"The layout of target {target} is not verified (legal status Unverified); Production refuses it until it is.")
            : null;

    private static DomainError? Validate(string? period, string? target, string? book) =>
        !PeriodClose.IsPeriodCode(period) || target is null || GlTargets.LegalStatusOf(target) is null || (book is not null && book.Length is 0 or > 32)
            ? DomainError.Of(ModuleCode.FIN, "VALIDATION", "period must be yyyy-MM, target a known target (SUMMARY_CSV, ERP_JOURNAL_V1) and book at most 32 characters.")
            : null;

    private Task<List<GlExtractRow>> SeriesAsync(LegalEntityId legalEntity, string period, string target, string book, CancellationToken cancellationToken) =>
        db.GlExtracts.AsNoTracking().Where(r => r.LegalEntityId == legalEntity.Value && r.PeriodCode == period && r.Target == target && r.Book == book)
            .OrderBy(r => r.SequenceNo).ToListAsync(cancellationToken);

    private async Task<GlExtractRow?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        if (ResolveEntity() is not { } legalEntity)
        {
            return null;
        }

        return await db.GlExtracts.SingleOrDefaultAsync(r => r.ExtractId == id && r.LegalEntityId == legalEntity.Value, cancellationToken).ConfigureAwait(false);
    }

    private static decimal Parse(string amount) => decimal.Parse(amount, NumberStyles.Number, CultureInfo.InvariantCulture);

    private static GLExtractAcknowledgeResponse ToAck(GlExtractRow row) =>
        new() { Extract = ToView(row, withContent: false), Status = row.Status == "ACKNOWLEDGED" ? GLExtractAcknowledgeResponse.StatusValue.Acknowledged : GLExtractAcknowledgeResponse.StatusValue.Rejected };

    private static GLExtractGenerateResponse.StatusValue ToStatus(string status) => status switch
    {
        "ACKNOWLEDGED" => GLExtractGenerateResponse.StatusValue.Acknowledged,
        "REJECTED" => GLExtractGenerateResponse.StatusValue.Rejected,
        _ => GLExtractGenerateResponse.StatusValue.Generated,
    };

    private static GLExtractReplayResponse.StatusValue ToReplayStatus(string status) => status switch
    {
        "ACKNOWLEDGED" => GLExtractReplayResponse.StatusValue.Acknowledged,
        "REJECTED" => GLExtractReplayResponse.StatusValue.Rejected,
        _ => GLExtractReplayResponse.StatusValue.Generated,
    };

    private static GLExtractView ToView(GlExtractRow r, bool withContent) => new()
    {
        ExtractId = r.ExtractId,
        Period = r.PeriodCode,
        Target = r.Target == GlTargets.ErpJournalV1 ? GLExtractView.TargetValue.ErpJournalV1 : GLExtractView.TargetValue.SummaryCsv,
        Book = r.Book == AllBooks ? null : r.Book,
        Sequence = r.SequenceNo,
        Kind = r.Kind == "CORRECTIVE" ? GLExtractView.KindValue.Corrective : GLExtractView.KindValue.Initial,
        Status = r.Status switch
        {
            "ACKNOWLEDGED" => GLExtractView.StatusValue.Acknowledged,
            "REJECTED" => GLExtractView.StatusValue.Rejected,
            _ => GLExtractView.StatusValue.Generated,
        },
        Currency = r.Currency.Trim(),
        LineCount = r.LineCount,
        TotalDebit = Reconciliation.Text(r.TotalDebit),
        TotalCredit = Reconciliation.Text(r.TotalCredit),
        FileName = r.FileName,
        ContentType = r.ContentType,
        Sha256 = r.Sha256,
        LegalStatus = r.LegalStatus == GlTargets.Unverified ? GLExtractView.LegalStatusValue.Unverified : GLExtractView.LegalStatusValue.NotExternal,
        Reason = r.Reason,
        GeneratedAt = r.GeneratedAt,
        GeneratedBy = r.GeneratedBy,
        AckReference = r.AckReference,
        AckMessage = r.AckMessage,
        AckedAt = r.AckedAt,
        AckedBy = r.AckedBy,
        Content = withContent ? Encoding.UTF8.GetString(r.Content) : null,
    };

    private LegalEntityId? ResolveEntity()
    {
        if (context.LegalEntity is not { } code)
        {
            return null;
        }

        try
        {
            return legalEntities.Resolve(code);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// <c>fin.GroupPack.export</c> (BO-FIN-13, REQ-FIN-006, -210): the trial balance of a LOCKED period translated line by line into a presentation currency (USD by default) at a
/// rate the caller states, with a summary that reports the translation difference. Nothing is stored; the same period and rate give the same bytes.
/// </summary>
internal sealed class GroupPackService(FinanceDbContext db, FinanceOpsReader trialBalance, FxRateSource fxRates, RequestContext context, ILegalEntityDirectory legalEntities, IHostEnvironment environment)
{
    public async Task<Result<GroupPackExportResponse>> ExportAsync(GroupPackExportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var currency = string.IsNullOrWhiteSpace(request.Currency) ? "USD" : request.Currency.Trim().ToUpperInvariant();
        var rate = 0m;
        if (!PeriodClose.IsPeriodCode(request.Period) || currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper) || (request.Book is not null && request.Book.Length is 0 or > 32)
            || (request.Rate is not null && !TryRate(request.Rate, out rate)))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "period must be yyyy-MM, currency three capital letters, rate (when given) a positive decimal with at most 8 places and book at most 32 characters.");
        }

        if (context.LegalEntity is not { } code)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity is not served by this stamp.");
        }

        if (request.Entity is not null && !string.Equals(request.Entity, code.Value, StringComparison.Ordinal))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "entity must be the legal entity of the caller.");
        }

        LegalEntityId legalEntity;
        try
        {
            legalEntity = legalEntities.Resolve(code);
        }
        catch (InvalidOperationException)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity is not served by this stamp.");
        }

        var status = await db.Periods.AsNoTracking().Where(p => p.LegalEntityId == legalEntity.Value && p.PeriodCode == request.Period).Select(p => p.Status).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (status != PeriodClose.Locked)
        {
            return DomainError.Of(ModuleCode.FIN, "EXTRACT-STATE", $"Period {request.Period} is {status ?? PeriodClose.Open}; the group pack is made from a locked period only.");
        }

        var tb = await trialBalance.TrialBalanceAsync(legalEntity, request.Period, request.Book, cancellationToken).ConfigureAwait(false);
        var functional = tb.Currency.Trim();

        // A rate the caller states is not a published period-end rate, so the pack is Unverified; without one the stored group month-end rate of the period end is used (BO-FIN-12).
        var legalStatus = GroupPackExportResponse.LegalStatusValue.Unverified;
        if (request.Rate is null)
        {
            var policy = await fxRates.PolicyAsync("group-reporting", cancellationToken).ConfigureAwait(false);
            var end = DateOnly.ParseExact(request.Period + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).AddMonths(1).AddDays(-1);
            var stored = functional == currency ? null : await fxRates.FindAsync(legalEntity, functional, currency, policy.RateType, end, policy.MaxAgeDays, cancellationToken).ConfigureAwait(false);
            if (stored is null)
            {
                return DomainError.Of(ModuleCode.FIN, "RATE-MISSING", $"No {policy.RateType} rate {functional}/{currency} within {policy.MaxAgeDays} days up to {end:yyyy-MM-dd}; record one with fin.Fx.recordRate or state the rate.");
            }

            rate = stored.Rate;
            legalStatus = stored.LegalStatus == "Settled" ? GroupPackExportResponse.LegalStatusValue.Settled : GroupPackExportResponse.LegalStatusValue.Unverified;
        }

        if (legalStatus == GroupPackExportResponse.LegalStatusValue.Unverified && environment.IsProduction())
        {
            return DomainError.Of(ModuleCode.FIN, "SPI-UNBOUND", "The translation rate is not from a verified FX source (legal status Unverified); Production refuses the group pack until it is.");
        }

        var rateText = rate.ToString("0.########", CultureInfo.InvariantCulture);
        var csv = new StringBuilder();
        csv.Append("book,account,name,debit_").Append(functional).Append(",credit_").Append(functional).Append(",debit_").Append(currency).Append(",credit_").Append(currency).Append('\n');
        decimal debit = 0m, credit = 0m, tDebit = 0m, tCredit = 0m;
        foreach (var b in tb.Balances.OrderBy(b => b.Book, StringComparer.Ordinal).ThenBy(b => b.Account, StringComparer.Ordinal))
        {
            var d = decimal.Parse(b.Debit, NumberStyles.Number, CultureInfo.InvariantCulture);
            var c = decimal.Parse(b.Credit, NumberStyles.Number, CultureInfo.InvariantCulture);
            var td = Reconciliation.Money(d * rate);
            var tc = Reconciliation.Money(c * rate);
            debit += d;
            credit += c;
            tDebit += td;
            tCredit += tc;
            csv.Append(GlExtractBuilder.Field(b.Book, ',')).Append(',').Append(GlExtractBuilder.Field(b.Account, ',')).Append(',').Append(GlExtractBuilder.Field(b.NameEn, ',')).Append(',')
                .Append(Reconciliation.Text(d)).Append(',').Append(Reconciliation.Text(c)).Append(',').Append(Reconciliation.Text(td)).Append(',').Append(Reconciliation.Text(tc)).Append('\n');
        }

        var difference = Reconciliation.Money(tDebit - tCredit);
        var summary = new StringBuilder();
        summary.Append("key,value\n")
            .Append("period,").Append(request.Period).Append('\n')
            .Append("book,").Append(GlExtractBuilder.Field(request.Book ?? "*", ',')).Append('\n')
            .Append("functional_currency,").Append(functional).Append('\n')
            .Append("presentation_currency,").Append(currency).Append('\n')
            .Append("rate,").Append(rateText).Append('\n')
            .Append("total_debit_functional,").Append(Reconciliation.Text(debit)).Append('\n')
            .Append("total_credit_functional,").Append(Reconciliation.Text(credit)).Append('\n')
            .Append("total_debit_presentation,").Append(Reconciliation.Text(tDebit)).Append('\n')
            .Append("total_credit_presentation,").Append(Reconciliation.Text(tCredit)).Append('\n')
            .Append("translation_difference,").Append(Reconciliation.Text(difference)).Append('\n');
        return new GroupPackExportResponse
        {
            Period = request.Period,
            FunctionalCurrency = functional,
            PresentationCurrency = currency,
            Rate = rateText,
            TranslationDifference = Reconciliation.Text(difference),
            LegalStatus = legalStatus,
            Files =
            [
                File($"trial-balance-{request.Period}-{currency}.csv", csv.ToString()),
                File($"translation-summary-{request.Period}-{currency}.csv", summary.ToString()),
            ],
        };
    }

    private static GroupPackFileView File(string name, string content)
    {
        var bytes = new UTF8Encoding(false).GetBytes(content);
        return new GroupPackFileView { Name = name, ContentType = "text/csv; charset=utf-8", Sha256 = GlExtractBuilder.Hash(bytes), Content = content };
    }

    private static bool TryRate(string? text, out decimal rate)
    {
        rate = 0m;
        if (text is null || text.Length > 24 || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out rate) || rate <= 0m)
        {
            return false;
        }

        var dot = text.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 || text.Length - dot - 1 <= 8;
    }
}
