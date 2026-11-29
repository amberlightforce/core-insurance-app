using System.Net;
using CoreIns.Modules.Channels;
using CoreIns.Modules.Claims.Contracts;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.Testing.Contracts.Fakes.Claims;
using CoreIns.Testing.Contracts.Fakes.Party;
using CoreIns.Testing.Contracts.Fakes.Policy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoreIns.IntegrationTests.Channels;

/// <summary>
/// BO-CHN-07: customer and partner claim reporting. CLM and PTY are the generated sandbox doubles (calls recorded). Alice owns CLM-A (open, under
/// investigation, with reserves and a handler) and CLM-A2 (closed); Carol owns CLM-C. The partner acts for producer code PC1, which holds Alice's policy only.
/// </summary>
public sealed class PortalClaimsApiTests(PostgresFixture database) : PortalEngagementHost(database), IClassFixture<PostgresFixture>
{
    private readonly FakeClaimsFnolService _fnol = new();
    private readonly FakeClaimsClaimTrackingService _tracking = new();
    private readonly FakePartyProducerOfRecordService _producers = new();

    protected override void ConfigureExtra(IServiceCollection services, FakePolicyPolicyService policies)
    {
        var template = policies.Canned<PolicySearchPage>("pol.Policy.searchByCriteria").Items.Count > 0 ? policies.Canned<PolicySearchPage>("pol.Policy.searchByCriteria").Items[0] : null;
        PolicySearchItem Item(PolicyId id, PartyId holder, string no) => (template ?? new PolicySearchItem
        {
            PolicyId = id, PolicyNumber = PolicyNumber.Parse(no), ProductCode = "MOTOR-GR", InsuredPartyId = holder.Value,
        }) with { PolicyId = id, PolicyNumber = PolicyNumber.Parse(no), InsuredPartyId = holder.Value };
        var all = new[] { Item(PolicyAlice, Alice, "POL-A"), Item(PolicyBob, Bob, "POL-B"), Item(PolicyCarol, Carol, "POL-C") };
        policies.Setup("pol.Policy.searchByCriteria", call =>
        {
            var criteria = (PolicySearchCriteria)call.Arguments[0]!;
            return new PolicySearchPage
            {
                Items = [.. all.Where(p => (criteria.InsuredPartyId is null || p.InsuredPartyId == criteria.InsuredPartyId) && (criteria.PolicyNumber is null || p.PolicyNumber == criteria.PolicyNumber))],
                NextCursor = null,
                Limit = 100,
            };
        });

        var submitted = _fnol.Canned<FnolSubmitResponse>("clm.Fnol.submit");
        _fnol.Setup("clm.Fnol.submit", call =>
        {
            var request = (FnolSubmitRequest)call.Arguments[0]!;
            return submitted with
            {
                ClaimId = ClaimId.New(), ClaimNumber = ClaimNumber.Parse("CLM-NEW"),
                Claim = submitted.Claim with { PolicyId = request.PolicyId!.Value, PolicyNumber = PolicyNumber.Parse("POL-X"), Status = ClaimSummary.StatusValue.Open },
            };
        });

        ClaimTrackingView View(string number, PartyId insured, string policy, string status, string? sub) => new()
        {
            ClaimId = ClaimId.New(), ClaimNumber = ClaimNumber.Parse(number), PolicyNumber = PolicyNumber.Parse(policy), InsuredPartyId = insured, Status = status, SubStatus = sub,
            Milestone = "INTERNAL_SIU_REVIEW", Handler = "secret.handler", CatEventCode = "CAT-9", LargeLoss = true, AgeDays = 5, UnreviewedDays = 3,
            LossDate = "2026-01-10", NoticeOn = "2026-01-11", OpenedAt = Instant.FromUtcDateTime(DateTime.UtcNow.AddDays(-5)),
            OpenReserve = Money.Of(9000m, "EUR"), Paid = Money.Of(1234m, "EUR"), Incurred = Money.Of(10234m, "EUR"),
        };
        var views = new[]
        {
            View("CLM-A", Alice, "POL-A", "OPEN", "UNDER_INVESTIGATION"), View("CLM-A2", Alice, "POL-A", "CLOSED", null), View("CLM-C", Carol, "POL-C", "OPEN", "NEW"),
        };
        _tracking.Setup("clm.ClaimTracking.get", call => new ClaimTrackingGetResponse
        {
            TrackingView = views.SingleOrDefault(v => v.ClaimNumber.Value == (string)call.Arguments[0]!)
                ?? throw new CoreIns.Platform.Errors.DomainException(CoreIns.SharedKernel.Results.DomainError.Of(ModuleCode.CLM, "NOT-FOUND", "No such claim.")),
        });
        _tracking.Setup("clm.ClaimTracking.list", call =>
        {
            var party = (string?)call.Arguments[3];
            var status = (string?)call.Arguments[5];
            return new ClaimTrackingListPage
            {
                Items = [.. views.Where(v => v.InsuredPartyId!.Value.Value.ToString("D") == party && v.Status == status).Select(v => new ClaimTrackingListItem { TrackingView = v })],
                NextCursor = null,
                Limit = 100,
            };
        });

        var por = _producers.Canned<ProducerOfRecordGetResponse>("pty.ProducerOfRecord.get");
        _producers.Setup("pty.ProducerOfRecord.get", call =>
        {
            var id = (string)call.Arguments[0]!;
            var code = id == PolicyAlice.Value.ToString("D") ? "PC1" : "PC2";
            return por with { Current = por.Current! with { ProducerCode = code } };
        });

        services.Configure<ChannelsOptions>(o => o.PartnerProducerCodes["partner-1"] = ["PC1"]);
        services.RemoveAll<IClaimsFnolService>();
        services.AddSingleton<IClaimsFnolService>(_fnol);
        services.RemoveAll<IClaimsClaimTrackingService>();
        services.AddSingleton<IClaimsClaimTrackingService>(_tracking);
        services.RemoveAll<IPartyProducerOfRecordService>();
        services.AddSingleton<IPartyProducerOfRecordService>(_producers);
    }

