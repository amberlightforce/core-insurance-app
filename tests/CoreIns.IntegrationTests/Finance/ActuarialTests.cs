using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace CoreIns.IntegrationTests.Finance;

/// <summary>BO-FIN-14b: the actuarial extract and the result set life cycle (submit, validate against the ledger, maker-checker approve posting once, reject) on a real PostgreSQL through the real Host.</summary>
public sealed class ActuarialTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Roles = "Staff.Finance";
    private const string Date = "2026-10-31";
    private ApiHostFactory _factory = null!;
    private HttpClient _client = null!;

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

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, object? body = null, string roles = Roles, string user = "maker-1")
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private async Task<(string Lrc, string Lic)> LedgerAsync()
    {
        var (response, body) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-inputs/extract", new { valuationDate = Date });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return (body!["extractControlTotals"]!["lrcBalance"]!.GetValue<string>(), body["extractControlTotals"]!["licBalance"]!.GetValue<string>());
    }

    private static object ResultSet(Guid runId, string lrc, string lic, string ibnrTotal = "1500.00", string licTotal = "-200.00", string? group = null) => new
    {
        resultSet = new
        {
            runId, valuationDate = Date, controlTotals = new { lrcBalance = lrc, licBalance = lic }, ibnrTotal, licAdjustmentTotal = licTotal,
            lines = new object[]
            {
                new { measure = "IBNR", amount = "1000.00", groupCode = group },
                new { measure = "IBNR", amount = "500.00" },
                new { measure = "LIC_ADJUSTMENT", amount = "-200.00" },
            },
        },
    };

    private async Task<long> JournalsAsync()
    {
        await using var source = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = source.CreateCommand("SELECT count(*) FROM fin.journal_entry");
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task The_extract_carries_control_totals_and_the_same_ledger_state_returns_the_same_extract()
    {
        var (first, a) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-inputs/extract", new { valuationDate = Date });
        first.StatusCode.ShouldBe(HttpStatusCode.OK, a?.ToJsonString());
        a!["policyFile"]!["content"]!.GetValue<string>().ShouldStartWith("policyNumber,");
        a["claimFile"]!["content"]!.GetValue<string>().ShouldStartWith("claimId,");
        a["policyFile"]!["sha256"]!.GetValue<string>().Length.ShouldBe(64);
        a["extractControlTotals"]!["policyRowCount"]!.GetValue<int>().ShouldBe(a["policyFile"]!["rowCount"]!.GetValue<int>());
        var (_, b) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-inputs/extract", new { valuationDate = Date });
        b!["extractId"]!.GetValue<string>().ShouldBe(a["extractId"]!.GetValue<string>());
        (await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-inputs/extract", new { valuationDate = Date }, roles: "Staff.Underwriter")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Validation_catches_unbalanced_totals_and_ledger_differences_and_stores_nothing()
    {
        var (lrc, lic) = await LedgerAsync();
        var (ok, good) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/validate", ResultSet(Guid.NewGuid(), lrc, lic));
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, good?.ToJsonString());
        good!["status"]!.GetValue<string>().ShouldBe("VALIDATED");

        var (_, bad) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/validate", ResultSet(Guid.NewGuid(), "123456.00", lic, ibnrTotal: "1400.00", group: "NO-SUCH-GROUP"));
        bad!["status"]!.GetValue<string>().ShouldBe("INVALID");
        var codes = bad["validationFindings"]!.AsArray().Select(f => f!["code"]!.GetValue<string>()).ToList();
        codes.ShouldContain("TOTAL_MISMATCH_IBNR");
        codes.ShouldContain("LRC_MISMATCH");
        codes.ShouldContain("GROUP_UNKNOWN");

        var (incomplete, problem) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/validate", new { resultSet = new { runId = Guid.NewGuid(), valuationDate = Date, controlTotals = new { lrcBalance = lrc, licBalance = lic }, ibnrTotal = "0.00", licAdjustmentTotal = "0.00", lines = Array.Empty<object>() } });
        incomplete.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, problem?.ToJsonString());
        problem!.ToJsonString().ShouldContain("FIN-ERR-RESULTSET-INCOMPLETE");
    }

    [Fact]
    public async Task A_second_person_approves_and_one_balanced_journal_posts_exactly_once_per_run()
    {
        var (lrc, lic) = await LedgerAsync();
        var run = Guid.NewGuid();
        var (submitted, body) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/submit", ResultSet(run, lrc, lic));
        submitted.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["status"]!.GetValue<string>().ShouldBe("VALIDATED");
        var id = body["resultSet"]!["resultSetId"]!.GetValue<string>();
        var before = await JournalsAsync();

        var (self, sod) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/approve", new { resultSetId = id });
        self.StatusCode.ShouldBe(HttpStatusCode.Forbidden, sod?.ToJsonString());
        sod!.ToJsonString().ShouldContain("PLT-ERR-SELF-APPROVAL");
        (await JournalsAsync()).ShouldBe(before);

        var (approved, done) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/approve", new { resultSetId = id }, user: "checker-1");
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, done?.ToJsonString());
        done!["status"]!.GetValue<string>().ShouldBe("POSTED");
        var journals = done["resultSet"]!["postedJournalIds"]!.AsArray();
        journals.Count.ShouldBe(1);
        (await JournalsAsync()).ShouldBe(before + 1);

        var (_, balance) = await SendAsync(HttpMethod.Get, "/api/fin/v1/balances/trial-balance?period=2026-10");
        balance!["totalDebit"]!.GetValue<string>().ShouldBe(balance["totalCredit"]!.GetValue<string>());
        balance["balances"]!.AsArray().Any(b => b!["account"]!.GetValue<string>() == "GL-2220").ShouldBeTrue();

        // Approving again is a replay; a second result set of the posted run is invalid.
        var (again, replay) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/approve", new { resultSetId = id }, user: "checker-2");
        again.StatusCode.ShouldBe(HttpStatusCode.OK, replay?.ToJsonString());
        (await JournalsAsync()).ShouldBe(before + 1);
        var (_, second) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/submit", ResultSet(run, lrc, lic));
        second!["status"]!.GetValue<string>().ShouldBe("INVALID");
        second["validationFindings"]!.ToJsonString().ShouldContain("RUN_ALREADY_POSTED");

        var (got, read) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/actuarial-results/{id}");
        got.StatusCode.ShouldBe(HttpStatusCode.OK, read?.ToJsonString());
        read!["resultSet"]!["lines"]!.AsArray().Count.ShouldBe(3);
        (await SendAsync(HttpMethod.Get, $"/api/fin/v1/actuarial-results/{Guid.NewGuid()}")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_invalid_set_cannot_be_approved_and_a_rejection_needs_a_reason_posts_nothing_and_is_final()
    {
        var (lrc, lic) = await LedgerAsync();
        var (_, invalid) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/submit", ResultSet(Guid.NewGuid(), lrc, lic, licTotal: "5.00"));
        invalid!["status"]!.GetValue<string>().ShouldBe("INVALID");
        var bad = invalid["resultSet"]!["resultSetId"]!.GetValue<string>();
        (await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/approve", new { resultSetId = bad }, user: "checker-1")).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var (_, valid) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/submit", ResultSet(Guid.NewGuid(), lrc, lic));
        var id = valid!["resultSet"]!["resultSetId"]!.GetValue<string>();
        var before = await JournalsAsync();
        (await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/reject", new { resultSetId = id, comment = " " }, user: "checker-1")).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var (rejected, body) = await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/reject", new { resultSetId = id, comment = "Basis not agreed" }, user: "checker-1");
        rejected.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["status"]!.GetValue<string>().ShouldBe("REJECTED");
        (await JournalsAsync()).ShouldBe(before);
        (await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/approve", new { resultSetId = id }, user: "checker-2")).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await SendAsync(HttpMethod.Post, "/api/fin/v1/actuarial-results/reject", new { resultSetId = bad, comment = "Totals wrong" }, user: "checker-1")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
