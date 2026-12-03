using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace CoreIns.IntegrationTests.Platform;

/// <summary>BO-PLT-11: migration imports of users, role assignments, authority grants and identity invitations.</summary>
public sealed class MigrationImportTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Admin = "Platform.Admin";
    private const string Migration = "Staff.MigrationManager";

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

    private async Task<string> ProvisionAsync(string oid)
    {
        (await SendAsync(HttpMethod.Get, "/api/plt/v1/user-profile/get-preferences", oid, Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await ScalarAsync<string>($"SELECT user_id::text FROM plt.user_profile WHERE entra_oid = '{oid}'");
    }

    private async Task<JsonNode> ImportAsync(string route, string actor, object body, string roles = Migration, bool dryRun = false)
    {
        var (response, json) = await SendAsync(HttpMethod.Post, $"/api/plt/v1/import/{route}{(dryRun ? "?dryRun=true" : string.Empty)}", actor, roles, body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, json?.ToJsonString());
        return json!;
    }

    private static JsonNode Outcome(JsonNode response, string key) =>
        response["perRecordOutcomes"]!.AsArray().Single(o => o!["legacyKey"]!.GetValue<string>() == key)!;

    [Fact]
    public async Task BO_PLT_11_users_dry_run_writes_nothing_and_a_reimport_creates_no_duplicates()
    {
        var batch = Guid.NewGuid();
        var key = Name("U");
        var body = new { batchId = batch, records = new object[] { new { legacyKey = key, displayName = "Legacy User", email = "legacy@example.test", language = "en" } } };
        var actor = Name("migrator");

        var dry = await ImportAsync("users", actor, body, dryRun: true);
        Outcome(dry, key)["outcome"]!.GetValue<string>().ShouldBe("Loaded");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.migration_xref WHERE legacy_key = '{key}'")).ShouldBe(0);

        var live = await ImportAsync("users", actor, body);
        Outcome(live, key)["outcome"]!.GetValue<string>().ShouldBe("Loaded");
        live["legacyXrefEntries"]!.AsArray().Count.ShouldBe(1);
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.user_profile u JOIN plt.migration_xref x ON x.core_id = u.user_id WHERE x.legacy_key = '{key}' AND u.status = 'Invited'")).ShouldBe(1);

        var again = await ImportAsync("users", actor, new { batchId = Guid.NewGuid(), records = body.records });
        Outcome(again, key)["outcome"]!.GetValue<string>().ShouldBe("Skipped-duplicate");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.user_profile u JOIN plt.migration_xref x ON x.core_id = u.user_id WHERE x.legacy_key = '{key}'")).ShouldBe(1);

        // Every import is audited with origin MIGRATION.
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.audit_event WHERE operation = 'plt.Import.users' AND origin = 'MIGRATION' AND business_keys->>'batchId' = '{batch}'")).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task BO_PLT_11_a_user_record_with_a_credential_is_rejected_and_other_roles_cannot_import()
    {
        var key = Name("U-pw");
        var good = Name("U-ok");
        var response = await ImportAsync("users", Name("migrator"), new
        {
            batchId = Guid.NewGuid(),
            records = new object[] { new { legacyKey = key, displayName = "Has Password", passwordHash = "x" }, new { legacyKey = good, displayName = "Fine" } },
        });
        var rejected = Outcome(response, key);
        rejected["outcome"]!.GetValue<string>().ShouldBe("Rejected");
        rejected["errorCode"]!.GetValue<string>().ShouldBe("PLT-ERR-IMPORT-CREDENTIAL");
        Outcome(response, good)["outcome"]!.GetValue<string>().ShouldBe("Loaded");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.migration_xref WHERE legacy_key = '{key}'")).ShouldBe(0);

        var (denied, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/import/users", Name("clerk"), "Staff.Underwriter", new { batchId = Guid.NewGuid(), records = new object[] { new { legacyKey = Name("x"), displayName = "x" } } });
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BO_PLT_11_an_imported_user_becomes_active_at_first_sign_in()
    {
        var oid = Name("pre-linked");
        var key = Name("U-link");
        await ImportAsync("users", Name("migrator"), new { batchId = Guid.NewGuid(), records = new object[] { new { legacyKey = key, displayName = "Pre Linked", entraOid = oid } } });
        (await ScalarAsync<string>($"SELECT status FROM plt.user_profile WHERE entra_oid = '{oid}'")).ShouldBe("Invited");

        (await SendAsync(HttpMethod.Get, "/api/plt/v1/user-profile/get-preferences", oid, "Staff.Underwriter")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ScalarAsync<string>($"SELECT status FROM plt.user_profile WHERE entra_oid = '{oid}'")).ShouldBe("Active");
    }

    [Fact]
    public async Task BO_PLT_11_role_assignments_validate_like_live_wait_for_a_second_approver_and_import_once()
    {
        var maker = Name("migrator-r");
        var checker = Name("checker-r");
        var userKey = Name("U-r");
        await ImportAsync("users", maker, new { batchId = Guid.NewGuid(), records = new object[] { new { legacyKey = userKey, displayName = "Role Target" } } }, Admin);

        var bad = Name("R-bad");
        var key = Name("R-ok");
        var batch = Guid.NewGuid();
        var records = new object[]
        {
            new { legacyKey = bad, userLegacyKey = userKey, role = "No.Such.Role" },
            new { legacyKey = key, userLegacyKey = userKey, role = "Staff.Billing", scope = "ALL" },
        };
        var first = await ImportAsync("role-assignments", maker, new { batchId = batch, records }, Admin);
        Outcome(first, bad)["outcome"]!.GetValue<string>().ShouldBe("Rejected");
        Outcome(first, bad)["errorCode"]!.GetValue<string>().ShouldBe("PLT-ERR-UNKNOWN-ROLE");
        var pending = Outcome(first, key);
        pending["outcome"]!.GetValue<string>().ShouldBe("PendingApproval");
        var approvalId = pending["approvalRequestId"]!.GetValue<string>();
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.role_assignment a JOIN plt.migration_xref x ON x.core_id = a.assignment_id WHERE x.legacy_key = '{key}'")).ShouldBe(0);

        // Still waiting: re-submitting changes nothing.
        Outcome(await ImportAsync("role-assignments", maker, new { batchId = batch, records }, Admin), key)["outcome"]!.GetValue<string>().ShouldBe("PendingApproval");

        var (_, approval) = await SendAsync(HttpMethod.Get, $"/api/plt/v1/approval/{approvalId}", checker, Admin);
        var hash = approval!["request"]!["payloadHash"]!.GetValue<string>();
        var (decided, decidedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/approval/decide", checker, Admin, new { requestId = approvalId, decision = "Approve", payloadHash = hash });
        decided.StatusCode.ShouldBe(HttpStatusCode.OK, decidedBody?.ToJsonString());

        var done = await ImportAsync("role-assignments", maker, new { batchId = batch, records }, Admin);
        Outcome(done, key)["outcome"]!.GetValue<string>().ShouldBe("Loaded");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.role_assignment a JOIN plt.migration_xref x ON x.core_id = a.assignment_id WHERE x.legacy_key = '{key}' AND a.status = 'Active' AND a.approved_by = '{checker}'")).ShouldBe(1);

        Outcome(await ImportAsync("role-assignments", maker, new { batchId = batch, records }, Admin), key)["outcome"]!.GetValue<string>().ShouldBe("Skipped-duplicate");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.role_assignment a JOIN plt.migration_xref x ON x.core_id = a.assignment_id WHERE x.legacy_key = '{key}'")).ShouldBe(1);
    }

    [Fact]
    public async Task BO_PLT_11_authority_grants_are_checked_against_the_owner_and_activate_only_with_the_approved_content()
    {
        var maker = Name("migrator-g");
        var checker = Name("checker-g");
        var ownerOid = Name("owner-g");
        var ownerId = await ProvisionAsync(ownerOid);
        var weakOwnerId = await ProvisionAsync(Name("weak-owner"));
        // The owner holds Platform.Admin in the directory, so the configured PLT.ROLE_GRANT authority applies to them.
        await using (var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString))
        {
            await using var insert = dataSource.CreateCommand(
                $"INSERT INTO plt.role_assignment (assignment_id, user_id, legal_entity, role, status, granted_by, granted_at) SELECT gen_random_uuid(), user_id, legal_entity, 'Platform.Admin', 'Active', 'test', now() FROM plt.user_profile WHERE user_id = '{ownerId}'");
            await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var batch = Guid.NewGuid();
        var ok = Name("G-ok");
        var unknown = Name("G-type");
        var records = new object[]
        {
            new { legacyKey = ok, authorityType = "PLT.ROLE_GRANT", role = "Staff.Billing" },
            new { legacyKey = unknown, authorityType = "NOPE.TYPE", role = "Staff.Billing" },
        };

        // A weak owner (no authority of the type) cannot be the source of a grant.
        var weak = await ImportAsync("authority-grants", maker, new { batchId = Guid.NewGuid(), businessOwnerUserId = weakOwnerId, records = new object[] { new { legacyKey = Name("G-weak"), authorityType = "PLT.ROLE_GRANT", role = "Staff.Billing" } } }, Admin);
        weak["perRecordOutcomes"]![0]!["errorCode"]!.GetValue<string>().ShouldBe("PLT-ERR-GRANT-ABOVE-OWN");

        var staged = await ImportAsync("authority-grants", maker, new { batchId = batch, businessOwnerUserId = ownerId, records }, Admin);
        Outcome(staged, unknown)["outcome"]!.GetValue<string>().ShouldBe("Rejected");
        Outcome(staged, ok)["outcome"]!.GetValue<string>().ShouldBe("PendingApproval");
        var approvalId = staged["approvalRequestId"]!.GetValue<string>();
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.imported_authority_grant WHERE batch_id = '{batch}' AND status = 'Active'")).ShouldBe(0);

        var (_, approval) = await SendAsync(HttpMethod.Get, $"/api/plt/v1/approval/{approvalId}", checker, Admin);
        var hash = approval!["request"]!["payloadHash"]!.GetValue<string>();
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/approval/decide", checker, Admin, new { requestId = approvalId, decision = "Approve", payloadHash = hash })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Altered after approval: refused, nothing activates.
        var altered = new object[] { new { legacyKey = ok, authorityType = "PLT.ROLE_GRANT", role = "Platform.Admin" }, records[1] };
        var (mismatch, mismatchBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/import/authority-grants", maker, Admin, new { batchId = batch, businessOwnerUserId = ownerId, approvalRequestId = approvalId, records = altered });
        mismatch.IsSuccessStatusCode.ShouldBeFalse();
        mismatchBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-APPROVAL-HASH-MISMATCH");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.imported_authority_grant WHERE batch_id = '{batch}' AND status = 'Active'")).ShouldBe(0);

        var activated = await ImportAsync("authority-grants", maker, new { batchId = batch, businessOwnerUserId = ownerId, approvalRequestId = approvalId, records }, Admin);
        Outcome(activated, ok)["outcome"]!.GetValue<string>().ShouldBe("Loaded");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.imported_authority_grant WHERE batch_id = '{batch}' AND status = 'Active'")).ShouldBe(1);
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.outbox_message WHERE event_type = 'AuthorityGrantChanged' AND origin = 'MIGRATION' AND aggregate_id = (SELECT grant_id::text FROM plt.imported_authority_grant WHERE batch_id = '{batch}')")).ShouldBe(1);

        // Activating again changes nothing.
        Outcome(await ImportAsync("authority-grants", maker, new { batchId = batch, businessOwnerUserId = ownerId, approvalRequestId = approvalId, records }, Admin), ok)["outcome"]!.GetValue<string>().ShouldBe("Skipped-duplicate");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.imported_authority_grant WHERE batch_id = '{batch}'")).ShouldBe(1);
    }

    [Fact]
    public async Task BO_PLT_11_identity_invitations_need_a_verified_contact_and_keep_no_clear_contact()
    {
        var verified = Name("I-ok");
        var unverified = Name("I-no");
        var body = new
        {
            batchId = Guid.NewGuid(),
            records = new object[]
            {
                new { legacyKey = verified, partyId = Guid.NewGuid().ToString(), partyKind = "PARTY", contactKind = "EMAIL", contact = "customer@example.test", contactVerified = true, population = "Customer", wave = 2 },
                new { legacyKey = unverified, partyId = Guid.NewGuid().ToString(), partyKind = "PARTY", contactKind = "EMAIL", contact = "other@example.test", contactVerified = false, population = "Customer" },
            },
        };
        var first = await ImportAsync("identity-invitations", Name("migrator-i"), body);
        Outcome(first, verified)["outcome"]!.GetValue<string>().ShouldBe("Loaded");
        Outcome(first, unverified)["outcome"]!.GetValue<string>().ShouldBe("Rejected");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.identity_invitation WHERE legacy_key = '{verified}' AND status = 'Pending' AND wave = 2 AND contact_masked NOT LIKE '%customer@%' AND expires_at > now()")).ShouldBe(1);

        Outcome(await ImportAsync("identity-invitations", Name("migrator-i"), body), verified)["outcome"]!.GetValue<string>().ShouldBe("Skipped-duplicate");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.identity_invitation WHERE legacy_key = '{verified}'")).ShouldBe(1);
    }
}
