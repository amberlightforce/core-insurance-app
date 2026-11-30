using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using CoreIns.Modules.Billing.Services;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Rules;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static CoreIns.IntegrationTests.Bil.BillingSlice;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Bil;

/// <summary>BO-BIL-16: the commission arithmetic (largest-remainder splits, pro-rata clawback), which needs no database.</summary>
public sealed class CommissionCalculatorTests
{
    private static CommissionShare Share(string code, decimal share, decimal rate) => new(code, share, rate, null, []);

    [Fact]
    public void BO_BIL_16_parts_add_up_to_the_rounded_total_with_largest_remainders()
    {
        // 33.33 x (1/3 x 10%) each: exact 1.111 per producer, rounded total 3.33; the parts must sum to it exactly.
        var shares = new[] { Share("A", 33.3333m, 10m), Share("B", 33.3333m, 10m), Share("C", 33.3334m, 10m) };
        var parts = CommissionCalculator.Earn(33.33m, shares);
        parts.Sum().ShouldBe(DecimalRounding.RoundTo(33.33m * 0.1m, 2, DecimalRounding.DefaultMoneyMode));
        parts.ShouldAllBe(p => p >= 1.11m && p <= 1.12m);
    }

    [Fact]
    public void BO_BIL_16_a_single_producer_gets_the_rounded_commission()
    {
        CommissionCalculator.Earn(100.05m, [Share("A", 100m, 12.5m)]).ShouldBe([12.51m]);
        CommissionCalculator.Earn(100m, []).ShouldBeEmpty();
    }

    [Fact]
    public void BO_BIL_16_a_pro_rata_cancellation_claws_back_the_commission_in_proportion()
    {
        // 120.00 paid on 1200.00 invoiced, a quarter of the premium credited back: 30.00 returned.
        CommissionCalculator.Clawback([120m], [120m], 300m, 1200m).ShouldBe([-30m]);
        // More credited than invoiced never takes back more than the original, and never more than still held.
        CommissionCalculator.Clawback([120m], [120m], 5000m, 1200m).ShouldBe([-120m]);
        CommissionCalculator.Clawback([120m], [40m], 1200m, 1200m).ShouldBe([-40m]);
        CommissionCalculator.Clawback([120m], [120m], 0m, 1200m).ShouldBe([0m]);
    }
}

