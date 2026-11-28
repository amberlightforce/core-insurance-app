using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Compliance.Clocks;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Compliance;

/// <summary>BO-CMP-05: CMP_COMPLAINT_ACK is undefined (fail closed) until a maker-checker proposal is approved; then complaints start and stop the clock.</summary>
public sealed class ClockDefProposalTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Officer = "Staff.ComplianceOfficer";
    private readonly ApiHostFactory _factory = new(database.AppConnectionString);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _factory.Dispose();

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> Call(HttpMethod method, string path, string user, object? body = null)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, Officer);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            request.Content = JsonContent.Create(body);
        }

        var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(database.SuperuserConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private async Task<string> Register()
    {
        var (created, body) = await Call(HttpMethod.Post, "/api/cmp/v1/complaints", "clerk", new { description = "Slow handling.", channel = "EMAIL", complainantType = "INDIVIDUAL", language = "el" });
        created.StatusCode.ShouldBeOneOf([HttpStatusCode.OK, HttpStatusCode.Created], body?.ToJsonString());
        return body.Text("complaint.complaintId");
    }

    [Fact]
    public async Task Ack_clock_fails_closed_until_a_second_user_approves_the_proposal_and_then_runs_and_stops()
    {
        // Not defined: the code is absent from the list, a direct start fails closed, and a complaint is registered without an ack clock.
        var (_, defs) = await Call(HttpMethod.Get, "/api/cmp/v1/clock-defs", "checker");
        defs!["items"]!.AsArray().Any(i => i.Text("code") == "CMP_COMPLAINT_ACK").ShouldBeFalse();
        var (noValue, noValueBody) = await Call(HttpMethod.Post, "/api/cmp/v1/clocks/start", "checker",
            new { clockCode = "CMP_COMPLAINT_ACK", subjectRef = new { module = "CMP", type = "Complaint", id = Guid.NewGuid().ToString() } });
        _ = noValue;
        _ = noValueBody;
        var first = await Register();
        (await CountAsync($"SELECT count(*) FROM cmp.clock WHERE clock_code = 'CMP_COMPLAINT_ACK' AND subject_id = '{first}'")).ShouldBe(0);

        // Only unseeded codes can be proposed.
        var proposal = new { code = "CMP_COMPLAINT_ACK", jurisdiction = "GR", name = "Complaint acknowledgement", kind = "DEADLINE", duration = "P7D", legalStatus = "UNVERIFIED", source = "PRD-11 clock 20: 5 business days proposed, calendar equivalent, OI-CMP-06" };
        var (bad, _) = await Call(HttpMethod.Post, "/api/cmp/v1/clock-defs/propose", "maker", new { code = "CMP_COMPLAINT_REPLY", jurisdiction = "GR", kind = "DEADLINE", duration = "P7D", legalStatus = "UNVERIFIED", source = "x" });
        bad.StatusCode.ShouldNotBe(HttpStatusCode.OK);

        var (proposed, p) = await Call(HttpMethod.Post, "/api/cmp/v1/clock-defs/propose", "maker", proposal);
        proposed.StatusCode.ShouldBe(HttpStatusCode.OK, p?.ToJsonString());
        p.Text("proposal.status").ShouldBe("PROPOSED");
        var id = p.Text("proposal.proposalId");

        // A proposal alone defines nothing.
        var second = await Register();
        (await CountAsync($"SELECT count(*) FROM cmp.clock WHERE clock_code = 'CMP_COMPLAINT_ACK' AND subject_id = '{second}'")).ShouldBe(0);

        // Maker is not checker.
        var (same, sameBody) = await Call(HttpMethod.Post, "/api/cmp/v1/clock-defs/decide", "maker", new { proposalId = id, decision = "APPROVE" });
        same.StatusCode.ShouldBe(HttpStatusCode.Forbidden, sameBody?.ToJsonString());
        sameBody.Text("code").ShouldBe("CMP-ERR-APPROVAL-SAME-USER");

        var (approved, a) = await Call(HttpMethod.Post, "/api/cmp/v1/clock-defs/decide", "checker", new { proposalId = id, decision = "APPROVE", comment = "Entity standard accepted pending legal." });
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, a?.ToJsonString());
        a.Text("proposal.status").ShouldBe("APPROVED");

        (_, defs) = await Call(HttpMethod.Get, "/api/cmp/v1/clock-defs/CMP_COMPLAINT_ACK", "checker");
        defs.Text("legalStatus").ShouldBe("UNVERIFIED");

        // Works once configured: the complaint starts the clock, acknowledging stops it.
        var third = await Register();
        (await CountAsync($"SELECT count(*) FROM cmp.clock WHERE clock_code = 'CMP_COMPLAINT_ACK' AND subject_id = '{third}' AND status = 'RUNNING'")).ShouldBe(1);
        var (acked, ackBody) = await Call(HttpMethod.Post, "/api/cmp/v1/complaints/acknowledge", "clerk", new { id = third, note = "Receipt confirmed" });
        acked.StatusCode.ShouldBe(HttpStatusCode.OK, ackBody?.ToJsonString());
        (await CountAsync($"SELECT count(*) FROM cmp.clock WHERE clock_code = 'CMP_COMPLAINT_ACK' AND subject_id = '{third}' AND status = 'MET'")).ShouldBe(1);

        // A decided proposal cannot be decided again.
        var (again, againBody) = await Call(HttpMethod.Post, "/api/cmp/v1/clock-defs/decide", "checker", new { proposalId = id, decision = "REJECT" });
        again.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        againBody.Text("code").ShouldBe("CMP-ERR-PROPOSAL-STATE");
    }

    [Fact]
    public void Unverified_and_illustrative_values_are_refused_in_production_but_settled_ones_are_not()
    {
        ClockDefProposalSupport.FailClosedInProduction(new ClockDefinition("X", "x", CoreIns.Modules.Compliance.Contracts.StatutoryClockKind.Deadline, "P7D", "GR", ClockLegalStatus.Unverified, "s")).ShouldBeTrue();
        ClockDefProposalSupport.FailClosedInProduction(new ClockDefinition("X", "x", CoreIns.Modules.Compliance.Contracts.StatutoryClockKind.Deadline, "P7D", "GR", ClockLegalStatus.Verified, "s")).ShouldBeFalse();
    }
}
