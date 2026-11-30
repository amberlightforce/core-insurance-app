using System.Net;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Modules.Work.Contracts;
using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.Testing.Contracts.Fakes.Billing;
using CoreIns.Testing.Contracts.Fakes.Party;
using CoreIns.Testing.Contracts.Fakes.Policy;
using CoreIns.Testing.Contracts.Fakes.Work;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoreIns.IntegrationTests.Channels;

/// <summary>
/// BO-CHN-09: the partner resource API (quote, bind, policy, documents). POL, BIL, PTY and WRK are the generated sandbox doubles. The partner acts for
/// producer code PC1, which holds Alice's policy (POL-A); Carol's policy (POL-C) and the quote JOB_OTHER belong to producer code PC2.
/// </summary>
public sealed class PartnerResourceApiTests(PostgresFixture database) : PortalEngagementHost(database), IClassFixture<PostgresFixture>
{
    private const string Partner = "Partner.Api";
    private readonly FakePolicySubmissionService _submissions = new();
    private readonly FakePolicyJobService _jobs = new();
    private readonly FakePolicyPolicyChangeService _changes = new();
    private readonly FakeBillingDownPaymentService _downPayments = new();
    private readonly FakePartyProducerOfRecordService _producers = new();
    private readonly FakeWorkInboundDocumentService _inbound = new();
    private readonly JobId _job = JobId.New();
    private readonly JobId _otherJob = JobId.New();
    private readonly decimal _total = 200m;
    private readonly JobStateCode _state = JobStateCode.Quoted;

