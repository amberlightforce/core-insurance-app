using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Platform.Contracts;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using static CoreIns.IntegrationTests.Claims.ClaimsMoney;

namespace CoreIns.IntegrationTests.Claims.Vendors;

/// <summary>
/// BO-CLM-10: vendor invoices over HTTP on a real PostgreSQL with the real PTY, BIL and the claim financials: an invoice above the service estimate is
/// referred (only a manager approves it), a vendor invoice number is used once, an approved invoice builds and submits its payment set exactly once, and a
/// rejection records its reason.
/// </summary>
public sealed class VendorInvoiceTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static int _afmSeed = Random.Shared.Next(10_000_000, 99_000_000);

    private ClaimsSlice _slice = null!;
    private ClaimsMoney _money = null!;

    public ValueTask InitializeAsync()
    {
        _slice = new ClaimsSlice(database.AppConnectionString);
        _money = new ClaimsMoney(_slice.Factory, _slice.Client, database.SuperuserConnectionString);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private static string NextAfm()
    {
        var digits = Interlocked.Increment(ref _afmSeed).ToString("D8", CultureInfo.InvariantCulture);
        var sum = 0;
        for (var i = 0; i < 8; i++)
        {
            sum += (digits[i] - '0') << (8 - i);
        }

        return digits + (sum % 11 % 10).ToString(CultureInfo.InvariantCulture);
    }

    private async Task<(string Id, string Name)> VendorAsync()
    {
        var name = "Συνεργείο Τιμολογίου " + Guid.NewGuid().ToString("N")[..8];
        var (created, party) = await _money.SendAsync(
            HttpMethod.Post, "/api/pty/v1/parties",
            new { partyType = "ORGANISATION", organisation = new { legalName = name }, identifiers = new[] { new { scheme = "AFM", value = NextAfm() } } }, "Staff.Billing");
        created.StatusCode.ShouldBe(HttpStatusCode.Created, party?.ToJsonString());
        var id = party!["party"]!["partyId"]!.GetValue<string>();
        var (assigned, assignedBody) = await _money.SendAsync(HttpMethod.Post, "/api/pty/v1/party-roles/assign", new { partyId = id, roleType = "VENDOR" }, "Staff.Billing");
        assigned.StatusCode.ShouldBe(HttpStatusCode.OK, assignedBody?.ToJsonString());
        return (id, name);
    }

    /// <summary>A claim with an accepted service request of a new vendor (estimate 500.00) and, when asked, a BIL payee account linked.</summary>
    private async Task<(MoneyClaim Claim, string ServiceId, string VendorId)> AcceptedServiceAsync(bool payee = true, decimal? estimate = 500m)
    {
        var claim = await _money.OpenClaimAsync(ClaimsSlice.Fnol(_slice.Policy(), ClaimsSlice.DaysAgo(5)));
        var vendor = await VendorAsync();
        var (requested, requestedBody) = await _money.SendAsync(
            HttpMethod.Post, "/api/clm/v1/services/request",
            new
            {
                claimId = claim.ClaimId, exposureId = claim.ExposureId, serviceType = "REPAIRER", vendorPartyId = vendor.Id,
                estimate = estimate is null ? null : (object)Money(estimate.Value),
            });
        requested.StatusCode.ShouldBe(HttpStatusCode.OK, requestedBody?.ToJsonString());
        var serviceId = requestedBody.Text("service.serviceId");

        object update = new { expectedRecordVersion = 1, status = "ACCEPTED" };
        if (payee)
        {
            Guid account;
            await using (var scope = Rating.RatingTestSupport.Scope(_slice.Factory.Services, "Staff.ClaimsHandler"))
            {
                account = (await scope.ServiceProvider.GetRequiredService<IBillingPayeeAccountService>().CreateAsync(
                    new PayeeAccountCreateRequest
                    {
                        PartyId = new PartyId(Guid.Parse(vendor.Id)), Purpose = PayeeAccountCreateRequest.PurposeValue.ClaimPayment, Iban = Bil.DisbursementSlice.NewIban(), HolderName = vendor.Name,
                    },
                    CommandOptions.New(), ClaimsSlice.Ct)).PayeeAccountId;
            }

            update = new { expectedRecordVersion = 1, status = "ACCEPTED", payeeAccountId = account };
        }

        var (accepted, acceptedBody) = await _money.SendAsync(HttpMethod.Patch, $"/api/clm/v1/services/{serviceId}", update);
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, acceptedBody?.ToJsonString());
        return (claim, serviceId, vendor.Id);
    }

    private Task<(HttpResponseMessage Response, JsonNode? Body)> SubmitAsync(string serviceId, string number, decimal amount) =>
        _money.SendAsync(
            HttpMethod.Post, "/api/clm/v1/vendor-invoices/submit",
            new { serviceId, invoiceNumber = number, invoiceDate = "2026-11-20", amount = Money(amount) });

    private Task<(HttpResponseMessage Response, JsonNode? Body)> DecideInvoiceAsync(string invoiceId, int version, string decision, string? reason = null, string roles = Manager) =>
        _money.SendAsync(
            HttpMethod.Post, "/api/clm/v1/vendor-invoices/decide", new { invoiceId, expectedRecordVersion = version, decision, reasonCode = reason }, roles);

    [Fact]
    public async Task An_invoice_over_the_estimate_is_referred_and_only_a_manager_approves_it()
    {
        var (claim, serviceId, _) = await AcceptedServiceAsync();

        var (ok, okBody) = await SubmitAsync(serviceId, "INV-1", 400m);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, okBody?.ToJsonString());
        okBody.Text("invoice.status").ShouldBe("SUBMITTED");

        // 400 + 150 is above the 500 estimate.
        var (over, overBody) = await SubmitAsync(serviceId, "INV-2", 150m);
        over.StatusCode.ShouldBe(HttpStatusCode.OK, overBody?.ToJsonString());
        overBody.Text("invoice.status").ShouldBe("REFERRED");
        overBody.Text("invoice.referralReason").ShouldBe("OVER_ESTIMATE");

        var id = overBody.Text("invoice.invoiceId");
        var (denied, deniedBody) = await DecideInvoiceAsync(id, 1, "APPROVE", roles: Handler);
        denied.StatusCode.ShouldNotBe(HttpStatusCode.OK, deniedBody?.ToJsonString());
        deniedBody.Text("code").ShouldBe("CLM-ERR-AUTHORITY");
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.claim_payment WHERE claim_id = '{claim.ClaimId}'")).ShouldBe(0);
    }

    [Fact]
    public async Task An_invoice_number_is_used_once_per_vendor_and_the_service_must_be_accepted()
    {
        var (_, serviceId, _) = await AcceptedServiceAsync();
        (await SubmitAsync(serviceId, "DUP-1", 100m)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (dup, dupBody) = await SubmitAsync(serviceId, " DUP-1 ", 50m);
        dup.StatusCode.ShouldBe(HttpStatusCode.Conflict, dupBody?.ToJsonString());
        dupBody.Text("code").ShouldBe("CLM-ERR-INVOICE-DUPLICATE");
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.vendor_invoice WHERE service_id = '{serviceId}'")).ShouldBe(1);

        // A service that is only requested cannot be invoiced; an unknown one is not found.
        var claim = await _money.OpenClaimAsync(ClaimsSlice.Fnol(_slice.Policy(), ClaimsSlice.DaysAgo(5)));
        var vendor = await VendorAsync();
        var requested = (await _money.SendAsync(HttpMethod.Post, "/api/clm/v1/services/request", new { claimId = claim.ClaimId, serviceType = "TOW", vendorPartyId = vendor.Id })).Body.Text("service.serviceId");
        var (early, earlyBody) = await SubmitAsync(requested, "EARLY-1", 10m);
        early.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, earlyBody?.ToJsonString());
        earlyBody.Text("code").ShouldBe("CLM-ERR-SERVICE-STATE");
        (await SubmitAsync(Guid.NewGuid().ToString(), "X-1", 10m)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SubmitAsync(serviceId, "NEG-1", -5m)).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_invoice_on_a_service_without_an_estimate_is_referred()
    {
        var (_, serviceId, _) = await AcceptedServiceAsync(payee: false, estimate: null);
        var (response, body) = await SubmitAsync(serviceId, "NOEST-1", 80m);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("invoice.status").ShouldBe("REFERRED");
        body.Text("invoice.referralReason").ShouldBe("NO_ESTIMATE");
    }

    [Fact]
    public async Task An_approved_invoice_builds_its_payment_once()
    {
        var (claim, serviceId, vendorId) = await AcceptedServiceAsync();
        var (submitted, submittedBody) = await SubmitAsync(serviceId, "PAY-1", 300m);
        submitted.StatusCode.ShouldBe(HttpStatusCode.OK, submittedBody?.ToJsonString());
        var id = submittedBody.Text("invoice.invoiceId");

        var (approved, approvedBody) = await DecideInvoiceAsync(id, 1, "APPROVE");
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, approvedBody?.ToJsonString());
        approvedBody.Text("invoice.status").ShouldBe("APPROVED");
        var setId = approvedBody.Text("invoice.setId");
        setId.ShouldNotBeNullOrEmpty();

        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.claim_payment WHERE claim_id = '{claim.ClaimId}' AND set_id = '{setId}' AND payee_party_id = '{vendorId}' AND amount = 300")).ShouldBe(1);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM plt.outbox_message WHERE aggregate_id = '{claim.ClaimId}' AND event_type = 'VendorInvoiceApproved'")).ShouldBe(1);

        // Deciding again pays nothing more.
        var (again, againBody) = await DecideInvoiceAsync(id, 2, "APPROVE");
        again.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, againBody?.ToJsonString());
        againBody.Text("code").ShouldBe("CLM-ERR-SERVICE-STATE");
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.claim_payment WHERE claim_id = '{claim.ClaimId}'")).ShouldBe(1);
    }

    [Fact]
    public async Task A_rejection_needs_a_reason_and_pays_nothing()
    {
        var (claim, serviceId, _) = await AcceptedServiceAsync();
        var id = (await SubmitAsync(serviceId, "REJ-1", 100m)).Body.Text("invoice.invoiceId");

        (await DecideInvoiceAsync(id, 1, "REJECT")).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var (rejected, rejectedBody) = await DecideInvoiceAsync(id, 1, "REJECT", "NOT_AS_AGREED");
        rejected.StatusCode.ShouldBe(HttpStatusCode.OK, rejectedBody?.ToJsonString());
        rejectedBody.Text("invoice.status").ShouldBe("REJECTED");
        rejectedBody.Text("invoice.rejectReason").ShouldBe("NOT_AS_AGREED");
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.claim_payment WHERE claim_id = '{claim.ClaimId}'")).ShouldBe(0);

        // A rejected invoice no longer counts against the estimate, and a stale or unknown id is refused.
        (await SubmitAsync(serviceId, "REJ-2", 500m)).Body.Text("invoice.status").ShouldBe("SUBMITTED");
        (await DecideInvoiceAsync(id, 1, "APPROVE")).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await DecideInvoiceAsync(Guid.NewGuid().ToString(), 1, "APPROVE")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
