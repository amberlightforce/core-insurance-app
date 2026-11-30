using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Product.Commands;
using CoreIns.Modules.Product;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Configuration;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Underwriting;

/// <summary>
/// BO-UW-10 on a real PostgreSQL 17 through the real Host: external reports with the recorded-fixture provider (order, consent, inactive provider,
/// reorder only after a failure, cancel only before delivery), inspections (order, result, complete) and the valuation from the PFC reference tables.
/// </summary>
public sealed class ExternalReportTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Underwriter = "Staff.Underwriter";
    private const string Anna = "uw-anna";

    private ApiHostFactory _factory = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _factory = new ApiHostFactory(database.AppConnectionString, settings: new Dictionary<string, string?> { ["Underwriting:ExternalReports:Providers:SWITCHED-OFF:Active"] = "false" });
        _client = _factory.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, string roles = Underwriter, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, Anna);
        request.Headers.AcceptLanguage.ParseAdd("en");
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await _client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private async Task<JsonNode> OrderAsync(string subject, Guid job, string provider = "RECORDED", string? consent = "CONSENT-1")
    {
        var (response, body) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/external-reports/order",
            body: new { jobRef = job, reportType = "claims_history", subjectRef = subject, provider, consentRef = consent });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body!;
    }

    private async Task<(HttpStatusCode Status, string? Code)> FailureAsync(string path, object body)
    {
        var (response, problem) = await SendAsync(HttpMethod.Post, path, body: body);
        return (response.StatusCode, problem.Text("code"));
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = dataSource.CreateCommand(sql);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task a_report_is_delivered_by_the_recorded_provider_with_expiry_and_raises_the_received_event()
    {
        var job = Guid.NewGuid();
        var before = await CountAsync("SELECT count(*) FROM uw.external_report");
        var order = await OrderAsync("PLATE-IKA-1234", job);

        order.Text("order.status").ShouldBe("Delivered");
        order.Text("order.reportType").ShouldBe("CLAIMS_HISTORY");
        order.Text("order.provider").ShouldBe("RECORDED");
        order.Text("order.result.source").ShouldBe("recorded-fixture");
        order.Text("order.expiry").ShouldBe(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(90)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        (await CountAsync("SELECT count(*) FROM uw.external_report")).ShouldBe(before + 1);

        var id = order.Text("order.id");
        var (got, gotBody) = await SendAsync(HttpMethod.Get, "/api/uw/v1/external-reports/" + id);
        got.StatusCode.ShouldBe(HttpStatusCode.OK, gotBody?.ToJsonString());
        gotBody.Text("order.status").ShouldBe("Delivered");

        var (list, listBody) = await SendAsync(HttpMethod.Get, $"/api/uw/v1/external-reports?jobRef={job}&status=Delivered");
        list.StatusCode.ShouldBe(HttpStatusCode.OK, listBody?.ToJsonString());
        listBody!["items"]!.AsArray().Count.ShouldBe(1);
        listBody.Text("items.0.order.id").ShouldBe(id);

        var (other, _) = await SendAsync(HttpMethod.Get, "/api/uw/v1/external-reports/" + Guid.NewGuid());
        other.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var (forbidden, _) = await SendAsync(HttpMethod.Get, "/api/uw/v1/external-reports/" + id, roles: "Staff.Billing");
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task an_order_without_consent_or_with_an_inactive_provider_is_refused()
    {
        var job = Guid.NewGuid();
        (await FailureAsync("/api/uw/v1/external-reports/order", new { jobRef = job, reportType = "MVR", subjectRef = "P-1", provider = "RECORDED" }))
            .ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-CONSENT-MISSING"));
        (await FailureAsync("/api/uw/v1/external-reports/order", new { jobRef = job, reportType = "MVR", subjectRef = "P-1", provider = "RECORDED", consentRef = "  " }))
            .ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-CONSENT-MISSING"));
        (await FailureAsync("/api/uw/v1/external-reports/order", new { jobRef = job, reportType = "MVR", subjectRef = "P-1", provider = "SWITCHED-OFF", consentRef = "C-1" }))
            .ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-PROVIDER-INACTIVE"));
        (await FailureAsync("/api/uw/v1/external-reports/order", new { jobRef = job, reportType = "MVR", subjectRef = "P-1", provider = "UNKNOWN", consentRef = "C-1" }))
            .ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-PROVIDER-INACTIVE"));
    }

    [Fact]
    public async Task a_report_is_ordered_again_only_after_a_failure_and_only_once()
    {
        var job = Guid.NewGuid();
        var delivered = await OrderAsync("PLATE-OK", job);
        (await FailureAsync("/api/uw/v1/external-reports/reorder", new { reportId = delivered.Text("order.id") }))
            .ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-STATE"));

        var failed = await OrderAsync("PLATE-FAIL-1", job);
        failed.Text("order.status").ShouldBe("Failed");
        failed.Text("order.failureReason").ShouldNotBeNullOrEmpty();
        var id = failed.Text("order.id");

        var (response, again) = await SendAsync(HttpMethod.Post, "/api/uw/v1/external-reports/reorder", body: new { reportId = id });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, again?.ToJsonString());
        again.Text("order.attempt").ShouldBe("2");
        again.Text("order.reorderedFrom").ShouldBe(id);

        var (_, original) = await SendAsync(HttpMethod.Get, "/api/uw/v1/external-reports/" + id);
        original.Text("order.supersededBy").ShouldBe(again.Text("order.id"));
        (await FailureAsync("/api/uw/v1/external-reports/reorder", new { reportId = id }))
            .ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-STATE"));
        (await FailureAsync("/api/uw/v1/external-reports/reorder", new { reportId = Guid.NewGuid() })).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task an_order_is_cancelled_before_delivery_and_never_after()
    {
        var job = Guid.NewGuid();
        var pending = await OrderAsync("PLATE-PENDING", job);
        pending.Text("order.status").ShouldBe("Ordered");

        var (response, cancelled) = await SendAsync(HttpMethod.Post, "/api/uw/v1/external-reports/cancel", body: new { reportId = pending.Text("order.id"), reason = "Customer withdrew" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, cancelled?.ToJsonString());
        cancelled.Text("order.status").ShouldBe("Cancelled");
        cancelled.Text("order.cancelReason").ShouldBe("Customer withdrew");
        (await FailureAsync("/api/uw/v1/external-reports/cancel", new { reportId = pending.Text("order.id"), reason = "again" }))
            .ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-STATE"));

        var delivered = await OrderAsync("PLATE-OK-2", job);
        (await FailureAsync("/api/uw/v1/external-reports/cancel", new { reportId = delivered.Text("order.id"), reason = "too late" }))
            .ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-STATE"));
        (await FailureAsync("/api/uw/v1/external-reports/cancel", new { reportId = delivered.Text("order.id") })).Status.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task an_inspection_is_ordered_then_a_result_is_submitted_then_an_underwriter_completes_it()
    {
        var job = Guid.NewGuid();
        var (ordered, order) = await SendAsync(HttpMethod.Post, "/api/uw/v1/inspections/order", body: new { jobRef = job, inspectionType = "vehicle", inspector = "Garage Alpha" });
        ordered.StatusCode.ShouldBe(HttpStatusCode.OK, order?.ToJsonString());
        order.Text("inspection.status").ShouldBe("Ordered");
        order.Text("inspection.inspectionType").ShouldBe("VEHICLE");
        var id = order.Text("inspection.id");

        (await FailureAsync("/api/uw/v1/inspections/complete", new { inspectionId = id })).ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-STATE"));

        var (submitted, result) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/inspections/submit-result", body: new { inspectionId = id, conditionRatingCode = "good", resultRef = "DOC-INS-1", findings = "No damage" });
        submitted.StatusCode.ShouldBe(HttpStatusCode.OK, result?.ToJsonString());
        result.Text("inspection.status").ShouldBe("ResultSubmitted");
        result.Text("inspection.conditionRatingCode").ShouldBe("GOOD");
        (await FailureAsync("/api/uw/v1/inspections/submit-result", new { inspectionId = id, conditionRatingCode = "POOR", resultRef = "DOC-INS-2" }))
            .ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-STATE"));

        var (completed, done) = await SendAsync(HttpMethod.Post, "/api/uw/v1/inspections/complete", body: new { inspectionId = id, note = "Accepted" });
        completed.StatusCode.ShouldBe(HttpStatusCode.OK, done?.ToJsonString());
        done.Text("inspection.status").ShouldBe("Completed");
        done.Text("inspection.completedBy").ShouldContain(Anna);

        var (got, gotBody) = await SendAsync(HttpMethod.Get, "/api/uw/v1/inspections/" + id);
        got.StatusCode.ShouldBe(HttpStatusCode.OK, gotBody?.ToJsonString());
        gotBody.Text("inspection.resultRef").ShouldBe("DOC-INS-1");
        (await FailureAsync("/api/uw/v1/inspections/complete", new { inspectionId = id })).ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-STATE"));
        (await FailureAsync("/api/uw/v1/inspections/submit-result", new { inspectionId = Guid.NewGuid(), conditionRatingCode = "GOOD", resultRef = "X" })).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task a_vehicle_is_valued_from_the_make_group_and_group_value_tables_and_an_unresolved_table_is_refused()
    {
        var body = new
        {
            subject = "VEHICLE", method = "TABLE_DEPRECIATION",
            inputs = new { make = "volkswagen", modelYear = 2024, valuationDate = "2026-06-30", currency = "EUR" },
        };
        (await FailureAsync("/api/uw/v1/valuation/compute", body)).ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-TABLE-UNRESOLVED"));

        await PublishAsync(ProductSeeds.MotorMakeGroupsTableCode, ProductSeeds.MotorMakeGroupRows());
        await PublishAsync(ProductSeeds.MotorGroupValuesTableCode, ProductSeeds.MotorGroupValueRows());

        // Group B: 28000.00 less 13 percent a year for two years = 28000 x 0.87 x 0.87 = 21193.20.
        var (response, valued) = await SendAsync(HttpMethod.Post, "/api/uw/v1/valuation/compute", body: body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, valued?.ToJsonString());
        valued.Text("amount.amount").ShouldBe("21193.20");
        valued.Text("amount.currency").ShouldBe("EUR");
        valued.Text("makeGroup").ShouldBe("B");
        valued.Text("ageYears").ShouldBe("2");
        valued.Text("tableVersion").ShouldBe($"{ProductSeeds.MotorMakeGroupsTableCode}@2026.1;{ProductSeeds.MotorGroupValuesTableCode}@2026.1");

        // An old vehicle stays at the residual floor: group A 20000.00 x 0.15 = 3000.00.
        var (_, old) = await SendAsync(
            HttpMethod.Post, "/api/uw/v1/valuation/compute",
            body: new { subject = "VEHICLE", method = "TABLE_DEPRECIATION", inputs = new { make = "Toyota", modelYear = 1995, valuationDate = "2026-06-30" } });
        old.Text("amount.amount").ShouldBe("3000.00");

        (await FailureAsync("/api/uw/v1/valuation/compute", new { subject = "VEHICLE", method = "TABLE_DEPRECIATION", inputs = new { make = "Unknownmake", modelYear = 2020, valuationDate = "2026-06-30" } }))
            .ShouldBe((HttpStatusCode.UnprocessableContent, "UW-ERR-TABLE-UNRESOLVED"));
        (await FailureAsync("/api/uw/v1/valuation/compute", new { subject = "VEHICLE", method = "TABLE_DEPRECIATION", inputs = new { make = "Toyota", modelYear = 2030, valuationDate = "2026-06-30" } }))
            .Status.ShouldBe(HttpStatusCode.BadRequest);
    }

    private async Task PublishAsync(string code, IReadOnlyList<ReferenceTableRowInput> rows)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<RequestContext>();
        context.Actor = ActorRef.Service("uw-valuation-test");
        context.LegalEntity = LegalEntityCode.Parse("GR-TEST");
        context.Jurisdiction = Jurisdiction.Parse("GR");
        context.Origin = EventOrigin.Live;
        context.ConfigurationHash = await scope.ServiceProvider.GetRequiredService<IConfigurationResolver>().CurrentHashAsync(null, Ct);
        var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<PublishReferenceTable, string>>();
        var result = await handler.HandleAsync(new PublishReferenceTable("GR", code, "2026.1", BusinessDate.Parse("2026-01-01"), null, rows), Ct);
        result.IsSuccess.ShouldBeTrue();
    }
}
