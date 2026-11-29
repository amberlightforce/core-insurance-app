using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;
using static CoreIns.IntegrationTests.Rating.RatingTestSupport;

namespace CoreIns.IntegrationTests.Underwriting;

/// <summary>
/// BO-UW-13 on a real PostgreSQL 17 through the real Host: renewal directions (set, replace, notice deadline, bulk), disclosure findings
/// (record, decide with a proportional-reduction factor, list), the renewal rule set UW-MOTOR-GR-R and the carry-forward of an approval to
/// the renewal job while the risk facts are unchanged.
/// </summary>
public sealed class RenewalTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Underwriter = "Staff.Underwriter";
    private const string Manager = "Staff.UnderwritingManager";
    private const string Anna = "uw-anna";
    private const string Boss = "uw-boss";

    private ApiHostFactory _factory = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _factory = new ApiHostFactory(database.AppConnectionString);
        _client = _factory.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(
        HttpMethod method, string path, string user = Boss, string roles = Manager, object? body = null, bool dryRun = false)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        request.Headers.AcceptLanguage.ParseAdd("en");
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (dryRun)
        {
            request.Headers.Add("X-Dry-Run", "true");
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await _client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = dataSource.CreateCommand(sql);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static string Day(int days) => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(days)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static readonly object[] Conditions = [new { code = "INCREASE_EXCESS", text = "Excess raised to 500." }];

    // ---- Renewal directions ----

    [Fact]
    public async Task A_direction_is_set_read_and_replaced_with_its_event()
    {
        var term = Guid.CreateVersion7();
        var (set, body) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/renewal-directions/set", Anna, Underwriter,
            new { termRef = term, direction = "RENEW_WITH_CONDITIONS", changes = Conditions, reasonCode = "CLAIMS_EXPERIENCE", reason = "Two claims in the term." });
        set.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("direction.recordVersion").ShouldBe("1");

        var (get, read) = await SendAsync(HttpMethod.Get, $"/api/uw/v1/renewal-directions/{term}", Anna, Underwriter);
        get.StatusCode.ShouldBe(HttpStatusCode.OK, read?.ToJsonString());
        read.Text("direction.direction").ShouldBe("RENEW_WITH_CONDITIONS");
        read.Text("direction.changes.0.code").ShouldBe("INCREASE_EXCESS");

        var (replaced, again) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/renewal-directions/set", Boss, Manager,
            new { termRef = term, direction = "NON_RENEW", reasonCode = "RISK_APPETITE", reason = "Outside appetite." });
        replaced.StatusCode.ShouldBe(HttpStatusCode.OK, again?.ToJsonString());
        again.Text("direction.direction").ShouldBe("NON_RENEW");
        again.Text("direction.recordVersion").ShouldBe("2");
        (await CountAsync($"SELECT count(*) FROM plt.outbox_message WHERE event_type = 'RenewalDirectionSet' AND business_keys->>'policyTermId' = '{term}'")).ShouldBe(2);
        (await CountAsync($"SELECT count(*) FROM plt.audit_event WHERE operation = 'uw.RenewalDirection.set' AND outcome = 'Succeeded'")).ShouldBeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task An_unknown_term_is_404_and_a_malformed_direction_is_refused()
    {
        var (missing, _) = await SendAsync(HttpMethod.Get, $"/api/uw/v1/renewal-directions/{Guid.CreateVersion7()}", Anna, Underwriter);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // conditions need changes, non-renewal needs a reason, changes are not allowed with RENEW
        foreach (var bad in new object[]
        {
            new { termRef = Guid.CreateVersion7(), direction = "RENEW_WITH_CONDITIONS", reasonCode = "X1", reason = "r" },
            new { termRef = Guid.CreateVersion7(), direction = "NON_RENEW" },
            new { termRef = Guid.CreateVersion7(), direction = "RENEW", changes = Conditions },
        })
        {
            var (response, body) = await SendAsync(HttpMethod.Post, "/api/uw/v1/renewal-directions/set", Anna, Underwriter, bad);
            ((int)response.StatusCode).ShouldBeInRange(400, 422, body?.ToJsonString());
        }
    }

    [Fact]
    public async Task A_late_non_renewal_needs_acknowledgement_and_then_carries_a_warning()
    {
        var term = Guid.CreateVersion7();
        object Late(bool ack) => new
        {
            termRef = term, termEndDate = Day(10), direction = "NON_RENEW", reasonCode = "RISK_APPETITE", reason = "Outside appetite.", acknowledgeLateNotice = ack,
        };

        var (refused, body) = await SendAsync(HttpMethod.Post, "/api/uw/v1/renewal-directions/set", Boss, Manager, Late(false));
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body?.ToJsonString());
        body.Text("code").ShouldBe("UW-ERR-NOTICE-DEADLINE-PASSED");

        var (accepted, ok) = await SendAsync(HttpMethod.Post, "/api/uw/v1/renewal-directions/set", Boss, Manager, Late(true));
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, ok?.ToJsonString());
        ok.Text("warnings.0").ShouldBe("UW-WARN-NOTICE-DEADLINE-PASSED");

        var timely = new { termRef = Guid.CreateVersion7(), termEndDate = Day(200), direction = "NON_RENEW", reasonCode = "RISK_APPETITE", reason = "Outside appetite." };
        var (inTime, inTimeBody) = await SendAsync(HttpMethod.Post, "/api/uw/v1/renewal-directions/set", Boss, Manager, timely);
        inTime.StatusCode.ShouldBe(HttpStatusCode.OK, inTimeBody?.ToJsonString());
        inTimeBody!["warnings"].ShouldBeNull();
    }

    [Fact]
    public async Task A_dry_run_previews_a_direction_and_stores_nothing()
    {
        var term = Guid.CreateVersion7();
        var (preview, body) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/renewal-directions/set", Anna, Underwriter, new { termRef = term, direction = "RENEW" }, dryRun: true);
        preview.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        (await CountAsync($"SELECT count(*) FROM uw.renewal_direction WHERE term_id = '{term}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Bulk_set_is_for_managers_and_each_term_succeeds_or_fails_on_its_own()
    {
        var (forbidden, _) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/renewal-directions/bulk-set", Anna, Underwriter, new { terms = new[] { new { termRef = Guid.CreateVersion7() } }, direction = "RENEW" });
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var fine = Guid.CreateVersion7();
        var late = Guid.CreateVersion7();
        var (response, body) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/renewal-directions/bulk-set", Boss, Manager,
            new
            {
                terms = new object[] { new { termRef = fine, termEndDate = Day(300) }, new { termRef = late, termEndDate = Day(5) } },
                direction = "NON_RENEW", reasonCode = "PORTFOLIO_EXIT", reason = "Line is withdrawn.",
            });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("setCount").ShouldBe("1");
        body.Text("rejectedCount").ShouldBe("1");
        body.Text("results.0.outcome").ShouldBe("SET");
        body.Text("results.1.outcome").ShouldBe("REJECTED");
        (await CountAsync($"SELECT count(*) FROM uw.renewal_direction WHERE term_id IN ('{fine}', '{late}')")).ShouldBe(1);
    }

    // ---- Disclosure findings ----

    private async Task<string> RecordFindingAsync(Guid? term = null, Guid? claim = null, string kind = "NON_DISCLOSURE")
    {
        object body = term is not null
            ? new { kind, evidence = "Garaging postcode differs from the application.", termRef = term }
            : new { kind, evidence = "Second driver not declared.", claimRef = claim };
        var (response, json) = await SendAsync(HttpMethod.Post, "/api/uw/v1/disclosure-findings/record", Anna, Underwriter, body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, json?.ToJsonString());
        json.Text("finding.status").ShouldBe("Recorded");
        return json.Text("finding.id");
    }

    [Fact]
    public async Task A_proportional_reduction_decision_stores_the_factor_and_publishes_the_event()
    {
        var term = Guid.CreateVersion7();
        var id = await RecordFindingAsync(term);

        var (decided, body) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/disclosure-findings/decide", Boss, Manager,
            new { findingId = id, decision = "PROPORTIONAL_REDUCTION", reason = "Higher-rated postcode.", premiumCharged = "400.00", premiumDue = "500.00" });
        decided.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("finding.status").ShouldBe("Decided");
        decimal.Parse(body.Text("reductionFactor"), CultureInfo.InvariantCulture).ShouldBe(0.8m);

        var (get, read) = await SendAsync(HttpMethod.Get, $"/api/uw/v1/disclosure-findings/{id}", Anna, Underwriter);
        get.StatusCode.ShouldBe(HttpStatusCode.OK, read?.ToJsonString());
        read.Text("finding.decision").ShouldBe("PROPORTIONAL_REDUCTION");
        decimal.Parse(read.Text("reductionFactor"), CultureInfo.InvariantCulture).ShouldBe(0.8m);
        (await CountAsync($"SELECT count(*) FROM plt.outbox_message WHERE event_type = 'DisclosureFindingDecided' AND business_keys->>'findingId' = '{id}'")).ShouldBe(1);

        var (again, _) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/disclosure-findings/decide", Boss, Manager, new { findingId = id, decision = "NO_ACTION", reason = "Changed my mind." });
        again.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Deciding_is_for_managers_and_the_decision_must_fit_its_amounts()
    {
        var id = await RecordFindingAsync(claim: Guid.CreateVersion7(), kind: "AGGRAVATION");

        var (forbidden, _) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/disclosure-findings/decide", Anna, Underwriter, new { findingId = id, decision = "NO_ACTION", reason = "Nothing to see." });
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        foreach (var bad in new object[]
        {
            new { findingId = id, decision = "PROPORTIONAL_REDUCTION", reason = "r" },
            new { findingId = id, decision = "PROPORTIONAL_REDUCTION", reason = "r", premiumCharged = "500.00", premiumDue = "400.00" },
            new { findingId = id, decision = "NO_ACTION", reason = "r", premiumCharged = "400.00" },
        })
        {
            var (response, body) = await SendAsync(HttpMethod.Post, "/api/uw/v1/disclosure-findings/decide", Boss, Manager, bad);
            ((int)response.StatusCode).ShouldBeInRange(400, 422, body?.ToJsonString());
        }

        var (dry, preview) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/disclosure-findings/decide", Boss, Manager, new { findingId = id, decision = "RESCIND_COVER", reason = "Material." }, dryRun: true);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK, preview?.ToJsonString());
        (await CountAsync($"SELECT count(*) FROM uw.disclosure_finding WHERE finding_id = '{id}' AND status = 'Recorded'")).ShouldBe(1);
    }

    [Fact]
    public async Task Findings_list_by_term_and_status_and_need_exactly_one_subject()
    {
        var term = Guid.CreateVersion7();
        var first = await RecordFindingAsync(term);
        _ = await RecordFindingAsync(term, kind: "AGGRAVATION");
        _ = await RecordFindingAsync(Guid.CreateVersion7());
        await SendAsync(HttpMethod.Post, "/api/uw/v1/disclosure-findings/decide", Boss, Manager, new { findingId = first, decision = "NO_ACTION", reason = "Immaterial." });

        var (all, body) = await SendAsync(HttpMethod.Get, $"/api/uw/v1/disclosure-findings?termRef={term}", Anna, Underwriter);
        all.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["items"]!.AsArray().Count.ShouldBe(2);
        var (decided, only) = await SendAsync(HttpMethod.Get, $"/api/uw/v1/disclosure-findings?termRef={term}&status=Decided", Anna, Underwriter);
        decided.StatusCode.ShouldBe(HttpStatusCode.OK, only?.ToJsonString());
        only!["items"]!.AsArray().Count.ShouldBe(1);
        var (paged, page) = await SendAsync(HttpMethod.Get, $"/api/uw/v1/disclosure-findings?termRef={term}&limit=1", Anna, Underwriter);
        paged.StatusCode.ShouldBe(HttpStatusCode.OK, page?.ToJsonString());
        page!["nextCursor"].ShouldNotBeNull();

        var (neither, _) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/disclosure-findings/record", Anna, Underwriter, new { kind = "AGGRAVATION", evidence = "x" });
        ((int)neither.StatusCode).ShouldBeInRange(400, 422);
    }

    // ---- Renewal rule set and carried-forward approvals ----

    private static object Renewal(Guid job, JsonObject risk, string effective, Guid? prior = null) => new
    {
        jobRef = job, checkpoint = "RENEWAL", snapshotRef = $"snapshot-{job:N}", productCode = MotorProduct, effectiveDate = effective, riskSnapshot = risk, priorJobRef = prior,
    };

    private Task<JsonNode> EvaluateAsync(object body) => UwTestSupport.EvaluateInProcessAsync(_factory.Services, body, Anna);

    [Fact]
    public async Task The_renewal_checkpoint_uses_its_own_rule_set_with_the_renewal_claims_referral()
    {
        var clean = await EvaluateAsync(Renewal(Guid.CreateVersion7(), RiskTree(), "2027-11-01"));
        clean.Text("outcome").ShouldBe("ACCEPT");
        clean.Text("ruleSetCode").ShouldBe("UW-MOTOR-GR-R");

        var claims = await EvaluateAsync(Renewal(Guid.CreateVersion7(), RiskTree(claims: 3), "2027-11-01"));
        claims.Text("outcome").ShouldBe("REFER");
        claims.Text("issues.0.issueType").ShouldBe("RENEWAL_CLAIMS_REFERRAL");

        var declined = await EvaluateAsync(Renewal(Guid.CreateVersion7(), RiskTree(claims: 5), "2027-11-01"));
        declined.Text("outcome").ShouldBe("DECLINE");
    }

    [Fact]
    public async Task An_approval_carries_to_the_renewal_job_only_while_the_risk_facts_are_unchanged()
    {
        var expiring = Guid.CreateVersion7();
        var raised = await EvaluateAsync(Renewal(expiring, RiskTree(claims: 3), "2026-11-01"));
        var issueId = raised.Text("issues.0.issueId");
        var (decided, decision) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/issues/decide", Boss, Manager, new { issueIds = new[] { issueId }, decision = "APPROVE", reason = "Claims were not at fault." });
        decided.StatusCode.ShouldBe(HttpStatusCode.OK, decision?.ToJsonString());

        // same facts, a year later: the approval is carried and nothing blocks the renewal job
        var renewal = Guid.CreateVersion7();
        var carried = await EvaluateAsync(Renewal(renewal, RiskTree(claims: 3), "2027-11-01", expiring));
        carried.Text("issues.0.approvalStatus").ShouldBe("Approved");
        (await CountAsync($"SELECT count(*) FROM uw.issue WHERE job_id = '{renewal}' AND status = 'Approved' AND carried_from_issue_id = '{issueId}'")).ShouldBe(1);
        var (blockedResponse, blocked) = await SendAsync(HttpMethod.Get, $"/api/uw/v1/issues/blocking-status?jobRef={renewal}&blockingPoint=PRE_BIND", Anna, Underwriter);
        blockedResponse.StatusCode.ShouldBe(HttpStatusCode.OK, blocked?.ToJsonString());
        blocked!["blocked"]!.GetValue<bool>().ShouldBeFalse();

        // a renewal job that names no prior job, or one whose facts changed (another driver), starts Open
        var unlinked = await EvaluateAsync(Renewal(Guid.CreateVersion7(), RiskTree(claims: 3), "2027-11-01"));
        unlinked.Text("issues.0.approvalStatus").ShouldBe("Open");
        var changed = await EvaluateAsync(Renewal(Guid.CreateVersion7(), RiskTree(claims: 3, birthDate: "1990-01-01"), "2027-11-01", expiring));
        changed.Text("issues.0.approvalStatus").ShouldBe("Open");

        // a second evaluation of the carried job keeps the approval
        var again = await EvaluateAsync(Renewal(renewal, RiskTree(claims: 3), "2027-11-01", expiring));
        again.Text("issues.0.approvalStatus").ShouldBe("Approved");
    }
}
