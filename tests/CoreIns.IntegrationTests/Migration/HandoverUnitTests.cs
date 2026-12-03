using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Modules.Migration.Persistence;
using CoreIns.Modules.Migration.Services.Handover;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace CoreIns.IntegrationTests.Migration;

/// <summary>
/// BO-MIG-14: bureau and fiscal hand-over units. A unit is registered for a wave, handed over in a CSV file without personal data and confirmed once with
/// evidence; a wave cannot close while one of its units is not confirmed; the legal values are Unverified so Production refuses hand-off and confirmation.
/// Nothing is transmitted to any external service. All data is synthetic.
/// </summary>
public sealed class HandoverUnitTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Manager = "Platform.Admin,Staff.MigrationManager";
    private readonly HandoverImporter _importer = new();
    private ApiHostFactory? _root;
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client => _client ??= Create();

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_root is not null)
        {
            await _root.DisposeAsync();
        }
    }

    private HttpClient Create()
    {
        _root = new ApiHostFactory(database.AppConnectionString);
        _factory = _root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IMigrationImporter>(_importer);
            services.AddSingleton<IMigrationReconciliationReader>(_importer);
        }));
        return _factory.CreateClient();
    }

    private static string Id() => Guid.NewGuid().ToString("N")[..10];

    /// <summary>Plans a wave over one staged policy that is then excluded, so the count equation holds with no conversion.</summary>
    private async Task<(string WaveId, string Name)> WaveAsync()
    {
        var p = Id() + "-";
        var source = "H" + Id()[..7];
        var label = "S-" + Id();
        var content = new JsonObject
        {
            ["source"] = source,
            ["records"] = new JsonArray(new JsonObject { ["objectType"] = "Policy", ["legacyKey"] = p + "A", ["data"] = new JsonObject { ["number"] = p + "A", ["endDate"] = "2027-05-05" } }),
        };
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/staging/load", new { source, snapshot = label, format = "JSON", content = content.ToJsonString() }, "alice", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var name = "wave-" + Id();
        var (planned, wave) = await SendAsync(HttpMethod.Post, "/api/mig/v1/waves/plan", new { name, source, snapshot = label, windowFrom = "2027-05-01", windowTo = "2027-05-31" }, "carol", Manager);
        planned.StatusCode.ShouldBe(HttpStatusCode.OK, wave?.ToJsonString());
        var waveId = wave!["waveId"]!.GetValue<string>();
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/waves/adjust", new { waveId, legacyKey = p + "A", action = "EXCLUDE", reason = "Not renewing" }, "carol", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (waveId, name);
    }

    private async Task<JsonNode> RegisterAsync(string waveId, string kind, string unitKey, string policyKey = "LEG-1", string cutDate = "2027-05-10", HttpStatusCode expect = HttpStatusCode.OK)
    {
        var (response, body) = await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/register", new { waveId, kind, unitKey, policyKey, cutDate }, "mia", Manager);
        response.StatusCode.ShouldBe(expect, body?.ToJsonString());
        return body!;
    }

    private async Task SignOffAsync(string scope)
    {
        var totals = new[] { new { module = "HVT", objectType = "Policy", key = "", currency = "EUR", count = 0L, amount = "0.00" } };
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/reconciliation/control-totals/load", new { scope, totals }, "alice", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/reconciliation/run", new { scope, batchId = (string?)null }, "alice", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (requested, requestBody) = await SendAsync(HttpMethod.Post, "/api/mig/v1/signoff/request", new { scope }, "carol", Manager);
        requested.StatusCode.ShouldBe(HttpStatusCode.OK, requestBody?.ToJsonString());
        var signOff = requestBody!["signoffId"]!.GetValue<string>();
        foreach (var (signatory, user, roles) in new[] { ("MIGRATION_LEAD", "bob", Manager), ("FINANCE_CONTROLLER", "dave", "Staff.Finance"), ("COMPLIANCE_OFFICER", "erin", "Staff.ComplianceOfficer") })
        {
            var (decided, decidedBody) = await SendAsync(HttpMethod.Post, "/api/mig/v1/signoff/approve", new { signoffId = signOff, signatory, comment = "checked" }, user, roles);
            decided.StatusCode.ShouldBe(HttpStatusCode.OK, decidedBody?.ToJsonString());
        }
    }

    [Fact]
    public async Task A_unit_moves_pending_handed_confirmed_once_and_a_wave_cannot_close_while_one_is_unconfirmed()
    {
        var (waveId, name) = await WaveAsync();
        await SignOffAsync(name);
        var vehicle = "VEH-" + Id();
        var unit = await RegisterAsync(waveId, "BUREAU_VEHICLE", vehicle, "LEG-9", "2027-05-10");
        unit["state"]!.GetValue<string>().ShouldBe("PENDING");
        unit["legalStatus"]!.GetValue<string>().ShouldBe("UNVERIFIED");
        unit["cutDate"]!.GetValue<string>().ShouldBe("2027-05-10");
        var id = unit["id"]!.GetValue<string>();

        // Registering again returns the same unit.
        (await RegisterAsync(waveId, "BUREAU_VEHICLE", vehicle))["id"]!.GetValue<string>().ShouldBe(id);
        var fiscal = await RegisterAsync(waveId, "FISCAL_DOCUMENT", "MARK-" + Id());

        // The sign-off is ready, but a pending unit blocks the close.
        var blocked = await SendAsync(HttpMethod.Post, "/api/mig/v1/waves/close", new { waveId }, "carol", Manager);
        blocked.Response.StatusCode.ShouldBe(HttpStatusCode.Conflict, blocked.Body?.ToJsonString());
        blocked.Body!["detail"]!.GetValue<string>().ShouldContain("HANDOVER_UNCONFIRMED");
        blocked.Body["detail"]!.GetValue<string>().ShouldNotContain("SIGNOFF");

        // Confirming before the hand-over is refused.
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/confirm", new { id, evidenceRef = "BUR-1" }, "mia", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // The file for this wave and kind holds the vehicle only; no personal data, formulas neutralised.
        var file = await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/handoff", new { waveId, kind = "BUREAU_VEHICLE", note = "w1" }, "mia", Manager);
        file.Response.StatusCode.ShouldBe(HttpStatusCode.OK, file.Body?.ToJsonString());
        var content = file.Body!["content"]!.GetValue<string>();
        content.ShouldStartWith("unit_id,kind,unit_key,policy_key,cut_date");
        content.ShouldContain($"\"BUREAU_VEHICLE\",\"{vehicle}\",\"LEG-9\",2027-05-10");
        file.Body["count"]!.GetValue<int>().ShouldBe(1);
        file.Body["items"]![0]!["state"]!.GetValue<string>().ShouldBe("HANDED");
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/handoff", new { waveId, kind = "BUREAU_VEHICLE" }, "mia", Manager)).Body!["count"]!.GetValue<int>().ShouldBe(0);

        var confirmed = await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/confirm", new { id, evidenceRef = "BUR-1" }, "mia", Manager);
        confirmed.Response.StatusCode.ShouldBe(HttpStatusCode.OK, confirmed.Body?.ToJsonString());
        confirmed.Body!["state"]!.GetValue<string>().ShouldBe("CONFIRMED");
        confirmed.Body["evidenceRef"]!.GetValue<string>().ShouldBe("BUR-1");

        // Confirmed once: the same evidence is a no-op, other evidence is refused.
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/confirm", new { id, evidenceRef = "BUR-1" }, "mia", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/confirm", new { id, evidenceRef = "BUR-2" }, "mia", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // The fiscal unit is still pending, so the wave stays open until it is handed over and confirmed too.
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/waves/close", new { waveId }, "carol", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/handoff", new { waveId }, "mia", Manager)).Body!["count"]!.GetValue<int>().ShouldBe(1);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/confirm", new { id = fiscal["id"]!.GetValue<string>(), evidenceRef = "AADE-7" }, "mia", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var closed = await SendAsync(HttpMethod.Post, "/api/mig/v1/waves/close", new { waveId }, "carol", Manager);
        closed.Response.StatusCode.ShouldBe(HttpStatusCode.OK, closed.Body?.ToJsonString());
        closed.Body!["status"]!.GetValue<string>().ShouldBe("CLOSED");

        // A closed wave takes no new units, but an existing one is still returned.
        await RegisterAsync(waveId, "BUREAU_VEHICLE", "VEH-" + Id(), expect: HttpStatusCode.Conflict);
        (await RegisterAsync(waveId, "BUREAU_VEHICLE", vehicle))["state"]!.GetValue<string>().ShouldBe("CONFIRMED");
    }

    [Fact]
    public async Task Formulas_in_the_file_are_neutralised_and_input_and_access_are_checked()
    {
        var (waveId, _) = await WaveAsync();
        var list = await SendAsync(HttpMethod.Get, $"/api/mig/v1/handover-units?waveId={waveId}", null, "mia", Manager);
        list.Response.StatusCode.ShouldBe(HttpStatusCode.OK, list.Body?.ToJsonString());
        list.Body!["total"]!.GetValue<int>().ShouldBe(0);

        // The reference is opaque: spaces, Greek plates and formula starters (= @ +) do not match the pattern; a leading minus does and is neutralised in the file.
        await RegisterAsync(waveId, "BUREAU_VEHICLE", "ΑΒΓ 1234", expect: HttpStatusCode.UnprocessableContent);
        await RegisterAsync(waveId, "BOGUS", "V-1", expect: HttpStatusCode.UnprocessableContent);
        await RegisterAsync(waveId, "BUREAU_VEHICLE", "V-1", cutDate: "10/05/2027", expect: HttpStatusCode.UnprocessableContent);
        await RegisterAsync(Guid.NewGuid().ToString(), "BUREAU_VEHICLE", "V-1", expect: HttpStatusCode.NotFound);
        await RegisterAsync(waveId, "FISCAL_DOCUMENT", "=CMD-" + Id(), "POL-1", expect: HttpStatusCode.UnprocessableContent);
        await RegisterAsync(waveId, "FISCAL_DOCUMENT", "-1+1", "@POL", expect: HttpStatusCode.UnprocessableContent);
        var formula = "-CMD-" + Id();
        await RegisterAsync(waveId, "FISCAL_DOCUMENT", formula, "-POL");
        var file = await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/handoff", new { waveId }, "mia", Manager);
        var content = file.Body!["content"]!.GetValue<string>();
        content.ShouldContain($"\"'{formula}\",\"'-POL\"");
        content.ShouldNotContain($"\"{formula}\"");

        (await SendAsync(HttpMethod.Get, "/api/mig/v1/handover-units?kind=BOGUS", null, "mia", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/confirm", new { id = Guid.NewGuid(), evidenceRef = "X" }, "mia", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/confirm", new { id = Guid.NewGuid(), evidenceRef = "" }, "mia", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/register", new { waveId, kind = "BUREAU_VEHICLE", unitKey = "V-2", policyKey = "P", cutDate = "2027-05-10" }, "mia", "Staff.Underwriter")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Get, $"/api/mig/v1/handover-units?waveId={waveId}", null, "mia", "Staff.Underwriter")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Production_refuses_hand_off_and_confirmation_while_the_legal_values_are_unverified()
    {
        var (waveId, _) = await WaveAsync();
        var unit = await RegisterAsync(waveId, "BUREAU_VEHICLE", "VEH-" + Id());
        var id = Guid.Parse(unit["id"]!.GetValue<string>());
        await using var scope = _factory!.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var context = sp.GetRequiredService<RequestContext>();
        context.Actor = ActorRef.Service("test-handover");
        context.LegalEntity = LegalEntityCode.Parse("GR-TEST");
        context.Jurisdiction = Jurisdiction.Parse("GR");
        var production = new HandoverService(sp.GetRequiredService<MigrationDbContext>(), context, sp.GetRequiredService<ILegalEntityDirectory>(), sp.GetRequiredService<IClock>(), new FakeEnvironment("Production"));

        var handoff = await production.HandoffAsync(new HandoverHandoffBody(Guid.Parse(waveId), null, null), Ct);
        handoff.IsSuccess.ShouldBeFalse();
        handoff.Error.Detail!.ShouldContain("Unverified");
        var state = await SendAsync(HttpMethod.Get, $"/api/mig/v1/handover-units?waveId={waveId}&state=PENDING", null, "mia", Manager);
        state.Body!["items"]!.AsArray().Any(i => i!["id"]!.GetValue<string>() == id.ToString("D")).ShouldBeTrue();

        // Hand over outside Production, then Production still refuses the confirmation.
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/handover-units/handoff", new { waveId }, "mia", Manager)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var second = _factory.Services.CreateAsyncScope();
        var sp2 = second.ServiceProvider;
        var context2 = sp2.GetRequiredService<RequestContext>();
        context2.Actor = ActorRef.Service("test-handover");
        context2.LegalEntity = LegalEntityCode.Parse("GR-TEST");
        context2.Jurisdiction = Jurisdiction.Parse("GR");
        production = new HandoverService(sp2.GetRequiredService<MigrationDbContext>(), context2, sp2.GetRequiredService<ILegalEntityDirectory>(), sp2.GetRequiredService<IClock>(), new FakeEnvironment("Production"));
        var confirm = await production.ConfirmAsync(new HandoverConfirmBody(id, "BUR-9"), Ct);
        confirm.IsSuccess.ShouldBeFalse();
        confirm.Error.Detail!.ShouldContain("Unverified");
    }

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, object? body, string user, string roles)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        request.Headers.AcceptLanguage.ParseAdd("en");
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>Test double of a module importer: HVT policies (the wave converts none here).</summary>
    private sealed class HandoverImporter : IMigrationImporter, IMigrationReconciliationReader
    {
        public ConcurrentDictionary<string, Guid> Imported { get; } = new();

        public string ModuleName => "HVT";

        public Task<ImportOutcome> ImportAsync(MigrationImportItem item, MigrationImportContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new ImportOutcome(ImportStatus.Imported, Guid.CreateVersion7()));

        public Task<IReadOnlyList<ReconciliationFigure>> ReadAsync(Guid? batchId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReconciliationFigure>>([new ReconciliationFigure("Policy", string.Empty, "EUR", 0, 0m)]);
    }
}
