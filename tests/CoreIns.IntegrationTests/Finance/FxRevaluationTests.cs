using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.IntegrationTests.Party;
using Npgsql;
using static CoreIns.IntegrationTests.Finance.FinanceSlice;

namespace CoreIns.IntegrationTests.Finance;

/// <summary>
/// BO-FIN-12: FX rates, revaluation of foreign-currency monetary balances (EUR-only is a no-op, a USD balance is revalued against GL-6410, a rerun is idempotent, a missing rate
/// fails closed, a locked period is refused), translation to the presentation currency and the group pack that defaults to the stored rate.
/// </summary>
public sealed class FxRevaluationTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Fx = "/api/fin/v1/fx";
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

    private async Task<Guid> PeriodAsync(string period, string? status = null)
    {
        await database.ExecuteAsSuperuserAsync(
            $"INSERT INTO fin.financial_period (period_id, legal_entity_id, period_code, status, created_at) VALUES ('{Guid.CreateVersion7()}', '{ApiHostFactory.LegalEntityId}', '{period}', 'OPEN', now()) ON CONFLICT (legal_entity_id, period_code) DO NOTHING",
            TestContext.Current.CancellationToken);
        if (status is not null)
        {
            await database.ExecuteAsSuperuserAsync(
                $"UPDATE fin.financial_period SET status = '{status}', lock_count = 1, soft_closed_by = 'close-user', soft_closed_at = now() WHERE legal_entity_id = '{ApiHostFactory.LegalEntityId}' AND period_code = '{period}'",
                TestContext.Current.CancellationToken);
        }

        await using var super = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        return await ScalarAsync<Guid>(super, $"SELECT period_id FROM fin.financial_period WHERE legal_entity_id = '{ApiHostFactory.LegalEntityId}' AND period_code = '{period}'");
    }

    /// <summary>One balanced journal on day 10 of the period: debit one account, credit the other, in <paramref name="currency"/> with the stated functional (EUR) amount.</summary>
    private async Task PostAsync(string period, string debitAccount, string creditAccount, string amount, string currency, string functional)
    {
        var day = period + "-10";
        var periodId = await PeriodAsync(period);
        await using var super = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        var ruleSet = await ScalarAsync<Guid>(super, "SELECT rule_set_id FROM fin.posting_rule_set WHERE version_no = 1");
        var journal = Guid.CreateVersion7();
        var number = "JNL" + period[..4] + Random.Shared.NextInt64(9_000_000_000, 9_999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string Line(int no, string account, string side) =>
            $"""
            INSERT INTO fin.journal_line (line_id, journal_id, line_no, legal_entity_id, book, account_code, side, amount, currency, amount_functional, functional_currency, rule_code, business_date)
            VALUES (gen_random_uuid(), '{journal}', {no}, '{ApiHostFactory.LegalEntityId}', 'IFRS17', '{account}', '{side}', {amount}, '{currency}', {functional}, 'EUR', 'RAW', DATE '{day}');
            """;
        await database.ExecuteAsSuperuserAsync(
            $"""
            BEGIN;
            INSERT INTO fin.journal_entry (journal_id, journal_number, legal_entity_id, legal_entity_code, jurisdiction, book, accounting_date, business_date,
                period_id, source_type, source_module, source_event_type, source_event_ids, source_ref, rule_set_id, rule_set_version, rule_codes,
                functional_currency, correlation_id, posted_at, posted_by)
            VALUES ('{journal}', '{number}', '{ApiHostFactory.LegalEntityId}', 'GR-TEST', 'GR', 'IFRS17', DATE '{day}', DATE '{day}',
                '{periodId}', 'EVENT', 'BIL', 'BillingEntryPosted', ARRAY[]::uuid[], 'fx-test', '{ruleSet}', 1, ARRAY['RAW'], 'EUR', 'x', now(), 'test');
            {Line(1, debitAccount, "DEBIT")}
            {Line(2, creditAccount, "CREDIT")}
            COMMIT;
            """, TestContext.Current.CancellationToken);
    }

    private async Task<JsonNode> RecordRateAsync(string baseCurrency, string quoteCurrency, string date, string rate, string rateType = "SPOT", string legalStatus = "Settled")
    {
        var (response, body) = await SendAsync(HttpMethod.Post, Fx + "/rates", new { baseCurrency, quoteCurrency, rateDate = date, rate, rateType, source = "ECB reference", legalStatus });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body!["rate"]!;
    }

    [Fact]
    public async Task A_ledger_in_the_functional_currency_only_is_a_no_op_and_a_repeat_returns_the_same_run()
    {
        const string period = "2026-03";
        await PostAsync(period, "GL-1215", "GL-4100", "100.00", "EUR", "100.00");

        var (response, body) = await SendAsync(HttpMethod.Post, Fx + "/revalue", new { periodEnd = period });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["journals"]!.AsArray().Count.ShouldBe(0);
        body["run"]!["lineCount"]!.GetValue<int>().ShouldBe(0);
        body["run"]!["netAmount"]!.GetValue<string>().ShouldBe("0.00");
        body["run"]!["kind"]!.GetValue<string>().ShouldBe("REVALUATION");

        var (_, again) = await SendAsync(HttpMethod.Post, Fx + "/revalue", new { periodEnd = period });
        again!["run"]!["id"]!.GetValue<string>().ShouldBe(body["run"]!["id"]!.GetValue<string>());
        again["run"]!["replayed"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task A_usd_balance_is_revalued_at_the_period_end_rate_and_a_rerun_posts_nothing_more()
    {
        const string period = "2026-04";
        await PostAsync(period, "GL-1215", "GL-4100", "100.00", "USD", "90.00");
        await RecordRateAsync("USD", "EUR", "2026-04-30", "0.95");

        var (response, body) = await SendAsync(HttpMethod.Post, Fx + "/revalue", new { periodEnd = period });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["journals"]!.AsArray().Count.ShouldBe(1);
        var run = body["run"]!;
        run["netAmount"]!.GetValue<string>().ShouldBe("5.00");
        run["legalStatus"]!.GetValue<string>().ShouldBe("Settled");
        run["rates"]!.AsArray().Count.ShouldBe(1);
        var line = body["lines"]!.AsArray().Single()!;
        line["account"]!.GetValue<string>().ShouldBe("GL-1215");
        line["currency"]!.GetValue<string>().ShouldBe("USD");
        line["original"]!.GetValue<string>().ShouldBe("100.00");
        line["before"]!.GetValue<string>().ShouldBe("90.00");
        line["after"]!.GetValue<string>().ShouldBe("95.00");
        line["difference"]!.GetValue<string>().ShouldBe("5.00");

        // The ledger now carries 95.00 on the receivable and the gain on the FX account (credit).
        var (_, tb) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/balances/trial-balance?period={period}");
        var rows = tb!["balances"]!.AsArray();
        rows.Single(r => r!["account"]!.GetValue<string>() == "GL-6410")!["credit"]!.GetValue<string>().ShouldBe("5.00");
        rows.Where(r => r!["account"]!.GetValue<string>() == "GL-1215").Sum(r => decimal.Parse(r!["debit"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture)).ShouldBe(95.00m);

        var (_, again) = await SendAsync(HttpMethod.Post, Fx + "/revalue", new { periodEnd = period });
        again!["run"]!["id"]!.GetValue<string>().ShouldBe(run["id"]!.GetValue<string>());
        again["run"]!["replayed"]!.GetValue<bool>().ShouldBeTrue();
        var (_, runs) = await SendAsync(HttpMethod.Get, Fx + $"/runs?kind=REVALUATION&period={period}");
        runs!["items"]!.AsArray().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Without_a_rate_the_run_fails_closed_and_a_locked_period_is_refused()
    {
        const string period = "2026-05";
        await PostAsync(period, "GL-1215", "GL-4100", "100.00", "USD", "90.00");
        var (missing, missingBody) = await SendAsync(HttpMethod.Post, Fx + "/revalue", new { periodEnd = period });
        missing.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent, missingBody?.ToJsonString());
        missingBody!.ToJsonString().ShouldContain("RATE-MISSING");

        // A rate older than the MKT missing-rate policy allows (3 days) is not used.
        await RecordRateAsync("USD", "EUR", "2026-05-20", "0.95");
        (await SendAsync(HttpMethod.Post, Fx + "/revalue", new { periodEnd = period })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);

        await PeriodAsync(period, "LOCKED");
        var (locked, lockedBody) = await SendAsync(HttpMethod.Post, Fx + "/revalue", new { periodEnd = period });
        locked.IsSuccessStatusCode.ShouldBeFalse();
        lockedBody!.ToJsonString().ShouldContain("PERIOD-LOCKED");
        (await SendAsync(HttpMethod.Post, Fx + "/revalue", new { periodEnd = "2026-13" })).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_trial_balance_is_translated_at_the_group_rate_and_a_repeat_returns_the_same_run()
    {
        const string period = "2026-06";
        await PostAsync(period, "GL-1215", "GL-4100", "100.00", "EUR", "100.00");
        (await SendAsync(HttpMethod.Post, Fx + "/translate", new { periodEnd = period })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);

        await RecordRateAsync("EUR", "USD", "2026-06-30", "1.10", "GROUP_MONTH_END");
        var (response, body) = await SendAsync(HttpMethod.Post, Fx + "/translate", new { periodEnd = period });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["run"]!["kind"]!.GetValue<string>().ShouldBe("TRANSLATION");
        body["run"]!["presentationCurrency"]!.GetValue<string>().ShouldBe("USD");
        body["journals"]!.AsArray().Count.ShouldBe(0);
        var lines = body["lines"]!.AsArray();
        lines.Single(l => l!["account"]!.GetValue<string>() == "GL-1215")!["after"]!.GetValue<string>().ShouldBe("110.00");
        lines.Single(l => l!["account"]!.GetValue<string>() == "GL-4100")!["after"]!.GetValue<string>().ShouldBe("-110.00");
        body["run"]!["netAmount"]!.GetValue<string>().ShouldBe("0.00");

        var (_, again) = await SendAsync(HttpMethod.Post, Fx + "/translate", new { periodEnd = period });
        again!["run"]!["id"]!.GetValue<string>().ShouldBe(body["run"]!["id"]!.GetValue<string>());
        again["run"]!["replayed"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task The_group_pack_defaults_to_the_stored_rate_and_a_recorded_rate_is_listed_once()
    {
        const string period = "2026-07";
        await PostAsync(period, "GL-1215", "GL-4100", "100.00", "EUR", "100.00");
        await PeriodAsync(period, "LOCKED");
        var (missing, _) = await SendAsync(HttpMethod.Post, "/api/fin/v1/group-pack/export", new { period, currency = "USD" });
        missing.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);

        await RecordRateAsync("EUR", "USD", "2026-07-31", "1.2", "GROUP_MONTH_END");
        var (response, body) = await SendAsync(HttpMethod.Post, "/api/fin/v1/group-pack/export", new { period, currency = "USD" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["rate"]!.GetValue<string>().ShouldBe("1.2");
        body["legalStatus"]!.GetValue<string>().ShouldBe("Settled");

        // A caller's own rate still works and stays Unverified.
        var (own, ownBody) = await SendAsync(HttpMethod.Post, "/api/fin/v1/group-pack/export", new { period, currency = "USD", rate = "1.5" });
        own.StatusCode.ShouldBe(HttpStatusCode.OK, ownBody?.ToJsonString());
        ownBody!["legalStatus"]!.GetValue<string>().ShouldBe("Unverified");

        // One rate per pair, type and day: a second one for the same day is refused.
        var (dup, _) = await SendAsync(HttpMethod.Post, Fx + "/rates", new { baseCurrency = "EUR", quoteCurrency = "USD", rateDate = "2026-07-31", rate = "1.3", rateType = "GROUP_MONTH_END", source = "x", legalStatus = "Settled" });
        dup.IsSuccessStatusCode.ShouldBeFalse();
        var (bad, _) = await SendAsync(HttpMethod.Post, Fx + "/rates", new { baseCurrency = "EUR", quoteCurrency = "EUR", rateDate = "2026-07-31", rate = "1", rateType = "SPOT", source = "x", legalStatus = "Settled" });
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var (_, list) = await SendAsync(HttpMethod.Get, Fx + "/rates?baseCurrency=EUR&rateType=GROUP_MONTH_END");
        list!["items"]!.AsArray().Any(r => r!["rateDate"]!.GetValue<string>() == "2026-07-31").ShouldBeTrue();
    }
}
