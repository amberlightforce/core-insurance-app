using System.Net;
using System.Text;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Documents;

/// <summary>BO-DOC-09: batch requests with per-item outcomes, as-of rendering with an earlier template version, and legacy import.</summary>
public sealed class BatchTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Admin = "Platform.Admin";
    private const string Type = "DT-WITHDRAWAL-ACK";
    private readonly ApiHostFactory _factory = new(database.AppConnectionString);

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task ExecAsync(string sql)
    {
        await using var source = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static object Item(string key, string type = Type, bool complete = true) => new
    {
        itemKey = key,
        documentType = type,
        subject = new { module = "POL", type = "Policy", id = "P-" + key },
        recipientPartyId = Guid.CreateVersion7(),
        placeholders = complete
            ? new Dictionary<string, string> { ["customerName"] = "Maria", ["policyNo"] = "POL1", ["withdrawalDate"] = "2026-10-02" }
            : new Dictionary<string, string> { ["customerName"] = "Maria" },
    };

    [Fact]
    public async Task A_batch_reports_each_item_and_one_bad_item_does_not_stop_the_others()
    {
        using var client = _factory.CreateClient();
        var body = new { batchKey = "B-1", items = new[] { Item("a"), Item("b", complete: false), Item("c", type: "DT-UNKNOWN"), Item("d") } };
        var (response, first) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/request-batch", body, roles: Admin);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, first?.ToJsonString());
        first.Text("createdCount").ShouldBe("2");
        first.Text("rejectedCount").ShouldBe("2");
        first.Text("outcomes.0.outcome").ShouldBe("CREATED");
        first.Text("outcomes.1.outcome").ShouldBe("REJECTED");
        first.Text("outcomes.1.errorCode").ShouldContain("PAYLOAD-INVALID");
        first.Text("outcomes.3.outcome").ShouldBe("CREATED");

        // The same batch key with the same items returns the stored result.
        var (_, replay) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/request-batch", body, roles: Admin);
        replay.Text("replay").ToLowerInvariant().ShouldBe("true");
        replay.Text("batchId").ShouldBe(first.Text("batchId"));
        replay.Text("outcomes.0.documentId").ShouldBe(first.Text("outcomes.0.documentId"));

        // The same batch key with other items is a mismatch.
        var (mismatch, _) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/request-batch", new { batchKey = "B-1", items = new[] { Item("z") } }, roles: Admin);
        mismatch.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Another batch repeating an item key finds the document already there.
        var (_, next) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/request-batch", new { batchKey = "B-2", items = new[] { Item("a") } }, roles: Admin);
        next.Text("outcomes.0.outcome").ShouldBe("DUPLICATE");
        next.Text("outcomes.0.documentId").ShouldBe(first.Text("outcomes.0.documentId"));
    }

    [Fact]
    public async Task An_empty_oversized_or_repeating_batch_is_refused()
    {
        using var client = _factory.CreateClient();
        var empty = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/request-batch", new { batchKey = "E", items = Array.Empty<object>() }, roles: Admin);
        empty.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var big = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/request-batch",
            new { batchKey = "BIG", items = Enumerable.Range(0, 101).Select(i => Item("i" + i)).ToArray() }, roles: Admin);
        big.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        big.Body.Text("code").ShouldBe("DOC-ERR-BATCH-INVALID");
        var twice = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/request-batch", new { batchKey = "T", items = new[] { Item("x"), Item("x") } }, roles: Admin);
        twice.Body.Text("code").ShouldBe("DOC-ERR-BATCH-INVALID");
        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/request-batch", new { batchKey = "V", items = new[] { Item("v") } }, roles: "Viewer"))
            .Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private static object AsOf(string requestNo, string? mode = null, string subjectId = "ASOF-1") => new
    {
        requestNo,
        subject = new { module = "POL", type = "Policy", id = subjectId },
        type = Type,
        recipientPartyId = Guid.CreateVersion7(),
        language = "en",
        wordingMode = mode,
        payload = new Dictionary<string, string> { ["customerName"] = "Maria", ["policyNo"] = "POL1", ["withdrawalDate"] = "2026-10-02" },
    };

    [Fact]
    public async Task As_of_rendering_uses_the_template_version_in_force_at_the_date()
    {
        var body = "<p>V2 {{customerName}}</p>";
        await ExecAsync("INSERT INTO doc.template (template_id, document_type, version, status, valid_from, title_el, body_el, title_en, body_en) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{Type}', 2, 'APPROVED', '2026-01-01', 't2', '{body}', 't2', '{body}')");
        using var client = _factory.CreateClient();
        var old = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/render-as-of?validAt=2025-12-01", AsOf("r1"), roles: Admin);
        old.Response.StatusCode.ShouldBe(HttpStatusCode.OK, old.Body?.ToJsonString());
        old.Body.Text("templateVersion").ShouldBe("1");
        var current = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/render-as-of?validAt=2026-06-01", AsOf("r2"), roles: Admin);
        current.Body.Text("templateVersion").ShouldBe("2");

        var again = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/render-as-of?validAt=2025-12-01", AsOf("r1"), roles: Admin);
        again.Body.Text("duplicate").ToLowerInvariant().ShouldBe("true");
        again.Body.Text("documentId").ShouldBe(old.Body.Text("documentId"));

        // ORIGINAL takes the version of the subject's latest document of this type (the v2 copy above).
        var original = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/render-as-of?validAt=2025-12-01", AsOf("r3", mode: "ORIGINAL"), roles: Admin);
        original.Body.Text("templateVersion").ShouldBe("2");

        var (_, document) = await SendAsync(client, HttpMethod.Get, $"/api/doc/v1/documents/{current.Body.Text("documentId")}", roles: Admin);
        document.Text("documentType").ShouldBe(Type);
    }

    [Fact]
    public async Task As_of_rendering_refuses_future_and_knowledge_dates_and_missing_history()
    {
        using var client = _factory.CreateClient();
        var future = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/render-as-of?validAt=2999-01-01", AsOf("f1"), roles: Admin);
        future.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        future.Body.Text("code").ShouldBe("DOC-ERR-ASOF-UNSUPPORTED");
        var known = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/render-as-of?validAt=2025-12-01&knownAt=2025-12-02T00:00:00Z", AsOf("k1"), roles: Admin);
        known.Body.Text("code").ShouldBe("DOC-ERR-ASOF-UNSUPPORTED");
        var noHistory = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/render-as-of?validAt=2025-12-01", AsOf("o1", mode: "ORIGINAL", subjectId: "NOHISTORY"), roles: Admin);
        noHistory.Body.Text("code").ShouldBe("DOC-ERR-BINDING-MISSING");
        var before = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/render-as-of?validAt=1990-01-01", AsOf("b1"), roles: Admin);
        before.Body.Text("code").ShouldBe("DOC-ERR-BINDING-MISSING");
    }

    private static object Import(string legacyRef, string content, string contentType = "application/pdf", string? hash = null) => new
    {
        legacyRef,
        binary = Convert.ToBase64String(Encoding.ASCII.GetBytes(content)),
        contentType,
        declaredHash = hash,
        documentType = Type,
        subject = new { module = "POL", type = "Policy", id = "LEG-" + legacyRef },
        recipientPartyId = Guid.CreateVersion7(),
        language = "el",
        issuedOn = "2019-05-04",
        metadata = new { system = "OLDPAS", box = 7 },
    };

    [Fact]
    public async Task A_legacy_file_is_imported_once_per_reference()
    {
        using var client = _factory.CreateClient();
        var first = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/import", Import("L1", "%PDF-1.4 legacy"), roles: Admin);
        first.Response.StatusCode.ShouldBe(HttpStatusCode.OK, first.Body?.ToJsonString());
        first.Body.Text("duplicate").ToLowerInvariant().ShouldBe("false");
        var again = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/import", Import("L1", "%PDF-1.4 legacy"), roles: Admin);
        again.Body.Text("duplicate").ToLowerInvariant().ShouldBe("true");
        again.Body.Text("documentIds.0").ShouldBe(first.Body.Text("documentIds.0"));
        again.Body.Text("archiveIds.0").ShouldBe(first.Body.Text("archiveIds.0"));

        var other = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/import", Import("L1", "%PDF-1.4 different"), roles: Admin);
        other.Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var (_, document) = await SendAsync(client, HttpMethod.Get, $"/api/doc/v1/documents/{first.Body.Text("documentIds.0")}", roles: Admin);
        document.Text("documentType").ShouldBe(Type);
    }

    [Fact]
    public async Task An_import_fails_closed_on_bad_files_hashes_types_and_roles()
    {
        using var client = _factory.CreateClient();
        var notPdf = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/import", Import("X1", "plain text"), roles: Admin);
        notPdf.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        notPdf.Body.Text("code").ShouldBe("DOC-ERR-IMPORT-INVALID");
        var exe = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/import", Import("X2", "MZ", "application/x-msdownload"), roles: Admin);
        exe.Body.Text("code").ShouldBe("DOC-ERR-IMPORT-INVALID");
        var badHash = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/import", Import("X3", "%PDF-1.4 x", hash: new string('a', 64)), roles: Admin);
        badHash.Body.Text("code").ShouldBe("DOC-ERR-HASH-MISMATCH");
        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/import", Import("X4", "%PDF-1.4 x"), roles: "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
