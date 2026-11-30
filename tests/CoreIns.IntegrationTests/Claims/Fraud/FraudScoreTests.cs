using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Claims.Services.Fraud;
using static CoreIns.IntegrationTests.Claims.ClaimsMoney;

namespace CoreIns.IntegrationTests.Claims.Fraud;

/// <summary>
/// BO-CLM-11: the fraud rule set (pure) and <c>clm.Fraud.score</c> over HTTP on a real PostgreSQL with the real WRK: the threshold boundary,
/// the stored rule version, one SIU task per case, no claimant data in the event, and the payment hold while the case is open.
/// </summary>
public sealed class FraudScoreTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private ClaimsSlice _slice = null!;
    private ClaimsMoney _money = null!;

    public ValueTask InitializeAsync()
    {
        _slice = new ClaimsSlice(database.AppConnectionString);
        _money = new ClaimsMoney(_slice.Factory, _slice.Client, database.SuperuserConnectionString);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private Task<MoneyClaim> ClaimAsync() => _money.OpenClaimAsync(ClaimsSlice.Fnol(_slice.Policy(), ClaimsSlice.DaysAgo(2)));

    private Task<(HttpResponseMessage Response, JsonNode? Body)> ScoreAsync(MoneyClaim claim, string roles = Handler) =>
        _money.SendAsync(HttpMethod.Post, "/api/clm/v1/fraud/score", new { claimId = claim.ClaimId }, roles);

    private Task<long> LateAsync(MoneyClaim claim, int days) =>
        _money.ScalarAsync<long>($"UPDATE clm.claim SET notice_on = loss_date + {days} WHERE claim_id = '{claim.ClaimId}'");

    private Task<long> ReuseBankAsync(MoneyClaim claim, string mask) =>
        _money.ScalarAsync<long>(
            $"""
            INSERT INTO clm.payee_account_view (payee_account_id, claim_id, party_id, masked_iban, verification_status, is_change, updated_at, legal_entity_id, jurisdiction, created_at, created_by, record_version)
            SELECT gen_random_uuid(), claim_id, gen_random_uuid(), '{mask}', 'VERIFIED', false, now(), legal_entity_id, jurisdiction, now(), 'test', 1 FROM clm.claim WHERE claim_id = '{claim.ClaimId}'
            """);

    [Fact]
    public void The_rule_set_scores_the_indicators_and_the_threshold_boundary_is_inclusive()
    {
        var scorer = FraudScorer.Default;
        scorer.Score(new FraudFacts(0, 0, 0m, false)).Score.ShouldBe(0);
        var below = scorer.Score(new FraudFacts(0, 2, 50000m, false)); // 30 + 25
        below.Score.ShouldBe(55);
        below.ThresholdExceeded.ShouldBeFalse();
        below.Band.ShouldBe("MEDIUM");
        var at = scorer.Score(new FraudFacts(15, 0, 0m, true)); // 20 + 40
        at.Score.ShouldBe(60);
        at.ThresholdExceeded.ShouldBeTrue();
        at.Band.ShouldBe("HIGH");
        scorer.Score(new FraudFacts(61, 0, 49999.99m, false)).Indicators.Select(i => i.Code).ShouldBe(["LATE_REPORT", "LATE_REPORT_SEVERE"]);
        scorer.RuleHash.Length.ShouldBe(64);
    }

    [Fact]
    public async Task A_clean_claim_scores_low_stores_the_rule_version_and_opens_no_case()
    {
        var claim = await ClaimAsync();
        var (response, body) = await ScoreAsync(claim);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("band").ShouldBe("LOW");
        body.Text("score").ShouldBe("0");
        body.Text("thresholdExceeded").ShouldBe("false");
        body.Text("caseData.siuHold").ShouldBe("false");
        body.Text("ruleVersion").ShouldBe("FRAUD-RULES-1");
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.fraud_score WHERE claim_id = '{claim.ClaimId}' AND rule_version = 'FRAUD-RULES-1' AND length(rule_hash) = 64 AND siu_case_id IS NULL")).ShouldBe(1);
        (await ScoreAsync(claim, roles: "Staff.Finance")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_score_above_the_threshold_opens_one_SIU_case_and_task_holds_payments_and_leaks_no_claimant_data()
    {
        var claim = await ClaimAsync();
        await LateAsync(claim, 20);
        await ReuseBankAsync(claim, "GR**SHARED1");
        var other = await ClaimAsync();
        await ReuseBankAsync(other, "GR**SHARED1");

        var (response, body) = await ScoreAsync(claim);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("score").ShouldBe("60");
        body.Text("band").ShouldBe("HIGH");
        body.Text("thresholdExceeded").ShouldBe("true");
        body.Text("caseData.caseOpened").ShouldBe("true");
        body.Text("caseData.siuHold").ShouldBe("true");
        body.Text("claimSubStatus").ShouldBe("UNDER_INVESTIGATION");
        body.Text("caseData.siuActivityId").ShouldNotBeNullOrEmpty();

        // A second score while the case is open creates neither a second case nor a second task.
        var (again, againBody) = await ScoreAsync(claim);
        again.StatusCode.ShouldBe(HttpStatusCode.OK, againBody?.ToJsonString());
        againBody.Text("caseData.caseOpened").ShouldBe("false");
        againBody.Text("caseData.siuCaseId").ShouldBe(body.Text("caseData.siuCaseId"));
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.fraud_score WHERE claim_id = '{claim.ClaimId}' AND siu_status = 'OPEN'")).ShouldBe(1);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.fraud_score WHERE claim_id = '{claim.ClaimId}'")).ShouldBe(2);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM wrk.activity WHERE cause_ref = 'siu:' || '{body.Text("caseData.siuCaseId")}'")).ShouldBe(1);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM plt.outbox_message WHERE event_type = 'SiuCaseOpened' AND aggregate_id = '{claim.ClaimId}'")).ShouldBe(1);
        var payload = await _money.ScalarAsync<string>($"SELECT payload::text FROM plt.outbox_message WHERE event_type = 'SiuCaseOpened' AND aggregate_id = '{claim.ClaimId}'");
        payload.ShouldNotContain(claim.InsuredPartyId);
        payload.ShouldNotContain("SHARED1");

        // The payment guard: a new payment set is refused while the case holds the claim; reserves stay possible.
        var (payment, paymentBody) = await _money.BuildAsync(claim, [Payment(claim, 100m, Guid.NewGuid().ToString())]);
        payment.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, paymentBody?.ToJsonString());
        paymentBody.Text("code").ShouldBe("CLM-ERR-SIU-HOLD");
        (await _money.BuildAsync(claim, [Reserve(claim, 100m)])).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_claim_that_is_not_open_or_unknown_is_refused()
    {
        var claim = await ClaimAsync();
        var (response, body) = await _money.SendAsync(HttpMethod.Post, "/api/clm/v1/fraud/score", new { claimId = Guid.NewGuid() });
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound, body?.ToJsonString());
        var version = int.Parse((await _money.ClaimAsync(claim)).Text("summary.recordVersion"));
        (await _money.CloseAsync(claim, version)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ScoreAsync(claim)).Body.Text("code").ShouldBe("CLM-ERR-ILLEGAL-TRANSITION");
    }
}
