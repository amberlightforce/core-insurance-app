using System.Net;
using System.Text.Json;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Modules.Channels.Ai;
using CoreIns.Modules.Channels.Services;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.Testing.Contracts.Fakes.Party;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoreIns.IntegrationTests.Channels;

/// <summary>BO-CHN-11: co-view (consented, read-only, time-boxed), the AI agent oversight log, the CHN data-subject participant and the encrypted webhook secret.</summary>
public sealed class ChannelOversightTests(PostgresFixture database) : PortalEngagementHost(database), IClassFixture<PostgresFixture>
{
    private static readonly LegalEntityId Entity = new(Guid.Parse(ApiHostFactory.LegalEntityId));
    private static readonly string[] ClaimsScope = ["claims"];
    private static readonly string[] RenewalEvents = ["pol.RenewalOffered"];
    private readonly FakeWebhookTransport _transport = new();
    private readonly FakePartyProducerOfRecordService _producers = new();

    protected override void ConfigureExtra(IServiceCollection services, CoreIns.Testing.Contracts.Fakes.Policy.FakePolicyPolicyService policies)
    {
        var por = _producers.Canned<ProducerOfRecordGetResponse>("pty.ProducerOfRecord.get");
        _producers.Setup("pty.ProducerOfRecord.get", _ => por with { Current = por.Current! with { ProducerCode = "PC1" } });
        services.RemoveAll<IPartyProducerOfRecordService>();
        services.AddSingleton<IPartyProducerOfRecordService>(_producers);
        services.RemoveAll<IWebhookTransport>();
        services.AddSingleton<IWebhookTransport>(_transport);
    }