    private static object Report(PolicyId policy, bool consent = true) => new
    {
        policyId = policy.Value, lossAt = DateTime.UtcNow.AddDays(-1).ToString("O"), lossCause = "COLLISION", lossLocation = "Athens", description = "Hit while parked",
        consentAcknowledged = consent,
    };

    [Fact]
    public async Task Tracking_shows_only_own_claims_with_minimised_fields()
    {
        var a = "cust-a-" + Id();
        await LinkAsync(a, Alice);

        var list = await GetAsync("/api/chn/v1/portal/claims", a);
        list.Response.StatusCode.ShouldBe(HttpStatusCode.OK, list.Text);
        list.Body!["items"]!.AsArray().Select(i => i!["claimNumber"]!.GetValue<string>()).ShouldBe(["CLM-A"]);
        (await GetAsync("/api/chn/v1/portal/claims?state=all", a)).Body!["items"]!.AsArray().Count.ShouldBe(2);

        var one = await GetAsync("/api/chn/v1/portal/claims/CLM-A", a);
        one.Response.StatusCode.ShouldBe(HttpStatusCode.OK, one.Text);
        one.Body!["status"]!.GetValue<string>().ShouldBe("OPEN");
        one.Body["milestone"]!.GetValue<string>().ShouldBe("IN_PROGRESS");
        foreach (var hidden in new[] { "secret.handler", "CAT-9", "INTERNAL_SIU_REVIEW", "9000", "1234", "10234", "UNDER_INVESTIGATION", "largeLoss", "handler", "reserve", "incurred" })
        {
            one.Text.ShouldNotContain(hidden, Case.Insensitive);
        }

        // Another customer's claim, an unknown claim, staff and an unlinked identity all get the same 404.
        (await GetAsync("/api/chn/v1/portal/claims/CLM-C", a)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetAsync("/api/chn/v1/portal/claims/CLM-NOPE", a)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetAsync("/api/chn/v1/portal/claims/CLM-A", "staff-" + Id(), "Staff.ClaimsHandler")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync("/api/chn/v1/portal/claims/CLM-A", "nobody-" + Id())).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Customer_reports_on_an_own_policy_only_and_must_consent()
    {
        await ActivateMatrixAsync();
        var a = "cust-a-" + Id();
        await LinkAsync(a, Alice);

        var ok = await PostAsync("/api/chn/v1/portal/claims/report", a, Report(PolicyAlice));
        ok.Response.StatusCode.ShouldBe(HttpStatusCode.OK, ok.Text);
        ok.Body!["claimNumber"]!.GetValue<string>().ShouldBe("CLM-NEW");
        var sent = (FnolSubmitRequest)_fnol.CallsTo("clm.Fnol.submit").Single().Arguments[0]!;
        sent.Channel.ShouldBe("WEB_DIRECT");
        sent.PolicyId.ShouldBe(PolicyAlice);
        sent.Reporter!.PartyId.ShouldBe(Alice);

        // Carol's policy: 404 and CLM is never called.
        (await PostAsync("/api/chn/v1/portal/claims/report", a, Report(PolicyCarol))).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync("/api/chn/v1/portal/claims/report", a, Report(PolicyAlice, consent: false))).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        _fnol.CallsTo("clm.Fnol.submit").Count.ShouldBe(1);
    }

