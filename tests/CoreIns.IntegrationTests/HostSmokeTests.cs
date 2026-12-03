using System.Net;
using Npgsql;

namespace CoreIns.IntegrationTests;

/// <summary>The Host boots in api mode against a real, migrated PostgreSQL 17.</summary>
public sealed class HostSmokeTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Api_mode_is_ready_when_the_database_is_reachable()
    {
        await using var factory = new ApiHostFactory(database.AppConnectionString);
        using var client = factory.CreateClient();

        using var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken);
        using var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), TestContext.Current.CancellationToken);

        live.StatusCode.ShouldBe(HttpStatusCode.OK);
        ready.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Api_endpoints_require_authentication()
    {
        await using var factory = new ApiHostFactory(database.AppConnectionString);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/plt/v1/anything", UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_favicon_is_served_anonymously_like_the_static_app()
    {
        await using var factory = new ApiHostFactory(database.AppConnectionString);
        using var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.GetAsync(new Uri("/favicon.ico", UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldNotBe(HttpStatusCode.Unauthorized);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.ToString().ShouldBe("/favicon.svg");
    }

    [Fact]
    public async Task Problem_type_pages_are_served_anonymously()
    {
        await using var factory = new ApiHostFactory(database.AppConnectionString);
        using var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/problems/POL-ERR-IDEMPOTENCY-MISMATCH", UriKind.Relative));
        request.Headers.AcceptLanguage.ParseAdd("en");

        using var page = await client.SendAsync(request, ct);
        using var unknown = await client.GetAsync(new Uri("/problems/POL-ERR-NO-SUCH-PROBLEM", UriKind.Relative), ct);

        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        page.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
        var html = await page.Content.ReadAsStringAsync(ct);
        html.ShouldContain("The Idempotency-Key was already used with a different request");
        html.ShouldContain("Το Idempotency-Key χρησιμοποιήθηκε ήδη με διαφορετικό αίτημα");
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Platform_tables_are_migrated_with_least_privilege_for_the_app_role()
    {
        await using var dataSource = NpgsqlDataSource.Create(database.AppConnectionString);
        var ct = TestContext.Current.CancellationToken;

        async Task<bool> Can(string table, string privilege)
        {
            await using var command = dataSource.CreateCommand($"SELECT has_table_privilege('app', 'plt.{table}', '{privilege}')");
            return (bool)(await command.ExecuteScalarAsync(ct))!;
        }

        (await Can("audit_event", "INSERT")).ShouldBeTrue();
        (await Can("audit_event", "SELECT")).ShouldBeTrue();
        (await Can("audit_event", "UPDATE")).ShouldBeFalse();
        (await Can("audit_event", "DELETE")).ShouldBeFalse();
        (await Can("audit_event", "TRUNCATE")).ShouldBeFalse();
        (await Can("audit_chain_head", "SELECT")).ShouldBeTrue();
        (await Can("audit_chain_head", "UPDATE")).ShouldBeFalse();
        (await Can("audit_chain_head", "INSERT")).ShouldBeFalse();
        (await Can("audit_chain_head", "DELETE")).ShouldBeFalse();
        (await Can("outbox_message", "UPDATE")).ShouldBeTrue();
        (await Can("idempotency_record", "DELETE")).ShouldBeTrue();
        (await Can("__ef_migrations_history", "SELECT")).ShouldBeFalse();

        // The platform schema grows with every module that stores platform state, so a fixed table count goes stale; what must hold
        // is that no plt table is ever truncatable by the app role, and the original tables still exist.
        await using var history = dataSource.CreateCommand("SELECT count(*) FROM pg_tables WHERE schemaname = 'plt'");
        ((long)(await history.ExecuteScalarAsync(ct))!).ShouldBeGreaterThanOrEqualTo(17); // 9 of F-1b + number_series and data_key (SL-0) + approval_request (SL2-PLT) + dev_clock (SL3-PLT-SUPPORT) + 4 more
        await using var truncatable = dataSource.CreateCommand("SELECT string_agg(c.relname, ', ') FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'plt' AND c.relkind IN ('r', 'p') AND has_table_privilege('app', c.oid, 'TRUNCATE')");
        (await truncatable.ExecuteScalarAsync(ct)).ShouldBe(DBNull.Value, "the app role must not be able to TRUNCATE any plt table");
        (await Can("approval_request", "UPDATE")).ShouldBeTrue();
        (await Can("approval_request", "DELETE")).ShouldBeFalse();
        (await Can("dev_clock", "UPDATE")).ShouldBeTrue();
        (await Can("dev_clock", "DELETE")).ShouldBeFalse();
        (await Can("dev_clock", "INSERT")).ShouldBeFalse();
    }

    [Fact]
    public async Task Database_has_the_required_extensions_and_module_schemas()
    {
        await using var dataSource = NpgsqlDataSource.Create(database.AppConnectionString);
        var ct = TestContext.Current.CancellationToken;

        var extensions = new List<string>();
        await using (var command = dataSource.CreateCommand("SELECT extname FROM pg_extension"))
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                extensions.Add(reader.GetString(0));
            }
        }

        foreach (var required in new[] { "pg_trgm", "unaccent", "pgcrypto", "btree_gist", "pg_stat_statements" })
        {
            extensions.ShouldContain(required);
        }

        var schemas = new List<string>();
        await using (var command = dataSource.CreateCommand("SELECT nspname FROM pg_namespace"))
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                schemas.Add(reader.GetString(0));
            }
        }

        foreach (var required in new[] { "plt", "pty", "pfc", "rat", "uw", "pol", "bil", "clm", "ri", "fin", "doc", "cmp", "chn", "wrk", "dat", "rpt_raw", "rpt_conformed", "rpt_mart", "mig", "mkt", "hangfire" })
        {
            schemas.ShouldContain(required);
        }
    }
}
