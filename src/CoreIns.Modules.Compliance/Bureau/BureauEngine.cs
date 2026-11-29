using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Modules.Compliance.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Compliance.Bureau;

/// <summary>Bureau settings. The lag threshold is not a legal value (OQ-017 is open), so it is reported as Unverified.</summary>
internal sealed class BureauOptions
{
    public const string Section = "Compliance:Bureau";

    /// <summary>How long a fact may wait for the bureau's acknowledgement before the status shows the lag as exceeded.</summary>
    public TimeSpan LagThreshold { get; set; } = TimeSpan.FromHours(24);
}

/// <summary>The two JSON documents the bureau operations answer with (contract: <c>submission</c> and <c>breaks</c>).</summary>
internal sealed record BureauOutcome(JsonNode Submission, JsonNode Breaks);

/// <summary>An insured-vehicle fact to record (what POL reports about a vehicle's cover).</summary>
internal sealed record BureauFactInput(
    Guid PolicyId, Guid? TermId, string PolicyNumber, string Plate, string FactType, BusinessDate CoverStart, BusinessDate? CoverEnd, string SourceKey);

/// <summary>
/// Motor bureau reporting (BO-CMP-08, REQ-CMP-002): insured-vehicle facts, transmission through the <see cref="IBureauAdapter"/>
/// port, the interim manual file (OQ-017), reconciliation and the migration hand-over. The bureau is external: with no adapter
/// bound (Production) a fact stays PENDING and transmission fails closed; the manual file layout is Unverified and refused in Production.
/// TODO(hardening): POL publishes no insured-vehicle event yet (PolicyBound carries no plates), so facts are recorded through
/// <see cref="RecordFactAsync"/>; add the IEventHandler when POL emits one. BureauEventSubmitted/BureauFactRejected/BureauLagExceeded events and a lag sweeper are not emitted yet.
/// </summary>
internal sealed class BureauEngine(
    ComplianceDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IHostEnvironment environment,
    IServiceProvider services, IOptions<BureauOptions> options)
{
    private const int MaxBatch = 200;
    private const string Header = "policy_number;plate;fact_type;cover_start;cover_end;fact_id";

    private LegalEntityId LegalEntity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    private IBureauAdapter? Adapter => services.GetService<IBureauAdapter>();

    private static DomainError Err(string code, string message) => DomainError.Of(ModuleCode.CMP, code, message);

    private static string Key(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private static DomainError TransportUnavailable() => Err("TRANSPORT-UNAVAILABLE", "No bureau adapter is bound for the legal entity; facts stay pending.");

    private DomainError? Unverified() =>
        environment.IsProduction() ? Err("BUREAU-UNVERIFIED", "The manual bureau file layout is not legally verified (OQ-017); it is refused in Production.") : null;

    // --- recording ---

    /// <summary>Records a fact (idempotent on the source key) and tries to transmit it when an adapter is bound.</summary>
    public async Task<Result<BureauFactRow>> RecordFactAsync(BureauFactInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var plate = BureauPlate.Normalise(input.Plate);
        if (plate.Length == 0 || string.IsNullOrWhiteSpace(input.SourceKey) || string.IsNullOrWhiteSpace(input.PolicyNumber) || !BureauFactTypes.All.Contains(input.FactType))
        {
            return Err("VALIDATION", "A bureau fact needs a plate, a policy number, a source key and a known fact type.");
        }

        var le = LegalEntity;
        var existing = await db.Set<BureauFactRow>().SingleOrDefaultAsync(f => f.LegalEntityId == le && f.SourceKey == input.SourceKey, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        var row = new BureauFactRow
        {
            FactId = Guid.CreateVersion7(), LegalEntityId = le, PolicyId = input.PolicyId, TermId = input.TermId, PolicyNumber = input.PolicyNumber, Plate = plate,
            FactType = input.FactType, CoverStart = input.CoverStart, CoverEnd = input.CoverEnd, SourceKey = input.SourceKey, RecordedAt = clock.Now,
        };
        db.Add(row);
        if (Adapter is { } adapter)
        {
            await TransmitAsync(adapter, row, ct).ConfigureAwait(false);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return row;
    }

    private async Task TransmitAsync(IBureauAdapter adapter, BureauFactRow row, CancellationToken ct)
    {
        row.Attempts++;
        row.Transport = BureauTransports.Adapter;
        try
        {
            var result = await adapter.ReportAsync(new BureauPolicyEvent
            {
                LegalEntityId = Guid.Empty, EventId = row.FactId, EventType = row.FactType, PolicyNumber = row.PolicyNumber, VehiclePlate = row.Plate,
                CoverStart = row.CoverStart.Value, CoverEnd = row.CoverEnd?.Value,
            }, "cmp-bureau-" + row.SourceKey, ct).ConfigureAwait(false);
            row.ReportedAt = clock.Now;
            switch (result.Status)
            {
                case BureauReportStatus.Reported:
                    row.Status = BureauFactStatuses.Acknowledged;
                    row.BureauRef = result.BureauRef;
                    row.AcknowledgedAt = clock.Now;
                    row.LastError = null;
                    break;
                case BureauReportStatus.NotRequired:
                    row.Status = BureauFactStatuses.NotRequired;
                    row.LastError = null;
                    break;
                case BureauReportStatus.Rejected:
                    row.Status = BureauFactStatuses.Rejected;
                    row.LastError = string.Join(",", result.Rejections.Select(r => r.Code));
                    break;
                default:
                    row.Status = BureauFactStatuses.Pending;
                    break;
            }
        }
        catch (Exception e) when (e is SpiException or HttpRequestException or TimeoutException or IOException)
        {
            row.Status = BureauFactStatuses.Pending;
            row.LastError = e.GetType().Name;
        }
    }

    // --- status ---

    public async Task<Result<JsonObject>> StatusAsync(Guid? policyId, string? plate, CancellationToken ct)
    {
        var normalised = BureauPlate.Normalise(plate);
        if (policyId is null && normalised.Length == 0)
        {
            return Err("VALIDATION", "Give a policyId or a plate.");
        }

        var le = LegalEntity;
        var query = db.Set<BureauFactRow>().AsNoTracking().Where(f => f.LegalEntityId == le);
        if (policyId is { } p)
        {
            query = query.Where(f => f.PolicyId == p);
        }

        if (normalised.Length > 0)
        {
            query = query.Where(f => f.Plate == normalised);
        }

        var latest = (await query.ToListAsync(ct).ConfigureAwait(false)).OrderByDescending(f => f.RecordedAt).ThenByDescending(f => f.FactId).FirstOrDefault();
        if (latest is null)
        {
            return Err("NOT-FOUND", "No bureau fact exists for this policy or plate in your legal entity.");
        }

        var lag = (latest.AcknowledgedAt ?? clock.Now) - latest.RecordedAt;
        var threshold = options.Value.LagThreshold;
        return new JsonObject
        {
            ["latestFact"] = FactNode(latest),
            ["acknowledgement"] = latest.AcknowledgedAt is { } at
                ? new JsonObject { ["status"] = latest.Status, ["bureauRef"] = latest.BureauRef, ["at"] = at.ToString(), ["transport"] = latest.Transport }
                : null,
            ["lag"] = new JsonObject
            {
                ["seconds"] = lag.Ticks / TimeSpan.TicksPerSecond,
                ["thresholdSeconds"] = threshold.Ticks / TimeSpan.TicksPerSecond,
                ["exceeded"] = latest.AcknowledgedAt is null && lag > threshold,
                ["legalStatus"] = "Unverified",
            },
        };
    }

    private static JsonObject FactNode(BureauFactRow f) => new()
    {
        ["factId"] = f.FactId, ["policyId"] = f.PolicyId, ["policyNumber"] = f.PolicyNumber, ["plate"] = f.Plate, ["factType"] = f.FactType,
        ["coverStart"] = f.CoverStart.ToString(), ["coverEnd"] = f.CoverEnd?.ToString(), ["status"] = f.Status, ["transport"] = f.Transport,
        ["bureauRef"] = f.BureauRef, ["attempts"] = f.Attempts, ["lastError"] = f.LastError, ["recordedAt"] = f.RecordedAt.ToString(), ["manualFileId"] = f.ManualFileId,
    };

    // --- retransmit ---

    public async Task<Result<BureauOutcome>> RetransmitAsync(IReadOnlyList<Guid>? factIds, CancellationToken ct)
    {
        if (Adapter is not { } adapter)
        {
            return TransportUnavailable();
        }

        var load = await LoadFactsAsync(factIds, [BureauFactStatuses.Pending, BureauFactStatuses.Rejected], ct).ConfigureAwait(false);
        if (!load.IsSuccess)
        {
            return load.Error!;
        }

        var results = new JsonArray();
        var breaks = new JsonArray();
        foreach (var fact in load.Value)
        {
            if (fact.Status is BureauFactStatuses.Acknowledged or BureauFactStatuses.NotRequired or BureauFactStatuses.ManualFile)
            {
                results.Add(new JsonObject { ["factId"] = fact.FactId, ["outcome"] = "SKIPPED", ["status"] = fact.Status });
                continue;
            }

            await TransmitAsync(adapter, fact, ct).ConfigureAwait(false);
            results.Add(new JsonObject { ["factId"] = fact.FactId, ["outcome"] = "TRANSMITTED", ["status"] = fact.Status, ["bureauRef"] = fact.BureauRef });
            if (fact.Status == BureauFactStatuses.Rejected)
            {
                breaks.Add(new JsonObject { ["factId"] = fact.FactId, ["plate"] = fact.Plate, ["kind"] = BureauBreakKinds.Rejected, ["detail"] = fact.LastError });
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new BureauOutcome(new JsonObject { ["transport"] = BureauTransports.Adapter, ["results"] = results }, breaks);
    }

    private async Task<Result<List<BureauFactRow>>> LoadFactsAsync(IReadOnlyList<Guid>? factIds, string[] defaultStatuses, CancellationToken ct)
    {
        var le = LegalEntity;
        if (factIds is { Count: > 0 })
        {
            var ids = factIds.Distinct().ToList();
            if (ids.Count > MaxBatch)
            {
                return Err("BULK-LIMIT", $"One call accepts at most {MaxBatch} facts.");
            }

            var found = await db.Set<BureauFactRow>().Where(f => f.LegalEntityId == le && ids.Contains(f.FactId)).ToListAsync(ct).ConfigureAwait(false);
            return found.Count == ids.Count ? found : Err("NOT-FOUND", "A fact does not exist in your legal entity.");
        }

        return await db.Set<BureauFactRow>().Where(f => f.LegalEntityId == le && defaultStatuses.Contains(f.Status)).OrderBy(f => f.RecordedAt).Take(MaxBatch)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    // --- manual file ---

    public async Task<Result<BureauOutcome>> GenerateManualFileAsync(IReadOnlyList<Guid>? factIds, CancellationToken ct)
    {
        if (Unverified() is { } refused)
        {
            return refused;
        }

        var load = await LoadFactsAsync(factIds, [BureauFactStatuses.Pending, BureauFactStatuses.Rejected], ct).ConfigureAwait(false);
        if (!load.IsSuccess)
        {
            return load.Error!;
        }

        var breaks = new JsonArray();
        var included = new List<BureauFactRow>();
        foreach (var fact in load.Value)
        {
            if (fact.Status is BureauFactStatuses.Pending or BureauFactStatuses.Rejected)
            {
                included.Add(fact);
            }
            else
            {
                breaks.Add(new JsonObject { ["factId"] = fact.FactId, ["plate"] = fact.Plate, ["kind"] = "EXCLUDED", ["detail"] = $"Status {fact.Status}." });
            }
        }

        if (included.Count == 0)
        {
            return Err("VALIDATION-BLOCKING", "There is no pending or rejected fact to put in a file.");
        }

        var csv = new StringBuilder(Header).Append('\n');
        foreach (var f in included.OrderBy(f => f.RecordedAt).ThenBy(f => f.FactId))
        {
            csv.Append(string.Join(';', f.PolicyNumber, f.Plate, f.FactType, f.CoverStart, f.CoverEnd?.ToString() ?? string.Empty, Key(f.FactId))).Append('\n');
        }

        var content = csv.ToString();
        var now = clock.Now;
        var file = new BureauManualFileRow
        {
            FileId = Guid.CreateVersion7(), LegalEntityId = LegalEntity, FileNumber = "BMF-" + now.ToDateTimeOffset().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + Key(Guid.CreateVersion7())[24..],
            Content = content, ContentHash = Sha256Hash.ComputeUtf8(content).Value, FactCount = included.Count, GeneratedAt = now, GeneratedBy = context.Actor.Id,
        };
        db.Add(file);
        foreach (var f in included)
        {
            f.Status = BureauFactStatuses.ManualFile;
            f.Transport = BureauTransports.ManualFile;
            f.ManualFileId = file.FileId;
            f.ReportedAt = now;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new BureauOutcome(new JsonObject
        {
            ["fileId"] = file.FileId, ["fileNumber"] = file.FileNumber, ["layout"] = file.Layout, ["legalStatus"] = file.LegalStatus,
            ["factCount"] = file.FactCount, ["contentHash"] = file.ContentHash, ["content"] = content, ["status"] = file.Status,
        }, breaks);
    }

    /// <summary>Records the bureau's reply to a manual file: <c>file</c> = {fileId, responses:[{factId, outcome ACCEPTED|REJECTED, bureauRef, code}]}.</summary>
    public async Task<Result<BureauOutcome>> RecordFileResponseAsync(JsonElement? file, CancellationToken ct)
    {
        if (Unverified() is { } refused)
        {
            return refused;
        }

        if (file is not { ValueKind: JsonValueKind.Object } body || !body.TryGetProperty("fileId", out var idNode) || !Guid.TryParse(idNode.GetString(), out var fileId)
            || !body.TryGetProperty("responses", out var responses) || responses.ValueKind != JsonValueKind.Array)
        {
            return Err("VALIDATION", "file must carry fileId and a responses array.");
        }

        var le = LegalEntity;
        var row = await db.Set<BureauManualFileRow>().SingleOrDefaultAsync(f => f.LegalEntityId == le && f.FileId == fileId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return Err("NOT-FOUND", "The manual file does not exist in your legal entity.");
        }

        var facts = await db.Set<BureauFactRow>().Where(f => f.LegalEntityId == le && f.ManualFileId == fileId).ToListAsync(ct).ConfigureAwait(false);
        var breaks = new JsonArray();
        var applied = new JsonArray();
        var now = clock.Now;
        foreach (var item in responses.EnumerateArray())
        {
            var fact = item.TryGetProperty("factId", out var fid) && Guid.TryParse(fid.GetString(), out var factId) ? facts.SingleOrDefault(f => f.FactId == factId) : null;
            var outcome = item.TryGetProperty("outcome", out var o) ? o.GetString()?.ToUpperInvariant() : null;
            if (fact is null || outcome is not ("ACCEPTED" or "REJECTED"))
            {
                breaks.Add(new JsonObject { ["factId"] = item.TryGetProperty("factId", out var f2) ? f2.GetString() : null, ["kind"] = "UNKNOWN_RESPONSE", ["detail"] = "The response names no fact of this file or no outcome." });
                continue;
            }

            var reference = item.TryGetProperty("bureauRef", out var r) ? r.GetString() : null;
            var code = item.TryGetProperty("code", out var c) ? c.GetString() : null;
            if (fact.Status == BureauFactStatuses.Acknowledged && outcome == "REJECTED")
            {
                breaks.Add(new JsonObject { ["factId"] = fact.FactId, ["plate"] = fact.Plate, ["kind"] = "CONFLICT", ["detail"] = "The fact is already acknowledged." });
                continue;
            }

            if (outcome == "ACCEPTED")
            {
                fact.Status = BureauFactStatuses.Acknowledged;
                fact.BureauRef ??= reference;
                fact.AcknowledgedAt ??= now;
                fact.LastError = null;
            }
            else if (fact.Status == BureauFactStatuses.ManualFile)
            {
                fact.Status = BureauFactStatuses.Rejected;
                fact.LastError = code ?? "REJECTED";
                breaks.Add(new JsonObject { ["factId"] = fact.FactId, ["plate"] = fact.Plate, ["kind"] = BureauBreakKinds.Rejected, ["detail"] = fact.LastError });
            }

            applied.Add(new JsonObject { ["factId"] = fact.FactId, ["status"] = fact.Status });
        }

        var open = facts.Where(f => f.Status == BureauFactStatuses.ManualFile).ToList();
        foreach (var f in open)
        {
            breaks.Add(new JsonObject { ["factId"] = f.FactId, ["plate"] = f.Plate, ["kind"] = "NO_RESPONSE", ["detail"] = "The bureau has not answered this fact." });
        }

        if (open.Count == 0)
        {
            row.Status = BureauManualFiles.Responded;
            row.RespondedAt = now;
        }

        row.ResponseSummary = new JsonObject { ["applied"] = applied.Count, ["open"] = open.Count }.ToJsonString();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new BureauOutcome(new JsonObject { ["fileId"] = row.FileId, ["status"] = row.Status, ["applied"] = applied, ["openFacts"] = open.Count }, breaks);
    }

    // --- reconcile ---

    /// <summary>
    /// Compares the insured vehicles held locally with the bureau's register: <c>evidence.bureauPlates</c> (a list the bureau sent), else the
    /// adapter's differences. Read only. <c>file</c> may carry <c>periodStart</c>/<c>periodEnd</c> (business dates).
    /// </summary>
    public async Task<Result<BureauOutcome>> ReconcileAsync(JsonElement? file, JsonElement? evidence, CancellationToken ct)
    {
        List<string>? register = null;
        if (evidence is { ValueKind: JsonValueKind.Object } ev && ev.TryGetProperty("bureauPlates", out var plates) && plates.ValueKind == JsonValueKind.Array)
        {
            register = [.. plates.EnumerateArray().Select(p => BureauPlate.Normalise(p.GetString())).Where(p => p.Length > 0).Distinct()];
        }

        var adapter = Adapter;
        if (register is null && adapter is null)
        {
            return TransportUnavailable();
        }

        var today = clock.Now.UtcDate;
        var from = ReadDate(file, "periodStart") ?? today.AddYears(-1);
        var to = ReadDate(file, "periodEnd") ?? today;
        var le = LegalEntity;
        var all = await db.Set<BureauFactRow>().AsNoTracking().Where(f => f.LegalEntityId == le).ToListAsync(ct).ConfigureAwait(false);

        // The latest fact per policy and plate decides whether the vehicle is insured; a cancellation ends it.
        var active = all.GroupBy(f => (f.PolicyId, f.Plate)).Select(g => g.OrderByDescending(f => f.RecordedAt).ThenByDescending(f => f.FactId).First())
            .Where(f => f.FactType != BureauFactTypes.Cancelled && f.CoverStart <= to && (f.CoverEnd is null || f.CoverEnd >= from)).ToList();

        var breaks = new JsonArray();
        foreach (var f in active.Where(f => f.Status != BureauFactStatuses.NotRequired))
        {
            if (register is not null && !register.Contains(f.Plate))
            {
                breaks.Add(Break(BureauBreakKinds.MissingAtBureau, f.PolicyNumber, f.Plate, $"Local status {f.Status}."));
            }
            else if (f.Status != BureauFactStatuses.Acknowledged)
            {
                breaks.Add(Break(BureauBreakKinds.NotAcknowledged, f.PolicyNumber, f.Plate, $"Status {f.Status}."));
            }
        }

        if (register is not null)
        {
            var local = all.Select(f => f.Plate).ToHashSet();
            foreach (var plate in register.Where(p => !local.Contains(p)))
            {
                breaks.Add(Break(BureauBreakKinds.MissingLocally, string.Empty, plate, "The bureau lists a vehicle with no local fact."));
            }
        }
        else if (adapter is not null)
        {
            foreach (var d in await adapter.ReconcileAsync(from.Value, to.Value, ct).ConfigureAwait(false))
            {
                breaks.Add(Break(d.Kind, d.PolicyNumber, BureauPlate.Normalise(d.VehiclePlate), "Reported by the bureau adapter."));
            }
        }

        return new BureauOutcome(new JsonObject
        {
            ["periodStart"] = from.ToString(), ["periodEnd"] = to.ToString(), ["source"] = register is not null ? "EVIDENCE" : "ADAPTER", ["checked"] = active.Count,
        }, breaks);
    }

    private static JsonObject Break(string kind, string policyNumber, string plate, string detail) =>
        new() { ["kind"] = kind, ["policyNumber"] = policyNumber, ["plate"] = plate, ["detail"] = detail };

    private static BusinessDate? ReadDate(JsonElement? node, string name) =>
        node is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && BusinessDate.TryParse(v.GetString(), out var d) ? d : null;

    // --- hand-over (migration, same validation as live) ---

    /// <summary><c>legacyRecords</c>: [{vehicleRef, handoverDate, policyId?}]; <c>handOverDates</c> may map a plate to a date for records without one.</summary>
    public async Task<Result<JsonObject>> HandoverAsync(JsonElement? legacyRecords, JsonElement? handOverDates, CancellationToken ct)
    {
        if (legacyRecords is not { ValueKind: JsonValueKind.Array } records || records.GetArrayLength() == 0)
        {
            return Err("VALIDATION", "legacyRecords must be a non-empty array.");
        }

        if (records.GetArrayLength() > MaxBatch)
        {
            return Err("BULK-LIMIT", $"One call accepts at most {MaxBatch} records.");
        }

        var le = LegalEntity;
        var batch = Guid.CreateVersion7();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var outcomes = new JsonArray();
        foreach (var item in records.EnumerateArray())
        {
            var plate = BureauPlate.Normalise(item.TryGetProperty("vehicleRef", out var v) ? v.GetString() : null);
            var date = ReadDate(item, "handoverDate") ?? (handOverDates is { ValueKind: JsonValueKind.Object } map ? ReadDate(map, plate) : null);
            if (plate.Length == 0 || date is null)
            {
                outcomes.Add(new JsonObject { ["vehicleRef"] = plate, ["outcome"] = "INVALID", ["detail"] = "A hand-over needs vehicleRef and handoverDate." });
                continue;
            }

            if (!seen.Add(plate) || await db.BureauHandovers.AnyAsync(h => h.LegalEntityId == le && h.VehicleRef == plate, ct).ConfigureAwait(false))
            {
                outcomes.Add(new JsonObject { ["vehicleRef"] = plate, ["outcome"] = "DUPLICATE", ["detail"] = "A hand-over date is already recorded." });
                continue;
            }

            Guid? policy = item.TryGetProperty("policyId", out var p) && Guid.TryParse(p.GetString(), out var pid) ? pid : null;
            db.BureauHandovers.Add(new BureauHandoverRow { HandoverId = Guid.CreateVersion7(), LegalEntityId = le, VehicleRef = plate, PolicyId = policy, HandoverDate = date.Value, BatchId = batch, RecordedAt = clock.Now });
            outcomes.Add(new JsonObject { ["vehicleRef"] = plate, ["outcome"] = "IMPORTED", ["handoverDate"] = date.Value.ToString() });
        }

        // A dry run is rolled back by the command pipeline.
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new JsonObject { ["outcomes"] = outcomes };
    }
}