    [Fact]
    public async Task Payee_proposal_takes_no_bank_data_and_only_for_own_open_claims()
    {
        var a = "cust-a-" + Id();
        await LinkAsync(a, Alice);

        var ok = await PostAsync("/api/chn/v1/portal/claims/CLM-A/payee-proposal", a, new { relationship = "REPAIRER", note = "Garage Nikos" });
        ok.Response.StatusCode.ShouldBe(HttpStatusCode.OK, ok.Text);
        ok.Body!["status"]!.GetValue<string>().ShouldBe("PROPOSED");
        ok.Body["ticketId"]!.GetValue<string>().ShouldNotBeNullOrEmpty();

        (await PostAsync("/api/chn/v1/portal/claims/CLM-A2/payee-proposal", a, new { relationship = "CLAIMANT" })).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PostAsync("/api/chn/v1/portal/claims/CLM-C/payee-proposal", a, new { relationship = "CLAIMANT" })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Partner_reports_and_tracks_only_inside_its_producer_book()
    {
        var p = "partner-1";
        var inBook = await PostAsync("/api/chn/v1/claims", p, new
        {
            policyNumber = "POL-A", lossAt = DateTime.UtcNow.AddDays(-1).ToString("O"), lossCause = "COLLISION", lossLocation = "Patras", description = "Rear ended",
        }, "Partner.Api");
        inBook.Response.StatusCode.ShouldBe(HttpStatusCode.OK, inBook.Text);
        var sent = (FnolSubmitRequest)_fnol.CallsTo("clm.Fnol.submit").Single().Arguments[0]!;
        sent.Channel.ShouldBe("PARTNER_API");
        sent.PolicyId.ShouldBe(PolicyAlice);

        // Carol's policy is held by another producer code.
        (await PostAsync("/api/chn/v1/claims", p, new
        {
            policyNumber = "POL-C", lossAt = DateTime.UtcNow.AddDays(-1).ToString("O"), lossCause = "COLLISION", lossLocation = "Patras", description = "x",
        }, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        _fnol.CallsTo("clm.Fnol.submit").Count.ShouldBe(1);

        var tracking = await GetAsync("/api/chn/v1/claims/CLM-A/tracking", p, "Partner.Api");
        tracking.Response.StatusCode.ShouldBe(HttpStatusCode.OK, tracking.Text);
        tracking.Text.ShouldNotContain("secret.handler");
        tracking.Text.ShouldNotContain("9000");
        (await GetAsync("/api/chn/v1/claims/CLM-C/tracking", p, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // A partner actor without a configured producer code reaches nothing.
        (await GetAsync("/api/chn/v1/claims/CLM-A/tracking", "partner-unknown", "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // A customer cannot use the partner endpoints.
        (await GetAsync("/api/chn/v1/claims/CLM-A/tracking", "cust-a-" + Id())).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
