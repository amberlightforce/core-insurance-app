using System.Net;
using System.Text.Json.Nodes;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Compliance;

/// <summary>BO-CMP-10 annual returns (A1004) through the real Host: generate from the policy source SPI, validation, maker-checker, submission, receipt, amendment, fail-closed defaults.</summary>
public sealed class AnnualReturnTests(PostgresFixture database) : ReturnTestBase(database), IClassFixture<PostgresFixture>
{
    private const string Root = "/api/cmp/v1/annual-returns";

    private static FakePolicySource Source(int year, string registrationSuffix = "") => new(
    [
        FakePolicySource.Policy("POL-" + year + "-1", AfmA, "ATAK-1", new DateOnly(year, 1, 1), new DateOnly(year, 12, 31), "REG-" + year + "-1" + registrationSuffix),
        FakePolicySource.Policy("POL-" + year + "-2", AfmB, "ATAK-2", new DateOnly(year, 3, 1), new DateOnly(year, 12, 31), "REG-" + year + "-2" + registrationSuffix, "FIRE"),
    ]);

    private async Task<(HttpClient Client, string Id)> GenerateAsync(int year, FakePolicySource? source = null, bool production = false, object? extra = null)
    {
        var client = Client(source ?? Source(year), production);
        var body = await Ok(client, $"{Root}/generate", extra ?? new { returnType = "A1004", referencePeriod = year.ToString() }, "maker");
        return (client, body.Text("annualReturn.returnId"));
    }

    [Fact]
    public async Task Generate_builds_a_draft_from_the_source_and_keeps_the_rules_unverified()
    {
        var (client, id) = await GenerateAsync(2031);

        var (response, got) = await Call(client, HttpMethod.Get, $"{Root}/{id}", "maker");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, got?.ToJsonString());
        got.Text("annualReturn.status").ShouldBe("DRAFT");
        got.Text("annualReturn.recordCount").ShouldBe("2");
        got.Text("annualReturn.blockingCount").ShouldBe("0");
        got.Text("annualReturn.rulesLegalStatus").ShouldBe("Unverified");
        got.Text("annualReturn.dueDate").ShouldBe("2032-01-10");
        got.Text("annualReturn.number").ShouldBe("RET-A1004-2031");
        got!["annualReturn"]!["findings"]!.AsArray().Any(f => f.Text("code") == "RULES_UNVERIFIED" && f.Text("severity") == "WARNING").ShouldBeTrue();
        got["annualReturn"]!["controlTotals"]!.AsArray().Single(t => t.Text("name") == "insuredCapitalTotal").Text("value").ShouldBe("240001.00");

        var (_, lines) = await Call(client, HttpMethod.Get, $"{Root}/{id}/lines?limit=1", "maker");
        lines!["items"]!.AsArray().Count.ShouldBe(1);
        lines.Text("items.0.holderAfmMasked").ShouldBe("******216");
        lines.Text("nextCursor").ShouldNotBeNullOrEmpty();
        var (_, second) = await Call(client, HttpMethod.Get, $"{Root}/{id}/lines?limit=1&cursor={lines.Text("nextCursor")}", "maker");
        second.Text("items.0.lineNo").ShouldBe("2");

