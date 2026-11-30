using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Modules.Compliance.Persistence;
using CoreIns.Modules.Compliance.Submissions;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace CoreIns.Modules.Compliance.Taxonomy;

/// <summary>One data point of a taxonomy package.</summary>
internal sealed record TaxonomyDataPoint(string Code, string Concept, string Type, bool Required);

/// <summary>
/// Taxonomy packages and in-house XBRL rendering (BO-CMP-11, REQ-CMP-008, REQ-CMP-256..258). The real Greek return taxonomies are not settled:
/// packages are test or illustrative content, stay Unverified and are refused in Production. // TODO(hardening): a legal-opinion endpoint that settles a package.
/// </summary>
internal sealed partial class TaxonomyEngine(
    ComplianceDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IHostEnvironment environment, IServiceProvider services)
{
    public const int MaxPackageChars = 1_048_576;

    private static readonly string[] Types = ["monetary", "integer", "decimal", "string", "date", "boolean"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("^[A-Z][A-Z0-9_.-]{1,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageCodePattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex DataPointPattern();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex("^[A-Z]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyPattern();

    private LegalEntityId LegalEntity =>
        legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    private static DomainError Err(string code, string message) => DomainError.Of(ModuleCode.CMP, code, message);

    private string[] ActorKeys => context.OnBehalfOf is { } principal ? [context.Actor.ToString(), principal.ToString()] : [context.Actor.ToString()];

    private static TaxonomyView View(TaxonomyRow r, bool stored = true) => new()
    {
        TaxonomyId = r.TaxonomyId,
        PackageCode = r.PackageCode,
        Name = r.Name,
        Version = r.Version,
        Status = r.Status,
        LegalStatus = r.LegalStatus,
        ReferencePeriods = r.ReferencePeriods,
        DataPointCount = r.DataPointCount,
        ArchiveId = stored ? r.ArchiveId.ToString("D", CultureInfo.InvariantCulture) : null,
        PackageHash = Sha256Hash.TryParse(r.PackageHash, out var h) ? h : null,
        ImportedBy = r.ImportedBy,
        ImportedAt = r.ImportedAt,
        ActivatedBy = r.ActivatedBy,
        ActivatedAt = r.ActivatedAt,
        RecordVersion = r.RecordVersion,
    };

    private DomainError? ProductionGate(TaxonomyRow row) =>
        environment.IsProduction() && row.LegalStatus != TaxonomyLegalStatuses.Settled
            ? Err("TAXONOMY-UNVERIFIED", $"Taxonomy {row.PackageCode} {row.Version} is {row.LegalStatus}: it is test or illustrative content and is not accepted in Production.")
            : null;

    // ---- import ----

    public async Task<Result<TaxonomyView>> ImportAsync(TaxonomyImportRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Package) || request.Package.Length > MaxPackageChars)
        {
            return Err("VALIDATION-BLOCKING", "The package must be JSON text of at most 1 MiB.");
        }

        var version = request.Version?.Trim() ?? string.Empty;
        if (!VersionPattern().IsMatch(version))
        {
            return Err("VALIDATION-BLOCKING", "The version must be 1 to 32 letters, digits, dots, dashes or underscores.");
        }

        var periods = (request.ReferencePeriods ?? []).Select(p => p?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).ToArray();
        if (periods.Length == 0 || periods.Length > 40 || periods.Any(p => p.Length is 0 or > 32))
        {
            return Err("VALIDATION-BLOCKING", "Give 1 to 40 reference period labels of at most 32 characters.");
        }

        var parsed = ParsePackage(request.Package);
        if (parsed.IsFailure)
        {
            return parsed.Error!;
        }

        var (code, name, ns, prefix, points) = parsed.Value;
        var bytes = Encoding.UTF8.GetBytes(request.Package);
        var hash = Sha256Hash.Compute(bytes).Value;
        var le = LegalEntity;
        var existing = await db.Set<TaxonomyRow>().AsNoTracking().SingleOrDefaultAsync(t => t.LegalEntityId == le && t.PackageCode == code && t.Version == version, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing.PackageHash == hash && existing.ReferencePeriods.OrderBy(p => p, StringComparer.Ordinal).SequenceEqual(periods.OrderBy(p => p, StringComparer.Ordinal))
                ? View(existing)
                : Err("TAXONOMY-EXISTS", $"Taxonomy {code} {version} is already imported with other content or reference periods; import a new version.");
        }

        var row = new TaxonomyRow
        {
            TaxonomyId = Guid.CreateVersion7(),
            LegalEntityId = le,
            PackageCode = code,
            Name = name,
            Version = version,
            Namespace = ns,
            Prefix = prefix,
            Status = TaxonomyStatuses.Imported,
            LegalStatus = TaxonomyLegalStatuses.Unverified,
            ReferencePeriods = periods,
            DataPoints = JsonSerializer.Serialize(points, Json),
            DataPointCount = points.Count,
            PackageHash = hash,
            ImportedBy = context.Actor.Id,
            ImportedByKeys = ActorKeys,
            ImportedAt = clock.Now,
            RecordVersion = 1,
        };
        if (context.DryRun)
        {
            return View(row, stored: false);
        }

        if (services.GetService<IDocumentArchiveService>() is not { } archive)
        {
            return Err("PACK-UNAVAILABLE", "The document archive is not available.");
        }

        var stored = await archive.StoreAsync(bytes, "application/json", JsonSerializer.Serialize(new { kind = "TAXONOMY_PACKAGE", packageCode = code, version }, Json), ct).ConfigureAwait(false);
        row.ArchiveId = stored.ArchiveId;
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Err("TAXONOMY-EXISTS", $"Taxonomy {code} {version} is already imported.");
        }

        return View(row);
    }

    private static Result<(string Code, string Name, string Ns, string Prefix, List<TaxonomyDataPoint> Points)> ParsePackage(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Err("VALIDATION-BLOCKING", "The package must be a JSON object.");
            }

            string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
            var code = Str(root, "code");
            var name = Str(root, "name");
            var ns = Str(root, "namespace");
            var prefix = Str(root, "prefix");
            if (code is null || !PackageCodePattern().IsMatch(code))
            {
                return Err("VALIDATION-BLOCKING", "The package needs a code such as TEST-SOLVENCY.");
            }

            if (string.IsNullOrEmpty(name) || name.Length > 200 || string.IsNullOrEmpty(ns) || ns.Length > 300 || !Uri.TryCreate(ns, UriKind.Absolute, out _)
                || prefix is null || !NamePattern().IsMatch(prefix) || prefix.Length > 32)
            {
                return Err("VALIDATION-BLOCKING", "The package needs a name, an absolute namespace URI and a namespace prefix.");
            }

            if (!root.TryGetProperty("dataPoints", out var array) || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() is 0 or > 5000)
            {
                return Err("VALIDATION-BLOCKING", "The package needs 1 to 5000 dataPoints.");
            }

            var points = new List<TaxonomyDataPoint>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    return Err("VALIDATION-BLOCKING", "Every data point must be a JSON object.");
                }

                var pc = Str(item, "code");
                var concept = Str(item, "concept");
                var type = Str(item, "type");
                var required = item.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True;
                if (pc is null || !DataPointPattern().IsMatch(pc) || concept is null || !NamePattern().IsMatch(concept) || type is null || !Types.Contains(type))
                {
                    return Err("VALIDATION-BLOCKING", $"Data point '{pc}' needs a code, a concept (local name) and a type of {string.Join(", ", Types)}.");
                }

                if (!seen.Add(pc))
                {
                    return Err("VALIDATION-BLOCKING", $"Data point '{pc}' is listed twice.");
                }

                points.Add(new TaxonomyDataPoint(pc, concept, type, required));
            }

            return (code, name, ns, prefix, points);
        }
        catch (JsonException)
        {
            return Err("VALIDATION-BLOCKING", "The package is not valid JSON.");
        }
    }

    // ---- activate ----

    public async Task<Result<TaxonomyView>> ActivateAsync(TaxonomyActivateRequest request, CancellationToken ct)
    {
        var le = LegalEntity;
        var code = request.PackageCode?.Trim() ?? string.Empty;
        var version = request.Version?.Trim() ?? string.Empty;
        var row = await db.Set<TaxonomyRow>().SingleOrDefaultAsync(t => t.LegalEntityId == le && t.PackageCode == code && t.Version == version, ct).ConfigureAwait(false);
        if (row is null)
        {
            return Err("TAXONOMY-UNKNOWN", $"Taxonomy {code} {version} is not imported.");
        }

        if (row.Status == TaxonomyStatuses.Active)
        {
            return View(row);
        }

        if (row.Status != TaxonomyStatuses.Imported)
        {
            return Err("VALIDATION-BLOCKING", $"Taxonomy {code} {version} is {row.Status} and cannot be activated.");
        }

        if (row.ImportedByKeys.Intersect(ActorKeys, StringComparer.Ordinal).Any())
        {
            return Err("APPROVAL-SAME-USER", "A taxonomy must be activated by a second user, not the one who imported it.");
        }

        if (ProductionGate(row) is { } gate)
        {
            return gate;
        }

        var others = await db.Set<TaxonomyRow>().AsNoTracking().Where(t => t.LegalEntityId == le && t.PackageCode == code && t.Status == TaxonomyStatuses.Active && t.TaxonomyId != row.TaxonomyId)
            .ToListAsync(ct).ConfigureAwait(false);
        if (others.FirstOrDefault(o => o.ReferencePeriods.Intersect(row.ReferencePeriods, StringComparer.Ordinal).Any()) is { } clash)
        {
            return Err("TAXONOMY-PERIOD-OVERLAP", $"Version {clash.Version} of {code} is already active for a reference period of version {version}.");
        }

        row.Status = TaxonomyStatuses.Active;
        row.ActivatedBy = context.Actor.Id;
        row.ActivatedAt = clock.Now;
        row.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Err("STALE-VERSION", "The taxonomy changed meanwhile; reload and try again.");
        }

        return View(row);
    }

    // ---- list ----

    public async Task<TaxonomyListPage> ListAsync(string? cursor, int? limit, CancellationToken ct)
    {
        var le = LegalEntity;
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var rows = (await db.Set<TaxonomyRow>().AsNoTracking().Where(t => t.LegalEntityId == le).ToListAsync(ct).ConfigureAwait(false))
            .OrderBy(t => t.PackageCode, StringComparer.Ordinal).ThenBy(t => t.Version, StringComparer.Ordinal).ToList();
        var sorted = string.IsNullOrEmpty(cursor)
            ? rows
            : [.. rows.Where(t => string.CompareOrdinal(t.PackageCode + "|" + t.Version, cursor) > 0)];
        var page = sorted.Take(take).ToList();
        return new TaxonomyListPage
        {
            Items = [.. page.Select(r => View(r))],
            NextCursor = sorted.Count > take ? page[^1].PackageCode + "|" + page[^1].Version : null,
            Limit = take,
        };
    }

    // ---- validate and render ----

    private sealed record Checked(
        SubmissionRow Submission, TaxonomyRow Taxonomy, List<TaxonomyDataPoint> Points, List<(TaxonomyDataPoint Point, string Value, string? Unit)> Facts, List<XbrlValidationIssue> Issues);

    public async Task<Result<SubmissionValidateTaxonomyResponse>> ValidateAsync(SubmissionValidateTaxonomyRequest request, CancellationToken ct)
    {
        var checkedResult = await CheckAsync(request.SubmissionId, request.PackageCode, request.Facts, ct).ConfigureAwait(false);
        return checkedResult.IsFailure ? checkedResult.Error! : new SubmissionValidateTaxonomyResponse { ValidationReport = Report(checkedResult.Value) };
    }

    public async Task<Result<SubmissionRenderXbrlResponse>> RenderAsync(SubmissionRenderXbrlRequest request, CancellationToken ct)
    {
        var checkedResult = await CheckAsync(request.SubmissionId, request.PackageCode, request.Facts, ct).ConfigureAwait(false);
        if (checkedResult.IsFailure)
        {
            return checkedResult.Error!;
        }

        var c = checkedResult.Value;
        var report = Report(c);
        if (!report.Valid)
        {
            var first = c.Issues.First(i => i.Severity == "BLOCKING");
            return Err("VALIDATION-BLOCKING", $"The facts do not validate against the taxonomy ({c.Issues.Count(i => i.Severity == "BLOCKING")} blocking issue(s)); first: {first.Message}");
        }

        var bytes = Render(c);
        var hash = Sha256Hash.Compute(bytes);
        if (context.DryRun)
        {
            return new SubmissionRenderXbrlResponse { InstanceHash = hash, ValidationReport = report };
        }

        if (services.GetService<IDocumentArchiveService>() is not { } archive)
        {
            return Err("PACK-UNAVAILABLE", "The document archive is not available.");
        }

        var metadata = JsonSerializer.Serialize(new { kind = "XBRL_INSTANCE", submissionId = c.Submission.SubmissionId, taxonomyId = c.Taxonomy.TaxonomyId, legalStatus = c.Taxonomy.LegalStatus }, Json);
        var stored = await archive.StoreAsync(bytes, "application/xml", metadata, ct).ConfigureAwait(false);
        db.Add(new XbrlInstanceRow
        {
            InstanceId = Guid.CreateVersion7(),
            LegalEntityId = c.Submission.LegalEntityId,
            SubmissionId = c.Submission.SubmissionId,
            TaxonomyId = c.Taxonomy.TaxonomyId,
            ArchiveId = stored.ArchiveId,
            InstanceHash = hash.Value,
            FactCount = c.Facts.Count,
            RenderedBy = context.Actor.Id,
            RenderedAt = clock.Now,
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new SubmissionRenderXbrlResponse { InstanceReference = stored.ArchiveId.ToString("D", CultureInfo.InvariantCulture), InstanceHash = hash, ValidationReport = report };
    }

    private static XbrlValidationReport Report(Checked c) => new()
    {
        Valid = c.Issues.All(i => i.Severity != "BLOCKING"),
        TaxonomyId = c.Taxonomy.TaxonomyId,
        PackageCode = c.Taxonomy.PackageCode,
        Version = c.Taxonomy.Version,
        LegalStatus = c.Taxonomy.LegalStatus,
        FactCount = c.Facts.Count,
        Issues = [.. c.Issues.Take(500)],
    };

    private async Task<Result<Checked>> CheckAsync(Guid submissionId, string? packageCode, IReadOnlyList<XbrlFact>? facts, CancellationToken ct)
    {
        var le = LegalEntity;
        var submission = await db.Set<SubmissionRow>().AsNoTracking().SingleOrDefaultAsync(s => s.SubmissionId == submissionId && s.LegalEntityId == le, ct).ConfigureAwait(false);
        if (submission is null)
        {
            return Err("NOT-FOUND", "The submission does not exist in your legal entity.");
        }

        var wanted = packageCode?.Trim();
        var candidates = (await db.Set<TaxonomyRow>().AsNoTracking().Where(t => t.LegalEntityId == le && t.Status == TaxonomyStatuses.Active).ToListAsync(ct).ConfigureAwait(false))
            .Where(t => t.ReferencePeriods.Contains(submission.PeriodLabel, StringComparer.Ordinal) && (string.IsNullOrEmpty(wanted) || t.PackageCode == wanted)).ToList();
        if (candidates.Count == 0)
        {
            return Err("TAXONOMY-UNKNOWN", $"No active taxonomy covers the period '{submission.PeriodLabel}'{(string.IsNullOrEmpty(wanted) ? string.Empty : " for package " + wanted)}.");
        }

        if (candidates.Select(t => t.PackageCode).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            return Err("VALIDATION-BLOCKING", "Several active taxonomy packages cover this period; give packageCode.");
        }

        var taxonomy = candidates[0];
        if (ProductionGate(taxonomy) is { } gate)
        {
            return gate;
        }

        var points = JsonSerializer.Deserialize<List<TaxonomyDataPoint>>(taxonomy.DataPoints, Json) ?? [];
        var byCode = points.ToDictionary(p => p.Code, StringComparer.Ordinal);
        var list = facts ?? [];
        var unmapped = list.Select(f => f.DataPoint).Where(d => !byCode.ContainsKey(d ?? string.Empty)).Distinct(StringComparer.Ordinal).ToList();
        if (unmapped.Count > 0)
        {
            return Err("DATAPOINT-UNMAPPED", $"{unmapped.Count} data point(s) are not in taxonomy {taxonomy.PackageCode} {taxonomy.Version}: {string.Join(", ", unmapped.Take(5).Select(u => u.Length > 60 ? u[..60] : u))}.");
        }

        var issues = new List<XbrlValidationIssue>();
        var accepted = new List<(TaxonomyDataPoint, string, string?)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fact in list)
        {
            var point = byCode[fact.DataPoint];
            if (!seen.Add(point.Code))
            {
                issues.Add(Issue("DUPLICATE-FACT", point.Code, "The data point is reported more than once."));
                continue;
            }

            var problem = CheckValue(point, fact.Value ?? string.Empty, fact.Unit);
            if (problem is not null)
            {
                issues.Add(Issue("BAD-VALUE", point.Code, problem));
                continue;
            }

            accepted.Add((point, fact.Value!, fact.Unit));
        }

        foreach (var missing in points.Where(p => p.Required && !seen.Contains(p.Code)))
        {
            issues.Add(Issue("MISSING-REQUIRED", missing.Code, "A required data point has no value."));
        }

        if (submission.PeriodTo is null)
        {
            issues.Add(Issue("PERIOD-DATES-MISSING", null, "The submission has no period end date; an instance needs its reporting period."));
        }

        if (taxonomy.LegalStatus != TaxonomyLegalStatuses.Settled)
        {
            issues.Add(new XbrlValidationIssue
            {
                Severity = "WARNING",
                Code = "TAXONOMY-ILLUSTRATIVE",
                Message = $"Taxonomy {taxonomy.PackageCode} {taxonomy.Version} is {taxonomy.LegalStatus}: the output is test content, not a regulatory filing.",
            });
        }

        return new Checked(submission, taxonomy, points, accepted, issues);
    }

    private static XbrlValidationIssue Issue(string code, string? dataPoint, string message) =>
        new() { Severity = "BLOCKING", Code = code, DataPoint = dataPoint, Message = message };

    private static string? CheckValue(TaxonomyDataPoint point, string value, string? unit)
    {
        if (value.Length == 0 || value.Any(ch => !XmlConvert.IsXmlChar(ch) && !char.IsSurrogate(ch)))
        {
            return "The value is empty or has characters that XML cannot carry.";
        }

        switch (point.Type)
        {
            case "monetary":
                if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var money))
                {
                    return "A monetary value is a decimal number with a dot, for example 1250.50.";
                }

                if (decimal.Round(money, 2) != money)
                {
                    return "A monetary value has at most 2 decimal places.";
                }

                if (!string.IsNullOrEmpty(unit) && !CurrencyPattern().IsMatch(unit))
                {
                    return "The unit must be an ISO 4217 currency code.";
                }

                return null;
            case "integer":
                return long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) ? null : "An integer value has digits only.";
            case "decimal":
                return decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _) ? null : "A decimal value uses a dot.";
            case "date":
                return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? null : "A date is yyyy-MM-dd.";
            case "boolean":
                return value is "true" or "false" ? null : "A boolean is true or false.";
            default:
                return value.Length > 2000 ? "The text is too long." : null;
        }
    }

    private static byte[] Render(Checked c)
    {
        const string Xbrli = "http://www.xbrl.org/2003/instance";
        var t = c.Taxonomy;
        var sub = c.Submission;
        var periodEnd = sub.PeriodTo!.Value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var units = c.Facts.Where(f => f.Point.Type == "monetary").Select(f => string.IsNullOrEmpty(f.Unit) ? "EUR" : f.Unit!).Distinct(StringComparer.Ordinal).OrderBy(u => u, StringComparer.Ordinal).ToList();
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, IndentChars = "  ", NewLineChars = "\n", OmitXmlDeclaration = false };
        using var stream = new MemoryStream();
        using (var xml = XmlWriter.Create(stream, settings))
        {
            xml.WriteStartDocument();
            if (t.LegalStatus != TaxonomyLegalStatuses.Settled)
            {
                xml.WriteComment($" ILLUSTRATIVE test instance. Taxonomy {t.PackageCode} {t.Version} is {t.LegalStatus}; this is not a regulatory filing. ");
            }

            xml.WriteStartElement("xbrli", "xbrl", Xbrli);
            xml.WriteAttributeString("xmlns", "iso4217", null, "http://www.xbrl.org/2003/iso4217");
            xml.WriteAttributeString("xmlns", t.Prefix, null, t.Namespace);
            xml.WriteStartElement("xbrli", "context", Xbrli);
            xml.WriteAttributeString("id", "c1");
            xml.WriteStartElement("xbrli", "entity", Xbrli);
            xml.WriteStartElement("xbrli", "identifier", Xbrli);
            xml.WriteAttributeString("scheme", "urn:coreins:legal-entity");
            xml.WriteString(sub.LegalEntityId.ToString());
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteStartElement("xbrli", "period", Xbrli);
            if (sub.PeriodFrom is { } from)
            {
                xml.WriteElementString("xbrli", "startDate", Xbrli, from.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                xml.WriteElementString("xbrli", "endDate", Xbrli, periodEnd);
            }
            else
            {
                xml.WriteElementString("xbrli", "instant", Xbrli, periodEnd);
            }

            xml.WriteEndElement();
            xml.WriteEndElement();
            foreach (var unit in units)
            {
                xml.WriteStartElement("xbrli", "unit", Xbrli);
                xml.WriteAttributeString("id", "u-" + unit);
                xml.WriteElementString("xbrli", "measure", Xbrli, "iso4217:" + unit);
                xml.WriteEndElement();
            }

            if (c.Facts.Any(f => f.Point.Type is "integer" or "decimal"))
            {
                xml.WriteStartElement("xbrli", "unit", Xbrli);
                xml.WriteAttributeString("id", "u-pure");
                xml.WriteElementString("xbrli", "measure", Xbrli, "xbrli:pure");
                xml.WriteEndElement();
            }

            foreach (var (point, value, unit) in c.Facts.OrderBy(f => f.Point.Code, StringComparer.Ordinal))
            {
                xml.WriteStartElement(t.Prefix, point.Concept, t.Namespace);
                xml.WriteAttributeString("contextRef", "c1");
                switch (point.Type)
                {
                    case "monetary":
                        xml.WriteAttributeString("unitRef", "u-" + (string.IsNullOrEmpty(unit) ? "EUR" : unit));
                        xml.WriteAttributeString("decimals", "2");
                        xml.WriteString(decimal.Parse(value, CultureInfo.InvariantCulture).ToString("0.00", CultureInfo.InvariantCulture));
                        break;
                    case "integer":
                        xml.WriteAttributeString("unitRef", "u-pure");
                        xml.WriteAttributeString("decimals", "0");
                        xml.WriteString(long.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                        break;
                    case "decimal":
                        xml.WriteAttributeString("unitRef", "u-pure");
                        xml.WriteAttributeString("decimals", "INF");
                        xml.WriteString(decimal.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                        break;
                    default:
                        xml.WriteString(value);
                        break;
                }

                xml.WriteEndElement();
            }

            xml.WriteEndElement();
            xml.WriteEndDocument();
        }

        return stream.ToArray();
    }
}
