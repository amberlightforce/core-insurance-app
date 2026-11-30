using System.Net;
using System.Text.Json.Nodes;
using CoreIns.IntegrationTests.Policy.Renewal;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Policy.PolicyMove;

/// <summary>BO-POL-15: <c>pol.PolicyMove.execute</c> (REQ-POL-233) on PostgreSQL: re-pointing, history, open job, events, replay, dry run.</summary>
public sealed class PolicyMoveTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private RenewalHarness _h = null!;

    public async ValueTask InitializeAsync()
    {
        var slice = new PolicySlice(database.AppConnectionString, settings: new Dictionary<string, string?> { ["Platform:Time:Mode"] = "Shiftable" });
        await slice.SeedAsync();
        _h = new RenewalHarness(slice, database.SuperuserConnectionString);
        await _h.BindPolicyAsync();
    }

    public async ValueTask DisposeAsync() => await _h.Slice.DisposeAsync();

    private async Task<string> AccountAsync(string family, string? afm)
    {
        var (party, partyBody) = await _h.PostAsync("/api/pty/v1/parties", Person("Ν", family, afm));
        party.StatusCode.ShouldBe(HttpStatusCode.Created, partyBody?.ToJsonString());
        var (account, body) = await _h.PostAsync("/api/pty/v1/accounts", new { holderPartyId = partyBody.Text("party.partyId"), accountType = "INDIVIDUAL" });
        account.StatusCode.ShouldBe(HttpStatusCode.Created, body?.ToJsonString());
        return body.Text("account.accountId");
    }

    private Task<(HttpResponseMessage Response, JsonNode? Body)> MoveAsync(string target, bool dryRun = false, Guid? requestRef = null, string roles = Underwriter, string? policy = null) =>
        _h.PostAsync(
            "/api/pol/v1/policy-moves/execute" + (dryRun ? "?dryRun=true" : string.Empty),
            new { policyIds = new[] { policy ?? _h.PolicyId }, targetAccountId = target, requestRef },
            roles: roles);

    /// <summary>The account the policy read returns (the latest move, else the account it was issued on).</summary>
    private async Task<string> AccountOfAsync()
    {
        var (response, body) = await _h.GetAsync($"/api/pol/v1/policies/{_h.PolicyId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body?["policy"]?["accountId"]?.GetValue<string>() ?? "NONE";
    }

    private Task<long> HistoryAsync() => _h.ScalarAsync<long>($"SELECT count(*) FROM pol.policy_account_move WHERE policy_id = '{_h.PolicyId}'");

    [Fact]
    public async Task A_move_re_points_the_policy_keeps_history_and_publishes_PolicyMoved_once()
    {
        var first = await AccountAsync("Πρώτος", null);
        var requestRef = Guid.NewGuid();
        var (response, body) = await MoveAsync(first, requestRef: requestRef);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("movedPolicyIds.0").ShouldBe(_h.PolicyId);
        body.Text("rePointMap.0.to").ShouldBe(first);
        (await AccountOfAsync()).ShouldBe(first);
        (await HistoryAsync()).ShouldBe(1);
        (await _h.ScalarAsync<string>($"SELECT request_ref::text FROM pol.policy_account_move WHERE policy_id = '{_h.PolicyId}'")).ShouldBe(requestRef.ToString());
        (await _h.CountEventsAsync("PolicyMoved")).ShouldBe(1);

        // The policy read (what the portal scope and PTY read) follows the move.
        var (get, got) = await _h.GetAsync($"/api/pol/v1/policies/{_h.PolicyId}");
        get.StatusCode.ShouldBe(HttpStatusCode.OK, got?.ToJsonString());
        got.Text("policy.accountId").ShouldBe(first);
    }

    [Fact]
    public async Task A_second_move_keeps_both_history_rows_and_the_same_target_again_is_a_no_op()
    {
        var first = await AccountAsync("Πρώτος", null);
        var second = await AccountAsync("Δεύτερος", null);
        (await MoveAsync(first)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (again, body) = await MoveAsync(first);
        again.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("unchangedPolicyIds.0").ShouldBe(_h.PolicyId);
        (await HistoryAsync()).ShouldBe(1);
        (await _h.CountEventsAsync("PolicyMoved")).ShouldBe(1);

        (await MoveAsync(second)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AccountOfAsync()).ShouldBe(second);
        (await HistoryAsync()).ShouldBe(2);
        (await _h.ScalarAsync<string>($"SELECT from_account_id::text FROM pol.policy_account_move WHERE policy_id = '{_h.PolicyId}' AND to_account_id = '{second}'")).ShouldBe(first);
    }

    [Fact]
    public async Task An_open_job_on_the_policy_refuses_the_move_and_nothing_changes()
    {
        var target = await AccountAsync("Στόχος", null);
        var (change, changeBody) = await _h.PostAsync("/api/pol/v1/policy-changes", new { policyId = _h.PolicyId, effectiveAt = _h.Clock.Now.ToDateTimeOffset().AddDays(3).UtcDateTime.ToString("O") });
        change.StatusCode.ShouldBe(HttpStatusCode.Created, changeBody?.ToJsonString());

        var (response, body) = await MoveAsync(target);
        RenewalHarness.ShouldFailWith(response, body, HttpStatusCode.UnprocessableEntity, "POL-ERR-OPEN-JOB");
        (await AccountOfAsync()).ShouldBe("NONE");
        (await HistoryAsync()).ShouldBe(0);
        (await _h.CountEventsAsync("PolicyMoved")).ShouldBe(0);
    }

    [Fact]
    public async Task Dry_run_unknown_target_unknown_policy_and_bad_input_change_nothing()
    {
        var target = await AccountAsync("Στόχος", null);
        (await MoveAsync(target, dryRun: true)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AccountOfAsync()).ShouldBe("NONE");
        (await HistoryAsync()).ShouldBe(0);

        (await MoveAsync(Guid.NewGuid().ToString())).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await MoveAsync(target, policy: Guid.NewGuid().ToString())).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var (empty, _) = await _h.PostAsync("/api/pol/v1/policy-moves/execute", new { policyIds = Array.Empty<Guid>(), targetAccountId = target });
        empty.IsSuccessStatusCode.ShouldBeFalse();
        (await MoveAsync(target, roles: "Staff.NoSuch")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await AccountOfAsync()).ShouldBe("NONE");
    }
}