        // One active return per type and period.
        await Fails(client, $"{Root}/generate", new { returnType = "A1004", referencePeriod = "2031" }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-RETURN-EXISTS");
        var (_, list) = await Call(client, HttpMethod.Get, $"{Root}/query?referencePeriod=2031", "maker");
        list!["items"]!.AsArray().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Without_a_policy_source_generate_fails_closed()
    {
        var client = Client(null);
        await Fails(client, $"{Root}/generate", new { returnType = "A1004", referencePeriod = "2030" }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-RETURN-SOURCE-UNAVAILABLE");
    }

    [Fact]
    public async Task Blocking_findings_stop_the_approval_request()
    {
        var bad = FakePolicySource.Policy("POL-2032-1", "123456789", "ATAK-9", new DateOnly(2032, 1, 1), new DateOnly(2032, 12, 31), "REG-DUP") with { Street = null, Floor = " " };
        var dup = FakePolicySource.Policy("POL-2032-2", AfmA, "ATAK-8", new DateOnly(2032, 1, 1), new DateOnly(2032, 12, 31), "REG-DUP");
        var (client, id) = await GenerateAsync(2032, new FakePolicySource([bad, dup]));

        var (_, got) = await Call(client, HttpMethod.Get, $"{Root}/{id}", "maker");
        var codes = got!["annualReturn"]!["findings"]!.AsArray().Select(f => f.Text("code")).ToList();
        codes.ShouldContain("AFM_CHECK_DIGIT");
        codes.ShouldContain("MISSING_FIELD");
        codes.ShouldContain("DUPLICATE_REGISTRATION");
        int.Parse(got.Text("annualReturn.blockingCount")).ShouldBeGreaterThanOrEqualTo(4);

        await Fails(client, $"{Root}/approve", new { id, decision = "REQUEST" }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-VALIDATION-BLOCKING");

        // An empty source is a blocking finding, not a pass.
        var (empty, emptyId) = await GenerateAsync(2034, new FakePolicySource([]));
        var (_, emptyGot) = await Call(empty, HttpMethod.Get, $"{Root}/{emptyId}", "maker");
        emptyGot!["annualReturn"]!["findings"]!.AsArray().Any(f => f.Text("code") == "EMPTY_RETURN").ShouldBeTrue();
        await Fails(empty, $"{Root}/approve", new { id = emptyId, decision = "REQUEST" }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-VALIDATION-BLOCKING");
    }

    [Fact]
    public async Task A_return_goes_from_draft_to_acknowledged_with_a_second_user_approving_and_can_be_amended()
    {
        var (client, id) = await GenerateAsync(2033);

        var validated = await Ok(client, $"{Root}/validate", new { id }, "maker");
        validated.Text("annualReturn.status").ShouldBe("DRAFT");

        await Fails(client, $"{Root}/submit", new { id, channel = "MANUAL_UPLOAD", filingReference = "X" }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-RETURN-STATE");

        var requested = await Ok(client, $"{Root}/approve", new { id, decision = "REQUEST", comment = "Please check" }, "maker");
        requested.Text("annualReturn.status").ShouldBe("READY");
        requested.Text("annualReturn.approvalStatus").ShouldBe("PENDING");
        await Fails(client, $"{Root}/validate", new { id }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-RETURN-STATE");
        await Fails(client, $"{Root}/submit", new { id, channel = "MANUAL_UPLOAD", filingReference = "X" }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-RETURN-NOT-APPROVED");

        // Maker is not checker.
        await Fails(client, $"{Root}/approve", new { id, decision = "APPROVE" }, "maker", HttpStatusCode.Forbidden, "CMP-ERR-APPROVAL-SAME-USER");

        var approved = await Ok(client, $"{Root}/approve", new { id, decision = "APPROVE", comment = "Checked against the policy records" }, "checker");
        approved.Text("annualReturn.approvalStatus").ShouldBe("APPROVED");
        approved.Text("annualReturn.approvedBy").ShouldBe("checker");

        var submitted = await Ok(client, $"{Root}/submit", new { id, channel = "MANUAL_UPLOAD", filingReference = "AADE-2033-1" }, "maker");
        submitted.Text("annualReturn.status").ShouldBe("SUBMITTED");
        (await CountAsync($"SELECT count(*) FROM plt.outbox_message WHERE aggregate_id = '{id}' AND event_type = 'AnnualReturnSubmitted'")).ShouldBe(1);
        await Fails(client, $"{Root}/submit", new { id, channel = "MANUAL_UPLOAD", filingReference = "AADE-2" }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-RETURN-STATE");

        var received = await Ok(client, $"{Root}/record-receipt", new { id, outcome = "ACKNOWLEDGED", reference = "PROT-77" }, "maker");
        received.Text("annualReturn.status").ShouldBe("ACKNOWLEDGED");
        received.Text("annualReturn.receiptReference").ShouldBe("PROT-77");

        var amended = await Ok(client, $"{Root}/amend", new { id, reason = "Corrected construction year" }, "maker");
        amended.Text("annualReturn.version").ShouldBe("2");
        amended.Text("annualReturn.status").ShouldBe("DRAFT");
        amended.Text("annualReturn.amendedFromId").ShouldBe(id);
        amended.Text("annualReturn.number").ShouldBe("RET-A1004-2033-V2");
        var (_, old) = await Call(client, HttpMethod.Get, $"{Root}/{id}", "maker");
        old.Text("annualReturn.status").ShouldBe("SUPERSEDED");
        old!["annualReturn"]!["history"]!.AsArray().Count.ShouldBeGreaterThanOrEqualTo(5);
        await Fails(client, $"{Root}/amend", new { id, reason = "again" }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-RETURN-STATE");
    }

    [Fact]
    public async Task A_rejected_approval_returns_the_return_to_draft()
    {
        var (client, id) = await GenerateAsync(2035);
        await Ok(client, $"{Root}/approve", new { id, decision = "REQUEST" }, "maker");
        var rejected = await Ok(client, $"{Root}/approve", new { id, decision = "REJECT", comment = "Capital looks wrong" }, "checker");
        rejected.Text("annualReturn.status").ShouldBe("DRAFT");
        rejected.Text("annualReturn.approvalStatus").ShouldBe("NONE");
    }

    [Fact]
    public async Task Production_refuses_to_approve_a_return_on_unverified_rules()
    {
        var (client, id) = await GenerateAsync(2036, production: true);
        await Fails(client, $"{Root}/approve", new { id, decision = "REQUEST" }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-RETURN-RULES-UNVERIFIED");
    }

    [Fact]
    public async Task A_generated_return_is_linked_to_a_tracker_submission_as_tax_return_evidence()
    {
        var client = Client(Source(2037));
        var created = await Ok(client, "/api/cmp/v1/submissions", new { submissionType = "ANNUAL_RETURN", regulator = "AADE", periodLabel = "2037" }, "maker");
        var submissionId = created.Text("submission.submissionId");

        var generated = await Ok(client, $"{Root}/generate", new { returnType = "A1004", referencePeriod = "2037", submissionId }, "maker");
        generated.Text("annualReturn.submissionId").ShouldBe(submissionId);

        var (_, submission) = await Call(client, HttpMethod.Get, $"/api/cmp/v1/submissions/{submissionId}", "maker");
        submission.Text("submission.status").ShouldBe("IN_PREPARATION");
        submission.Text("submission.evidence.0.kind").ShouldBe("TAX_RETURN");
        submission.Text("submission.evidence.0.refId").ShouldBe(generated.Text("annualReturn.returnId"));
    }
}
