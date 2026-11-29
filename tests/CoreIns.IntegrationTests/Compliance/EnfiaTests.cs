using System.Net;
using System.Text.Json.Nodes;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Compliance;

/// <summary>BO-CMP-10 ENFIA confirmations through the real Host: import, match proposal (cover days, required risks), analyst decision, transmission by a different user.</summary>
public sealed class EnfiaTests(PostgresFixture database) : ReturnTestBase(database), IClassFixture<PostgresFixture>
{
    private const string Root = "/api/cmp/v1/enfia-confirmations";

    /// <summary>Four requests of one year: full cover, 60 days only, a policy without flood, and an owner without a policy.</summary>
    private static (FakePolicySource Source, object[] Items) Scenario(int year)
    {
        var source = new FakePolicySource(
        [
            FakePolicySource.Policy("P-FULL-" + year, AfmA, "ATAK-FULL", new DateOnly(year, 1, 1), new DateOnly(year, 12, 31), "R1"),
            FakePolicySource.Policy("P-SHORT-" + year, AfmB, "ATAK-SHORT", new DateOnly(year, 11, 1), new DateOnly(year, 12, 31), "R2"),
            FakePolicySource.Policy("P-NOFLOOD-" + year, AfmC, "ATAK-NOFLOOD", new DateOnly(year, 1, 1), new DateOnly(year, 12, 31), "R3", "EARTHQUAKE", "FIRE"),
        ]);
        object[] items =
        [
            new { taxpayerAfm = AfmA, propertyId = "ATAK-FULL" },
            new { taxpayerAfm = AfmB, propertyId = "ATAK-SHORT" },
            new { taxpayerAfm = AfmC, propertyId = "ATAK-NOFLOOD" },
            new { taxpayerAfm = "090000045", propertyId = "ATAK-NONE", declaredPolicyNumber = "NOPE" },
        ];
        return (source, items);
    }

    private static JsonNode Find(JsonNode? body, string property) =>
        body!["confirmations"]!.AsArray().Single(c => c.Text("propertyId") == property)!;

    private async Task<(HttpClient Client, JsonNode? Proposed)> ProposedAsync(int year, bool production = false)
    {
        var (source, items) = Scenario(year);
        var client = Client(source, production);
        var imported = await Ok(client, $"{Root}/import", new { referenceYear = year, items }, "maker");
        var batch = imported.Text("batchId");
        var proposed = await Ok(client, $"{Root}/propose", new { batchId = batch }, "maker");
        return (client, proposed);
    }

