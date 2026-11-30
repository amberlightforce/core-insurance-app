using System.Net;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Documents;

/// <summary>BO-DOC-11: <c>doc.Subject.export/restrict/erase</c> over HTTP. DOC records are statutory: erase restricts, nothing is deleted.</summary>
public sealed class SubjectRightsTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Dpo = "Staff.ComplianceOfficer";
    private readonly ApiHostFactory _factory = new(database.AppConnectionString);

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task<long> CountAsync(string sql, Guid party)
    {
        await using var source = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = source.CreateCommand(sql);
        command.Parameters.AddWithValue("p", party);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<Guid> SeedDocumentAsync(HttpClient client)
    {
        var party = Guid.CreateVersion7();
        var key = Guid.NewGuid().ToString("N")[..10];
        var item = new
        {
            itemKey = key,
            documentType = "DT-WITHDRAWAL-ACK",
            subject = new { module = "POL", type = "Policy", id = "P-" + key },
            recipientPartyId = party,
            placeholders = new Dictionary<string, string> { ["customerName"] = "Maria", ["policyNo"] = "POL1", ["withdrawalDate"] = "2026-10-02" },
        };
        var (response, body) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/request-batch", new { batchKey = "SR-" + key, items = new[] { item } }, roles: "Platform.Admin");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("createdCount").ShouldBe("1");
        return party;
    }

    [Fact]
    public async Task Export_returns_the_package_and_writes_nothing()
    {
        using var client = _factory.CreateClient();
        var party = await SeedDocumentAsync(client);

        var (response, body) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/subject/export", new { partyId = party }, roles: Dpo);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("module").ShouldBe("DOC");
        body.Text("outcomes.0.recordClass").ShouldBe("POLICY_DOCUMENT");
        body.Text("outcomes.0.recordCount").ShouldBe("1");
        body.Text("exportPayload").ShouldContain("WITHDRAWAL");
        (await CountAsync("SELECT count(*) FROM doc.dsar_restriction WHERE party_id = @p", party)).ShouldBe(0);
    }

    [Fact]
    public async Task Restrict_and_erase_keep_the_records_and_add_one_restriction_per_class()
    {
        using var client = _factory.CreateClient();
        var party = await SeedDocumentAsync(client);

        var (restricted, body) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/subject/restrict",
            new { partyId = party, scope = new { reason = "OBJECTION", retentionEnd = "2035-12-31" } }, roles: Dpo);
        restricted.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("outcomes.0.kind").ShouldBe("Restricted");
        body.Text("outcomes.0.retentionEnd").ShouldBe("2035-12-31");

        var (erased, erase) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/subject/erase", new { partyId = party, scope = new { approvedBy = "dpo-2" } }, roles: Dpo);
        erased.StatusCode.ShouldBe(HttpStatusCode.OK, erase?.ToJsonString());
        erase.Text("outcomes.0.kind").ShouldBe("Restricted");

        // Tombstone, not delete: the document stays and the restriction row is not duplicated by the second call.
        (await CountAsync("SELECT count(*) FROM doc.document WHERE recipient_party_id = @p", party)).ShouldBe(1);
        (await CountAsync("SELECT count(*) FROM doc.dsar_restriction WHERE party_id = @p AND record_class = 'POLICY_DOCUMENT'", party)).ShouldBe(1);
    }

    [Fact]
    public async Task A_party_without_records_is_not_held_and_bad_calls_are_refused()
    {
        using var client = _factory.CreateClient();
        var unknown = Guid.CreateVersion7();
        var (response, body) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/subject/erase", new { partyId = unknown }, roles: Dpo);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("outcomes.0.kind").ShouldBe("NotHeld");
        (await CountAsync("SELECT count(*) FROM doc.dsar_restriction WHERE party_id = @p", unknown)).ShouldBe(0);

        var (empty, _) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/subject/restrict", new { partyId = Guid.Empty }, roles: Dpo);
        empty.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/subject/export", new { partyId = unknown }, roles: "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/subject/erase", new { partyId = unknown }, roles: "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
