using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.IntegrationTests.Party;
using CoreIns.IntegrationTests.Product;
using CoreIns.Modules.Finance.Services;
using Npgsql;
using static CoreIns.IntegrationTests.Finance.FinanceSlice;

namespace CoreIns.IntegrationTests.Finance;

/// <summary>BO-FIN-05: the close evidence pack is refused before the soft close, sealed into the archive after it, and its hash is stable for unchanged evidence.</summary>
public sealed class EvidencePackTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Period = "2026-11";
    private const string FinanceRole = "Staff.Finance";
    private static readonly string[] Tasks = ["INTAKE_EXCEPTIONS", "RECONCILIATIONS", "EARNING_RUN", "MANUAL_JOURNALS"];
    private ApiHostFactory _factory = null!;
    private HttpClient _client = null!;
    private NpgsqlDataSource _db = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new ApiHostFactory(database.AppConnectionString);
        _client = _factory.CreateClient();
        _db = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        var (response, body) = await ProductApi.ImportAsync(_client, ProductApi.Seed("MOTOR-FIN"));
        response.IsSuccessStatusCode.ShouldBeTrue(body?.ToJsonString());
        await database.ExecuteAsSuperuserAsync(
            $"""
            DELETE FROM fin.period_close_task WHERE period_id IN (SELECT period_id FROM fin.financial_period WHERE legal_entity_id = '{ApiHostFactory.LegalEntityId}' AND period_code = '{Period}');
            UPDATE fin.financial_period SET status = 'OPEN', soft_closed_by = NULL, soft_closed_at = NULL, locked_by = NULL, locked_at = NULL, lock_count = 0,
                reopen_requested_by = NULL, reopen_requested_at = NULL, reopen_reason = NULL
             WHERE legal_entity_id = '{ApiHostFactory.LegalEntityId}' AND period_code = '{Period}';
            """, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(string path, string user, object body, string roles = FinanceRole)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        request.Headers.AcceptLanguage.ParseAdd("en");
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Content = JsonContent.Create(body);
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private Task<(HttpResponseMessage Response, JsonNode? Body)> PackAsync(string user = "anna", string roles = FinanceRole) =>
        SendAsync("/api/fin/v1/close/evidence-pack", user, new { period = Period, reason = "audit file" }, roles);

    [Fact]
    public async Task Pack_is_refused_before_soft_close_and_sealed_with_a_stable_hash_after_it()
    {
        var (open, openBody) = await PackAsync();
        open.StatusCode.ShouldBe((HttpStatusCode)422, openBody?.ToJsonString());
        openBody!["code"]!.GetValue<string>().ShouldBe("FIN-ERR-GATES-FAILED");
        (await PackAsync(roles: PartyApi.Underwriter)).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (earning, earningBody) = await SendAsync("/api/fin/v1/earning/run", "anna", new { asOf = "2026-11-30" });
        earning.StatusCode.ShouldBe(HttpStatusCode.OK, earningBody?.ToJsonString());
        foreach (var task in Tasks)
        {
            (await SendAsync("/api/fin/v1/close/sign-off", "anna", new { period = Period, task })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await SendAsync("/api/fin/v1/close/soft-close", "anna", new { period = Period, reason = "month end" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (first, firstBody) = await PackAsync();
        first.StatusCode.ShouldBe(HttpStatusCode.OK, firstBody?.ToJsonString());
        firstBody!["state"]!.GetValue<string>().ShouldBe("SOFT_CLOSED");
        firstBody["created"]!.GetValue<bool>().ShouldBeTrue();
        var pack = firstBody["pack"]!;
        var hash = pack["sha256"]!.GetValue<string>();
        hash.Length.ShouldBe(64);
        pack["entries"]!.AsArray().Select(e => e!["name"]!.GetValue<string>()).ShouldContain("trial-balance.csv");
        pack["entries"]!.AsArray().Select(e => e!["name"]!.GetValue<string>()).ShouldContain("manual-journals.csv");

        // The same evidence gives the same pack, also once the period is locked.
        var (again, againBody) = await PackAsync("carl");
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        againBody!["created"]!.GetValue<bool>().ShouldBeFalse();
        againBody["pack"]!["packId"]!.GetValue<string>().ShouldBe(pack["packId"]!.GetValue<string>());
        (await SendAsync("/api/fin/v1/close/lock", "bob", new { period = Period, reason = "all clear" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (locked, lockedBody) = await PackAsync();
        locked.StatusCode.ShouldBe(HttpStatusCode.OK, lockedBody?.ToJsonString());
        lockedBody!["state"]!.GetValue<string>().ShouldBe("LOCKED");
        lockedBody["pack"]!["sha256"]!.GetValue<string>().ShouldBe(hash);
        lockedBody["created"]!.GetValue<bool>().ShouldBeFalse();

        (await ScalarAsync<long>(_db, $"SELECT count(*) FROM fin.close_evidence_pack WHERE period_code = '{Period}'")).ShouldBe(1);
        (await ScalarAsync<long>(_db, "SELECT count(*) FROM plt.audit_event WHERE operation = 'fin.Close.evidencePack' AND outcome = 'Succeeded' AND reason = 'audit file'")).ShouldBeGreaterThanOrEqualTo(1);
    }
}

/// <summary>BO-FIN-05: the archive builder depends on the facts alone.</summary>
public sealed class EvidencePackBuilderTests
{
    private static EvidenceInput Input(string debit = "10.00") => new(
        "2026-11", "EUR",
        [new EvidenceBalance("LOCAL", "1100", debit, "0.00", debit), new EvidenceBalance("LOCAL", "4000", "0.00", debit, "-" + debit)],
        [new EvidenceSignOff("EARNING_RUN", "SIGNED_OFF", "anna", "2026-11-30T10:00:00Z", "ok, with \"quotes\"", false)],
        [],
        [],
        [new EvidenceManualJournalLine("MJ000001", "POSTED", "LOCAL", "2026-11-05", "EUR", "accrual", "TICKET-1", "anna", "2026-11-05T08:00:00Z", "bob", "2026-11-05T09:00:00Z", null, 1, "1100", "DEBIT", "10.00")]);

    [Fact]
    public void The_same_facts_give_the_same_bytes_and_a_changed_fact_a_new_hash()
    {
        var a = EvidencePackBuilder.Build(Input());
        var b = EvidencePackBuilder.Build(Input());
        a.Content.ShouldBe(b.Content);
        a.Sha256.ShouldBe(b.Sha256);
        EvidencePackBuilder.Build(Input("11.00")).Sha256.ShouldNotBe(a.Sha256);

        using var zip = new ZipArchive(new MemoryStream(a.Content), ZipArchiveMode.Read);
        zip.Entries.Select(e => e.FullName).ShouldBe(["trial-balance.csv", "signoffs.csv", "reconciliation-runs.csv", "reconciliation-breaks.csv", "manual-journals.csv", "manifest.json"]);
        a.Entries.Single(e => e.Name == "trial-balance.csv").Rows.ShouldBe(2);
        using var reader = new StreamReader(zip.GetEntry("signoffs.csv")!.Open());
        reader.ReadToEnd().ShouldContain("\"ok, with \"\"quotes\"\"\"");
    }
}
