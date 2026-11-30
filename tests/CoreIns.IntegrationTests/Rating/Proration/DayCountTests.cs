using System.Text.Json;
using CoreIns.Modules.Product.Contracts;
using CoreIns.Modules.Product.Contracts.Api;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Modules.Rating.Services;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.IntegrationTests.Rating.Proration;

/// <summary>
/// BO-RAT-08: <c>rat.DayCount.yearFraction</c> (no database, no rounding). Covers a leap-year term (366 days), Athens date boundaries
/// (half-open, DST days count as one day, D-SL3-04), the declared-convention check and agreement with <c>rat.Proration.prorate</c>. Synthetic data.
/// </summary>
public sealed class DayCountTests
{
    private static readonly Sha256Hash ProductHash = Sha256Hash.Parse(new string('b', 64));

    [Fact]
    public async Task A_leap_year_term_has_366_days_and_its_year_fraction_is_one()
    {
        var from = new BusinessDate(2028, 1, 1);
        var to = new BusinessDate(2029, 1, 1);
        var result = await Service("TERM_RATIO").YearFractionAsync(
            Request(DayCountConvention.TermRatio, from, to, ("ALL", from, to), ("H1", from, from.AddMonths(6))), TestContext.Current.CancellationToken);

        result.TermDays.ShouldBe(366);
        result.TermMonths.ShouldBe(12);
        result.Fractions[0].Days.ShouldBe(366);
        result.Fractions[0].Fraction.ShouldBe(1m);
        result.Fractions[1].Days.ShouldBe(182); // Jan 1 .. Jul 1 2028
        result.Fractions[1].Fraction.ShouldBe(182m / 366m, 1e-15m);
    }

    [Fact]
    public async Task Act_365F_ignores_the_term_length_so_a_leap_year_is_more_than_one()
    {
        var from = new BusinessDate(2028, 1, 1);
        var to = new BusinessDate(2029, 1, 1);
        var result = await Service(null).YearFractionAsync(
            Request(DayCountConvention.Act365f, from, to, ("ALL", from, to)), TestContext.Current.CancellationToken);

        result.TermMonths.ShouldBe(12);
        result.Fractions.Single().Fraction.ShouldBe(366m / 365m, 1e-15m);
    }

    [Fact]
    public async Task A_six_month_term_under_TERM_RATIO_has_a_full_term_fraction_of_one_half()
    {
        var from = new BusinessDate(2026, 3, 1);
        var to = new BusinessDate(2026, 9, 1);
        var result = await Service("TERM_RATIO").YearFractionAsync(
            Request(DayCountConvention.TermRatio, from, to, ("ALL", from, to)), TestContext.Current.CancellationToken);

        result.TermMonths.ShouldBe(6);
        result.Fractions.Single().Fraction.ShouldBe(0.5m);
    }

    [Fact]
    public async Task Athens_DST_changeover_days_count_as_one_whole_day_and_periods_are_half_open()
    {
        // Spring forward 2026-03-29 (23 h) and fall back 2026-10-25 (25 h): both are one calendar day, and periods are half-open.
        var from = new BusinessDate(2026, 1, 1);
        var to = new BusinessDate(2027, 1, 1);
        var spring = new BusinessDate(2026, 3, 29);
        var fall = new BusinessDate(2026, 10, 25);
        var result = await Service("TERM_RATIO").YearFractionAsync(
            Request(DayCountConvention.TermRatio, from, to, ("SPR", spring, spring.AddDays(1)), ("FALL", fall, fall.AddDays(1))),
            TestContext.Current.CancellationToken);

        result.Fractions.Select(f => f.Days).ShouldBe([1, 1]);
        result.Fractions[0].Fraction.ShouldBe(1m / 365m, 1e-15m);
    }

    [Fact]
    public async Task Contiguous_periods_cover_the_term_and_the_year_fractions_sum_to_one_within_truncation()
    {
        var from = new BusinessDate(2026, 3, 1);
        var to = new BusinessDate(2027, 3, 1);
        var split = from.AddDays(120);
        var result = await Service("TERM_RATIO").YearFractionAsync(
            Request(DayCountConvention.TermRatio, from, to, ("A", from, split), ("B", split, to)), TestContext.Current.CancellationToken);

        result.Fractions.Select(f => f.Days).ShouldBe([120, 245]);
        result.Fractions.Sum(f => f.Fraction).ShouldBe(1m, 1e-15m);
    }

    [Fact]
    public async Task The_fraction_is_the_one_proration_applies()
    {
        var from = new BusinessDate(2026, 3, 1);
        var to = new BusinessDate(2027, 3, 1);
        var end = from.AddDays(100);
        var result = await Service("TERM_RATIO").YearFractionAsync(
            Request(DayCountConvention.TermRatio, from, to, ("S1", from, end)), TestContext.Current.CancellationToken);
        var prorated = await ProrationTests.Engine("TERM_RATIO").ProrateAsync(
            new ProrationProrateRequest
            {
                AnnualRates =
                [
                    new ProrationAnnualRate
                    {
                        SegmentId = "S1",
                        ElementLocator = "V1",
                        CoverageCode = "MTPL",
                        ChargeType = "PREM-MTPL",
                        ChargeCategory = "PREMIUM",
                        AnnualAmount = new Money(365m, Currency.EUR),
                        Handling = ProrationAnnualRate.HandlingValue.Proratable,
                    },
                ],
                Term = DateRange.Of(from, to),
                Periods = [new ProrationPeriod { SegmentId = "S1", Period = DateRange.Of(from, end) }],
                Convention = DayCountConvention.TermRatio,
                ProductArtefactHash = ProductHash,
                ConfigurationHash = ConfigurationHash.Parse(new string('a', 64)),
            },
            TestContext.Current.CancellationToken);

        result.Fractions.Single().Fraction.ShouldBe(prorated.Lines.Single().Fraction);
    }