    private async Task<T> WithDbAsync<T>(Func<ChannelsDbContext, IClock, Task<T>> action)
    {
        await using var scope = Factory().Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ChannelsDbContext>(), scope.ServiceProvider.GetRequiredService<IClock>());
    }

    private async Task RunDbAsync(Func<ChannelsDbContext, IClock, Task> action)
    {
        await using var scope = Factory().Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<ChannelsDbContext>(), scope.ServiceProvider.GetRequiredService<IClock>());
    }

    private async Task<string> ConsentAsync(string customer)
    {
        var consent = await PostAsync("/api/chn/v1/co-view/consent", customer);
        consent.Response.StatusCode.ShouldBe(HttpStatusCode.OK, consent.Text);
        var code = consent.Body!["consentCode"]!.GetValue<string>();
        code.Length.ShouldBe(6);
        return code;
    }

    // ---- co-view ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Co_view_needs_the_customers_code_is_read_only_single_use_and_time_boxed()
    {
        var customer = "cust-" + Id();
        await LinkAsync(customer, Alice);
        var code = await ConsentAsync(customer);

        // Only staff start a co-view; a wrong code opens nothing.
        (await PostAsync("/api/chn/v1/co-view/start", customer, new { consentCode = code })).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var wrong = await PostAsync("/api/chn/v1/co-view/start", "agent-1", new { consentCode = code == "123456" ? "654321" : "123456" }, "Staff.Billing");
        wrong.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent, wrong.Text);
        wrong.Text.ShouldContain("CHN-ERR-CODE-EXPIRED");
        (await PostAsync("/api/chn/v1/co-view/start", "agent-1", new { consentCode = "12ab" }, "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var started = await PostAsync("/api/chn/v1/co-view/start", "agent-1", new { consentCode = code }, "Staff.Billing");
        started.Response.StatusCode.ShouldBe(HttpStatusCode.OK, started.Text);
        var session = started.Body!["readOnlySession"]!;
        session["readOnly"]!.GetValue<bool>().ShouldBeTrue();
        session["partyId"]!.GetValue<string>().ShouldBe(Alice.Value.ToString("D"));
        session["state"]!.GetValue<string>().ShouldBe("ACTIVE");
        (Instant.Parse(session["expiresAt"]!.GetValue<string>()) - Instant.Parse(session["startedAt"]!.GetValue<string>())).ShouldBe(TimeSpan.FromMinutes(30));
        session["screen"].ShouldNotBeNull();

        // The code is single use; the session is ended only by the agent that started it.
        (await PostAsync("/api/chn/v1/co-view/start", "agent-2", new { consentCode = code }, "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);
        (await PostAsync("/api/chn/v1/co-view/end", "agent-2", new { consentCode = code }, "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);
        var ended = await PostAsync("/api/chn/v1/co-view/end", "agent-1", new { consentCode = code }, "Staff.Billing");
        ended.Response.StatusCode.ShouldBe(HttpStatusCode.OK, ended.Text);
        ended.Body!["readOnlySession"]!["state"]!.GetValue<string>().ShouldBe("ENDED");
        (await PostAsync("/api/chn/v1/co-view/end", "agent-1", new { consentCode = code }, "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);

        // The consent is stored as a hash, never as the code.
        var stored = await WithDbAsync((db, _) => db.CoViewSessions.AsNoTracking().Where(s => s.PartyId == Alice).Select(s => s.CodeHash).ToListAsync(TestContext.Current.CancellationToken));
        stored.ShouldNotContain(code);
        stored.ShouldAllBe(h => h.Length == 64);
    }

    [Fact]
    public async Task An_expired_or_replaced_code_opens_nothing_and_an_unlinked_caller_gets_no_code()
    {
        var customer = "cust-" + Id();
        await LinkAsync(customer, Bob);
        var old = await ConsentAsync(customer);
        var fresh = await ConsentAsync(customer);

        // A new code withdraws the earlier one.
        (await PostAsync("/api/chn/v1/co-view/start", "agent-1", new { consentCode = old }, "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);

        // Ten minutes pass (the offer is moved back in time).
        await RunDbAsync(async (db, clock) =>
        {
            var offer = await db.CoViewSessions.SingleAsync(s => s.PartyId == Bob && s.State == CoViewStates.Offered, TestContext.Current.CancellationToken);
            offer.OfferExpiresAt = clock.Now.Minus(TimeSpan.FromSeconds(1));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        var late = await PostAsync("/api/chn/v1/co-view/start", "agent-1", new { consentCode = fresh }, "Staff.Billing");
        late.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent, late.Text);
        late.Text.ShouldContain("CHN-ERR-CODE-EXPIRED");

        (await PostAsync("/api/chn/v1/co-view/consent", "nobody-" + Id())).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Wrong_co_view_codes_lock_the_agent_out_even_for_a_right_code_until_the_window_has_passed()
    {
        var customer = "cust-" + Id();
        await LinkAsync(customer, Alice);
        var code = await ConsentAsync(customer);
        var wrongCode = code == "100000" ? "100001" : "100000";
        var agent = "agent-lock-" + Id();

        // Five wrong codes are answered as wrong; the sixth attempt is locked, and so is a correct code.
        for (var i = 0; i < 5; i++)
        {
            (await PostAsync("/api/chn/v1/co-view/start", agent, new { consentCode = wrongCode }, "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);
        }

        var locked = await PostAsync("/api/chn/v1/co-view/start", agent, new { consentCode = wrongCode }, "Staff.Billing");
        locked.Response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests, locked.Text);
        locked.Text.ShouldContain("CHN-ERR-CODE-LOCKED");
        (await PostAsync("/api/chn/v1/co-view/start", agent, new { consentCode = code }, "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);

        // Another agent is not locked, and the customer's code was never burnt by the wrong guesses.
        var other = await PostAsync("/api/chn/v1/co-view/start", "agent-ok-" + Id(), new { consentCode = code }, "Staff.Billing");
        other.Response.StatusCode.ShouldBe(HttpStatusCode.OK, other.Text);

        // The window (the code validity) passes: the first agent may try again.
        await RunDbAsync(async (db, _) =>
        {
            foreach (var attempt in await db.CoViewAttempts.Where(a => a.Actor.EndsWith(agent)).ToListAsync(TestContext.Current.CancellationToken))
            {
                attempt.AttemptedAt = attempt.AttemptedAt.Minus(TimeSpan.FromMinutes(11));
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        (await PostAsync("/api/chn/v1/co-view/start", agent, new { consentCode = wrongCode }, "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);
    }

    [Fact]
    public async Task Wrong_co_view_codes_spread_over_many_agents_lock_the_legal_entity()
    {
        var customer = "cust-" + Id();
        await LinkAsync(customer, Bob);
        var code = await ConsentAsync(customer);
        var marker = "spread-" + Id();
        await RunDbAsync(async (db, clock) =>
        {
            for (var i = 0; i < 50; i++)
            {
                db.CoViewAttempts.Add(new CoViewAttemptRow { AttemptId = Guid.CreateVersion7(), LegalEntityId = Entity, Actor = $"user:{marker}-{i}", AttemptedAt = clock.Now });
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        var locked = await PostAsync("/api/chn/v1/co-view/start", "agent-fresh-" + Id(), new { consentCode = code }, "Staff.Billing");
        locked.Response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests, locked.Text);

        // Back to normal once those attempts are older than the window (and so for the other tests of this class).
        await RunDbAsync(async (db, _) =>
        {
            foreach (var attempt in await db.CoViewAttempts.Where(a => a.Actor.Contains(marker)).ToListAsync(TestContext.Current.CancellationToken))
            {
                attempt.AttemptedAt = attempt.AttemptedAt.Minus(TimeSpan.FromHours(1));
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        (await PostAsync("/api/chn/v1/co-view/start", "agent-fresh-" + Id(), new { consentCode = code }, "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---- agent log ---

    [Fact]
    public async Task Agent_log_lists_tool_calls_by_filter_without_argument_values_and_exports_an_evidence_pack()
    {
        var tool = "tool-" + Id();
        await RunDbAsync(async (db, clock) =>
        {
            for (var i = 0; i < 3; i++)
            {
                db.Tickets.Add(new TicketRow
                {
                    TicketId = Guid.CreateVersion7(), LegalEntityId = Entity, Tool = tool, Arguments = """{"policyId":"p-1","iban":"GR1601101250000000012300695"}""",
                    Status = i == 0 ? TicketStatuses.Approved : TicketStatuses.Pending, RequestedBy = "agent:bot-1", CreatedAt = clock.Now.Plus(TimeSpan.FromSeconds(i)),
                    ExpiresAt = clock.Now.Plus(TimeSpan.FromHours(1)), DecidedAt = i == 0 ? clock.Now : null, DecidedBy = i == 0 ? "user:boss" : null,
                });
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        var filter = Uri.EscapeDataString(JsonSerializer.Serialize(new { tool }));
        (await GetAsync($"/api/chn/v1/agent-logs/query?filters={filter}", "cust-1")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var page = await GetAsync($"/api/chn/v1/agent-logs/query?filters={filter}&limit=2", "dpo-1", "Staff.ComplianceOfficer");
        page.Response.StatusCode.ShouldBe(HttpStatusCode.OK, page.Text);
        page.Body!["items"]!.AsArray().Count.ShouldBe(2);
        page.Body["nextCursor"].ShouldNotBeNull();
        page.Body["items"]![0]!["argumentKeys"]!.AsArray().Select(k => k!.GetValue<string>()).ShouldBe(["policyId", "iban"], ignoreOrder: true);
        page.Text.ShouldNotContain("GR1601101250000000012300695");
        var rest = await GetAsync($"/api/chn/v1/agent-logs/query?filters={filter}&limit=2&cursor={page.Body["nextCursor"]!.GetValue<string>()}", "dpo-1", "Staff.ComplianceOfficer");
        rest.Body!["items"]!.AsArray().Count.ShouldBe(1);

        var approved = Uri.EscapeDataString(JsonSerializer.Serialize(new { tool, status = "APPROVED" }));
        (await GetAsync($"/api/chn/v1/agent-logs/query?filters={approved}", "dpo-1", "Staff.ComplianceOfficer")).Body!["items"]!.AsArray().Count.ShouldBe(1);
        (await GetAsync("/api/chn/v1/agent-logs/query?filters=%7Bbad", "dpo-1", "Staff.ComplianceOfficer")).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var export = await SendAsync(HttpMethod.Post, "/api/chn/v1/agent-logs/export", "Staff.ComplianceOfficer", "dpo-1", new { filters = new { tool } });
        export.Response.StatusCode.ShouldBe(HttpStatusCode.OK, export.Text);
        export.Body!["logEntries"]!.AsArray().Count.ShouldBe(3);
        var pack = export.Body["evidencePack"]!;
        pack["entryCount"]!.GetValue<int>().ShouldBe(3);
        pack["sha256"]!.GetValue<string>().Length.ShouldBe(64);
        pack["generatedBy"]!.GetValue<string>().ShouldContain("dpo-1");
    }

    // ---- webhook secret --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_webhook_signing_secret_is_stored_encrypted_and_still_signs()
    {
        var actor = "partner-" + Id();
        var (_, _, clientId) = await OnboardPartnerAsync(actor, ["PC1"]);
        var subscribed = await PostAsync("/api/chn/v1/webhooks/subscribe", actor, new { clientId, endpoint = "https://hooks.example.com/enc", eventTypes = RenewalEvents }, "Partner.Api");
        subscribed.Response.StatusCode.ShouldBe(HttpStatusCode.OK, subscribed.Text);
        var secret = subscribed.Body!["signingSecret"]!.GetValue<string>();
        var subscriptionId = Guid.Parse(subscribed.Body["subscription"]!["subscriptionId"]!.GetValue<string>());

        var stored = await WithDbAsync((db, _) => db.WebhookSubscriptions.AsNoTracking().Where(s => s.SubscriptionId == subscriptionId).Select(s => s.Secret).SingleAsync(TestContext.Current.CancellationToken));
        stored.ShouldStartWith("enc1:");
        stored.ShouldNotContain(secret);

        _transport.Requests.Clear();
        (await PostAsync("/api/chn/v1/webhooks/verify", actor, new { subscriptionId }, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var ping = _transport.Requests.Single();
        WebhookSigner.Verify(secret, ping.Headers[WebhookSigner.SignatureHeader], ping.Body, Instant.FromUtcDateTime(DateTime.UtcNow), TimeSpan.FromMinutes(5)).ShouldBeTrue();

        // A legacy plain-text secret (written before BO-CHN-11) still signs.
        var legacy = WebhookSigner.NewSecret();
        await RunDbAsync(async (db, _) =>
        {
            var row = await db.WebhookSubscriptions.SingleAsync(s => s.SubscriptionId == subscriptionId, TestContext.Current.CancellationToken);
            row.Secret = legacy;
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        _transport.Requests.Clear();
        (await PostAsync("/api/chn/v1/webhooks/verify", actor, new { subscriptionId }, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var legacyPing = _transport.Requests.Single();
        WebhookSigner.Verify(legacy, legacyPing.Headers[WebhookSigner.SignatureHeader], legacyPing.Body, Instant.FromUtcDateTime(DateTime.UtcNow), TimeSpan.FromMinutes(5)).ShouldBeTrue();
    }

    // ---- DSAR ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Dsar_exports_every_class_anonymises_erasable_ones_and_keeps_the_statutory_withdrawal_record()
    {
        var ct = TestContext.Current.CancellationToken;
        var party = PartyId.New();
        var policy = PolicyId.New();
        var email = $"subject-{Id()}@example.test";
        var subject = new SubjectRef(party, new Dictionary<string, IReadOnlyList<string>> { ["policyId"] = [policy.Value.ToString()], ["email"] = [email.ToUpperInvariant()] });
        var sign = "cust-" + Id();
        await LinkAsync(sign, party);
        var sent = await PostAsync("/api/chn/v1/messages/send", sign, new { text = "My IBAN is GR16 0110 1250 0000 0001 2300 695", topic = "GENERAL" });
        sent.Response.StatusCode.ShouldBe(HttpStatusCode.OK, sent.Text);
        var claim = ClaimId.New();
        await RunDbAsync(async (db, clock) =>
        {
            db.WithdrawalRequests.Add(new WithdrawalRequestRow
            {
                WithdrawalRequestId = Guid.CreateVersion7(), RequestNumber = "WDR-" + Id(), LegalEntityId = Entity, Jurisdiction = "GR", PolicyId = policy, DeclarantName = "Test Declarant",
                DeclarantEmail = email, Channel = "WEB_DIRECT", Status = "DECLARED", DeclaredAt = clock.Now, DeclaredBy = "test", ConcludedAt = clock.Now, WindowDays = 14, DeadlineAt = clock.Now,
                ChannelRef = "WDR-" + Id(), RecordVersion = 1,
            });
            db.ClaimReports.Add(new ClaimReportRow
            {
                ReportId = Guid.CreateVersion7(), LegalEntityId = Entity, ClaimId = claim, ClaimNumber = ClaimNumber.Parse("CLM-" + Id()), PolicyId = policy, PartyId = party,
                Channel = ClaimReportChannels.Portal, ReportedBy = sign, ReportedAt = clock.Now,
            });
            db.ClaimPayeeProposals.Add(new ClaimPayeeProposalRow
            {
                ProposalId = Guid.CreateVersion7(), LegalEntityId = Entity, ClaimId = claim, ClaimNumber = ClaimNumber.Parse("CLM-" + Id()), PartyId = party,
                Relationship = ClaimPayeeRelationships.Claimant, TicketId = Guid.NewGuid(), CreatedBy = sign, CreatedAt = clock.Now,
            });
            db.Partners.Add(new PartnerRow
            {
                PartnerId = Guid.CreateVersion7(), LegalEntityId = Entity, PartnerCode = "PRT-" + Id(), LegalName = "Broker SA", CountryCode = "GR", ProducerCodes = ["PCX"],
                ContactEmail = email, State = PartnerStates.Active, CreatedBy = "test", CreatedAt = clock.Now,
            });
            await db.SaveChangesAsync(ct);
        });

        var participant = Factory().Services.GetServices<IDsarParticipant>().Single(p => p.Module == "CHN");
        var context = new DsarContext(Guid.NewGuid(), "tester", "dpo");

        var export = await participant.ExportAsync(subject, context, ct);
        var payload = JsonDocument.Parse(export.ExportPayload!).RootElement;
        foreach (var (recordClass, count) in new Dictionary<string, int>
        {
            ["WITHDRAWAL_REQUEST"] = 1, ["CLAIM_REPORT"] = 2, ["PORTAL_IDENTITY"] = 1, ["PORTAL_MESSAGE"] = 1, ["PARTNER_CONTACT"] = 1,
        })
        {
            payload.GetProperty(recordClass).GetArrayLength().ShouldBe(count, recordClass);
            export.Outcomes.Single(o => o.RecordClass == recordClass).RecordCount.ShouldBe(count);
        }

        (await participant.ExportAsync(SubjectRef.ForParty(PartyId.New()), context, ct)).Outcomes.ShouldAllBe(o => o.Kind == DsarOutcomeKind.NotHeld);

        var erase = await participant.EraseAsync(subject, context, ct);
        erase.Outcomes.Single(o => o.RecordClass == "WITHDRAWAL_REQUEST").Kind.ShouldBe(DsarOutcomeKind.Restricted);
        erase.Outcomes.Single(o => o.RecordClass == "WITHDRAWAL_REQUEST").RetentionEnd.ShouldBe(DsarRetention.UnsetF404);
        erase.Outcomes.Single(o => o.RecordClass == "CLAIM_REPORT").Kind.ShouldBe(DsarOutcomeKind.Restricted);
        foreach (var anonymised in new[] { "PORTAL_IDENTITY", "PORTAL_MESSAGE", "PARTNER_CONTACT" })
        {
            erase.Outcomes.Single(o => o.RecordClass == anonymised).Kind.ShouldBe(DsarOutcomeKind.Anonymised);
        }

        // Personal values are gone, rows and the statutory withdrawal stay; the portal link is cut.
        var after = JsonDocument.Parse((await participant.ExportAsync(subject, context, ct)).ExportPayload!).RootElement;
        after.GetProperty("WITHDRAWAL_REQUEST")[0].GetProperty("declarantEmail").GetString().ShouldBe(email);
        after.GetProperty("PORTAL_MESSAGE")[0].GetProperty("text").GetString().ShouldBe("[erased]");
        after.GetProperty("PORTAL_IDENTITY")[0].GetProperty("subject").GetString().ShouldStartWith("erased:");
        after.GetProperty("PORTAL_IDENTITY")[0].GetProperty("status").GetString().ShouldBe("UNLINKED");
        after.GetProperty("PARTNER_CONTACT").GetArrayLength().ShouldBe(0);
        (await GetAsync("/api/chn/v1/portal/me", sign)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Idempotent.
        var again = await participant.EraseAsync(subject, context, ct);
        again.Outcomes.Single(o => o.RecordClass == "WITHDRAWAL_REQUEST").Kind.ShouldBe(DsarOutcomeKind.Restricted);
        again.Outcomes.Single(o => o.RecordClass == "PORTAL_MESSAGE").Kind.ShouldBe(DsarOutcomeKind.Anonymised);
    }
}
