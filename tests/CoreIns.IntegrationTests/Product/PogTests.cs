using System.Net;
using CoreIns.Modules.Product;
using CoreIns.Modules.Product.Commands;
using CoreIns.Modules.Product.Persistence;
using CoreIns.Modules.Product.Queries;
using CoreIns.Modules.Product.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Configuration;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;
using static CoreIns.IntegrationTests.Product.ProductApi;

namespace CoreIns.IntegrationTests.Product;

/// <summary>BO-PFC-06a: POG record (get, patch, review, test), overdue review alert and regulatory mappings over HTTP on a real PostgreSQL.</summary>
public sealed class PogTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Maintainer = "Platform.ReleaseManager";
    private const string Today = "2026-10-09";

    private ApiHostFactory _factory = null!;
    private HttpClient _client = null!;
    private ShiftableClock _clock = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _factory = new ApiHostFactory(database.AppConnectionString, settings: new Dictionary<string, string?> { [ClockConfiguration.ModeKey] = "Shiftable" });
        _client = _factory.CreateClient();
        _clock = (ShiftableClock)_factory.Services.GetRequiredService<IClock>();
        _clock.Freeze(Instant.Parse(Today + "T09:00:00Z"));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private static async Task PrepareAsync(IServiceProvider services)
    {
        var context = services.GetRequiredService<RequestContext>();
        context.Actor = ActorRef.Service("pfc-pog-test");
        context.LegalEntity = LegalEntityCode.Parse("GR-TEST");
        context.Jurisdiction = Jurisdiction.Parse("GR");
        context.Origin = EventOrigin.Live;
        context.ConfigurationHash = await services.GetRequiredService<IConfigurationResolver>().CurrentHashAsync(null, Ct);
    }

    /// <summary>Imports a product with a unique code and loads its POG (DRAFT); returns the code, the artefact hash and the POG id.</summary>
    private async Task<(string Code, string Hash, string PogId)> SetUpAsync(string code)
    {
        var (created, body) = await ImportAsync(_client, Seed(code));
        created.StatusCode.ShouldBe(HttpStatusCode.Created, body?.ToJsonString());
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await PrepareAsync(scope.ServiceProvider);
            var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<LoadPog, string>>();
            (await handler.HandleAsync(new LoadPog(ProductSeeds.MotorPog() with { ProductCode = code }), Ct)).Value.ShouldBe(LoadPogHandler.Created);
            (await handler.HandleAsync(new LoadPog(ProductSeeds.MotorPog() with { ProductCode = code }), Ct)).Value.ShouldBe(LoadPogHandler.Unchanged);
        }

        var (_, pog) = await GetAsync(_client, $"/api/pfc/v1/pogs/get?product={code}");
        return (code, body.Text("artefactHash"), pog.Text("pog.pogId"));
    }

    private Task<(HttpResponseMessage Response, System.Text.Json.Nodes.JsonNode? Body)> Call(HttpMethod method, string path, object body, string roles = Maintainer) =>
        SendAsync(_client, method, path, body, roles);

    [Fact]
    public async Task REQ_PFC_007_the_pog_is_readable_patchable_and_guarded_by_the_record_version()
    {
        var (code, _, pogId) = await SetUpAsync("POG-T1");

        var (ok, body) = await GetAsync(_client, $"/api/pfc/v1/pogs/get?product={code}");
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("pog.status").ShouldBe("DRAFT");
        body.Text("pog.recordVersion").ShouldBe("1");
        body.Text("pog.nextReviewDue").ShouldBe("2027-10-09");
        body.Text("pog.reviewStatus").ShouldBe("CURRENT");
        body.Text("testingSummary.total").ShouldBe("0");
        body!["distributorPack"].ShouldBeNull();

        var (pack, packBody) = await GetAsync(_client, $"/api/pfc/v1/pogs/get?product={code}&includeDistributorPack=true");
        pack.StatusCode.ShouldBe(HttpStatusCode.OK);
        packBody.Text("distributorPack.reviewStatus").ShouldBe("CURRENT");
        packBody!["distributorPack"]!["targetMarket"]!["summary"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();

        var (activated, activatedBody) = await Call(HttpMethod.Patch, $"/api/pfc/v1/pogs/{pogId}",
            new { recordVersion = 1, status = "ACTIVE", distributionStrategy = "Direct online and brokers only.", reviewCadenceMonths = 6 });
        activated.StatusCode.ShouldBe(HttpStatusCode.OK, activatedBody?.ToJsonString());
        activatedBody.Text("record.status").ShouldBe("ACTIVE");
        activatedBody.Text("record.recordVersion").ShouldBe("2");
        activatedBody.Text("record.nextReviewDue").ShouldBe("2027-04-09");

        // A stale record version is a 409, never a silent overwrite.
        var (stale, staleBody) = await Call(HttpMethod.Patch, $"/api/pfc/v1/pogs/{pogId}", new { recordVersion = 1, distributionStrategy = "Other" });
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        staleBody.Text("code").ShouldBe("PFC-ERR-STALE");

        var (invalid, _) = await Call(HttpMethod.Patch, $"/api/pfc/v1/pogs/{pogId}", new { recordVersion = 2, reviewCadenceMonths = 0 });
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Reading staff cannot maintain the POG.
        var (forbidden, _) = await Call(HttpMethod.Patch, $"/api/pfc/v1/pogs/{pogId}", new { recordVersion = 2, distributionStrategy = "Other" }, Underwriter);
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (unknown, unknownBody) = await Call(HttpMethod.Patch, $"/api/pfc/v1/pogs/{Guid.NewGuid()}", new { recordVersion = 1, distributionStrategy = "Other" });
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        unknownBody.Text("code").ShouldBe("PFC-ERR-UNKNOWN-POG");

        var (noPog, noPogBody) = await GetAsync(_client, "/api/pfc/v1/pogs/get?product=NO-SUCH-PRODUCT");
        noPog.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);
        noPogBody.Text("code").ShouldBe("PFC-ERR-UNKNOWN-PRODUCT");
    }

    [Fact]
    public async Task REQ_PFC_007_reviews_and_tests_are_recorded_and_move_the_review_date()
    {
        var (code, _, pogId) = await SetUpAsync("POG-T2");
        (await Call(HttpMethod.Patch, $"/api/pfc/v1/pogs/{pogId}", new { recordVersion = 1, status = "ACTIVE" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (passed, passedBody) = await Call(HttpMethod.Post, "/api/pfc/v1/pogs/record-test", new { pogId, testedOn = "2026-10-08", scenario = "Mystery shopping, direct channel", result = "PASS" });
        passed.StatusCode.ShouldBe(HttpStatusCode.OK, passedBody?.ToJsonString());
        passedBody.Text("testingSummary.total").ShouldBe("1");
        var (failed, failedBody) = await Call(HttpMethod.Post, "/api/pfc/v1/pogs/record-test", new { pogId, testedOn = Today, scenario = "Complaint sample", result = "FAIL", notes = "Wording unclear" });
        failed.StatusCode.ShouldBe(HttpStatusCode.OK);
        failedBody.Text("testingSummary.failed").ShouldBe("1");
        failedBody.Text("testingSummary.lastTestedOn").ShouldBe(Today);

        var (futureTest, _) = await Call(HttpMethod.Post, "/api/pfc/v1/pogs/record-test", new { pogId, testedOn = "2026-10-10", scenario = "Future", result = "PASS" });
        futureTest.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var (futureReview, _) = await Call(HttpMethod.Post, "/api/pfc/v1/pogs/record-review", new { pogId, recordVersion = 2, reviewedOn = "2026-10-10", outcome = "CONFIRMED", notes = "x" });
        futureReview.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var (confirmed, confirmedBody) = await Call(HttpMethod.Post, "/api/pfc/v1/pogs/record-review", new { pogId, recordVersion = 2, reviewedOn = Today, outcome = "CONFIRMED", notes = "Annual review, no change." });
        confirmed.StatusCode.ShouldBe(HttpStatusCode.OK, confirmedBody?.ToJsonString());
        confirmedBody.Text("record.lastReviewedOn").ShouldBe(Today);
        confirmedBody.Text("record.nextReviewDue").ShouldBe("2027-10-09");
        confirmedBody.Text("record.status").ShouldBe("ACTIVE");

        var (staleReview, staleBody) = await Call(HttpMethod.Post, "/api/pfc/v1/pogs/record-review", new { pogId, recordVersion = 2, reviewedOn = Today, outcome = "CONFIRMED", notes = "again" });
        staleReview.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        staleBody.Text("code").ShouldBe("PFC-ERR-STALE");

        // Changes required: the POG goes back to DRAFT (fail closed) and the due date does not move.
        var (changes, changesBody) = await Call(HttpMethod.Post, "/api/pfc/v1/pogs/record-review", new { pogId, recordVersion = 3, reviewedOn = Today, outcome = "CHANGES_REQUIRED", notes = "Negative market needs rework." });
        changes.StatusCode.ShouldBe(HttpStatusCode.OK);
        changesBody.Text("record.status").ShouldBe("DRAFT");
        changesBody.Text("record.nextReviewDue").ShouldBe("2027-10-09");

        (await ScalarAsync<long>($"SELECT count(*) FROM pfc.pog_review r JOIN pfc.pog p ON p.pog_id = r.pog_id JOIN pfc.product x ON x.product_id = p.product_id WHERE x.code = '{code}'")).ShouldBe(2);

        var (retired, _) = await Call(HttpMethod.Patch, $"/api/pfc/v1/pogs/{pogId}", new { recordVersion = 4, status = "RETIRED" });
        retired.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (after, afterBody) = await Call(HttpMethod.Patch, $"/api/pfc/v1/pogs/{pogId}", new { recordVersion = 5, status = "ACTIVE" });
        after.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        afterBody.Text("code").ShouldBe("PFC-ERR-POG-STATE");
    }

    [Fact]
    public async Task an_overdue_active_pog_raises_one_alert_per_due_date_and_a_draft_pog_raises_none()
    {
        var (activeCode, _, activeId) = await SetUpAsync("POG-T3A");
        var (draftCode, _, _) = await SetUpAsync("POG-T3B");
        (await Call(HttpMethod.Patch, $"/api/pfc/v1/pogs/{activeId}", new { recordVersion = 1, status = "ACTIVE", reviewCadenceMonths = 1 })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var runner = _factory.Services.GetRequiredService<ReleaseSweepRunner>();
        await runner.RunAsync(Ct);
        (await ScalarAsync<long>("SELECT count(*) FROM plt.outbox_message WHERE event_type = 'ProductRegulatoryAlertRaised' AND payload->>'productCode' = 'POG-T3A'")).ShouldBe(0);

        // The next review date was 2026-11-09; a week later the review is overdue.
        _clock.Freeze(Instant.Parse("2026-11-16T09:00:00Z"));
        var (overdue, overdueBody) = await GetAsync(_client, $"/api/pfc/v1/pogs/get?product={activeCode}");
        overdue.StatusCode.ShouldBe(HttpStatusCode.OK);
        overdueBody.Text("pog.reviewStatus").ShouldBe("OVERDUE");

        await runner.RunAsync(Ct);
        await runner.RunAsync(Ct);
        (await ScalarAsync<long>("SELECT count(*) FROM plt.outbox_message WHERE event_type = 'ProductRegulatoryAlertRaised' AND payload->>'productCode' = 'POG-T3A'")).ShouldBe(1);
        (await ScalarAsync<string>("SELECT payload->>'effectiveDate' || '/' || (payload->>'keyOrCodeList') || '/' || (payload->>'violationCount') FROM plt.outbox_message WHERE event_type = 'ProductRegulatoryAlertRaised' AND payload->>'productCode' = 'POG-T3A'"))
            .ShouldBe("2026-11-09/POG-REVIEW/1");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.outbox_message WHERE event_type = 'ProductRegulatoryAlertRaised' AND payload->>'productCode' = '{draftCode}'")).ShouldBe(0);
    }

    [Fact]
    public async Task REQ_PFC_005_regulatory_codes_are_listed_per_coverage_and_unsettled_ones_are_refused_in_production()
    {
        const string code = "POG-T4";
        var (_, hash, _) = await SetUpAsync(code);
        IReadOnlyList<RegulatoryMappingInput> items =
        [
            .. ProductSeeds.MotorRegulatoryMappings().Select(m => m with { ProductCode = code }),
            new(code, "MTPL", "LOCAL_LEVY", "LEVY_CLASS", "1", "L1", "Settled"),
        ];
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await PrepareAsync(scope.ServiceProvider);
            var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<LoadRegulatoryMappings, int>>();
            (await handler.HandleAsync(new LoadRegulatoryMappings("GR", items), Ct)).Value.ShouldBe(3);
            (await handler.HandleAsync(new LoadRegulatoryMappings("GR", items), Ct)).Value.ShouldBe(0);
        }

        var (ok, body) = await GetAsync(_client, $"/api/pfc/v1/regulatory-mappings/{hash}");
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("productCode").ShouldBe(code);
        body!["codesListVersions"]!.AsArray().Count.ShouldBe(3);
        body.Text("codesListVersions.0.coverage").ShouldBe("MTPL");

        var (own, ownBody) = await GetAsync(_client, $"/api/pfc/v1/regulatory-mappings/{hash}?coverage=OWN_DAMAGE&regime=SOLVENCY_II&taxonomyVersion=2026.1");
        own.StatusCode.ShouldBe(HttpStatusCode.OK);
        ownBody!["codesListVersions"]!.AsArray().Count.ShouldBe(1);
        ownBody.Text("codesListVersions.0.code").ShouldBe("5");
        ownBody.Text("codesListVersions.0.legalStatus").ShouldBe("Unverified");

        var (unknown, unknownBody) = await GetAsync(_client, "/api/pfc/v1/regulatory-mappings/" + new string('a', 64));
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        unknownBody.Text("code").ShouldBe("PFC-ERR-UNKNOWN-HASH");

        // Production serves only Settled rows (PITFALLS 36): the unverified rows make the whole answer a refusal; a Settled-only selection passes.
        await using var production = _factory.Services.CreateAsyncScope();
        await PrepareAsync(production.ServiceProvider);
        var queries = new PogQueries(
            production.ServiceProvider.GetRequiredService<ProductDbContext>(), production.ServiceProvider.GetRequiredService<RequestContext>(),
            production.ServiceProvider.GetRequiredService<ILegalEntityDirectory>(), _clock, new FakeEnvironment(Environments.Production));
        var refused = await queries.GetMappingAsync(hash, null, null, null, Ct);
        refused.IsFailure.ShouldBeTrue();
        refused.Error.Code.ToString().ShouldBe("PFC-ERR-REGULATORY-UNSETTLED");
        var settled = await queries.GetMappingAsync(hash, "MTPL", "LOCAL_LEVY", null, Ct);
        settled.IsSuccess.ShouldBeTrue();
        settled.Value.CodesListVersions.Count.ShouldBe(1);
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        return (T)(await dataSource.CreateCommand(sql).ExecuteScalarAsync(Ct))!;
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "CoreIns.Host";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
