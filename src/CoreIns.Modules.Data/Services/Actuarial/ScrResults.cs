using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoreIns.Modules.Data.Commands;
using CoreIns.Modules.Data.Contracts.Api;
using CoreIns.Modules.Data.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace CoreIns.Modules.Data.Services.Actuarial;

/// <summary>
/// SCR and MCR results intake from the risk function (BO-DAT-09). The CSV is checked for completeness only; the layout and the data point list are
/// Unverified (D-REG), so a result set is never accepted in Production. Acceptance is by a second person: not the preparer.
/// </summary>
internal sealed partial class ScrResults(DataDbContext db, RequestContext context, IClock clock, IHostEnvironment environment)
{
    /// <summary>Data points that must be present (illustrative until the layout is confirmed, D-REG).</summary>
    public static readonly string[] Required = ["SCR", "MCR", "BSCR", "OPERATIONAL_RISK", "ELIGIBLE_OWN_FUNDS_SCR", "ELIGIBLE_OWN_FUNDS_MCR"];

    /// <summary>Data points that may be present.</summary>
    public static readonly string[] Optional = ["SCR_MARKET", "SCR_NONLIFE_UW", "SCR_HEALTH", "SCR_COUNTERPARTY", "SCR_LOSS_ABSORBING_CAPACITY"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("^[0-9]{4}(-Q[1-4])?$")]
    private static partial Regex PeriodPattern();

    private static DomainError Invalid(string message) => DomainError.Of(ModuleCode.DAT, PlatformErrors.Validation, message);

