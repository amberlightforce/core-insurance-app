using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Work.Domain;
using CoreIns.SharedKernel;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Work;

/// <summary>
/// BO-WRK-05, calendar rules (NX-EC-04 style): SLA minutes counted in business hours of Europe/Athens across weekends, DST changeovers and Greek public
/// holidays, the local "today", and the explained priority score. No database needed.
/// </summary>
public sealed class SlaCalendarTests
{
    private static readonly TimeZoneInfo Athens = TimeZoneInfo.FindSystemTimeZoneById("Europe/Athens");

    private static BusinessCalendar Greek() => new(Athens, new TimeOnly(9, 0), new TimeOnly(17, 0), GreekHolidays.Instance);

    // Local times below are Europe/Athens (UTC+2 winter, UTC+3 summer); expectations are given in UTC.
    public static TheoryData<int, int, int, int, int, int, int, int, int, int> BusinessMinutes => new()
    {
        // Monday 2 March 2026 10:00 local (08:00Z), inside the day.
        { 2026, 3, 2, 8, 0, 60, 2026, 3, 2, 9 },
        // Friday 6 March 17:30 local (after closing) + 60: counted from Monday 09:00, ends Monday 10:00 local (08:00Z).
        { 2026, 3, 6, 15, 30, 60, 2026, 3, 9, 8 },
        // Friday 6 March 16:00 local (14:00Z) + 120: one hour Friday, one hour Monday: Monday 10:00 local (08:00Z).
        { 2026, 3, 6, 14, 0, 120, 2026, 3, 9, 8 },
        // Tuesday 3 March 15:00 local (13:00Z) + 120 ends exactly at closing (15:00Z) on the same day.
        { 2026, 3, 3, 13, 0, 120, 2026, 3, 3, 15 },
        // Spring forward Sunday 29 March: Friday 27 March 16:00 EET (14:00Z) + 120 -> Monday 30 March 10:00 EEST (07:00Z).
        { 2026, 3, 27, 14, 0, 120, 2026, 3, 30, 7 },
        // Fall back Sunday 25 October: Friday 23 October 16:00 EEST (13:00Z) + 120 -> Monday 26 October 10:00 EET (08:00Z).
        { 2026, 10, 23, 13, 0, 120, 2026, 10, 26, 8 },
        // Holidays: Thursday 9 April 16:00 EEST (13:00Z) + 120; Good Friday 10 April and Easter Monday 13 April are skipped -> Tuesday 14 April 10:00 EEST (07:00Z).
        { 2026, 4, 9, 13, 0, 120, 2026, 4, 14, 7 },
        // Independence Day, Wednesday 25 March: Tuesday 24 March 16:00 EET (14:00Z) + 120 -> Thursday 26 March 10:00 EET (08:00Z).
        { 2026, 3, 24, 14, 0, 120, 2026, 3, 26, 8 },
        // A whole business day is eight hours: Monday 9 March 09:00 EET (07:00Z) + 480 -> closing 17:00 (15:00Z).
        { 2026, 3, 9, 7, 0, 480, 2026, 3, 9, 15 },
        // 540 minutes: eight hours Monday plus one hour Tuesday 10 March, i.e. 10:00 local (08:00Z).
        { 2026, 3, 9, 7, 0, 540, 2026, 3, 10, 8 },
    };

    [Theory]
    [MemberData(nameof(BusinessMinutes))]
    public void Business_minutes_skip_nights_weekends_holidays_and_follow_the_zone_across_DST(
        int sy, int sm, int sd, int sh, int smin, int minutes, int ey, int em, int ed, int eh)
    {
        var start = Instant.FromUtc(sy, sm, sd, sh, smin);
        var end = Greek().AddBusinessMinutes(start, minutes);
        end.ShouldBe(Instant.FromUtc(ey, em, ed, eh, 0));
    }

    [Theory]
    [InlineData(2025, 4, 20)]
    [InlineData(2026, 4, 12)]
    [InlineData(2027, 5, 2)]
    [InlineData(2028, 4, 16)]
    public void Orthodox_Easter_matches_the_published_dates(int year, int month, int day) =>
        GreekHolidays.OrthodoxEaster(year).ShouldBe(new DateOnly(year, month, day));

