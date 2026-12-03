using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Data.Contracts.Api;
using CoreIns.Modules.Data.Persistence;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Data.Services;

/// <summary>
/// Accumulation views over the conformed policy-term fact (BO-DAT-08): in-force sum insured by postcode area and product at
/// (validAt, knownAt), the event footprint over given areas with the claims reserved against them, and a month-end trend. The
/// risk location is the coarse postcode area carried by the policy events (MKT RiskLocation is not built yet); terms without
/// one fall in the area <c>UNKNOWN</c>. TODO(hardening): peril and hazard-scheme zones, polygon footprints, net-of-reinsurance
/// (REQ-DAT-181), term expiry (the fact has no end date: only cancel/lapse close a term), paging of the snapshot.
/// </summary>
internal sealed class AccumulationReader(DataDbContext db, IClock clock, AnalyticsReader analytics)
{
    private const int MaxGroups = 1000;
    private const int MaxMonths = 36;
    private const int MaxAreas = 50;
    public const string UnknownArea = "UNKNOWN";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class GroupLine
    {
        public string Area { get; set; } = string.Empty;

        public string ProductCode { get; set; } = string.Empty;

        public string Currency { get; set; } = string.Empty;

        public long Policies { get; set; }

        public decimal SumInsured { get; set; }
    }

    private sealed class ClaimLine
    {
        public long Claims { get; set; }

        public decimal Reserve { get; set; }
    }

    private static DomainError Invalid(string text) => DomainError.Of(ModuleCode.DAT, PlatformErrors.Validation, text);

    private bool TryAsAt(string? validAt, string? knownAt, out DateTime valid, out DateTime known)
    {
        if (!analytics.TryInstants(validAt, knownAt, out valid, out known))
        {
            return false;
        }

        return known <= clock.Now.ToUtcDateTime(); // no future record time from any input
    }

    private static bool ValidProduct(string? product) => product is null || (product.Length is >= 1 and <= 64);

    private static bool ValidArea(string? area, int min) => area is not null && area.Length >= min && area.Length <= 6 && area.All(c => char.IsAsciiLetterOrDigit(c) && !char.IsAsciiLetterLower(c));

    // ---- snapshot ----------------------------------------------------------------------------------------------------------

    public async Task<Result<AccumulationSnapshotResponse>> SnapshotAsync(string legalEntity, string? validAt, string? knownAt, string? productCode, string? area, CancellationToken ct)
    {
        if (!TryAsAt(validAt, knownAt, out var valid, out var known) || !ValidProduct(productCode) || (area is not null && !ValidArea(area, 1)))
        {
            return Invalid("validAt/knownAt must be dates or instants (knownAt not in the future), productCode up to 64 characters, area 1 to 6 upper-case letters or digits.");
        }

        var rows = await GroupsAsync(legalEntity, valid, known, productCode, area, null, MaxGroups + 1, ct).ConfigureAwait(false);
        var truncated = rows.Count > MaxGroups;
        var page = rows.Take(MaxGroups).ToList();
        return new AccumulationSnapshotResponse
        {
            Aggregates = [.. page.Select(ToItem<AccumulationSnapshotResponse.AggregateItem>)],
            As = new AccumulationSnapshotResponse.AsDetail { ValidAt = Instant.FromUtcDateTime(valid), KnownAt = Instant.FromUtcDateTime(known) },
            SnapshotHash = Sha256Hash.ComputeUtf8(JsonSerializer.Serialize(page.Select(r => new { r.Area, r.ProductCode, r.Currency, r.Policies, r.SumInsured }), Json)),
            Truncated = truncated ? true : null,
        };
    }

    // ---- footprint ---------------------------------------------------------------------------------------------------------

