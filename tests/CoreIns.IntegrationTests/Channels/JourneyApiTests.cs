using System.Net;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Modules.Channels.Services;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.Testing.Contracts.Fakes.Billing;
using CoreIns.Testing.Contracts.Fakes.Party;
using CoreIns.Testing.Contracts.Fakes.Policy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoreIns.IntegrationTests.Channels;

/// <summary>
/// BO-CHN-06: customer quote-and-buy journeys. POL (submission, job), BIL (down payment) and PTY (vulnerability) are the generated sandbox doubles,
/// the matrix is the dev baseline. Covers resume after session and retention expiry, abandon, price shown equals price bound, idempotent
/// purchase, the down-payment step, referral, anonymous prospects behind the bot hook and ownership.
/// </summary>
public sealed class JourneyApiTests(PostgresFixture database) : PortalEngagementHost(database), IClassFixture<PostgresFixture>
{
    private const string Prospect = "Anonymous.Prospect";
    private readonly FakePolicySubmissionService _submissions = new();
    private readonly FakePolicyJobService _jobs = new();
    private readonly FakeBillingDownPaymentService _downPayments = new();
    private readonly FakePartyVulnerabilityService _vulnerability = new();
    private readonly JobId _job = JobId.New();
    private readonly decimal _total = 123.45m;
    private bool _uwReferred;
    private bool _bindGatesPass = true;
    private DownPaymentInitiateResponse.StatusValue _downPayment = DownPaymentInitiateResponse.StatusValue.Cleared;
    private DownPaymentStatusResponse.StatusValue _downPaymentStatus = DownPaymentStatusResponse.StatusValue.Cleared;

    protected override void ConfigureExtra(IServiceCollection services, FakePolicyPolicyService policies)
    {
        var created = _submissions.Canned<SubmissionCreateResponse>("pol.Submission.create");
        _submissions.Setup("pol.Submission.create", _ => created with { JobId = _job, VersionNo = 1 });
        var draft = _jobs.Canned<JobUpdateDraftResponse>("pol.Job.updateDraft");
        _jobs.Setup("pol.Job.updateDraft", call => draft with { JobId = ((JobUpdateDraftRequest)call.Arguments[0]!).JobId, VersionNo = 1 });
        var quote = _jobs.Canned<JobQuoteResponse>("pol.Job.quote");
        _jobs.Setup("pol.Job.quote", call => quote with
        {
            JobId = ((JobQuoteRequest)call.Arguments[0]!).JobId, VersionNo = 1, Decision = JobQuoteResponse.DecisionValue.Accept, Referred = _uwReferred, Bindable = true,
            Premium = Money.Of(_total - 10m, "EUR"), Taxes = Money.Of(10m, "EUR"), Total = Money.Of(_total, "EUR"), ValidUntil = Instant.FromUtcDateTime(DateTime.UtcNow.AddDays(7)),
        });
        var bind = _jobs.Canned<JobBindResponse>("pol.Job.bind");
        _jobs.Setup("pol.Job.bind", call => bind with
        {
            JobId = ((JobBindRequest)call.Arguments[0]!).JobId,
            PolicyId = _bindGatesPass ? PolicyId.New() : null, PolicyNumber = _bindGatesPass ? PolicyNumber.Parse("POL-NEW-1") : null,
            GateResults = [new JobBindResponse.GateResultItem { Gate = "DOWN_PAYMENT", Passed = _bindGatesPass, Severity = JobBindResponse.GateResultItem.SeverityValue.Block, Reason = _bindGatesPass ? null : "Down payment missing" }],
        });
        var initiated = _downPayments.Canned<DownPaymentInitiateResponse>("bil.DownPayment.initiate");
        _downPayments.Setup("bil.DownPayment.initiate", _ => initiated with { Status = _downPayment, PaymentLink = "https://pay.example.test/l/abc", PaymentReference = "RF-1" });
        var status = _downPayments.Canned<DownPaymentStatusResponse>("bil.DownPayment.status");
        _downPayments.Setup("bil.DownPayment.status", _ => status with { Status = _downPaymentStatus });
        _vulnerability.Setup("pty.Vulnerability.query", call => new VulnerabilityQueryPage
        {
            Items = [new VulnerabilityQueryItem { PartyId = (PartyId)call.Arguments[0]!, Flag = false, RuleCodes = [] }],
            NextCursor = null,
            Limit = 10,
        });

        services.RemoveAll<IPolicySubmissionService>();
        services.AddSingleton<IPolicySubmissionService>(_submissions);
        services.RemoveAll<IPolicyJobService>();
        services.AddSingleton<IPolicyJobService>(_jobs);
        services.RemoveAll<IBillingDownPaymentService>();
        services.AddSingleton<IBillingDownPaymentService>(_downPayments);
        services.RemoveAll<IPartyVulnerabilityService>();
        services.AddSingleton<IPartyVulnerabilityService>(_vulnerability);
        services.RemoveAll<IBotProtection>();
        services.AddSingleton<IBotProtection>(new FakeBotProtection());
    }

