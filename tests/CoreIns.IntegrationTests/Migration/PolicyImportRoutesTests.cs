using System.Net;
using System.Text.Json.Nodes;
using CoreIns.IntegrationTests.Policy;
using CoreIns.IntegrationTests.Policy.Renewal;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Migration;

/// <summary>
/// BO-POL-12: the <c>pol.Import.*</c> and <c>pol.Dsar.*</c> routes. Import is idempotent by source key and supports a dry run; reverse
/// is per object and refuses a policy that moved on; term import converts the renewal term; a restricted policyholder's policy is frozen
/// for changes; export lists only the party's records. RAT/UW are the scripted doubles; amounts are illustrative.
/// </summary>
public sealed class PolicyImportRoutesTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string MigRoles = "Platform.Admin,Staff.MigrationManager";
    private const string DpoRoles = "Staff.ComplianceOfficer";
    private RenewalHarness _harness = null!;
    private PolicySlice _slice = null!;

    public async ValueTask InitializeAsync()
    {
        _slice = new PolicySlice(database.AppConnectionString, settings: new Dictionary<string, string?> { ["Platform:Time:Mode"] = "Shiftable" });
        await _slice.SeedAsync();
        _harness = new RenewalHarness(_slice, database.SuperuserConnectionString);
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private async Task<JsonNode> Payload(string legacy, string holder, string mode = "OPENING")
    {
        var second = await _slice.CreatePartyAsync("1992-03-02");
        var start = DateTimeOffset.UtcNow.AddDays(-330);
        return JsonNode.Parse($$"""
            {
              "legacyNumber": "{{legacy}}",
              "mode": "{{mode}}",
              "policyholderPartyId": "{{holder}}",
              "product": "{{_slice.Product}}",
              "currency": "EUR",
              "termStart": "{{start:yyyy-MM-ddTHH:mm:ssZ}}",
              "status": "IN_FORCE",
              "paymentPlan": "ANNUAL",
              "risk": {
                "vehicle": { "plate": "ikx-1234", "make": "Toyota", "model": "Yaris", "firstRegistrationYear": 2021, "engineCapacityCc": 1400, "use": "PRIVATE",
                             "value": { "amount": "15000.00", "currency": "EUR" } },
                "drivers": [
                  { "partyId": "{{holder}}", "driverType": "MAIN", "yearFirstLicensed": 2010, "usagePercent": 70, "claimsLast5Years": 0 },
                  { "partyId": "{{second}}", "driverType": "OCCASIONAL", "yearFirstLicensed": 2014, "usagePercent": 30, "claimsLast5Years": 0 }
                ],
                "coverages": ["MTPL", "OWN-DAMAGE"]
              },
              "charges": [
                { "coverageCode": "MTPL", "chargeType": "PREM-MTPL", "chargeCategory": "PREMIUM", "amount": 312.35 },
                { "coverageCode": "OWN-DAMAGE", "chargeType": "PREM-OD", "chargeCategory": "PREMIUM", "amount": 120.01 },
                { "coverageCode": "MTPL", "chargeType": "GR-IPT", "chargeCategory": "TAX", "amount": 46.85, "rate": 0.15, "legalStatus": "Unverified", "provisional": true }
              ]
            }
            """)!;
    }

    private Task<(HttpResponseMessage Response, JsonNode? Body)> PostAsync(string path, object body, string roles = MigRoles) => _harness.PostAsync(path, body, null, roles);

    private async Task<JsonNode> ImportAsync(string legacy, string holder, Guid batch, string mode = "OPENING")
    {
        var (response, body) = await PostAsync("/api/pol/v1/import/policy", new { batchId = batch, sourceKey = legacy, legacyPayload = await Payload(legacy, holder, mode) });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body!["outcome"]!;
    }

    [Fact]
    public async Task Import_dry_run_writes_nothing_and_a_repeat_by_source_key_answers_the_first_policy()
    {
        var holder = await _slice.CreatePartyAsync();
        var legacy = $"LEG-I-{Guid.NewGuid():N}";
        var batch = Guid.NewGuid();
        var payload = await Payload(legacy, holder);

        var (denied, _) = await PostAsync("/api/pol/v1/import/policy", new { sourceKey = legacy, legacyPayload = payload }, "Staff.Underwriter");
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (dryResponse, dry) = await PostAsync("/api/pol/v1/import/policy?dryRun=true", new { batchId = batch, sourceKey = legacy, legacyPayload = payload });
        dryResponse.StatusCode.ShouldBe(HttpStatusCode.OK, dry?.ToJsonString());
        dry!["outcome"]!.Text("status").ShouldBe("WOULD_IMPORT");
        (await _harness.ScalarAsync<long>($"SELECT count(*) FROM pol.migration_import WHERE legacy_number = '{legacy}'")).ShouldBe(0);

        var first = await ImportAsync(legacy, holder, batch);
        first.Text("status").ShouldBe("IMPORTED");
        var policyId = first.Text("policyId");
        (await _harness.ScalarAsync<string>($"SELECT kind || '/' || origin FROM pol.policy_transaction WHERE policy_id = '{policyId}'")).ShouldBe("OPENING/MIGRATION");
        (await _harness.ScalarAsync<decimal>($"SELECT premium FROM pol.policy_transaction WHERE policy_id = '{policyId}'")).ShouldBe(432.36m);

        var again = await ImportAsync(legacy, holder, Guid.NewGuid());
        again.Text("status").ShouldBe("ALREADY_IMPORTED");
        again.Text("policyId").ShouldBe(policyId);
        (await _harness.ScalarAsync<long>($"SELECT count(*) FROM pol.migration_import WHERE legacy_number = '{legacy}'")).ShouldBe(1);

        // Validation: a key that disagrees with the payload, and a legacy status the importer refuses.
        var (mismatch, _) = await PostAsync("/api/pol/v1/import/policy", new { sourceKey = "OTHER", legacyPayload = payload });
        mismatch.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var cancelled = (await Payload($"LEG-X-{Guid.NewGuid():N}", holder)).With("status", "CANCELLED");
        var (refused, problem) = await PostAsync("/api/pol/v1/import/policy", new { legacyPayload = cancelled });
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, problem?.ToJsonString());
        problem!.ToJsonString().ShouldContain("MIG-ERR-UNSUPPORTED-STATUS");
    }

    [Fact]
    public async Task Term_import_converts_the_renewal_term_and_refuses_another_mode()
    {
        var holder = await _slice.CreatePartyAsync();
        var legacy = $"LEG-T-{Guid.NewGuid():N}";
        var start = DateTimeOffset.UtcNow.Date.AddDays(10);
        var startText = start.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        var payload = (await Payload(legacy, holder, "RENEWAL_BASED")).With("termStart", startText)
            .With("legacyTerm", JsonNode.Parse($$"""{ "termStart": "{{start.AddYears(-1):yyyy-MM-ddTHH:mm:ssZ}}", "termEnd": "{{startText}}" }""")!);

        var (wrong, _) = await PostAsync("/api/pol/v1/import/term", new { sourceKey = legacy, legacyPayload = (await Payload(legacy, holder)).With("mode", "OPENING") });
        wrong.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var (response, body) = await PostAsync("/api/pol/v1/import/term", new { batchId = Guid.NewGuid(), sourceKey = legacy, legacyPayload = payload });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["outcome"]!.Text("status").ShouldBe("IMPORTED");
        (await _harness.ScalarAsync<string>($"SELECT mode FROM pol.migration_import WHERE legacy_number = '{legacy}'")).ShouldBe("RENEWAL_BASED");
    }

    [Fact]
    public async Task Reverse_by_batch_and_by_source_key_removes_untouched_policies_and_refuses_one_that_moved_on()
    {
        var holder = await _slice.CreatePartyAsync();
        var batch = Guid.NewGuid();
        string[] legacy = [$"LEG-R1-{Guid.NewGuid():N}", $"LEG-R2-{Guid.NewGuid():N}", $"LEG-R3-{Guid.NewGuid():N}"];
        var ids = new List<string>();
        foreach (var number in legacy)
        {
            ids.Add((await ImportAsync(number, holder, batch)).Text("policyId"));
        }

        // Post-migration activity on the second policy: a later CHANGE transaction.
        const string emptyJson = "'{}'";
        await _harness.ExecuteAsync(
            $"""
            UPDATE pol.policy SET last_recorded_at = last_recorded_at + interval '1 second', record_version = record_version + 1 WHERE policy_id = '{ids[1]}';
            INSERT INTO pol.policy_transaction (transaction_id, policy_id, term_id, job_id, legal_entity_id, kind, sequence, effective_at, recorded_at,
                configuration_hash, artefact_hash, rating_artefact_hash, resolution_hash, intent, premium, taxes, total, currency, actor, correlation_id, origin)
            SELECT gen_random_uuid(), policy_id, term_id, gen_random_uuid(), legal_entity_id, 'CHANGE', 2, effective_at,
                   (SELECT last_recorded_at FROM pol.policy WHERE policy_id = '{ids[1]}'), configuration_hash, artefact_hash, rating_artefact_hash,
                   resolution_hash, {emptyJson}::jsonb, 0, 0, 0, currency, 'simulated', 'simulated', 'LIVE'
              FROM pol.policy_transaction WHERE policy_id = '{ids[1]}';
            """);

        var (neither, _) = await PostAsync("/api/pol/v1/import/reverse", new { });
        neither.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        // By source key, dry run: reports, keeps.
        var (dryResponse, dry) = await PostAsync("/api/pol/v1/import/reverse?dryRun=true", new { sourceKeys = new[] { legacy[2] } });
        dryResponse.StatusCode.ShouldBe(HttpStatusCode.OK, dry?.ToJsonString());
        dry!["perObjectOutcome"]!.Text("reversed").ShouldBe("1");
        (await _harness.ScalarAsync<long>($"SELECT count(*) FROM pol.policy WHERE policy_id = '{ids[2]}'")).ShouldBe(1);

        var (byKeyResponse, byKey) = await PostAsync("/api/pol/v1/import/reverse", new { sourceKeys = new[] { legacy[2] } });
        byKeyResponse.StatusCode.ShouldBe(HttpStatusCode.OK, byKey?.ToJsonString());
        (await _harness.ScalarAsync<long>($"SELECT count(*) FROM pol.policy WHERE policy_id = '{ids[2]}'")).ShouldBe(0);

        // By batch: the first goes, the second is refused with its reason.
        var (response, body) = await PostAsync("/api/pol/v1/import/reverse", new { importBatchId = batch });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var outcome = body!["perObjectOutcome"]!;
        outcome.Text("reversed").ShouldBe("1");
        outcome.Text("refused").ShouldBe("1");
        var refused = outcome["policies"]!.AsArray().Single(p => p.Text("reversed") == "false");
        refused.Text("policyId").ShouldBe(ids[1]);
        refused.Text("errorCode").ShouldBe("MIG-ERR-REVERSAL-BLOCKED");
        (await _harness.ScalarAsync<long>($"SELECT count(*) FROM pol.policy WHERE policy_id = '{ids[0]}'")).ShouldBe(0);
        (await _harness.ScalarAsync<long>($"SELECT count(*) FROM pol.policy WHERE policy_id = '{ids[1]}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Convert_currency_previews_the_charge_lines_of_the_old_currency_and_changes_nothing()
    {
        var holder = await _slice.CreatePartyAsync();
        var policyId = (await ImportAsync($"LEG-C-{Guid.NewGuid():N}", holder, Guid.NewGuid())).Text("policyId");
        var before = await _harness.ScalarAsync<long>($"SELECT count(*) FROM pol.charge_line WHERE policy_id = '{policyId}'");

        var (response, body) = await PostAsync("/api/pol/v1/import/convert-currency", new { plan = new { fromCurrency = "EUR", toCurrency = "USD", rate = 1.10m } });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var report = body!["conversionReport"]!;
        report.Text("applied").ShouldBe("false");
        var line = report["policies"]!.AsArray().Single(p => p.Text("policyId") == policyId);
        decimal.Parse(line.Text("before"), System.Globalization.CultureInfo.InvariantCulture).ShouldBe(479.21m);
        decimal.Parse(line.Text("after"), System.Globalization.CultureInfo.InvariantCulture).ShouldBe(527.13m);
        (await _harness.ScalarAsync<long>($"SELECT count(*) FROM pol.charge_line WHERE policy_id = '{policyId}'")).ShouldBe(before);

        var (bad, _) = await PostAsync("/api/pol/v1/import/convert-currency", new { plan = new { fromCurrency = "EUR", toCurrency = "EUR", rate = 1m } });
        bad.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Dsar_export_lists_only_the_partys_records_and_restrict_freezes_the_policy_against_changes()
    {
        var subject = await _slice.CreatePartyAsync();
        var other = await _slice.CreatePartyAsync();
        var mine = (await ImportAsync($"LEG-D1-{Guid.NewGuid():N}", subject, Guid.NewGuid())).Text("policyId");
        var theirs = (await ImportAsync($"LEG-D2-{Guid.NewGuid():N}", other, Guid.NewGuid())).Text("policyId");

        var (denied, _) = await PostAsync("/api/pol/v1/dsar/export", new { partyId = subject }, "Staff.Underwriter");
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (exported, export) = await PostAsync("/api/pol/v1/dsar/export", new { partyId = subject }, DpoRoles);
        exported.StatusCode.ShouldBe(HttpStatusCode.OK, export?.ToJsonString());
        export.Text("module").ShouldBe("POL");
        var package = export.Text("exportPayload");
        package.ShouldContain(mine);
        package.ShouldNotContain(theirs);

        // Before the restriction the policy accepts a change (the draft change is created).
        var change = new { policyId = mine, effectiveAt = DateTimeOffset.UtcNow.AddDays(1).ToString("yyyy-MM-ddTHH:mm:ssZ") };
        var (open, openBody) = await PostAsync("/api/pol/v1/policy-changes", change, "Staff.Underwriter");
        open.StatusCode.ShouldNotBe(HttpStatusCode.Conflict, openBody?.ToJsonString());

        for (var i = 0; i < 2; i++)
        {
            var (restricted, body) = await PostAsync("/api/pol/v1/dsar/restrict", new { partyId = subject, scope = new { reason = "OBJECTION", retentionEnd = "2035-12-31" } }, DpoRoles);
            restricted.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
            body!["outcomes"]!.AsArray().Single(o => o.Text("recordClass") == "POLICY_DOCUMENT").Text("kind").ShouldBe("Restricted");
        }

        (await _harness.ScalarAsync<long>($"SELECT count(*) FROM pol.dsar_restriction WHERE party_id = '{subject}' AND record_class = 'POLICY_DOCUMENT'")).ShouldBe(1);
        (await _harness.ScalarAsync<long>($"SELECT count(*) FROM pol.policy WHERE policy_id = '{mine}'")).ShouldBe(1);

        var (refused, problem) = await PostAsync("/api/pol/v1/policy-changes", change, "Staff.Underwriter");
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, problem?.ToJsonString());
        problem!.ToJsonString().ShouldContain("SUBJECT-RESTRICTED");

        // The other party's policy is untouched by the restriction.
        var (fine, fineBody) = await PostAsync("/api/pol/v1/policy-changes", new { policyId = theirs, effectiveAt = change.effectiveAt }, "Staff.Underwriter");
        fine.StatusCode.ShouldNotBe(HttpStatusCode.Conflict, fineBody?.ToJsonString());
    }
}
