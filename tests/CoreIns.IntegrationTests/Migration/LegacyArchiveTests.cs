using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Modules.Migration.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.IntegrationTests.Migration;

/// <summary>
/// BO-MIG-15: the legacy archive (sealed copies of objects that were not converted, kept read-only, retention per class, rectification notes that survive a restart)
/// and the fail-closed decommissioning checklist with a second-person decision. The values live in the document archive; nothing calls a legacy system. All data is synthetic.
/// </summary>
public sealed class LegacyArchiveTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Manager = "Platform.Admin,Staff.MigrationManager";
    private const string Compliance = "Staff.ComplianceOfficer";
    private readonly ArchiveImporter _importer = new();
    private readonly List<IAsyncDisposable> _disposables = [];
    private HttpClient? _client;
    private WebApplicationFactory<Program>? _factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client => _client ??= Create();

    public async ValueTask DisposeAsync()
    {
        foreach (var d in _disposables)
        {
            await d.DisposeAsync();
        }
    }

    private HttpClient Create()
    {
        var root = new ApiHostFactory(database.AppConnectionString);
        var factory = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IMigrationImporter>(_importer);
            services.AddSingleton<IMigrationReconciliationReader>(_importer);
        }));
        _factory ??= factory;
        _disposables.Add(factory);
        _disposables.Add(root);
        return factory.CreateClient();
    }

    private static string Id() => Guid.NewGuid().ToString("N")[..10];

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(
        HttpMethod method, string path, object? body, string user = "alice", string roles = Manager, HttpClient? client = null)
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

        var response = await (client ?? Client).SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private static object Item(string key, Guid? party, string closedOn = "2019-03-15", string cls = "CLAIM_CLOSED", object? data = null) => new
    {
        module = "CLM", objectType = "Claim", legacyKey = key, retentionClass = cls, closedOn, partyId = party,
        data = data ?? new { claimant = "Synthetic Person", iban = "GR0000000000000000000000000", reserve = "1200.00" },
    };

    private async Task<JsonNode> LoadAsync(params object[] items)
    {
        var (response, body) = await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/load", new { items });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body!;
    }

    [Fact]
    public async Task Load_seals_the_object_search_returns_masked_fields_and_a_reload_is_idempotent()
    {
        var key = "OLD-" + Id();
        var party = Guid.NewGuid();
        var loaded = await LoadAsync(Item(key, party));
        loaded["loaded"]!.GetValue<int>().ShouldBe(1);
        var outcome = loaded["items"]![0]!;
        outcome["outcome"]!.GetValue<string>().ShouldBe("LOADED");
        outcome["retentionEnd"]!.GetValue<string>().ShouldBe("2029-03-15");
        outcome["legacyKeyMasked"]!.GetValue<string>().ShouldNotBe(key);

        // The same content again changes nothing; other content under the key is a conflict and the sealed copy stays.
        (await LoadAsync(Item(key, party)))["alreadyArchived"]!.GetValue<int>().ShouldBe(1);
        var changed = await LoadAsync(Item(key, party, data: new { claimant = "Someone Else" }));
        changed["conflicts"]!.GetValue<int>().ShouldBe(1);

        // Key order of the data does not matter for the seal.
        (await LoadAsync(Item(key, party, data: new { reserve = "1200.00", iban = "GR0000000000000000000000000", claimant = "Synthetic Person" })))["alreadyArchived"]!.GetValue<int>().ShouldBe(1);

        var (response, page) = await SendAsync(HttpMethod.Get, $"/api/mig/v1/archives/search?keys={key}", null);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, page?.ToJsonString());
        var record = page!["items"]!.AsArray().Single()!;
        record["source"]!.GetValue<string>().ShouldBe("ARCHIVE_DOCUMENT");
        record["legacyKeyMasked"]!.GetValue<string>().ShouldContain("*");
        record["retentionClass"]!.GetValue<string>().ShouldBe("CLAIM_CLOSED");
        record["retentionEnd"]!.GetValue<string>().ShouldBe("2029-03-15");
        record["retentionLegalStatus"]!.GetValue<string>().ShouldBe("UNVERIFIED");
        record["payloadFields"]!.AsArray().Select(f => f!.GetValue<string>()).ShouldBe(["claimant", "iban", "reserve"], ignoreOrder: true);
        record.ToJsonString().ShouldNotContain("GR0000");
        record.ToJsonString().ShouldNotContain("Synthetic Person");

        // It is also found by core party id, and the record can be opened by id.
        var byParty = await SendAsync(HttpMethod.Get, $"/api/mig/v1/archives/search?keys={party}", null);
        byParty.Body!["items"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBe(record["id"]!.GetValue<string>());
        var got = await SendAsync(HttpMethod.Get, $"/api/mig/v1/archives/{record["id"]!.GetValue<string>()}", null);
        got.Body!["records"]!.AsArray().Single()!["legacyKeyMasked"]!.GetValue<string>().ShouldBe(record["legacyKeyMasked"]!.GetValue<string>());

        // The sealed copy is hash-verified against the document archive.
        var verified = await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/verify", new { limit = 200 });
        verified.Response.StatusCode.ShouldBe(HttpStatusCode.OK, verified.Body?.ToJsonString());
        verified.Body!["failed"]!.GetValue<int>().ShouldBe(0);
        verified.Body["verified"]!.GetValue<int>().ShouldBeGreaterThan(0);
        (await SendAsync(HttpMethod.Get, $"/api/mig/v1/archives/search?keys={key}", null)).Body!["items"]![0]!["contentHash"]!.GetValue<string>().Length.ShouldBe(64);

        // Bad input is rejected per object; a body without objects and roles outside the archive owners are refused.
        var rejected = await LoadAsync(Item("bad key!", null), Item("K-" + Id(), null, cls: "FOREVER"), Item("K-" + Id(), null, closedOn: "15/03/2019"));
        rejected["rejected"]!.GetValue<int>().ShouldBe(3);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/load", new { items = Array.Empty<object>() })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/load", new { items = new[] { Item("K-" + Id(), null) } }, roles: "Staff.Underwriter")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/verify", new { limit = 0 })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Erase_honours_the_retention_end_and_never_deletes()
    {
        var key = "ERS-" + Id();
        var party = Guid.NewGuid();
        await LoadAsync(Item(key, party, closedOn: "2020-06-30"), Item("QT-" + Id(), party, closedOn: "2024-01-10", cls: "QUOTE_LAPSED"));

        object Body() => new { dsarId = Guid.NewGuid(), taskId = Guid.NewGuid(), subjectIds = new[] { party } };

        // A dry run says what would happen and writes nothing.
        var preview = await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/erase?dryRun=true", Body(), roles: Compliance);
        preview.Response.StatusCode.ShouldBe(HttpStatusCode.OK, preview.Body?.ToJsonString());
        (await SendAsync(HttpMethod.Get, $"/api/mig/v1/archives/search?keys={key}", null)).Body!["items"]![0]!["restricted"]!.GetValue<bool>().ShouldBeFalse();

        var (response, erase) = await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/erase", Body(), roles: Compliance);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, erase?.ToJsonString());
        var outcome = erase!["perItemOutcomes"]!.AsArray().Single(o => o!["recordClass"]!.GetValue<string>() == "MIGRATION_ARCHIVE_DOCUMENT")!;
        outcome["outcome"]!.GetValue<string>().ShouldBe("RESTRICTED");
        outcome["count"]!.GetValue<int>().ShouldBe(2);

        // The retention end of the longest-retained object (claim closed 2020-06-30, ten years) holds the restriction.
        outcome["retentionEnd"]!.GetValue<string>().ShouldBe("2030-06-30");
        erase.ToJsonString().ShouldNotContain("ERASED");
        var search = await SendAsync(HttpMethod.Get, $"/api/mig/v1/archives/search?keys={key}", null);
        search.Body!["items"]![0]!["restricted"]!.GetValue<bool>().ShouldBeTrue();

        // The sealed copy is still there and verifiable.
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/verify", new { limit = 200 })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await QueryAsync(db => db.ArchiveDocuments.CountAsync(d => d.PartyId == party, Ct))).ShouldBe(2);
    }

    [Fact]
    public async Task A_rectification_note_is_stored_with_the_records_and_survives_a_restart()
    {
        var party = Guid.NewGuid();
        await LoadAsync(Item("RN-" + Id(), party));
        var dsar = Guid.NewGuid();
        var task = Guid.NewGuid();
        object Body(object? scope = null) => new { dsarId = dsar, taskId = task, subjectIds = new[] { party }, scope };

        (await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/rectification-note", Body(), roles: Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var noted = await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/rectification-note", Body(new { note = "The claimant name is misspelt in legacy." }), roles: Compliance);
        noted.Response.StatusCode.ShouldBe(HttpStatusCode.OK, noted.Body?.ToJsonString());
        noted.Body!["perItemOutcomes"]!.AsArray().ShouldContain(o => o!["outcome"]!.GetValue<string>() == "NOTED");

        // A repeated task keeps the first note (one note per task and subject); a subject with no records stores nothing.
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/rectification-note", Body(new { note = "Another text." }), roles: Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/rectification-note", new { dsarId = Guid.NewGuid(), taskId = Guid.NewGuid(), subjectIds = new[] { Guid.NewGuid() }, scope = new { note = "x" } }, roles: Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        // A dry run through erase-style preview stores nothing, and a second host on the same database (a restart) still reads the note.
        var restarted = Create();
        var export = await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/subject-export", new { dsarId = Guid.NewGuid(), taskId = Guid.NewGuid(), subjectIds = new[] { party } }, roles: Compliance, client: restarted);
        export.Response.StatusCode.ShouldBe(HttpStatusCode.OK, export.Body?.ToJsonString());
        var payload = JsonNode.Parse(export.Body!["exports"]!.AsArray().Single()!["payload"]!.GetValue<string>())!;
        var notes = payload["MIGRATION_ARCHIVE_NOTE"]!.AsArray();
        notes.Count.ShouldBe(1);
        notes[0]!["note"]!.GetValue<string>().ShouldBe("The claimant name is misspelt in legacy.");
        payload["MIGRATION_ARCHIVE_DOCUMENT"]!.AsArray().Count.ShouldBe(1);

        var key = payload["MIGRATION_ARCHIVE_DOCUMENT"]![0]!["legacyKey"]!.GetValue<string>();
        var search = await SendAsync(HttpMethod.Get, $"/api/mig/v1/archives/search?keys={key}", null, client: restarted);
        search.Body!["items"]![0]!["noteCount"]!.GetValue<int>().ShouldBe(1);

        (await QueryAsync(db => db.ArchiveNotes.CountAsync(n => n.PartyId == party, Ct))).ShouldBe(1);
    }

    [Fact]
    public async Task Decommissioning_is_fail_closed_and_a_second_person_confirms()
    {
        // Nothing has happened yet: not ready, and confirming is refused with what remains.
        var start = await SendAsync(HttpMethod.Get, "/api/mig/v1/decommission/checklist", null);
        start.Response.StatusCode.ShouldBe(HttpStatusCode.OK, start.Body?.ToJsonString());
        start.Body!["ready"]!.GetValue<bool>().ShouldBeFalse();
        start.Body["decommissioned"]!.GetValue<bool>().ShouldBeFalse();
        var blocked = await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/confirm", new { }, "bob");
        blocked.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, blocked.Body?.ToJsonString());
        blocked.Body!["detail"]!.GetValue<string>().ShouldContain("WAVES_CLOSED_AND_SIGNED");

        // An object still mastered by legacy blocks, with its count.
        var policy = "DEC-" + Id();
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/routing/override", new { objectType = "Policy", key = policy, masterState = "TRANSITIONING", from = "2020-01-01", reason = "run-off" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var legacy = (await SendAsync(HttpMethod.Get, "/api/mig/v1/decommission/checklist", null)).Body!["items"]!.AsArray().Single(i => i!["code"]!.GetValue<string>() == "NO_LEGACY_MASTERED")!;
        legacy["met"]!.GetValue<bool>().ShouldBeFalse();
        legacy["remaining"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/routing/override", new { objectType = "Policy", key = policy, masterState = "CORE", from = "2020-06-01", reason = "converted" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        await CloseAWaveAsync();

        // An archived object that is not verified blocks; verifying it clears the item.
        await LoadAsync(Item("DEC-" + Id(), null));
        Item(await ChecklistAsync(), "ARCHIVE_VERIFIED")["met"]!.GetValue<bool>().ShouldBeFalse();
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/archives/verify", new { limit = 200 })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Item(await ChecklistAsync(), "ARCHIVE_VERIFIED")["met"]!.GetValue<bool>().ShouldBeTrue();
        Item(await ChecklistAsync(), "WAVES_CLOSED_AND_SIGNED")["met"]!.GetValue<bool>().ShouldBeTrue();
        Item(await ChecklistAsync(), "NO_LEGACY_MASTERED")["met"]!.GetValue<bool>().ShouldBeTrue();

        // The steps the system cannot see are attested with evidence; shut-down tasks wait for the decision.
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/attest", new { code = "LICENCES_TERMINATED", evidenceRef = "L-1" }, "alice", Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/attest", new { code = "ARCHIVE_VERIFIED", evidenceRef = "X" }, "alice", Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/attest", new { code = "DORA_EXIT_PLAN_EXECUTED", evidenceRef = "" }, "alice", Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/attest", new { code = "REGULATORY_REPORTS_FILED", evidenceRef = "REP-1" }, "alice", Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/attest", new { code = "REGULATORY_REPORTS_FILED", evidenceRef = "REP-1" }, "alice", Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/attest", new { code = "REGULATORY_REPORTS_FILED", evidenceRef = "REP-2" }, "alice", Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var stillBlocked = await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/confirm", new { }, "bob");
        stillBlocked.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        stillBlocked.Body!["detail"]!.GetValue<string>().ShouldContain("DORA_EXIT_PLAN_EXECUTED");
        stillBlocked.Body["detail"]!.GetValue<string>().ShouldNotContain("REGULATORY_REPORTS_FILED");
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/attest", new { code = "DORA_EXIT_PLAN_EXECUTED", evidenceRef = "DORA-1" }, "alice", Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var ready = await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/attest", new { code = "LEGACY_READ_ONLY_VERIFIED", evidenceRef = "RO-1" }, "alice", Compliance);
        ready.Response.StatusCode.ShouldBe(HttpStatusCode.OK, ready.Body?.ToJsonString());
        ready.Body!["ready"]!.GetValue<bool>().ShouldBeTrue();
        ready.Body["decommissioned"]!.GetValue<bool>().ShouldBeFalse();

        // Whoever attested a prerequisite cannot confirm; a second person can, once, and only the manager roles may.
        var sod = await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/confirm", new { }, "alice", Manager);
        sod.Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, sod.Body?.ToJsonString());
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/confirm", new { }, "bob", Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var confirmed = await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/confirm", new { evidenceRef = "BOARD-7" }, "bob", Manager);
        confirmed.Response.StatusCode.ShouldBe(HttpStatusCode.OK, confirmed.Body?.ToJsonString());
        confirmed.Body!["decommissioned"]!.GetValue<bool>().ShouldBeTrue();
        confirmed.Body["confirmedBy"]!.GetValue<string>().ShouldContain("bob");
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/confirm", new { }, "carol", Manager)).Body!["confirmedBy"]!.GetValue<string>().ShouldContain("bob");

        // The shut-down tasks follow; prerequisites are frozen.
        var task = await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/attest", new { code = "CREDENTIALS_REVOKED", evidenceRef = "IAM-3" }, "alice", Compliance);
        task.Response.StatusCode.ShouldBe(HttpStatusCode.OK, task.Body?.ToJsonString());
        Item(task.Body!, "CREDENTIALS_REVOKED")["met"]!.GetValue<bool>().ShouldBeTrue();
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/decommission/attest", new { code = "DORA_EXIT_PLAN_EXECUTED", evidenceRef = "DORA-2" }, "alice", Compliance)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await SendAsync(HttpMethod.Get, "/api/mig/v1/decommission/checklist", null, "mia", "Staff.Underwriter")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private async Task<JsonNode> ChecklistAsync() => (await SendAsync(HttpMethod.Get, "/api/mig/v1/decommission/checklist", null)).Body!;

    private static JsonNode Item(JsonNode checklist, string code) => checklist["items"]!.AsArray().Single(i => i!["code"]!.GetValue<string>() == code)!;

    private async Task<int> QueryAsync(Func<MigrationDbContext, Task<int>> query)
    {
        _ = Client;
        await using var scope = _factory!.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<MigrationDbContext>());
    }

    /// <summary>Plans a wave over one staged policy that is excluded, signs the reconciliation off and closes the wave.</summary>
    private async Task CloseAWaveAsync()
    {
        var p = Id() + "-";
        var source = "A" + Id()[..7];
        var label = "S-" + Id();
        var content = new JsonObject
        {
            ["source"] = source,
            ["records"] = new JsonArray(new JsonObject { ["objectType"] = "Policy", ["legacyKey"] = p + "A", ["data"] = new JsonObject { ["number"] = p + "A", ["endDate"] = "2027-05-05" } }),
        };
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/staging/load", new { source, snapshot = label, format = "JSON", content = content.ToJsonString() })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var name = "wave-" + Id();
        var (planned, wave) = await SendAsync(HttpMethod.Post, "/api/mig/v1/waves/plan", new { name, source, snapshot = label, windowFrom = "2027-05-01", windowTo = "2027-05-31" }, "carol");
        planned.StatusCode.ShouldBe(HttpStatusCode.OK, wave?.ToJsonString());
        var waveId = wave!["waveId"]!.GetValue<string>();
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/waves/adjust", new { waveId, legacyKey = p + "A", action = "EXCLUDE", reason = "Not renewing" }, "carol")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var scope = name;
        var totals = new[] { new { module = "ARC", objectType = "Policy", key = "", currency = "EUR", count = 0L, amount = "0.00" } };
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/reconciliation/control-totals/load", new { scope, totals })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/reconciliation/run", new { scope, batchId = (string?)null })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (requested, requestBody) = await SendAsync(HttpMethod.Post, "/api/mig/v1/signoff/request", new { scope }, "carol");
        requested.StatusCode.ShouldBe(HttpStatusCode.OK, requestBody?.ToJsonString());
        var signOff = requestBody!["signoffId"]!.GetValue<string>();
        foreach (var (signatory, user, roles) in new[] { ("MIGRATION_LEAD", "bob", Manager), ("FINANCE_CONTROLLER", "dave", "Staff.Finance"), ("COMPLIANCE_OFFICER", "erin", Compliance) })
        {
            var (decided, decidedBody) = await SendAsync(HttpMethod.Post, "/api/mig/v1/signoff/approve", new { signoffId = signOff, signatory, comment = "checked" }, user, roles);
            decided.StatusCode.ShouldBe(HttpStatusCode.OK, decidedBody?.ToJsonString());
        }

        var closed = await SendAsync(HttpMethod.Post, "/api/mig/v1/waves/close", new { waveId }, "carol");
        closed.Response.StatusCode.ShouldBe(HttpStatusCode.OK, closed.Body?.ToJsonString());
    }

    /// <summary>Test double of a module importer: ARC policies (the wave converts none here).</summary>
    private sealed class ArchiveImporter : IMigrationImporter, IMigrationReconciliationReader
    {
        public ConcurrentDictionary<string, Guid> Imported { get; } = new();

        public string ModuleName => "ARC";

        public Task<ImportOutcome> ImportAsync(MigrationImportItem item, MigrationImportContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new ImportOutcome(ImportStatus.Imported, Guid.CreateVersion7()));

        public Task<IReadOnlyList<ReconciliationFigure>> ReadAsync(Guid? batchId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReconciliationFigure>>([new ReconciliationFigure("Policy", string.Empty, "EUR", 0, 0m)]);
    }
}
