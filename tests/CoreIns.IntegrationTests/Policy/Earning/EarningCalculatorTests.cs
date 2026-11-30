using CoreIns.Modules.Policy.Domain;
using CoreIns.Rules;
using CoreIns.SharedKernel;

namespace CoreIns.IntegrationTests.Policy.Earning;

/// <summary>BO-POL-11: the daily earning split (pure, no database).</summary>
public sealed class EarningCalculatorTests
{
    private static BusinessDate D(int y, int m, int d) => new(new DateOnly(y, m, d));

    [Fact]
    public void Sum_of_daily_earnings_equals_the_term_premium_for_random_terms()
    {
        var random = new Random(20261130);
        for (var i = 0; i < 500; i++)
        {
            var amount = Math.Round((decimal)random.NextDouble() * 5000m, 2) * (random.Next(10) == 0 ? -1m : 1m);
            var from = D(2024, 1, 1).AddDays(random.Next(0, 800));
            var days = random.Next(1, 367);
            var mode = random.Next(3) switch { 0 => RoundingMode.HalfUp, 1 => RoundingMode.HalfEven, _ => RoundingMode.Down };
            var spread = EarningCalculator.Spread(amount, days, 2, mode);
            spread.Length.ShouldBe(days);
            spread.Sum().ShouldBe(amount);

            var result = EarningCalculator.Compute(
                [new EarningLineInput("V1", "MTPL", "PREMIUM", amount, from, from.AddDays(days))], [], from.AddDays(days + 5), 2, mode, includeDaily: true);
            result.Earned.ShouldBe(amount);
            result.Daily.Sum(d => d.Amount).ShouldBe(amount);
            result.Unearned.ShouldBe(0m);
        }
    }

    [Fact]
    public void A_leap_year_term_has_366_days_and_the_split_is_cumulative_rounding()
    {
        var spread = EarningCalculator.Spread(100m, 3, 2, RoundingMode.HalfUp);
        spread.ShouldBe([33.33m, 33.34m, 33.33m]);
        var result = EarningCalculator.Compute(
            [new EarningLineInput("V1", "MTPL", "PREMIUM", 366m, D(2024, 1, 1), D(2025, 1, 1))], [], D(2024, 12, 31), 2, RoundingMode.HalfUp, includeDaily: false);
        result.CoveredDays.ShouldBe(366);
        result.Earned.ShouldBe(366m);
    }

    [Fact]
    public void Suspended_days_earn_nothing_and_stay_unearned()
    {
        var line = new EarningLineInput("V1", "MTPL", "PREMIUM", 365m, D(2026, 1, 1), D(2027, 1, 1));
        var suspension = new SuspendedPeriod(D(2026, 3, 1), D(2026, 4, 1)); // 31 days
        var result = EarningCalculator.Compute([line], [suspension], D(2026, 12, 31), 2, RoundingMode.HalfUp, includeDaily: true);
        result.SuspendedDays.ShouldBe(31);
        result.CoveredDays.ShouldBe(334);
        result.Earned.ShouldBe(334m);
        result.Suspended.ShouldBe(31m);
        result.Unearned.ShouldBe(31m);
        result.Daily.ShouldNotContain(d => d.Date >= D(2026, 3, 1) && d.Date < D(2026, 4, 1));
        (result.Earned + result.Suspended).ShouldBe(365m);
    }

    [Fact]
    public void An_open_suspension_runs_to_the_as_of_day_and_a_cancellation_credit_nets_out()
    {
        var lines = new[]
        {
            new EarningLineInput("V1", "MTPL", "PREMIUM", 365m, D(2026, 1, 1), D(2027, 1, 1)),
            new EarningLineInput("V1", "MTPL", "PREMIUM", -184m, D(2026, 7, 1), D(2027, 1, 1)),
        };
        var open = EarningCalculator.Periods([(true, D(2026, 6, 1)), (true, D(2026, 6, 5))]);
        open.Count.ShouldBe(1);
        var result = EarningCalculator.Compute(lines, open, D(2026, 6, 10), 2, RoundingMode.HalfUp, includeDaily: false);
        result.Groups.Count.ShouldBe(1);
        result.Written.ShouldBe(181m);
        result.SuspendedDays.ShouldBe(10);
    }

    [Fact]
    public void Periods_pair_suspensions_with_reactivations_and_ignore_an_empty_one()
    {
        var periods = EarningCalculator.Periods([(true, D(2026, 2, 1)), (false, D(2026, 2, 10)), (true, D(2026, 3, 1)), (false, D(2026, 3, 1))]);
        periods.ShouldBe([new SuspendedPeriod(D(2026, 2, 1), D(2026, 2, 10))]);
    }
}
