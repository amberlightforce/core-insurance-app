using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoreIns.Modules.Compliance.Clocks;
using CoreIns.Modules.Compliance.Complaints;
using CoreIns.Modules.Compliance.Contracts;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Modules.Compliance.Domain;
using CoreIns.Modules.Compliance.Dsar;
using CoreIns.Modules.Compliance.Evidence;
using CoreIns.Modules.Compliance.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Compliance.MigrationImport;

internal sealed record LegacyComplaint(
    string? LegacyId, string? Description, Instant? ReceivedAt, string? Channel, Guid? ComplainantPartyId, string? ComplainantType, string? Language, string? ProductLine, bool? Vulnerable);

internal sealed record LegacyDsar(string? LegacyId, Guid? SubjectPartyId, string? RequestType, bool? LegalHold, string? Notes);

internal sealed record LegacyFiscalDocument(
    string? LegacyId, string? SourceType, string? SourceId, string? Role, int? Revision, BusinessDate? IssueDate, Guid? CounterpartyPartyId, decimal? Total, string? Currency,
    string? Series, string? Number, string? Mark, string? Uid, string? DocumentType);

/// <summary>
/// HTTP imports of CMP legacy records (BO-CMP-12): <c>cmp.Complaint.import</c>, <c>cmp.Dsar.import</c>, <c>cmp.FiscalDocument.import</c> and
/// <c>cmp.Clock.import</c>. Every record has a legacy id; a record whose legacy id was imported before is reported ALREADY_IMPORTED with the
/// id it got (a rerun changes nothing). A malformed record is INVALID and does not stop the batch; the call as a whole is one pipeline
/// transaction (a dry run is rolled back). Same validation as live creation (R-77) because the live engines create the records.
/// </summary>
internal sealed partial class ImportEngine(
    ComplianceDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, ComplaintEngine complaints, DsarEngine dsars, IComplianceClockService clocks)
{
    public const int MaxBatch = 200;

    private const int MaxLegacyIdLength = 128;

    [GeneratedRegex("^[A-Z]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyPattern();

    private LegalEntityId LegalEntity => ClockLookup.LegalEntity(context, legalEntities);

    private static DomainError Err(string code, string message) => DomainError.Of(ModuleCode.CMP, code, message);

    public Task<Result<JsonObject>> ImportComplaintsAsync(ComplaintImportRequest request, CancellationToken ct) =>
        RunAsync("Complaint", request.LegacyRecords, request.HandOverDates, async (item, legacyId, handOver) =>
        {
            var legacy = Parse<LegacyComplaint>(item);
            if (legacy is null || string.IsNullOrWhiteSpace(legacy.Description))
            {
                return Invalid("A complaint needs legacyId and description.");
            }

            var received = legacy.ReceivedAt ?? ImportDates.Read(handOver);
            if (received is { } r && r > clock.Now)
            {
                return Invalid("A complaint cannot be received in the future.");
            }

            ComplaintCreateRequest.ComplainantTypeValue? type = null;
            if (!string.IsNullOrWhiteSpace(legacy.ComplainantType))
            {
                if (!Enum.TryParse<ComplaintCreateRequest.ComplainantTypeValue>(legacy.ComplainantType, ignoreCase: true, out var parsed))
                {
                    return Invalid($"complainantType '{legacy.ComplainantType}' is not known.");
                }

                type = parsed;
            }

            var created = await complaints.CreateAsync(
                new ComplaintCreateRequest
                {
                    Description = legacy.Description.Trim(), ReceivedAt = received, Channel = legacy.Channel, ComplainantPartyId = legacy.ComplainantPartyId, ComplainantType = type,
                    Language = legacy.Language, ProductLine = legacy.ProductLine, Vulnerable = legacy.Vulnerable,
                }, ct).ConfigureAwait(false);
            return created.IsSuccess ? Created(created.Value.Row.ComplaintId.Value) : Failed(created.Error!);
        }, ct);

    public Task<Result<JsonObject>> ImportDsarsAsync(DsarImportRequest request, CancellationToken ct) =>
        RunAsync("Dsar", request.LegacyRecords, request.HandOverDates, async (item, _, _) =>
        {
            var legacy = Parse<LegacyDsar>(item);
            if (legacy is null || legacy.SubjectPartyId is not { } subject || subject == Guid.Empty
                || !Enum.TryParse<DsarCreateRequest.RequestTypeValue>(legacy.RequestType, ignoreCase: true, out var type))
            {
                return Invalid("A DSAR needs legacyId, subjectPartyId and a known requestType.");
            }

            // TODO(hardening): the DSAR response clock starts now; the legacy receipt date (handOverDates) is not applied to the statutory deadline.
            var created = await dsars.CreateAsync(
                new DsarCreateRequest { SubjectPartyId = new PartyId(subject), RequestType = type, LegalHold = legacy.LegalHold, Notes = legacy.Notes }, ct).ConfigureAwait(false);
            return created.IsSuccess ? Created(created.Value.Row.DsarId.Value) : Failed(created.Error!);
        }, ct);

    public Task<Result<JsonObject>> ImportFiscalDocumentsAsync(FiscalDocumentImportRequest request, CancellationToken ct) =>
        RunAsync("FiscalDocument", request.LegacyRecords, request.HandOverDates, async (item, legacyId, handOver) =>
        {
            var legacy = Parse<LegacyFiscalDocument>(item);
            var issueDate = legacy?.IssueDate;
            if (legacy is null || string.IsNullOrWhiteSpace(legacy.SourceType) || string.IsNullOrWhiteSpace(legacy.SourceId) || issueDate is null || legacy.CounterpartyPartyId is not { } party
                || party == Guid.Empty || legacy.Total is not { } total || total < 0 || string.IsNullOrWhiteSpace(legacy.Series) || string.IsNullOrWhiteSpace(legacy.Number)
                || string.IsNullOrWhiteSpace(legacy.Mark) || string.IsNullOrWhiteSpace(legacy.Uid) || legacy.Currency is not { } currency || !CurrencyPattern().IsMatch(currency))
            {
                return Invalid("A legacy fiscal document needs sourceType, sourceId, issueDate, counterpartyPartyId, total, currency, series, number, mark and uid.");
            }

            if (!FiscalDocuments.SourceTypes.Contains(legacy.SourceType))
            {
                return Invalid($"sourceType '{legacy.SourceType}' is not a fiscal source type.");
            }

            // TODO(hardening): only registered ISSUE documents; legacy credits and cancellations need correlation to their originals.
            if (legacy.Role is not null && !string.Equals(legacy.Role, "ISSUE", StringComparison.OrdinalIgnoreCase))
            {
                return Invalid("Only role ISSUE can be imported.");
            }

            var le = LegalEntity;
            var revision = legacy.Revision ?? 0;
            var series = legacy.Series.Trim();
            var number = legacy.Number.Trim();
            var sourceType = legacy.SourceType.Trim();
            var sourceId = legacy.SourceId.Trim();
            if (await db.FiscalDocuments.AnyAsync(
                    d => d.LegalEntityId == le && ((d.SourceType == sourceType && d.SourceId == sourceId && d.Role == "ISSUE" && d.Revision == revision) || (d.Series == series && d.Number == number)), ct)
                .ConfigureAwait(false))
            {
                return Failed(Err("VALIDATION", "A fiscal document with this source or this series and number already exists."));
            }

            var now = clock.Now;
            var row = new FiscalDocumentRow
            {
                FiscalDocumentId = FiscalDocumentId.New(),
                LegalEntityId = le,
                Jurisdiction = (context.Jurisdiction ?? throw new InvalidOperationException("The request context has no jurisdiction.")).Value,
                SourceType = sourceType,
                SourceId = sourceId,
                Role = "ISSUE",
                Revision = revision,
                Status = "REGISTERED",
                DocumentType = string.IsNullOrWhiteSpace(legacy.DocumentType) ? FiscalDocuments.PlaceholderDocumentType : legacy.DocumentType.Trim(),
                DocumentTypeIsPlaceholder = string.IsNullOrWhiteSpace(legacy.DocumentType),
                IssueDate = issueDate.Value,
                CounterpartyPartyId = new PartyId(party),
                Total = total,
                Currency = currency,
                Lines = "[]",
                Series = series,
                Number = number,
                Mark = legacy.Mark.Trim(),
                Uid = legacy.Uid.Trim(),
                Channel = "LEGACY",
                Stub = false,
                CreatedAt = now,
                CreatedBy = context.Actor.ToString(),
                RegisteredAt = ImportDates.Read(handOver) ?? now,
                RecordVersion = 1,
            };
            db.FiscalDocuments.Add(row);
            return Created(row.FiscalDocumentId.Value);
        }, ct);

    /// <summary>
    /// <c>cmp.Clock.import</c> per record: each legacy clock is re-created through the clock service (idempotent on definition, subject and key), a bad record
    /// is reported FAILED and does not stop the batch.
    /// </summary>
    public async Task<Result<JsonObject>> ImportClocksAsync(ClockImportRequest request, CancellationToken ct)
    {
        if (request.LegacyRecords is not { ValueKind: JsonValueKind.Array } records || records.GetArrayLength() == 0)
        {
            return Err("VALIDATION", "legacyRecords must be a non-empty array.");
        }

        if (records.GetArrayLength() > MaxBatch)
        {
            return Err("BULK-LIMIT", $"One call accepts at most {MaxBatch} records.");
        }

        var outcomes = new JsonArray();
        var index = 0;
        foreach (var item in records.EnumerateArray())
        {
            var outcome = new JsonObject { ["index"] = index++ };
            try
            {
                var single = new ClockImportRequest { LegacyRecords = JsonSerializer.SerializeToElement(new[] { item }), HandOverDates = request.HandOverDates };
                var result = await clocks.ImportAsync(single, context.DryRun ? CommandOptions.New() with { DryRun = true } : CommandOptions.New(), ct).ConfigureAwait(false);
                var instance = result.GetProperty("instances")[0];
                outcome["outcome"] = "IMPORTED";
                outcome["coreId"] = instance.GetProperty("instanceId").GetGuid();
                outcome["deadline"] = instance.GetProperty("deadline").GetString();
            }
            catch (DomainException ex)
            {
                outcome["outcome"] = "FAILED";
                outcome["code"] = ex.Error.Code.ToString();
                outcome["detail"] = ex.Error.Detail;
            }

            outcomes.Add(outcome);
        }

        return new JsonObject { ["outcomes"] = outcomes };
    }

    private async Task<Result<JsonObject>> RunAsync(
        string objectType, JsonElement? legacyRecords, JsonElement? handOverDates, Func<JsonElement, string, JsonElement?, Task<RecordResult>> create, CancellationToken ct)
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
        var seen = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var outcomes = new JsonArray();
        var index = 0;
        foreach (var item in records.EnumerateArray())
        {
            var outcome = new JsonObject { ["index"] = index++ };
            outcomes.Add(outcome);
            var legacyId = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("legacyId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString()?.Trim() : null;
            if (string.IsNullOrEmpty(legacyId) || legacyId.Length > MaxLegacyIdLength)
            {
                Set(outcome, "INVALID", null, "A record needs a legacyId of 1 to 128 characters.");
                continue;
            }

            outcome["legacyId"] = legacyId;
            if (seen.TryGetValue(legacyId, out var earlier))
            {
                Set(outcome, "ALREADY_IMPORTED", earlier, "The legacyId appears twice in this batch.");
                continue;
            }

            var ledger = await db.Set<ImportLedgerRow>().AsNoTracking().SingleOrDefaultAsync(l => l.LegalEntityId == le && l.ObjectType == objectType && l.LegacyId == legacyId, ct).ConfigureAwait(false);
            if (ledger is not null)
            {
                seen[legacyId] = ledger.CoreId;
                Set(outcome, "ALREADY_IMPORTED", ledger.CoreId, null);
                continue;
            }

            JsonElement? handOver = handOverDates is { ValueKind: JsonValueKind.Object } map && map.TryGetProperty(legacyId, out var date) ? date : null;
            RecordResult result;
            try
            {
                result = await create(item, legacyId, handOver).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                result = Invalid("The record could not be read.");
            }

            if (result.CoreId is not { } coreId)
            {
                Set(outcome, result.Outcome, null, result.Detail, result.Code);
                continue;
            }

            db.Add(new ImportLedgerRow { LegalEntityId = le, ObjectType = objectType, LegacyId = legacyId, CoreId = coreId, BatchId = batch, ImportedAt = clock.Now });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            seen[legacyId] = coreId;
            Set(outcome, "IMPORTED", coreId, null);
        }

        return new JsonObject { ["batchId"] = batch, ["outcomes"] = outcomes };
    }

    private static void Set(JsonObject outcome, string status, Guid? coreId, string? detail, string? code = null)
    {
        outcome["outcome"] = status;
        if (coreId is not null)
        {
            outcome["coreId"] = coreId;
        }

        if (code is not null)
        {
            outcome["code"] = code;
        }

        if (detail is not null)
        {
            outcome["detail"] = detail;
        }
    }

    private static T? Parse<T>(JsonElement item)
        where T : class =>
        item.Deserialize<T>(SharedKernelJson.Options);

    private static RecordResult Created(Guid id) => new("IMPORTED", id, null, null);

    private static RecordResult Invalid(string detail) => new("INVALID", null, null, detail);

    private static RecordResult Failed(DomainError error) => new("FAILED", null, error.Code.ToString(), error.Detail);

    private sealed record RecordResult(string Outcome, Guid? CoreId, string? Code, string? Detail);
}

/// <summary>Reads a hand-over date (an instant or a plain date, the latter as 00:00 UTC) out of a <c>handOverDates</c> entry.</summary>
internal static class ImportDates
{
    public static Instant? Read(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.String } text)
        {
            return null;
        }

        var s = text.GetString();
        if (Instant.TryParse(s, out var instant))
        {
            return instant;
        }

        return BusinessDate.TryParse(s, out var date) ? Instant.FromUtc(date.Value.Year, date.Value.Month, date.Value.Day) : null;
    }
}
