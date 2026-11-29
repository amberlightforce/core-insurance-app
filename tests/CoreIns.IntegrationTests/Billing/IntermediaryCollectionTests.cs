using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using static CoreIns.IntegrationTests.Bil.BillingSlice;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Bil;

/// <summary>
/// BO-BIL-15a: agency-bill collections. An intermediary with the collect-premium authority reports the premiums it collected; each line is
/// matched to its invoice by number and allocated, an unknown invoice goes to suspense, a repeated report is refused, a file is read line by
/// line (a bad line is rejected on its own), and a producer code without authority is refused.
/// </summary>
public sealed class IntermediaryCollectionTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Report = "/api/bil/v1/intermediary-collections/report";
    private const string ReportFile = "/api/bil/v1/intermediary-collections/report-file";
    private BillingSlice _slice = null!;
    private string _producerCode = null!;

    public async ValueTask InitializeAsync()
    {
        _slice = new BillingSlice(database);
        await _slice.SeedAsync();
        _producerCode = await NewProducerAsync(collectPremium: true);
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private static object Money(decimal amount) => new { amount = amount.ToString(CultureInfo.InvariantCulture), currency = "EUR" };

    private async Task<string> NewProducerAsync(bool collectPremium)
    {
        var (_, party) = await SendAsync(_slice.Client, HttpMethod.Post, "/api/pty/v1/parties", new
        {
            partyType = "ORGANISATION",
            organisation = new { legalName = "Collecting Agency " + Guid.NewGuid().ToString("N")[..8], tradeName = "Agency" },
        });
        var (created, body) = await SendAsync(_slice.Client, HttpMethod.Post, "/api/pty/v1/intermediaries", new
        {
            partyId = party.Text("party.partyId"),
            intermediaryType = "INSURANCE_AGENT",
            register = new
            {
                registerName = "Special register (synthetic)", chamber = "Chamber (synthetic)", registerNumber = "SYN-" + Guid.NewGuid().ToString("N")[..6],
                registrationCategory = "AGENT", registrationDate = "2020-01-15", registerStatus = "ACTIVE",
            },
            authorities = new { collectPremium, issueCoverNotes = false, bindWithinAuthority = true, serviceOnly = false },
            validFrom = "2026-01-01",
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, body?.ToJsonString());
        var (activated, active) = await SendAsync(_slice.Client, HttpMethod.Patch, $"/api/pty/v1/intermediaries/{body.Text("intermediary.intermediaryId")}", new { status = "ACTIVE", expectedRecordVersion = 1 });
        activated.StatusCode.ShouldBe(HttpStatusCode.OK, active?.ToJsonString());
        return body.Text("intermediary.producerCode");
    }

    private async Task<(BoundPolicy Policy, string InvoiceNumber)> BilledAsync()
    {
        var policy = await _slice.BindAsync();
        await _slice.DrainAsync();
        var invoice = await _slice.InvoiceOfAsync(policy.PolicyId);
        return (policy, invoice.Text("invoice.invoiceNumber"));
    }

    private static JsonNode Outcome(JsonNode? body, int lineNo) => body!["perLineOutcome"]!.AsArray().Single(l => l!["lineNo"]!.GetValue<int>() == lineNo)!;

    [Fact]
    public async Task BO_BIL_15a_a_report_allocates_the_items_and_unknown_invoices_go_to_suspense()
    {
        var (policy, number) = await BilledAsync();
        var (response, body) = await _slice.PostAsync(Report, new
        {
            producerCode = _producerCode,
            reportRef = "REP-001",
            items = new object[]
            {
                new { invoiceNumber = number, amount = Money(policy.Total) },
                new { invoiceNumber = "NO-SUCH-INVOICE", amount = Money(20m) },
            },
            receiptData = new { totalAmount = Money(policy.Total + 20m), bankReference = "BANK-REP-001" },
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        Outcome(body, 1).Text("status").ShouldBe("APPLIED");
        Outcome(body, 1).Text("receiptId").ShouldNotBeNullOrEmpty();
        Outcome(body, 2).Text("status").ShouldBe("SUSPENSE");
        Outcome(body, 2).Text("suspenseItemId").ShouldNotBeNullOrEmpty();
        body.Text("collection.status").ShouldBe("PARTIAL");
        body.Text("collection.appliedCount").ShouldBe("1");
        body.Text("collection.suspenseCount").ShouldBe("1");
        Amount(body!["collection"]!["appliedAmount"]).ShouldBe(policy.Total);
        (await _slice.InvoiceOfAsync(policy.PolicyId)).Text("invoice.state").ShouldBe("PAID");
        (await _slice.ScalarAsync<long>("SELECT count(*) FROM bil.intermediary_collection_line WHERE collection_id = '" + body.Text("collection.collectionId") + "'")).ShouldBe(2);
    }

    [Fact]
    public async Task BO_BIL_15a_a_report_is_accepted_once_and_a_wrong_total_is_refused()
    {
        var (policy, number) = await BilledAsync();
        var (mismatch, refused) = await _slice.PostAsync(Report, new
        {
            producerCode = _producerCode, reportRef = "REP-TOTAL",
            items = new[] { new { invoiceNumber = number, amount = Money(policy.Total) } },
            receiptData = new { totalAmount = Money(policy.Total + 1m) },
        });
        mismatch.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, refused?.ToJsonString());
        refused.Text("code").ShouldBe("BIL-ERR-AMOUNT-MISMATCH");
        (await _slice.ScalarAsync<long>("SELECT count(*) FROM bil.intermediary_collection WHERE report_ref = 'REP-TOTAL'")).ShouldBe(0);

        var request = new { producerCode = _producerCode, reportRef = "REP-ONCE", items = new[] { new { invoiceNumber = number, amount = Money(policy.Total) } } };
        var (first, one) = await _slice.PostAsync(Report, request);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, one?.ToJsonString());
        var receipts = await _slice.ScalarAsync<long>("SELECT count(*) FROM bil.receipt");

        var (second, two) = await _slice.PostAsync(Report, request);
        second.StatusCode.ShouldBe(HttpStatusCode.Conflict, two?.ToJsonString());
        two.Text("code").ShouldBe("BIL-ERR-DUPLICATE");
        (await _slice.ScalarAsync<long>("SELECT count(*) FROM bil.receipt")).ShouldBe(receipts);
    }

    [Fact]
    public async Task BO_BIL_15a_a_file_is_read_line_by_line_and_a_bad_line_is_rejected_alone()
    {
        var (policy, number) = await BilledAsync();
        var csv = "invoiceNumber,amount,currency,collectedOn,insuredReference\n"
            + string.Create(CultureInfo.InvariantCulture, $"{number},{policy.Total},EUR,2026-11-01,POL-1\n")
            + "BAD-LINE,12.345,EUR,,\n"
            + ",5.00,EUR,,\n"
            + "UNKNOWN-1,7.50,EUR,,\n";
        var (response, body) = await _slice.PostAsync(ReportFile, new { producerCode = _producerCode, reportRef = "FILE-001", content = csv });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        Outcome(body, 1).Text("status").ShouldBe("APPLIED");
        Outcome(body, 2).Text("status").ShouldBe("REJECTED");
        Outcome(body, 2).Text("errorCode").ShouldBe("LINE-INVALID");
        Outcome(body, 2).Text("message").ShouldContain("File line 3");
        Outcome(body, 3).Text("status").ShouldBe("REJECTED");
        Outcome(body, 4).Text("status").ShouldBe("SUSPENSE");
        body.Text("collection.source").ShouldBe("FILE");
        body.Text("collection.rejectedCount").ShouldBe("2");
        (await _slice.InvoiceOfAsync(policy.PolicyId)).Text("invoice.state").ShouldBe("PAID");

        var (bad, refused) = await _slice.PostAsync(ReportFile, new { producerCode = _producerCode, reportRef = "FILE-002", content = "number,sum\n1,2\n" });
        bad.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, refused?.ToJsonString());
        refused.Text("code").ShouldBe("BIL-ERR-REPORT-INVALID");
    }

    [Fact]
    public async Task BO_BIL_15a_a_producer_code_without_collect_authority_is_refused()
    {
        var items = new[] { new { invoiceNumber = "X-1", amount = Money(10m) } };
        var (unknown, body) = await _slice.PostAsync(Report, new { producerCode = "PC999999", reportRef = "REP-X", items });
        unknown.StatusCode.ShouldBe(HttpStatusCode.Forbidden, body?.ToJsonString());
        body.Text("code").ShouldBe("BIL-ERR-NO-COLLECT-AUTHORITY");

        var serviceOnly = await NewProducerAsync(collectPremium: false);
        var (denied, refused) = await _slice.PostAsync(Report, new { producerCode = serviceOnly, reportRef = "REP-Y", items });
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, refused?.ToJsonString());

        var (forbidden, _) = await _slice.PostAsync(Report, new { producerCode = _producerCode, reportRef = "REP-Z", items }, roles: "Staff.Claims");
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
