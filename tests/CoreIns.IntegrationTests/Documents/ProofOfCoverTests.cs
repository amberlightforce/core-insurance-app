using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Documents;

/// <summary>BO-DOC-08: the cover note of a bound transaction (POL is replaced by a stub at its contract port) and the IPID.</summary>
public sealed class ProofOfCoverTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Admin = "Platform.Admin";
    private readonly ApiHostFactory _factory = new(database.AppConnectionString);
    private readonly PartyId _holder = new(Guid.CreateVersion7());
    private readonly PolicyId _policy = new(Guid.CreateVersion7());
    private readonly PolicyTransactionId _bound = new(Guid.CreateVersion7());
    private readonly PolicyTransactionId _cancelled = new(Guid.CreateVersion7());

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private WebApplicationFactoryClient CreateClient() => new(_factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
    {
        services.RemoveAll<IPolicyCoverReader>();
        services.AddScoped<IPolicyCoverReader>(_ => new StubCoverReader(this));
    })));

    private PolicyCoverView Cover(string state) => new(
        _policy, "POL-0001", "MTPL", "1.0", _holder, 1, Instant.FromUtc(2026, 1, 1), Instant.FromUtc(2027, 1, 1), state, "NewBusiness", Instant.FromUtc(2026, 1, 1), "EUR", 123.45m);

    private async Task ExecAsync(string sql)
    {
        await using var source = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_cover_note_is_issued_once_per_policy_and_term()
    {
        using var holder = CreateClient();
        var first = await SendAsync(holder.Http, HttpMethod.Post, "/api/doc/v1/proof-of-covers/issue", new { transactionId = _bound.Value }, roles: Admin);
        first.Response.StatusCode.ShouldBe(HttpStatusCode.OK, first.Body?.ToJsonString());
        var again = await SendAsync(holder.Http, HttpMethod.Post, "/api/doc/v1/proof-of-covers/issue", new { transactionId = _bound.Value }, roles: Admin);
        again.Response.StatusCode.ShouldBe(HttpStatusCode.OK, again.Body?.ToJsonString());
        again.Body.Text("documentId").ShouldBe(first.Body.Text("documentId"));
        first.Body.Text("documentNumber").ShouldNotBeNullOrEmpty();

        var (_, document) = await SendAsync(holder.Http, HttpMethod.Get, $"/api/doc/v1/documents/{first.Body.Text("documentId")}", roles: Admin);
        document.Text("documentType").ShouldBe("DT-PROOF-OF-COVER");
    }

    [Fact]
    public async Task An_unbound_transaction_or_a_term_without_cover_is_refused()
    {
        using var client = CreateClient();
        var unknown = await SendAsync(client.Http, HttpMethod.Post, "/api/doc/v1/proof-of-covers/issue", new { transactionId = Guid.CreateVersion7() }, roles: Admin);
        unknown.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        unknown.Body.Text("code").ShouldBe("DOC-ERR-NOT-BOUND");
        var ended = await SendAsync(client.Http, HttpMethod.Post, "/api/doc/v1/proof-of-covers/issue", new { transactionId = _cancelled.Value }, roles: Admin);
        ended.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        ended.Body.Text("code").ShouldBe("DOC-ERR-NOT-BOUND");
        (await SendAsync(client.Http, HttpMethod.Post, "/api/doc/v1/proof-of-covers/issue", new { transactionId = _bound.Value }, roles: "Viewer")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_command_refuses_a_party_that_is_not_the_policyholder()
    {
        var handler = new CoreIns.Modules.Documents.Commands.IssueProofOfCoverHandler(
            new StubCoverReader(this), null!, new CoreIns.Platform.Context.RequestContext(), new CoreIns.Platform.Time.SystemClock(),
            Microsoft.Extensions.Options.Options.Create(new CoreIns.Modules.Documents.Commands.DocumentsOptions()));
        var result = await handler.HandleAsync(new CoreIns.Modules.Documents.Commands.IssueProofOfCover(_bound, new PartyId(Guid.CreateVersion7())), TestContext.Current.CancellationToken);
        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ToString().ShouldContain("FORBIDDEN");
    }

    [Fact]
    public async Task The_ipid_is_rendered_once_and_an_unapproved_template_is_never_used()
    {
        using var client = CreateClient();
        const string path = "/api/doc/v1/ipids/get?productVersion=1.0&product=MTPL&offering=BASIC&language=en";
        var first = await SendAsync(client.Http, HttpMethod.Get, path, roles: Admin);
        first.Response.StatusCode.ShouldBe(HttpStatusCode.OK, first.Body?.ToJsonString());
        var second = await SendAsync(client.Http, HttpMethod.Get, path, roles: Admin);
        second.Body.Text("archiveId").ShouldBe(first.Body.Text("archiveId"));
        first.Body.Text("link").ShouldContain(first.Body.Text("archiveId"));
        (await SendAsync(client.Http, HttpMethod.Get, path.Replace("language=en", "language=fr", StringComparison.Ordinal), roles: Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        // Only a DRAFT is left: nothing is served.
        await ExecAsync("UPDATE doc.template SET status = 'DRAFT' WHERE document_type = 'DT-IPID'");
        var none = await SendAsync(client.Http, HttpMethod.Get, "/api/doc/v1/ipids/get?productVersion=2.0&product=MTPL&offering=BASIC&language=en", roles: Admin);
        none.Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await ExecAsync("UPDATE doc.template SET status = 'APPROVED' WHERE document_type = 'DT-IPID'");
    }

    private sealed class StubCoverReader(ProofOfCoverTests test) : IPolicyCoverReader
    {
        public Task<PolicyCoverView?> GetBoundAsync(PolicyTransactionId transactionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<PolicyCoverView?>(transactionId == test._bound ? test.Cover("IN_FORCE") : transactionId == test._cancelled ? test.Cover("CANCELLED") : null);
    }

    /// <summary>A derived factory with its client and services.</summary>
    private sealed class WebApplicationFactoryClient : IDisposable
    {
        private readonly Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> _factory;

        public WebApplicationFactoryClient(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory)
        {
            _factory = factory;
            Http = factory.CreateClient();
        }

        public HttpClient Http { get; }

        public IServiceProvider Services => _factory.Services;

        public void Dispose() => Http.Dispose();
    }
}
