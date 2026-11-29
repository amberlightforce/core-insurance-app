#pragma warning disable CA1861 // Request bodies are built inline per test.
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Platform.Jobs;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CoreIns.IntegrationTests.Platform;

/// <summary>
/// BO-PLT-09: the numbering endpoints (next, reserve, legacy registration, void), the time service, the job endpoints (run, stop,
/// schedule, history; the scheduler is replaced by an inline one) and the expression endpoints, against the real Host.
/// </summary>
public sealed class PlatformNumberingJobsApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Next = "/api/plt/v1/numbers/next";
    private const string Reserve = "/api/plt/v1/numbers/reserve";
    private const string Void = "/api/plt/v1/numbers/void";
    private const string Run = "/api/plt/v1/jobs/run";
    private const string Stop = "/api/plt/v1/jobs/stop";
    private const string Schedule = "/api/plt/v1/jobs/schedule";
    private const string History = "/api/plt/v1/jobs/history";

    private readonly ConcurrentDictionary<string, string> _scheduled = new();
    private readonly ConcurrentBag<string> _unscheduled = [];

    public async ValueTask InitializeAsync() =>
        await database.ExecuteAsSuperuserAsync(
            "TRUNCATE plt.number_series, plt.number_reservation, plt.number_void, plt.job_run, plt.job_schedule, plt.idempotency_record",
            CancellationToken.None);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private HttpClient NewClient(out ApiHostFactory factory, out IDisposable cleanup)
    {
        var root = new ApiHostFactory(database.AppConnectionString);
        factory = root;
        var custom = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IJobScheduler>(sp => new InlineJobScheduler(sp, _scheduled, _unscheduled));
            services.AddSingleton<IPlatformJob, FailingJob>();
        }));
        cleanup = custom;
        return custom.CreateClient();
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, object? body = null, string? roles = "Platform.Admin")
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (roles is not null)
        {
            request.Headers.Add(TestAuthHandler.RolesHeader, roles);
            request.Headers.Add(TestAuthHandler.UserHeader, "ops-admin");
        }

        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonNode>(TestContext.Current.CancellationToken))!;

    private static async Task<string> NumberAsync(HttpClient client, string type, string? validAt = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, validAt is null ? Next : $"{Next}?validAt={validAt}", new { identifierType = type });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await JsonAsync(response))["number"]!["value"]!.GetValue<string>();
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(database.SuperuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    // ---- numbering ----

    [Fact]
    public async Task A_gapless_series_reserves_a_range_without_gaps_and_a_void_number_is_never_issued_again()
    {
        using var client = NewClient(out var factory, out var cleanup);
        await using var _ = factory;
        using var __ = cleanup;

        (await NumberAsync(client, "POLICY")).ShouldBe("POL000000001");
        (await NumberAsync(client, "POLICY")).ShouldBe("POL000000002");

        using var dry = await SendAsync(client, HttpMethod.Post, $"{Reserve}?dryRun=true", new { identifierType = "POLICY", count = 5 });
        dry.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await JsonAsync(dry))["dryRun"]!.GetValue<bool>().ShouldBeTrue();
        (await ScalarAsync<long>("SELECT count(*) FROM plt.number_reservation")).ShouldBe(0);

        using var reserve = await SendAsync(client, HttpMethod.Post, Reserve, new { identifierType = "POLICY", count = 3 });
        reserve.StatusCode.ShouldBe(HttpStatusCode.OK);
        var reservation = (await JsonAsync(reserve))["reservation"]!;
        reservation["firstNumber"]!.GetValue<string>().ShouldBe("POL000000003");
        reservation["lastNumber"]!.GetValue<string>().ShouldBe("POL000000005");
        reservation["kind"]!.GetValue<string>().ShouldBe("Range");

        (await NumberAsync(client, "POLICY")).ShouldBe("POL000000006");

        using var voided = await SendAsync(client, HttpMethod.Post, Void, new { identifierType = "POLICY", number = "POL000000004", reason = "issued in error" });
        voided.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await JsonAsync(voided))["number"]!["sequence"]!.GetValue<string>().ShouldBe("4");

        using var again = await SendAsync(client, HttpMethod.Post, Void, new { identifierType = "POLICY", number = "POL000000004", reason = "twice" });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await JsonAsync(again))["code"]!.GetValue<string>().ShouldBe("PLT-ERR-NUMBER-ALREADY-VOIDED");

        using var notIssued = await SendAsync(client, HttpMethod.Post, Void, new { identifierType = "POLICY", number = "POL000000099", reason = "never issued" });
        notIssued.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(notIssued))["code"]!.GetValue<string>().ShouldBe("PLT-ERR-NUMBER-NOT-ISSUED");

        using var badFormat = await SendAsync(client, HttpMethod.Post, Void, new { identifierType = "POLICY", number = "X-4", reason = "bad" });
        (await JsonAsync(badFormat))["code"]!.GetValue<string>().ShouldBe("PLT-ERR-NUMBER-FORMAT");

        using var noReason = await SendAsync(client, HttpMethod.Post, Void, new { identifierType = "POLICY", number = "POL000000005", reason = " " });
        noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await NumberAsync(client, "POLICY")).ShouldBe("POL000000007");
        (await ScalarAsync<long>("SELECT count(*) FROM plt.number_void")).ShouldBe(1);
    }

    [Fact]
    public async Task A_series_that_allows_gaps_cannot_void_and_an_unknown_series_fails_closed()
    {
        using var client = NewClient(out var factory, out var cleanup);
        await using var _ = factory;
        using var __ = cleanup;

        var number = await NumberAsync(client, "PARTY");
        using var voided = await SendAsync(client, HttpMethod.Post, Void, new { identifierType = "PARTY", number, reason = "no" });
        voided.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(voided))["code"]!.GetValue<string>().ShouldBe("PLT-ERR-NUMBER-VOID-NOT-ALLOWED");

        using var unknown = await SendAsync(client, HttpMethod.Post, Next, new { identifierType = "NO_SUCH_SERIES" });
        unknown.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        (await JsonAsync(unknown))["code"]!.GetValue<string>().ShouldBe("PLT-ERR-NUMBERING-SCHEME-UNKNOWN");
    }

    [Fact]
    public async Task Legacy_numbers_are_registered_as_used_so_the_series_continues_after_them()
    {
        using var client = NewClient(out var factory, out var cleanup);
        await using var _ = factory;
        using var __ = cleanup;

        using var legacy = await SendAsync(
            client, HttpMethod.Post, $"{Reserve}?validAt=2026-03-01",
            new { identifierType = "RECEIPT", legacyNumbers = new[] { "RCP202600000010", "RCP202600000012", "RCP202600000011" } });
        legacy.StatusCode.ShouldBe(HttpStatusCode.OK);
        var reservation = (await JsonAsync(legacy))["reservation"]!;
        reservation["kind"]!.GetValue<string>().ShouldBe("Legacy");
        reservation["seriesId"]!.GetValue<string>().ShouldBe("2026");
        reservation["count"]!.GetValue<int>().ShouldBe(3);

        (await NumberAsync(client, "RECEIPT", "2026-06-01")).ShouldBe("RCP202600000013");
        (await NumberAsync(client, "RECEIPT", "2027-01-05")).ShouldBe("RCP202700000001");

        using var behind = await SendAsync(client, HttpMethod.Post, $"{Reserve}?validAt=2026-03-01", new { identifierType = "RECEIPT", legacyNumbers = new[] { "RCP202600000011" } });
        behind.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(behind))["code"]!.GetValue<string>().ShouldBe("PLT-ERR-NUMBER-IN-USE");

        using var malformed = await SendAsync(client, HttpMethod.Post, Reserve, new { identifierType = "RECEIPT", legacyNumbers = new[] { "OLD-77" } });
        (await JsonAsync(malformed))["code"]!.GetValue<string>().ShouldBe("PLT-ERR-NUMBER-FORMAT");

        using var both = await SendAsync(client, HttpMethod.Post, Reserve, new { identifierType = "RECEIPT", count = 2, legacyNumbers = new[] { "RCP202600000020" } });
        both.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Numbering_operations_need_the_administrator_role()
    {
        using var client = NewClient(out var factory, out var cleanup);
        await using var _ = factory;
        using var __ = cleanup;

        using var response = await SendAsync(client, HttpMethod.Post, Next, new { identifierType = "POLICY" }, roles: "Staff.Underwriter");
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var anonymous = await SendAsync(client, HttpMethod.Post, Reserve, new { identifierType = "POLICY", count = 1 }, roles: null);
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---- time ----

    [Fact]
    public async Task Time_now_returns_the_platform_instant_to_any_signed_in_staff_member()
    {
        using var client = NewClient(out var factory, out var cleanup);
        await using var _ = factory;
        using var __ = cleanup;

        using var response = await SendAsync(client, HttpMethod.Get, "/api/plt/v1/time/now", roles: "Staff.Underwriter");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await JsonAsync(response);
        DateTimeOffset.Parse(body["instant"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture)
            .ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));
        body["offset"]!.GetValue<string>().ShouldBe("PT0S");
        body["shifted"]!.GetValue<bool>().ShouldBeFalse();

        using var anonymous = await SendAsync(client, HttpMethod.Get, "/api/plt/v1/time/now", roles: null);
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---- jobs ----

    [Fact]
    public async Task An_unauthorised_caller_cannot_run_a_job()
    {
        using var client = NewClient(out var factory, out var cleanup);
        await using var _ = factory;
        using var __ = cleanup;

        using var response = await SendAsync(client, HttpMethod.Post, Run, new { jobCode = "plt.audit.verify" }, roles: "Staff.Underwriter");
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ScalarAsync<long>("SELECT count(*) FROM plt.job_run")).ShouldBe(0);
    }

    [Fact]
    public async Task A_job_runs_through_the_scheduler_and_its_outcome_is_in_the_history()
    {
        using var client = NewClient(out var factory, out var cleanup);
        await using var _ = factory;
        using var __ = cleanup;

        using var run = await SendAsync(client, HttpMethod.Post, Run, new { jobCode = "plt.audit.verify" });
        run.StatusCode.ShouldBe(HttpStatusCode.OK);
        var runId = (await JsonAsync(run))["runId"]!.GetValue<string>();

        using var failing = await SendAsync(client, HttpMethod.Post, Run, new { jobCode = FailingJob.JobCode });
        failing.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var unknown = await SendAsync(client, HttpMethod.Post, Run, new { jobCode = "no.such.job" });
        unknown.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(unknown))["code"]!.GetValue<string>().ShouldBe("PLT-ERR-NOT-RUNNABLE");

        using var history = await SendAsync(client, HttpMethod.Get, History);
        history.StatusCode.ShouldBe(HttpStatusCode.OK);
        var items = (await JsonAsync(history))["items"]!.AsArray();
        items.Count.ShouldBe(2);
        var ok = items.Single(i => i!["runId"]!.GetValue<string>() == runId)!;
        ok["status"]!.GetValue<string>().ShouldBe("Succeeded");
        ok["trigger"]!.GetValue<string>().ShouldBe("Manual");
        ok["requestedBy"]!.GetValue<string>().ShouldBe("ops-admin");
        var failed = items.Single(i => i!["jobCode"]!.GetValue<string>() == FailingJob.JobCode)!;
        failed["status"]!.GetValue<string>().ShouldBe("Failed");
        failed["error"]!.GetValue<string>().ShouldContain("job failed on purpose");

        using var onlyFailed = await SendAsync(client, HttpMethod.Get, $"{History}?status=Failed");
        (await JsonAsync(onlyFailed))["items"]!.AsArray().Count.ShouldBe(1);
        using var badStatus = await SendAsync(client, HttpMethod.Get, $"{History}?status=Weird");
        badStatus.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_job_that_is_already_running_is_not_started_twice()
    {
        await database.ExecuteAsSuperuserAsync(
            "INSERT INTO plt.job_run (run_id, job_code, trigger, status, requested_by, queued_at, started_at) VALUES (gen_random_uuid(), 'plt.audit.verify', 'Manual', 'Running', 'x', now(), now())",
            CancellationToken.None);
        using var client = NewClient(out var factory, out var cleanup);
        await using var _ = factory;
        using var __ = cleanup;

        using var response = await SendAsync(client, HttpMethod.Post, Run, new { jobCode = "plt.audit.verify" });
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(response))["code"]!.GetValue<string>().ShouldBe("PLT-ERR-NOT-RUNNABLE");
    }

    [Fact]
    public async Task Schedule_sets_the_recurring_job_and_stop_removes_it_and_cancels_queued_runs()
    {
        using var client = NewClient(out var factory, out var cleanup);
        await using var _ = factory;
        using var __ = cleanup;

        using var bad = await SendAsync(client, HttpMethod.Post, Schedule, new { jobCode = "plt.audit.verify", cron = "every day" });
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var scheduled = await SendAsync(client, HttpMethod.Post, Schedule, new { jobCode = "plt.audit.verify", cron = "30 3 * * *" });
        scheduled.StatusCode.ShouldBe(HttpStatusCode.OK);
        _scheduled["plt.audit.verify"].ShouldBe("30 3 * * *");
        (await ScalarAsync<bool>("SELECT enabled FROM plt.job_schedule WHERE job_code = 'plt.audit.verify'")).ShouldBeTrue();

        await database.ExecuteAsSuperuserAsync(
            "INSERT INTO plt.job_run (run_id, job_code, trigger, status, requested_by, queued_at, scheduler_job_id) VALUES (gen_random_uuid(), 'plt.audit.verify', 'Manual', 'Queued', 'x', now(), 'hf-1')",
            CancellationToken.None);
        using var stop = await SendAsync(client, HttpMethod.Post, Stop, new { jobCode = "plt.audit.verify" });
        stop.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await JsonAsync(stop);
        body["unscheduled"]!.GetValue<bool>().ShouldBeTrue();
        body["cancelledRuns"]!.GetValue<int>().ShouldBe(1);
        _unscheduled.ShouldContain("plt.audit.verify");
        (await ScalarAsync<bool>("SELECT enabled FROM plt.job_schedule WHERE job_code = 'plt.audit.verify'")).ShouldBeFalse();
        (await ScalarAsync<string>("SELECT status FROM plt.job_run WHERE job_code = 'plt.audit.verify'")).ShouldBe("Cancelled");

        using var unknown = await SendAsync(client, HttpMethod.Post, Stop, new { jobCode = "no.such.job" });
        unknown.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    // ---- expressions ----

    [Fact]
    public async Task Check_reports_the_type_of_a_valid_expression_and_the_diagnostics_of_an_invalid_one()
    {
        using var client = NewClient(out var factory, out var cleanup);
        await using var _ = factory;
        using var __ = cleanup;

        using var valid = await SendAsync(
            client, HttpMethod.Post, "/api/plt/v1/expressions/check",
            new { expression = "premium * 0.15", declaredTypes = new Dictionary<string, string> { ["premium"] = "decimal" } });
        valid.StatusCode.ShouldBe(HttpStatusCode.OK);
        var result = (await JsonAsync(valid))["typeCheckResult"]!;
        result["valid"]!.GetValue<bool>().ShouldBeTrue();
        result["resultType"]!.GetValue<string>().ShouldBe("decimal");
        result["contentHash"]!.GetValue<string>().Length.ShouldBe(64);

        using var invalid = await SendAsync(client, HttpMethod.Post, "/api/plt/v1/expressions/check", new { expression = "premium + missing" });
        invalid.StatusCode.ShouldBe(HttpStatusCode.OK);
        var bad = (await JsonAsync(invalid))["typeCheckResult"]!;
        bad["valid"]!.GetValue<bool>().ShouldBeFalse();
        bad["errors"]![0]!["code"]!.GetValue<string>().ShouldStartWith("RULE-");

        using var unknownType = await SendAsync(
            client, HttpMethod.Post, "/api/plt/v1/expressions/check", new { expression = "x", declaredTypes = new Dictionary<string, string> { ["x"] = "float" } });
        unknownType.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Evaluate_computes_exact_decimals_and_refuses_bad_expressions_with_typed_errors()
    {
        using var client = NewClient(out var factory, out var cleanup);
        await using var _ = factory;
        using var __ = cleanup;
        const string Path = "/api/plt/v1/expressions/evaluate";
        var types = new Dictionary<string, string> { ["premium"] = "decimal", ["n"] = "int", ["tags"] = "list<string>" };

        using var ok = await SendAsync(
            client, HttpMethod.Post, Path,
            new { expression = "round(premium * 0.15, 2, \"HalfUp\")", declaredTypes = types, inputs = new { premium = 100.10m, n = 3, tags = new[] { "a" } } },
            roles: "Platform.DesignAuthority");
        ok.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await JsonAsync(ok))["value"]!.GetValue<decimal>().ShouldBe(15.02m);

        using var list = await SendAsync(
            client, HttpMethod.Post, Path, new { expression = "size(tags) + n", declaredTypes = types, inputs = new { premium = 1, n = 3, tags = new[] { "a", "b" } } });
        (await JsonAsync(list))["value"]!.GetValue<long>().ShouldBe(5);

        using var divide = await SendAsync(client, HttpMethod.Post, Path, new { expression = "n / 0", declaredTypes = types, inputs = new { premium = 1, n = 3, tags = Array.Empty<string>() } });
        divide.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(divide))["code"]!.GetValue<string>().ShouldBe("PLT-ERR-EXPRESSION-EVALUATION");

        using var typeError = await SendAsync(client, HttpMethod.Post, Path, new { expression = "n + \"x\"", declaredTypes = types, inputs = new { premium = 1, n = 3, tags = Array.Empty<string>() } });
        typeError.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(typeError))["code"]!.GetValue<string>().ShouldBe("PLT-ERR-EXPRESSION-TYPE");

        using var cost = await SendAsync(client, HttpMethod.Post, Path, new { expression = new string('1', 9000) });
        cost.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var missing = await SendAsync(client, HttpMethod.Post, Path, new { expression = "n", declaredTypes = types, inputs = new { premium = 1 } });
        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var denied = await SendAsync(client, HttpMethod.Post, Path, new { expression = "1" }, roles: "Staff.Underwriter");
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---- fakes ----

    /// <summary>Runs a queued run immediately and records schedules, so the tests need no Hangfire storage.</summary>
    private sealed class InlineJobScheduler(IServiceProvider root, ConcurrentDictionary<string, string> scheduled, ConcurrentBag<string> unscheduled) : IJobScheduler
    {
        public async Task<string> EnqueueAsync(Guid runId, CancellationToken cancellationToken)
        {
            await using var scope = root.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<JobRunner>().ExecuteAsync(runId, cancellationToken);
            return "inline-" + runId;
        }

        public Task ScheduleAsync(string jobCode, string cron, CancellationToken cancellationToken)
        {
            scheduled[jobCode] = cron;
            return Task.CompletedTask;
        }

        public Task UnscheduleAsync(string jobCode, CancellationToken cancellationToken)
        {
            unscheduled.Add(jobCode);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string schedulerJobId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FailingJob : IPlatformJob
    {
        public const string JobCode = "test.always-fails";

        public string Code => JobCode;

        public string Description => "Fails on purpose.";

        public string? DefaultCron => null;

        public Task RunAsync(IServiceProvider services, CancellationToken cancellationToken) => throw new InvalidOperationException("job failed on purpose");
    }
}
