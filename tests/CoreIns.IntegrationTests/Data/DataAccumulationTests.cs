using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Data.Commands;
using CoreIns.Modules.Data.Services;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Data;

/// <summary>BO-DAT-08: accumulation snapshot, footprint and trend over the conformed policy-term fact, by postcode area.</summary>
public sealed class DataAccumulationTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Admin = "Platform.Admin";
    private const string Entity = "GR-TEST";
    private readonly ApiHostFactory _factory = new(database.AppConnectionString);

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private static JsonObject Money(string amount) => new() { ["amount"] = amount, ["currency"] = "EUR" };

    private static EventEnvelope Envelope(ModuleCode producer, string eventType, string aggregateType, JsonObject payload, string occurred, string product) => new()
    {
        EventId = EventId.New(),
        EventType = EventTypeName.Parse(eventType),
        SchemaVersion = "1.0",
        Producer = producer,
        AggregateType = aggregateType,
        AggregateId = Guid.CreateVersion7().ToString(),
        AggregateSequence = 1,
        OccurredAt = Instant.Parse(occurred),
        RecordedAt = Instant.Parse(occurred),
        LegalEntity = LegalEntityCode.Parse(Entity),
        Jurisdiction = Jurisdiction.Parse("GR"),
        ConfigurationHash = ConfigurationHash.Parse(new string('a', 64)),
        BusinessKeys = BusinessKeys.Empty.With("policyId", Guid.NewGuid().ToString()).With("productCode", product),
        CorrelationId = CorrelationId.New(),
        Actor = ActorRef.User("user-1"),
        Origin = EventOrigin.Live,
        DataClassification = DataClassification.P0,
        Payload = payload,
    };

    private static EventEnvelope Issued(Guid term, string product, string area, string? sum, string issuedAt = "2026-10-01T00:00:00Z")
    {
        var payload = new JsonObject { ["termId"] = term, ["transactionId"] = Guid.NewGuid(), ["issuedAt"] = issuedAt, ["documentIds"] = new JsonArray() };
        if (area.Length > 0)
        {
            payload["riskPostcodeArea"] = area;
        }

        if (sum is not null)
        {
            payload["sumInsured"] = Money(sum);
        }

        return Envelope(ModuleCode.POL, "PolicyIssued", "Policy", payload, issuedAt, product);
    }

    private async Task IngestAsync(EventEnvelope envelope)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<EventIngestion>().IngestAsync(envelope, TestContext.Current.CancellationToken)).ShouldBe(IngestOutcome.Ingested);
    }

    private async Task<JsonNode?> GetAsync(string path, string roles = Admin, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var client = _factory.CreateClient();
        var (response, body) = await SendAsync(client, HttpMethod.Get, path, null, roles: roles);
        response.StatusCode.ShouldBe(expected, body?.ToJsonString());
        return body;
    }

    private static JsonNode? Row(JsonNode? body, string area) =>
        body!["aggregates"]!.AsArray().SingleOrDefault(r => r!["area"]!.GetValue<string>() == area);

    private static decimal Sum(JsonNode? row) => decimal.Parse(row!["sumInsured"]!.GetValue<string>(), CultureInfo.InvariantCulture);

    [Fact]
    public async Task Snapshot_groups_in_force_sums_by_area_and_follows_cancellation_and_change()
    {
        var product = $"HOME-{Guid.NewGuid():N}";
        var (a1, a2, a3, a4) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await IngestAsync(Issued(a1, product, "104", "100000.00"));
        await IngestAsync(Issued(a2, product, "104", "50000.00"));
        await IngestAsync(Issued(a3, product, "546", "70000.50"));
        await IngestAsync(Issued(a4, product, string.Empty, "1000.00")); // no location

        var now = await GetAsync($"/api/dat/v1/accumulation/snapshot?productCode={product}&validAt=2026-10-15");
        now!["aggregates"]!.AsArray().Count.ShouldBe(3);
        Row(now, "104")!["policies"]!.GetValue<int>().ShouldBe(2);
        Sum(Row(now, "104")).ShouldBe(150000m);
        Sum(Row(now, "546")).ShouldBe(70000.50m);
        Sum(Row(now, AccumulationReader.UnknownArea)).ShouldBe(1000m);
        Row(now, "546")!["currency"]!.GetValue<string>().ShouldBe("EUR");
        now["snapshotHash"]!.GetValue<string>().Length.ShouldBe(64);

        // A cancellation closes a term from its effective date; a change keeps the area and replaces the sum.
        await IngestAsync(Envelope(ModuleCode.POL, "PolicyCancelled", "Policy", new JsonObject
        {
            ["transactionId"] = Guid.NewGuid(), ["termId"] = a2, ["reason"] = "CUSTOMER", ["effectiveDate"] = "2026-11-01",
        }, "2026-10-20T00:00:00Z", product));
        await IngestAsync(Envelope(ModuleCode.POL, "PolicyChanged", "Policy", new JsonObject
        {
            ["transactionId"] = Guid.NewGuid(), ["termId"] = a1, ["kind"] = "CHANGE", ["effectiveDate"] = "2026-11-01", ["sumInsured"] = Money("120000.00"),
        }, "2026-10-20T00:00:00Z", product));

        var before = await GetAsync($"/api/dat/v1/accumulation/snapshot?productCode={product}&validAt=2026-10-31");
        Sum(Row(before, "104")).ShouldBe(150000m);
        var after = await GetAsync($"/api/dat/v1/accumulation/snapshot?productCode={product}&validAt=2026-11-15&area=10");
        after!["aggregates"]!.AsArray().Count.ShouldBe(1);
        Row(after, "104")!["policies"]!.GetValue<int>().ShouldBe(1);
        Sum(Row(after, "104")).ShouldBe(120000m);
        Row(after, "104")!["productCode"]!.GetValue<string>().ShouldBe(product);
    }

    [Fact]
    public async Task Footprint_covers_only_the_event_areas_and_reports_reserves_on_exposed_terms()
    {
        var product = $"HOME-{Guid.NewGuid():N}";
        var (inside, outside) = (Guid.NewGuid(), Guid.NewGuid());
        await IngestAsync(Issued(inside, product, "104", "200000.00"));
        await IngestAsync(Issued(outside, product, "546", "300000.00"));
        var claim = Guid.NewGuid();
        await IngestAsync(Envelope(ModuleCode.CLM, "ReserveChanged", "Claim", new JsonObject
        {
            ["claimId"] = claim, ["kind"] = "RESERVE", ["productCode"] = product, ["policyTermId"] = inside,
            ["delta"] = new JsonObject { ["transaction"] = Money("5000.00"), ["functional"] = Money("5000.00"), ["group"] = Money("5000.00") },
        }, "2026-10-10T00:00:00Z", product));
        await IngestAsync(Envelope(ModuleCode.CLM, "ReserveChanged", "Claim", new JsonObject
        {
            ["claimId"] = Guid.NewGuid(), ["kind"] = "RESERVE", ["productCode"] = product, ["policyTermId"] = outside,
            ["delta"] = new JsonObject { ["transaction"] = Money("9.00"), ["functional"] = Money("9.00"), ["group"] = Money("9.00") },
        }, "2026-10-10T00:00:00Z", product));

        var body = await GetAsync($"/api/dat/v1/accumulation/footprint?areas=104,999&productCode={product}&validAt=2026-10-15");
        body!["aggregates"]!.AsArray().Count.ShouldBe(1);
        Sum(Row(body, "104")).ShouldBe(200000m);
        body["claims"]!["reportedClaims"]!.GetValue<int>().ShouldBe(1);
        decimal.Parse(body["claims"]!["netReserve"]!.GetValue<string>(), CultureInfo.InvariantCulture).ShouldBe(5000m);
        body["areas"]!.AsArray().Count.ShouldBe(2);
    }

    [Fact]
    public async Task Trend_gives_month_end_snapshots()
    {
        var product = $"HOME-{Guid.NewGuid():N}";
        var term = Guid.NewGuid();
        await IngestAsync(Issued(term, product, "104", "10000.00", "2026-09-10T00:00:00Z"));
        await IngestAsync(Issued(Guid.NewGuid(), product, "104", "5000.00", "2026-10-10T00:00:00Z"));

        var body = await GetAsync($"/api/dat/v1/accumulation/trend?productCode={product}&from=2026-08&to=2026-10");
        var rows = body!["aggregates"]!.AsArray();
        rows.Count.ShouldBe(2); // August has no in-force term
        rows[0]!["month"]!.GetValue<string>().ShouldBe("2026-09");
        decimal.Parse(rows[0]!["sumInsured"]!.GetValue<string>(), CultureInfo.InvariantCulture).ShouldBe(10000m);
        rows[1]!["month"]!.GetValue<string>().ShouldBe("2026-10");
        decimal.Parse(rows[1]!["sumInsured"]!.GetValue<string>(), CultureInfo.InvariantCulture).ShouldBe(15000m);
        rows[1]!["policies"]!.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task Bad_input_is_refused_and_the_role_is_checked()
    {
        await GetAsync("/api/dat/v1/accumulation/snapshot?validAt=garbage", expected: HttpStatusCode.BadRequest);
        await GetAsync("/api/dat/v1/accumulation/snapshot?area=abc", expected: HttpStatusCode.BadRequest);
        await GetAsync("/api/dat/v1/accumulation/snapshot?knownAt=2999-01-01", expected: HttpStatusCode.BadRequest);
        await GetAsync("/api/dat/v1/accumulation/footprint", expected: HttpStatusCode.BadRequest);
        await GetAsync("/api/dat/v1/accumulation/footprint?areas=10%27;--", expected: HttpStatusCode.BadRequest);
        await GetAsync("/api/dat/v1/accumulation/trend?from=2020-01&to=2026-10", expected: HttpStatusCode.BadRequest);
        foreach (var path in new[] { "snapshot", "footprint?areas=104", "trend" })
        {
            await GetAsync($"/api/dat/v1/accumulation/{path}", roles: "Staff.Billing", expected: HttpStatusCode.Forbidden);
        }
    }
}
