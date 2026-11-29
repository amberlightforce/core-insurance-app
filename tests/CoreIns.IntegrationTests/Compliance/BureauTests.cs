using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Compliance.Bureau;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Compliance;

/// <summary>BO-CMP-08: motor bureau adapter (port with stub), manual file round trip, idempotent retransmit, reconcile, hand-over, fail closed without an adapter.</summary>
public sealed class BureauTests : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Admin = "Platform.Admin";
    private const string Bureaus = "/api/cmp/v1/bureaus";
    private const string Files = "/api/cmp/v1/bureau-manual-files";
    private readonly ApiHostFactory _factory;

    public BureauTests(PostgresFixture database)
    {
        _factory = new ApiHostFactory(database.AppConnectionString);
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private static string Plate() => "T" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    private IServiceProvider? _services;

    private HttpClient Client(IBureauAdapter? adapter)
    {
        var host = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IBureauAdapter>();
            if (adapter is not null)
            {
                s.AddSingleton(adapter);
            }
        }));
        var client = host.CreateClient();
        _services = host.Services;
        return client;
    }

    private async Task<Guid> SeedAsync(HttpClient client, string plate, string type = BureauFactTypes.Insured)
    {
        // The same DI container the client calls.
        _ = client;
        await using var scope = _services!.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<RequestContext>();
        context.Actor = ActorRef.Service("test-bureau");
        context.LegalEntity = LegalEntityCode.Parse("GR-TEST");
        context.Jurisdiction = Jurisdiction.Parse("GR");
        var engine = scope.ServiceProvider.GetRequiredService<BureauEngine>();
        var recorded = await engine.RecordFactAsync(
            new BureauFactInput(Guid.NewGuid(), Guid.NewGuid(), "POL-" + plate, " " + plate.ToLowerInvariant().Insert(2, "-"), type, new BusinessDate(2026, 1, 1), null, "evt-" + Guid.NewGuid()),
            TestContext.Current.CancellationToken);
        recorded.IsSuccess.ShouldBeTrue(recorded.Error?.Detail);
        return recorded.Value.FactId;
    }

    [Fact]
    public async Task REQ_CMP_002_manual_file_round_trip_acknowledges_accepted_facts_and_rejects_the_rest()
    {
        var adapter = new DownAdapter();
        using var client = Client(adapter);
        var a = Plate();
        var b = Plate();
        var fa = await SeedAsync(client, a);
        var fb = await SeedAsync(client, b);

        var (gen, generated) = await SendAsync(client, HttpMethod.Post, $"{Files}/generate", new { factIds = new[] { fa, fb } }, roles: Admin);
        gen.StatusCode.ShouldBe(HttpStatusCode.OK, generated?.ToJsonString());
        generated.Text("submission.legalStatus").ShouldBe("Unverified");
        generated.Text("submission.factCount").ShouldBe("2");
        generated.Text("submission.content").ShouldContain(a);
        var fileId = generated.Text("submission.fileId");

        var (st, status) = await SendAsync(client, HttpMethod.Get, $"{Bureaus}/status?plate={a}", roles: Admin);
        st.StatusCode.ShouldBe(HttpStatusCode.OK, status?.ToJsonString());
        status.Text("latestFact.status").ShouldBe("MANUAL_FILE");
        status.Text("acknowledgement").ShouldBe("null");

        var response = new
        {
            file = new
            {
                fileId,
                responses = new object[]
                {
                    new { factId = fa, outcome = "ACCEPTED", bureauRef = "B-1" },
                    new { factId = fb, outcome = "REJECTED", code = "BAD-PLATE" },
                },
            },
        };
        var (rec, recorded) = await SendAsync(client, HttpMethod.Post, $"{Files}/record-response", response, roles: Admin);
        rec.StatusCode.ShouldBe(HttpStatusCode.OK, recorded?.ToJsonString());
        recorded.Text("submission.status").ShouldBe("RESPONDED");
        recorded!["breaks"]!.AsArray().Any(x => x!["kind"]!.GetValue<string>() == "REJECTED").ShouldBeTrue();

        (_, status) = await SendAsync(client, HttpMethod.Get, $"{Bureaus}/status?plate={a}", roles: Admin);
        status.Text("latestFact.status").ShouldBe("ACKNOWLEDGED");
        status.Text("acknowledgement.bureauRef").ShouldBe("B-1");
        (_, status) = await SendAsync(client, HttpMethod.Get, $"{Bureaus}/status?plate={b}", roles: Admin);
        status.Text("latestFact.status").ShouldBe("REJECTED");
        status.Text("lag.legalStatus").ShouldBe("Unverified");
    }

    [Fact]
    public async Task REQ_CMP_002_retransmit_sends_pending_facts_once_and_a_second_call_is_a_no_op()
    {
        var adapter = new DownAdapter();
        using var client = Client(adapter);
        var fact = await SeedAsync(client, Plate());
        adapter.Down = false;
        var callsBefore = adapter.Calls;

        var (r1, first) = await SendAsync(client, HttpMethod.Post, $"{Bureaus}/retransmit", new { factIds = new[] { fact } }, roles: Admin);
        r1.StatusCode.ShouldBe(HttpStatusCode.OK, first?.ToJsonString());
        first.Text("submission.results.0.status").ShouldBe("ACKNOWLEDGED");
        adapter.Calls.ShouldBe(callsBefore + 1);

        var (r2, second) = await SendAsync(client, HttpMethod.Post, $"{Bureaus}/retransmit", new { factIds = new[] { fact } }, roles: Admin);
        r2.StatusCode.ShouldBe(HttpStatusCode.OK, second?.ToJsonString());
        second.Text("submission.results.0.outcome").ShouldBe("SKIPPED");
        adapter.Calls.ShouldBe(callsBefore + 1);
    }

    [Fact]
    public async Task REQ_CMP_002_reconcile_finds_vehicles_missing_at_the_bureau_and_missing_locally()
    {
        using var client = Client(new StubBureauAdapter());
        var local = Plate();
        var onlyLocal = Plate();
        var onlyBureau = Plate();
        await SeedAsync(client, local);
        await SeedAsync(client, onlyLocal);

        var body = new { file = new { periodStart = "2026-01-01", periodEnd = "2026-12-31" }, evidence = new { bureauPlates = new[] { local, onlyBureau } } };
        var (response, result) = await SendAsync(client, HttpMethod.Post, $"{Bureaus}/reconcile", body, roles: Admin);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, result?.ToJsonString());
        var breaks = result!["breaks"]!.AsArray().Select(x => (Kind: x!["kind"]!.GetValue<string>(), Plate: x["plate"]!.GetValue<string>())).ToList();
        breaks.ShouldContain((BureauBreakKinds.MissingAtBureau, onlyLocal));
        breaks.ShouldContain((BureauBreakKinds.MissingLocally, onlyBureau));
        breaks.ShouldNotContain(x => x.Plate == local);
    }

    [Fact]
    public async Task REQ_CMP_002_without_a_bureau_adapter_transmission_fails_closed_and_facts_stay_pending()
    {
        using var client = Client(null);
        var plate = Plate();
        var fact = await SeedAsync(client, plate);

        var (response, _) = await SendAsync(client, HttpMethod.Post, $"{Bureaus}/retransmit", new { factIds = new[] { fact } }, roles: Admin);
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var (_, status) = await SendAsync(client, HttpMethod.Get, $"{Bureaus}/status?plate={plate}", roles: Admin);
        status.Text("latestFact.status").ShouldBe("PENDING");
    }

    [Fact]
    public async Task REQ_CMP_002_handover_records_dates_with_the_shared_plate_normalisation_and_flags_duplicates()
    {
        using var client = Client(new StubBureauAdapter());
        var plate = Plate();
        var body = new { legacyRecords = new[] { new { vehicleRef = plate.Insert(1, " - "), handoverDate = "2025-12-31" } } };
        var (r1, first) = await SendAsync(client, HttpMethod.Post, $"{Bureaus}/handover", body, roles: Admin);
        r1.StatusCode.ShouldBe(HttpStatusCode.OK, first?.ToJsonString());
        first.Text("outcomes.0.outcome").ShouldBe("IMPORTED");
        first.Text("outcomes.0.vehicleRef").ShouldBe(plate);

        var (r2, second) = await SendAsync(client, HttpMethod.Post, $"{Bureaus}/handover", body, roles: Admin);
        r2.StatusCode.ShouldBe(HttpStatusCode.OK, second?.ToJsonString());
        second.Text("outcomes.0.outcome").ShouldBe("DUPLICATE");
    }

    private sealed class DownAdapter : IBureauAdapter
    {
        private readonly StubBureauAdapter _stub = new();

        public volatile bool Down = true;

        public int Calls => _stub.Calls;

        public Task<BureauReportResult> ReportAsync(BureauPolicyEvent policyEvent, string idempotencyKey, CancellationToken cancellationToken = default) =>
            Down ? throw new SpiException(new SpiError(SpiErrorCategory.Unavailable, "DOWN"), "bureau down") : _stub.ReportAsync(policyEvent, idempotencyKey, cancellationToken);

        public Task<IReadOnlyList<BureauDifference>> ReconcileAsync(DateOnly periodStart, DateOnly periodEnd, CancellationToken cancellationToken = default) =>
            _stub.ReconcileAsync(periodStart, periodEnd, cancellationToken);
    }
}
