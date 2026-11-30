using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Party.Events;
using CoreIns.Modules.Policy.Contracts.Events;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Party;

/// <summary>BO-PTY-13: life events and account merge, split and policy-move requests over HTTP on a real PostgreSQL.</summary>
public sealed class LifeEventAndRestructureTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private readonly ApiHostFactory _factory = new(database.AppConnectionString);

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private static async Task<string> PartyAsync(HttpClient client, string given, string family)
    {
        var (response, body) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/parties", Person(given, family, null));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body?.ToJsonString());
        return body.Text("party.partyId");
    }

    private static async Task<string> AccountAsync(HttpClient client, string holder, string type = "HOUSEHOLD")
    {
        var (response, body) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/accounts", new { holderPartyId = holder, accountType = type });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body?.ToJsonString());
        return body.Text("account.accountId");
    }

    private static Task<(HttpResponseMessage Response, JsonNode? Body)> AddMember(HttpClient client, string accountId, string partyId) =>
        SendAsync(client, HttpMethod.Post, "/api/pty/v1/accounts/add-member", new { accountId, partyId, memberRole = "CHILD" });

    private static async Task<int> MemberCountAsync(HttpClient client, string accountId)
    {
        var (_, body) = await SendAsync(client, HttpMethod.Get, $"/api/pty/v1/accounts/{accountId}");
        return body!["account"]!["members"]!.AsArray().Count;
    }

    [Fact]
    public async Task A_birth_joins_the_household_on_complete_and_reverse_restores_it()
    {
        var client = _factory.CreateClient();
        var holder = await PartyAsync(client, "Γονέας", "Ένας");
        var child = await PartyAsync(client, "Παιδί", "Ένας");
        var accountId = await AccountAsync(client, holder);

        var (started, start) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/life-events/start",
            new { type = "BIRTH", partyId = child, effectiveDate = "2026-11-01", accountId });
        started.StatusCode.ShouldBe(HttpStatusCode.OK, start?.ToJsonString());
        start.Text("lifeEvent.status").ShouldBe("STARTED");
        var id = start.Text("lifeEvent.lifeEventId");
        (await MemberCountAsync(client, accountId)).ShouldBe(0); // nothing changes before complete

        var (completed, done) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/life-events/complete", new { lifeEventId = id });
        completed.StatusCode.ShouldBe(HttpStatusCode.OK, done?.ToJsonString());
        done.Text("lifeEvent.status").ShouldBe("COMPLETED");
        done.Text("lifeEvent.effects.0.kind").ShouldBe("MEMBER_ADDED");
        (await MemberCountAsync(client, accountId)).ShouldBe(1);
        (await SendAsync(client, HttpMethod.Post, "/api/pty/v1/life-events/complete", new { lifeEventId = id })).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var (reversed, back) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/life-events/reverse", new { lifeEventId = id, reason = "Entered in error" });
        reversed.StatusCode.ShouldBe(HttpStatusCode.OK, back?.ToJsonString());
        back.Text("lifeEvent.status").ShouldBe("REVERSED");
        (await MemberCountAsync(client, accountId)).ShouldBe(0);
    }

    [Fact]
    public async Task A_divorce_needs_evidence_removes_the_member_and_reverse_brings_the_member_back()
    {
        var client = _factory.CreateClient();
        var holder = await PartyAsync(client, "Α", "Σύζυγος");
        var spouse = await PartyAsync(client, "Β", "Σύζυγος");
        var accountId = await AccountAsync(client, holder);
        (await AddMember(client, accountId, spouse)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (noEvidence, _) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/life-events/start", new { type = "DIVORCE", partyId = spouse, effectiveDate = "2026-11-02" });
        noEvidence.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var (_, start) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/life-events/start",
            new { type = "DIVORCE", partyId = spouse, effectiveDate = "2026-11-02", evidenceRef = "DOC-1" });
        var id = start.Text("lifeEvent.lifeEventId");
        await SendAsync(client, HttpMethod.Post, "/api/pty/v1/life-events/complete", new { lifeEventId = id });
        (await MemberCountAsync(client, accountId)).ShouldBe(0);

        var (reversed, _) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/life-events/reverse", new { lifeEventId = id, reason = "Reconciled" });
        reversed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await MemberCountAsync(client, accountId)).ShouldBe(1);
        (await SendAsync(client, HttpMethod.Post, "/api/pty/v1/life-events/reverse", new { lifeEventId = id, reason = "again" })).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Split_moves_the_chosen_members_only_and_a_request_with_policies_is_an_open_job()
    {
        var client = _factory.CreateClient();
        var holder = await PartyAsync(client, "Κ", "Πηγή");
        var keep = await PartyAsync(client, "Μ", "Μένει");
        var go = await PartyAsync(client, "Φ", "Φεύγει");
        var source = await AccountAsync(client, holder);
        var target = await AccountAsync(client, await PartyAsync(client, "Κ", "Προορισμός"));
        await AddMember(client, source, keep);
        await AddMember(client, source, go);

        var (split, body) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/accounts/split",
            new { sourceAccountId = source, targetAccountId = target, memberPartyIds = new[] { go }, policyIds = new[] { Guid.NewGuid() } });
        split.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("request.kind").ShouldBe("SPLIT");
        body.Text("request.status").ShouldBe("REQUESTED");
        body.Text("request.movedMemberPartyIds.0").ShouldBe(go);
        (await MemberCountAsync(client, source)).ShouldBe(1);
        (await MemberCountAsync(client, target)).ShouldBe(1);
        var (_, kept) = await SendAsync(client, HttpMethod.Get, $"/api/pty/v1/accounts/{source}");
        kept.Text("account.members.0.partyId").ShouldBe(keep);

        // The open request blocks a second one on the same source.
        var (again, _) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/accounts/request-policy-move",
            new { sourceAccountId = source, targetAccountId = target, policyIds = new[] { Guid.NewGuid() } });
        again.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        // The holder cannot be split off, and a non-member is refused.
        var other = await AccountAsync(client, await PartyAsync(client, "Ξ", "Άλλος"));
        (await SendAsync(client, HttpMethod.Post, "/api/pty/v1/accounts/split", new { sourceAccountId = other, targetAccountId = target, memberPartyIds = new[] { keep } }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Merge_without_policies_moves_everyone_and_withdraws_the_source()
    {
        var client = _factory.CreateClient();
        var sourceHolder = await PartyAsync(client, "Σ", "Πηγή");
        var member = await PartyAsync(client, "Μ", "Μέλος");
        var source = await AccountAsync(client, sourceHolder, "INDIVIDUAL");
        var target = await AccountAsync(client, await PartyAsync(client, "Τ", "Στόχος"), "INDIVIDUAL");
        await SendAsync(client, HttpMethod.Post, "/api/pty/v1/accounts/add-member", new { accountId = source, partyId = member, memberRole = "OTHER" });

        var (merged, body) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/accounts/merge", new { sourceAccountId = source, targetAccountId = target });
        merged.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("request.status").ShouldBe("COMPLETED");
        (await MemberCountAsync(client, target)).ShouldBe(2); // the member and the former holder
        var (_, src) = await SendAsync(client, HttpMethod.Get, $"/api/pty/v1/accounts/{source}");
        src.Text("account.status").ShouldBe("WITHDRAWN");

        (await SendAsync(client, HttpMethod.Post, "/api/pty/v1/accounts/merge", new { sourceAccountId = source, targetAccountId = target }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.Conflict); // the source is withdrawn
    }

    [Fact]
    public async Task A_policy_move_request_keeps_the_members_and_waits_for_pol()
    {
        var client = _factory.CreateClient();
        var source = await AccountAsync(client, await PartyAsync(client, "Π", "Πηγή"), "INDIVIDUAL");
        var target = await AccountAsync(client, await PartyAsync(client, "Π", "Στόχος"), "INDIVIDUAL");
        var (response, body) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/accounts/request-policy-move",
            new { sourceAccountId = source, targetAccountId = target, policyIds = new[] { Guid.NewGuid(), Guid.NewGuid() } });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("request.kind").ShouldBe("POLICY_MOVE");
        body.Text("request.status").ShouldBe("REQUESTED");
        (await SendAsync(client, HttpMethod.Post, "/api/pty/v1/accounts/request-policy-move", new { sourceAccountId = source, targetAccountId = source, policyIds = new[] { Guid.NewGuid() } }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PolicyMoved_completes_the_request_and_withdraws_a_merged_source_once_every_policy_moved()
    {
        var client = _factory.CreateClient();
        var source = await AccountAsync(client, await PartyAsync(client, "Π", "Πηγή"), "INDIVIDUAL");
        var target = await AccountAsync(client, await PartyAsync(client, "Π", "Στόχος"), "INDIVIDUAL");
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var (merged, body) = await SendAsync(client, HttpMethod.Post, "/api/pty/v1/accounts/merge", new { sourceAccountId = source, targetAccountId = target, policyIds = new[] { first, second } });
        merged.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("request.status").ShouldBe("REQUESTED");

        await DeliverAsync(first, source, target);
        await DeliverAsync(first, source, target); // redelivery
        (await SendAsync(client, HttpMethod.Get, $"/api/pty/v1/accounts/{source}")).Body.Text("account.status").ShouldNotBe("WITHDRAWN");
        await DeliverAsync(Guid.NewGuid(), source, target); // a policy of no request
        (await SendAsync(client, HttpMethod.Get, $"/api/pty/v1/accounts/{source}")).Body.Text("account.status").ShouldNotBe("WITHDRAWN");
        await DeliverAsync(second, source, target);
        (await SendAsync(client, HttpMethod.Get, $"/api/pty/v1/accounts/{source}")).Body.Text("account.status").ShouldBe("WITHDRAWN");
    }

    private async Task DeliverAsync(Guid policy, string source, string target)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<RequestContext>();
        context.Actor = ActorRef.Service("test-events");
        context.LegalEntity = LegalEntityCode.Parse("GR-TEST");
        context.Jurisdiction = Jurisdiction.Parse("GR");
        context.ConfigurationHash = ConfigurationHash.Parse(new string('a', 64)); // the event processor pins the envelope's hash
        var handler = ActivatorUtilities.CreateInstance<PolicyMovedHandler>(scope.ServiceProvider);
        var id = policy.ToString("D");
        var envelope = new EventEnvelope
        {
            EventId = EventId.New(), EventType = EventTypeName.Parse("PolicyMoved"), SchemaVersion = "1.0", Producer = ModuleCode.POL, AggregateType = "Policy", AggregateId = id,
            OccurredAt = Instant.FromUtcDateTime(DateTime.UtcNow), RecordedAt = Instant.FromUtcDateTime(DateTime.UtcNow), LegalEntity = LegalEntityCode.Parse("GR-TEST"),
            Jurisdiction = Jurisdiction.Parse("GR"), ConfigurationHash = ConfigurationHash.Parse(new string('a', 64)), BusinessKeys = BusinessKeys.Empty.With("policyId", id),
            CorrelationId = CorrelationId.New(), Actor = ActorRef.Service("test-events"), Origin = EventOrigin.Live, DataClassification = DataClassification.P1,
            Payload = new JsonObject(),
        };

        // The event dispatcher runs a handler inside the unit of work (outbox); do the same.
        await using var transaction = await scope.ServiceProvider.GetRequiredService<DbSession>().BeginTransactionAsync(TestContext.Current.CancellationToken);
        await handler.HandleAsync(
            envelope, new PolicyMovedV1 { OldAccountId = new AccountId(Guid.Parse(source)), NewAccountId = new AccountId(Guid.Parse(target)), RepointMap = [] }, TestContext.Current.CancellationToken);
        await transaction.CommitAsync(TestContext.Current.CancellationToken);
    }
}
