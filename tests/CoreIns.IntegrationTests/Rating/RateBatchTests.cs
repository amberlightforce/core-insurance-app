using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Rating.Contracts;
using CoreIns.Modules.Rating.Services;
using CoreIns.SharedKernel.Json;
using CoreIns.Testing.Contracts.Fakes.Market;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;
using static CoreIns.IntegrationTests.Rating.RatingTestSupport;

namespace CoreIns.IntegrationTests.Rating;

/// <summary>
/// BO-RAT-01: batch rating over HTTP on a real PostgreSQL. The worker pass is driven directly (<see cref="RatingBatchWorkerRunner"/>), the way the
/// worker role runs it. The MKT double supplies the (synthetic) tax configuration; every rate is illustrative test data (D-SLC-04).
/// </summary>
public sealed class RateBatchTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Staff = "Staff.Underwriter";
    private ApiHostFactory _baseFactory = null!;
    private WebApplicationFactory<Program> _factory = null!;
    private FakeMarketConfigurationService _market = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _baseFactory = new ApiHostFactory(database.AppConnectionString);
        _market = MarketFake();
        _factory = WithMarket(_baseFactory, _market);
        _client = _factory.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        await _baseFactory.DisposeAsync();
    }

    private static JsonObject Item(string key, string value = "15000.00", params string[] coverages) => new()
    {
        ["itemKey"] = key,
        ["request"] = JsonNode.Parse(JsonSerializer.Serialize(RateRequest(RiskTree(value: value, coverages: coverages)), SharedKernelJson.Options)),
    };

    private static JsonObject Batch(IEnumerable<JsonObject> items, string? priority = null, string? origin = null)
    {
        var body = new JsonObject { ["items"] = new JsonArray(items.Select(i => i.DeepClone()).ToArray()) };
        if (priority is not null)
        {
            body["priorityClass"] = priority;
        }

        if (origin is not null)
        {
            body["origin"] = origin;
        }

        return body;
    }

    private async Task<string> SubmitAsync(JsonObject body, Guid? key = null)
    {
        var (response, result) = await SendAsync(_client, HttpMethod.Post, "/api/rat/v1/rates/rate-batch", body, Staff, key);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, result?.ToJsonString());
        result.Text("status").ShouldBe("QUEUED");
        return result.Text("batchId");
    }

    private async Task<JsonNode> GetAsync(string batchId, HttpClient? client = null)
    {
        var (response, body) = await SendAsync(client ?? _client, HttpMethod.Get, $"/api/rat/v1/rates/get-batch?batchId={batchId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body!;
    }

    private async Task<List<JsonNode>> AllResultsAsync(string batchId, int limit)
    {
        var all = new List<JsonNode>();
        string? cursor = null;
        do
        {
            var url = $"/api/rat/v1/rates/get-batch-results?batchId={batchId}&limit={limit}" + (cursor is null ? string.Empty : $"&cursor={Uri.EscapeDataString(cursor)}");
            var (response, body) = await SendAsync(_client, HttpMethod.Get, url);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
            all.AddRange(body!["items"]!.AsArray().Select(i => i!));
            cursor = body["nextCursor"]?.GetValue<string>();
        }
        while (cursor is not null);
        return all;
    }

    private async Task<int> RunWorkerAsync(int? maxChunks = null) =>
        await _factory.Services.GetRequiredService<RatingBatchWorkerRunner>().RunAsync(maxChunks, Ct);

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = dataSource.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    // REQ-RAT-002, -054..056: 50 items, one invalid: the batch is accepted at once, the worker rates it, the invalid item fails alone, results page by cursor,
    // and every rated item's worksheet is the one a single rat.Rate.rate gives for the same request.
    [Fact]
    public async Task A_batch_of_fifty_with_one_invalid_item_is_rated_by_the_worker_and_each_worksheet_equals_a_single_rate()
    {
        var items = Enumerable.Range(1, 50)
            .Select(i => i == 17 ? Item($"item-{i}", "15000.00", "NOT-A-COVERAGE") : Item($"item-{i}", (10000 + (i * 100)).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)))
            .ToList();
        var key = Guid.NewGuid();
        var batchId = await SubmitAsync(Batch(items), key);
        (await SubmitAsync(Batch(items), key)).ShouldBe(batchId); // a replay with the same Idempotency-Key is the same batch

        var queued = await GetAsync(batchId);
        queued.Text("status").ShouldBe("QUEUED");
        queued["itemCount"]!.GetValue<int>().ShouldBe(50);
        queued["pendingCount"]!.GetValue<int>().ShouldBe(50);

        (await RunWorkerAsync()).ShouldBeGreaterThanOrEqualTo(1);

        var done = await GetAsync(batchId);
        done.Text("status").ShouldBe("COMPLETED_WITH_ERRORS");
        done["ratedCount"]!.GetValue<int>().ShouldBe(49);
        done["failedCount"]!.GetValue<int>().ShouldBe(1);
        done["pendingCount"]!.GetValue<int>().ShouldBe(0);
        done["finishedAt"].ShouldNotBeNull();

        var results = await AllResultsAsync(batchId, limit: 20); // three pages: 20, 20, 10
        results.Count.ShouldBe(50);
        results.Select(r => r["seq"]!.GetValue<int>()).ShouldBe(Enumerable.Range(1, 50));
        var failed = results.Single(r => r.Text("outcome") == "FAILED");
        failed.Text("itemKey").ShouldBe("item-17");
        failed.Text("errorCode").ShouldStartWith("RAT-ERR-");
        failed["worksheetId"].ShouldBeNull();

        var (_, failedOnly) = await SendAsync(_client, HttpMethod.Get, $"/api/rat/v1/rates/get-batch-results?batchId={batchId}&outcome=FAILED");
        failedOnly!["items"]!.AsArray().Count.ShouldBe(1);

        await using var scope = Scope(_factory.Services);
        var single = scope.ServiceProvider.GetRequiredService<IRatingRateService>();
        foreach (var result in results.Where(r => r.Text("outcome") == "RATED"))
        {
            var request = JsonSerializer.Deserialize<CoreIns.Modules.Rating.Contracts.Api.RateRateRequest>(
                items[result["seq"]!.GetValue<int>() - 1]["request"]!.ToJsonString(), SharedKernelJson.Options)!;
            var expected = await single.RateAsync(request, Ct);
            result.Text("worksheetId").ShouldBe(expected.WorksheetId.Value);
            result["grossTotal"]!["amount"]!.ToString().ShouldBe(expected.GrossTotal!.Value.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        }

        (await ScalarAsync<long>($"SELECT count(*) FROM rat.worksheet w JOIN rat.rate_batch_item i ON i.worksheet_id = w.worksheet_id WHERE i.batch_id = '{batchId}'"))
            .ShouldBe(49);
    }

    // The cancel stops the items nobody rated yet; the rated ones keep their worksheet; a second cancel changes nothing.
    [Fact]
    public async Task Cancelling_a_batch_mid_run_stops_the_remaining_items()
    {
        var batchId = await SubmitAsync(Batch(Enumerable.Range(1, 30).Select(i => Item($"c-{i}"))));
        await RunWorkerAsync(maxChunks: 1); // one chunk of ten, then the worker lets go
        var midway = await GetAsync(batchId);
        midway.Text("status").ShouldBe("RUNNING");
        midway["ratedCount"]!.GetValue<int>().ShouldBe(10);

        var (cancel, cancelled) = await SendAsync(_client, HttpMethod.Post, "/api/rat/v1/rates/cancel-batch", new { batchId });
        cancel.StatusCode.ShouldBe(HttpStatusCode.Accepted, cancelled?.ToJsonString());
        cancelled.Text("status").ShouldBe("CANCELLED");
        cancelled!["cancelledCount"]!.GetValue<int>().ShouldBe(20);

        await RunWorkerAsync(); // nothing left to do for this batch
        var after = await GetAsync(batchId);
        after.Text("status").ShouldBe("CANCELLED");
        after["ratedCount"]!.GetValue<int>().ShouldBe(10);
        after["cancelledCount"]!.GetValue<int>().ShouldBe(20);
        after["pendingCount"]!.GetValue<int>().ShouldBe(0);
        var results = await AllResultsAsync(batchId, limit: 200);
        results.Count(r => r.Text("outcome") == "RATED").ShouldBe(10);
        results.Count(r => r.Text("outcome") == "CANCELLED").ShouldBe(20);

        var (_, again) = await SendAsync(_client, HttpMethod.Post, "/api/rat/v1/rates/cancel-batch", new { batchId });
        again!["cancelledCount"]!.GetValue<int>().ShouldBe(0);
        again.Text("status").ShouldBe("CANCELLED");
    }

    [Fact]
    public async Task The_batch_limit_duplicate_keys_unknown_batches_and_missing_roles_are_refused()
    {
        await using var limited = new ApiHostFactory(database.AppConnectionString, settings: new Dictionary<string, string?> { ["Rating:MaxBatchItems"] = "3" });
        using var limitedClient = WithMarket(limited, MarketFake()).CreateClient();
        var (tooMany, problem) = await SendAsync(limitedClient, HttpMethod.Post, "/api/rat/v1/rates/rate-batch", Batch(Enumerable.Range(1, 4).Select(i => Item($"k-{i}"))));
        tooMany.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, problem?.ToJsonString());
        problem!.ToJsonString().ShouldContain("BATCH-LIMIT");

        var (duplicate, dupProblem) = await SendAsync(_client, HttpMethod.Post, "/api/rat/v1/rates/rate-batch", Batch([Item("same"), Item("same")]));
        duplicate.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, dupProblem?.ToJsonString());
        var (empty, _) = await SendAsync(_client, HttpMethod.Post, "/api/rat/v1/rates/rate-batch", Batch([]));
        empty.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var (unknown, _) = await SendAsync(_client, HttpMethod.Get, $"/api/rat/v1/rates/get-batch?batchId={Guid.NewGuid()}");
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var (forbidden, _) = await SendAsync(_client, HttpMethod.Post, "/api/rat/v1/rates/rate-batch", Batch([Item("x")]), roles: "Staff.Unrelated");
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // A batch of one legal entity does not exist for another: get, results and cancel answer 404 and nothing changes.
    [Fact]
    public async Task A_batch_of_one_legal_entity_is_not_found_read_or_cancelled_from_another()
    {
        var batchId = await SubmitAsync(Batch([Item("t-1"), Item("t-2")], priority: "HIGH", origin: "MIGRATION"));
        (await GetAsync(batchId)).Text("priorityClass").ShouldBe("HIGH");

        await database.ExecuteAsSuperuserAsync(
            """
            INSERT INTO mkt.legal_entity
                (legal_entity_id, code, native_name, latin_name, home_jurisdiction, pack_id, functional_currency, timezone, status, is_test_entity, record_version, created_at)
            VALUES ('0192f0c4-0000-7000-8000-0000000000c2', 'GR-OTHER', 'GR-OTHER (synthetic)', 'GR-OTHER (synthetic)', 'GR', 'gr', 'EUR', 'Europe/Athens', 'ACTIVE', true, 1, now())
            ON CONFLICT (legal_entity_id) DO NOTHING
            """, Ct);
        await using var other = new ApiHostFactory(database.AppConnectionString, settings: new Dictionary<string, string?> { ["Stamp:LegalEntity"] = "GR-OTHER" });
        using var otherClient = other.CreateClient();

        (await SendAsync(otherClient, HttpMethod.Get, $"/api/rat/v1/rates/get-batch?batchId={batchId}")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendAsync(otherClient, HttpMethod.Get, $"/api/rat/v1/rates/get-batch-results?batchId={batchId}")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendAsync(otherClient, HttpMethod.Post, "/api/rat/v1/rates/cancel-batch", new { batchId })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ScalarAsync<string>($"SELECT status FROM rat.rate_batch WHERE batch_id = '{batchId}'")).ShouldBe("QUEUED");
    }
}
