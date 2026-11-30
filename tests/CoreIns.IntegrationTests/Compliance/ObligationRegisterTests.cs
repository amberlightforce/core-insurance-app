using System.Net;
using System.Text.Json.Nodes;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Compliance;

/// <summary>BO-CMP-13: obligations register (create, update with version, links), control registry, regulatory change intake and triage, evidence registry check.</summary>
public sealed class ObligationRegisterTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Officer = "Staff.ComplianceOfficer";
    private const string Root = "/api/cmp/v1";

    private readonly ApiHostFactory _factory = new(database.AppConnectionString);

    public void Dispose() => _factory.Dispose();

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> CallAsync(HttpMethod method, string path, object? body = null, string roles = Officer)
    {
        using var client = _factory.CreateClient();
        return await SendAsync(client, method, Root + path, body, roles: roles);
    }

    private static readonly string[] UnknownObligation = ["OBL-NOPE"];

    private static string Code() => "OBL-T" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private static string Ctl() => "CTL-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    [Fact]
    public async Task An_obligation_is_created_listed_filtered_by_target_and_updated_with_the_version()
    {
        var code = Code();
        var req = "REQ-CMP-" + Random.Shared.Next(1000, 9999);
        var (created, one) = await CallAsync(HttpMethod.Post, "/obligations/create", new
        {
            code,
            title = "Keep a complaints register",
            source = "Act 88/2016",
            links = new object[] { new { targetType = "REQ", targetId = req, targetMoscow = "must" }, new { targetType = "REQ", targetId = req }, new { targetType = "CLOCK", targetId = "CMP_COMPLAINT_FINAL" } },
        });
        created.StatusCode.ShouldBe(HttpStatusCode.OK, one?.ToJsonString());
        one.Text("status").ShouldBe("ACTIVE");
        one.Text("recordVersion").ShouldBe("1");
        one!["links"]!.AsArray().Count.ShouldBe(2);

        var (dup, dupBody) = await CallAsync(HttpMethod.Post, "/obligations/create", new { code, title = "x", source = "y" });
        dup.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        dupBody.Text("code").ShouldBe("CMP-ERR-OBLIGATION-EXISTS");

        var (_, got) = await CallAsync(HttpMethod.Get, "/obligations/" + code);
        got.Text("title").ShouldBe("Keep a complaints register");

        var (_, filtered) = await CallAsync(HttpMethod.Get, "/obligations?targetId=" + req);
        filtered!["items"]!.AsArray().Count.ShouldBe(1);
        filtered.Text("items.0.code").ShouldBe(code);

        var (updated, two) = await CallAsync(HttpMethod.Post, "/obligations/update", new { code, expectedVersion = 1, ownerRole = "DPO", links = new object[] { new { targetType = "REQ", targetId = req } } });
        updated.StatusCode.ShouldBe(HttpStatusCode.OK, two?.ToJsonString());
        two.Text("recordVersion").ShouldBe("2");
        two.Text("ownerRole").ShouldBe("DPO");
        two!["links"]!.AsArray().Count.ShouldBe(1);

        var (stale, staleBody) = await CallAsync(HttpMethod.Post, "/obligations/update", new { code, expectedVersion = 1, title = "late" });
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        staleBody.Text("code").ShouldBe("CMP-ERR-STALE-VERSION");

        var (noReason, _) = await CallAsync(HttpMethod.Post, "/obligations/update", new { code, expectedVersion = 2, status = "RETIRED" });
        noReason.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var (retired, three) = await CallAsync(HttpMethod.Post, "/obligations/update", new { code, expectedVersion = 2, status = "RETIRED", reason = "Repealed" });
        retired.StatusCode.ShouldBe(HttpStatusCode.OK, three?.ToJsonString());
        three.Text("status").ShouldBe("RETIRED");
        var (back, _) = await CallAsync(HttpMethod.Post, "/obligations/update", new { code, expectedVersion = 3, status = "ACTIVE" });
        back.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Bad_codes_links_and_roles_are_refused()
    {
        (await CallAsync(HttpMethod.Post, "/obligations/create", new { code = "gdpr", title = "t", source = "s" })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var (badReq, body) = await CallAsync(HttpMethod.Post, "/obligations/create", new { code = Code(), title = "t", source = "s", links = new object[] { new { targetType = "REQ", targetId = "nonsense" } } });
        badReq.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        body.Text("code").ShouldBe("CMP-ERR-REQ-UNKNOWN");
        var (noControl, ctl) = await CallAsync(HttpMethod.Post, "/obligations/create", new { code = Code(), title = "t", source = "s", links = new object[] { new { targetType = "CONTROL", targetId = "CTL-NOPE" } } });
        noControl.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        ctl.Text("code").ShouldBe("CMP-ERR-CONTROL-UNKNOWN");
        (await CallAsync(HttpMethod.Get, "/obligations/OBL-MISSING")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CallAsync(HttpMethod.Post, "/obligations/create", new { code = Code(), title = "t", source = "s" }, "Staff.MigrationManager")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Once_controls_are_registered_evidence_must_name_a_registered_control()
    {
        var control = Ctl();
        var req = "REQ-CMP-" + Random.Shared.Next(1000, 9999);
        var (created, body) = await CallAsync(HttpMethod.Post, "/controls/create", new { controlId = control, title = "Monthly complaint review", frequency = "monthly", requirementIds = new[] { req } });
        created.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("frequency").ShouldBe("MONTHLY");
        (await CallAsync(HttpMethod.Post, "/controls/create", new { controlId = control, title = "again", frequency = "ANNUAL" })).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CallAsync(HttpMethod.Post, "/controls/create", new { controlId = Ctl(), title = "t", frequency = "SOMETIMES" })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var (linked, _) = await CallAsync(HttpMethod.Post, "/obligations/create", new { code = Code(), title = "t", source = "s", links = new object[] { new { targetType = "CONTROL", targetId = control } } });
        linked.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (_, list) = await CallAsync(HttpMethod.Get, "/controls");
        list!["items"]!.AsArray().Count.ShouldBeGreaterThanOrEqualTo(1);

        var good = new { requirementId = req, controlId = control, title = "Review minutes", evidenceType = "DOCUMENT", contentRef = "doc:1" };
        var (ok, okBody) = await CallAsync(HttpMethod.Post, "/evidence/submit", new { records = new object[] { good } });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, okBody?.ToJsonString());

        var (unknown, unknownBody) = await CallAsync(HttpMethod.Post, "/evidence/submit", new { records = new object[] { new { requirementId = req, controlId = "CTL-UNREGISTERED", title = "t", evidenceType = "DOCUMENT" } } });
        unknown.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        unknownBody.Text("code").ShouldBe("CMP-ERR-CONTROL-UNKNOWN");
    }

    [Fact]
    public async Task A_regulatory_change_moves_from_new_through_assessment_and_the_state_machine_holds()
    {
        var code = Code();
        (await CallAsync(HttpMethod.Post, "/obligations/create", new { code, title = "t", source = "s" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (taken, one) = await CallAsync(HttpMethod.Post, "/regulatory-changes/intake", new { title = "New circular on complaints", source = "Bank of Greece", effectiveDate = "2027-03-01", obligationCodes = new[] { code } });
        taken.StatusCode.ShouldBe(HttpStatusCode.OK, one?.ToJsonString());
        one.Text("status").ShouldBe("NEW");
        var id = one.Text("changeId");

        (await CallAsync(HttpMethod.Post, "/regulatory-changes/intake", new { title = "t", source = "s", obligationCodes = UnknownObligation })).Body.Text("code").ShouldBe("CMP-ERR-OBLIGATION-UNKNOWN");
        (await CallAsync(HttpMethod.Post, "/regulatory-changes/intake", new { title = "t", source = "s", effectiveDate = "01/03/2027" })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var (early, earlyBody) = await CallAsync(HttpMethod.Post, "/regulatory-changes/triage", new { changeId = id, decision = "ASSESSED", assessment = "x", impactLevel = "LOW" });
        early.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        earlyBody.Text("code").ShouldBe("CMP-ERR-CHANGE-STATE");

        var (started, two) = await CallAsync(HttpMethod.Post, "/regulatory-changes/triage", new { changeId = id, decision = "START_ASSESSMENT" });
        started.StatusCode.ShouldBe(HttpStatusCode.OK, two?.ToJsonString());
        two.Text("status").ShouldBe("IN_ASSESSMENT");

        (await CallAsync(HttpMethod.Post, "/regulatory-changes/triage", new { changeId = id, decision = "ASSESSED", assessment = "x" })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var (done, three) = await CallAsync(HttpMethod.Post, "/regulatory-changes/triage", new { changeId = id, decision = "ASSESSED", assessment = "Reply template must change", impactLevel = "medium" });
        done.StatusCode.ShouldBe(HttpStatusCode.OK, three?.ToJsonString());
        three.Text("status").ShouldBe("ASSESSED");
        three.Text("impactLevel").ShouldBe("MEDIUM");

        (await CallAsync(HttpMethod.Post, "/regulatory-changes/triage", new { changeId = id, decision = "NOT_APPLICABLE", assessment = "x" })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await CallAsync(HttpMethod.Post, "/regulatory-changes/triage", new { changeId = Guid.NewGuid(), decision = "START_ASSESSMENT" })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var (_, list) = await CallAsync(HttpMethod.Get, "/regulatory-changes?status=ASSESSED");
        list!["items"]!.AsArray().Count.ShouldBe(1);
    }
}
