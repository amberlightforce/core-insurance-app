using System.Net;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Claims.Contracts;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using CoreIns.Testing.Contracts.Fakes.Billing;
using CoreIns.Testing.Contracts.Fakes.Claims;
using CoreIns.Testing.Contracts.Fakes.Party;
using CoreIns.Testing.Contracts.Fakes.Policy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoreIns.IntegrationTests.Channels;

/// <summary>
/// BO-CHN-10: the partner finance, book and vendor resources. BIL, POL, PTY and CLM are the generated sandbox doubles. The partner acts for producer
/// code PC1, which holds Alice's policy (POL-A); Carol's policy (POL-C) belongs to PC2. Account ACC-1 bills POL-A, ACC-2 bills POL-C and ACC-3 bills both.
/// </summary>
public sealed class PartnerFinanceApiTests(PostgresFixture database) : PortalEngagementHost(database), IClassFixture<PostgresFixture>
{
    private const string Partner = "Partner.Api";
    private readonly FakeBillingBillingAccountService _accounts = new();
    private readonly FakeBillingInvoiceService _invoices = new();
    private readonly FakeBillingCommissionService _commission = new();
    private readonly FakeBillingAccountCurrentService _statements = new();
    private readonly FakeBillingIntermediaryCollectionService _collections = new();
    private readonly FakePolicySegmentService _segments = new();
    private readonly FakePartyProducerOfRecordService _producers = new();
    private readonly FakeClaimsClaimTrackingService _tracking = new();
    private readonly FakeClaimsServiceService _services = new();
    private readonly FakeClaimsVendorInvoiceService _vendorInvoices = new();
    private readonly BillingAccountId _acc1 = BillingAccountId.New();
    private readonly BillingAccountId _acc2 = BillingAccountId.New();
    private readonly BillingAccountId _acc3 = BillingAccountId.New();
    private readonly Guid _serviceOfA = Guid.NewGuid();
    private readonly ClaimId _claimA = ClaimId.New();

