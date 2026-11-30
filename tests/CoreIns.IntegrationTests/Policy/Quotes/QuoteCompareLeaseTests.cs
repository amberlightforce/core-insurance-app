using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Policy.Quotes;

/// <summary>BO-POL-04: <c>pol.Job.compareVersions</c> and the edit lease (<c>lease</c>, <c>releaseLease</c>) over HTTP on PostgreSQL.</summary>
public sealed class QuoteCompareLeaseTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private PolicySlice _slice = null!;

    private static DateTimeOffset InTwoDays => DateTimeOffset.UtcNow.AddDays(2);

    public async ValueTask InitializeAsync()
    {
        _slice = new PolicySlice(database.AppConnectionString);
        await _slice.SeedAsync();
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> PostAsAsync(string user, string roles, string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Content = JsonContent.Create(body);
        var response = await _slice.Client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> PostAsync(string path, object body) =>
        await SendAsync(_slice.Client, HttpMethod.Post, path, body);

    private async Task<string> DraftJobAsync()
    {
        var party = await _slice.CreatePartyAsync();
        var (jobId, _, _) = await _slice.DraftAsync(party, InTwoDays);
        return jobId;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = dataSource.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Compare_versions_reports_field_changes_charge_changes_and_totals_and_is_symmetric()
    {
        var jobId = await DraftJobAsync();
        (await _slice.QuoteAsync(jobId)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (_, job) = await SendAsync(_slice.Client, HttpMethod.Get, $"/api/pol/v1/jobs/{jobId}");
        var recordVersion = int.Parse(job.Text("job.recordVersion"));

        // Version 2 is a copy: identical to version 1 until it is edited.
        var (created, _) = await PostAsync("/api/pol/v1/jobs/new-version", new { jobId, sourceVersion = 1, expectedRecordVersion = recordVersion });
        created.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (same, sameBody) = await PostAsync("/api/pol/v1/jobs/compare-versions", new { jobId, sourceVersion = 1, targetVersion = 2 });
        same.StatusCode.ShouldBe(HttpStatusCode.OK, sameBody?.ToJsonString());
        sameBody!["riskChanges"]!.AsArray().ShouldBeEmpty(); // same risk; only the price differs (the copy is unpriced)
        sameBody.Text("identical").ShouldBe("false");
        (await PostAsync("/api/pol/v1/jobs/compare-versions", new { jobId, sourceVersion = 1, targetVersion = 1 })).Body.Text("identical").ShouldBe("true");

        // Edit version 2: another engine capacity.
        var vehicle = job.Text("job.versions.0.riskTree.vehicles.0.locator");
        var (edited, editBody) = await PostAsync("/api/pol/v1/jobs/update-draft", new
        {
            jobId, versionNo = 2, expectedDraftVersion = 2,
            instructions = new object[]
            {
                new
                {
                    op = "SET_VEHICLE",
                    vehicle = new
                    {
                        locator = vehicle, plate = "ikx-1234", make = "Toyota", model = "Yaris", firstRegistrationYear = 2021, engineCapacityCc = 1600, use = "PRIVATE",
                        value = new { amount = "15000.00", currency = "EUR" },
                    },
                },
            },
        });
        edited.StatusCode.ShouldBe(HttpStatusCode.OK, editBody?.ToJsonString());

        var (forward, f) = await PostAsync("/api/pol/v1/jobs/compare-versions", new { jobId, sourceVersion = 1, targetVersion = 2 });
        var (backward, b) = await PostAsync("/api/pol/v1/jobs/compare-versions", new { jobId, sourceVersion = 2, targetVersion = 1 });
        forward.StatusCode.ShouldBe(HttpStatusCode.OK, f?.ToJsonString());
        backward.StatusCode.ShouldBe(HttpStatusCode.OK, b?.ToJsonString());
        f.Text("identical").ShouldBe("false");
        var change = f!["riskChanges"]!.AsArray().Single(c => c!["field"]?.GetValue<string>() == "engineCapacityCc")!;
        (change.Text("change"), change.Text("before"), change.Text("after")).ShouldBe(("CHANGED", "1400", "1600"));
        var mirror = b!["riskChanges"]!.AsArray().Single(c => c!["field"]?.GetValue<string>() == "engineCapacityCc")!;
        (mirror.Text("before"), mirror.Text("after")).ShouldBe(("1600", "1400"));
        f["riskChanges"]!.AsArray().Select(c => c!.Text("path")).Order().ShouldBe(b["riskChanges"]!.AsArray().Select(c => c!.Text("path")).Order());

        // The quoted version has a price, the draft none: every charge line of version 1 is REMOVED going forward.
        f["source"]!["total"].ShouldNotBeNull();
        f["target"]!["total"].ShouldBeNull();
        f["chargeChanges"]!.AsArray().ShouldAllBe(c => c!["change"]!.GetValue<string>() == "REMOVED");
        b["chargeChanges"]!.AsArray().ShouldAllBe(c => c!["change"]!.GetValue<string>() == "ADDED");
        f["chargeChanges"]!.AsArray().Count.ShouldBe(b["chargeChanges"]!.AsArray().Count);

        // Unknown version: 404; out-of-range: 422.
        (await PostAsync("/api/pol/v1/jobs/compare-versions", new { jobId, sourceVersion = 1, targetVersion = 9 })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync("/api/pol/v1/jobs/compare-versions", new { jobId, sourceVersion = 0, targetVersion = 2 })).Response.IsSuccessStatusCode.ShouldBeFalse();
    }

    [Fact]
    public async Task Concurrent_lease_one_holder_wins_the_rest_get_409_locked_and_the_holder_renews()
    {
        var jobId = await DraftJobAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => PostAsAsync($"user-{i}", Underwriter, "/api/pol/v1/jobs/lease", new { jobId })));

        results.Count(r => r.Response.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        var losers = results.Where(r => r.Response.StatusCode != HttpStatusCode.OK).ToList();
        losers.Count.ShouldBe(4);
        losers.ShouldAllBe(r => r.Response.StatusCode == HttpStatusCode.Conflict);
        losers.ShouldAllBe(r => r.Body.Text("code") == "POL-ERR-LOCKED");
        var winner = results.Single(r => r.Response.StatusCode == HttpStatusCode.OK);
        winner.Body.Text("lease.held").ShouldBe("true");
        var holder = winner.Body.Text("lease.holder");

        // The holder calling again renews; one row only.
        var index = Array.IndexOf(results, winner);
        var (renew, renewed) = await PostAsAsync($"user-{index}", Underwriter, "/api/pol/v1/jobs/lease", new { jobId });
        renew.StatusCode.ShouldBe(HttpStatusCode.OK, renewed?.ToJsonString());
        renewed.Text("lease.renewed").ShouldBe("true");
        renewed.Text("lease.holder").ShouldBe(holder);
    }

    [Fact]
    public async Task Another_users_lease_blocks_edits_until_it_expires_or_is_released()
    {
        var jobId = await DraftJobAsync();
        (await PostAsAsync("alice", Underwriter, "/api/pol/v1/jobs/lease", new { jobId })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var edit = new
        {
            jobId, versionNo = 1, expectedDraftVersion = 2,
            instructions = new object[] { new { op = "SET_ANSWERS", questionSet = new { questionSetCode = "MOTOR-RISK", questionSetVersion = "1", answers = new { Q_USAGE = "PRIVATE" } } } },
        };
        var (blocked, blockedBody) = await PostAsAsync("bob", Underwriter, "/api/pol/v1/jobs/update-draft", edit);
        blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        blockedBody.Text("code").ShouldBe("POL-ERR-LOCKED");

        // A non-supervisor cannot release someone else's lease.
        var (denied, deniedBody) = await PostAsAsync("bob", Underwriter, "/api/pol/v1/jobs/release-lease", new { jobId });
        denied.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        deniedBody.Text("code").ShouldBe("POL-ERR-LOCKED");

        // Expiry: the lease ran out half an hour ago, so bob can take it.
        await ExecuteAsync($"UPDATE pol.job_lease SET acquired_at = now() - interval '2 hours', expires_at = now() - interval '1 hour' WHERE job_id = '{jobId}'");
        var (taken, takenBody) = await PostAsAsync("bob", Underwriter, "/api/pol/v1/jobs/lease", new { jobId });
        taken.StatusCode.ShouldBe(HttpStatusCode.OK, takenBody?.ToJsonString());
        takenBody.Text("lease.renewed").ShouldBe("false");

        // Alice is now the one locked out; a supervisor releases bob's lease, alice takes it.
        (await PostAsAsync("alice", Underwriter, "/api/pol/v1/jobs/lease", new { jobId })).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var (released, releasedBody) = await PostAsAsync("boss", "Staff.UnderwritingManager", "/api/pol/v1/jobs/release-lease", new { jobId });
        released.StatusCode.ShouldBe(HttpStatusCode.OK, releasedBody?.ToJsonString());
        releasedBody.Text("lease.held").ShouldBe("false");
        (await PostAsAsync("alice", Underwriter, "/api/pol/v1/jobs/lease", new { jobId })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        // The holder releases her own lease; releasing again returns the released lease.
        (await PostAsAsync("alice", Underwriter, "/api/pol/v1/jobs/release-lease", new { jobId })).Body.Text("lease.held").ShouldBe("false");
        (await PostAsAsync("alice", Underwriter, "/api/pol/v1/jobs/release-lease", new { jobId })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        // A job without a lease row is 404 for release; an unknown job is 404 for lease.
        var other = await DraftJobAsync();
        (await PostAsAsync("alice", Underwriter, "/api/pol/v1/jobs/release-lease", new { jobId = other })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsAsync("alice", Underwriter, "/api/pol/v1/jobs/lease", new { jobId = Guid.NewGuid() })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