    [Fact]
    public async Task Import_keeps_a_request_once_and_refuses_an_invalid_tax_number()
    {
        var client = Client(null);
        await Fails(client, $"{Root}/import", new { referenceYear = 2051, items = new object[] { new { taxpayerAfm = "123456789", propertyId = "X" } } }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-VALIDATION-BLOCKING");

        var first = await Ok(client, $"{Root}/import", new { referenceYear = 2051, items = new object[] { new { taxpayerAfm = AfmA, propertyId = "ATAK-DUP" } } }, "maker");
        first!["confirmations"]!.AsArray().Count.ShouldBe(1);
        first.Text("confirmations.0.taxpayerAfmMasked").ShouldBe("******216");
        first.Text("confirmations.0.status").ShouldBe("IMPORTED");
        first.Text("confirmations.0.rulesLegalStatus").ShouldBe("Unverified");
        first.Text("confirmations.0.dueDate").ShouldBe("2052-02-28");

        var again = await Ok(client, $"{Root}/import", new { referenceYear = 2051, items = new object[] { new { taxpayerAfm = AfmA, propertyId = "ATAK-DUP" } } }, "maker");
        again!["confirmations"]!.AsArray().Count.ShouldBe(0);
        again.Text("duplicateCount").ShouldBe("1");

        // Without a policy source no match is proposed (fail closed).
        await Fails(client, $"{Root}/propose", new { batchId = first.Text("batchId") }, "maker", HttpStatusCode.UnprocessableEntity, "CMP-ERR-RETURN-SOURCE-UNAVAILABLE");
    }

    [Fact]
    public async Task Propose_confirms_only_with_enough_cover_days_and_all_required_risks()
    {
        var (client, proposed) = await ProposedAsync(2052);

        var full = Find(proposed, "ATAK-FULL");
        full.Text("proposal").ShouldBe("CONFIRM");
        full.Text("coverDays").ShouldBe("366");
        full.Text("matchedPolicyNumber").ShouldBe("P-FULL-2052");

        var shortCover = Find(proposed, "ATAK-SHORT");
        shortCover.Text("proposal").ShouldBe("DECLINE");
        shortCover.Text("coverDays").ShouldBe("61");
        shortCover.Text("requiredCoverDays").ShouldBe("90");

        Find(proposed, "ATAK-NOFLOOD").Text("proposal").ShouldBe("DECLINE");
        var none = Find(proposed, "ATAK-NONE");
        none.Text("proposal").ShouldBe("NONE");
        none.Text("status").ShouldBe("PROPOSED");

        var (_, list) = await Call(client, HttpMethod.Get, $"{Root}/query?referenceYear=2052&status=PROPOSED", "maker");
        list!["items"]!.AsArray().Count.ShouldBe(4);
    }

    [Fact]
    public async Task An_analyst_cannot_confirm_without_a_confirming_match_and_a_different_user_transmits()
    {
        var (client, proposed) = await ProposedAsync(2053);
        var full = Find(proposed, "ATAK-FULL").Text("confirmationId");
        var shortCover = Find(proposed, "ATAK-SHORT").Text("confirmationId");
        var none = Find(proposed, "ATAK-NONE").Text("confirmationId");

        // CONFIRM needs a confirming proposal or a named policy that meets the cover rule; DECLINE needs a reason.
        await Fails(client, $"{Root}/decide", new { decisions = new object[] { new { id = none, decision = "CONFIRM" } } }, "analyst", HttpStatusCode.UnprocessableEntity, "CMP-ERR-VALIDATION-BLOCKING");
        await Fails(client, $"{Root}/decide", new { decisions = new object[] { new { id = shortCover, decision = "CONFIRM", policyNumber = "P-SHORT-2053" } } }, "analyst", HttpStatusCode.UnprocessableEntity, "CMP-ERR-VALIDATION-BLOCKING");
        await Fails(client, $"{Root}/decide", new { decisions = new object[] { new { id = shortCover, decision = "DECLINE" } } }, "analyst", HttpStatusCode.UnprocessableEntity, "CMP-ERR-VALIDATION-BLOCKING");
        await Fails(client, $"{Root}/transmit", new { ids = new[] { full }, channel = "MANUAL_PORTAL" }, "analyst", HttpStatusCode.UnprocessableEntity, "CMP-ERR-ENFIA-STATE");

        var decided = await Ok(client, $"{Root}/decide", new
        {
            decisions = new object[]
            {
                new { id = full, decision = "CONFIRM" },
                new { id = shortCover, decision = "DECLINE", reason = "Only 61 cover days" },
            },
        }, "analyst");
        decided!["confirmations"]!.AsArray().All(c => c.Text("status") == "DECIDED").ShouldBeTrue();
        await Fails(client, $"{Root}/decide", new { decisions = new object[] { new { id = full, decision = "DECLINE", reason = "twice" } } }, "analyst", HttpStatusCode.UnprocessableEntity, "CMP-ERR-ENFIA-STATE");

        // Maker is not checker.
        await Fails(client, $"{Root}/transmit", new { ids = new[] { full, shortCover }, channel = "MANUAL_PORTAL" }, "analyst", HttpStatusCode.Forbidden, "CMP-ERR-APPROVAL-SAME-USER");

        var sent = await Ok(client, $"{Root}/transmit", new { ids = new[] { full, shortCover }, channel = "MANUAL_PORTAL", acknowledgementReference = "ACK-1" }, "sender");
        sent!["confirmations"]!.AsArray().All(c => c.Text("status") == "TRANSMITTED" && c.Text("transmittedBy") == "sender" && c.Text("acknowledgementReference") == "ACK-1").ShouldBeTrue();
        await Fails(client, $"{Root}/transmit", new { ids = new[] { full }, channel = "MANUAL_PORTAL" }, "sender", HttpStatusCode.UnprocessableEntity, "CMP-ERR-ENFIA-STATE");
    }

    [Fact]
    public async Task An_analyst_can_name_the_policy_of_an_unmatched_request_when_it_meets_the_rule()
    {
        var year = 2054;
        var source = new FakePolicySource([FakePolicySource.Policy("P-MANUAL", AfmA, "OTHER-ATAK", new DateOnly(year, 1, 1), new DateOnly(year, 12, 31), "R9")]);
        var client = Client(source);
        var imported = await Ok(client, $"{Root}/import", new { referenceYear = year, items = new object[] { new { taxpayerAfm = AfmA, propertyId = "TYPO-ATAK" } } }, "maker");
        var proposed = await Ok(client, $"{Root}/propose", new { batchId = imported.Text("batchId") }, "maker");
        proposed.Text("confirmations.0.proposal").ShouldBe("NONE");
        var id = proposed.Text("confirmations.0.confirmationId");

        // A policy of another holder does not count.
        await Fails(client, $"{Root}/decide", new { decisions = new object[] { new { id, decision = "CONFIRM", policyNumber = "UNKNOWN" } } }, "analyst", HttpStatusCode.UnprocessableEntity, "CMP-ERR-VALIDATION-BLOCKING");
        var decided = await Ok(client, $"{Root}/decide", new { decisions = new object[] { new { id, decision = "CONFIRM", policyNumber = "P-MANUAL", reason = "Property id typo at the authority" } } }, "analyst");
        decided.Text("confirmations.0.matchedPolicyNumber").ShouldBe("P-MANUAL");
        decided.Text("confirmations.0.decision").ShouldBe("CONFIRM");
        decided.Text("confirmations.0.coverDays").ShouldBe("365");
    }

    [Fact]
    public async Task Production_refuses_to_transmit_on_unverified_rules()
    {
        var (client, proposed) = await ProposedAsync(2055, production: true);
        var full = Find(proposed, "ATAK-FULL").Text("confirmationId");
        await Ok(client, $"{Root}/decide", new { decisions = new object[] { new { id = full, decision = "CONFIRM" } } }, "analyst");
        await Fails(client, $"{Root}/transmit", new { ids = new[] { full }, channel = "MANUAL_PORTAL" }, "sender", HttpStatusCode.UnprocessableEntity, "CMP-ERR-RETURN-RULES-UNVERIFIED");
    }
}