    protected override void ConfigureExtra(IServiceCollection services, FakePolicyPolicyService policies)
    {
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

        // Billing accounts.
        var canned = _accounts.Canned<BillingAccountGetResponse>("bil.BillingAccount.get");
        var term = canned.Account.Terms[0];
        BillingTermView Term(PolicyId id, string no) => term with { PolicyId = id, PolicyNumber = PolicyNumber.Parse(no) };
        BillingAccountGetResponse Account(BillingAccountId id, string number, params BillingTermView[] terms) =>
            canned with { Account = canned.Account with { BillingAccountId = id, AccountNumber = AccountNumber.Parse(number), Terms = terms, Currency = Currency.EUR } };
        var accounts = new[]
        {
            Account(_acc1, "ACC-1", Term(PolicyAlice, "POL-A")), Account(_acc2, "ACC-2", Term(PolicyCarol, "POL-C")), Account(_acc3, "ACC-3", Term(PolicyAlice, "POL-A"), Term(PolicyCarol, "POL-C")),
        };
        _accounts.Setup("bil.BillingAccount.get", call =>
        {
            var id = (string)call.Arguments[0]!;
            return accounts.FirstOrDefault(a => a.Account.AccountNumber.Value == id || a.Account.BillingAccountId.Value.ToString("D") == id)
                ?? throw new DomainException(DomainError.Of(ModuleCode.BIL, "NOT-FOUND", "No such account."));
        });

        // Invoices: INV-A1 (open 50) on ACC-1 for POL-A, INV-C1 on ACC-2 for POL-C.
        var invoice = _invoices.Canned<InvoiceGetResponse>("bil.Invoice.get");
        InvoiceGetResponse Inv(string number, BillingAccountId account, PolicyId policy) => invoice with
        {
            Invoice = invoice.Invoice with
            {
                InvoiceId = InvoiceId.New(), InvoiceNumber = InvoiceNumber.Parse(number), BillingAccountId = account, PolicyId = policy, State = InvoiceView.StateValue.Due,
                Total = Money.Of(50m, "EUR"), Paid = Money.Of(0m, "EUR"), Open = Money.Of(50m, "EUR"),
            },
        };
        var invoicesByNumber = new[] { Inv("INV-A1", _acc1, PolicyAlice), Inv("INV-C1", _acc2, PolicyCarol) };
        _invoices.Setup("bil.Invoice.get", call => invoicesByNumber.FirstOrDefault(i => i.Invoice.InvoiceNumber.Value == (string)call.Arguments[0]!)
            ?? throw new DomainException(DomainError.Of(ModuleCode.BIL, "NOT-FOUND", "No such invoice.")));
        var listTemplate = _invoices.Canned<InvoiceListPage>("bil.Invoice.list").Items[0];
        _invoices.Setup("bil.Invoice.list", call =>
        {
            var account = (BillingAccountId?)call.Arguments[2];
            var policy = (PolicyId?)call.Arguments[3];
            return new InvoiceListPage
            {
                Items = [.. invoicesByNumber.Where(i => (account is null || i.Invoice.BillingAccountId == account) && (policy is null || i.Invoice.PolicyId == policy)).Select(i => listTemplate with { Invoice = i.Invoice })],
                NextCursor = null,
                Limit = 100,
            };
        });

        // Commission statements: the double answers for whatever producer code is asked, and adds a foreign line the facade must drop.
        var page = _commission.Canned<CommissionStatementsPage>("bil.Commission.statements");
        _commission.Setup("bil.Commission.statements", call =>
        {
            var code = (string?)call.Arguments[2] ?? "PC1";
            var own = page.Items[0] with { Statement = page.Items[0].Statement with { ProducerCode = code, Period = "2026-10", Currency = "EUR" }, Lines = [page.Items[0].Lines[0] with { ProducerCode = code }] };
            var foreign = page.Items[0] with { Statement = page.Items[0].Statement with { ProducerCode = "PC2", Period = "2026-10", Currency = "EUR" }, Lines = [page.Items[0].Lines[0] with { ProducerCode = "PC2" }] };
            return new CommissionStatementsPage { Items = [own, foreign], NextCursor = null, Limit = 25 };
        });

        // Account current: the id carries the producer code.
        var statement = _statements.Canned<AccountCurrentGetResponse>("bil.AccountCurrent.get");
        _statements.Setup("bil.AccountCurrent.get", call =>
        {
            var parts = ((string)call.Arguments[0]!).Split('~');
            return statement with { Statement = statement.Statement with { ProducerCode = parts[0], Period = parts[1], Currency = parts[2] } };
        });

        // Collections.
        var collection = _collections.Canned<IntermediaryCollectionReportResponse>("bil.IntermediaryCollection.report");
        _collections.Setup("bil.IntermediaryCollection.report", call =>
        {
            var request = (IntermediaryCollectionReportRequest)call.Arguments[0]!;
            return collection with { Collection = collection.Collection with { ProducerCode = request.ProducerCode, ReportRef = request.ReportRef, LineCount = request.Items.Count } };
        });

        // Book feed: one page of a foreign policy only, then a page of both, then the end.
        var segment = _segments.Canned<SegmentChangesPage>("pol.Segment.changes").Items[0];
        var t0 = Instant.FromUtcDateTime(DateTime.UtcNow.AddDays(-3));
        SegmentChangesItem Seg(PolicyId policy, int day) => segment with { PolicyId = policy, SegmentId = SegmentId.New(), ChangedAt = t0.Plus(TimeSpan.FromDays(day)), RecordedFrom = t0.Plus(TimeSpan.FromDays(day)) };
        var foreignOnly = new SegmentChangesPage { Items = [Seg(PolicyCarol, 0)], NextCursor = "c2", Limit = 25 };
        var mixed = new SegmentChangesPage { Items = [Seg(PolicyCarol, 1), Seg(PolicyAlice, 1), Seg(PolicyAlice, 2)], NextCursor = null, Limit = 25 };
        _segments.Setup("pol.Segment.changes", call => (string?)call.Arguments[0] == "c2" ? mixed : foreignOnly);

        // Claims and vendors.
        ClaimTrackingView View(string number, PartyId insured, string policy, ClaimId id) => new()
        {
            ClaimId = id, ClaimNumber = ClaimNumber.Parse(number), PolicyNumber = PolicyNumber.Parse(policy), InsuredPartyId = insured, Status = "OPEN", LargeLoss = false, AgeDays = 3,
        };
        var views = new[] { View("CLM-A", Alice, "POL-A", _claimA), View("CLM-C", Carol, "POL-C", ClaimId.New()) };
        _tracking.Setup("clm.ClaimTracking.get", call => new ClaimTrackingGetResponse
        {
            TrackingView = views.SingleOrDefault(v => v.ClaimNumber.Value == (string)call.Arguments[0]!)
                ?? throw new DomainException(DomainError.Of(ModuleCode.CLM, "NOT-FOUND", "No such claim.")),
        });
        var requested = _services.Canned<ServiceRequestResponse>("clm.Service.request");
        _services.Setup("clm.Service.request", call =>
        {
            var request = (ServiceRequestRequest)call.Arguments[0]!;
            return requested with { Service = requested.Service with { ServiceId = _serviceOfA, ClaimId = request.ClaimId, VendorPartyId = request.VendorPartyId, ServiceType = (ServiceView.ServiceTypeValue)(int)request.ServiceType } };
        });
        var listed = _services.Canned<ServiceListPage>("clm.Service.list");
        _services.Setup("clm.Service.list", call => (string)call.Arguments[0]! == _claimA.Value.ToString("D")
            ? listed with { Items = [listed.Items[0] with { ServiceId = _serviceOfA, ClaimId = _claimA }] }
            : listed with { Items = [] });
        var submitted = _vendorInvoices.Canned<VendorInvoiceSubmitResponse>("clm.VendorInvoice.submit");
        _vendorInvoices.Setup("clm.VendorInvoice.submit", call =>
        {
            var request = (VendorInvoiceSubmitRequest)call.Arguments[0]!;
            return submitted with { Invoice = submitted.Invoice with { ServiceId = request.ServiceId, ClaimId = _claimA, InvoiceNumber = request.InvoiceNumber, Amount = request.Amount, InvoiceDate = request.InvoiceDate } };
        });

        services.RemoveAll<IBillingBillingAccountService>();
        services.AddSingleton<IBillingBillingAccountService>(_accounts);
        services.RemoveAll<IBillingInvoiceService>();
        services.AddSingleton<IBillingInvoiceService>(_invoices);
        services.RemoveAll<IBillingCommissionService>();
        services.AddSingleton<IBillingCommissionService>(_commission);
        services.RemoveAll<IBillingAccountCurrentService>();
        services.AddSingleton<IBillingAccountCurrentService>(_statements);
        services.RemoveAll<IBillingIntermediaryCollectionService>();
        services.AddSingleton<IBillingIntermediaryCollectionService>(_collections);
        services.RemoveAll<IPolicySegmentService>();
        services.AddSingleton<IPolicySegmentService>(_segments);
        services.RemoveAll<IPartyProducerOfRecordService>();
        services.AddSingleton<IPartyProducerOfRecordService>(_producers);
        services.RemoveAll<IClaimsClaimTrackingService>();
        services.AddSingleton<IClaimsClaimTrackingService>(_tracking);
        services.RemoveAll<IClaimsServiceService>();
        services.AddSingleton<IClaimsServiceService>(_services);
        services.RemoveAll<IClaimsVendorInvoiceService>();
        services.AddSingleton<IClaimsVendorInvoiceService>(_vendorInvoices);
    }

