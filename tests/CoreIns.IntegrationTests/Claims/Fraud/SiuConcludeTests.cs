using System.Net;
using System.Text.Json.Nodes;
using static CoreIns.IntegrationTests.Claims.ClaimsMoney;

namespace CoreIns.IntegrationTests.Claims.Fraud;

/// <summary>
/// BO-CLM-11 follow-up: <c>clm.Siu.conclude</c> over HTTP on a real PostgreSQL with the real WRK: NO_FRAUD releases the payment hold and the
/// claim leaves UnderInvestigation, a second conclusion is refused, only claims managers and platform admins may conclude, the scorer may not
/// conclude their own case, FRAUD_CONFIRMED keeps the hold, and a payment set drafted before the case cannot be submitted during the hold.
/// </summary>
public sealed class SiuConcludeTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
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

    /// <summary>An open claim with an approved reserve, a payee account, and a Draft payment set built before the case opens.</summary>
    private async Task<(MoneyClaim Claim, string Account, string DraftSetId)> ClaimWithDraftPaymentAsync()
    {
        var claim = await _money.OpenClaimAsync(ClaimsSlice.Fnol(_slice.Policy(), ClaimsSlice.DaysAgo(2)));
        (await _money.BuildAndSubmitAsync(claim, [Reserve(claim, 2000m)], Manager, ManagerUser)).Text("status").ShouldBe("APPROVED");
        var (account, _) = await _money.CaptureAsync(claim);
        var (built, build) = await _money.BuildAsync(claim, [Payment(claim, 100m, account)]);
        built.StatusCode.ShouldBe(HttpStatusCode.OK, build?.ToJsonString());
        return (claim, account, build.Text("setId"));
    }

    /// <summary>Triggers the SIU case: a late report plus a bank account shared with another claim scores 60 (threshold).</summary>
    private async Task<string> OpenCaseAsync(MoneyClaim claim)
    {
        await _money.ScalarAsync<long>($"UPDATE clm.claim SET notice_on = loss_date + 20 WHERE claim_id = '{claim.ClaimId}'");
        var mask = "GR**" + Guid.NewGuid().ToString("N")[..8];
        var other = await _money.OpenClaimAsync(ClaimsSlice.Fnol(_slice.Policy(), ClaimsSlice.DaysAgo(2)));
        foreach (var c in new[] { claim, other })
        {
            await _money.ScalarAsync<long>(
                $"""
                INSERT INTO clm.payee_account_view (payee_account_id, claim_id, party_id, masked_iban, verification_status, is_change, updated_at, legal_entity_id, jurisdiction, created_at, created_by, record_version)
                SELECT gen_random_uuid(), claim_id, gen_random_uuid(), '{mask}', 'VERIFIED', false, now(), legal_entity_id, jurisdiction, now(), 'test', 1 FROM clm.claim WHERE claim_id = '{c.ClaimId}'
                """);
        }

        var (response, body) = await _money.SendAsync(HttpMethod.Post, "/api/clm/v1/fraud/score", new { claimId = claim.ClaimId });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("caseData.caseOpened").ShouldBe("true");
        return body.Text("caseData.siuCaseId");
    }

    private async Task<int> VersionAsync(MoneyClaim claim) => int.Parse((await _money.ClaimAsync(claim)).Text("summary.recordVersion"));

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> ConcludeAsync(
        MoneyClaim claim, string caseId, string outcome, string roles = Manager, string user = ManagerUser, int? version = null) =>
        await _money.SendAsync(
            HttpMethod.Post, "/api/clm/v1/siu/conclude",
            new { claimId = claim.ClaimId, siuCaseId = caseId, expectedRecordVersion = version ?? await VersionAsync(claim), outcome, reason = "Reviewed the file and the bank account history." },
            roles, user);

    [Fact]
    public async Task NO_FRAUD_releases_the_hold_moves_the_claim_on_and_payments_work_again_and_a_second_conclusion_is_refused()
    {
        var (claim, account, draftSet) = await ClaimWithDraftPaymentAsync();
        var caseId = await OpenCaseAsync(claim);

        // During the hold: build and submit of a payment set are refused.
        (await _money.BuildAsync(claim, [Payment(claim, 50m, account)])).Body.Text("code").ShouldBe("CLM-ERR-SIU-HOLD");
        var held = await _money.SubmitAsync(draftSet);
        held.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, held.Body?.ToJsonString());
        held.Body.Text("code").ShouldBe("CLM-ERR-SIU-HOLD");

        // Role check and maker-checker.
        (await ConcludeAsync(claim, caseId, "NO_FRAUD", Handler, HandlerUser)).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var self = await ConcludeAsync(claim, caseId, "NO_FRAUD", Manager, HandlerUser);
        self.Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, self.Body?.ToJsonString());
        self.Body.Text("code").ShouldBe("CLM-ERR-SOD");

        // Stale record version.
        var stale = await ConcludeAsync(claim, caseId, "NO_FRAUD", version: 1);
        stale.Response.StatusCode.ShouldBe(HttpStatusCode.Conflict, stale.Body?.ToJsonString());

        var (response, body) = await ConcludeAsync(claim, caseId, "NO_FRAUD");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("outcome").ShouldBe("NO_FRAUD");
        body.Text("siuHold").ShouldBe("false");
        body.Text("claimSubStatus").ShouldBe("IN_PROGRESS");
        (await _money.ScalarAsync<long>(
            $"SELECT count(*) FROM clm.fraud_score WHERE claim_id = '{claim.ClaimId}' AND siu_status = 'RELEASED' AND siu_outcome = 'NO_FRAUD' AND concluded_by LIKE '%{ManagerUser}' AND concluded_at IS NOT NULL AND conclusion_reason_encrypted IS NOT NULL")).ShouldBe(1);
        // The WRK task completes only when the concluder is its assignee (WRK has no take operation for CLM); otherwise it stays open and is logged.

        // The event carries the case id and the outcome only.
        var payload = await _money.ScalarAsync<string>($"SELECT payload::text FROM plt.outbox_message WHERE event_type = 'SiuCaseConcluded' AND aggregate_id = '{claim.ClaimId}'");
        payload.ShouldContain("NO_FRAUD");
        payload.ShouldNotContain(claim.InsuredPartyId);
        payload.ShouldNotContain("bank account");

        // Payments work again: the held draft submits and a new payment set builds.
        (await _money.SubmitAsync(draftSet)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _money.BuildAsync(claim, [Payment(claim, 50m, account)])).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        // A second conclusion finds no open case.
        var again = await ConcludeAsync(claim, caseId, "NO_FRAUD");
        again.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, again.Body?.ToJsonString());
        again.Body.Text("code").ShouldBe("CLM-ERR-SIU-NOT-OPEN");
    }

    [Fact]
    public async Task FRAUD_CONFIRMED_keeps_the_hold_and_the_investigation_and_a_new_score_opens_no_second_case()
    {
        var (claim, account, draftSet) = await ClaimWithDraftPaymentAsync();
        var caseId = await OpenCaseAsync(claim);

        var (response, body) = await ConcludeAsync(claim, caseId, "FRAUD_CONFIRMED", "Platform.Admin", "admin-eleni");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("siuHold").ShouldBe("true");
        body.Text("claimSubStatus").ShouldBe("UNDER_INVESTIGATION");
        (await _money.SubmitAsync(draftSet)).Body.Text("code").ShouldBe("CLM-ERR-SIU-HOLD");
        (await _money.BuildAsync(claim, [Payment(claim, 50m, account)])).Body.Text("code").ShouldBe("CLM-ERR-SIU-HOLD");

        var (scored, scoreBody) = await _money.SendAsync(HttpMethod.Post, "/api/clm/v1/fraud/score", new { claimId = claim.ClaimId });
        scored.StatusCode.ShouldBe(HttpStatusCode.OK, scoreBody?.ToJsonString());
        scoreBody.Text("caseData.caseOpened").ShouldBe("false");
        scoreBody.Text("caseData.siuHold").ShouldBe("true");
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.fraud_score WHERE claim_id = '{claim.ClaimId}' AND siu_case_id IS NOT NULL")).ShouldBe(1);
    }
}
