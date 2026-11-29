using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.IntegrationTests.Party;
using Npgsql;
using static CoreIns.IntegrationTests.Finance.FinanceSlice;

namespace CoreIns.IntegrationTests.Finance;

/// <summary>
/// BO-FIN-13: GL extracts of locked periods (totals equal the trial balance, replay returns the same bytes, a corrective extract only after a reopen and a new lock,
/// acknowledgement) and the presentation-currency group pack.
/// </summary>
public sealed class GlExtractTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Path = "/api/fin/v1/gl-extracts";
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

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, FinanceRole);
        request.Headers.Add(TestAuthHandler.UserHeader, "anna");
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

    private async Task<Guid> SetPeriodAsync(string period, string status, int lockCount)
    {
        await database.ExecuteAsSuperuserAsync(
            $"""
            INSERT INTO fin.financial_period (period_id, legal_entity_id, period_code, status, created_at)
            VALUES ('{Guid.CreateVersion7()}', '{ApiHostFactory.LegalEntityId}', '{period}', 'OPEN', now()) ON CONFLICT (legal_entity_id, period_code) DO NOTHING;
            UPDATE fin.financial_period SET status = '{status}', lock_count = {lockCount}, soft_closed_by = 'close-user', soft_closed_at = now()
             WHERE legal_entity_id = '{ApiHostFactory.LegalEntityId}' AND period_code = '{period}';
            """, TestContext.Current.CancellationToken);
        await using var super = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        return await ScalarAsync<Guid>(super, $"SELECT period_id FROM fin.financial_period WHERE legal_entity_id = '{ApiHostFactory.LegalEntityId}' AND period_code = '{period}'");
    }

    /// <summary>One balanced journal in the period: debit one account, credit the other.</summary>
    private async Task PostAsync(string period, string debitAccount, string creditAccount, string amount)
    {
        var day = period + "-10";
        var periodId = await SetPeriodAsyncKeepingStatus(period);
        await using var super = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        var ruleSet = await ScalarAsync<Guid>(super, "SELECT rule_set_id FROM fin.posting_rule_set WHERE version_no = 1");
        var journal = Guid.CreateVersion7();
        var number = "JNL" + period[..4] + Random.Shared.NextInt64(9_000_000_000, 9_999_999_999).ToString(CultureInfo.InvariantCulture);
        string Line(int no, string account, string side) =>
            $"""
            INSERT INTO fin.journal_line (line_id, journal_id, line_no, legal_entity_id, book, account_code, side, amount, currency, amount_functional, functional_currency, rule_code, business_date)
            VALUES (gen_random_uuid(), '{journal}', {no}, '{ApiHostFactory.LegalEntityId}', 'IFRS17', '{account}', '{side}', {amount}, 'EUR', {amount}, 'EUR', 'RAW', DATE '{day}');
            """;
        await database.ExecuteAsSuperuserAsync(
            $"""
            BEGIN;
            INSERT INTO fin.journal_entry (journal_id, journal_number, legal_entity_id, legal_entity_code, jurisdiction, book, accounting_date, business_date,
                period_id, source_type, source_module, source_event_type, source_event_ids, source_ref, rule_set_id, rule_set_version, rule_codes,
                functional_currency, correlation_id, posted_at, posted_by)
            VALUES ('{journal}', '{number}', '{ApiHostFactory.LegalEntityId}', 'GR-TEST', 'GR', 'IFRS17', DATE '{day}', DATE '{day}',
                '{periodId}', 'EVENT', 'BIL', 'BillingEntryPosted', ARRAY[]::uuid[], 'gl-extract-test', '{ruleSet}', 1, ARRAY['RAW'], 'EUR', 'x', now(), 'test');
            {Line(1, debitAccount, "DEBIT")}
            {Line(2, creditAccount, "CREDIT")}
            COMMIT;
            """, TestContext.Current.CancellationToken);
    }

    private async Task<Guid> SetPeriodAsyncKeepingStatus(string period)
    {
        await database.ExecuteAsSuperuserAsync(
            $"INSERT INTO fin.financial_period (period_id, legal_entity_id, period_code, status, created_at) VALUES ('{Guid.CreateVersion7()}', '{ApiHostFactory.LegalEntityId}', '{period}', 'OPEN', now()) ON CONFLICT (legal_entity_id, period_code) DO NOTHING",
            TestContext.Current.CancellationToken);
        await using var super = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        return await ScalarAsync<Guid>(super, $"SELECT period_id FROM fin.financial_period WHERE legal_entity_id = '{ApiHostFactory.LegalEntityId}' AND period_code = '{period}'");
    }

    private async Task<JsonNode> GenerateAsync(string period, string target = "SUMMARY_CSV")
    {
        var (response, body) = await SendAsync(HttpMethod.Post, Path + "/generate", new { period, target });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body!["extract"]!;
    }

    [Fact]
    public async Task An_open_period_is_refused_and_a_locked_one_is_extracted_with_the_trial_balance_totals()
    {
        const string period = "2026-02";
        await PostAsync(period, "GL-1215", "GL-2420", "100.00");
        await PostAsync(period, "GL-1215", "GL-4100", "40.50");

        await SetPeriodAsync(period, "SOFT_CLOSED", 0);
        var (soft, softBody) = await SendAsync(HttpMethod.Post, Path + "/generate", new { period, target = "SUMMARY_CSV" });
        soft.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent, softBody?.ToJsonString());

        await SetPeriodAsync(period, "LOCKED", 1);
        var extract = await GenerateAsync(period);
        var (_, tb) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/balances/trial-balance?period={period}");
        extract["totalDebit"]!.GetValue<string>().ShouldBe(tb!["totalDebit"]!.GetValue<string>());
        extract["totalCredit"]!.GetValue<string>().ShouldBe(tb["totalCredit"]!.GetValue<string>());
        extract["totalDebit"]!.GetValue<string>().ShouldBe("140.50");
        extract["lineCount"]!.GetValue<int>().ShouldBe(tb["balances"]!.AsArray().Count);
        extract["status"]!.GetValue<string>().ShouldBe("GENERATED");
        extract["content"]!.GetValue<string>().ShouldContain("GL-4100,0.00,40.50");

        // Generate is idempotent: the same extract comes back, not a second one.
        (await GenerateAsync(period))["extractId"]!.GetValue<string>().ShouldBe(extract["extractId"]!.GetValue<string>());
        var (_, list) = await SendAsync(HttpMethod.Get, Path + $"?period={period}");
        list!["items"]!.AsArray().Count.ShouldBe(1);
        list["items"]![0]!["content"].ShouldBeNull();
    }

    [Fact]
    public async Task Replay_returns_the_identical_bytes()
    {
        const string period = "2026-03";
        await PostAsync(period, "GL-1215", "GL-2420", "75.25");
        await SetPeriodAsync(period, "LOCKED", 1);
        var extract = await GenerateAsync(period, "ERP_JOURNAL_V1");
        var (response, body) = await SendAsync(HttpMethod.Post, Path + "/replay", new { extractId = extract["extractId"]!.GetValue<string>() });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["extract"]!["content"]!.GetValue<string>().ShouldBe(extract["content"]!.GetValue<string>());
        body["extract"]!["sha256"]!.GetValue<string>().ShouldBe(extract["sha256"]!.GetValue<string>());
        extract["legalStatus"]!.GetValue<string>().ShouldBe("Unverified");

        var (missing, _) = await SendAsync(HttpMethod.Post, Path + "/replay", new { extractId = Guid.NewGuid() });
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_corrective_extract_follows_a_reopen_and_carries_only_the_difference()
    {
        const string period = "2026-04";
        await PostAsync(period, "GL-1215", "GL-2420", "100.00");
        await SetPeriodAsync(period, "LOCKED", 1);
        await GenerateAsync(period);

        var request = new { period, target = "SUMMARY_CSV", reason = "Late premium correction" };
        var (early, earlyBody) = await SendAsync(HttpMethod.Post, Path + "/corrective", request);
        early.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent, earlyBody?.ToJsonString());

        // The period is reopened, a journal is posted and the period is locked again (second lock).
        await SetPeriodAsync(period, "OPEN", 1);
        await PostAsync(period, "GL-1215", "GL-4100", "12.34");
        await SetPeriodAsync(period, "LOCKED", 2);
        var (ok, body) = await SendAsync(HttpMethod.Post, Path + "/corrective", request);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var corrective = body!["extract"]!;
        corrective["kind"]!.GetValue<string>().ShouldBe("CORRECTIVE");
        corrective["sequence"]!.GetValue<int>().ShouldBe(2);
        corrective["totalDebit"]!.GetValue<string>().ShouldBe("12.34");
        corrective["totalCredit"]!.GetValue<string>().ShouldBe("12.34");
        corrective["content"]!.GetValue<string>().ShouldNotContain("GL-2420");

        // Nothing more happened: a second corrective is refused.
        var (again, _) = await SendAsync(HttpMethod.Post, Path + "/corrective", request);
        again.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);
        var (noReason, _) = await SendAsync(HttpMethod.Post, Path + "/corrective", new { period, target = "SUMMARY_CSV", reason = " " });
        noReason.IsSuccessStatusCode.ShouldBeFalse();
    }

    [Fact]
    public async Task Acknowledgement_is_recorded_once_and_a_rejected_extract_is_replaced()
    {
        const string period = "2026-05";
        await PostAsync(period, "GL-1215", "GL-2420", "10.00");
        await SetPeriodAsync(period, "LOCKED", 1);
        var extract = await GenerateAsync(period);
        var id = extract["extractId"]!.GetValue<string>();

        (await SendAsync(HttpMethod.Post, Path + "/acknowledge", new { extractId = id, outcome = "ACCEPTED" })).Response.IsSuccessStatusCode.ShouldBeFalse();
        var (rejected, rejectedBody) = await SendAsync(HttpMethod.Post, Path + "/acknowledge", new { extractId = id, outcome = "REJECTED", message = "Account GL-4100 is not known" });
        rejected.StatusCode.ShouldBe(HttpStatusCode.OK, rejectedBody?.ToJsonString());
        rejectedBody!["status"]!.GetValue<string>().ShouldBe("REJECTED");
        (await SendAsync(HttpMethod.Post, Path + "/acknowledge", new { extractId = id, outcome = "ACCEPTED", reference = "R-1" })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);

        var second = await GenerateAsync(period);
        second["extractId"]!.GetValue<string>().ShouldNotBe(id);
        second["sequence"]!.GetValue<int>().ShouldBe(2);
        var (accepted, acceptedBody) = await SendAsync(HttpMethod.Post, Path + "/acknowledge", new { extractId = second["extractId"]!.GetValue<string>(), outcome = "ACCEPTED", reference = "R-2" });
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, acceptedBody?.ToJsonString());
        acceptedBody!["extract"]!["ackReference"]!.GetValue<string>().ShouldBe("R-2");
        var (_, list) = await SendAsync(HttpMethod.Get, Path + $"?period={period}&status=ACKNOWLEDGED");
        list!["items"]!.AsArray().Count.ShouldBe(1);

        // The stored file never changes.
        await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsSuperuserAsync($"UPDATE fin.gl_extract SET content = '\\x00' WHERE extract_id = '{id}'", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_group_pack_translates_a_locked_period_and_reports_the_difference()
    {
        const string period = "2026-06";
        await PostAsync(period, "GL-1215", "GL-2420", "100.00");
        await PostAsync(period, "GL-1215", "GL-4100", "0.10");
        var request = new { period, rate = "1.0850", currency = "USD" };

        var (open, _) = await SendAsync(HttpMethod.Post, "/api/fin/v1/group-pack/export", request);
        open.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);

        await SetPeriodAsync(period, "LOCKED", 1);
        var (response, body) = await SendAsync(HttpMethod.Post, "/api/fin/v1/group-pack/export", request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["presentationCurrency"]!.GetValue<string>().ShouldBe("USD");
        body["legalStatus"]!.GetValue<string>().ShouldBe("Unverified");
        var files = body["files"]!.AsArray();
        files.Count.ShouldBe(2);
        files[0]!["content"]!.GetValue<string>().ShouldContain("IFRS17,GL-1215");
        // Each line is translated and rounded on its own: 100.10 -> 108.61 against 100.00 -> 108.50 and 0.10 -> 0.11, so the difference is 0.00.
        body["translationDifference"]!.GetValue<string>().ShouldBe("0.00");

        // The same input gives the same files.
        var (_, again) = await SendAsync(HttpMethod.Post, "/api/fin/v1/group-pack/export", request);
        again!["files"]![0]!["sha256"]!.GetValue<string>().ShouldBe(files[0]!["sha256"]!.GetValue<string>());

        (await SendAsync(HttpMethod.Post, "/api/fin/v1/group-pack/export", new { period, rate = "0" })).Response.IsSuccessStatusCode.ShouldBeFalse();
        (await SendAsync(HttpMethod.Post, "/api/fin/v1/group-pack/export", new { period, rate = "1.123456789" })).Response.IsSuccessStatusCode.ShouldBeFalse();
    }
}
