using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace CoreIns.IntegrationTests.Finance;

/// <summary>
/// BO-FIN-15: the <c>fin.Import.*</c> routes through the real Host on PostgreSQL. An opening balance that does not tie is refused whole; imports never
/// post into a closed period; a foreign-currency trial balance is converted at the migration rate; reverse-batch is idempotent; the earning baseline
/// seeds the earned position; IFRS 17 groups import and reverse with the batch (BO-FIN-14a); LIC fails closed. Amounts are illustrative.
/// </summary>
public sealed class FinanceImportRoutesTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string MigRoles = "Staff.MigrationManager";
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

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(string path, object body, string roles = MigRoles, bool dryRun = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, "migration-1");
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        if (dryRun)
        {
            request.Headers.Add("X-Dry-Run", "true");
        }

        request.Content = JsonContent.Create(body);
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(database.SuperuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static object Opening(string legacyId, string date, decimal amount = 1000.00m, string currency = "EUR", decimal? rate = null, decimal? legacyCredit = null) => new
    {
        legacyId, accountingDate = date, currency, rate,
        lines = new object[] { new { accountCode = "GL-1330", debit = amount, credit = 0m }, new { accountCode = "GL-2545", debit = 0m, credit = amount } },
        trialBalance = new { debit = amount, credit = legacyCredit ?? amount },
    };

    [Fact]
    public async Task An_unbalanced_opening_file_is_refused_whole_and_a_balanced_one_imports_once()
    {
        var batch = Guid.NewGuid();
        var ok = $"OB-{Guid.NewGuid():N}";
        var bad = $"OB-{Guid.NewGuid():N}";

        // The second balance does not tie to its legacy totals: nothing of the file is written.
        var (refused, problem) = await SendAsync("/api/fin/v1/import/opening-balances", new { batchId = batch, balances = new[] { Opening(ok, "2027-01-31"), Opening(bad, "2027-01-31", legacyCredit: 999.99m) } });
        refused.StatusCode.ShouldBe((HttpStatusCode)422, problem?.ToJsonString());
        problem!.ToJsonString().ShouldContain("MIG-ERR-RECONCILIATION");
        (await CountAsync($"SELECT count(*) FROM fin.migration_import WHERE batch_id = '{batch}'")).ShouldBe(0);

        var (dry, dryBody) = await SendAsync("/api/fin/v1/import/opening-balances", new { batchId = batch, balances = new[] { Opening(ok, "2027-01-31") } }, dryRun: true);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK, dryBody?.ToJsonString());
        dryBody!["outcomes"]![0]!["status"]!.GetValue<string>().ShouldBe("WOULD_IMPORT");
        (await CountAsync($"SELECT count(*) FROM fin.migration_import WHERE batch_id = '{batch}'")).ShouldBe(0);

        var (done, body) = await SendAsync("/api/fin/v1/import/opening-balances", new { batchId = batch, balances = new[] { Opening(ok, "2027-01-31") } });
        done.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["outcomes"]![0]!["status"]!.GetValue<string>().ShouldBe("IMPORTED");
        body["reconciliation"]!["byCurrency"]![0]!["debit"]!.GetValue<string>().ShouldBe("1000.00");

        var (again, replay) = await SendAsync("/api/fin/v1/import/opening-balances", new { batchId = batch, balances = new[] { Opening(ok, "2027-01-31") } });
        again.StatusCode.ShouldBe(HttpStatusCode.OK, replay?.ToJsonString());
        replay!["outcomes"]![0]!["status"]!.GetValue<string>().ShouldBe("ALREADY_IMPORTED");
        (await CountAsync($"SELECT count(*) FROM fin.migration_import WHERE batch_id = '{batch}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Only_the_migration_roles_may_import_and_LIC_fails_closed()
    {
        var body = new { batchId = Guid.NewGuid(), balances = new[] { Opening($"OB-{Guid.NewGuid():N}", "2027-02-28") } };
        foreach (var path in new[] { "opening-balances", "ifrs17-groups", "earning-baseline", "lic", "reverse-batch", "convert-currency" })
        {
            (await SendAsync($"/api/fin/v1/import/{path}", body, roles: "Staff.Finance")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
            (await SendAsync($"/api/fin/v1/import/{path}", body, roles: "Platform.Admin")).Response.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden, path);
        }

        // TODO(hardening): LIC needs the grouped claim reserves; the route fails closed until they exist.
        (await SendAsync("/api/fin/v1/import/lic", new { batchId = Guid.NewGuid() })).Response.StatusCode.ShouldBe(HttpStatusCode.NotImplemented);
        (await SendAsync("/api/fin/v1/import/ifrs17-groups", new { batchId = Guid.NewGuid() })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Legacy_ifrs17_group_assignments_import_once_and_reverse_with_the_batch()
    {
        var batch = Guid.NewGuid();
        var termId = Guid.CreateVersion7();
        var body = new { batchId = batch, assignments = new[] { new { termId, portfolio = "LEGACY-MOTOR", cohort = "2025", profitabilityGroup = "NO_SIGNIFICANT_POSSIBILITY", model = "PAA", recognitionDate = "2025-03-15" } } };

        var (dry, dryBody) = await SendAsync("/api/fin/v1/import/ifrs17-groups", body, dryRun: true);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK, dryBody?.ToJsonString());
        (await CountAsync($"SELECT count(*) FROM fin.ifrs17_assignment WHERE subject_id = '{termId}'")).ShouldBe(0);

        var (first, firstBody) = await SendAsync("/api/fin/v1/import/ifrs17-groups", body);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, firstBody?.ToJsonString());
        (await CountAsync($"SELECT count(*) FROM fin.ifrs17_assignment WHERE subject_id = '{termId}' AND entry_kind = 'ASSIGNMENT' AND import_batch_id = '{batch}'")).ShouldBe(1);
        (await CountAsync("SELECT count(*) FROM fin.ifrs17_group WHERE group_code = 'LEGACY-MOTOR-2025-NO_SIGNIFICANT_POSSIBILITY-PAA' AND legal_status = 'Unverified'")).ShouldBe(1);

        // The batch is idempotent.
        var (again, againBody) = await SendAsync("/api/fin/v1/import/ifrs17-groups", body);
        again.StatusCode.ShouldBe(HttpStatusCode.OK, againBody?.ToJsonString());
        againBody!["reconciliation"]!["status"]!.GetValue<string>().ShouldBe("ALREADY_IMPORTED");
        (await CountAsync($"SELECT count(*) FROM fin.ifrs17_assignment WHERE subject_id = '{termId}'")).ShouldBe(1);

        // Reversing the batch supersedes the assignment with a REVERSAL version, and a repeat adds nothing.
        var (reverse, reverseBody) = await SendAsync("/api/fin/v1/import/reverse-batch", new { batchId = batch });
        reverse.StatusCode.ShouldBe(HttpStatusCode.OK, reverseBody?.ToJsonString());
        reverseBody!["supersededAssignments"]!.AsArray().Count.ShouldBe(1);
        (await CountAsync($"SELECT count(*) FROM fin.ifrs17_assignment WHERE subject_id = '{termId}' AND entry_kind = 'REVERSAL'")).ShouldBe(1);
        (await SendAsync("/api/fin/v1/import/reverse-batch", new { batchId = batch })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CountAsync($"SELECT count(*) FROM fin.ifrs17_assignment WHERE subject_id = '{termId}'")).ShouldBe(2);
    }

    [Fact]
    public async Task An_opening_balance_dated_in_a_closed_period_is_refused()
    {
        await database.ExecuteAsSuperuserAsync(
            $"INSERT INTO fin.financial_period (period_id, legal_entity_id, period_code, status, created_at) VALUES (gen_random_uuid(), '{ApiHostFactory.LegalEntityId}', '2027-03', 'LOCKED', now()) ON CONFLICT (legal_entity_id, period_code) DO UPDATE SET status = 'LOCKED'",
            TestContext.Current.CancellationToken);
        var batch = Guid.NewGuid();
        var (response, problem) = await SendAsync("/api/fin/v1/import/opening-balances", new { batchId = batch, balances = new[] { Opening($"OB-{Guid.NewGuid():N}", "2027-03-31") } });
        response.StatusCode.ShouldBe((HttpStatusCode)422, problem?.ToJsonString());
        problem!.ToJsonString().ShouldContain("MIG-ERR-PERIOD-LOCKED");
        (await CountAsync($"SELECT count(*) FROM fin.migration_import WHERE batch_id = '{batch}'")).ShouldBe(0);
    }

    [Fact]
    public async Task A_foreign_currency_trial_balance_needs_a_rate_and_is_converted_so_both_currencies_tie()
    {
        var batch = Guid.NewGuid();
        var legacy = $"OB-{Guid.NewGuid():N}";
        (await SendAsync("/api/fin/v1/import/opening-balances", new { batchId = batch, balances = new[] { Opening(legacy, "2027-04-30", 333.33m, "USD") } })).Response.StatusCode.ShouldBe((HttpStatusCode)422);

        var (response, body) = await SendAsync("/api/fin/v1/import/opening-balances", new { batchId = batch, balances = new[] { Opening(legacy, "2027-04-30", 333.33m, "USD", 0.9m) } });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var journal = body!["outcomes"]![0]!["journalId"]!.GetValue<string>();
        var debit = await CountAsync($"SELECT (sum(amount_functional) * 100)::bigint FROM fin.journal_line WHERE journal_id = '{journal}' AND side = 'DEBIT' AND functional_currency = 'EUR'");
        var credit = await CountAsync($"SELECT (sum(amount_functional) * 100)::bigint FROM fin.journal_line WHERE journal_id = '{journal}' AND side = 'CREDIT' AND functional_currency = 'EUR'");
        debit.ShouldBe(30000);
        credit.ShouldBe(debit);
        (await CountAsync($"SELECT count(*) FROM fin.journal_line WHERE journal_id = '{journal}' AND currency = 'USD'")).ShouldBe(2);
    }

    [Fact]
    public async Task Reverse_batch_is_idempotent_and_an_unknown_batch_reverses_nothing()
    {
        var batch = Guid.NewGuid();
        var legacy = $"OB-{Guid.NewGuid():N}";
        var (imported, importBody) = await SendAsync("/api/fin/v1/import/opening-balances", new { batchId = batch, balances = new[] { Opening(legacy, "2027-05-31") } });
        imported.StatusCode.ShouldBe(HttpStatusCode.OK, importBody?.ToJsonString());
        var original = importBody!["outcomes"]![0]!["journalId"]!.GetValue<string>();

        var (dry, dryBody) = await SendAsync("/api/fin/v1/import/reverse-batch", new { batchId = batch }, dryRun: true);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK, dryBody?.ToJsonString());
        (await CountAsync($"SELECT count(*) FROM fin.journal_entry WHERE reverses_journal_id = '{original}'")).ShouldBe(0);

        var (first, firstBody) = await SendAsync("/api/fin/v1/import/reverse-batch", new { batchId = batch });
        first.StatusCode.ShouldBe(HttpStatusCode.OK, firstBody?.ToJsonString());
        var reversal = firstBody!["reversalJournals"]!["journals"]![0]!["reversalJournalId"]!.GetValue<string>();
        firstBody["reversalJournals"]!["journals"]![0]!["status"]!.GetValue<string>().ShouldBe("REVERSED");

        var (second, secondBody) = await SendAsync("/api/fin/v1/import/reverse-batch", new { batchId = batch });
        second.StatusCode.ShouldBe(HttpStatusCode.OK, secondBody?.ToJsonString());
        secondBody!["reversalJournals"]!["journals"]![0]!["reversalJournalId"]!.GetValue<string>().ShouldBe(reversal);
        (await CountAsync($"SELECT count(*) FROM fin.journal_entry WHERE reverses_journal_id = '{original}'")).ShouldBe(1);

        var (empty, emptyBody) = await SendAsync("/api/fin/v1/import/reverse-batch", new { batchId = Guid.NewGuid() });
        empty.StatusCode.ShouldBe(HttpStatusCode.OK, emptyBody?.ToJsonString());
        emptyBody!["reversalJournals"]!["journals"]!.AsArray().Count.ShouldBe(0);
        (await SendAsync("/api/fin/v1/import/reverse-batch", new { })).Response.StatusCode.ShouldBe((HttpStatusCode)422);
    }

    [Fact]
    public async Task The_earning_baseline_seeds_the_earned_position_once_and_must_tie_to_its_control_total()
    {
        var batch = Guid.NewGuid();
        object Term(decimal earned) => new
        {
            policyTermId = Guid.NewGuid(), policyId = Guid.NewGuid(), policyNumber = "POL-LEG-1", termStart = "2026-07-01", termEnd = "2027-07-01",
            writtenGross = 365.00m, earnedToDate = earned,
        };

        var terms = new[] { Term(100.00m), Term(50.50m) };
        var (mismatch, problem) = await SendAsync("/api/fin/v1/import/earning-baseline", new { batchId = batch, asOf = "2027-06-30", control = new { earnedToDate = 150.00m }, terms });
        mismatch.StatusCode.ShouldBe((HttpStatusCode)422, problem?.ToJsonString());
        (await CountAsync("SELECT count(*) FROM fin.earning_run WHERE run_by LIKE 'migration:%'")).ShouldBe(0);

        var (tooMuch, _) = await SendAsync("/api/fin/v1/import/earning-baseline", new { batchId = batch, asOf = "2027-06-30", terms = new[] { Term(400.00m) } });
        tooMuch.StatusCode.ShouldBe((HttpStatusCode)422);

        var (ok, body) = await SendAsync("/api/fin/v1/import/earning-baseline", new { batchId = batch, asOf = "2027-06-30", control = new { earnedToDate = 150.50m }, terms });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["reconciliation"]!["status"]!.GetValue<string>().ShouldBe("IMPORTED");
        (await CountAsync($"SELECT (sum(delta) * 100)::bigint FROM fin.earned_premium WHERE run_id = '{body["reconciliation"]!["runId"]!.GetValue<string>()}'")).ShouldBe(15050);

        var (again, replay) = await SendAsync("/api/fin/v1/import/earning-baseline", new { batchId = batch, asOf = "2027-06-30", control = new { earnedToDate = 150.50m }, terms });
        again.StatusCode.ShouldBe(HttpStatusCode.OK, replay?.ToJsonString());
        replay!["reconciliation"]!["status"]!.GetValue<string>().ShouldBe("ALREADY_IMPORTED");
        (await CountAsync("SELECT count(*) FROM fin.earning_run WHERE run_by LIKE 'migration:%'")).ShouldBe(1);
    }
}