    [Fact]
    public void Greek_holidays_of_2026_are_seeded_unverified()
    {
        var holidays = GreekHolidays.Instance.ForYear(2026);
        holidays.ShouldAllBe(h => h.LegalStatus == BusinessCalendar.Unverified);
        holidays.Select(h => h.Date).ShouldContain(new DateOnly(2026, 2, 23)); // Clean Monday
        holidays.Select(h => h.Date).ShouldContain(new DateOnly(2026, 4, 10)); // Good Friday
        holidays.Select(h => h.Date).ShouldContain(new DateOnly(2026, 4, 13)); // Easter Monday
        holidays.Select(h => h.Date).ShouldContain(new DateOnly(2026, 6, 1)); // Whit Monday
    }

    [Fact]
    public void Wall_mode_and_weekend_only_calendars_do_not_apply_holidays()
    {
        var start = Instant.FromUtc(2026, 4, 9, 13, 0);
        new BusinessCalendar(Athens, new TimeOnly(9, 0), new TimeOnly(17, 0)).AddBusinessMinutes(start, 120).ShouldBe(Instant.FromUtc(2026, 4, 10, 7, 0));
        new BusinessCalendar(Athens, TimeOnly.MinValue, new TimeOnly(23, 0), wallClock: true).AddBusinessMinutes(start, 120).ShouldBe(start.Plus(TimeSpan.FromMinutes(120)));
    }

    [Theory]
    [InlineData(2026, 3, 29, 23)] // spring forward
    [InlineData(2026, 10, 25, 25)] // fall back
    [InlineData(2026, 6, 15, 24)]
    public void A_local_day_is_23_24_or_25_hours_long(int year, int month, int day, int hours)
    {
        var (start, end) = Greek().LocalDayBounds(Instant.FromUtc(year, month, day, 12, 0));
        (end - start).ShouldBe(TimeSpan.FromHours(hours));
    }

    [Fact]
    public void Due_today_uses_the_local_day_not_the_UTC_day()
    {
        // 23:30Z on 14 June is 02:30 local on 15 June: the local day started at 21:00Z on the 14th.
        var (start, end) = Greek().LocalDayBounds(Instant.FromUtc(2026, 6, 14, 23, 30));
        start.ShouldBe(Instant.FromUtc(2026, 6, 14, 21, 0));
        end.ShouldBe(Instant.FromUtc(2026, 6, 15, 21, 0));
    }

    [Fact]
    public void Business_time_between_counts_only_open_hours()
    {
        // Friday 6 March 14:00Z (16:00) to Monday 9 March 08:00Z (10:00): one hour each day.
        Greek().BusinessTimeBetween(Instant.FromUtc(2026, 3, 6, 14, 0), Instant.FromUtc(2026, 3, 9, 8, 0)).ShouldBe(TimeSpan.FromHours(2));
    }

    [Fact]
    public void The_priority_score_adds_priority_age_sla_risk_and_amount_band()
    {
        var created = Instant.FromUtc(2026, 3, 2, 8, 0);
        var row = new CoreIns.Modules.Work.Persistence.ActivityRow
        {
            State = "OPEN", Priority = "HIGH", AmountBand = "HIGH", CreatedAt = created, TargetAt = created.Plus(TimeSpan.FromHours(10)),
        };

        // After 5 hours: priority 30, age 1 (5 / 3), SLA risk 20 (half of 40), amount 10.
        var score = PriorityScore.Compute(row, created.Plus(TimeSpan.FromHours(5)))!;
        (score.PriorityPoints, score.AgePoints, score.SlaRiskPoints, score.AmountPoints, score.Total).ShouldBe((30, 1, 20, 10, 61));

        // Past the target the risk is the full 40; a closed activity has no score.
        PriorityScore.Compute(row, created.Plus(TimeSpan.FromHours(11)))!.SlaRiskPoints.ShouldBe(40);
        row.State = "COMPLETED";
        PriorityScore.Compute(row, created).ShouldBeNull();
    }
}