    private async Task<string> PartnerAsync(params string[] codes)
    {
        var p = "partner-" + Id();
        await ActivateMatrixAsync();
        await OnboardPartnerAsync(p, codes.Length == 0 ? ["PC1"] : codes);
        return p;
    }

    [Fact]
    public async Task Billing_account_is_found_by_account_or_policy_number_only_when_wholly_in_the_book()
    {
        var p = await PartnerAsync();
        var own = await GetAsync("/api/chn/v1/billing-accounts/ACC-1", p, Partner);
        own.Response.StatusCode.ShouldBe(HttpStatusCode.OK, own.Text);
        own.Body!["accountNumber"]!.GetValue<string>().ShouldBe("ACC-1");
        own.Body["policyNumbers"]!.AsArray().Select(n => n!.GetValue<string>()).ShouldBe(["POL-A"]);
        own.Body["invoices"]!.AsArray().Select(i => i!["invoiceNumber"]!.GetValue<string>()).ShouldBe(["INV-A1"]);

        var byPolicy = await GetAsync("/api/chn/v1/billing-accounts/POL-A", p, Partner);
        byPolicy.Response.StatusCode.ShouldBe(HttpStatusCode.OK, byPolicy.Text);
        byPolicy.Body!["accountNumber"]!.GetValue<string>().ShouldBe("ACC-1");

        // Another book's account, an account that also bills another book's policy, an unknown number and a customer all get the same answer.
        foreach (var no in new[] { "ACC-2", "ACC-3", "POL-C", "ACC-404" })
        {
            (await GetAsync("/api/chn/v1/billing-accounts/" + no, p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound, no);
        }

        (await GetAsync("/api/chn/v1/billing-accounts/ACC-1", "cust-" + Id())).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync("/api/chn/v1/billing-accounts/ACC-1", "partner-unknown", Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Payment_link_is_for_an_open_invoice_of_the_book_and_never_takes_money()
    {
        var p = await PartnerAsync();
        var ok = await PostAsync("/api/chn/v1/invoices/INV-A1/payment-links", p, new { }, Partner);
        ok.Response.StatusCode.ShouldBe(HttpStatusCode.OK, ok.Text);
        ok.Body!["payable"]!.GetValue<bool>().ShouldBeTrue();
        ok.Body["decision"]!.GetValue<string>().ShouldBe("ALLOW");
        ok.Body["payUrl"]!.GetValue<string>().ShouldStartWith("/pay/");
        ok.Body["amount"]!["amount"]!.GetValue<string>().ShouldBe("50");

        var partial = await PostAsync("/api/chn/v1/invoices/INV-A1/payment-links?dryRun=true", p, new { amount = new { amount = "20.00", currency = "EUR" } }, Partner);
        partial.Response.StatusCode.ShouldBe(HttpStatusCode.OK, partial.Text);
        partial.Body!["dryRun"]!.GetValue<bool>().ShouldBeTrue();

        (await PostAsync("/api/chn/v1/invoices/INV-A1/payment-links", p, new { amount = new { amount = "80.00", currency = "EUR" } }, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync("/api/chn/v1/invoices/INV-C1/payment-links", p, new { }, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync("/api/chn/v1/invoices/INV-X/payment-links", p, new { }, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        _accounts.CallsTo("bil.BillingAccount.get").ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Collection_report_needs_the_partners_producer_code_and_invoices_of_its_book()
    {
        var p = await PartnerAsync();
        object Body(string invoice, string? code = null) => new
        {
            producerCode = code, reportRef = "REP-" + Id(), items = new[] { new { invoiceNumber = invoice, amount = new { amount = "50.00", currency = "EUR" } } },
        };

        var before = _collections.CallsTo("bil.IntermediaryCollection.report").Count;
        var dry = await PostAsync("/api/chn/v1/collections?dryRun=true", p, Body("INV-A1"), Partner);
        dry.Response.StatusCode.ShouldBe(HttpStatusCode.OK, dry.Text);
        dry.Body!["status"]!.GetValue<string>().ShouldBe("PREVIEW");
        _collections.CallsTo("bil.IntermediaryCollection.report").Count.ShouldBe(before);

        var ok = await PostAsync("/api/chn/v1/collections", p, Body("INV-A1"), Partner);
        ok.Response.StatusCode.ShouldBe(HttpStatusCode.OK, ok.Text);
        ok.Body!["producerCode"]!.GetValue<string>().ShouldBe("PC1");
        var sent = (IntermediaryCollectionReportRequest)_collections.CallsTo("bil.IntermediaryCollection.report")[^1].Arguments[0]!;
        sent.ProducerCode.ShouldBe("PC1");

        var calls = _collections.CallsTo("bil.IntermediaryCollection.report").Count;
        (await PostAsync("/api/chn/v1/collections", p, Body("INV-C1"), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync("/api/chn/v1/collections", p, Body("INV-NOPE"), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync("/api/chn/v1/collections", p, Body("INV-A1", "PC2"), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        _collections.CallsTo("bil.IntermediaryCollection.report").Count.ShouldBe(calls);
    }

    [Fact]
    public async Task Account_current_and_commission_statements_are_only_for_the_partners_own_producer_code()
    {
        var p = await PartnerAsync();
        var statement = await GetAsync("/api/chn/v1/account-current?period=2026-10", p, Partner);
        statement.Response.StatusCode.ShouldBe(HttpStatusCode.OK, statement.Text);
        statement.Body!["producerCode"]!.GetValue<string>().ShouldBe("PC1");
        ((string)_statements.CallsTo("bil.AccountCurrent.get")[^1].Arguments[0]!).ShouldBe("PC1~2026-10~EUR");

        var calls = _statements.CallsTo("bil.AccountCurrent.get").Count;
        (await GetAsync("/api/chn/v1/account-current?producerCode=PC2&period=2026-10", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetAsync("/api/chn/v1/account-current?period=2026-13", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        _statements.CallsTo("bil.AccountCurrent.get").Count.ShouldBe(calls);

        var list = await GetAsync("/api/chn/v1/commission-statements", p, Partner);
        list.Response.StatusCode.ShouldBe(HttpStatusCode.OK, list.Text);
        list.Body!["items"]!.AsArray().Select(i => i!["producerCode"]!.GetValue<string>()).ShouldBe(["PC1"]);
        list.Body["items"]![0]!["lines"]!.AsArray().Count.ShouldBe(1);
        ((string?)_commission.CallsTo("bil.Commission.statements")[^1].Arguments[2]).ShouldBe("PC1");
        (await GetAsync("/api/chn/v1/commission-statements?producerCode=PC2", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetAsync("/api/chn/v1/commission-statements", "cust-" + Id())).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_partner_with_two_producer_codes_must_name_one()
    {
        var p = await PartnerAsync("PC1", "PC9");
        (await GetAsync("/api/chn/v1/commission-statements", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetAsync("/api/chn/v1/commission-statements?producerCode=PC9", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetAsync("/api/chn/v1/commission-statements?producerCode=PC2", p, Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Book_changes_feed_skips_foreign_policies_and_keeps_the_feed_order()
    {
        var p = await PartnerAsync();
        var first = await GetAsync("/api/chn/v1/book/changes?limit=25", p, Partner);
        first.Response.StatusCode.ShouldBe(HttpStatusCode.OK, first.Text);
        first.Text.ShouldNotContain("POL-C");
        var items = first.Body!["items"]!.AsArray();
        items.Count.ShouldBe(2);
        items.Select(i => i!["policyNumber"]!.GetValue<string>()).ShouldBe(["POL-A", "POL-A"]);
        items.Select(i => DateTimeOffset.Parse(i!["changedAt"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture)).ShouldBeInOrder();
        items.Select(i => i!["producerCode"]!.GetValue<string>()).Distinct().ShouldBe(["PC1"]);
        first.Body["nextCursor"].ShouldBeNull();
        (await GetAsync("/api/chn/v1/book/changes", "cust-" + Id())).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync("/api/chn/v1/book/changes", "partner-unknown", Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Vendor_service_and_invoice_need_a_claim_of_the_book()
    {
        var p = await PartnerAsync();
        var vendor = Guid.NewGuid();
        object Service(string claim) => new { claimNumber = claim, serviceType = "ASSESSOR", vendorPartyId = vendor, estimate = new { amount = "300.00", currency = "EUR" } };
        var ok = await PostAsync("/api/chn/v1/vendor/services", p, Service("CLM-A"), Partner);
        ok.Response.StatusCode.ShouldBe(HttpStatusCode.OK, ok.Text);
        ok.Body!["serviceId"]!.GetValue<string>().ShouldBe(_serviceOfA.ToString("D"));
        ((ServiceRequestRequest)_services.CallsTo("clm.Service.request")[^1].Arguments[0]!).ClaimId.ShouldBe(_claimA);

        var calls = _services.CallsTo("clm.Service.request").Count;
        (await PostAsync("/api/chn/v1/vendor/services", p, Service("CLM-C"), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync("/api/chn/v1/vendor/services", p, Service("CLM-404"), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var dry = await PostAsync("/api/chn/v1/vendor/services?dryRun=true", p, Service("CLM-A"), Partner);
        dry.Response.StatusCode.ShouldBe(HttpStatusCode.OK, dry.Text);
        dry.Body!["status"]!.GetValue<string>().ShouldBe("PREVIEW");
        _services.CallsTo("clm.Service.request").Count.ShouldBe(calls);

        object Invoice(string claim, Guid service) => new
        {
            claimNumber = claim, serviceId = service, invoiceNumber = "VI-" + Id(), invoiceDate = "2026-11-20", amount = new { amount = "280.00", currency = "EUR" },
        };
        var invoice = await PostAsync("/api/chn/v1/vendor/invoices", p, Invoice("CLM-A", _serviceOfA), Partner);
        invoice.Response.StatusCode.ShouldBe(HttpStatusCode.OK, invoice.Text);
        invoice.Body!["claimNumber"]!.GetValue<string>().ShouldBe("CLM-A");
        var submits = _vendorInvoices.CallsTo("clm.VendorInvoice.submit").Count;
        (await PostAsync("/api/chn/v1/vendor/invoices", p, Invoice("CLM-A", Guid.NewGuid()), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync("/api/chn/v1/vendor/invoices", p, Invoice("CLM-C", _serviceOfA), Partner)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        _vendorInvoices.CallsTo("clm.VendorInvoice.submit").Count.ShouldBe(submits);
    }
}
