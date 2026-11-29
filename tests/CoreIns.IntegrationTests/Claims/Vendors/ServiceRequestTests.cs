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
/// BO-CLM-09: vendor service requests over HTTP on a real PostgreSQL with the real PTY and BIL: the vendor must be an organisation with the VENDOR role,
/// the lifecycle REQUESTED, ACCEPTED, COMPLETED (cancel after completion refused), the payee account shows the masked IBAN only, and a restricted claim
/// hides vendor names.
/// </summary>
public sealed class ServiceRequestTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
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

    /// <summary>An organisation party, optionally given the VENDOR role (needs the AFM it carries).</summary>
    private async Task<(string Id, string Name)> VendorAsync(bool role = true, bool organisation = true)
    {
        var name = "Συνεργείο Δοκιμής " + Guid.NewGuid().ToString("N")[..8];
        object body = organisation
            ? new { partyType = "ORGANISATION", organisation = new { legalName = name }, identifiers = new[] { new { scheme = "AFM", value = NextAfm() } } }
            : new
            {
                partyType = "PERSON",
                person = new { givenNames = "Γιώργος", familyName = "Παππάς", fatherName = "Νίκος", birthDate = "1980-05-17" },
                identifiers = new[] { new { scheme = "AFM", value = NextAfm() } },
                reason = "NEW_CUSTOMER",
            };
        var (created, party) = await _money.SendAsync(HttpMethod.Post, "/api/pty/v1/parties", body, "Staff.Billing");
        created.StatusCode.ShouldBe(HttpStatusCode.Created, party?.ToJsonString());
        var id = party!["party"]!["partyId"]!.GetValue<string>();
        if (role)
        {
            var (assigned, assignedBody) = await _money.SendAsync(HttpMethod.Post, "/api/pty/v1/party-roles/assign", new { partyId = id, roleType = "VENDOR" }, "Staff.Billing");
            assigned.StatusCode.ShouldBe(HttpStatusCode.OK, assignedBody?.ToJsonString());
        }

        return (id, name);
    }

    private async Task<MoneyClaim> ClaimAsync() => await _money.OpenClaimAsync(ClaimsSlice.Fnol(_slice.Policy(), ClaimsSlice.DaysAgo(5)));

    private Task<(HttpResponseMessage Response, JsonNode? Body)> RequestAsync(MoneyClaim claim, string vendor, string type = "REPAIRER", decimal? estimate = null, string roles = Handler) =>
        _money.SendAsync(
            HttpMethod.Post, "/api/clm/v1/services/request",
            new
            {
                claimId = claim.ClaimId, serviceType = type, vendorPartyId = vendor,
                estimate = estimate is null ? null : (object)new { amount = estimate.Value.ToString("F2", CultureInfo.InvariantCulture), currency = "EUR" },
            },
            roles);

    private Task<(HttpResponseMessage Response, JsonNode? Body)> UpdateAsync(string id, object body) =>
        _money.SendAsync(HttpMethod.Patch, $"/api/clm/v1/services/{id}", body);

    [Fact]
    public async Task A_vendor_must_be_an_organisation_with_the_vendor_role()
    {
        var claim = await ClaimAsync();
        var noRole = await VendorAsync(role: false);
        var person = await VendorAsync(role: true, organisation: false);

        foreach (var vendor in new[] { noRole.Id, person.Id, Guid.NewGuid().ToString() })
        {
            var (response, body) = await RequestAsync(claim, vendor);
            response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body?.ToJsonString());
            body.Text("code").ShouldBe("CLM-ERR-SERVICE-VENDOR");
        }

        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.service_request WHERE claim_id = '{claim.ClaimId}'")).ShouldBe(0);
        (await RequestAsync(claim, noRole.Id, roles: "Staff.Nobody")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_service_goes_through_its_states_and_cancel_after_completion_is_refused()
    {
        var claim = await ClaimAsync();
        var vendor = await VendorAsync();

        var (response, body) = await RequestAsync(claim, vendor.Id, "TOW", 250m);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var service = body!["service"]!;
        service.Text("status").ShouldBe("REQUESTED");
        service.Text("vendorName").ShouldBe(vendor.Name);
        service.Text("serviceType").ShouldBe("TOW");
        var id = service.Text("serviceId");
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM plt.outbox_message WHERE aggregate_id = '{claim.ClaimId}' AND event_type = 'ServiceRequested'")).ShouldBe(1);

        // Completing a request that was never accepted is refused.
        var (early, earlyBody) = await UpdateAsync(id, new { expectedRecordVersion = 1, status = "COMPLETED" });
        early.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, earlyBody?.ToJsonString());
        earlyBody.Text("code").ShouldBe("CLM-ERR-SERVICE-STATE");

        var (accepted, acceptedBody) = await UpdateAsync(id, new { expectedRecordVersion = 1, status = "ACCEPTED", scheduledFor = "2026-12-10" });
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, acceptedBody?.ToJsonString());
        acceptedBody.Text("service.status").ShouldBe("ACCEPTED");
        acceptedBody.Text("service.recordVersion").ShouldBe("2");

        // A stale version is refused.
        (await UpdateAsync(id, new { expectedRecordVersion = 1, status = "COMPLETED" })).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var (completed, completedBody) = await UpdateAsync(id, new { expectedRecordVersion = 2, status = "COMPLETED" });
        completed.StatusCode.ShouldBe(HttpStatusCode.OK, completedBody?.ToJsonString());
        completedBody.Text("service.status").ShouldBe("COMPLETED");

        var (cancel, cancelBody) = await _money.SendAsync(HttpMethod.Post, "/api/clm/v1/services/cancel", new { serviceId = id, reasonCode = "CUSTOMER_CHANGED_MIND", expectedRecordVersion = 3 });
        cancel.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, cancelBody?.ToJsonString());
        cancelBody.Text("code").ShouldBe("CLM-ERR-SERVICE-STATE");
        (await UpdateAsync(id, new { expectedRecordVersion = 3, scheduledFor = "2026-12-11" })).Body.Text("code").ShouldBe("CLM-ERR-SERVICE-STATE");
    }

    [Fact]
    public async Task A_requested_service_can_be_cancelled_and_the_estimate_is_checked_against_authority()
    {
        var claim = await ClaimAsync();
        var vendor = await VendorAsync();

        // 10 000.01 is above the handler's illustrative limit; a manager may.
        var (refused, refusedBody) = await RequestAsync(claim, vendor.Id, "REPAIRER", 10_000.01m);
        refused.StatusCode.ShouldNotBe(HttpStatusCode.OK, refusedBody?.ToJsonString());
        refusedBody.Text("code").ShouldBe("CLM-ERR-AUTHORITY");
        (await RequestAsync(claim, vendor.Id, "REPAIRER", -5m)).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var (ok, okBody) = await RequestAsync(claim, vendor.Id, "REPAIRER", 10_000.01m, Manager);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, okBody?.ToJsonString());
        var id = okBody.Text("service.serviceId");

        var (cancelled, cancelledBody) = await _money.SendAsync(HttpMethod.Post, "/api/clm/v1/services/cancel", new { serviceId = id, reasonCode = "NO_LONGER_NEEDED", expectedRecordVersion = 1 });
        cancelled.StatusCode.ShouldBe(HttpStatusCode.OK, cancelledBody?.ToJsonString());
        cancelledBody.Text("service.status").ShouldBe("CANCELLED");
        cancelledBody.Text("service.cancelReason").ShouldBe("NO_LONGER_NEEDED");

        // Cancelling again returns the same record; an unknown id is not found.
        (await _money.SendAsync(HttpMethod.Post, "/api/clm/v1/services/cancel", new { serviceId = id, reasonCode = "NO_LONGER_NEEDED", expectedRecordVersion = 2 })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _money.SendAsync(HttpMethod.Post, "/api/clm/v1/services/cancel", new { serviceId = Guid.NewGuid(), reasonCode = "X", expectedRecordVersion = 1 })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_payee_account_shows_the_masked_iban_only_and_must_be_the_vendors_own()
    {
        var claim = await ClaimAsync();
        var vendor = await VendorAsync();
        var other = await VendorAsync();
        var iban = Bil.DisbursementSlice.NewIban();
        var otherIban = Bil.DisbursementSlice.NewIban();
        Guid account;
        Guid foreign;
        await using (var scope = Rating.RatingTestSupport.Scope(_slice.Factory.Services, "Staff.ClaimsHandler"))
        {
            var payees = scope.ServiceProvider.GetRequiredService<IBillingPayeeAccountService>();
            account = (await payees.CreateAsync(
                new PayeeAccountCreateRequest { PartyId = new PartyId(Guid.Parse(vendor.Id)), Purpose = PayeeAccountCreateRequest.PurposeValue.ClaimPayment, Iban = iban, HolderName = vendor.Name }, CommandOptions.New(), ClaimsSlice.Ct)).PayeeAccountId;
            foreign = (await payees.CreateAsync(
                new PayeeAccountCreateRequest { PartyId = new PartyId(Guid.Parse(other.Id)), Purpose = PayeeAccountCreateRequest.PurposeValue.ClaimPayment, Iban = otherIban, HolderName = other.Name }, CommandOptions.New(), ClaimsSlice.Ct)).PayeeAccountId;
        }

        var id = (await RequestAsync(claim, vendor.Id)).Body.Text("service.serviceId");
        var (wrong, wrongBody) = await UpdateAsync(id, new { expectedRecordVersion = 1, payeeAccountId = foreign });
        wrong.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, wrongBody?.ToJsonString());
        wrongBody.Text("code").ShouldBe("CLM-ERR-SERVICE-PAYEE");

        var (linked, linkedBody) = await UpdateAsync(id, new { expectedRecordVersion = 1, payeeAccountId = account });
        linked.StatusCode.ShouldBe(HttpStatusCode.OK, linkedBody?.ToJsonString());
        var text = linkedBody!.ToJsonString();
        linkedBody.Text("service.payeeAccountId").ShouldBe(account.ToString());
        linkedBody.Text("service.maskedIban").ShouldEndWith(iban[^4..]);
        text.ShouldNotContain(iban);

        // No clear IBAN anywhere in CLM's tables, audit or outbox.
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.service_request WHERE masked_iban = '{iban}' OR masked_iban ~ '^[A-Z]{{2}}[0-9]{{2}}[A-Z0-9]{{10,}}$'")).ShouldBe(0);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM plt.audit_event a WHERE a::text LIKE '%{iban}%'")).ShouldBe(0);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM plt.outbox_message WHERE payload::text LIKE '%{iban}%'")).ShouldBe(0);
    }

    [Fact]
    public async Task A_restricted_claim_hides_the_vendor_names()
    {
        var claim = await ClaimAsync();
        var vendor = await VendorAsync();
        (await RequestAsync(claim, vendor.Id)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (before, beforeBody) = await _money.SendAsync(HttpMethod.Get, $"/api/clm/v1/claims/{claim.ClaimId}/services");
        before.StatusCode.ShouldBe(HttpStatusCode.OK, beforeBody?.ToJsonString());
        beforeBody.Text("items.0.vendorName").ShouldBe(vendor.Name);

        await _money.ScalarAsync<long>(
            $"""
            INSERT INTO clm.dsar_restriction (restriction_id, subject_party_id, record_class, legal_basis, retention_end, reason, record_count, restricted_by, restricted_at)
            VALUES (gen_random_uuid(), '{claim.InsuredPartyId}', 'CLAIM_FILE', 'test', 'UNSET_F404', 'test', 1, 'test', now())
            """);
        var (after, afterBody) = await _money.SendAsync(HttpMethod.Get, $"/api/clm/v1/claims/{claim.ClaimId}/services");
        after.StatusCode.ShouldBe(HttpStatusCode.OK, afterBody?.ToJsonString());
        afterBody!["items"]!.AsArray().Count.ShouldBe(1);
        afterBody!["items"]![0]!["vendorName"].ShouldBeNull();
        afterBody.ToJsonString().ShouldNotContain(vendor.Name);

        (await _money.SendAsync(HttpMethod.Get, $"/api/clm/v1/claims/{Guid.NewGuid()}/services")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
