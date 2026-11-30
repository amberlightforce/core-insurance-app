#pragma warning disable CA1861 // Request bodies are built inline per test.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace CoreIns.IntegrationTests.Platform;

/// <summary>BO-PLT-03: authority check (allow, refer, deny), attach-decision, who-can-approve, runtime type registration and the policy probe, against the real Host.</summary>
public sealed class AuthorityApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Admin = "Platform.Admin";
    private const string Manager = "Staff.BillingManager,Platform.Admin";

    private ApiHostFactory _factory = null!;
    private HttpClient _client = null!;

    public ValueTask InitializeAsync()
    {
        _factory = new ApiHostFactory(database.AppConnectionString);
        _client = _factory.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private static string Name(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, string user, string roles, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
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

    /// <summary>Provisions the directory entry of an identity (first call) and gives it a role assignment; returns its user id.</summary>
    private async Task<string> UserWithRoleAsync(string oid, string role)
    {
        (await SendAsync(HttpMethod.Get, "/api/plt/v1/user-profile/get-preferences", oid, "Staff.Underwriter")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var userId = await ScalarAsync<Guid>($"SELECT user_id FROM plt.user_profile WHERE entra_oid = '{oid}'");
        var legalEntity = await ScalarAsync<string>($"SELECT legal_entity FROM plt.user_profile WHERE user_id = '{userId}'");
        await ScalarAsync<int>(
            "INSERT INTO plt.role_assignment (assignment_id, user_id, legal_entity, role, status, granted_by, granted_at) " +
            $"VALUES (gen_random_uuid(), '{userId}', '{legalEntity}', '{role}', 'Active', 'test', now()) RETURNING 1");
        return userId.ToString();
    }

    private static object Refund(string oid, string amount, string payeeChanged = "false") => new
    {
        actor = new { kind = "USER", id = oid },
        authorityType = "BIL.REFUND",
        dimensions = new Dictionary<string, object>
        {
            ["amount"] = new { amount, currency = "EUR" },
            ["payeeChanged"] = payeeChanged,
        },
    };

    [Fact]
    public async Task BO_PLT_03_check_gives_allow_refer_and_deny_from_the_seeded_grants()
    {
        var biller = Name("biller");
        await UserWithRoleAsync(biller, "Staff.Billing");
        var caller = Name("mgr");

        var (allowResponse, allow) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, Manager, Refund(biller, "100.00"));
        allowResponse.StatusCode.ShouldBe(HttpStatusCode.OK, allow?.ToJsonString());
        allow!["decision"]!.GetValue<string>().ShouldBe("ALLOW");
        allow["limit"]!["amount"]!.GetValue<string>().ShouldBe("500.00");

        var (_, refer) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, Manager, Refund(biller, "500.01"));
        refer!["decision"]!.GetValue<string>().ShouldBe("REFER");
        refer["reasonCode"]!.GetValue<string>().ShouldBe("AMOUNT_ABOVE_LIMIT");
        refer["referralTargets"]![0]!["roleCode"]!.GetValue<string>().ShouldBe("Staff.BillingManager");

        var (_, changedPayee) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, Manager, Refund(biller, "10.00", "true"));
        changedPayee!["decision"]!.GetValue<string>().ShouldBe("REFER");

        var stranger = Name("nobody");
        var (_, deny) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, Manager, Refund(stranger, "1.00"));
        deny!["decision"]!.GetValue<string>().ShouldBe("DENY");
        deny["reasonCode"]!.GetValue<string>().ShouldBe("NO_GRANT");

        // Above every limit nobody can approve: DENY.
        var (_, tooBig) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, Manager, Refund(biller, "9000.00"));
        tooBig!["decision"]!.GetValue<string>().ShouldBe("DENY");

        // The caller's own authority uses the roles of the token.
        var (_, own) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, Manager, Refund(caller, "4000.00"));
        own!["decision"]!.GetValue<string>().ShouldBe("ALLOW");

        var (unknown, unknownBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, Manager, new
        {
            actor = new { kind = "USER", id = caller },
            authorityType = "XXX.NOPE",
            dimensions = new Dictionary<string, object>(),
        });
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        unknownBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-UNKNOWN-TYPE");

        var (badDimension, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, Manager, new
        {
            actor = new { kind = "USER", id = caller },
            authorityType = "BIL.REFUND",
            dimensions = new Dictionary<string, object> { ["nope"] = "x" },
        });
        badDimension.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, "Staff.Billing", Refund(biller, "1.00"))).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BO_PLT_03_a_check_attaches_once_to_the_executed_decision_and_expires_after_an_hour()
    {
        var caller = Name("mgr");
        var (_, check) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, Manager, Refund(caller, "10.00"));
        var checkId = check!["checkId"]!.GetValue<string>();
        var decision = new { module = "BIL", type = "Refund", id = Name("refund") };

        var (attached, body) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/attach-decision", caller, Manager, new { checkId, decisionRef = decision });
        attached.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.authority_check WHERE check_id = '{checkId}' AND decision_id = '{decision.id}'")).ShouldBe(1);

        // The same decision again is the same answer; another decision is refused.
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/attach-decision", caller, Manager, new { checkId, decisionRef = decision })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (other, otherBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/attach-decision", caller, Manager, new { checkId, decisionRef = new { module = "BIL", type = "Refund", id = "other" } });
        other.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        otherBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-CHECK-ATTACHED");

        // Another caller, or an unknown id, finds nothing.
        var (stranger, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/attach-decision", Name("other"), Manager, new { checkId, decisionRef = decision });
        stranger.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/attach-decision", caller, Manager, new { checkId = Guid.NewGuid(), decisionRef = decision })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // A DENY check cannot be attached; an old check has expired.
        var (_, deny) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, Manager, Refund(Name("nobody"), "1.00"));
        var denied = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/attach-decision", caller, Manager, new { checkId = deny!["checkId"]!.GetValue<string>(), decisionRef = decision });
        denied.Response.StatusCode.ShouldBe((HttpStatusCode)422);
        denied.Body!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-CHECK-NOT-ALLOWED");

        var (_, old) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", caller, Manager, Refund(caller, "10.00"));
        var oldId = old!["checkId"]!.GetValue<string>();
        await ScalarAsync<int>($"UPDATE plt.authority_check SET checked_at = checked_at - interval '2 hours' WHERE check_id = '{oldId}' RETURNING 1");
        var expired = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/attach-decision", caller, Manager, new { checkId = oldId, decisionRef = decision });
        expired.Response.StatusCode.ShouldBe((HttpStatusCode)422);
        expired.Body!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-CHECK-EXPIRED");
    }

    [Fact]
    public async Task BO_PLT_03_who_can_approve_lists_the_holders_and_leaves_the_requester_out()
    {
        var maker = Name("admin-maker");
        var checker = Name("admin-checker");
        var target = Name("grantee");
        await UserWithRoleAsync(maker, Admin);
        await UserWithRoleAsync(checker, Admin);
        var targetId = await UserWithRoleAsync(target, "Staff.Underwriter");

        var (all, allBody) = await SendAsync(HttpMethod.Get, "/api/plt/v1/authorities/who-can-approve?authorityType=PLT.ROLE_GRANT", maker, Admin);
        all.StatusCode.ShouldBe(HttpStatusCode.OK, allBody?.ToJsonString());
        var everyone = allBody!["approvers"]!.AsArray().Select(a => a!["userId"]!.GetValue<string>()).ToList();
        everyone.ShouldContain(maker);
        everyone.ShouldContain(checker);
        allBody["referralRoles"]!.AsArray().Select(r => r!.GetValue<string>()).ShouldContain(Admin);

        var (requested, requestedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/role-assignments/grant", maker, Admin, new { userId = targetId, role = "Staff.Billing", scope = "BIL" });
        requested.StatusCode.ShouldBe(HttpStatusCode.OK, requestedBody?.ToJsonString());
        var approvalId = requestedBody!["approvalRequestId"]!.GetValue<string>();

        var (_, forRequest) = await SendAsync(HttpMethod.Get, $"/api/plt/v1/authorities/who-can-approve?authorityType=PLT.ROLE_GRANT&approvalRequestId={approvalId}", maker, Admin);
        var approvers = forRequest!["approvers"]!.AsArray().Select(a => a!["userId"]!.GetValue<string>()).ToList();
        approvers.ShouldContain(checker);
        approvers.ShouldNotContain(maker);

        (await SendAsync(HttpMethod.Get, "/api/plt/v1/authorities/who-can-approve?authorityType=XXX.NOPE", maker, Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Get, $"/api/plt/v1/authorities/who-can-approve?authorityType=PLT.ROLE_GRANT&approvalRequestId={Guid.NewGuid()}", maker, Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task BO_PLT_03_an_administrator_registers_an_authority_type_at_run_time()
    {
        var admin = Name("admin-reg");
        var code = "PLT.TEST_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var definition = new
        {
            code,
            owningModule = "PLT",
            nameEl = "Δοκιμή",
            nameEn = "Test",
            dimensions = new[] { new { name = "amount", kind = "MONEY" }, new { name = "channel", kind = "CODE" } },
        };

        var (first, firstBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authority-types/register", admin, Admin, definition);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, firstBody?.ToJsonString());
        firstBody!["alreadyRegistered"]!.GetValue<bool>().ShouldBeFalse();

        var (again, againBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authority-types/register", admin, Admin, definition);
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        againBody!["alreadyRegistered"]!.GetValue<bool>().ShouldBeTrue();

        var (changed, changedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authority-types/register", admin, Admin, new
        {
            code,
            owningModule = "PLT",
            nameEl = "Δοκιμή",
            nameEn = "Test",
            dimensions = new[] { new { name = "amount", kind = "NUMBER" } },
        });
        changed.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        changedBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-TYPE-EXISTS");

        // No grant exists for the new type: a check fails closed.
        var (_, check) = await SendAsync(HttpMethod.Post, "/api/plt/v1/authorities/check", admin, Admin, new
        {
            actor = new { kind = "USER", id = admin },
            authorityType = code,
            dimensions = new Dictionary<string, object> { ["channel"] = "WEB" },
        });
        check!["decision"]!.GetValue<string>().ShouldBe("DENY");

        (await SendAsync(HttpMethod.Post, "/api/plt/v1/authority-types/register", admin, "Staff.BillingManager", definition)).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/authority-types/register", admin, Admin, new { code = "bad code", owningModule = "PLT", nameEl = "x", nameEn = "x", dimensions = Array.Empty<object>() }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BO_PLT_03_policy_evaluate_permits_by_role_and_denies_unknown_actions_people_and_other_legal_entities()
    {
        var admin = Name("admin-pol");
        var biller = Name("biller-pol");
        await UserWithRoleAsync(biller, "Staff.Billing");
        var nobody = Name("nobody");

        async Task<JsonNode> Evaluate(string principal, string action, object? attributes = null)
        {
            var (response, body) = await SendAsync(HttpMethod.Post, "/api/plt/v1/policies/evaluate", admin, Admin, new
            {
                principal = new { kind = "USER", id = principal },
                action,
                resourceAttributes = attributes,
            });
            response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
            return body!;
        }

        var self = await Evaluate(admin, "plt.Approval.list");
        self["decision"]!.GetValue<string>().ShouldBe("PERMIT");
        self["policyVersion"]!.GetValue<string>().Length.ShouldBe(16);

        (await Evaluate(biller, "plt.Approval.list"))["reason"]!.GetValue<string>().ShouldBe("NO_PERMISSION");
        (await Evaluate(biller, "bil.PlanInstance.list"))["decision"]!.GetValue<string>().ShouldBe("PERMIT");
        (await Evaluate(admin, "no.Such.permission"))["reason"]!.GetValue<string>().ShouldBe("UNKNOWN_PERMISSION");
        (await Evaluate(nobody, "plt.Approval.list"))["reason"]!.GetValue<string>().ShouldBe("PRINCIPAL_UNKNOWN");
        (await Evaluate(admin, "plt.Approval.list", new { legalEntity = "SOME-OTHER-LE" }))["reason"]!.GetValue<string>().ShouldBe("LEGAL_ENTITY_MISMATCH");

        (await SendAsync(HttpMethod.Post, "/api/plt/v1/policies/evaluate", admin, "Staff.Billing", new { principal = new { kind = "USER", id = admin }, action = "x.Y.z" }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