    private static DomainError NotFound() => DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "The SCR result set does not exist.");

    internal sealed record Point(string DataPoint, string Value);

    /// <summary>Parses and checks a result file: the data points read and the findings.</summary>
    public static (List<Point> Points, List<ScrCompletenessFinding> Findings) Check(string file)
    {
        var findings = new List<ScrCompletenessFinding>();
        var points = new List<Point>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lines = file.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0 || !string.Equals(lines[0].Replace(" ", string.Empty, StringComparison.Ordinal), "dataPoint,value", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add(Finding(string.Empty, ScrCompletenessFinding.CodeValue.BadLine, ScrCompletenessFinding.SeverityValue.Error, "The first line must be the header \"dataPoint,value\"."));
            return (points, findings);
        }

        foreach (var line in lines.Skip(1))
        {
            var parts = line.Split(',');
            if (parts.Length != 2 || parts[0].Trim().Length == 0)
            {
                findings.Add(Finding(string.Empty, ScrCompletenessFinding.CodeValue.BadLine, ScrCompletenessFinding.SeverityValue.Error, "Each line must be \"dataPoint,value\"."));
                continue;
            }

            var name = parts[0].Trim().ToUpperInvariant();
            if (!seen.Add(name))
            {
                findings.Add(Finding(name, ScrCompletenessFinding.CodeValue.Duplicate, ScrCompletenessFinding.SeverityValue.Error, $"{name} appears more than once."));
                continue;
            }

            if (!decimal.TryParse(parts[1].Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                || value < 0m || value >= 1_000_000_000_000m || (value * 100m) % 1m != 0m)
            {
                findings.Add(Finding(name, ScrCompletenessFinding.CodeValue.InvalidValue, ScrCompletenessFinding.SeverityValue.Error, $"{name} must be a non-negative amount with at most 2 decimals."));
                continue;
            }

            if (!Required.Contains(name) && !Optional.Contains(name))
            {
                findings.Add(Finding(name, ScrCompletenessFinding.CodeValue.UnknownDataPoint, ScrCompletenessFinding.SeverityValue.Warning, $"{name} is not a known data point."));
            }

            points.Add(new Point(name, value.ToString("0.00", CultureInfo.InvariantCulture)));
        }

        foreach (var missing in Required.Where(r => !points.Any(p => p.DataPoint == r)))
        {
            if (!seen.Contains(missing))
            {
                findings.Add(Finding(missing, ScrCompletenessFinding.CodeValue.Missing, ScrCompletenessFinding.SeverityValue.Error, $"{missing} is missing."));
            }
        }

        return (points, findings);
    }

    private static ScrCompletenessFinding Finding(string point, ScrCompletenessFinding.CodeValue code, ScrCompletenessFinding.SeverityValue severity, string message) =>
        new() { DataPoint = point, Code = code, Severity = severity, Message = message };

    private static List<ScrCompletenessFinding> Findings(string json) => JsonSerializer.Deserialize<List<ScrCompletenessFinding>>(json, Json) ?? [];

    public async Task<Result<ScrResultsSubmitResponse>> SubmitAsync(ScrResultsSubmitRequest request, CancellationToken ct)
    {
        if (context.LegalEntity?.Value is not { } entity)
        {
            return DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "No legal entity in scope.");
        }

        var attestation = request.PreparerAttestation?.Trim();
        if (!string.Equals(request.Entity?.Trim(), entity, StringComparison.Ordinal))
        {
            return Invalid("entity must be the caller's legal entity.");
        }

        if (request.Period is null || !PeriodPattern().IsMatch(request.Period))
        {
            return Invalid("period must be a year (2026) or a quarter (2026-Q3).");
        }

        if (string.IsNullOrEmpty(attestation) || attestation.Length > 1000 || string.IsNullOrWhiteSpace(request.ResultFile) || request.ResultFile.Length > 200_000)
        {
            return Invalid("preparerAttestation (up to 1000 characters) and a result file (up to 200000 characters) are required.");
        }

        var (points, findings) = Check(request.ResultFile);
        var incomplete = findings.Any(f => f.Severity == ScrCompletenessFinding.SeverityValue.Error);
        var row = new ScrResultSetRow
        {
            ResultSetId = Guid.CreateVersion7(), LegalEntity = entity, Period = request.Period, Status = incomplete ? "INCOMPLETE" : "SUBMITTED",
            DataPoints = JsonSerializer.Serialize(points, Json), Findings = JsonSerializer.Serialize(findings, Json), FileSha256 = Sha256Hash.ComputeUtf8(request.ResultFile).Value,
            PreparerAttestation = attestation, PreparedBy = $"{context.Actor.KindCode}:{context.Actor.Id}",
            PreparedOnBehalfOf = context.OnBehalfOf is { } principal ? $"{principal.KindCode}:{principal.Id}" : null, SubmittedAt = clock.Now,
        };
        db.ScrResultSets.Add(row);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new ScrResultsSubmitResponse
        {
            ResultSetId = row.ResultSetId, CompletenessFindings = findings,
            Status = incomplete ? ScrResultsSubmitResponse.StatusValue.Incomplete : ScrResultsSubmitResponse.StatusValue.Submitted, LegalStatus = row.LegalStatus,
        };
    }

    public async Task<Result<ScrResultsAcceptResponse>> AcceptAsync(ScrResultsAcceptRequest request, CancellationToken ct)
    {
        if (context.LegalEntity?.Value is not { } entity)
        {
            return DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "No legal entity in scope.");
        }

        var comment = request.Comment?.Trim();
        if (comment is { Length: > 1000 })
        {
            return Invalid("comment must be at most 1000 characters.");
        }

        var row = await db.ScrResultSets.FirstOrDefaultAsync(r => r.ResultSetId == request.ResultSetId && r.LegalEntity == entity, ct).ConfigureAwait(false);
        if (row is null)
        {
            return NotFound();
        }

        if (row.Status == "ACCEPTED")
        {
            return DomainError.Of(ModuleCode.DAT, "STALE", "The result set is already accepted.");
        }

        if (row.Status == "INCOMPLETE")
        {
            return DomainError.Of(ModuleCode.DAT, "025", "The result set is incomplete: an SCR data point is missing or invalid.");
        }

        // D-REG: the layout is Unverified, so nothing is accepted in Production.
        if (environment.IsProduction())
        {
            return DomainError.Of(ModuleCode.DAT, "LAYOUT-UNVERIFIED", "The SCR layout is Unverified and a result set cannot be accepted in Production.");
        }

        var actors = MartActors.Keys(context);
        if (actors.Any(a => a == row.PreparedBy || a == row.PreparedOnBehalfOf))
        {
            return DomainError.Of(ModuleCode.DAT, "026", "The acceptor prepared this result set; a second person must accept it.");
        }

        row.Status = "ACCEPTED";
        row.AcceptedBy = actors[0];
        row.AcceptedAt = clock.Now;
        row.AcceptComment = comment;
        row.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return DomainError.Of(ModuleCode.DAT, "STALE", "The result set changed meanwhile.");
        }

        return new ScrResultsAcceptResponse { ResultSetId = row.ResultSetId, CompletenessFindings = Findings(row.Findings), Status = ScrResultsAcceptResponse.StatusValue.Accepted, AcceptedBy = row.AcceptedBy };
    }

    public async Task<Result<ScrResultsGetResponse>> GetAsync(string id, CancellationToken ct)
    {
        if (context.LegalEntity?.Value is not { } entity || !Guid.TryParse(id, out var guid))
        {
            return NotFound();
        }

        var row = await db.ScrResultSets.AsNoTracking().FirstOrDefaultAsync(r => r.ResultSetId == guid && r.LegalEntity == entity, ct).ConfigureAwait(false);
        if (row is null)
        {
            return NotFound();
        }

        var points = JsonSerializer.Deserialize<List<Point>>(row.DataPoints, Json) ?? [];
        return new ScrResultsGetResponse
        {
            ResultSetId = row.ResultSetId, Entity = row.LegalEntity, Period = row.Period, CompletenessFindings = Findings(row.Findings),
            Status = Enum.Parse<ScrResultsGetResponse.StatusValue>(row.Status, ignoreCase: true),
            DataPoints = [.. points.Select(p => new ScrResultsGetResponse.DataPointItem { DataPoint = p.DataPoint, Value = p.Value })],
            LegalStatus = row.LegalStatus, PreparedBy = row.PreparedBy, SubmittedAt = row.SubmittedAt, AcceptedBy = row.AcceptedBy, AcceptedAt = row.AcceptedAt,
        };
    }
}
