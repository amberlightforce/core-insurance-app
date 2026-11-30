using System.Net;
using CoreIns.IntegrationTests.Policy.Change;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Policy.Quotes;

/// <summary>BO-POL-04: <c>pol.Job.rebase</c> and <c>pol.Job.resolveConflicts</c> on a preempted policy change job.</summary>
public sealed class RebaseTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private ChangeHarness _h = null!;

    public async ValueTask InitializeAsync()
    {
        _h = new ChangeHarness(database);
        await _h.InitializeAsync();
    }

    public async ValueTask DisposeAsync() => await _h.DisposeAsync();

    private async Task<(Issued Policy, string JobId)> PreemptedChangeAsync(int capacity = 1600)
    {
        var policy = await _h.IssueAsync();
        _h.SetDay(policy, 100);
        var jobId = await _h.NewChangeAsync(policy);
        await _h.EditVehicleAsync(jobId, policy, capacity: capacity);
        // Another transaction takes the term's head meanwhile (written the way another command would).
        await _h.NewTermVersionAsync(policy, "IN_FORCE", headSql: $"'{Guid.CreateVersion7()}'::uuid");
        return (policy, jobId);
    }

    private async Task<int> RecordVersionAsync(string jobId) => await _h.ScalarAsync<int>($"SELECT record_version FROM pol.job WHERE job_id = '{jobId}'");

    private Task<(HttpResponseMessage Response, System.Text.Json.Nodes.JsonNode? Body)> RebaseAsync(string jobId, int? record = null, bool dryRun = false)
    {
        var version = record ?? RecordVersionAsync(jobId).GetAwaiter().GetResult();
        return _h.SendAsync(HttpMethod.Post, "/api/pol/v1/jobs/rebase" + (dryRun ? "?dryRun=true" : string.Empty), new { jobId, versionNo = 1, expectedRecordVersion = version });
    }

    [Fact]
    public async Task Rebase_applies_the_draft_silently_when_the_other_transaction_changed_nothing_it_touched()
    {
        var (policy, jobId) = await PreemptedChangeAsync();
        var oldBase = await _h.ScalarAsync<string>($"SELECT base_transaction_id::text FROM pol.job WHERE job_id = '{jobId}'");
        (await _h.BindAsync(jobId)).Response.StatusCode.ShouldNotBe(HttpStatusCode.OK);

        // Dry run: merges, keeps nothing.
        var (dry, dryBody) = await RebaseAsync(jobId, dryRun: true);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK, dryBody?.ToJsonString());
        (await _h.ScalarAsync<string>($"SELECT base_transaction_id::text FROM pol.job WHERE job_id = '{jobId}'")).ShouldBe(oldBase);

        var (response, body) = await RebaseAsync(jobId);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("previousBaseTransactionId").ShouldBe(oldBase);
        body.Text("baseTransactionId").ShouldNotBe(oldBase);
        body.Text("appliedChanges").ShouldBe("1");
        body.Text("openConflicts").ShouldBe("0");
        body.Text("rebasedDraft.riskTree.vehicles.0.engineCapacityCc").ShouldBe("1600");
        (await _h.ScalarAsync<string>($"SELECT base_transaction_id::text FROM pol.job WHERE job_id = '{jobId}'")).ShouldBe(body.Text("baseTransactionId"));

        // The job is no longer preempted: a second rebase says so (409), and the change can be quoted again.
        var (again, againBody) = await RebaseAsync(jobId);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        againBody.Text("code").ShouldBe("POL-ERR-NOT-PREEMPTED");
        (await _h.QuoteAsync(jobId)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        policy.PolicyId.ShouldNotBeNull();
    }

    [Fact]
    public async Task Rebase_with_a_stale_record_version_is_409_and_a_submission_cannot_be_rebased()
    {
        var (_, jobId) = await PreemptedChangeAsync();
        var (stale, staleBody) = await RebaseAsync(jobId, record: 99);
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        staleBody.Text("code").ShouldBe("POL-ERR-STALE");

        var party = await _h.Slice.CreatePartyAsync();
        var (submission, _, _) = await _h.Slice.DraftAsync(party, DateTimeOffset.UtcNow.AddDays(2));
        var (refused, refusedBody) = await RebaseAsync(submission, record: await RecordVersionAsync(submission));
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        refusedBody.Text("code").ShouldBe("POL-ERR-ILLEGAL-TRANSITION");
    }

    [Fact]
    public async Task Conflicting_field_is_an_open_conflict_that_blocks_bind_until_resolved_and_the_pick_decides_the_value()
    {
        var (_, jobId) = await PreemptedChangeAsync(capacity: 1600);
        // The term moved on from capacity 1300 to the 1400 it now shows, while this change started from 1300 and sets 1600:
        // both sides changed the same field differently.
        await _h.ExecuteAsync($"UPDATE pol.job SET base_risk_tree = replace(base_risk_tree::text, '\"engineCapacityCc\": 1400', '\"engineCapacityCc\": 1300')::jsonb WHERE job_id = '{jobId}'");

        var (response, body) = await RebaseAsync(jobId);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("openConflicts").ShouldBe("1");
        var conflict = body!["conflicts"]![0]!;
        (conflict.Text("kind"), conflict.Text("field"), conflict.Text("original"), conflict.Text("yours"), conflict.Text("theirs"), conflict.Text("state"))
            .ShouldBe(("FIELD_CHANGED", "engineCapacityCc", "1300", "1600", "1400", "OPEN"));
        body.Text("rebasedDraft.riskTree.vehicles.0.engineCapacityCc").ShouldBe("1400");

        // Bind refuses while a conflict is open.
        var (blocked, blockedBody) = await _h.BindAsync(jobId);
        blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        blockedBody.Text("code").ShouldBe("POL-ERR-CONFLICTS-OPEN");

        // Unknown and repeated ids are refused, nothing changes.
        var conflictId = conflict.Text("conflictId");
        var record = await RecordVersionAsync(jobId);
        (await _h.SendAsync(HttpMethod.Post, "/api/pol/v1/jobs/resolve-conflicts", new { jobId, versionNo = 1, expectedRecordVersion = record, resolutions = new[] { new { conflictId = Guid.NewGuid(), decision = "ACCEPT_YOURS" } } }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await _h.SendAsync(HttpMethod.Post, "/api/pol/v1/jobs/resolve-conflicts", new { jobId, versionNo = 1, expectedRecordVersion = record, resolutions = new[] { new { conflictId, decision = "ACCEPT_YOURS" }, new { conflictId, decision = "DISCARD_YOURS" } } }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var (resolved, resolvedBody) = await _h.SendAsync(HttpMethod.Post, "/api/pol/v1/jobs/resolve-conflicts",
            new { jobId, versionNo = 1, expectedRecordVersion = record, resolutions = new[] { new { conflictId, decision = "ACCEPT_YOURS" } } });
        resolved.StatusCode.ShouldBe(HttpStatusCode.OK, resolvedBody?.ToJsonString());
        resolvedBody.Text("openConflicts").ShouldBe("0");
        resolvedBody.Text("conflicts.0.state").ShouldBe("ACCEPT_YOURS");
        (await _h.ScalarAsync<string>($"SELECT decided_by FROM pol.job_conflict WHERE conflict_id = '{conflictId}'")).ShouldNotBeNullOrEmpty();
        (await _h.ScalarAsync<string>($"SELECT risk_tree->'vehicles'->0->>'engineCapacityCc' FROM pol.quote_version WHERE job_id = '{jobId}' AND version_no = 1")).ShouldBe("1600");
        (await _h.QuoteAsync(jobId)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        // A decided conflict cannot be decided again.
        (await _h.SendAsync(HttpMethod.Post, "/api/pol/v1/jobs/resolve-conflicts", new { jobId, versionNo = 1, expectedRecordVersion = await RecordVersionAsync(jobId), resolutions = new[] { new { conflictId, decision = "DISCARD_YOURS" } } }))
            .Response.IsSuccessStatusCode.ShouldBeFalse();
    }

    [Fact]
    public async Task Discarding_yours_keeps_the_other_transactions_value()
    {
        var (_, jobId) = await PreemptedChangeAsync(capacity: 1600);
        await _h.ExecuteAsync($"UPDATE pol.job SET base_risk_tree = replace(base_risk_tree::text, '\"engineCapacityCc\": 1400', '\"engineCapacityCc\": 1300')::jsonb WHERE job_id = '{jobId}'");
        var (_, body) = await RebaseAsync(jobId);
        var conflictId = body.Text("conflicts.0.conflictId");

        var (resolved, resolvedBody) = await _h.SendAsync(HttpMethod.Post, "/api/pol/v1/jobs/resolve-conflicts",
            new { jobId, versionNo = 1, expectedRecordVersion = await RecordVersionAsync(jobId), resolutions = new[] { new { conflictId, decision = "DISCARD_YOURS" } } });
        resolved.StatusCode.ShouldBe(HttpStatusCode.OK, resolvedBody?.ToJsonString());
        resolvedBody.Text("openConflicts").ShouldBe("0");
        (await _h.ScalarAsync<string>($"SELECT risk_tree->'vehicles'->0->>'engineCapacityCc' FROM pol.quote_version WHERE job_id = '{jobId}' AND version_no = 1")).ShouldBe("1400");
    }
}