    protected override void ConfigureExtra(IServiceCollection services, FakePolicyPolicyService policies)
    {
        var created = _submissions.Canned<SubmissionCreateResponse>("pol.Submission.create");
        _submissions.Setup("pol.Submission.create", _ => created with { JobId = _job, VersionNo = 1 });
        var draft = _jobs.Canned<JobUpdateDraftResponse>("pol.Job.updateDraft");
        _jobs.Setup("pol.Job.updateDraft", call => draft with { JobId = ((JobUpdateDraftRequest)call.Arguments[0]!).JobId, VersionNo = 1 });
        var quote = _jobs.Canned<JobQuoteResponse>("pol.Job.quote");
        _jobs.Setup("pol.Job.quote", call => quote with
        {
            JobId = ((JobQuoteRequest)call.Arguments[0]!).JobId, VersionNo = 1, Decision = JobQuoteResponse.DecisionValue.Accept, Referred = false, Bindable = true,
            Premium = Money.Of(_total - 20m, "EUR"), Taxes = Money.Of(20m, "EUR"), Total = Money.Of(_total, "EUR"), ValidUntil = Instant.FromUtcDateTime(DateTime.UtcNow.AddDays(7)),
        });
        var jobGet = _jobs.Canned<JobGetResponse>("pol.Job.get");
        _jobs.Setup("pol.Job.get", call =>
        {
            var id = (string)call.Arguments[0]!;
            var mine = id == _job.Value.ToString("D");
            if (!mine && id != _otherJob.Value.ToString("D"))
            {
                throw new CoreIns.Platform.Errors.DomainException(CoreIns.SharedKernel.Results.DomainError.Of(ModuleCode.POL, "NOT-FOUND", "No such job."));
            }

            var version = jobGet.Job.Versions[0] with
            {
                VersionNo = 1, State = QuoteVersionView.StateValue.Quoted, Total = Money.Of(_total, "EUR"), Premium = Money.Of(_total - 20m, "EUR"), Taxes = Money.Of(20m, "EUR"),
                ValidUntil = Instant.FromUtcDateTime(DateTime.UtcNow.AddDays(7)),
            };
            return new JobGetResponse
            {
                Job = jobGet.Job with
                {
                    JobId = mine ? _job : _otherJob, JobType = "NEW_BUSINESS", Channel = "PARTNER_API", ProducerCode = mine ? "PC1" : "PC2", State = _state, Referred = false,
                    CurrentVersionNo = 1, Versions = [version], PolicyNumber = _state == JobStateCode.Bound ? PolicyNumber.Parse("POL-NEW-9") : null,
                },
            };
        });
        var bind = _jobs.Canned<JobBindResponse>("pol.Job.bind");
        _jobs.Setup("pol.Job.bind", call => bind with
        {
            JobId = ((JobBindRequest)call.Arguments[0]!).JobId, PolicyId = PolicyId.New(), PolicyNumber = PolicyNumber.Parse("POL-NEW-9"),
            GateResults = [new JobBindResponse.GateResultItem { Gate = "DOWN_PAYMENT", Passed = true, Severity = JobBindResponse.GateResultItem.SeverityValue.Block }],
        });
        var changeCreated = _changes.Canned<PolicyChangeCreateResponse>("pol.PolicyChange.create");
        _changes.Setup("pol.PolicyChange.create", _ => changeCreated with { JobId = JobId.New() });
        var initiated = _downPayments.Canned<DownPaymentInitiateResponse>("bil.DownPayment.initiate");
        _downPayments.Setup("bil.DownPayment.initiate", _ => initiated with { Status = DownPaymentInitiateResponse.StatusValue.Cleared, PaymentLink = "https://pay.example.test/l/x", PaymentReference = "RF-9" });
        var status = _downPayments.Canned<DownPaymentStatusResponse>("bil.DownPayment.status");
        _downPayments.Setup("bil.DownPayment.status", _ => status with { Status = DownPaymentStatusResponse.StatusValue.Cleared });
        var submitted = _inbound.Canned<InboundDocumentSubmitResponse>("wrk.InboundDocument.submit");
        _inbound.Setup("wrk.InboundDocument.submit", _ => submitted with { EnvelopeId = Guid.NewGuid(), DocumentIds = [new DocumentId(Guid.NewGuid())] });

        var template = policies.Canned<PolicySearchPage>("pol.Policy.searchByCriteria").Items[0];
        PolicySearchItem Item(PolicyId id, PartyId holder, string no) => template with { PolicyId = id, PolicyNumber = PolicyNumber.Parse(no), InsuredPartyId = holder.Value };
        var all = new[] { Item(PolicyAlice, Alice, "POL-A"), Item(PolicyCarol, Carol, "POL-C") };
        policies.Setup("pol.Policy.searchByCriteria", call =>
        {
            var criteria = (PolicySearchCriteria)call.Arguments[0]!;
            return new PolicySearchPage { Items = [.. all.Where(p => criteria.PolicyNumber is null || p.PolicyNumber == criteria.PolicyNumber)], NextCursor = null, Limit = 100 };
        });
        var por = _producers.Canned<ProducerOfRecordGetResponse>("pty.ProducerOfRecord.get");
        _producers.Setup("pty.ProducerOfRecord.get", call => por with { Current = por.Current! with { ProducerCode = (string)call.Arguments[0]! == PolicyAlice.Value.ToString("D") ? "PC1" : "PC2" } });

        services.RemoveAll<IPolicySubmissionService>();
        services.AddSingleton<IPolicySubmissionService>(_submissions);
        services.RemoveAll<IPolicyJobService>();
        services.AddSingleton<IPolicyJobService>(_jobs);
        services.RemoveAll<IPolicyPolicyChangeService>();
        services.AddSingleton<IPolicyPolicyChangeService>(_changes);
        services.RemoveAll<IBillingDownPaymentService>();
        services.AddSingleton<IBillingDownPaymentService>(_downPayments);
        services.RemoveAll<IPartyProducerOfRecordService>();
        services.AddSingleton<IPartyProducerOfRecordService>(_producers);
        services.RemoveAll<IWorkInboundDocumentService>();
        services.AddSingleton<IWorkInboundDocumentService>(_inbound);
    }