    public async Task<Result<AccumulationFootprintResponse>> FootprintAsync(string legalEntity, string? validAt, string? knownAt, string? productCode, string? areas, CancellationToken ct)
    {
        var list = (areas ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();
        if (!TryAsAt(validAt, knownAt, out var valid, out var known) || !ValidProduct(productCode)
            || list.Count is 0 or > MaxAreas || list.Any(a => !ValidArea(a, 1)))
        {
            return Invalid("areas must list 1 to 50 postcode areas (upper-case letters or digits, up to 6 characters); validAt/knownAt must be dates or instants (knownAt not in the future).");
        }

        var rows = await GroupsAsync(legalEntity, valid, known, productCode, null, list, MaxGroups, ct).ConfigureAwait(false);

        // Claims reserved against the exposed terms, as known at knownAt and booked up to now ("reported to date").
        var parameters = new List<object> { legalEntity, clock.Now.ToUtcDateTime(), known, list.ToArray(), valid };
        var productSql = string.Empty;
        if (productCode is not null)
        {
            productSql = " AND f.product_code = {5}";
            parameters.Add(productCode);
        }

        var sql = $$"""
            SELECT COUNT(DISTINCT c.claim_id)::bigint AS "Claims", COALESCE(SUM(c.amount), 0)::numeric AS "Reserve"
            FROM rpt_conformed.fact_claim_movement c
            WHERE c.legal_entity = {0} AND c.valid_from <= {1} AND c.recorded_from <= {2} AND (c.recorded_to IS NULL OR c.recorded_to > {2})
              AND c.movement_type = 'RESERVE_CHANGE' AND c.policy_term_id IN (
                SELECT f.term_id FROM rpt_conformed.fact_policy_term f
                WHERE f.legal_entity = {0} AND f.valid_from <= {4} AND (f.valid_to IS NULL OR f.valid_to > {4})
                  AND f.recorded_from <= {2} AND (f.recorded_to IS NULL OR f.recorded_to > {2})
                  AND f.status = 'IN_FORCE' AND f.postcode_area = ANY({3}){{productSql}})
            """;
        var claims = (await db.Database.SqlQueryRaw<ClaimLine>(sql, [.. parameters]).ToListAsync(ct).ConfigureAwait(false)).Single();

        return new AccumulationFootprintResponse
        {
            Areas = list,
            Aggregates = [.. rows.Select(ToItem<AccumulationFootprintResponse.AggregateItem>)],
            As = new AccumulationFootprintResponse.AsDetail { ValidAt = Instant.FromUtcDateTime(valid), KnownAt = Instant.FromUtcDateTime(known) },
            Claims = new AccumulationFootprintResponse.ClaimsDetail
            {
                ReportedClaims = (int)claims.Claims,
                Currency = Currency.FromCode(AnalyticsReader.ReportingCurrency), // TODO(hardening): group claims by currency
                NetReserve = claims.Reserve,
            },
        };
    }

    // ---- trend -------------------------------------------------------------------------------------------------------------

    public async Task<Result<AccumulationTrendResponse>> TrendAsync(string legalEntity, string? knownAt, string? productCode, string? area, string? from, string? to, CancellationToken ct)
    {
        if (!TryAsAt(null, knownAt, out _, out var known) || !ValidProduct(productCode) || (area is not null && !ValidArea(area, 1)))
        {
            return Invalid("knownAt must be a date or instant (not in the future), productCode up to 64 characters, area 1 to 6 upper-case letters or digits.");
        }

        var now = clock.Now.ToUtcDateTime();
        var last = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        if (to is not null && !TryMonth(to, out last))
        {
            return Invalid("to must be a month YYYY-MM.");
        }

        var first = last.AddMonths(-11);
        if (from is not null && !TryMonth(from, out first))
        {
            return Invalid("from must be a month YYYY-MM.");
        }

        var months = ((last.Year - first.Year) * 12) + last.Month - first.Month + 1;
        if (months is < 1 or > MaxMonths)
        {
            return Invalid($"from..to must span 1 to {MaxMonths} months.");
        }

        var items = new List<AccumulationTrendResponse.AggregateItem>();
        for (var i = 0; i < months; i++)
        {
            var start = first.AddMonths(i);
            var end = start.AddMonths(1).AddTicks(-10); // the month's last microsecond
            var rows = await GroupsAsync(legalEntity, end, known, productCode, area, null, MaxGroups, ct).ConfigureAwait(false);
            foreach (var r in rows)
            {
                items.Add(new AccumulationTrendResponse.AggregateItem
                {
                    Month = start.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    Area = r.Area,
                    Currency = Currency.FromCode(r.Currency),
                    Policies = (int)r.Policies,
                    SumInsured = r.SumInsured,
                });
            }
        }

        return new AccumulationTrendResponse
        {
            Aggregates = items,
            As = new AccumulationTrendResponse.AsDetail { KnownAt = Instant.FromUtcDateTime(known) },
        };
    }

    private static bool TryMonth(string text, out DateTime start)
    {
        var ok = DateTime.TryParseExact(text, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed);
        start = ok ? new DateTime(parsed.Year, parsed.Month, 1, 0, 0, 0, DateTimeKind.Utc) : default;
        return ok;
    }

    // ---- shared ------------------------------------------------------------------------------------------------------------

    private static T ToItem<T>(GroupLine r)
        where T : class
    {
        object item = typeof(T) == typeof(AccumulationSnapshotResponse.AggregateItem)
            ? new AccumulationSnapshotResponse.AggregateItem { Area = r.Area, ProductCode = r.ProductCode, Currency = Currency.FromCode(r.Currency), Policies = (int)r.Policies, SumInsured = r.SumInsured }
            : new AccumulationFootprintResponse.AggregateItem { Area = r.Area, ProductCode = r.ProductCode, Currency = Currency.FromCode(r.Currency), Policies = (int)r.Policies, SumInsured = r.SumInsured };
        return (T)item;
    }

    private async Task<List<GroupLine>> GroupsAsync(string legalEntity, DateTime valid, DateTime known, string? product, string? areaPrefix, List<string>? areas, int take, CancellationToken ct)
    {
        var args = AnalyticsReader.Args(legalEntity, valid, known, product, null, null);
        var values = new List<object>(args.Values);
        var extra = string.Empty;
        if (areaPrefix is not null)
        {
            extra += $" AND postcode_area LIKE {{{values.Count}}}";
            values.Add(areaPrefix + "%"); // areas are validated upper-case letters/digits: no wildcard characters
        }

        if (areas is not null)
        {
            extra += $" AND postcode_area = ANY({{{values.Count}}})";
            values.Add(areas.ToArray());
        }

        var sql = $"""
            SELECT COALESCE(postcode_area, '{UnknownArea}') AS "Area", product_code AS "ProductCode",
                   COALESCE(sum_insured_currency, '{AnalyticsReader.ReportingCurrency}') AS "Currency",
                   COUNT(DISTINCT term_id)::bigint AS "Policies", COALESCE(SUM(sum_insured), 0)::numeric AS "SumInsured"
            FROM rpt_conformed.fact_policy_term
            WHERE {args.Predicate} AND status = 'IN_FORCE'{extra}
            GROUP BY 1, 2, 3
            ORDER BY 1, 2, 3
            LIMIT {take}
            """;
        return await db.Database.SqlQueryRaw<GroupLine>(sql, [.. values]).ToListAsync(ct).ConfigureAwait(false);
    }
}