    private sealed class FakeBotProtection : IBotProtection
    {
        public Task<bool> VerifyAsync(string? token, CancellationToken cancellationToken) => Task.FromResult(token == "human");
    }

    private static object Motor(Guid? journeyId = null, string? botToken = null) => new
    {
        product = "MOTOR-GR", effectiveDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)).ToString("yyyy-MM-dd"), journeyId, botToken,
        instructions = new[] { new { op = "SET_COVERAGES", coverages = Array.Empty<object>() } },
    };

    private async Task RunDbAsync(Func<ChannelsDbContext, Task> action)
    {
        await using var scope = Factory().Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<ChannelsDbContext>());
    }

    private async Task<string> CustomerAsync(PartyId party)
    {
        var subject = "cust-" + Id();
        await LinkAsync(subject, party);
        return subject;
    }

    private async Task<(string Journey, string Total)> QuoteAsync(string customer)
    {
        var started = await PostAsync("/api/chn/v1/journeys/start", customer, new { journeyType = "MOTOR", context = new { plate = "ABC1234" } });
        started.Response.StatusCode.ShouldBe(HttpStatusCode.OK, started.Text);
        var journey = started.Body!["journey"]!["journeyId"]!.GetValue<string>();
        var quote = await PostAsync("/api/chn/v1/quotes/start-motor", customer, Motor(Guid.Parse(journey)));
        quote.Response.StatusCode.ShouldBe(HttpStatusCode.OK, quote.Text);
        quote.Body!["journeyId"]!.GetValue<string>().ShouldBe(journey);
        return (journey, quote.Body["indicativePrice"]!["amount"]!.ToString());
    }

    private static object Buy(string journey, decimal total, int version = 1, bool confirmation = true) =>
        new { journeyId = journey, versionNo = version, acknowledgedTotal = new { amount = total.ToString(System.Globalization.CultureInfo.InvariantCulture), currency = "EUR" }, confirmation, paymentMethod = "PAY_LINK" };

    [Fact]
    public async Task Quote_then_purchase_binds_the_quoted_version_at_the_price_shown_once()
    {
        await ActivateMatrixAsync();
        var customer = await CustomerAsync(Alice);
        var (journey, shown) = await QuoteAsync(customer);
        decimal.Parse(shown, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(_total);
        _jobs.CallsTo("pol.Job.bind").Count.ShouldBe(0);

        // Not confirmed, another total or another version: nothing is bound.
        (await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total, confirmation: false))).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var changed = await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total - 1m));
        changed.Response.StatusCode.ShouldBe(HttpStatusCode.Conflict, changed.Text);
        changed.Text.ShouldContain("CHN-ERR-PRICE-CHANGED");
        (await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total, version: 2))).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        _jobs.CallsTo("pol.Job.bind").Count.ShouldBe(0);

        var bought = await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total));
        bought.Response.StatusCode.ShouldBe(HttpStatusCode.OK, bought.Text);
        bought.Body!["outcome"]!.GetValue<string>().ShouldBe("PURCHASED");
        bought.Body["policyNumber"]!.GetValue<string>().ShouldBe("POL-NEW-1");
        var bind = (JobBindRequest)_jobs.CallsTo("pol.Job.bind").Single().Arguments[0]!;
        bind.JobId.ShouldBe(_job);
        bind.VersionNo.ShouldBe(1);
        bind.Confirmation.ShouldBe(true);

        // The same purchase again (new request key): the first result, nothing bound or charged twice.
        var again = await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total));
        again.Body!["outcome"]!.GetValue<string>().ShouldBe("PURCHASED");
        again.Body["policyNumber"]!.GetValue<string>().ShouldBe("POL-NEW-1");
        _jobs.CallsTo("pol.Job.bind").Count.ShouldBe(1);
        _downPayments.CallsTo("bil.DownPayment.initiate").Count.ShouldBe(1);
        (await PostAsync("/api/chn/v1/journeys/abandon", customer, new { journeyId = journey })).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_pending_down_payment_returns_the_pay_link_and_the_next_confirm_binds_once_it_is_cleared()
    {
        await ActivateMatrixAsync();
        var customer = await CustomerAsync(Alice);
        var (journey, _) = await QuoteAsync(customer);
        _downPayment = DownPaymentInitiateResponse.StatusValue.Pending;

        var pending = await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total));
        pending.Response.StatusCode.ShouldBe(HttpStatusCode.OK, pending.Text);
        pending.Body!["outcome"]!.GetValue<string>().ShouldBe("PAYMENT_PENDING");
        pending.Body["paymentLink"]!.GetValue<string>().ShouldBe("https://pay.example.test/l/abc");
        _jobs.CallsTo("pol.Job.bind").Count.ShouldBe(0);

        _downPaymentStatus = DownPaymentStatusResponse.StatusValue.Pending;
        (await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total))).Body!["outcome"]!.GetValue<string>().ShouldBe("PAYMENT_PENDING");
        _jobs.CallsTo("pol.Job.bind").Count.ShouldBe(0);

        _downPaymentStatus = DownPaymentStatusResponse.StatusValue.Cleared;
        var done = await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total));
        done.Body!["outcome"]!.GetValue<string>().ShouldBe("PURCHASED");
        _jobs.CallsTo("pol.Job.bind").Count.ShouldBe(1);
        _downPayments.CallsTo("bil.DownPayment.initiate").Count.ShouldBe(1);
    }

    [Fact]
    public async Task Failed_gates_bind_nothing_and_leave_the_journey_open()
    {
        await ActivateMatrixAsync();
        var customer = await CustomerAsync(Alice);
        var (journey, _) = await QuoteAsync(customer);
        _bindGatesPass = false;

        var failed = await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total));
        failed.Response.StatusCode.ShouldBe(HttpStatusCode.OK, failed.Text);
        failed.Body!["outcome"]!.GetValue<string>().ShouldBe("GATES_FAILED");
        failed.Body["gates"]![0]!["gate"]!.GetValue<string>().ShouldBe("DOWN_PAYMENT");
        var resumed = await PostAsync("/api/chn/v1/journeys/resume", customer, new { journeyId = journey });
        resumed.Body!["journey"]!["status"]!.GetValue<string>().ShouldBe("QUOTED");
    }

    [Fact]
    public async Task An_underwriting_referral_is_handed_to_staff_and_nothing_is_bound()
    {
        await ActivateMatrixAsync();
        var customer = await CustomerAsync(Alice);
        _uwReferred = true;
        var (journey, _) = await QuoteAsync(customer);

        var referred = await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total));
        referred.Response.StatusCode.ShouldBe(HttpStatusCode.OK, referred.Text);
        referred.Body!["outcome"]!.GetValue<string>().ShouldBe("REFERRED");
        referred.Body["ticketId"].ShouldNotBeNull();
        (await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total))).Body!["outcome"]!.GetValue<string>().ShouldBe("REFERRED");
        _jobs.CallsTo("pol.Job.bind").Count.ShouldBe(0);
        _downPayments.CallsTo("bil.DownPayment.initiate").Count.ShouldBe(0);
    }

    [Fact]
    public async Task Resume_after_the_session_expired_opens_a_new_session_and_after_the_retention_it_is_gone()
    {
        await ActivateMatrixAsync();
        var customer = await CustomerAsync(Alice);
        var started = await PostAsync("/api/chn/v1/journeys/start", customer, new { journeyType = "MOTOR", context = new { plate = "XYZ9876" } });
        var journey = started.Body!["journey"]!["journeyId"]!.GetValue<string>();
        var firstSession = started.Body["journey"]!["sessionId"]!.GetValue<string>();
        (await PostAsync("/api/chn/v1/journeys/save", customer, new { journeyId = journey, context = new { driverAge = 31 } })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        // The session idles out (30 minutes pass): the journey and its answers are still there, in a new session.
        await RunDbAsync(async db =>
        {
            foreach (var s in await db.ChannelSessions.Where(s => s.Subject.EndsWith(customer)).ToListAsync(TestContext.Current.CancellationToken))
            {
                s.ExpiresAt = s.ExpiresAt.Minus(TimeSpan.FromHours(1));
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        var resumed = await PostAsync("/api/chn/v1/journeys/resume", customer, new { journeyType = "MOTOR" });
        resumed.Response.StatusCode.ShouldBe(HttpStatusCode.OK, resumed.Text);
        var view = resumed.Body!["journey"]!;
        view["journeyId"]!.GetValue<string>().ShouldBe(journey);
        view["sessionId"]!.GetValue<string>().ShouldNotBe(firstSession);
        view["context"]!["plate"]!.GetValue<string>().ShouldBe("XYZ9876");
        view["context"]!["driverAge"]!.GetValue<int>().ShouldBe(31);
        view["status"]!.GetValue<string>().ShouldBe("DRAFT");

        // The retention (30 days) runs out: 410, and it stays expired.
        await RunDbAsync(async db =>
        {
            var row = await db.Journeys.SingleAsync(j => j.JourneyId == Guid.Parse(journey), TestContext.Current.CancellationToken);
            row.ResumeUntil = row.ResumeUntil.Minus(TimeSpan.FromDays(31));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        var gone = await PostAsync("/api/chn/v1/journeys/resume", customer, new { journeyId = journey });
        gone.Response.StatusCode.ShouldBe(HttpStatusCode.Gone, gone.Text);
        gone.Text.ShouldContain("CHN-ERR-JOURNEY-EXPIRED");
        (await PostAsync("/api/chn/v1/journeys/save", customer, new { journeyId = journey, context = new { a = 1 } })).Response.StatusCode.ShouldBe(HttpStatusCode.Gone);
        (await PostAsync("/api/chn/v1/journeys/resume", customer, new { journeyType = "MOTOR" })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_lapsed_quote_resumes_stale_and_cannot_be_bought_and_changed_answers_drop_the_price()
    {
        await ActivateMatrixAsync();
        var customer = await CustomerAsync(Alice);
        var (journey, _) = await QuoteAsync(customer);
        await RunDbAsync(async db =>
        {
            var row = await db.Journeys.SingleAsync(j => j.JourneyId == Guid.Parse(journey), TestContext.Current.CancellationToken);
            row.QuoteValidUntil = row.QuoteValidUntil!.Value.Minus(TimeSpan.FromDays(10));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        var resumed = await PostAsync("/api/chn/v1/journeys/resume", customer, new { journeyId = journey });
        resumed.Body!["journey"]!["quoteStale"]!.GetValue<bool>().ShouldBeTrue();
        var stale = await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total));
        stale.Response.StatusCode.ShouldBe(HttpStatusCode.Conflict, stale.Text);
        stale.Text.ShouldContain("CHN-ERR-QUOTE-STALE");

        // A new quote on the same journey makes it buyable again; editing the answers afterwards drops the price.
        (await PostAsync("/api/chn/v1/quotes/start-motor", customer, Motor(Guid.Parse(journey)))).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var saved = await PostAsync("/api/chn/v1/journeys/save", customer, new { journeyId = journey, context = new { driverAge = 19 } });
        saved.Body!["journey"]!["status"]!.GetValue<string>().ShouldBe("DRAFT");
        saved.Body["journey"]!["quotedTotal"].ShouldBeNull();
        (await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total))).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Abandon_closes_the_journey_withdraws_the_job_and_blocks_the_purchase()
    {
        await ActivateMatrixAsync();
        var customer = await CustomerAsync(Alice);
        var (journey, _) = await QuoteAsync(customer);

        var abandoned = await PostAsync("/api/chn/v1/journeys/abandon", customer, new { journeyId = journey });
        abandoned.Response.StatusCode.ShouldBe(HttpStatusCode.OK, abandoned.Text);
        abandoned.Body!["journey"]!["status"]!.GetValue<string>().ShouldBe("ABANDONED");
        _jobs.CallsTo("pol.Job.withdraw").Count.ShouldBe(1);
        (await PostAsync("/api/chn/v1/journeys/abandon", customer, new { journeyId = journey })).Body!["journey"]!["status"]!.GetValue<string>().ShouldBe("ABANDONED");
        _jobs.CallsTo("pol.Job.withdraw").Count.ShouldBe(1);

        var buy = await PostAsync("/api/chn/v1/purchases/confirm", customer, Buy(journey, _total));
        buy.Response.StatusCode.ShouldBe(HttpStatusCode.Conflict, buy.Text);
        _jobs.CallsTo("pol.Job.bind").Count.ShouldBe(0);
        (await PostAsync("/api/chn/v1/journeys/resume", customer, new { journeyType = "MOTOR" })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_journey_belongs_to_the_identity_that_started_it_and_staff_cannot_use_the_customer_journeys()
    {
        await ActivateMatrixAsync();
        var alice = await CustomerAsync(Alice);
        var carol = await CustomerAsync(Carol);
        var (journey, _) = await QuoteAsync(alice);

        (await PostAsync("/api/chn/v1/journeys/resume", carol, new { journeyId = journey })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync("/api/chn/v1/journeys/save", carol, new { journeyId = journey, context = new { x = 1 } })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync("/api/chn/v1/journeys/abandon", carol, new { journeyId = journey })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync("/api/chn/v1/purchases/confirm", carol, Buy(journey, _total))).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync("/api/chn/v1/quotes/start-motor", carol, Motor(Guid.Parse(journey)))).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await PostAsync("/api/chn/v1/journeys/start", "staff-1", new { journeyType = "MOTOR" }, "Staff.Underwriter")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PostAsync("/api/chn/v1/purchases/confirm", "staff-1", Buy(journey, _total), "Staff.Underwriter")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // A customer identity with no live link can start nothing that needs a party and buys nothing.
        (await PostAsync("/api/chn/v1/purchases/confirm", "stranger-" + Id(), Buy(journey, _total))).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Anonymous_prospects_start_and_save_behind_the_bot_hook_but_need_to_sign_in_for_a_price_and_never_buy()
    {
        await ActivateMatrixAsync();
        var prospect = "anon-" + Id();

        var blocked = await PostAsync("/api/chn/v1/journeys/start", prospect, new { journeyType = "HOME", botToken = "robot" }, Prospect);
        blocked.Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, blocked.Text);
        blocked.Text.ShouldContain("CHN-ERR-BOT-CHECK-FAILED");

        var started = await PostAsync("/api/chn/v1/journeys/start", prospect, new { journeyType = "HOME", context = new { rooms = 3 }, botToken = "human" }, Prospect);
        started.Response.StatusCode.ShouldBe(HttpStatusCode.OK, started.Text);
        var journey = started.Body!["journey"]!["journeyId"]!.GetValue<string>();
        (await PostAsync("/api/chn/v1/journeys/save", prospect, new { journeyId = journey, context = new { floor = 2 } }, Prospect)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var resumed = await PostAsync("/api/chn/v1/journeys/resume", prospect, new { journeyType = "HOME" }, Prospect);
        resumed.Body!["journey"]!["context"]!["floor"]!.GetValue<int>().ShouldBe(2);

        // No policyholder party for a prospect (none configured): a price needs a sign-in; and nothing is bought anonymously.
        var home = new { product = "HOME-GR", effectiveDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)).ToString("yyyy-MM-dd"), journeyId = journey, botToken = "human", instructions = new[] { new { op = "SET_COVERAGES" } } };
        var noPrice = await PostAsync("/api/chn/v1/quotes/start-home", prospect, home, Prospect);
        noPrice.Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, noPrice.Text);
        noPrice.Text.ShouldContain("CHN-ERR-SIGN-IN-REQUIRED");
        _submissions.CallsTo("pol.Submission.create").Count.ShouldBe(0);
        (await PostAsync("/api/chn/v1/purchases/confirm", prospect, Buy(journey, 10m), Prospect)).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // A linked customer needs no bot token.
        var customer = await CustomerAsync(Alice);
        var plain = await PostAsync("/api/chn/v1/journeys/start", customer, new { journeyType = "HOME" });
        plain.Response.StatusCode.ShouldBe(HttpStatusCode.OK, plain.Text);
        var sessions = await RunDbQueryAsync(db => db.ChannelSessions.AsNoTracking().Where(s => s.Subject.EndsWith(prospect)).ToListAsync(TestContext.Current.CancellationToken));
        sessions.ShouldHaveSingleItem().Anonymous.ShouldBeTrue();
    }

    private async Task<T> RunDbQueryAsync<T>(Func<ChannelsDbContext, Task<T>> action)
    {
        await using var scope = Factory().Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ChannelsDbContext>());
    }
}
