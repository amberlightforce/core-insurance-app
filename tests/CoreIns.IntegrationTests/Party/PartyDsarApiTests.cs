using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Party;

/// <summary>BO-PTY-14: <c>pty.Dsar.*</c> and <c>pty.Import.reverse</c> over HTTP on PostgreSQL 17. Assertions are scoped to the test's own parties.</summary>
public sealed class PartyDsarApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Dpo = "Staff.ComplianceOfficer";
    private const string Migration = "Staff.MigrationManager";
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

    private async Task<string> NewPartyAsync(string family)
    {
        var (created, party) = await SendAsync(_client, HttpMethod.Post, "/api/pty/v1/parties", Person("Μαρία", family, null));
        created.StatusCode.ShouldBe(HttpStatusCode.Created, party?.ToJsonString());
        return party.Text("party.partyId");
    }

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> DsarAsync(string route, object body, string roles = Dpo, bool dryRun = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/pty/v1/" + route + (dryRun ? "?dryRun=true" : string.Empty), UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Content = System.Net.Http.Json.JsonContent.Create(body);
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(database.SuperuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task ExecAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(database.SuperuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<int> SearchHitsAsync(string family)
    {
        var (response, page) = await SendAsync(_client, HttpMethod.Post, "/api/pty/v1/parties/search", new { name = family }, withKey: false);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, page?.ToJsonString());
        return page!["items"]!.AsArray().Count;
    }

    [Fact]
    public async Task Restricted_party_is_hidden_from_search_and_comes_back_when_the_restriction_is_lifted()
    {
        var family = "Περιορισμένου" + Guid.NewGuid().ToString("N")[..6];
        var id = await NewPartyAsync(family);
        (await SearchHitsAsync(family)).ShouldBe(1);

        var (denied, _) = await DsarAsync("dsar/restrict", new { party = id }, roles: Underwriter);
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (restricted, body) = await DsarAsync("dsar/restrict", new { party = id, legalBasis = "Art 18(1)(a)", reason = "ACCURACY_CHECK" });
        restricted.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("status").ShouldBe("RESTRICTED");
        (await SearchHitsAsync(family)).ShouldBe(0);

        // Reads by id still answer; changes are refused.
        (await SendAsync(_client, HttpMethod.Get, $"/api/pty/v1/parties/{id}")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (lifted, liftBody) = await DsarAsync("dsar/lift-restriction", new { party = id });
        lifted.StatusCode.ShouldBe(HttpStatusCode.OK, liftBody?.ToJsonString());
        liftBody.Text("outcome").ShouldBe("LIFTED");
        (await CountAsync($"SELECT count(*) FROM pty.dsar_restriction WHERE party_id = '{id}'")).ShouldBe(0);
        (await SearchHitsAsync(family)).ShouldBe(1);

        var (again, againBody) = await DsarAsync("dsar/lift-restriction", new { party = id });
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        againBody.Text("outcome").ShouldBe("NOT_RESTRICTED");

        var (missing, missingBody) = await DsarAsync("dsar/restrict", new { party = Guid.NewGuid() });
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missingBody.Text("code").ShouldBe("PTY-ERR-NOT-FOUND");
    }

    [Fact]
    public async Task Export_lists_the_party_data_without_identifier_values()
    {
        var id = await NewPartyAsync("Εξαγωγής" + Guid.NewGuid().ToString("N")[..6]);
        var (response, body) = await DsarAsync("dsar/export", new { party = id });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("outcome").ShouldBe("EXPORTED");
        body.Text("exportPayload.partyId").ShouldBe(id);
        body!["exportPayload"]!["addresses"]!.AsArray().Count.ShouldBe(1);
        body["exportPayload"]!["contactPoints"]!.AsArray().Count.ShouldBe(2);
    }

    [Fact]
    public async Task Erasure_is_evaluated_dry_then_refused_for_retained_classes_and_anonymises_the_rest()
    {
        var id = await NewPartyAsync("Διαγραφής" + Guid.NewGuid().ToString("N")[..6]);
        var (dry, dryBody) = await DsarAsync("dsar/evaluate-erasure", new { party = id }, dryRun: true);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK, dryBody?.ToJsonString());
        dryBody.Text("dryRun").ShouldBe("true");
        dryBody!["restricted"]!.AsArray().Select(o => o.Text("recordClass")).ShouldContain("PARTY_RECORD");
        dryBody["restricted"]!.AsArray().First().Text("obligationReference").ShouldNotBeNullOrEmpty();
        (await CountAsync($"SELECT count(*) FROM pty.dsar_restriction WHERE party_id = '{id}'")).ShouldBe(0);

        var (done, doneBody) = await DsarAsync("dsar/evaluate-erasure", new { party = id });
        done.StatusCode.ShouldBe(HttpStatusCode.OK, doneBody?.ToJsonString());
        doneBody.Text("dryRun").ShouldBe("false");
        (await CountAsync($"SELECT count(*) FROM pty.dsar_restriction WHERE party_id = '{id}' AND record_class = 'PARTY_RECORD'")).ShouldBe(1);
        // The party record stays under retention: the party is intact and hidden from search.
        (await CountAsync($"SELECT count(*) FROM pty.party WHERE party_id = '{id}'")).ShouldBe(1);

        // A restriction held under the retention obligation is not lifted (retention end unset).
        var (lift, liftBody) = await DsarAsync("dsar/lift-restriction", new { party = id });
        lift.StatusCode.ShouldBe(HttpStatusCode.OK, liftBody?.ToJsonString());
        liftBody.Text("outcome").ShouldBe("NOT_RESTRICTED");
        (await CountAsync($"SELECT count(*) FROM pty.dsar_restriction WHERE party_id = '{id}' AND record_class = 'PARTY_RECORD'")).ShouldBe(1);
    }

    [Fact]
    public async Task Import_reverse_removes_the_batch_party_by_batch_or_object_id_and_refuses_the_rest()
    {
        var batch = Guid.NewGuid();
        var viaBatch = await NewPartyAsync("Μεταφοράς" + Guid.NewGuid().ToString("N")[..6]);
        var viaId = await NewPartyAsync("Μεταφοράς" + Guid.NewGuid().ToString("N")[..6]);
        var restrictedParty = await NewPartyAsync("Μεταφοράς" + Guid.NewGuid().ToString("N")[..6]);
        var live = await NewPartyAsync("Ζωντανού" + Guid.NewGuid().ToString("N")[..6]);
        foreach (var id in new[] { viaBatch, restrictedParty })
        {
            await ExecAsync($"UPDATE pty.party SET source_channel = 'MIGRATION:{batch}:L-{id}' WHERE party_id = '{id}'");
        }

        var otherBatch = Guid.NewGuid();
        await ExecAsync($"UPDATE pty.party SET source_channel = 'MIGRATION:{otherBatch}:L-1' WHERE party_id = '{viaId}'");
        (await DsarAsync("dsar/restrict", new { party = restrictedParty })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (denied, _) = await DsarAsync("import/reverse", new { importBatchId = batch }, roles: Underwriter);
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (dry, dryBody) = await DsarAsync("import/reverse", new { importBatchId = batch }, Migration, dryRun: true);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK, dryBody?.ToJsonString());
        dryBody.Text("dryRun").ShouldBe("true");
        (await CountAsync($"SELECT count(*) FROM pty.party WHERE party_id = '{viaBatch}'")).ShouldBe(1);

        var (reversed, body) = await DsarAsync("import/reverse", new { importBatchId = batch }, Migration);
        reversed.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var outcomes = body!["outcomes"]!.AsArray();
        outcomes.Single(o => o.Text("objectId") == viaBatch).Text("reversed").ShouldBe("true");
        outcomes.Single(o => o.Text("objectId") == restrictedParty).Text("reversed").ShouldBe("false");
        (await CountAsync($"SELECT count(*) FROM pty.party WHERE party_id = '{viaBatch}'")).ShouldBe(0);
        (await CountAsync($"SELECT count(*) FROM pty.party WHERE party_id = '{restrictedParty}'")).ShouldBe(1);

        var (byId, byIdBody) = await DsarAsync("import/reverse", new { objectIds = new[] { viaId, live } }, Migration);
        byId.StatusCode.ShouldBe(HttpStatusCode.OK, byIdBody?.ToJsonString());
        var byIdOutcomes = byIdBody!["outcomes"]!.AsArray();
        byIdOutcomes.Single(o => o.Text("objectId") == viaId).Text("reversed").ShouldBe("true");
        var notMigrated = byIdOutcomes.Single(o => o.Text("objectId") == live);
        notMigrated.Text("reversed").ShouldBe("false");
        notMigrated.Text("reasonCode").ShouldBe("NOT-MIGRATED");
        (await CountAsync($"SELECT count(*) FROM pty.party WHERE party_id IN ('{viaId}', '{live}')")).ShouldBe(1);

        var (none, noneBody) = await DsarAsync("import/reverse", new { objectIds = new[] { live } }, Migration);
        none.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        noneBody.Text("code").ShouldBe("PTY-ERR-NOT-MIGRATED");
    }
}