    [Fact]
    public async Task A_convention_other_than_the_one_the_product_declares_is_RAT_ERR_CONVENTION()
    {
        var from = new BusinessDate(2026, 3, 1);
        var to = new BusinessDate(2027, 3, 1);
        var ex = await Should.ThrowAsync<DomainException>(() => Service("ACT/365F").YearFractionAsync(
            Request(DayCountConvention.TermRatio, from, to, ("S", from, to)), TestContext.Current.CancellationToken));
        ex.Error.Code.Value.ShouldBe("RAT-ERR-CONVENTION");

        var unbuilt = await Should.ThrowAsync<DomainException>(() => Service(null).YearFractionAsync(
            Request(DayCountConvention.ActAct, from, to, ("S", from, to)), TestContext.Current.CancellationToken));
        unbuilt.Error.Code.Value.ShouldBe("RAT-ERR-CONVENTION");
    }

    [Theory]
    [InlineData(-1, 100)] // before the term
    [InlineData(10, 400)] // after the term
    public async Task A_period_outside_the_term_is_RAT_ERR_PERIOD(int fromDays, int toDays)
    {
        var from = new BusinessDate(2026, 3, 1);
        var to = new BusinessDate(2027, 3, 1);
        var ex = await Should.ThrowAsync<DomainException>(() => Service("TERM_RATIO").YearFractionAsync(
            Request(DayCountConvention.TermRatio, from, to, ("S", from.AddDays(fromDays), from.AddDays(toDays))), TestContext.Current.CancellationToken));
        ex.Error.Code.Value.ShouldBe("RAT-ERR-PERIOD");
    }

    [Fact]
    public async Task A_TERM_RATIO_term_that_is_not_whole_months_is_RAT_ERR_PERIOD()
    {
        var from = new BusinessDate(2026, 3, 1);
        var to = from.AddDays(100);
        var ex = await Should.ThrowAsync<DomainException>(() => Service("TERM_RATIO").YearFractionAsync(
            Request(DayCountConvention.TermRatio, from, to, ("S", from, to)), TestContext.Current.CancellationToken));
        ex.Error.Code.Value.ShouldBe("RAT-ERR-PERIOD");
    }

    [Fact]
    public async Task A_duplicate_segment_id_or_an_unknown_product_is_RAT_ERR_INPUT()
    {
        var from = new BusinessDate(2026, 3, 1);
        var to = new BusinessDate(2027, 3, 1);
        var dup = await Should.ThrowAsync<DomainException>(() => Service("TERM_RATIO").YearFractionAsync(
            Request(DayCountConvention.TermRatio, from, to, ("S", from, to), ("S", from, to)), TestContext.Current.CancellationToken));
        dup.Error.Code.Value.ShouldBe("RAT-ERR-INPUT");

        var unknown = await Should.ThrowAsync<DomainException>(() => new RatingDayCountService(new Products(null, unknown: true)).YearFractionAsync(
            Request(DayCountConvention.TermRatio, from, to, ("S", from, to)), TestContext.Current.CancellationToken));
        unknown.Error.Code.Value.ShouldBe("RAT-ERR-INPUT");
    }

    [Fact]
    public async Task A_provisional_declared_convention_is_reported_in_the_explanation()
    {
        var from = new BusinessDate(2026, 3, 1);
        var to = new BusinessDate(2027, 3, 1);
        var result = await new RatingDayCountService(new Products("TERM_RATIO", provisional: true)).YearFractionAsync(
            Request(DayCountConvention.TermRatio, from, to, ("S", from, to)), TestContext.Current.CancellationToken);

        result.Explanation.ShouldNotBeNull();
        result.Explanation!.Value.GetProperty("conventionProvisional").GetBoolean().ShouldBeTrue();
    }

    private static RatingDayCountService Service(string? declared) => new(new Products(declared));

    /// <summary>Sends the product hash (so the declared-convention check runs) except for ACT_365F, which the tests run without a product.</summary>
    private static DayCountYearFractionRequest Request(
        DayCountConvention convention, BusinessDate from, BusinessDate to, params (string Id, BusinessDate From, BusinessDate To)[] periods) => new()
        {
            Term = DateRange.Of(from, to),
            Periods = [.. periods.Select(p => new DayCountPeriod { SegmentId = p.Id, Period = DateRange.Of(p.From, p.To) })],
            Convention = convention,
            ProductArtefactHash = convention == DayCountConvention.Act365f ? null : ProductHash,
        };

    private sealed class Products(string? dayCount, bool provisional = false, bool unknown = false) : IProductArtifactService
    {
        public Task<ArtifactGetResponse> GetAsync(string id, string? parts = null, CancellationToken cancellationToken = default)
        {
            if (unknown)
            {
                throw new DomainException(CoreIns.SharedKernel.Results.DomainError.Of(ModuleCode.PFC, "UNKNOWN-HASH"));
            }

            var json = dayCount is null
                ? "{}"
                : JsonSerializer.Serialize(new { dayCount, dayCountProvisional = provisional ? (bool?)true : null, dayCountNote = provisional ? "confirm with finance" : null });
            return Task.FromResult(new ArtifactGetResponse { CanonicalJsonArtefact = JsonDocument.Parse(json).RootElement.Clone() });
        }
    }
}