    private static object QuoteBody(string? producerCode = null) => new
    {
        product = "MOTOR-GR", effectiveDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)).ToString("yyyy-MM-dd"), policyholderPartyId = Guid.NewGuid(), producerCode,
        instructions = new[] { new { op = "SET_COVERAGES", coverages = Array.Empty<object>() } },
    };

    private static object BindBody(decimal total, bool confirm = true) => new
    {
        versionNo = 1, acknowledgedTotal = new { amount = total.ToString(System.Globalization.CultureInfo.InvariantCulture), currency = "EUR" }, confirmation = confirm, paymentMethod = "PAY_LINK",
    };

    private async Task<string> PartnerAsync()
    {
        var p = "partner-" + Id();
        var created = await SendAsync(HttpMethod.Post, "/api/chn/v1/permission-matrices/create-draft", "Staff.Underwriter", "maker-1", new { scenarios = Array.Empty<object>() });
        created.Response.StatusCode.ShouldBe(HttpStatusCode.OK, created.Text);
        var id = created.Body!["version"]!["matrix"]!["matrixId"]!.GetValue<string>();
        // The baseline keeps a partner change at DENY; this matrix grants it up to 500.
        var edit = await SendAsync(HttpMethod.Post, "/api/chn/v1/permission-matrices/update-entry", "Staff.Underwriter", "maker-1", new
        {
            matrixId = id, entries = new object[] { new { transactionType = "policy.change", channel = "API", actorType = "PARTNER", outcome = "ALLOW", maxAmount = "500" } },
        });
        edit.Response.StatusCode.ShouldBe(HttpStatusCode.OK, edit.Text);
        (await SendAsync(HttpMethod.Post, "/api/chn/v1/permission-matrices/submit", "Staff.Underwriter", "maker-1", new { matrixId = id })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/chn/v1/permission-matrices/schedule", "Staff.UnderwritingManager", "checker-1", new { matrixId = id })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await OnboardPartnerAsync(p, ["PC1"]);
        return p;
    }

    [Fact]
    public async Task Quote_is_started_for_the_partners_own_producer_code_and_dry_run_says_so()
    {
        var p = await PartnerAsync();
        var ok = await PostAsync("/api/chn/v1/quotes", p, QuoteBody(), Partner);
        ok.Response.StatusCode.ShouldBe(HttpStatusCode.OK, ok.Text);
        ok.Body!["quoteId"]!.GetValue<string>().ShouldBe(_job.Value.ToString("D"));
        ok.Body["producerCode"]!.GetValue<string>().ShouldBe("PC1");
        var sent = (SubmissionCreateRequest)_submissions.CallsTo("pol.Submission.create")[^1].Arguments[0]!;
        sent.ProducerCode.ShouldBe("PC1");
        sent.Channel.ShouldBe("PARTNER_API");

        var dry = await PostAsync("/api/chn/v1/quotes?dryRun=true", p, QuoteBody("PC1"), Partner);
        dry.Response.StatusCode.ShouldBe(HttpStatusCode.OK, dry.Text);
        dry.Body!["dryRun"]!.GetValue<bool>().ShouldBeTrue();

        // Another producer code, a customer and an unknown partner reach nothing.
        (await PostAsync("/api/chn/v1/quotes", p, QuoteBody("PC2"), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync("/api/chn/v1/quotes", "cust-" + Id(), QuoteBody())).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PostAsync("/api/chn/v1/quotes", "partner-unknown", QuoteBody(), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Quote_reads_and_commands_are_scoped_to_the_partners_producer_code()
    {
        var p = await PartnerAsync();
        var mine = _job.Value.ToString("D");
        var other = _otherJob.Value.ToString("D");
        (await GetAsync($"/api/chn/v1/quotes/{mine}/compare", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetAsync($"/api/chn/v1/quotes/{mine}/issues", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        foreach (var path in new[] { "compare", "issues" })
        {
            (await GetAsync($"/api/chn/v1/quotes/{other}/{path}", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        (await PostAsync($"/api/chn/v1/quotes/{other}/bind", p, BindBody(_total), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync($"/api/chn/v1/quotes/{other}/referral-requests", p, new { comment = "please look" }, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var referral = await PostAsync($"/api/chn/v1/quotes/{mine}/referral-requests", p, new { comment = "please look" }, Partner);
        referral.Response.StatusCode.ShouldBe(HttpStatusCode.OK, referral.Text);
        referral.Body!["ticketId"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        _jobs.CallsTo("pol.Job.bind").Count.ShouldBe(0);
    }

    [Fact]
    public async Task Bind_needs_the_shown_price_binds_once_per_key_and_dry_run_keeps_nothing()
    {
        var p = await PartnerAsync();
        var path = $"/api/chn/v1/quotes/{_job.Value:D}/bind";
        var changed = await PostAsync(path, p, BindBody(_total - 1m), Partner);
        changed.Response.StatusCode.ShouldBe(HttpStatusCode.Conflict, changed.Text);
        changed.Text.ShouldContain("CHN-ERR-PRICE-CHANGED");
        (await PostAsync(path, p, BindBody(_total, confirm: false), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        _jobs.CallsTo("pol.Job.bind").Count.ShouldBe(0);

        var key = Guid.NewGuid().ToString();
        var first = await SendAsync(HttpMethod.Post, path, Partner, p, BindBody(_total), key);
        first.Response.StatusCode.ShouldBe(HttpStatusCode.OK, first.Text);
        first.Body!["outcome"]!.GetValue<string>().ShouldBe("PURCHASED");
        first.Body["policyNumber"]!.GetValue<string>().ShouldBe("POL-NEW-9");
        var replay = await SendAsync(HttpMethod.Post, path, Partner, p, BindBody(_total), key);
        replay.Response.StatusCode.ShouldBe(HttpStatusCode.OK, replay.Text);
        replay.Body!["policyNumber"]!.GetValue<string>().ShouldBe("POL-NEW-9");
        _jobs.CallsTo("pol.Job.bind").Count.ShouldBe(1);

        // The same key with another payload is refused (RFC 9457 problem).
        var mismatch = await SendAsync(HttpMethod.Post, path, Partner, p, BindBody(_total - 5m), key);
        mismatch.Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        mismatch.Response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task Policy_reads_and_documents_show_only_the_partners_book()
    {
        var p = await PartnerAsync();
        var own = await GetAsync("/api/chn/v1/policies/POL-A", p, Partner);
        own.Response.StatusCode.ShouldBe(HttpStatusCode.OK, own.Text);
        own.Body!["policyNumber"]!.GetValue<string>().ShouldBe("POL-A");
        (await GetAsync("/api/chn/v1/policies/POL-C", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetAsync("/api/chn/v1/policies/POL-C/cover-note", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var docs = await GetAsync("/api/chn/v1/policies/POL-A/documents", p, Partner);
        docs.Response.StatusCode.ShouldBe(HttpStatusCode.OK, docs.Text);
        docs.Text.ShouldNotContain(DocInternal.ToString("D"));
        docs.Text.ShouldContain(DocAliceLetter.ToString("D"));
        (await GetAsync("/api/chn/v1/policies/POL-C/documents", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetAsync("/api/chn/v1/claims/CLM-1/documents", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Policy_change_dry_run_binds_nothing_and_cancellation_is_only_a_request()
    {
        var p = await PartnerAsync();
        var body = new { instructions = new[] { new { op = "SET_COVERAGES", coverages = Array.Empty<object>() } } };
        var dry = await PostAsync("/api/chn/v1/policies/POL-A/changes?dryRun=true", p, body, Partner);
        dry.Response.StatusCode.ShouldBe(HttpStatusCode.OK, dry.Text);
        dry.Body!["dryRun"]!.GetValue<bool>().ShouldBeTrue();
        var bindsBefore = _jobs.CallsTo("pol.Job.bind").Count;
        bindsBefore.ShouldBe(0);

        (await PostAsync("/api/chn/v1/policies/POL-C/changes", p, body, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var cancel = await PostAsync("/api/chn/v1/policies/POL-A/cancellation-requests", p, new { reasonCode = "CUSTOMER_REQUEST" }, Partner);
        cancel.Response.StatusCode.ShouldBe(HttpStatusCode.OK, cancel.Text);
        cancel.Body!["outcome"]!.GetValue<string>().ShouldBe("REQUESTED");
        (await PostAsync("/api/chn/v1/policies/POL-C/cancellation-requests", p, new { reasonCode = "CUSTOMER_REQUEST" }, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Upload_goes_to_work_linked_to_a_policy_of_the_book_only()
    {
        var p = await PartnerAsync();
        object Upload(string policy) => new { policyNumber = policy, files = new[] { new { fileName = "claim.pdf", contentType = "application/pdf", content = Convert.ToBase64String("%PDF-1.4"u8.ToArray()) } } };
        var ok = await PostAsync("/api/chn/v1/documents", p, Upload("POL-A"), Partner);
        ok.Response.StatusCode.ShouldBe(HttpStatusCode.OK, ok.Text);
        ok.Body!["status"]!.GetValue<string>().ShouldBe("RECEIVED");
        var sent = (InboundDocumentSubmitRequest)_inbound.CallsTo("wrk.InboundDocument.submit").Single().Arguments[0]!;
        sent.Link!.Value.GetString().ShouldBe("POL/Policy/" + PolicyAlice.Value.ToString("D"));
        (await PostAsync("/api/chn/v1/documents", p, Upload("POL-C"), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync("/api/chn/v1/documents", p, new { policyNumber = "POL-A", files = new[] { new { fileName = "x.exe", contentType = "application/x-msdownload", content = "AA==" } } }, Partner))
            .Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        _inbound.CallsTo("wrk.InboundDocument.submit").Count.ShouldBe(1);
    }

    [Fact]
    public async Task Product_describe_needs_a_partner_scope()
    {
        (await GetAsync("/api/chn/v1/products/MOTOR-GR/describe", "partner-unknown", Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetAsync("/api/chn/v1/products/MOTOR-GR/describe", "cust-" + Id())).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
