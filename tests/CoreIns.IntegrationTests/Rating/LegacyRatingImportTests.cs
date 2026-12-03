using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Rating;

/// <summary>
/// BO-RAT-13: <c>rat.LegacyRating.import</c> (read-only legacy rating records for the renewal comparison) and <c>rat.Dsar.export</c> over HTTP on a real
/// PostgreSQL. Every source key is unique per test and every count is scoped to it (the class shares one database).
/// </summary>
public sealed class LegacyRatingImportTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Importer = "Staff.MigrationManager";
    private const string Import = "/api/rat/v1/legacy-ratings/import";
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

    private static string NewKey() => "LEG-" + Guid.NewGuid().ToString("N");

    private static JsonObject Money(string amount) => new() { ["amount"] = amount, ["currency"] = "EUR" };

    private static JsonObject Breakdown(string key, string premium = "420.50", bool coverages = true, Guid? policyId = null)
    {
        var body = new JsonObject
        {
            ["sourceKey"] = key,
            ["productCode"] = "MOTOR-GR",
            ["ratedOn"] = "2026-06-01",
            ["legacyPremium"] = Money(premium),
            ["legacyTaxTotal"] = Money("63.08"),
            ["factors"] = new JsonArray(
                new JsonObject { ["code"] = "BONUS_MALUS", ["value"] = "0.85", ["label"] = "No-claims discount" },
                new JsonObject { ["code"] = "AGE_LOADING", ["value"] = "1.10" }),
        };
        if (coverages)
        {
            body["coverages"] = new JsonArray(
                new JsonObject { ["coverageCode"] = "MTPL", ["premium"] = Money("300.00") },
                new JsonObject { ["coverageCode"] = "GLASS", ["premium"] = Money("120.50") });
        }

        if (policyId is { } id)
        {
            body["policyId"] = id.ToString();
        }

        return body;
    }

    private static JsonObject Request(params JsonObject[] breakdowns) =>
        new() { ["legacyBreakdowns"] = new JsonArray(breakdowns.Select(b => b.DeepClone()).ToArray()) };

    private async Task<long> CountAsync(params string[] keys)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = dataSource.CreateCommand("SELECT count(*) FROM rat.legacy_rating WHERE source_key = ANY(@keys)");
        command.Parameters.AddWithValue("keys", keys);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task Import_stores_the_legacy_premium_split_and_factors_as_a_migration_record_linked_to_the_policy()
    {
        var key = NewKey();
        var policy = Guid.NewGuid();
        var (response, body) = await SendAsync(_client, HttpMethod.Post, Import, Request(Breakdown(key, policyId: policy)), Importer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("dryRun").ShouldBe("false");
        body.Text("imported").ShouldBe("1");
        body.Text("alreadyImported").ShouldBe("0");
        body.Text("items.0.sourceKey").ShouldBe(key);
        body.Text("items.0.status").ShouldBe("IMPORTED");

        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = dataSource.CreateCommand(
            "SELECT policy_id, product_code, currency, legacy_premium, legacy_tax_total, origin, batch_id, jsonb_array_length(coverages), jsonb_array_length(factors), legacy_rating_id " +
            "FROM rat.legacy_rating WHERE source_key = @key");
        command.Parameters.AddWithValue("key", key);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        (await reader.ReadAsync(Ct)).ShouldBeTrue();
        reader.GetGuid(0).ShouldBe(policy);
        reader.GetString(1).ShouldBe("MOTOR-GR");
        reader.GetString(2).ShouldBe("EUR");
        reader.GetDecimal(3).ShouldBe(420.50m);
        reader.GetDecimal(4).ShouldBe(63.08m);
        reader.GetString(5).ShouldBe("MIGRATION");
        reader.GetGuid(6).ToString().ShouldBe(body.Text("batchId"));
        reader.GetInt32(7).ShouldBe(2);
        reader.GetInt32(8).ShouldBe(2);
        reader.GetGuid(9).ToString().ShouldBe(body.Text("items.0.legacyRatingId"));
    }

    [Fact]
    public async Task A_dry_run_reports_what_would_be_imported_and_writes_nothing()
    {
        var (one, two) = (NewKey(), NewKey());
        var (response, body) = await SendAsync(_client, HttpMethod.Post, Import + "?dryRun=true", Request(Breakdown(one), Breakdown(two, coverages: false)), Importer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("dryRun").ShouldBe("true");
        body.Text("imported").ShouldBe("2");
        body.Text("items.0.status").ShouldBe("WOULD_IMPORT");
        body.Text("items.1.status").ShouldBe("WOULD_IMPORT");
        (await CountAsync(one, two)).ShouldBe(0);
    }

    [Fact]
    public async Task Importing_the_same_source_key_again_is_answered_ALREADY_IMPORTED_and_changes_nothing()
    {
        var (known, fresh) = (NewKey(), NewKey());
        var (first, firstBody) = await SendAsync(_client, HttpMethod.Post, Import, Request(Breakdown(known)), Importer);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, firstBody?.ToJsonString());

        // A new Idempotency-Key and a different premium for the known key: the stored record stays, the new key is imported.
        var (second, secondBody) = await SendAsync(_client, HttpMethod.Post, Import, Request(Breakdown(known, premium: "999.00", coverages: false), Breakdown(fresh)), Importer);
        second.StatusCode.ShouldBe(HttpStatusCode.OK, secondBody?.ToJsonString());
        secondBody.Text("imported").ShouldBe("1");
        secondBody.Text("alreadyImported").ShouldBe("1");
        secondBody.Text("items.0.status").ShouldBe("ALREADY_IMPORTED");
        secondBody.Text("items.0.legacyRatingId").ShouldBe(firstBody.Text("items.0.legacyRatingId"));
        secondBody.Text("items.1.status").ShouldBe("IMPORTED");
        (await CountAsync(known, fresh)).ShouldBe(2);

        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = dataSource.CreateCommand("SELECT legacy_premium FROM rat.legacy_rating WHERE source_key = @key");
        command.Parameters.AddWithValue("key", known);
        ((decimal)(await command.ExecuteScalarAsync(Ct))!).ShouldBe(420.50m);
    }

    [Fact]
    public async Task A_replay_with_the_same_idempotency_key_returns_the_first_answer()
    {
        var key = NewKey();
        var idempotencyKey = Guid.NewGuid();
        var (_, first) = await SendAsync(_client, HttpMethod.Post, Import, Request(Breakdown(key)), Importer, idempotencyKey);
        var (response, replay) = await SendAsync(_client, HttpMethod.Post, Import, Request(Breakdown(key)), Importer, idempotencyKey);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, replay?.ToJsonString());
        replay.Text("items.0.status").ShouldBe("IMPORTED");
        replay.Text("batchId").ShouldBe(first.Text("batchId"));
        (await CountAsync(key)).ShouldBe(1);
    }

    [Fact]
    public async Task An_invalid_breakdown_refuses_the_whole_request_and_nothing_is_stored()
    {
        var (good, bad, negative) = (NewKey(), NewKey(), NewKey());
        var (response, problem) = await SendAsync(_client, HttpMethod.Post, Import,
            Request(Breakdown(good), Breakdown(bad, premium: "421.50"), Breakdown(negative, premium: "-1.00", coverages: false)), Importer);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, problem?.ToJsonString());
        problem!.ToJsonString().ShouldContain("RAT-ERR-IMPORT-INVALID");
        problem.ToJsonString().ShouldContain(bad);
        problem.ToJsonString().ShouldContain(negative);
        (await CountAsync(good, bad, negative)).ShouldBe(0);
    }

    [Fact]
    public async Task A_source_key_twice_in_one_request_is_refused()
    {
        var key = NewKey();
        var (response, problem) = await SendAsync(_client, HttpMethod.Post, Import, Request(Breakdown(key), Breakdown(key)), Importer);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, problem?.ToJsonString());
        problem!.ToJsonString().ShouldContain("RAT-ERR-IMPORT-INVALID");
        (await CountAsync(key)).ShouldBe(0);
    }

    [Fact]
    public async Task A_premium_with_more_decimals_than_the_currency_has_is_refused_not_rounded()
    {
        var key = NewKey();
        var (response, problem) = await SendAsync(_client, HttpMethod.Post, Import, Request(Breakdown(key, premium: "420.505", coverages: false)), Importer);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, problem?.ToJsonString());
        (await CountAsync(key)).ShouldBe(0);
    }

    [Fact]
    public async Task An_empty_request_is_a_validation_error_and_only_the_migration_roles_may_import()
    {
        var (empty, _) = await SendAsync(_client, HttpMethod.Post, Import, new JsonObject { ["legacyBreakdowns"] = new JsonArray() }, Importer);
        empty.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        var (denied, _) = await SendAsync(_client, HttpMethod.Post, Import, Request(Breakdown(NewKey())), Underwriter);
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Dsar_export_of_a_party_without_worksheets_reports_NotHeld_and_is_limited_to_compliance()
    {
        var party = Guid.NewGuid();
        var (response, body) = await SendAsync(_client, HttpMethod.Post, "/api/rat/v1/dsar/export", new { partyId = party }, "Staff.ComplianceOfficer");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("module").ShouldBe("RAT");
        body.Text("outcomes.0.recordClass").ShouldBe("RATING_WORKSHEET");
        body.Text("outcomes.0.kind").ShouldBe("NotHeld");
        body.Text("exportPayload").ShouldContain(party.ToString());

        var (denied, _) = await SendAsync(_client, HttpMethod.Post, "/api/rat/v1/dsar/export", new { partyId = party }, Underwriter);
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (invalid, _) = await SendAsync(_client, HttpMethod.Post, "/api/rat/v1/dsar/export", new { partyId = Guid.Empty }, "Staff.ComplianceOfficer");
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
