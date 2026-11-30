using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Modules.Compliance.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Compliance.Evidence;

/// <summary>Evidence register and the requirement -> control -> evidence traceability export (BO-CMP-12, REQ-CMP-006).</summary>
internal sealed partial class EvidenceEngine(ComplianceDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, Obligations.ObligationEngine registry)
{
    public const int MaxRecords = 100;

    private const int MaxExportRows = 50_000;

    [GeneratedRegex("^REQ-[A-Z]{2,5}-[0-9]{1,4}(\\.\\.REQ-[A-Z]{2,5}-[0-9]{1,4})?$", RegexOptions.CultureInvariant)]
    private static partial Regex RequirementPattern();

    private LegalEntityId LegalEntity =>
        legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    private static DomainError Err(string code, string message) => DomainError.Of(ModuleCode.CMP, code, message);

    public async Task<Result<EvidenceSubmitResponse>> SubmitAsync(EvidenceSubmitRequest request, CancellationToken ct)
    {
        var inputs = request.Records ?? [];
        if (inputs.Count == 0 || inputs.Count > MaxRecords)
        {
            return Err("VALIDATION", $"Submit between 1 and {MaxRecords} evidence records.");
        }

        // Form check always; the obligations register (BO-CMP-13) adds a registry check once it holds requirement links or controls.
        var unknown = inputs.FirstOrDefault(i => !RequirementPattern().IsMatch(i.RequirementId ?? string.Empty));
        if (unknown is not null)
        {
            return Err("REQ-UNKNOWN", $"'{unknown.RequirementId}' is not a requirement id (REQ-<MODULE>-<number>).");
        }

        if (inputs.Any(i => string.IsNullOrWhiteSpace(i.ControlId) || string.IsNullOrWhiteSpace(i.Title) || string.IsNullOrWhiteSpace(i.EvidenceType)))
        {
            return Err("VALIDATION", "Every evidence record needs controlId, title and evidenceType.");
        }

        var le = LegalEntity;
        var known = await registry.CheckEvidenceReferencesAsync(le, [.. inputs.Select(i => i.RequirementId.Trim()).Distinct(StringComparer.Ordinal)], [.. inputs.Select(i => i.ControlId.Trim()).Distinct(StringComparer.Ordinal)], ct).ConfigureAwait(false);
        if (known.IsFailure)
        {
            return known.Error!;
        }

        var now = clock.Now;
        var actor = context.Actor.Id;
        var rows = new List<EvidenceRow>(inputs.Count);
        var created = 0;
        var batch = new Dictionary<string, EvidenceRow>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            var row = new EvidenceRow
            {
                EvidenceId = Guid.CreateVersion7(),
                LegalEntityId = le,
                RequirementId = input.RequirementId.Trim(),
                ControlId = input.ControlId.Trim(),
                Title = input.Title.Trim(),
                EvidenceType = input.EvidenceType.Trim().ToUpperInvariant(),
                ContentRef = Blank(input.ContentRef),
                ContentHash = input.ContentHash?.Value,
                CollectedAt = input.CollectedAt,
                Note = Blank(input.Note),
                SubmittedBy = actor,
                SubmittedAt = now,
            };
            var identity = row.ContentRef is null && row.ContentHash is null ? row.Title : string.Empty;
            row.DedupeKey = Sha256Hash.ComputeUtf8(string.Join('|', row.RequirementId, row.ControlId, row.EvidenceType, row.ContentRef ?? string.Empty, row.ContentHash ?? string.Empty, identity)).Value;

            if (batch.TryGetValue(row.DedupeKey, out var sameInBatch))
            {
                rows.Add(sameInBatch);
                continue;
            }

            var existing = await db.Set<EvidenceRow>().AsNoTracking().SingleOrDefaultAsync(e => e.LegalEntityId == le && e.DedupeKey == row.DedupeKey, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                batch[row.DedupeKey] = existing;
                rows.Add(existing);
                continue;
            }

            db.Add(row);
            batch[row.DedupeKey] = row;
            rows.Add(row);
            created++;
        }

        if (created > 0)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return new EvidenceSubmitResponse { Records = [.. rows.Select(ToRecord)], CreatedCount = created };
    }

    public async Task<Result<TraceabilityExportResponse>> ExportAsync(TraceabilityExportRequest request, CancellationToken ct)
    {
        var le = LegalEntity;
        var query = db.Set<EvidenceRow>().AsNoTracking().Where(e => e.LegalEntityId == le);
        if (request.RequirementIds is { Count: > 0 } requirements)
        {
            var wanted = requirements.Select(r => r.Trim()).ToList();
            query = query.Where(e => wanted.Contains(e.RequirementId));
        }

        if (request.ControlIds is { Count: > 0 } controls)
        {
            var wanted = controls.Select(c => c.Trim()).ToList();
            query = query.Where(e => wanted.Contains(e.ControlId));
        }

        // TODO(hardening): page or stream above the cap; the export refuses rather than truncates silently.
        var rows = await query.OrderBy(e => e.RequirementId).ThenBy(e => e.ControlId).ThenBy(e => e.SubmittedAt).ThenBy(e => e.EvidenceId)
            .Take(MaxExportRows + 1).ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count > MaxExportRows)
        {
            return Err("BULK-LIMIT", $"The export holds more than {MaxExportRows} rows; narrow it by requirement or control.");
        }

        var csv = new StringBuilder("requirementId,controlId,evidenceId,title,evidenceType,contentRef,contentHash,collectedAt\r\n");
        foreach (var r in rows)
        {
            csv.Append(string.Join(',', Cell(r.RequirementId), Cell(r.ControlId), Cell(r.EvidenceId.ToString("D", CultureInfo.InvariantCulture)), Cell(r.Title), Cell(r.EvidenceType),
                Cell(r.ContentRef), Cell(r.ContentHash), Cell(r.CollectedAt?.ToString()))).Append("\r\n");
        }

        var text = csv.ToString();
        return new TraceabilityExportResponse
        {
            Records = [.. rows.Select(r => new TraceabilityRow
            {
                RequirementId = r.RequirementId,
                ControlId = r.ControlId,
                EvidenceId = r.EvidenceId,
                Title = r.Title,
                EvidenceType = r.EvidenceType,
                ContentRef = r.ContentRef,
                ContentHash = r.ContentHash is { } h ? Sha256Hash.Parse(h) : null,
                CollectedAt = r.CollectedAt,
            })],
            File = new TraceabilityFile
            {
                FileName = $"traceability-{clock.Now.UtcDate.Value:yyyyMMdd}.csv",
                MediaType = "text/csv; charset=utf-8",
                Content = text,
                RowCount = rows.Count,
                Sha256 = Sha256Hash.ComputeUtf8(text),
            },
        };
    }

    private static EvidenceRecord ToRecord(EvidenceRow r) => new()
    {
        EvidenceId = r.EvidenceId,
        RequirementId = r.RequirementId,
        ControlId = r.ControlId,
        Title = r.Title,
        EvidenceType = r.EvidenceType,
        ContentRef = r.ContentRef,
        ContentHash = r.ContentHash is { } h ? Sha256Hash.Parse(h) : null,
        CollectedAt = r.CollectedAt,
        Note = r.Note,
        SubmittedBy = r.SubmittedBy,
        SubmittedAt = r.SubmittedAt,
    };

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>RFC 4180 cell; a cell a spreadsheet would read as a formula gets a leading apostrophe.</summary>
    internal static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }
}
