using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Platform.Identity;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CoreIns.IntegrationTests.Platform;

/// <summary>
/// BO-PLT-06: external users (invite, register, link, recover), time-boxed privileged access (request, approve by a second
/// person, expiry, revoke, every use audited) and agent tokens (scope grant, delegation, an agent never approves).
/// </summary>
public sealed class IdentityAccessTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Admin = "Platform.Admin";
    private const string Staff = "Staff.Underwriter";
    private const string AgentClient = "agent-app-test";
    private const string GrantableScope = "plt.Exchange.search";
    private const string ExchangeSearchPath = "/api/plt/v1/exchanges/search";

    private static readonly string[] CustomerRoles = ["Customer.Portal"];
    private static readonly string[] MixedRoles = ["Customer.Portal", "Platform.Admin"];
    private static readonly string[] AgencyRoles = ["Agency.Agent"];
    private static readonly string[] GrantedScopes = [GrantableScope];
    private static readonly string[] ForbiddenScopes = ["plt.PrivilegedAccess.approve", "plt.Approval.decide", "plt.RoleAssignment.grant", "plt.User.suspend", "plt.Token.exchange"];
    private static readonly string[] RefusedExchangeScopes = ["plt.User.search", "plt.PrivilegedAccess.approve"];

    private readonly State _state = new();
    private ApiHostFactory _root = null!;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    private sealed class State
    {
        public Instant Now { get; set; } = Instant.FromUtc(2026, 12, 3, 9, 0, 0);
    }

    private sealed class FakeClock(State state) : IClock
    {
        public Instant Now => state.Now;
    }

    public ValueTask InitializeAsync()
    {
        _root = new ApiHostFactory(database.AppConnectionString, settings: new Dictionary<string, string?> { ["Platform:IdentityAccess:AgentClients:0"] = AgentClient });
        _factory = _root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(_state);
            services.AddSingleton<IClock, FakeClock>();
        }));
        _client = _factory.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        await _root.DisposeAsync();
    }

    private static string[] ScopeList(string scope) => [scope];

    private static string Name(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(
        HttpMethod method, string path, string user, string roles, object? body = null, string? idType = null, string? delegation = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        if (idType is not null)
        {
            request.Headers.Add(TestAuthHandler.IdTypeHeader, idType);
        }

        if (delegation is not null)
        {
            request.Headers.Add("X-Delegation-Id", delegation);
        }

        request.Headers.AcceptLanguage.ParseAdd("en");
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = dataSource.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private async Task ProvisionAsync(string oid, string roles) =>
        (await SendAsync(HttpMethod.Get, "/api/plt/v1/user-profile/get-preferences", oid, roles)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

    private async Task<string> UserIdAsync(string oid)
    {
        await ProvisionAsync(oid, Staff);
        return (await ScalarAsync<Guid>($"SELECT user_id FROM plt.user_profile WHERE entra_oid = '{oid}'")).ToString("D");
    }

    // ---- external users ----------------------------------------------------------------------------------------

    private async Task<(string Code, JsonNode Invitation)> InviteAsync(string partyRef, string[]? roles = null, string? email = null)
    {
        var (response, body) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/invite", Name("admin"), Admin,
            new { partyRef, contactPoint = email ?? "jane.doe@example.org", roles = roles ?? ["Customer.Portal"] });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return (body!["redemptionCode"]!.GetValue<string>(), body["invitation"]!);
    }

    [Fact]
    public async Task BO_PLT_06_an_invitation_is_registered_once_by_the_signed_in_identity_and_links_the_party()
    {
        var party = Name("PTY");
        var (code, invitation) = await InviteAsync(party);
        invitation["contactPointMasked"]!.GetValue<string>().ShouldBe("j***@example.org");
        invitation["status"]!.GetValue<string>().ShouldBe("Pending");

        // The code is shown once: only its hash is stored, and neither it nor the address reaches the audit trail.
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.external_invitation WHERE code_hash = '{code}'")).ShouldBe(0);
        (await ScalarAsync<long>(
            "SELECT count(*) FROM plt.audit_event WHERE operation = 'plt.ExternalUser.invite' AND (changes::text LIKE '%example.org%' OR changes::text LIKE '%" + code + "%')")).ShouldBe(0);

        var oid = Name("ext");
        var (bad, badBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/register", oid, "Anonymous.Prospect", new { redemptionCode = "cx-" + new string('x', 40) });
        bad.StatusCode.ShouldBe((HttpStatusCode)422);
        badBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-VERIFICATION-FAILED");

        var (ok, okBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/register", oid, "Anonymous.Prospect", new { redemptionCode = code, displayName = "Jane" });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, okBody?.ToJsonString());
        okBody!["externalUser"]!["links"]!.AsArray().Count.ShouldBe(1);
        okBody["externalUser"]!["links"]![0]!["partyRef"]!.GetValue<string>().ShouldBe(party);
        okBody["externalUser"]!["links"]![0]!["roles"]![0]!.GetValue<string>().ShouldBe("Customer.Portal");

        // The code is single use, for any identity; the identity itself cannot register twice.
        var (again, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/register", Name("ext2"), "Anonymous.Prospect", new { redemptionCode = code });
        again.StatusCode.ShouldBe((HttpStatusCode)422);
        var (second, secondBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/register", oid, "Anonymous.Prospect", new { redemptionCode = code });
        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        secondBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-EXTERNAL-USER-EXISTS");
    }

    [Fact]
    public async Task BO_PLT_06_an_invitation_never_hands_out_staff_roles_and_only_an_administrator_invites()
    {
        var (staffRole, body) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/invite", Name("admin"), Admin,
            new { partyRef = Name("PTY"), contactPoint = "x@example.org", roles = MixedRoles });
        staffRole.StatusCode.ShouldBe((HttpStatusCode)422);
        body!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-EXTERNAL-ROLE-NOT-ALLOWED");

        var (both, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/invite", Name("admin"), Admin,
            new { partyRef = "a", intermediaryRef = "b", contactPoint = "x@example.org", roles = CustomerRoles });
        both.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var (forbidden, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/invite", Name("cust"), "Customer.Portal",
            new { partyRef = Name("PTY"), contactPoint = "x@example.org", roles = CustomerRoles });
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BO_PLT_06_link_adds_a_party_to_a_registered_identity_only_and_an_expired_invitation_fails()
    {
        var oid = Name("ext");
        var (first, _) = await InviteAsync(Name("PTY"));
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/register", oid, "Anonymous.Prospect", new { redemptionCode = first })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (agencyResponse, agency) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/invite", Name("admin"), Admin,
            new { intermediaryRef = Name("INT"), contactPoint = "a@example.org", roles = AgencyRoles, scope = "agency-1" });
        agencyResponse.StatusCode.ShouldBe(HttpStatusCode.OK, agency?.ToJsonString());
        var agencyCode = agency!["redemptionCode"]!.GetValue<string>();

        var (stranger, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/link", Name("ext-unknown"), "Customer.Portal", new { redemptionCode = agencyCode });
        stranger.StatusCode.ShouldBe((HttpStatusCode)422);

        var (linked, linkedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/link", oid, "Customer.Portal", new { redemptionCode = agencyCode });
        linked.StatusCode.ShouldBe(HttpStatusCode.OK, linkedBody?.ToJsonString());
        linkedBody!["externalUser"]!["links"]!.AsArray().Count.ShouldBe(2);

        var (late, _) = await InviteAsync(Name("PTY"));
        _state.Now = _state.Now.Plus(TimeSpan.FromDays(15));
        var (expired, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/register", Name("ext-late"), "Anonymous.Prospect", new { redemptionCode = late });
        expired.StatusCode.ShouldBe((HttpStatusCode)422);
    }

    [Fact]
    public async Task BO_PLT_06_recovery_is_issued_by_an_administrator_and_rebinds_the_user_to_the_new_identity()
    {
        var oldOid = Name("ext-old");
        var (code, _) = await InviteAsync(Name("PTY"));
        var (_, registered) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/register", oldOid, "Anonymous.Prospect", new { redemptionCode = code });
        var externalUserId = registered!["externalUser"]!["externalUserId"]!.GetValue<string>();

        // Whoever knows the address cannot start recovery: only an administrator issues the code.
        var (denied, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/recover", Name("ext-x"), "Customer.Portal", new { externalUserId, reason = "lost phone" });
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (issued, issuedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/recover", Name("admin"), Admin, new { externalUserId, reason = "lost phone" });
        issued.StatusCode.ShouldBe(HttpStatusCode.OK, issuedBody?.ToJsonString());
        issuedBody!["status"]!.GetValue<string>().ShouldBe("Issued");
        var recoveryCode = issuedBody["recoveryCode"]!.GetValue<string>();

        // An invitation code is not a recovery code and the other way round.
        var (wrongKind, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/recover", Name("ext-new"), "Anonymous.Prospect", new { redemptionCode = code });
        wrongKind.StatusCode.ShouldBe((HttpStatusCode)422);

        var newOid = Name("ext-new");
        var (recovered, recoveredBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/recover", newOid, "Anonymous.Prospect", new { redemptionCode = recoveryCode });
        recovered.StatusCode.ShouldBe(HttpStatusCode.OK, recoveredBody?.ToJsonString());
        recoveredBody!["status"]!.GetValue<string>().ShouldBe("Recovered");
        (await ScalarAsync<string>($"SELECT external_oid FROM plt.external_user WHERE external_user_id = '{externalUserId}'")).ShouldBe(newOid);

        // The old identity is cut off, and the code works once.
        var (oldLink, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/link", oldOid, "Customer.Portal", new { redemptionCode = recoveryCode });
        oldLink.StatusCode.ShouldBe((HttpStatusCode)422);
        var (replay, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/external-users/recover", Name("ext-new2"), "Anonymous.Prospect", new { redemptionCode = recoveryCode });
        replay.StatusCode.ShouldBe((HttpStatusCode)422);
    }

    // ---- privileged access -------------------------------------------------------------------------------------

    private async Task<string> RequestAsync(string requester, string role = "Staff.ComplianceOfficer", int minutes = 60, string requesterRoles = Staff)
    {
        var (response, body) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/request", requester, requesterRoles, new { role, reason = "quarterly review", durationMinutes = minutes });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["privilegedAccess"]!["status"]!.GetValue<string>().ShouldBe("Requested");
        return body["privilegedAccess"]!["accessId"]!.GetValue<string>();
    }

    private async Task<HttpStatusCode> ExchangeSearchAsync(string user, string roles, string? delegation = null, string? idType = null) =>
        (await SendAsync(HttpMethod.Get, ExchangeSearchPath, user, roles, idType: idType, delegation: delegation)).Response.StatusCode;

    [Fact]
    public async Task BO_PLT_06_an_elevation_needs_a_second_person_works_inside_its_window_and_every_use_is_audited()
    {
        var requester = Name("req");
        var admin = Name("admin");
        var accessId = await RequestAsync(requester);

        // Nothing is granted before the approval.
        (await ExchangeSearchAsync(requester, Staff)).ShouldBe(HttpStatusCode.Forbidden);

        var (self, selfBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/approve", requester, Admin, new { accessId });
        self.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        selfBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-REVIEWER-CONFLICT");
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/approve", Name("other"), Staff, new { accessId })).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (approved, approvedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/approve", admin, Admin, new { accessId });
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, approvedBody?.ToJsonString());
        approvedBody!["privilegedAccess"]!["status"]!.GetValue<string>().ShouldBe("Approved");
        approvedBody["privilegedAccess"]!["approvedBy"]!.GetValue<string>().ShouldBe(admin);
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/approve", Name("admin2"), Admin, new { accessId })).Response.StatusCode.ShouldBe((HttpStatusCode)422);

        // Inside the window the requester holds the role on every request, and each request is audited.
        (await ExchangeSearchAsync(requester, Staff)).ShouldBe(HttpStatusCode.OK);
        (await ExchangeSearchAsync(requester, Staff)).ShouldBe(HttpStatusCode.OK);
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.audit_event WHERE operation = 'plt.PrivilegedAccess.use' AND object_id = '{accessId}' AND actor_id = '{requester}'")).ShouldBeGreaterThanOrEqualTo(2);
        (await ScalarAsync<int>($"SELECT use_count FROM plt.privileged_access WHERE access_id = '{accessId}'")).ShouldBeGreaterThanOrEqualTo(2);
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.audit_event WHERE object_id = '{accessId}' AND operation IN ('plt.PrivilegedAccess.request', 'plt.PrivilegedAccess.approve') AND outcome = 'Succeeded'")).ShouldBe(2);

        // Someone else with the same role does not get it, and a request of the same person for another identity is not elevated.
        (await ExchangeSearchAsync(Name("someone"), Staff)).ShouldBe(HttpStatusCode.Forbidden);

        // The window elapses: the very next request has no elevated role, before any sweeper ran.
        _state.Now = _state.Now.Plus(TimeSpan.FromMinutes(61));
        (await ExchangeSearchAsync(requester, Staff)).ShouldBe(HttpStatusCode.Forbidden);
        (await ScalarAsync<string>($"SELECT status FROM plt.privileged_access WHERE access_id = '{accessId}'")).ShouldBe("Approved");

        // The sweeper then marks it expired and audits it.
        var runner = _factory.Services.GetRequiredService<PrivilegedAccessSweepRunner>();
        (await runner.RunAsync(TestContext.Current.CancellationToken)).ShouldBeGreaterThanOrEqualTo(1);
        (await ScalarAsync<string>($"SELECT status FROM plt.privileged_access WHERE access_id = '{accessId}'")).ShouldBe("Expired");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.audit_event WHERE object_id = '{accessId}' AND operation = 'plt.PrivilegedAccess.expire'")).ShouldBe(1);
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/revoke", requester, Staff, new { accessId, reason = "late" })).Response.StatusCode.ShouldBe((HttpStatusCode)422);
    }

    [Fact]
    public async Task BO_PLT_06_revoke_ends_the_elevation_at_once_and_only_the_requester_or_an_administrator_may()
    {
        var requester = Name("req");
        var accessId = await RequestAsync(requester);
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/approve", Name("admin"), Admin, new { accessId })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ExchangeSearchAsync(requester, Staff)).ShouldBe(HttpStatusCode.OK);

        (await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/revoke", Name("bystander"), Staff, new { accessId, reason = "no" })).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var (revoked, revokedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/revoke", Name("admin"), Admin, new { accessId, reason = "incident closed" });
        revoked.StatusCode.ShouldBe(HttpStatusCode.OK, revokedBody?.ToJsonString());
        revokedBody!["privilegedAccess"]!["status"]!.GetValue<string>().ShouldBe("Revoked");
        (await ExchangeSearchAsync(requester, Staff)).ShouldBe(HttpStatusCode.Forbidden);

        // A pending request is rejected by revoking it; the requester may withdraw their own.
        var pending = await RequestAsync(requester);
        var (rejected, rejectedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/revoke", requester, Staff, new { accessId = pending, reason = "not needed" });
        rejected.StatusCode.ShouldBe(HttpStatusCode.OK, rejectedBody?.ToJsonString());
        rejectedBody!["privilegedAccess"]!["status"]!.GetValue<string>().ShouldBe("Rejected");
    }

    [Fact]
    public async Task BO_PLT_06_a_request_is_refused_for_a_role_off_the_list_a_held_role_a_duplicate_or_an_agent()
    {
        var requester = Name("req");
        var (offList, offBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/request", requester, Staff, new { role = "Staff.Finance", reason = "x", durationMinutes = 30 });
        offList.StatusCode.ShouldBe((HttpStatusCode)422);
        offBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-PRIVILEGED-ROLE-NOT-ELEVATABLE");

        var (held, heldBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/request", requester, "Staff.ComplianceOfficer", new { role = "Staff.ComplianceOfficer", reason = "x", durationMinutes = 30 });
        held.StatusCode.ShouldBe((HttpStatusCode)422);
        heldBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-PRIVILEGED-ROLE-ALREADY-HELD");

        var (tooLong, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/request", requester, Staff, new { role = "Staff.ComplianceOfficer", reason = "x", durationMinutes = 1000 });
        tooLong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        await RequestAsync(requester);
        var (duplicate, duplicateBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/request", requester, Staff, new { role = "Staff.ComplianceOfficer", reason = "again", durationMinutes = 30 });
        duplicate.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        duplicateBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-PRIVILEGED-ACCESS-OPEN");

        var (agent, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/request", AgentClient, Staff, new { role = "Staff.ComplianceOfficer", reason = "x", durationMinutes = 30 }, idType: "app");
        agent.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BO_PLT_06_a_service_or_an_elevated_person_never_approves_and_an_approved_window_cannot_be_moved()
    {
        var requester = Name("req");
        var accessId = await RequestAsync(requester);

        // A service identity with the administrator role is refused (only a person decides).
        var (service, serviceBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/approve", Name("svc"), Admin, new { accessId }, idType: "app");
        service.StatusCode.ShouldBe((HttpStatusCode)422);
        serviceBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-CHECKER-MUST-BE-HUMAN");

        // A person whose administrator role is only an elevation cannot approve either.
        var elevated = Name("elevated");
        var elevationId = await RequestAsync(elevated, role: Admin);
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/approve", Name("admin"), Admin, new { accessId = elevationId })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (chain, chainBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/approve", elevated, Staff, new { accessId });
        chain.StatusCode.ShouldBe(HttpStatusCode.Forbidden, chainBody?.ToJsonString());
        chainBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-APPROVER-NOT-BASE-ROLE");

        // The database refuses a second-person bypass and a moved window, even as the application role.
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/approve", Name("admin"), Admin, new { accessId })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var dataSource = NpgsqlDataSource.Create(database.AppConnectionString);
        await Should.ThrowAsync<PostgresException>(async () =>
        {
            await using var extend = dataSource.CreateCommand($"UPDATE plt.privileged_access SET expires_at = expires_at + interval '1 day' WHERE access_id = '{accessId}'");
            await extend.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        });
        await Should.ThrowAsync<PostgresException>(async () =>
        {
            await using var revive = dataSource.CreateCommand($"UPDATE plt.privileged_access SET status = 'Requested' WHERE access_id = '{accessId}'");
            await revive.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        });
        var other = await RequestAsync(Name("req2"), role: "Staff.DataSteward");
        await Should.ThrowAsync<PostgresException>(async () =>
        {
            await using var self = dataSource.CreateCommand(
                $"UPDATE plt.privileged_access SET status = 'Approved', approved_by = requested_by, approved_at = requested_at, starts_at = requested_at, expires_at = requested_at + interval '1 hour' WHERE access_id = '{other}'");
            await self.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        });
    }

    // ---- agent tokens ------------------------------------------------------------------------------------------

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> GrantAsync(string client, string scope) =>
        await SendAsync(HttpMethod.Post, "/api/plt/v1/tokens/grant-agent-scope", Name("admin"), Admin, new { client, scope });

    [Fact]
    public async Task BO_PLT_06_agent_scopes_are_granted_only_to_registered_clients_and_never_for_approving_or_administering()
    {
        var (unregistered, unregisteredBody) = await GrantAsync("some-other-app", GrantableScope);
        unregistered.StatusCode.ShouldBe((HttpStatusCode)422);
        unregisteredBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-AGENT-CLIENT-NOT-REGISTERED");

        foreach (var forbidden in ForbiddenScopes)
        {
            var (response, body) = await GrantAsync(AgentClient, forbidden);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
            body!["outcome"]!.GetValue<string>().ShouldBe("Refused");
            body["reason"]!.GetValue<string>().ShouldBe("SCOPE_FORBIDDEN_FOR_AGENTS");
        }

        var (unknown, unknownBody) = await GrantAsync(AgentClient, "plt.Nothing.here");
        unknownBody!["reason"]!.GetValue<string>().ShouldBe("UNKNOWN_SCOPE");
        unknown.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (granted, grantedBody) = await GrantAsync(AgentClient, GrantableScope);
        granted.StatusCode.ShouldBe(HttpStatusCode.OK, grantedBody?.ToJsonString());
        grantedBody!["outcome"]!.GetValue<string>().ShouldBe("Granted");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.agent_scope_grant WHERE client_id = '{AgentClient}' AND scope = 'plt.PrivilegedAccess.approve'")).ShouldBe(0);
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/tokens/grant-agent-scope", Name("staff"), Staff, new { client = AgentClient, scope = GrantableScope })).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BO_PLT_06_a_delegation_limits_the_agent_to_its_scopes_for_one_subject_and_an_agent_scope_token_cannot_approve()
    {
        (await GrantAsync(AgentClient, GrantableScope)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var subject = Name("subject");
        var subjectId = await UserIdAsync(subject);
        const string AgentRoles = "Service.Agent,Staff.ComplianceOfficer,Platform.Admin";

        // Exchange: a person is refused, an unregistered service is refused, ungranted and forbidden scopes are refused.
        var (person, personBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/tokens/exchange", Name("p"), "Service.Agent", new { subjectUserId = subjectId, scopes = GrantedScopes });
        person.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        personBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-AGENT-ACTOR-REQUIRED");
        var (stranger, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/tokens/exchange", "unregistered-app", "Service.Agent", new { subjectUserId = subjectId, scopes = GrantedScopes }, idType: "app");
        stranger.StatusCode.ShouldBe((HttpStatusCode)422);
        foreach (var scope in RefusedExchangeScopes)
        {
            var (refused, refusedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/tokens/exchange", AgentClient, "Service.Agent", new { subjectUserId = subjectId, scopes = ScopeList(scope) }, idType: "app");
            refused.StatusCode.ShouldBe((HttpStatusCode)422);
            refusedBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-AGENT-INVALID-SCOPE");
        }

        var (ok, okBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/tokens/exchange", AgentClient, "Service.Agent", new { subjectUserId = subjectId, scopes = GrantedScopes, lifetimeSeconds = 120 }, idType: "app");
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, okBody?.ToJsonString());
        var delegation = okBody!["delegation"]!["delegationId"]!.GetValue<string>();

        // With the delegation the agent may do exactly the delegated operation, and nothing else.
        (await ExchangeSearchAsync(AgentClient, AgentRoles, delegation, "app")).ShouldBe(HttpStatusCode.OK);
        var (outside, outsideBody) = await SendAsync(HttpMethod.Get, "/api/plt/v1/users/search", AgentClient, AgentRoles, idType: "app", delegation: delegation);
        outside.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        outsideBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-DELEGATION-INVALID");

        // An agent-scope token cannot approve: not through the delegation, and not even as a service with the administrator role.
        var accessId = await RequestAsync(Name("req"));
        var (viaDelegation, viaBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/approve", AgentClient, AgentRoles, new { accessId }, idType: "app", delegation: delegation);
        viaDelegation.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        viaBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-DELEGATION-INVALID");
        var (direct, directBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/privileged-accesses/approve", AgentClient, AgentRoles, new { accessId }, idType: "app");
        direct.StatusCode.ShouldBe((HttpStatusCode)422);
        directBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-CHECKER-MUST-BE-HUMAN");
        (await ScalarAsync<string>($"SELECT status FROM plt.privileged_access WHERE access_id = '{accessId}'")).ShouldBe("Requested");

        // The delegation belongs to its client, to a person it cannot be used by, and it expires.
        (await ExchangeSearchAsync("other-app", AgentRoles, delegation, "app")).ShouldBe(HttpStatusCode.Forbidden);
        (await ExchangeSearchAsync(Name("person"), AgentRoles, delegation)).ShouldBe(HttpStatusCode.Forbidden);
        (await ExchangeSearchAsync(AgentClient, AgentRoles, Guid.NewGuid().ToString(), "app")).ShouldBe(HttpStatusCode.Forbidden);
        _state.Now = _state.Now.Plus(TimeSpan.FromSeconds(121));
        (await ExchangeSearchAsync(AgentClient, AgentRoles, delegation, "app")).ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BO_PLT_06_a_suspended_subject_cannot_be_acted_for()
    {
        (await GrantAsync(AgentClient, GrantableScope)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var subject = Name("subject");
        var subjectId = await UserIdAsync(subject);
        var (ok, okBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/tokens/exchange", AgentClient, "Service.Agent", new { subjectUserId = subjectId, scopes = GrantedScopes }, idType: "app");
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, okBody?.ToJsonString());
        var delegation = okBody!["delegation"]!["delegationId"]!.GetValue<string>();
        (await ExchangeSearchAsync(AgentClient, "Service.Agent,Staff.ComplianceOfficer", delegation, "app")).ShouldBe(HttpStatusCode.OK);

        (await SendAsync(HttpMethod.Post, "/api/plt/v1/users/suspend", Name("admin"), Admin, new { userId = subjectId, reason = "investigation" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ExchangeSearchAsync(AgentClient, "Service.Agent,Staff.ComplianceOfficer", delegation, "app")).ShouldBe(HttpStatusCode.Forbidden);
        var (again, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/tokens/exchange", AgentClient, "Service.Agent", new { subjectUserId = subjectId, scopes = GrantedScopes }, idType: "app");
        again.StatusCode.ShouldBe((HttpStatusCode)422);
    }
}
