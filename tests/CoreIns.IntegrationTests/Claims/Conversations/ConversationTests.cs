using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Claims.Services;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using CoreIns.Platform.Time;
using CoreIns.Testing.Contracts.Fakes.Party;
using Microsoft.Extensions.DependencyInjection;
using static CoreIns.IntegrationTests.Claims.ClaimsMoney;

namespace CoreIns.IntegrationTests.Claims.Conversations;

/// <summary>
/// BO-CLM-12: claim messages and the claim diary over HTTP on a real PostgreSQL with the real DOC and WRK: a send renders through DOC and stores the
/// text encrypted, a restricted claim blocks send, a scheduled message fires once from the sweeper, the list is keyset-paged, and a diary entry is
/// carried by a work task.
/// </summary>
public sealed class ConversationTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private ClaimsSlice _slice = null!;
    private ClaimsMoney _money = null!;

    public ValueTask InitializeAsync()
    {
        _slice = new ClaimsSlice(database.AppConnectionString, settings: new Dictionary<string, string?> { ["Platform:Time:Mode"] = "Shiftable" });
        _money = new ClaimsMoney(_slice.Factory, _slice.Client, database.SuperuserConnectionString);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private ShiftableClock Clock => (ShiftableClock)_slice.Factory.Services.GetRequiredService<IClock>();

    private Task<MoneyClaim> ClaimAsync() => _money.OpenClaimAsync(ClaimsSlice.Fnol(_slice.Policy(), ClaimsSlice.DaysAgo(5)));

    private Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(MoneyClaim claim, string text = "Your claim is being handled. SECRET-MSG", string? recipient = null, string channel = "EMAIL", string roles = Handler) =>
        _money.SendAsync(
            HttpMethod.Post, "/api/clm/v1/conversations/send",
            new { claimId = claim.ClaimId, recipientPartyId = recipient ?? claim.InsuredPartyId, channel, language = "en", text },
            roles);

    private Task<(HttpResponseMessage Response, JsonNode? Body)> ScheduleAsync(MoneyClaim claim, string sendAt, string channel = "SMS") =>
        _money.SendAsync(
            HttpMethod.Post, "/api/clm/v1/conversations/schedule",
            new { claimId = claim.ClaimId, recipientPartyId = claim.InsuredPartyId, channel, language = "el", text = "Υπενθύμιση SECRET-MSG", sendAt });

    private Task<long> RestrictAsync(MoneyClaim claim) =>
        _money.ScalarAsync<long>(
            $"""
            INSERT INTO clm.dsar_restriction (restriction_id, subject_party_id, record_class, legal_basis, retention_end, reason, record_count, restricted_by, restricted_at)
            VALUES (gen_random_uuid(), '{claim.InsuredPartyId}', 'CLAIM_FILE', 'test', 'UNSET_F404', 'test', 1, 'test', now())
            """);

    [Fact]
    public async Task A_send_renders_through_DOC_and_stores_the_text_encrypted()
    {
        var claim = await ClaimAsync();
        var (response, body) = await SendAsync(claim);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("message.status").ShouldBe("SENT");
        body.Text("message.documentId").ShouldNotBeNullOrEmpty();
        body.Text("message.text").ShouldContain("SECRET-MSG");

        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.conversation WHERE claim_id = '{claim.ClaimId}' AND status = 'SENT'")).ShouldBe(1);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.conversation WHERE claim_id = '{claim.ClaimId}' AND position('SECRET-MSG' in encode(text_encrypted, 'escape')) > 0")).ShouldBe(0);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM plt.outbox_message WHERE payload::text LIKE '%SECRET-MSG%'")).ShouldBe(0);
    }

    [Fact]
    public async Task The_recipient_must_be_a_party_of_the_claim_and_the_caller_needs_the_permission()
    {
        var claim = await ClaimAsync();
        var (response, body) = await SendAsync(claim, recipient: Guid.NewGuid().ToString());
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body?.ToJsonString());
        body.Text("code").ShouldBe("CLM-ERR-CONVERSATION-RECIPIENT");
        (await SendAsync(claim, roles: "Staff.Nobody")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.conversation WHERE claim_id = '{claim.ClaimId}'")).ShouldBe(0);
    }

    [Fact]
    public async Task A_restricted_claim_blocks_send_and_schedule_and_hides_the_text()
    {
        var claim = await ClaimAsync();
        (await SendAsync(claim)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await RestrictAsync(claim);

        var (response, body) = await SendAsync(claim);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body?.ToJsonString());
        body.Text("code").ShouldBe("CLM-ERR-CONTACT-PROHIBITED");
        var (scheduled, scheduledBody) = await ScheduleAsync(claim, Clock.Now.Plus(TimeSpan.FromHours(1)).ToString());
        scheduled.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, scheduledBody?.ToJsonString());
        scheduledBody.Text("code").ShouldBe("CLM-ERR-CONTACT-PROHIBITED");
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.conversation WHERE claim_id = '{claim.ClaimId}'")).ShouldBe(1);

        var (_, list) = await _money.SendAsync(HttpMethod.Get, $"/api/clm/v1/conversations?claimId={claim.ClaimId}");
        list!["items"]!.AsArray().Count.ShouldBe(1);
        list["items"]![0]!["text"].ShouldBeNull();
    }

    [Fact]
    public async Task A_send_fails_closed_when_the_consent_service_is_down_and_a_scheduled_message_waits()
    {
        var consents = new FakePartyConsentService();
        var down = true;
        consents.Setup<Modules.Party.Contracts.Api.ConsentQueryPage>("pty.Consent.query", _ =>
            down ? throw new DomainException(DomainError.Of(ModuleCode.PTY, "UNAVAILABLE", "down")) : new Modules.Party.Contracts.Api.ConsentQueryPage { Items = [], NextCursor = null, Limit = 50 });
        await using var slice = new ClaimsSlice(
            database.AppConnectionString, s => s.AddSingleton<IPartyConsentService>(consents), new Dictionary<string, string?> { ["Platform:Time:Mode"] = "Shiftable" });
        var money = new ClaimsMoney(slice.Factory, slice.Client, database.SuperuserConnectionString);
        var claim = await money.OpenClaimAsync(ClaimsSlice.Fnol(slice.Policy(), ClaimsSlice.DaysAgo(5)));

        var (response, body) = await money.SendAsync(
            HttpMethod.Post, "/api/clm/v1/conversations/send",
            new { claimId = claim.ClaimId, recipientPartyId = claim.InsuredPartyId, channel = "EMAIL", language = "en", text = "Hello" });
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, body?.ToJsonString());
        body.Text("code").ShouldBe("CLM-ERR-DEPENDENCY-UNAVAILABLE");
        (await money.ScalarAsync<long>($"SELECT count(*) FROM clm.conversation WHERE claim_id = '{claim.ClaimId}'")).ShouldBe(0);

        // A due scheduled message is not cancelled by the outage: it stays SCHEDULED for the next sweep.
        down = false;
        var clock = (ShiftableClock)slice.Factory.Services.GetRequiredService<IClock>();
        var (scheduled, scheduledBody) = await money.SendAsync(
            HttpMethod.Post, "/api/clm/v1/conversations/schedule",
            new { claimId = claim.ClaimId, recipientPartyId = claim.InsuredPartyId, channel = "SMS", language = "el", text = "Υπενθύμιση", sendAt = clock.Now.Plus(TimeSpan.FromHours(2)).ToString() });
        scheduled.StatusCode.ShouldBe(HttpStatusCode.OK, scheduledBody?.ToJsonString());
        down = true;
        clock.Advance(TimeSpan.FromHours(3));
        var runner = slice.Factory.Services.GetRequiredService<ConversationSweepRunner>();
        await runner.RunAsync(Ct);
        (await money.ScalarAsync<long>($"SELECT count(*) FROM clm.conversation WHERE claim_id = '{claim.ClaimId}' AND status = 'SCHEDULED'")).ShouldBe(1);

        // Back up: the next sweep sends it (and leaves nothing due for the other tests of this class).
        down = false;
        (await runner.RunAsync(Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task A_scheduled_message_fires_once_when_due()
    {
        var claim = await ClaimAsync();
        var runner = _slice.Factory.Services.GetRequiredService<ConversationSweepRunner>();
        (await ScheduleAsync(claim, Clock.Now.ToString())).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity); // not in the future

        var (response, body) = await ScheduleAsync(claim, Clock.Now.Plus(TimeSpan.FromHours(2)).ToString());
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("message.status").ShouldBe("SCHEDULED");

        (await runner.RunAsync(Ct)).ShouldBe(0);
        Clock.Advance(TimeSpan.FromHours(3));
        (await runner.RunAsync(Ct)).ShouldBe(1);
        (await runner.RunAsync(Ct)).ShouldBe(0);

        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.conversation WHERE claim_id = '{claim.ClaimId}' AND status = 'SENT' AND document_id IS NOT NULL")).ShouldBe(1);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM doc.document WHERE document_id IN (SELECT document_id FROM clm.conversation WHERE claim_id = '{claim.ClaimId}')")).ShouldBe(1);
    }

    [Fact]
    public async Task A_scheduled_message_is_cancelled_when_the_claim_became_restricted()
    {
        var claim = await ClaimAsync();
        (await ScheduleAsync(claim, Clock.Now.Plus(TimeSpan.FromHours(2)).ToString(), "LETTER")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await RestrictAsync(claim);
        Clock.Advance(TimeSpan.FromHours(3));
        await _slice.Factory.Services.GetRequiredService<ConversationSweepRunner>().RunAsync(Ct);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.conversation WHERE claim_id = '{claim.ClaimId}' AND status = 'CANCELLED' AND document_id IS NULL")).ShouldBe(1);
    }

    [Fact]
    public async Task The_list_is_keyset_paged_newest_first()
    {
        var claim = await ClaimAsync();
        for (var i = 1; i <= 3; i++)
        {
            (await SendAsync(claim, $"message {i}")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var (_, first) = await _money.SendAsync(HttpMethod.Get, $"/api/clm/v1/conversations?claimId={claim.ClaimId}&limit=2");
        first!["items"]!.AsArray().Select(i => i!.Text("text")).ShouldBe(["message 3", "message 2"]);
        var cursor = first.Text("nextCursor");
        cursor.ShouldNotBeNullOrEmpty();

        var (_, second) = await _money.SendAsync(HttpMethod.Get, $"/api/clm/v1/conversations?claimId={claim.ClaimId}&limit=2&cursor={Uri.EscapeDataString(cursor)}");
        second!["items"]!.AsArray().Select(i => i!.Text("text")).ShouldBe(["message 1"]);
        second["nextCursor"].ShouldBeNull();

        (await _money.SendAsync(HttpMethod.Get, $"/api/clm/v1/conversations?claimId={claim.ClaimId}&cursor=garbage")).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_diary_entry_is_carried_by_a_work_task_and_completes_with_it()
    {
        var claim = await ClaimAsync();
        var due = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var (response, body) = await _money.SendAsync(
            HttpMethod.Post, "/api/clm/v1/diary/create", new { claimId = claim.ClaimId, dueDate = due, assignee = HandlerUser, title = "Call the repairer", note = "SECRET-NOTE" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("entry.status").ShouldBe("OPEN");
        body.Text("entry.activityId").ShouldNotBeNullOrEmpty();
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.diary_entry WHERE claim_id = '{claim.ClaimId}' AND position('SECRET-NOTE' in encode(note_encrypted, 'escape')) > 0")).ShouldBe(0);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM wrk.activity WHERE pattern_code = 'WRK-CLM-DIARY' AND activity_id = '{body.Text("entry.activityId")}'")).ShouldBe(1);

        var past = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-5)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var (refused, refusedBody) = await _money.SendAsync(HttpMethod.Post, "/api/clm/v1/diary/create", new { claimId = claim.ClaimId, dueDate = past, title = "Late" });
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, refusedBody?.ToJsonString());
        refusedBody.Text("code").ShouldBe("CLM-ERR-DIARY-STATE");

        var (_, listed) = await _money.SendAsync(HttpMethod.Get, $"/api/clm/v1/claims/{claim.ClaimId}/diary");
        listed!["items"]!.AsArray().Count.ShouldBe(1);
        listed["items"]![0]!.Text("note").ShouldBe("SECRET-NOTE");

        var (done, doneBody) = await _money.SendAsync(HttpMethod.Post, "/api/clm/v1/diary/complete", new { diaryId = body.Text("entry.diaryId") });
        done.StatusCode.ShouldBe(HttpStatusCode.OK, doneBody?.ToJsonString());
        doneBody.Text("entry.status").ShouldBe("DONE");

        await RestrictAsync(claim);
        var (_, hidden) = await _money.SendAsync(HttpMethod.Get, $"/api/clm/v1/claims/{claim.ClaimId}/diary");
        hidden!["items"]![0]!["note"].ShouldBeNull();
    }
}
