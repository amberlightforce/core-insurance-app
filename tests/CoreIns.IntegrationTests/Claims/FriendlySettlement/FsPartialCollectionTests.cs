using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Contracts.Events;
using CoreIns.Modules.Claims.Events;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.Testing.Contracts.Fakes.Policy;
using Microsoft.Extensions.DependencyInjection;
using static CoreIns.IntegrationTests.Claims.ClaimsMoney;

namespace CoreIns.IntegrationTests.Claims.FriendlySettlement;

/// <summary>
/// BO-CLM-15: a RECEIVABLE FS net collected in parts (BIL <c>CashAllocated</c>): pro rata line shares, settle on full collection,
/// replay and over-collection guards, and the statement-line evidence of the own leg.
/// </summary>
public sealed class FsPartialCollectionTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private readonly string Insurer = Guid.NewGuid().ToString("D");
    private readonly FakePolicyPolicyService _policies = new();
    private readonly FakeReceivables _receivables = new();
    private ClaimsSlice _slice = null!;
    private ClaimsMoney _money = null!;

    public ValueTask InitializeAsync()
    {
        _slice = new ClaimsSlice(
            database.AppConnectionString,
            services =>
            {
                services.AddSingleton<IPolicyPolicyService>(_policies);
                services.AddSingleton<IBillingReceivableService>(_receivables);
            },
            new Dictionary<string, string?>
            {
                ["FriendlySettlement:Stub:OwnInsurerCode"] = "OWN-INSURER",
                ["FriendlySettlement:Stub:MemberCodes:0"] = "OWN-INSURER",
                ["FriendlySettlement:Stub:MemberCodes:1"] = Insurer,
            });
        _money = new ClaimsMoney(_slice.Factory, _slice.Client, database.SuperuserConnectionString);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private async Task<JsonNode> PostAsync(string path, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var (response, json) = await _money.SendAsync(HttpMethod.Post, path, body, Manager, ManagerUser);
        response.StatusCode.ShouldBe(expected, json?.ToJsonString());
        return json!;
    }

    /// <summary>Own leg only (1,200 receivable, submitted); returns the loss month.</summary>
    private async Task<string> OwnLegAsync(double daysAgo)
    {
        var own = await _money.OpenClaimAsync(ClaimsSlice.Fnol(_slice.Policy(), ClaimsSlice.DaysAgo(daysAgo)));
        await database.ExecuteAsSuperuserAsync(
            $"UPDATE clm.claim SET fault_insured_pct=0, fault_source='JOINT_REPORT', counterparty_insurer_party_id='{Insurer}', "
            + $"joint_accident_report=true, vehicle_count=2, accident_in_greece=true WHERE claim_id='{own.ClaimId}'", ClaimsSlice.Ct);
        await _money.BuildAndSubmitAsync(own, [Reserve(own, 1200m)]);
        var evaluated = await PostAsync("/api/clm/v1/friendly-settlements/evaluate", new { claimId = own.ClaimId });
        var opened = await PostAsync("/api/clm/v1/friendly-settlements/open-own-settlement",
            new { fsCaseId = evaluated.Text("fsCase.fsCaseId"), expectedRecordVersion = evaluated["fsCase"]!["recordVersion"]!.GetValue<int>() });
        await PostAsync("/api/clm/v1/friendly-settlements/submit",
            new { fsCaseId = evaluated.Text("fsCase.fsCaseId"), expectedRecordVersion = opened["fsCase"]!["recordVersion"]!.GetValue<int>() });
        return (await _money.ScalarAsync<string>($"SELECT to_char(loss_date, 'YYYY-MM') FROM clm.claim WHERE claim_id='{own.ClaimId}'"))!;
    }

    private JsonNode NetOf(JsonNode statement) => statement["nets"]!.AsArray().Single(n => n!.Text("counterpartyCode") == Insurer || n.Text("counterpartyPartyId") == Insurer)!;

    private static object PeriodOf(string month)
    {
        var first = DateOnly.ParseExact(month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return new { from = first.ToString("yyyy-MM-dd"), to = first.AddMonths(1).ToString("yyyy-MM-dd") };
    }

    private async Task<(string StatementId, Guid ReceivableId)> RequestedNetAsync(double daysAgo)
    {
        var month = await OwnLegAsync(daysAgo);
        var imported = await PostAsync("/api/clm/v1/friendly-settlements/import-statement", new { period = PeriodOf(month), counterpartyCode = Insurer });
        var statement = imported["statement"]!;
        statement.Text("reconciliation").ShouldBe("MATCHED");
        NetOf(statement).Text("direction").ShouldBe("RECEIVABLE");
        var id = statement.Text("fsStatementId");
        var approved = await PostAsync("/api/clm/v1/friendly-settlements/approve-net",
            new { fsStatementId = id, counterpartyCode = Insurer, expectedRecordVersion = statement["recordVersion"]!.GetValue<int>(), expectedNet = Money(1200m) });
        approved.Text("net.status").ShouldBe("REQUESTED");
        approved.Text("net.bilReferenceType").ShouldBe("RECEIVABLE");
        return (NetOf(statement).Text("statementRef"), _receivables.LastId);
    }

    [Fact]
    public async Task Partial_then_full_collection_settles_the_net_pro_rata_and_closes_it_once()
    {
        var (statementId, receivableId) = await RequestedNetAsync(3);
        var first = Guid.NewGuid();

        await AllocateAsync(statementId, receivableId, 500m, first);
        (await _money.ScalarAsync<string>($"SELECT status FROM clm.fs_statement WHERE fs_statement_id='{statementId}'")).ShouldBe("REQUESTED");
        (await _money.ScalarAsync<decimal>($"SELECT collected_amount FROM clm.fs_statement WHERE fs_statement_id='{statementId}'")).ShouldBe(500m);
        (await _money.ScalarAsync<decimal>($"SELECT collected_amount FROM clm.fs_statement_line WHERE fs_statement_id='{statementId}' AND direction='RECEIVABLE'")).ShouldBe(500m);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.fs_case WHERE status='RECONCILED' AND counterparty_insurer_party_id='{Insurer}'")).ShouldBe(0);

        // A replayed allocation is not counted twice.
        await AllocateAsync(statementId, receivableId, 500m, first);
        (await _money.ScalarAsync<decimal>($"SELECT collected_amount FROM clm.fs_statement WHERE fs_statement_id='{statementId}'")).ShouldBe(500m);

        await AllocateAsync(statementId, receivableId, 700m, Guid.NewGuid());
        (await _money.ScalarAsync<string>($"SELECT status FROM clm.fs_statement WHERE fs_statement_id='{statementId}'")).ShouldBe("SETTLED");
        (await _money.ScalarAsync<decimal>($"SELECT collected_amount FROM clm.fs_statement WHERE fs_statement_id='{statementId}'")).ShouldBe(1200m);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.fs_case WHERE status='RECONCILED' AND counterparty_insurer_party_id='{Insurer}'")).ShouldBe(1);
        (await _money.ScalarAsync<long>($"SELECT count(*) FROM clm.recovery WHERE type='FRIENDLY_SETTLEMENT' AND fs_statement_id='{statementId}' AND status='CLOSED'")).ShouldBe(1);
        (await _money.ScalarAsync<decimal>($"SELECT collected_amount FROM clm.fs_statement_line WHERE fs_statement_id='{statementId}'")).ShouldBe(1200m);
    }

    [Fact]
    public async Task Over_collection_is_refused_and_leaves_the_net_unchanged()
    {
        var (statementId, receivableId) = await RequestedNetAsync(5);
        await AllocateAsync(statementId, receivableId, 1000m, Guid.NewGuid());
        await AllocateAsync(statementId, receivableId, 300m, Guid.NewGuid()); // 1,300 > 1,200

        (await _money.ScalarAsync<string>($"SELECT status FROM clm.fs_statement WHERE fs_statement_id='{statementId}'")).ShouldBe("REQUESTED");
        (await _money.ScalarAsync<decimal>($"SELECT collected_amount FROM clm.fs_statement WHERE fs_statement_id='{statementId}'")).ShouldBe(1000m);

        await AllocateAsync(statementId, receivableId, 200m, Guid.NewGuid());
        (await _money.ScalarAsync<string>($"SELECT status FROM clm.fs_statement WHERE fs_statement_id='{statementId}'")).ShouldBe("SETTLED");
    }

    [Fact]
    public async Task Statement_line_evidence_resolves_to_exactly_the_recovery_of_its_case()
    {
        var month = await OwnLegAsync(8);
        var imported = await PostAsync("/api/clm/v1/friendly-settlements/import-statement", new { period = PeriodOf(month), counterpartyCode = Insurer });
        var statementId = NetOf(imported["statement"]!).Text("statementRef");
        (await _money.ScalarAsync<long>(
            "SELECT count(*) FROM clm.fs_statement_line l JOIN clm.fs_case c ON c.fs_case_id = l.fs_case_id AND c.recovery_id = l.recovery_id "
            + $"WHERE l.fs_statement_id='{statementId}' AND l.match_status='MATCHED'")).ShouldBe(1);
        (await _money.ScalarAsync<long>(
            "SELECT count(*) FROM clm.transaction_set WHERE evidence_kind='FS_STATEMENT_LINE' AND evidence_ref IN "
            + $"(SELECT fs_statement_line_id::text FROM clm.fs_statement_line WHERE fs_statement_id='{statementId}')")).ShouldBe(1);
        (await _money.ScalarAsync<decimal>(
            "SELECT t.amount FROM clm.financial_transaction t JOIN clm.transaction_set s ON s.set_id = t.set_id WHERE s.evidence_kind='FS_STATEMENT_LINE' AND s.evidence_ref IN "
            + $"(SELECT fs_statement_line_id::text FROM clm.fs_statement_line WHERE fs_statement_id='{statementId}')")).ShouldBe(1200m);
    }

    /// <summary>The BIL consumer path: <c>CashAllocated</c> for the net receivable, handled in a scope like the worker would.</summary>
    private async Task AllocateAsync(string statementId, Guid receivableId, decimal amount, Guid allocationId)
    {
        #pragma warning disable CA2000 // the scope is left to the host: disposing it after a manual commit trips DbSession's own teardown order
        var scope = _slice.Factory.Services.CreateAsyncScope();
#pragma warning restore CA2000
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<RequestContext>();
        context.LegalEntity = LegalEntityCode.Parse("GR-TEST");
        context.Jurisdiction = Jurisdiction.Parse("GR");
        context.Actor = ActorRef.Service("bil-test");
        context.Roles = [];
        context.ConfigurationHash = ConfigurationHash.Parse(new string('a', 64));
        _ = services.GetRequiredService<CoreIns.Modules.Claims.Persistence.ClaimsDbContext>();
        var session = services.GetRequiredService<DbSession>();
        await session.BeginTransactionAsync(Ct);
        await services.GetRequiredService<FsReceivableCollectedHandler>().HandleAsync(null!, new CashAllocatedV1
        {
            ReceiptId = PaymentId.New(), Allocations = [], ArrearsCleared = [], DownPayment = false,
            ReceivableId = receivableId, ReceivableAmount = new Money(amount, Currency.EUR), AllocationId = allocationId,
            StatementRef = statementId, SourceType = "FS_CLEARING",
        }, Ct);
        await session.CommitAsync(Ct);
    }

    private static CancellationToken Ct => ClaimsSlice.Ct;

    private sealed class FakeReceivables : IBillingReceivableService
    {
        public Guid LastId { get; private set; }

        public Task<ReceivableRegisterResponse> RegisterAsync(ReceivableRegisterRequest request, CommandOptions options, CancellationToken cancellationToken = default)
        {
            LastId = Guid.NewGuid();
            return Task.FromResult(new ReceivableRegisterResponse { ReceivableId = LastId, BillingAccountId = BillingAccountId.New(), PaymentReference = "PR-" + LastId.ToString("N")[..8] });
        }

        public Task<ReceivableGetResponse> GetAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ReceivableListPage> ListAsync(BillingAccountId? billingAccountId = null, PartyId? counterpartyPartyId = null, ClaimId? claimId = null, Guid? recoveryId = null,
            string? statementRef = null, string? paymentReference = null, ReceivableSourceType? sourceType = null, ReceivableStatus? status = null, string? cursor = null, int? limit = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
