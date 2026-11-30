using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using CoreIns.IntegrationTests.Policy.Renewal;

namespace CoreIns.IntegrationTests.Policy.Earning;

/// <summary>BO-POL-11: <c>pol.Earning.compute</c> and <c>pol.Charges.reconcile</c> on PostgreSQL.</summary>
public sealed class EarningReconcileTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Billing = "Staff.Billing";

    private RenewalHarness _h = null!;

    public async ValueTask InitializeAsync()
    {
        var slice = new PolicySlice(database.AppConnectionString, settings: new Dictionary<string, string?> { ["Platform:Time:Mode"] = "Shiftable" });
        await slice.SeedAsync();
        _h = new RenewalHarness(slice, database.SuperuserConnectionString);
        await _h.BindPolicyAsync();
        await _h.GoToAsync(200);
    }

    public async ValueTask DisposeAsync() => await _h.Slice.DisposeAsync();

    private string Iso(double addDays = 0) => _h.Clock.Now.ToDateTimeOffset().AddDays(addDays).UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static decimal Amount(JsonNode? money) => decimal.Parse(money!["amount"]!.ToString(), CultureInfo.InvariantCulture);

    [Fact]
    public async Task Compute_earns_the_whole_term_premium_by_the_end_of_the_term_and_nothing_before_it_starts()
    {
        var written = await _h.ScalarAsync<decimal>($"SELECT coalesce(sum(amount), 0) FROM pol.charge_line WHERE term_id = '{_h.TermId}' AND charge_category = 'PREMIUM'");
        written.ShouldBeGreaterThan(0m);

        var (late, lateBody) = await _h.PostAsync("/api/pol/v1/earning/compute?validAt=2099-12-31", new { termId = _h.TermId, includeDaily = true });
        late.StatusCode.ShouldBe(HttpStatusCode.OK, lateBody?.ToJsonString());
        Amount(lateBody!["termPremium"]).ShouldBe(written);
        Amount(lateBody["earned"]).ShouldBe(written);
        Amount(lateBody["unearned"]).ShouldBe(0m);
        lateBody["daily"]!.AsArray().Sum(d => Amount(d!["amount"])).ShouldBe(written);

        var (early, earlyBody) = await _h.PostAsync("/api/pol/v1/earning/compute?validAt=2000-01-01", new { termId = _h.TermId });
        early.StatusCode.ShouldBe(HttpStatusCode.OK);
        Amount(earlyBody!["earned"]).ShouldBe(0m);
        Amount(earlyBody["unearned"]).ShouldBe(written);
    }

    [Fact]
    public async Task Compute_skips_suspended_days()
    {
        var (s, sb) = await _h.PostAsync(
            "/api/pol/v1/suspensions", new { termId = _h.TermId, effectiveAt = Iso(0), reason = "VEHICLE_STORED", evidence = new { doc = "x" } });
        s.StatusCode.ShouldBe(HttpStatusCode.Created, sb?.ToJsonString());
        var (response, body) = await _h.PostAsync("/api/pol/v1/earning/compute?validAt=2099-12-31", new { termId = _h.TermId });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        ((int)body!["suspendedDays"]!).ShouldBeGreaterThan(0);
        Amount(body["suspendedPremium"]).ShouldBeGreaterThan(0m);
        (Amount(body["earned"]) + Amount(body["suspendedPremium"])).ShouldBe(Amount(body["termPremium"]));
    }

    [Fact]
    public async Task Compute_of_an_unknown_term_is_not_found_and_the_role_is_checked()
    {
        var (response, body) = await _h.PostAsync("/api/pol/v1/earning/compute", new { termId = Guid.NewGuid() });
        RenewalHarness.ShouldFailWith(response, body, HttpStatusCode.NotFound, "POL-ERR-NOT-FOUND");
        var (forbidden, _) = await _h.PostAsync("/api/pol/v1/earning/compute", new { termId = _h.TermId }, roles: "Staff.NoSuch");
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Reconcile_is_clean_for_a_bound_term_and_finds_a_seeded_mismatch()
    {
        var (clean, cleanBody) = await _h.PostAsync("/api/pol/v1/charges/reconcile", new { termId = _h.TermId }, roles: Billing);
        clean.StatusCode.ShouldBe(HttpStatusCode.OK, cleanBody?.ToJsonString());
        cleanBody!["differences"]!.AsArray().Count.ShouldBe(0);
        ((int)cleanBody["termsChecked"]!).ShouldBe(1);

        await _h.ExecuteAsync($"ALTER TABLE pol.policy_transaction DISABLE TRIGGER USER; UPDATE pol.policy_transaction SET premium = premium + 1.50, total = total + 1.50 WHERE term_id = '{_h.TermId}'; ALTER TABLE pol.policy_transaction ENABLE TRIGGER USER;");
        var (bad, badBody) = await _h.PostAsync("/api/pol/v1/charges/reconcile", new { termId = _h.TermId }, roles: Billing);
        bad.StatusCode.ShouldBe(HttpStatusCode.OK, badBody?.ToJsonString());
        var diffs = badBody!["differences"]!.AsArray();
        diffs.Count.ShouldBe(2);
        diffs.ShouldAllBe(d => d!["kind"]!.ToString() == "TRANSACTION_VS_CHARGES");
        diffs.Select(d => Amount(d!["difference"])).ShouldAllBe(x => x == 1.50m);
    }

    [Fact]
    public async Task Reconcile_compares_counterpart_totals_and_validates_its_input()
    {
        var premium = await _h.ScalarAsync<decimal>($"SELECT coalesce(sum(amount), 0) FROM pol.charge_line WHERE term_id = '{_h.TermId}' AND charge_category = 'PREMIUM'");
        var currency = await _h.ScalarAsync<string>($"SELECT currency FROM pol.policy_term WHERE term_id = '{_h.TermId}' AND recorded_to IS NULL");
        var (response, body) = await _h.PostAsync(
            "/api/pol/v1/charges/reconcile",
            new { termId = _h.TermId, counterpartTotals = new[] { new { termId = _h.TermId, premium = new { amount = (premium - 2m).ToString(CultureInfo.InvariantCulture), currency = currency.Trim() } } } },
            roles: Billing);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var diffs = body!["differences"]!.AsArray();
        diffs.Count.ShouldBe(1);
        diffs[0]!["kind"]!.ToString().ShouldBe("TERM_VS_COUNTERPART");
        Amount(diffs[0]!["difference"]).ShouldBe(-2m);

        var (neither, neitherBody) = await _h.PostAsync("/api/pol/v1/charges/reconcile", new { }, roles: Billing);
        RenewalHarness.ShouldFailWith(neither, neitherBody, HttpStatusCode.UnprocessableEntity, "POL-ERR-VALIDATION");
    }
}
