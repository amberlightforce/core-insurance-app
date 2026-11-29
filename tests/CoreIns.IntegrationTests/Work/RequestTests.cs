using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace CoreIns.IntegrationTests.Work;

/// <summary>
/// BO-WRK-09: back-office requests: submit creates one activity with an SLA, reply completes it, request-info and the requester's answer,
/// withdraw, close, visibility and the conversion into a complaint.
/// </summary>
public sealed class RequestTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Uw = "Staff.Underwriter";
    private const string Admin = "Platform.Admin";
    private const string Requests = "/api/wrk/v1/requests";

    private readonly ApiHostFactory _factory = new(database.AppConnectionString);
    private HttpClient? _client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client => _client ??= _factory.CreateClient();

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task A_submitted_request_opens_one_activity_and_a_reply_answers_it_within_the_sla()
    {
        var obj = NewObject();
        var id = await SubmitAsync(obj, "ann");
        var got = await SendAsync(HttpMethod.Get, $"{Requests}/{id}", null, Uw, "ann");
        got.Response.StatusCode.ShouldBe(HttpStatusCode.OK, got.Body?.ToJsonString());
        var request = got.Body!["request"]!;
        request["status"]!.GetValue<string>().ShouldBe("OPEN");
        request["queue"]!.GetValue<string>().ShouldBe("REQUESTS");
        request["slaStatus"]!.GetValue<string>().ShouldBe("RUNNING");
        request["number"]!.GetValue<string>().ShouldStartWith("REQ-");
        request["messages"]!.AsArray().Count.ShouldBe(1);

        // The activity exists in the work inbox and is open.
        var activityId = request["activityId"]!.GetValue<string>();
        var activity = await SendAsync(HttpMethod.Get, $"/api/wrk/v1/activities/{activityId}", null, Admin, "adm");
        activity.Response.StatusCode.ShouldBe(HttpStatusCode.OK, activity.Body?.ToJsonString());

        // The requester cannot answer their own request; another user can.
        (await SendAsync(HttpMethod.Post, Requests + "/reply", new { id, text = "self" }, Uw, "ann")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var replied = await SendAsync(HttpMethod.Post, Requests + "/reply", new { id, text = "Done, see the policy." }, Uw, "bob");
        replied.Response.StatusCode.ShouldBe(HttpStatusCode.OK, replied.Body?.ToJsonString());
        replied.Body!["request"]!["status"]!.GetValue<string>().ShouldBe("ANSWERED");
        replied.Body["request"]!["slaStatus"]!.GetValue<string>().ShouldBe("MET");
        (await Activity(activityId)).ShouldBe("COMPLETED");

        // A second reply is refused; the requester closes the answered request.
        (await SendAsync(HttpMethod.Post, Requests + "/reply", new { id, text = "again" }, Uw, "bob")).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var closed = await SendAsync(HttpMethod.Post, Requests + "/close", new { id }, Uw, "ann");
        closed.Response.StatusCode.ShouldBe(HttpStatusCode.OK, closed.Body?.ToJsonString());
        closed.Body!["request"]!["status"]!.GetValue<string>().ShouldBe("CLOSED");
        closed.Body["request"]!["finalStatus"]!.GetValue<string>().ShouldBe("CLOSED");
    }

    [Fact]
    public async Task Requesting_information_waits_for_the_requester_whose_answer_reopens_the_request()
    {
        var id = await SubmitAsync(NewObject(), "ann");
        (await SendAsync(HttpMethod.Post, Requests + "/request-info", new { id, text = "Which risk address?" }, Uw, "bob")).Body!["request"]!["status"]!
            .GetValue<string>().ShouldBe("INFO_REQUESTED");

        var provided = await SendAsync(HttpMethod.Post, Requests + "/reply", new { id, text = "Athens office" }, Uw, "ann");
        provided.Response.StatusCode.ShouldBe(HttpStatusCode.OK, provided.Body?.ToJsonString());
        provided.Body!["request"]!["status"]!.GetValue<string>().ShouldBe("OPEN");
        provided.Body["request"]!["messages"]!.AsArray().Select(m => m!["kind"]!.GetValue<string>()).ShouldBe(["SUBMITTED", "INFO_REQUEST", "INFO_PROVIDED"]);
    }

    [Fact]
    public async Task Only_the_requester_withdraws_and_only_before_an_answer_and_it_cancels_the_activity()
    {
        var id = await SubmitAsync(NewObject(), "ann");
        (await SendAsync(HttpMethod.Post, Requests + "/withdraw", new { id }, Uw, "bob")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var withdrawn = await SendAsync(HttpMethod.Post, Requests + "/withdraw", new { id, text = "no longer needed" }, Uw, "ann");
        withdrawn.Response.StatusCode.ShouldBe(HttpStatusCode.OK, withdrawn.Body?.ToJsonString());
        withdrawn.Body!["request"]!["finalStatus"]!.GetValue<string>().ShouldBe("WITHDRAWN");
        (await Activity(withdrawn.Body["request"]!["activityId"]!.GetValue<string>())).ShouldBe("CANCELLED");
        (await SendAsync(HttpMethod.Post, Requests + "/withdraw", new { id }, Uw, "ann")).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var answered = await SubmitAsync(NewObject(), "ann");
        await SendAsync(HttpMethod.Post, Requests + "/reply", new { id = answered, text = "ok" }, Uw, "bob");
        (await SendAsync(HttpMethod.Post, Requests + "/withdraw", new { id = answered }, Uw, "ann")).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Closing_an_unanswered_request_needs_a_reason_and_staff_may_reject_it()
    {
        var id = await SubmitAsync(NewObject(), "ann");
        (await SendAsync(HttpMethod.Post, Requests + "/close", new { id }, Uw, "bob")).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await SendAsync(HttpMethod.Post, Requests + "/close", new { id, text = "x" }, Uw, "ann")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var rejected = await SendAsync(HttpMethod.Post, Requests + "/close", new { id, outcome = "REJECTED", text = "Not allowed by the product rules." }, Uw, "bob");
        rejected.Response.StatusCode.ShouldBe(HttpStatusCode.OK, rejected.Body?.ToJsonString());
        rejected.Body!["request"]!["finalStatus"]!.GetValue<string>().ShouldBe("REJECTED");
    }

    [Fact]
    public async Task List_filters_by_status_and_object_and_a_dry_run_submit_stores_nothing()
    {
        var obj = NewObject();
        var id = await SubmitAsync(obj, "ann");
        var listed = await SendAsync(HttpMethod.Get, $"{Requests}?objectRef={obj}&status=OPEN", null, Uw, "bob");
        listed.Response.StatusCode.ShouldBe(HttpStatusCode.OK, listed.Body?.ToJsonString());
        listed.Body!["items"]!.AsArray().Select(i => i!["request"]!["id"]!.GetValue<string>()).ShouldBe([id]);
        (await SendAsync(HttpMethod.Get, $"{Requests}?objectRef={obj}&status=CLOSED", null, Uw, "bob")).Body!["items"]!.AsArray().Count.ShouldBe(0);

        var other = NewObject();
        var dry = await SendAsync(HttpMethod.Post, Requests + "/submit", Body(other), Uw, "ann", dryRun: true);
        dry.Response.StatusCode.ShouldBe(HttpStatusCode.OK, dry.Body?.ToJsonString());
        (await SendAsync(HttpMethod.Get, $"{Requests}?objectRef={other}", null, Uw, "bob")).Body!["items"]!.AsArray().Count.ShouldBe(0);
    }

    [Fact]
    public async Task Invalid_input_and_foreign_roles_are_refused()
    {
        (await SendAsync(HttpMethod.Post, Requests + "/submit", new { requestType = "lower case", objectRef = NewObject(), subject = "s", body = "b" }, Uw, "ann"))
            .Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Post, Requests + "/submit", new { requestType = "COVER_CHANGE", objectRef = "nonsense", subject = "s", body = "b" }, Uw, "ann"))
            .Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Post, Requests + "/submit", Body(NewObject()), "Staff.Nobody", "zed")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Get, $"{Requests}/{Guid.NewGuid()}", null, Uw, "bob")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_request_becomes_a_complaint_through_the_compliance_contract_and_closes()
    {
        var id = await SubmitAsync(NewObject(), "ann");
        (await SendAsync(HttpMethod.Post, Requests + "/to-complaint", new { id }, Uw, "bob")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var converted = await SendAsync(HttpMethod.Post, Requests + "/to-complaint", new { id, description = "The customer is unhappy with the answer." }, "Staff.ComplianceOfficer", "carl");
        converted.Response.StatusCode.ShouldBe(HttpStatusCode.OK, converted.Body?.ToJsonString());
        var request = converted.Body!["request"]!;
        request["status"]!.GetValue<string>().ShouldBe("CONVERTED");
        request["complaintId"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        request["complaintNumber"]!.GetValue<string>().ShouldStartWith("CMP-");
        (await Activity(request["activityId"]!.GetValue<string>())).ShouldBe("COMPLETED");
    }

    private static string NewObject() => $"POL/Policy/{Guid.NewGuid()}";

    private static object Body(string objectRef) => new { requestType = "COVER_CHANGE", objectRef, subject = "Add windscreen cover", body = "Please add windscreen cover from next month." };

    private async Task<string> SubmitAsync(string objectRef, string user)
    {
        var created = await SendAsync(HttpMethod.Post, Requests + "/submit", Body(objectRef), Uw, user);
        created.Response.StatusCode.ShouldBe(HttpStatusCode.OK, created.Body?.ToJsonString());
        return created.Body!["request"]!["id"]!.GetValue<string>();
    }

    private async Task<string> Activity(string id)
    {
        var activity = await SendAsync(HttpMethod.Get, $"/api/wrk/v1/activities/{id}", null, Admin, "adm");
        activity.Response.StatusCode.ShouldBe(HttpStatusCode.OK, activity.Body?.ToJsonString());
        return activity.Body!.ToJsonString().Contains("\"COMPLETED\"", StringComparison.Ordinal) ? "COMPLETED"
            : activity.Body.ToJsonString().Contains("\"CANCELLED\"", StringComparison.Ordinal) ? "CANCELLED" : "OPEN";
    }

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(
        HttpMethod method, string path, object? body, string roles, string user, bool dryRun = false)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        request.Headers.AcceptLanguage.ParseAdd("en");
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (dryRun)
        {
            request.Headers.Add("X-Dry-Run", "true");
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }
}
