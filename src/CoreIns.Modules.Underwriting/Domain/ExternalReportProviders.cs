using System.Text.Json;
using CoreIns.SharedKernel.Json;

namespace CoreIns.Modules.Underwriting.Domain;

/// <summary>States of an external report order (<c>uw.external_report.status</c>).</summary>
internal static class ExternalReportStatus
{
    public const string Ordered = "Ordered";
    public const string Delivered = "Delivered";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";

    public static readonly string[] All = [Ordered, Delivered, Failed, Cancelled];
}

/// <summary>What the provider is asked for.</summary>
/// <param name="ReportType">Report type code.</param>
/// <param name="SubjectRef">The subject (party reference, plate or VIN).</param>
/// <param name="ConsentRef">The consent the enquiry rests on.</param>
/// <param name="Today">Today (from the clock), for expiry.</param>
internal sealed record ProviderOrder(string ReportType, string SubjectRef, string ConsentRef, DateOnly Today);

/// <summary>How the provider answered: delivered with a result, failed, or still pending.</summary>
internal sealed record ProviderOutcome
{
    public required string Kind { get; init; }

    public JsonElement? Result { get; init; }

    public DateOnly? Expiry { get; init; }

    public string? FailureReason { get; init; }

    public static ProviderOutcome Delivered(JsonElement result, DateOnly? expiry) => new() { Kind = ExternalReportStatus.Delivered, Result = result, Expiry = expiry };

    public static ProviderOutcome Failed(string reason) => new() { Kind = ExternalReportStatus.Failed, FailureReason = reason };

    public static ProviderOutcome Pending() => new() { Kind = ExternalReportStatus.Ordered };
}

/// <summary>
/// The connector to one external report provider (REQ-UW-185..199). Real connectors (credit bureau, motor history) implement it and are registered
/// beside <see cref="RecordedFixtureReportProvider"/>; the order is placed synchronously in the command's transaction.
/// TODO(hardening): asynchronous providers (a pending order completed by a callback or poll) and retries with backoff.
/// </summary>
internal interface IExternalReportProvider
{
    /// <summary>Provider code, as given on the order.</summary>
    string Code { get; }

    /// <summary>Places the order.</summary>
    Task<ProviderOutcome> OrderAsync(ProviderOrder order, CancellationToken cancellationToken);
}

/// <summary>
/// The provider of recorded fixtures (code <c>RECORDED</c>): no live call. A subject containing <c>FAIL</c> fails, one containing <c>PENDING</c>
/// stays Ordered, any other is delivered with a recorded answer valid for <see cref="ValidityDays"/> days.
/// </summary>
internal sealed class RecordedFixtureReportProvider : IExternalReportProvider
{
    public const string ProviderCode = "RECORDED";

    public const int ValidityDays = 90;

    public string Code => ProviderCode;

    public Task<ProviderOutcome> OrderAsync(ProviderOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        var subject = order.SubjectRef.ToUpperInvariant();
        if (subject.Contains("FAIL", StringComparison.Ordinal))
        {
            return Task.FromResult(ProviderOutcome.Failed("The provider could not produce the report (recorded failure)."));
        }

        if (subject.Contains("PENDING", StringComparison.Ordinal))
        {
            return Task.FromResult(ProviderOutcome.Pending());
        }

        var result = JsonSerializer.SerializeToElement(new
        {
            source = "recorded-fixture",
            reportType = order.ReportType,
            subjectRef = order.SubjectRef,
            summary = (object)(order.ReportType.ToUpperInvariant() switch
            {
                "CLAIMS_HISTORY" => (object)new { claimsLast5Years = 1, atFaultClaims = 0 },
                "CREDIT" => new { score = 720, band = "GOOD" },
                "MVR" => new { licenceStatus = "VALID", points = 0 },
                _ => new { claimsLast5Years = 0, atFaultClaims = 0 },
            }),
        }, SharedKernelJson.Options);
        return Task.FromResult(ProviderOutcome.Delivered(result, order.Today.AddDays(ValidityDays)));
    }
}