/// <summary>
/// BO-BIL-16: commission calculation on the collected items of an intermediary, the statement it produces, its feed into the account-current figures,
/// the repeat run, simulation without persistence and the dispute of lines. The commission agreement service is a double: PTY resolution is tested in PTY.
/// </summary>
public sealed class CommissionTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Report = "/api/bil/v1/intermediary-collections/report";
    private const string Api = "/api/bil/v1/commission";
    private readonly FakeAgreements _agreements = new();
    private BillingSlice _slice = null!;
    private string _producerCode = null!;

    public async ValueTask InitializeAsync()
    {
        _slice = new BillingSlice(database, services =>
        {
            services.RemoveAll<IPartyCommissionAgreementService>();
            services.AddSingleton<IPartyCommissionAgreementService>(_agreements);
        });
        await _slice.SeedAsync();
        _producerCode = await NewProducerAsync(_slice);
        _agreements.Own = _producerCode;
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private string OpenId => $"{_producerCode}~2026-11~EUR";

    private static object Money(decimal amount) => new { amount = amount.ToString(CultureInfo.InvariantCulture), currency = "EUR" };

    private static async Task<string> NewProducerAsync(BillingSlice slice)
    {
        var (_, party) = await SendAsync(slice.Client, HttpMethod.Post, "/api/pty/v1/parties", new
        {
            partyType = "ORGANISATION",
            organisation = new { legalName = "Commission Agency " + Guid.NewGuid().ToString("N")[..8], tradeName = "Agency" },
        });
        var (created, body) = await SendAsync(slice.Client, HttpMethod.Post, "/api/pty/v1/intermediaries", new
        {
            partyId = party.Text("party.partyId"),
            intermediaryType = "INSURANCE_AGENT",
            register = new
            {
                registerName = "Special register (synthetic)", chamber = "Chamber (synthetic)", registerNumber = "SYN-" + Guid.NewGuid().ToString("N")[..6],
                registrationCategory = "AGENT", registrationDate = "2020-01-15", registerStatus = "ACTIVE",
            },
            authorities = new { collectPremium = true, issueCoverNotes = false, bindWithinAuthority = true, serviceOnly = false },
            validFrom = "2026-01-01",
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, body?.ToJsonString());
        var (activated, active) = await SendAsync(slice.Client, HttpMethod.Patch, $"/api/pty/v1/intermediaries/{body.Text("intermediary.intermediaryId")}", new { status = "ACTIVE", expectedRecordVersion = 1 });
        activated.StatusCode.ShouldBe(HttpStatusCode.OK, active?.ToJsonString());
        return body.Text("intermediary.producerCode");
    }

    private async Task<decimal> CollectedAsync()
    {
        var policy = await _slice.BindAsync();
        await _slice.DrainAsync();
        var invoice = await _slice.InvoiceOfAsync(policy.PolicyId);
        var (response, body) = await _slice.PostAsync(Report, new
        {
            producerCode = _producerCode,
            reportRef = "COM-" + Guid.NewGuid().ToString("N")[..8],
            reportDate = "2026-11-15",
            items = new[] { new { invoiceNumber = invoice.Text("invoice.invoiceNumber"), amount = Money(policy.Total) } },
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return policy.Total;
    }

    private Task<(HttpResponseMessage Response, System.Text.Json.Nodes.JsonNode? Body)> CalculateAsync() =>
        _slice.PostAsync($"{Api}/calculate", new { producerCode = _producerCode, period = "2026-11", currency = "EUR" });

    [Fact]
    public async Task BO_BIL_16_the_calculation_stores_lines_and_a_statement_and_feeds_the_account_current()
    {
        var total = await CollectedAsync();

        var (response, body) = await CalculateAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var lines = body!["addedLines"]!.AsArray();
        lines.Count.ShouldBe(2);

        // Split of one rounded total over two producers (60% at 10%, 40% at 5%): the parts add up to the rounded total.
        var rounded = DecimalRounding.RoundTo(total * 0.06m + total * 0.02m, 2, DecimalRounding.DefaultMoneyMode);
        lines.Sum(l => Amount(l!["commission"])).ShouldBe(rounded);

        var own = lines.Single(l => l.Text("producerCode") == _producerCode);
        var statement = body["statements"]!.AsArray().Single(s => s.Text("producerCode") == _producerCode);
        Amount(statement!["commission"]).ShouldBe(Amount(own!["commission"]));
        statement.Text("state").ShouldBe("CALCULATED");

        // Account current: balance = billed - commission - collected.
        var (_, account) = await _slice.GetAsync($"/api/bil/v1/account-currents/{Uri.EscapeDataString(OpenId)}");
        Amount(account!["statement"]!["commission"]).ShouldBe(Amount(own["commission"]));
        Amount(account["statement"]!["balance"]).ShouldBe(Amount(account["statement"]!["premiumBilled"]) - Amount(own["commission"]) - Amount(account["statement"]!["collected"]));

        var (_, listed) = await _slice.GetAsync($"{Api}/statements?producerCode={Uri.EscapeDataString(_producerCode)}&period=2026-11");
        listed!["items"]!.AsArray().Count.ShouldBe(1);
        listed["items"]![0]!["lines"]!.AsArray().Count.ShouldBe(1);
        var (_, calcs) = await _slice.GetAsync($"{Api}/calculations?producerCode={Uri.EscapeDataString(_producerCode)}");
        calcs!["items"]!.AsArray().Count.ShouldBe(1);
        (await _slice.GetAsync($"{Api}/statements?period=2026-13")).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BO_BIL_16_a_repeat_run_adds_nothing()
    {
        await CollectedAsync();
        (await CalculateAsync()).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var before = await _slice.ScalarAsync<long>("SELECT count(*) FROM bil.commission_calculation");

        var (response, body) = await CalculateAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["addedLines"]!.AsArray().Count.ShouldBe(0);
        (await _slice.ScalarAsync<long>("SELECT count(*) FROM bil.commission_calculation")).ShouldBe(before);
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.commission_statement WHERE producer_code = '{_producerCode}'")).ShouldBe(1);
    }

    [Fact]
    public async Task BO_BIL_16_simulate_reprices_at_a_draft_rate_and_stores_nothing()
    {
        var total = await CollectedAsync();

        var (response, body) = await _slice.PostAsync($"{Api}/simulate", new { producerCode = _producerCode, period = "2026-11", currency = "EUR", draftRatePct = "20" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var current = Amount(body!["currentCommission"]);
        var draft = Amount(body["draftCommission"]);
        draft.ShouldBeGreaterThan(current);
        Amount(body["difference"]).ShouldBe(draft - current);
        body.Text("itemCount").ShouldBe("1");
        Amount(body["base"]).ShouldBe(total * 0.6m);

        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.commission_calculation WHERE producer_code = '{_producerCode}'")).ShouldBe(0);
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.commission_statement WHERE producer_code = '{_producerCode}'")).ShouldBe(0);
        (await _slice.PostAsync($"{Api}/simulate", new { producerCode = _producerCode, period = "2026-11", currency = "EUR", draftRatePct = "120" })).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BO_BIL_16_a_dispute_holds_the_lines_and_cannot_be_repeated()
    {
        await CollectedAsync();
        var (_, calculated) = await CalculateAsync();
        var statementId = calculated!["statements"]!.AsArray().Single(s => s.Text("producerCode") == _producerCode).Text("statementId");
        var lineId = calculated["addedLines"]!.AsArray().Single(l => l.Text("producerCode") == _producerCode).Text("lineId");

        var (unknown, unknownBody) = await _slice.PostAsync($"{Api}/dispute", new { statementId, lineIds = new[] { Guid.NewGuid() }, reason = "x" });
        unknown.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, unknownBody?.ToJsonString());
        unknownBody.Text("code").ShouldBe("BIL-ERR-COMMISSION-LINE-NOT-FOUND");

        var (ok, body) = await _slice.PostAsync($"{Api}/dispute", new { statementId, lineIds = new[] { lineId }, reason = "Rate is wrong" });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("dispute.state").ShouldBe("OPEN");

        var (_, calcs) = await _slice.GetAsync($"{Api}/calculations?producerCode={Uri.EscapeDataString(_producerCode)}");
        calcs!["items"]![0]!["line"]!["disputed"]!.GetValue<bool>().ShouldBeTrue();

        var (again, conflict) = await _slice.PostAsync($"{Api}/dispute", new { statementId, lineIds = new[] { lineId }, reason = "again" });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict, conflict?.ToJsonString());
        conflict.Text("code").ShouldBe("BIL-ERR-COMMISSION-ALREADY-DISPUTED");
    }

    private async Task<(HttpResponseMessage Response, System.Text.Json.Nodes.JsonNode? Body)> AsAsync(string user, string path, object body, string roles = "Staff.BillingManager")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Headers.Add(CoreIns.IntegrationTests.TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(CoreIns.IntegrationTests.TestAuthHandler.UserHeader, user);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Content = JsonContent.Create(body);
        var response = await _slice.Client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : System.Text.Json.Nodes.JsonNode.Parse(text));
    }

    /// <summary>A payee party with a COMMISSION payee account; returns (party id, account id).</summary>
    private async Task<(string Party, Guid Account)> PayeeAsync()
    {
        var (_, party) = await SendAsync(_slice.Client, HttpMethod.Post, "/api/pty/v1/parties", new
        {
            partyType = "ORGANISATION",
            organisation = new { legalName = "Commission Payee " + Guid.NewGuid().ToString("N")[..8], tradeName = "Payee" },
        });
        var partyId = party.Text("party.partyId");
        await using var scope = CoreIns.IntegrationTests.Rating.RatingTestSupport.Scope(_slice.Policy.Factory.Services, "Staff.Billing");
        var account = await scope.ServiceProvider.GetRequiredService<CoreIns.Modules.Billing.Contracts.IBillingPayeeAccountService>().CreateAsync(
            new CoreIns.Modules.Billing.Contracts.Api.PayeeAccountCreateRequest
            {
                PartyId = new PartyId(Guid.Parse(partyId)), Purpose = CoreIns.Modules.Billing.Contracts.Api.PayeeAccountCreateRequest.PurposeValue.Commission,
                Iban = DisbursementSlice.NewIban(), HolderName = "Commission Payee",
            },
            CoreIns.Platform.Contracts.CommandOptions.New(), TestContext.Current.CancellationToken);
        return (partyId, account.PayeeAccountId);
    }

    private object RunBody((string Party, Guid Account) payee) => new { producerCode = _producerCode, period = "2026-11", currency = "EUR", payeePartyId = payee.Party, payeeAccountId = payee.Account };

    private async Task<(string StatementId, string LineId)> CalculatedAsync()
    {
        await CollectedAsync();
        var (_, calculated) = await CalculateAsync();
        return (
            calculated!["statements"]!.AsArray().Single(s => s.Text("producerCode") == _producerCode).Text("statementId"),
            calculated["addedLines"]!.AsArray().Single(l => l.Text("producerCode") == _producerCode).Text("lineId"));
    }

    [Fact]
    public async Task BO_BIL_17_a_statement_is_approved_by_a_second_person_before_it_is_paid()
    {
        var (statementId, _) = await CalculatedAsync();
        var payee = await PayeeAsync();

        // Not approved yet: nothing is paid.
        var (early, earlyBody) = await _slice.PostAsync($"{Api}/run-payments", RunBody(payee));
        early.StatusCode.ShouldBe(HttpStatusCode.Conflict, earlyBody?.ToJsonString());
        earlyBody.Text("code").ShouldBe("BIL-ERR-COMMISSION-NOT-APPROVED");

        // The maker (the default test user calculated the lines) cannot approve.
        var (self, selfBody) = await AsAsync("test-user", $"{Api}/approve", new { statementId });
        self.StatusCode.ShouldBe(HttpStatusCode.Forbidden, selfBody?.ToJsonString());
        selfBody.Text("code").ShouldBe("BIL-ERR-COMMISSION-SELF-APPROVAL");

        var (ok, body) = await AsAsync("checker", $"{Api}/approve", new { statementId });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("statement.state").ShouldBe("APPROVED");
        body.Text("statement.approvedBy").ShouldContain("checker");
        (await AsAsync("checker", $"{Api}/approve", new { statementId })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AsAsync("checker", $"{Api}/approve", new { statementId = Guid.NewGuid() })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task BO_BIL_17_an_approved_statement_is_paid_once_through_a_commission_disbursement()
    {
        var (statementId, lineId) = await CalculatedAsync();
        var payee = await PayeeAsync();
        (await AsAsync("checker", $"{Api}/approve", new { statementId })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (response, body) = await _slice.PostAsync($"{Api}/run-payments", RunBody(payee));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("outcome").ShouldBe("PAID");
        var commission = Amount(body!["gross"]);
        commission.ShouldBeGreaterThan(0m);
        Amount(body["offset"]).ShouldBe(0m);
        Amount(body["net"]).ShouldBe(commission);
        body["paidLines"]!.AsArray().Select(l => l!.GetValue<string>()).ShouldBe([lineId]);
        Amount(body["statement"]!["paid"]).ShouldBe(commission);

        var disbursementId = body.Text("payment.disbursementId");
        (await _slice.ScalarAsync<string>($"SELECT source_type FROM bil.disbursement WHERE disbursement_id = '{disbursementId}'")).ShouldBe("BIL_COMMISSION");
        (await _slice.ScalarAsync<decimal>($"SELECT amount FROM bil.disbursement WHERE disbursement_id = '{disbursementId}'")).ShouldBe(commission);

        // A repeat run finds nothing left to pay and requests nothing.
        var (again, repeat) = await _slice.PostAsync($"{Api}/run-payments", RunBody(payee));
        again.StatusCode.ShouldBe(HttpStatusCode.OK, repeat?.ToJsonString());
        repeat.Text("outcome").ShouldBe("NOTHING_PAYABLE");
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.disbursement WHERE payee_account_id = '{payee.Account}'")).ShouldBe(1);
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.commission_payment WHERE statement_id = '{statementId}'")).ShouldBe(1);
    }

    [Fact]
    public async Task BO_BIL_17_a_commission_set_off_in_full_against_what_the_intermediary_owes_is_skipped()
    {
        // The collected amount is cut to a tenth after the calculation (a partial report would go to suspense): the intermediary still owes
        // far more than the commission, so the net is zero.
        var (statementId, _) = await CalculatedAsync();
        (await _slice.ScalarAsync<long>(
            $"WITH u AS (UPDATE bil.intermediary_collection_line SET amount = amount / 10 WHERE collection_id IN (SELECT collection_id FROM bil.intermediary_collection WHERE producer_code = '{_producerCode}') RETURNING 1) SELECT count(*) FROM u"))
            .ShouldBe(1);
        var payee = await PayeeAsync();
        (await AsAsync("checker", $"{Api}/approve", new { statementId })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (response, body) = await _slice.PostAsync($"{Api}/run-payments", RunBody(payee));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("outcome").ShouldBe("ZERO_NET");
        Amount(body!["net"]).ShouldBe(0m);
        Amount(body["offset"]).ShouldBe(Amount(body["gross"]));
        body["paidLines"]!.AsArray().Count.ShouldBe(0);
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.disbursement WHERE payee_account_id = '{payee.Account}'")).ShouldBe(0);
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.commission_payment WHERE statement_id = '{statementId}'")).ShouldBe(0);
    }

    [Fact]
    public async Task BO_BIL_17_a_disputed_line_is_held_and_not_paid()
    {
        var (statementId, lineId) = await CalculatedAsync();
        var payee = await PayeeAsync();
        (await AsAsync("checker", $"{Api}/approve", new { statementId })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _slice.PostAsync($"{Api}/dispute", new { statementId, lineIds = new[] { lineId }, reason = "Rate is wrong" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (response, body) = await _slice.PostAsync($"{Api}/run-payments", RunBody(payee));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("outcome").ShouldBe("NOTHING_PAYABLE");
        body!["heldLines"]!.AsArray().Select(l => l!.GetValue<string>()).ShouldBe([lineId]);
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.disbursement WHERE payee_account_id = '{payee.Account}'")).ShouldBe(0);
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.commission_payment_line WHERE line_id = '{lineId}'")).ShouldBe(0);
    }

    /// <summary>Resolves every policy to two producers: the intermediary of the test (60% at 10%) and another (40% at 5%).</summary>
    private sealed class FakeAgreements : IPartyCommissionAgreementService
    {
        public string Own { get; set; } = string.Empty;

        public Task<CommissionAgreementResolveResponse> ResolveAsync(CommissionAgreementResolveRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CommissionAgreementResolveResponse
            {
                Date = request.Date,
                Outcome = CommissionAgreementResolveResponse.OutcomeValue.Resolved,
                Producers = [Producer(Own, 60m, 10m), Producer("OTHER-" + Guid.NewGuid().ToString("N")[..6], 40m, 5m)],
            });

        private static CommissionResolvedProducer Producer(string code, decimal share, decimal rate) => new()
        {
            IntermediaryId = IntermediaryId.New(),
            ProducerCode = code,
            Role = CommissionResolvedProducer.RoleValue.Producer,
            SharePct = share,
            Resolved = true,
            VersionId = Guid.NewGuid(),
            RateLine = new CommissionRateLine
            {
                BusinessType = CommissionRateLine.BusinessTypeValue.Any,
                Basis = CommissionRateLine.BasisValue.GrossPremium,
                RatePct = rate,
            },
            Explanation = [$"Rate {rate}% on a {share}% share"],
        };
    }
}
