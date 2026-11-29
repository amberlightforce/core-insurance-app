using System.Net;
using CoreIns.Modules.Product;
using CoreIns.Modules.Product.Commands;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Configuration;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;
using static CoreIns.IntegrationTests.Product.ProductApi;

namespace CoreIns.IntegrationTests.Product;

/// <summary>BO-PFC-06b: reference tables (effective-dated lookup, tenant scope) and legacy cross-references over HTTP.</summary>
public sealed class ReferenceTableTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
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

    private async Task<string> PublishAsync(string code, string version, string from, string? to, params (string Key, string Group)[] rows)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await PrepareAsync(scope.ServiceProvider);
        var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<PublishReferenceTable, string>>();
        var result = await handler.HandleAsync(
            new PublishReferenceTable("GR", code, version, BusinessDate.Parse(from), to is null ? null : BusinessDate.Parse(to),
                [.. rows.Select(r => new ReferenceTableRowInput(r.Key, new Dictionary<string, string> { ["group"] = r.Group }))]),
            TestContext.Current.CancellationToken);
        return result.IsSuccess ? result.Value : "ERR:" + result.Error.Code;
    }

    private static async Task PrepareAsync(IServiceProvider services)
    {
        var context = services.GetRequiredService<RequestContext>();
        context.Actor = ActorRef.Service("pfc-reference-test");
        context.LegalEntity = LegalEntityCode.Parse("GR-TEST");
        context.Jurisdiction = Jurisdiction.Parse("GR");
        context.Origin = EventOrigin.Live;
        context.ConfigurationHash = await services.GetRequiredService<IConfigurationResolver>().CurrentHashAsync(null, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task REQ_PFC_063_the_version_effective_on_the_date_is_returned_and_an_exact_version_label_wins()
    {
        const string code = "T-EFFECTIVE";
        (await PublishAsync(code, "1", "2025-01-01", "2026-01-01", ("TOYOTA", "A"))).ShouldBe(PublishReferenceTableHandler.Created);
        (await PublishAsync(code, "2", "2026-01-01", null, ("TOYOTA", "B"), ("BMW", "C"))).ShouldBe(PublishReferenceTableHandler.Created);

        var (v1, v1Body) = await GetAsync(_client, $"/api/pfc/v1/reference-tables/get?code={code}&validAt=2025-06-30");
        v1.StatusCode.ShouldBe(HttpStatusCode.OK, v1Body?.ToJsonString());
        v1Body.Text("version").ShouldBe("1");
        v1Body.Text("rows.0.values.group").ShouldBe("A");
        v1Body.Text("effectiveTo").ShouldBe("2026-01-01");
        v1Body.Text("hash").ShouldMatch("^[0-9a-f]{64}$");

        // The end date is exclusive: on 2026-01-01 version 2 is in force.
        var (v2, v2Body) = await GetAsync(_client, $"/api/pfc/v1/reference-tables/get?code={code}&validAt=2026-01-01");
        v2.StatusCode.ShouldBe(HttpStatusCode.OK);
        v2Body.Text("version").ShouldBe("2");
        v2Body!["rows"]!.AsArray().Count.ShouldBe(2);

        var (exact, exactBody) = await GetAsync(_client, $"/api/pfc/v1/reference-tables/get?code={code}&version=1&validAt=2030-01-01");
        exact.StatusCode.ShouldBe(HttpStatusCode.OK);
        exactBody.Text("version").ShouldBe("1");

        // Before the first version: unknown (422).
        var (early, earlyBody) = await GetAsync(_client, $"/api/pfc/v1/reference-tables/get?code={code}&validAt=2024-12-31");
        early.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);
        earlyBody.Text("code").ShouldBe("PFC-ERR-UNKNOWN-REFERENCE-TABLE");

        var (missing, _) = await GetAsync(_client, "/api/pfc/v1/reference-tables/get");
        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task a_published_version_is_write_once_the_same_content_is_a_no_op_and_other_content_conflicts()
    {
        (await PublishAsync("T-ONCE", "1", "2026-01-01", null, ("A", "1"))).ShouldBe(PublishReferenceTableHandler.Created);
        (await PublishAsync("T-ONCE", "1", "2026-01-01", null, ("A", "1"))).ShouldBe(PublishReferenceTableHandler.Unchanged);
        (await PublishAsync("T-ONCE", "1", "2026-01-01", null, ("A", "2"))).ShouldBe("ERR:PFC-ERR-VERSION-EXISTS");
    }

    [Fact]
    public async Task the_seeded_motor_make_table_is_readable_and_another_legal_entitys_table_is_unknown()
    {
        var rows = ProductSeeds.MotorMakeGroupRows();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await PrepareAsync(scope.ServiceProvider);
            var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<PublishReferenceTable, string>>();
            var result = await handler.HandleAsync(
                new PublishReferenceTable("GR", ProductSeeds.MotorMakeGroupsTableCode, "2026.1", BusinessDate.Parse("2026-01-01"), null, rows),
                TestContext.Current.CancellationToken);
            result.IsSuccess.ShouldBeTrue();
        }

        var path = $"/api/pfc/v1/reference-tables/get?code={ProductSeeds.MotorMakeGroupsTableCode}&validAt=2026-10-07";
        var (ok, body) = await GetAsync(_client, path);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["rows"]!.AsArray().Count.ShouldBe(rows.Count);

        await using (var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString))
        {
            await dataSource.CreateCommand($"UPDATE pfc.reference_table SET legal_entity_id = gen_random_uuid() WHERE table_code = '{ProductSeeds.MotorMakeGroupsTableCode}'")
                .ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var (other, otherBody) = await GetAsync(_client, path);
        other.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);
        otherBody.Text("code").ShouldBe("PFC-ERR-UNKNOWN-REFERENCE-TABLE");

        var (forbidden, _) = await GetAsync(_client, path, roles: "Staff.Claims");
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task REQ_PFC_241_a_legacy_code_maps_to_product_and_coverage_and_is_tenant_scoped()
    {
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await PrepareAsync(scope.ServiceProvider);
            var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<LoadLegacyXrefs, int>>();
            var first = await handler.HandleAsync(new LoadLegacyXrefs("GR", ProductSeeds.MotorLegacyXrefs()), TestContext.Current.CancellationToken);
            first.IsSuccess.ShouldBeTrue();
            var again = await handler.HandleAsync(new LoadLegacyXrefs("GR", ProductSeeds.MotorLegacyXrefs()), TestContext.Current.CancellationToken);
            again.Value.ShouldBe(0);
        }

        var (ok, body) = await GetAsync(_client, "/api/pfc/v1/legacy-xrefs/get?legacyScheme=LEGACY-POLICY-ADMIN&legacyCode=MTR01-TPL");
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("coreCodes.productCode").ShouldBe("MOTOR-GR");
        body.Text("coreCodes.coverageCode").ShouldBe("MTPL");

        var (unknown, unknownBody) = await GetAsync(_client, "/api/pfc/v1/legacy-xrefs/get?legacyScheme=LEGACY-POLICY-ADMIN&legacyCode=NOPE");
        unknown.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);
        unknownBody.Text("code").ShouldBe("PFC-ERR-UNKNOWN-XREF");

        var (bad, _) = await GetAsync(_client, "/api/pfc/v1/legacy-xrefs/get?legacyScheme=LEGACY-POLICY-ADMIN");
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        await using (var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString))
        {
            await dataSource.CreateCommand("UPDATE pfc.legacy_xref SET legal_entity_id = gen_random_uuid() WHERE legacy_code = 'MTR01'")
                .ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var (other, _) = await GetAsync(_client, "/api/pfc/v1/legacy-xrefs/get?legacyScheme=LEGACY-POLICY-ADMIN&legacyCode=MTR01");
        other.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);
    }
}
