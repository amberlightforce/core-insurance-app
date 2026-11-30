using CoreIns.IntegrationTests.Reinsurance.Registry;
using System.Globalization;
using System.Net;
using CoreIns.IntegrationTests.Bil.Delinquency;
using CoreIns.Modules.Billing.Commands;
using CoreIns.Modules.Billing.Domain;
using CoreIns.Modules.Compliance.Contracts;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static CoreIns.IntegrationTests.Bil.BillingSlice;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Bil;

/// <summary>
/// BO-BIL-05: a copy of an invoice goes to DOC without changing the invoice (an unknown or foreign invoice is refused); a dispute leaves the
/// invoice out of the arrears, puts an open delinquency case on hold (the clock pauses) and releasing it resumes the clock.
/// </summary>
public sealed class InvoiceServicingTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private readonly FakeNoticeDocuments _documents = new();
    private readonly FakeNonpayClocks _clocks = new();
    private readonly MutableClock _time = new(Instant.FromDateTimeOffset(DateTimeOffset.UtcNow));
    private BillingSlice _slice = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _slice = new BillingSlice(database, services =>
        {
            services.RemoveAll<IDocumentRequestService>();
            services.AddSingleton<IDocumentRequestService>(_documents);
            services.RemoveAll<IComplianceClockService>();
            services.AddSingleton<IComplianceClockService>(_clocks);
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(_time);
        });
        await _slice.SeedAsync();
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private sealed record Billed(BoundPolicy Policy, string AccountId, string InvoiceId, string ItemId);

    private async Task<Billed> BilledAsync()
    {
        var policy = await _slice.BindAsync();
        await _slice.DrainAsync();
        var invoice = await _slice.InvoiceOfAsync(policy.PolicyId);
        var id = invoice.Text("invoice.invoiceId");
        var item = await _slice.ScalarAsync<string>($"SELECT invoice_item_id::text FROM bil.invoice_item WHERE invoice_id = '{id}' ORDER BY line_no LIMIT 1");
        return new Billed(policy, invoice.Text("invoice.billingAccountId"), id, item);
    }

    private async Task<TResult> RunAsync<TCommand, TResult>(Billed billed, TCommand command)
        where TCommand : ICommand<TResult>
    {
        var envelope = (await _slice.EnvelopesAsync(billed.AccountId)).First();
        await using var scope = _slice.Policy.Factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<RequestContext>();
        context.Actor = ActorRef.Service("invoice-servicing-test");
        context.LegalEntity = envelope.LegalEntity;
        context.Jurisdiction = envelope.Jurisdiction;
        context.ConfigurationHash = envelope.ConfigurationHash;
        var result = await scope.ServiceProvider.GetRequiredService<ICommandHandler<TCommand, TResult>>().HandleAsync(command, Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        return result.Value;
    }

    private Task<int> OpenAsync(Billed b) =>
        RunAsync<OpenDelinquency, int>(b, new OpenDelinquency(new PolicyTermId(Guid.Parse(b.Policy.TermId)), DelinquencyTrigger.PaymentReturn));

    private Task<string> CaseStateAsync(Billed b) => _slice.ScalarAsync<string>($"SELECT state FROM bil.delinquency_case WHERE term_id = '{b.Policy.TermId}'");

    [Fact]
    public async Task BO_BIL_05_send_copy_requests_a_document_and_leaves_the_invoice_alone()
    {
        var b = await BilledAsync();
        var stateBefore = await _slice.ScalarAsync<string>($"SELECT state FROM bil.invoice WHERE invoice_id = '{b.InvoiceId}'");

        var (response, body) = await _slice.PostAsync("/api/bil/v1/invoices/send-copy", new { invoiceId = b.InvoiceId, language = "en" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("invoiceId").ShouldBe(b.InvoiceId);
        body.Text("status").ShouldBe("Rendered");
        _documents.Requests.Count.ShouldBe(1);
        _documents.Requests[0].TemplateKey.ShouldBe("DT-INVOICE-COPY");
        _documents.Requests[0].Language.ShouldBe("en");
        _documents.Requests[0].Subject.Type.ShouldBe("Invoice");
        _documents.Requests[0].Placeholders["invoiceNumber"].ShouldNotBeNullOrEmpty();
        (await _slice.ScalarAsync<string>($"SELECT state FROM bil.invoice WHERE invoice_id = '{b.InvoiceId}'")).ShouldBe(stateBefore);

        (await _slice.PostAsync("/api/bil/v1/invoices/send-copy", new { invoiceId = b.InvoiceId }, Reader)).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BO_BIL_05_send_copy_is_refused_for_an_unknown_or_foreign_legal_entity_invoice()
    {
        var b = await BilledAsync();
        (await _slice.PostAsync("/api/bil/v1/invoices/send-copy", new { invoiceId = Guid.NewGuid() })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // The same invoice seen from another legal entity: the row's entity no longer matches the caller's.
        await _slice.ScalarAsync<long>($"""
            WITH u AS (UPDATE bil.invoice SET legal_entity_id = gen_random_uuid() WHERE invoice_id = '{b.InvoiceId}' RETURNING 1) SELECT count(*) FROM u
            """);
        var (response, problem) = await _slice.PostAsync("/api/bil/v1/invoices/send-copy", new { invoiceId = b.InvoiceId });
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound, problem?.ToJsonString());
        problem.Text("code").ShouldBe("BIL-ERR-NOT-FOUND");
        _documents.Requests.Count.ShouldBe(0);
    }

    [Fact]
    public async Task BO_BIL_05_dispute_pauses_the_delinquency_timer_and_release_resumes_it()
    {
        var b = await BilledAsync();
        (await OpenAsync(b)).ShouldBe(1);
        var document = new DocumentId(await _slice.ScalarAsync<Guid>($"SELECT notice_document_id FROM bil.delinquency_case WHERE term_id = '{b.Policy.TermId}'"));
        (await RunAsync<NoticeDelivered, int>(b, new NoticeDelivered(document, new BusinessDate(2026, 11, 3), "REGISTERED_POST", "REGISTERED_POST_PROOF:test"))).ShouldBe(1);
        (await CaseStateAsync(b)).ShouldBe("CLOCK_RUNNING");

        var (response, body) = await _slice.PostAsync("/api/bil/v1/invoices/dispute", new { invoiceId = b.InvoiceId, reasonCode = "NOT_MY_POLICY", comment = "customer called" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["openDisputes"]!.GetValue<int>().ShouldBe(1);
        body["delinquencyOnHold"]!.GetValue<bool>().ShouldBeTrue();
        (await CaseStateAsync(b)).ShouldBe("ON_HOLD");
        _clocks.Paused.Count.ShouldBe(1);

        // A second identical dispute changes nothing.
        var (again, repeat) = await _slice.PostAsync("/api/bil/v1/invoices/dispute", new { invoiceId = b.InvoiceId, reasonCode = "NOT_MY_POLICY" });
        again.StatusCode.ShouldBe(HttpStatusCode.OK, repeat?.ToJsonString());
        repeat!["changed"]!.GetValue<int>().ShouldBe(0);
        _clocks.Paused.Count.ShouldBe(1);

        var (released, freed) = await _slice.PostAsync("/api/bil/v1/invoices/dispute", new { invoiceId = b.InvoiceId, release = true });
        released.StatusCode.ShouldBe(HttpStatusCode.OK, freed?.ToJsonString());
        freed!["openDisputes"]!.GetValue<int>().ShouldBe(0);
        freed["delinquencyOnHold"]!.GetValue<bool>().ShouldBeFalse();
        (await CaseStateAsync(b)).ShouldBe("CLOCK_RUNNING");
        _clocks.Resumed.Count.ShouldBe(1);
    }

    [Fact]
    public async Task BO_BIL_05_a_disputed_invoice_is_not_chased_and_a_wrong_item_or_reason_is_refused()
    {
        var b = await BilledAsync();
        (await _slice.PostAsync("/api/bil/v1/invoices/dispute", new { invoiceId = b.InvoiceId })).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest); // no reason
        (await _slice.PostAsync("/api/bil/v1/invoices/dispute", new { invoiceId = b.InvoiceId, reasonCode = "WRONG_ITEM", itemIds = new[] { Guid.NewGuid() } })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var (response, body) = await _slice.PostAsync("/api/bil/v1/invoices/dispute", new { invoiceId = b.InvoiceId, reasonCode = "AMOUNT_WRONG", itemIds = new[] { b.ItemId } });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.invoice_dispute WHERE invoice_id = '{b.InvoiceId}' AND invoice_item_id = '{b.ItemId}' AND state = 'OPEN'")).ShouldBe(1);

        // Disputing the whole invoice as well covers every item; arrears of the disputed amount are not chased (no case opens when nothing else is open).
        await _slice.PostAsync("/api/bil/v1/invoices/dispute", new { invoiceId = b.InvoiceId, reasonCode = "AMOUNT_WRONG" });
        var items = await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.invoice_item WHERE invoice_id = '{b.InvoiceId}'");
        items.ShouldBeGreaterThan(0);
        (await OpenAsync(b)).ShouldBe(0);
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.delinquency_case WHERE term_id = '{b.Policy.TermId}'")).ShouldBe(0);

        // Released, the invoice is chased again.
        (await _slice.PostAsync("/api/bil/v1/invoices/dispute", new { invoiceId = b.InvoiceId, release = true })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await OpenAsync(b)).ShouldBe(1);
    }

    private static string Reader => "Staff.Underwriter";
}