/// <summary>BO-WRK-05 end to end: create in business time, score on get and list, get-next ranking, the local team summary day.</summary>
public sealed class SlaCalendarApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Admin = "Platform.Admin";
    private const string Manager = "Staff.UnderwritingManager";

    private static readonly string[] FactorNames = ["priority", "age", "slaRisk", "amountBand"];

    private readonly ApiHostFactory _factory = new(database.AppConnectionString);
    private HttpClient? _client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client => _client ??= _factory.CreateClient();

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task A_new_activity_gets_a_business_time_target_and_an_explained_score()
    {
        var created = await SendAsync(HttpMethod.Post, "/api/wrk/v1/activities", Body("WRK-POL-NONPAY-PSR-EXCEPTION", "POL"));
        created.Response.StatusCode.ShouldBe(HttpStatusCode.OK, created.Body?.ToJsonString());
        var got = await SendAsync(HttpMethod.Get, "/api/wrk/v1/activities/" + created.Body.Text("activityId"), null);
        var activity = got.Body!["items"]![0]!["activity"]!;

        // The PSR exception pattern is 24 h = 1440 minutes: with eight-hour days the target is at least three business days after creation.
        var createdAt = DateTimeOffset.Parse(activity.Text("createdAt"), System.Globalization.CultureInfo.InvariantCulture);
        var target = DateTimeOffset.Parse(activity.Text("targetAt"), System.Globalization.CultureInfo.InvariantCulture);
        var calendar = new BusinessCalendar(TimeZoneInfo.FindSystemTimeZoneById("Europe/Athens"), new TimeOnly(9, 0), new TimeOnly(17, 0), GreekHolidays.Instance);
        var expected = calendar.AddBusinessMinutes(Instant.FromDateTimeOffset(createdAt), 24 * 60).ToDateTimeOffset();
        target.ShouldBe(expected);
        (target - createdAt).ShouldBeGreaterThan(TimeSpan.FromHours(48));

        // HIGH priority pattern: at least 30 points; the factors explain the total.
        var total = int.Parse(activity.Text("priorityScore"), System.Globalization.CultureInfo.InvariantCulture);
        total.ShouldBeGreaterThanOrEqualTo(30);
        var factors = activity["priorityFactors"]!;
        FactorNames.Sum(f => int.Parse(factors.Text(f), System.Globalization.CultureInfo.InvariantCulture)).ShouldBe(total);
        factors.Text("priority").ShouldBe("30");
    }

    [Fact]
    public async Task The_amount_band_is_kept_and_get_next_ranks_by_score()
    {
        var calm = await SendAsync(HttpMethod.Post, "/api/wrk/v1/activities", Body("WRK-BIL-NONPAY-NOTICE-RETURNED", "BIL"));
        var risky = await SendAsync(HttpMethod.Post, "/api/wrk/v1/activities", Body("WRK-BIL-NONPAY-NOTICE-RETURNED", "BIL"));
        var calmId = calm.Body.Text("activityId");
        var riskyId = risky.Body.Text("activityId");

        // Push the second one's target into the past (a breached normal activity scores 40 and outranks fresh normal ones).
        await using var dataSource = Npgsql.NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using (var command = dataSource.CreateCommand($"UPDATE wrk.activity SET created_at = now() - interval '3 days', target_at = now() - interval '1 day', amount_band = 'HIGH' WHERE activity_id = '{riskyId}'"))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }

        var shown = await SendAsync(HttpMethod.Get, "/api/wrk/v1/activities/" + riskyId, null);
        var activity = shown.Body!["items"]![0]!["activity"]!;
        activity.Text("amountBand").ShouldBe("HIGH");
        int.Parse(activity["priorityFactors"]!.Text("slaRisk"), System.Globalization.CultureInfo.InvariantCulture).ShouldBe(40);

        var claimed = new List<string>();
        for (var i = 0; i < 100 && !(claimed.Contains(riskyId) && claimed.Contains(calmId)); i++)
        {
            var next = await SendAsync(HttpMethod.Post, "/api/wrk/v1/queues/get-next", new { }, Manager, "score-user");
            if (next.Response.StatusCode != HttpStatusCode.OK)
            {
                break;
            }

            claimed.Add(next.Body.Text("assignedActivity.id"));
            next.Body!["assignedActivity"]!["priorityScore"].ShouldNotBeNull();
        }

        claimed.ShouldContain(riskyId);
        claimed.ShouldContain(calmId);
        claimed.IndexOf(riskyId).ShouldBeLessThan(claimed.IndexOf(calmId));
    }

    private static object Body(string pattern, string raising) => new
    {
        patternCode = pattern,
        raisingModule = raising,
        primaryObject = new { module = raising, type = "Case", id = Guid.NewGuid().ToString() },
    };

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, object? body, string roles = Admin, string user = "test-user")
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        request.Headers.AcceptLanguage.ParseAdd("en");
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }
}
