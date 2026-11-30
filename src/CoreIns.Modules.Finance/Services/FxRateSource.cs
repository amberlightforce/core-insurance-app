using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Persistence;
using CoreIns.Modules.Market.Contracts;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.Services;

/// <summary>What the MKT currency rule says about a purpose: the rate type to read, how old a rate may be at the period end, and the group (presentation) currency.</summary>
internal sealed record FxPolicy(string RateType, int MaxAgeDays, string GroupCurrency);

/// <summary>
/// The FX rates FIN reads (BO-FIN-12): <c>fin.fx_rate</c>, recorded through <c>fin.Fx.recordRate</c> until the platform feed (BO-PLT-08) exists, and the MKT currency rule
/// (<c>mkt.Currency.rule</c>) that names the rate type per purpose and the missing-rate policy (the latest rate within a number of days, otherwise the run fails).
/// </summary>
internal sealed class FxRateSource(FinanceDbContext db, IMarketCurrencyService market, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
{
    public const string Spot = "SPOT";
    public const string GroupMonthEnd = "GROUP_MONTH_END";
    public const string Reference = "REFERENCE";

    private static readonly DomainError NoEntity = DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity is not served by this stamp.");

    /// <summary>The policy of a purpose (<c>revaluation</c>, <c>group-reporting</c>); fixed defaults when MKT cannot answer, so a run never silently picks another rate type.</summary>
    public async Task<FxPolicy> PolicyAsync(string purpose, CancellationToken cancellationToken)
    {
        var fallbackType = purpose == "group-reporting" ? GroupMonthEnd : Spot;
        try
        {
            var response = await market.RuleAsync(context.LegalEntity?.Value, purpose, cancellationToken).ConfigureAwait(false);
            var rule = response.Rule ?? throw new InvalidOperationException("The currency rule is empty.");
            var rateType = rule.TryGetProperty("rateType", out var rt) && rt.ValueKind == JsonValueKind.String ? rt.GetString() ?? fallbackType : fallbackType;
            var maxAge = rule.TryGetProperty("missingRate", out var mr) && mr.TryGetProperty("maxAgeDays", out var age) && age.TryGetInt32(out var days) ? days : 3;
            var group = rule.TryGetProperty("roles", out var roles) && roles.TryGetProperty("group", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() ?? "USD" : "USD";
            return new FxPolicy(rateType is Spot or GroupMonthEnd or Reference ? rateType : fallbackType, Math.Clamp(maxAge, 0, 31), group);
        }
        catch (Exception ex) when (ex is DomainException or InvalidOperationException or JsonException)
        {
            return new FxPolicy(fallbackType, 3, "USD");
        }
    }

    /// <summary>The newest stored rate of the pair and type dated on or before <paramref name="asOf"/> and at most <paramref name="maxAgeDays"/> days earlier; null when there is none.</summary>
    public Task<FxRateRow?> FindAsync(LegalEntityId legalEntity, string baseCurrency, string quoteCurrency, string rateType, DateOnly asOf, int maxAgeDays, CancellationToken cancellationToken)
    {
        var from = asOf.AddDays(-maxAgeDays);
        return db.FxRates.AsNoTracking()
            .Where(r => r.LegalEntityId == legalEntity.Value && r.BaseCurrency == baseCurrency && r.QuoteCurrency == quoteCurrency && r.RateType == rateType && r.RateDate <= asOf && r.RateDate >= from)
            .OrderByDescending(r => r.RateDate)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Result<FxRecordRateResponse>> RecordAsync(FxRecordRateRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsCurrency(request.BaseCurrency) || !IsCurrency(request.QuoteCurrency) || request.BaseCurrency == request.QuoteCurrency
            || !DateOnly.TryParseExact(request.RateDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || !TryRate(request.Rate, out var rate) || string.IsNullOrWhiteSpace(request.Source) || request.Source.Length > 100)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "baseCurrency and quoteCurrency must be two different three-letter capital codes, rateDate yyyy-MM-dd, rate a positive decimal with at most 8 places and source 1..100 characters.");
        }

        if (clock.Now.ToBusinessDate(TimeZoneInfo.Utc).Value < date)
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "rateDate must not be in the future.");
        }

        if (Entity() is not { } legalEntity)
        {
            return NoEntity;
        }

        var rateType = request.RateType switch
        {
            FxRecordRateRequest.RateTypeValue.GroupMonthEnd => GroupMonthEnd,
            FxRecordRateRequest.RateTypeValue.Reference => Reference,
            _ => Spot,
        };
        var exists = await db.FxRates.AsNoTracking().AnyAsync(
            r => r.LegalEntityId == legalEntity.Value && r.BaseCurrency == request.BaseCurrency && r.QuoteCurrency == request.QuoteCurrency && r.RateType == rateType && r.RateDate == date, cancellationToken).ConfigureAwait(false);
        if (exists)
        {
            return DomainError.Of(ModuleCode.FIN, "STATE", $"A {rateType} rate for {request.BaseCurrency}/{request.QuoteCurrency} on {request.RateDate} is already recorded; record a corrected rate on a later date.");
        }

        var row = new FxRateRow
        {
            RateId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity.Value,
            BaseCurrency = request.BaseCurrency,
            QuoteCurrency = request.QuoteCurrency,
            RateDate = date,
            Rate = rate,
            RateType = rateType,
            Source = request.Source.Trim(),
            LegalStatus = request.LegalStatus == FxRecordRateRequest.LegalStatusValue.Settled ? "Settled" : "Unverified",
            RecordedBy = context.Actor.Id,
            RecordedAt = clock.Now,
        };
        db.FxRates.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new FxRecordRateResponse { Rate = ToView(row) };
    }

    public async Task<Result<FxRatesPage>> ListAsync(string? baseCurrency, string? rateType, string? cursor, int limit, CancellationToken cancellationToken)
    {
        if ((baseCurrency is not null && !IsCurrency(baseCurrency)) || (rateType is not null && rateType is not (Spot or GroupMonthEnd or Reference)))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "baseCurrency must be a three-letter capital code and rateType SPOT, GROUP_MONTH_END or REFERENCE.");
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

        if (Entity() is not { } legalEntity)
        {
            return new FxRatesPage { Items = [], NextCursor = null, Limit = limit };
        }

        var query = db.FxRates.AsNoTracking().Where(r => r.LegalEntityId == legalEntity.Value);
        if (baseCurrency is not null)
        {
            query = query.Where(r => r.BaseCurrency == baseCurrency);
        }

        if (rateType is not null)
        {
            query = query.Where(r => r.RateType == rateType);
        }

        if (before is { } id)
        {
            query = query.Where(r => r.RateId.CompareTo(id) < 0);
        }

        var rows = await query.OrderByDescending(r => r.RateId).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var page = rows.Take(limit).ToList();
        return new FxRatesPage { Items = [.. page.Select(ToView)], NextCursor = rows.Count > limit ? page[^1].RateId.ToString("D") : null, Limit = limit };
    }

    public static FxRateView ToView(FxRateRow r) => new()
    {
        RateId = r.RateId,
        BaseCurrency = r.BaseCurrency.Trim(),
        QuoteCurrency = r.QuoteCurrency.Trim(),
        RateDate = r.RateDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Rate = r.Rate.ToString("0.########", CultureInfo.InvariantCulture),
        RateType = r.RateType switch
        {
            GroupMonthEnd => FxRateView.RateTypeValue.GroupMonthEnd,
            Reference => FxRateView.RateTypeValue.Reference,
            _ => FxRateView.RateTypeValue.Spot,
        },
        Source = r.Source,
        LegalStatus = r.LegalStatus == "Settled" ? FxRateView.LegalStatusValue.Settled : FxRateView.LegalStatusValue.Unverified,
    };

    public static bool IsCurrency(string? code) => code is { Length: 3 } && code.All(char.IsAsciiLetterUpper);

    public static bool TryRate(string? text, out decimal rate)
    {
        rate = 0m;
        if (text is null || text.Length > 24 || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out rate) || rate <= 0m)
        {
            return false;
        }

        var dot = text.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 || text.Length - dot - 1 <= 8;
    }

    private LegalEntityId? Entity()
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
