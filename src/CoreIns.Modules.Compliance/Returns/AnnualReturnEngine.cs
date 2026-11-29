using System.Globalization;
using System.Text;
using System.Text.Json;
using CoreIns.Modules.Compliance.Clocks;
using CoreIns.Modules.Compliance.Contracts;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Modules.Compliance.Contracts.Events;
using CoreIns.Modules.Compliance.Submissions;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Platform;
using CoreIns.Platform.Authority;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Paging;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence = CoreIns.Modules.Compliance.Persistence;

namespace CoreIns.Modules.Compliance.Returns;

/// <summary>The maker-checker binding of an annual return to <c>plt.Approval</c>: approval type, authority type (limited by the return type) and subject.</summary>
internal static class ReturnApproval
{
    public const string Type = "CMP.ANNUAL_RETURN";

    public const string ReferralRole = "Staff.ComplianceOfficer";

    public const string ReturnTypeDimension = "returnType";

    public static AuthorityTypeCode Authority { get; } = AuthorityTypeCode.Parse(Type);

    public static AuthorityTypeDefinition Definition { get; } = new(
        Authority, ModuleCode.CMP, new LocalizedText("Έγκριση ετήσιας δήλωσης", "Annual return approval"),
        [new AuthorityDimensionDefinition(ReturnTypeDimension, DimensionKind.Code)]);

    public static ObjectRef Subject(Guid id) => new(ModuleCode.CMP, "AnnualReturn", id.ToString("D", CultureInfo.InvariantCulture));
}

/// <summary>
/// Annual returns (BO-CMP-10): generate the A1004 residential property return from the policy source SPI, validate it, maker-checker approval,
/// manual submission, authority receipt and amendment as a new version (PRD-11 §9.1, REQ-CMP-177..184). The layout, rules and deadline are Unverified
/// (see <see cref="ReturnRules"/>): a return is refused for approval and filing in Production until they are Settled.
/// </summary>
internal sealed class AnnualReturnEngine(
    Persistence.ComplianceDbContext db,
    ClockEngine clocks,
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    IPlatformApprovalService approvals,
    IHostEnvironment environment,
    IConfiguration configuration,
    IEventPublisher events,
    SubmissionEngine submissions,
    IServiceProvider services)
{
    public const string A1004 = "A1004";

    private const int MaxStoredFindings = 500;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private Instant Now => clocks.Now;

    private string Actor => context.Actor.Id;

    private LegalEntityId LegalEntity => ClockLookup.LegalEntity(context, legalEntities);

    private ReturnRules Rules => ReturnRules.From(configuration);

    private static DomainError Err(string code, string message) => DomainError.Of(ModuleCode.CMP, code, message);

    private IReadOnlyList<string> ActorKeys =>
        context.OnBehalfOf is { } principal ? [context.Actor.ToString(), principal.ToString()] : [context.Actor.ToString()];

    // --- views ---

    public async Task<AnnualReturnView?> FindViewAsync(Guid id, CancellationToken ct) =>
        await FindAsync(id, ct).ConfigureAwait(false) is { } row ? (await ViewsAsync([row], ct).ConfigureAwait(false))[0] : null;

    public async Task<IReadOnlyList<AnnualReturnView>> ViewsAsync(IReadOnlyCollection<AnnualReturnRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var ids = rows.Select(r => r.ReturnId).ToList();
        var history = await db.Set<AnnualReturnHistoryRow>().AsNoTracking().Where(h => ids.Contains(h.ReturnId)).OrderBy(h => h.At).ThenBy(h => h.HistoryId)
            .ToListAsync(ct).ConfigureAwait(false);
        var today = Now.ToBusinessDate(clocks.Zone);
        return [.. rows.Select(r => View(r, [.. history.Where(h => h.ReturnId == r.ReturnId)], today))];
    }

    private static AnnualReturnView View(AnnualReturnRow r, List<AnnualReturnHistoryRow> history, BusinessDate today) => new()
    {
        ReturnId = r.ReturnId,
        Number = r.Number,
        ReturnType = r.ReturnType,
        ReferencePeriod = r.ReferencePeriod,
        PeriodFrom = r.PeriodFrom,
        PeriodTo = r.PeriodTo,
        Version = r.Version,
        AmendedFromId = r.AmendedFromId,
        SubmissionId = r.SubmissionId,
        Status = Enum.Parse<AnnualReturnView.StatusValue>(r.Status, ignoreCase: true),
        RecordCount = r.RecordCount,
        ControlTotals = JsonSerializer.Deserialize<List<AnnualReturnControlTotal>>(r.ControlTotals, Json) ?? [],
        File = new AnnualReturnFile { Name = r.FileName, Hash = Sha256Hash.Parse(r.FileHash), RecordCount = r.RecordCount },
        Findings = JsonSerializer.Deserialize<List<AnnualReturnFinding>>(r.Findings, Json) ?? [],
        BlockingCount = r.BlockingCount,
        WarningCount = r.WarningCount,
        ValidatedAt = r.ValidatedAt,
        RulesVersion = r.RulesVersion,
        RulesLegalStatus = Enum.Parse<AnnualReturnView.RulesLegalStatusValue>(r.RulesLegalStatus, ignoreCase: true),
        DueDate = r.DueDate,
        Overdue = r.DueDate is { } due && ReturnStatuses.IsOpen(r.Status) && today.CompareTo(due) > 0,
        ApprovalStatus = Enum.Parse<AnnualReturnView.ApprovalStatusValue>(r.ApprovalStatus, ignoreCase: true),
        ApprovalRequestId = r.ApprovalRequestId is { } a ? new ApprovalRequestId(a) : null,
        PreparedBy = r.PreparedBy,
        RequestedBy = r.RequestedBy,
        ApprovedBy = r.ApprovedBy,
        FilingChannel = r.FilingChannel,
        FiledAt = r.FiledAt,
        Filer = r.Filer,
        FilingReference = r.FilingReference,
        ReceiptOutcome = r.ReceiptOutcome,
        ReceiptReference = r.ReceiptReference,
        ReceiptNote = r.ReceiptNote,
        ReceiptAt = r.ReceiptAt,
        Note = r.Note,
        CreatedAt = r.CreatedAt,
        RecordVersion = r.RecordVersion,
        History =
        [
            .. history.Select(x => new SubmissionHistoryEntry
            {
                Kind = Enum.Parse<SubmissionHistoryEntry.KindValue>(x.Kind, ignoreCase: true),
                FromStatus = x.FromStatus,
                ToStatus = x.ToStatus,
                Actor = x.Actor,
                At = x.At,
                Text = x.Text,
            }),
        ],
    };

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    /// <summary>The tax number masked to its last three digits.</summary>
    public static string Mask(string? afm) =>
        string.IsNullOrEmpty(afm) ? string.Empty : afm.Length <= 3 ? new string('*', afm.Length) : new string('*', afm.Length - 3) + afm[^3..];

    private static Sha256Hash ContentHash(AnnualReturnRow r) =>
        Sha256Hash.ComputeUtf8(string.Join(
            '|', "CMP.ANNUAL_RETURN/v1", r.ReturnId.ToString("D", CultureInfo.InvariantCulture), r.ReturnType, r.ReferencePeriod,
            r.Version.ToString(CultureInfo.InvariantCulture), r.FileHash, r.RulesVersion, r.RulesLegalStatus,
            r.BlockingCount.ToString(CultureInfo.InvariantCulture), r.WarningCount.ToString(CultureInfo.InvariantCulture)));

    // --- reads ---

    public async Task<AnnualReturnRow?> FindAsync(Guid id, CancellationToken ct)
    {
        var legalEntity = LegalEntity;
        return await db.Set<AnnualReturnRow>().SingleOrDefaultAsync(r => r.ReturnId == id && r.LegalEntityId == legalEntity, ct).ConfigureAwait(false);
    }

    public async Task<(IReadOnlyList<AnnualReturnView> Items, string? Next, int Limit)> QueryAsync(
        string? cursor, int? limit, string? status, string? returnType, string? referencePeriod, CancellationToken ct)
    {
        var take = KeysetPaging.Clamp(limit);
        var after = Dsar.DsarReader.Cursor(cursor);
        var legalEntity = LegalEntity;
        var query = db.Set<AnnualReturnRow>().AsNoTracking().Where(r => r.LegalEntityId == legalEntity);
        if (!string.IsNullOrWhiteSpace(status))
        {
            var wanted = status.Trim().ToUpperInvariant();
            query = query.Where(r => r.Status == wanted);
        }

        if (!string.IsNullOrWhiteSpace(returnType))
        {
            var wanted = returnType.Trim().ToUpperInvariant();
            query = query.Where(r => r.ReturnType == wanted);
        }

        if (!string.IsNullOrWhiteSpace(referencePeriod))
        {
            var wanted = referencePeriod.Trim();
            query = query.Where(r => r.ReferencePeriod == wanted);
        }

        var allIds = await query.Select(r => r.ReturnId).ToListAsync(ct).ConfigureAwait(false);
        var pageIds = KeysetPaging.IdsAfter(allIds, after, take + 1).ToList();
        var rows = (await query.Where(r => pageIds.Contains(r.ReturnId)).ToListAsync(ct).ConfigureAwait(false)).OrderBy(r => r.ReturnId).ToList();
        var (page, next) = KeysetPaging.Slice(rows, take, r => KeysetPaging.Encode(KeysetPaging.Part(r.ReturnId)));
        return (await ViewsAsync(page, ct).ConfigureAwait(false), next, take);
    }

    public async Task<Result<(IReadOnlyList<AnnualReturnLine> Items, string? Next, int Limit)>> LinesAsync(Guid id, string? cursor, int? limit, CancellationToken ct)
    {
        var loaded = await FindAsync(id, ct).ConfigureAwait(false);
        if (loaded is null)
        {
            return Err("NOT-FOUND", "The annual return does not exist in your legal entity.");
        }

        var take = KeysetPaging.Clamp(limit);
        if (!KeysetPaging.TryDecode(cursor, 1, out var parts) || (parts is not null && !KeysetPaging.TryLong(parts[0], out _)))
        {
            return Err("VALIDATION-BLOCKING", "The cursor is malformed.");
        }

        var afterNo = parts is null ? 0 : (int)long.Parse(parts[0], CultureInfo.InvariantCulture);
        var rows = await db.Set<AnnualReturnLineRow>().AsNoTracking().Where(l => l.ReturnId == id && l.LineNo > afterNo).OrderBy(l => l.LineNo).Take(take + 1)
            .ToListAsync(ct).ConfigureAwait(false);
        var (page, next) = KeysetPaging.Slice(rows, take, l => KeysetPaging.Encode(KeysetPaging.Part((long)l.LineNo)));
        return ((IReadOnlyList<AnnualReturnLine>)[.. page.Select(ToLine)], next, take);
    }

    private static AnnualReturnLine ToLine(AnnualReturnLineRow row)
    {
        var p = JsonSerializer.Deserialize<ResidentialPropertyPolicy>(row.Data, Json)!;
        return new AnnualReturnLine
        {
            LineNo = row.LineNo,
            PolicyNumber = p.PolicyNumber,
            HolderAfmMasked = Mask(p.HolderAfm),
            HolderName = p.HolderName,
            CoverStart = new BusinessDate(p.CoverStart),
            CoverEnd = new BusinessDate(p.CoverEnd),
            CoveredRisks = p.CoveredRisks,
            InsuredCapital = p.InsuredCapital?.ToString(CultureInfo.InvariantCulture),
            Currency = p.Currency,
            Prefecture = p.Prefecture,
            Municipality = p.Municipality,
            Street = p.Street,
            StreetNumber = p.StreetNumber,
            Postcode = p.Postcode,
            Floor = p.Floor,
            AreaSqm = p.AreaSqm?.ToString(CultureInfo.InvariantCulture),
            ConstructionYear = p.ConstructionYear,
            RegistrationNumber = p.RegistrationNumber,
            PreviousRegistrationNumber = p.PreviousRegistrationNumber,
        };
    }

    // --- build and validate ---

    private static string Csv(string? value)
    {
        var text = value ?? string.Empty;
        return text.AsSpan().IndexOfAny(",\"\r\n;") >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    /// <summary>The deterministic return file text: header and one row per record in record order. Neutral CSV; the authority layout is Unverified (pack concern).</summary>
    // TODO(hardening): render through the country pack's StatutoryDataReturnFormat (REQ-DAT-128) and store the file in the DOC archive.
    internal static string FileText(IEnumerable<ResidentialPropertyPolicy> policies)
    {
        var text = new StringBuilder("afm,name,policy_number,cover_start,cover_end,risks,insured_capital,prefecture,municipality,street,street_number,postcode,floor,area_sqm,construction_year,registration_number,previous_registration_number\n");
        foreach (var p in policies)
        {
            text.Append(string.Join(
                ',', Csv(p.HolderAfm), Csv(p.HolderName), Csv(p.PolicyNumber), p.CoverStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                p.CoverEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Csv(string.Join('+', p.CoveredRisks)),
                p.InsuredCapital?.ToString(CultureInfo.InvariantCulture), Csv(p.Prefecture), Csv(p.Municipality), Csv(p.Street), Csv(p.StreetNumber), Csv(p.Postcode),
                Csv(p.Floor), p.AreaSqm?.ToString(CultureInfo.InvariantCulture), p.ConstructionYear?.ToString(CultureInfo.InvariantCulture),
                Csv(p.RegistrationNumber), Csv(p.PreviousRegistrationNumber))).Append('\n');
        }

        return text.ToString();
    }

    private static AnnualReturnFinding Finding(string code, bool blocking, string message, int? line = null, string? field = null) => new()
    {
        Code = code,
        Severity = blocking ? AnnualReturnFinding.SeverityValue.Blocking : AnnualReturnFinding.SeverityValue.Warning,
        LineNo = line,
        Field = field,
        Message = message,
    };

    private async Task<List<AnnualReturnFinding>> ValidateAsync(
        IReadOnlyList<ResidentialPropertyPolicy> policies, ReturnRules rules, BusinessDate from, BusinessDate to, CancellationToken ct)
    {
        var findings = new List<AnnualReturnFinding>();
        if (!rules.ReturnRulesComplete)
        {
            findings.Add(Finding("RULES_MISSING", true, "The return rules (in-scope risks or deadline) are empty; a return cannot be validated without them."));
        }

        if (!rules.IsSettled)
        {
            findings.Add(Finding("RULES_UNVERIFIED", false, $"The return layout, rules and deadline have legal status {rules.Status}; Production refuses approval and filing until they are Settled."));
        }

        if (policies.Count == 0)
        {
            findings.Add(Finding("EMPTY_RETURN", true, "The source holds no residential property policy for the period."));
        }

        var validator = services.GetService<IIdValidator>();
        var afmResults = new Dictionary<string, bool>(StringComparer.Ordinal);
        var seenPolicies = new HashSet<string>(StringComparer.Ordinal);
        var seenRegistrations = new HashSet<string>(StringComparer.Ordinal);
        var scope = rules.ReturnRisks.Select(r => r.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < policies.Count; i++)
        {
            var n = i + 1;
            var p = policies[i];
            void Missing(string field, bool empty)
            {
                if (empty)
                {
                    findings.Add(Finding("MISSING_FIELD", true, $"{field} is empty.", n, field));
                }
            }

            Missing("policyNumber", string.IsNullOrWhiteSpace(p.PolicyNumber));
            Missing("holderAfm", string.IsNullOrWhiteSpace(p.HolderAfm));
            Missing("holderName", string.IsNullOrWhiteSpace(p.HolderName));
            Missing("coveredRisks", p.CoveredRisks.Count == 0);
            Missing("insuredCapital", p.InsuredCapital is null or <= 0);
            Missing("prefecture", string.IsNullOrWhiteSpace(p.Prefecture));
            Missing("municipality", string.IsNullOrWhiteSpace(p.Municipality));
            Missing("street", string.IsNullOrWhiteSpace(p.Street));
            Missing("streetNumber", string.IsNullOrWhiteSpace(p.StreetNumber));
            Missing("postcode", string.IsNullOrWhiteSpace(p.Postcode));
            Missing("floor", string.IsNullOrWhiteSpace(p.Floor));
            Missing("areaSqm", p.AreaSqm is null or <= 0);
            Missing("constructionYear", p.ConstructionYear is null or <= 0);
            Missing("registrationNumber", string.IsNullOrWhiteSpace(p.RegistrationNumber));

            if (p.ConstructionYear is { } year && year > 0 && (year < 1800 || year > to.Year))
            {
                findings.Add(Finding("CONSTRUCTION_YEAR", true, $"Construction year {year} is outside 1800..{to.Year}.", n, "constructionYear"));
            }

            if (p.CoverEnd < p.CoverStart)
            {
                findings.Add(Finding("COVER_DATES", true, "The cover ends before it starts.", n, "coverEnd"));
            }
            else if (p.CoverEnd < from.Value || p.CoverStart > to.Value)
            {
                findings.Add(Finding("OUT_OF_PERIOD", true, "The cover does not overlap the reference period.", n, "coverStart"));
            }

            if (p.CoveredRisks.Count > 0 && scope.Count > 0 && !p.CoveredRisks.Any(r => scope.Contains(r.ToUpperInvariant())))
            {
                findings.Add(Finding("OUT_OF_SCOPE", true, "The policy covers none of the in-scope risks.", n, "coveredRisks"));
            }

            if (!string.IsNullOrWhiteSpace(p.PolicyNumber) && !seenPolicies.Add(p.PolicyNumber))
            {
                findings.Add(Finding("DUPLICATE_POLICY", true, $"Policy {p.PolicyNumber} appears more than once.", n, "policyNumber"));
            }

            if (!string.IsNullOrWhiteSpace(p.RegistrationNumber) && !seenRegistrations.Add(p.RegistrationNumber))
            {
                findings.Add(Finding("DUPLICATE_REGISTRATION", true, $"Registration number {p.RegistrationNumber} appears more than once.", n, "registrationNumber"));
            }

            if (!string.IsNullOrWhiteSpace(p.HolderAfm))
            {
                if (!afmResults.TryGetValue(p.HolderAfm, out var valid))
                {
                    valid = await AfmValidAsync(validator, p.HolderAfm, ct).ConfigureAwait(false);
                    afmResults[p.HolderAfm] = valid;
                }

                if (!valid)
                {
                    findings.Add(Finding("AFM_CHECK_DIGIT", true, "The tax number does not pass the check-digit validation.", n, "holderAfm"));
                }
            }
        }

        return findings;
    }

    /// <summary>Fail closed: an unbound validator or an unsupported scheme is "not valid".</summary>
    private static async Task<bool> AfmValidAsync(IIdValidator? validator, string afm, CancellationToken ct)
    {
        if (validator is null)
        {
            return false;
        }

        try
        {
            var result = await validator.ValidateAsync(new IdScheme("AFM"), afm, IdValidationContext.None, ct).ConfigureAwait(false);
            return result.Status == IdValidationStatus.Valid;
        }
        catch (SpiException)
        {
            return false;
        }
    }

    private void ApplyFindings(AnnualReturnRow row, List<AnnualReturnFinding> findings)
    {
        var blocking = findings.Count(f => f.Severity == AnnualReturnFinding.SeverityValue.Blocking);
        var stored = findings.OrderBy(f => f.Severity).Take(MaxStoredFindings).ToList();
        if (findings.Count > MaxStoredFindings)
        {
            stored[^1] = Finding("FINDINGS_TRUNCATED", false, $"{findings.Count - MaxStoredFindings + 1} more findings are not listed; the counts are exact.");
        }

        row.Findings = Serialize(stored);
        row.BlockingCount = blocking;
        row.WarningCount = findings.Count - blocking;
        row.ValidatedAt = Now;
    }

    // --- commands ---

    private void History(AnnualReturnRow row, string kind, string? from, string? to, string? text) =>
        db.Add(new AnnualReturnHistoryRow
        {
            HistoryId = Guid.NewGuid(),
            ReturnId = row.ReturnId,
            LegalEntityId = row.LegalEntityId,
            Kind = kind,
            FromStatus = from,
            ToStatus = to,
            Actor = Actor,
            At = Now,
            Text = text,
        });

    private void Transition(AnnualReturnRow row, string to, string? text = null)
    {
        History(row, "TRANSITION", row.Status, to, text);
        row.Status = to;
    }

    private async Task<Result<AnnualReturnView>> SaveAsync(AnnualReturnRow row, CancellationToken ct)
    {
        row.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Err("RETURN-STATE", "The return changed meanwhile; reload and try again.");
        }

        return (await ViewsAsync([row], ct).ConfigureAwait(false))[0];
    }

    private async Task<Result<AnnualReturnRow>> LoadAsync(Guid id, CancellationToken ct) =>
        await FindAsync(id, ct).ConfigureAwait(false) is { } row ? row : Err("NOT-FOUND", "The annual return does not exist in your legal entity.");

    private DomainError? UnverifiedRules(AnnualReturnRow row) =>
        environment.IsProduction() && (row.RulesLegalStatus != ReturnRules.Settled || !Rules.IsSettled)
            ? Err("RETURN-RULES-UNVERIFIED", $"The return rules have legal status {row.RulesLegalStatus}; Production refuses to approve or file a return until they are Settled (D-USR-19).")
            : null;

    public async Task<Result<AnnualReturnView>> GenerateAsync(AnnualReturnGenerateRequest request, CancellationToken ct)
    {
        if (!int.TryParse(request.ReferencePeriod, NumberStyles.None, CultureInfo.InvariantCulture, out var year) || request.ReferencePeriod.Length != 4 || year is < 1990 or > 2100)
        {
            return Err("VALIDATION-BLOCKING", "referencePeriod must be a four-digit year.");
        }

        var legalEntity = LegalEntity;
        var type = A1004;
        var period = year.ToString(CultureInfo.InvariantCulture);
        if (await db.Set<AnnualReturnRow>().AnyAsync(r => r.LegalEntityId == legalEntity && r.ReturnType == type && r.ReferencePeriod == period && r.Status != ReturnStatuses.Superseded, ct).ConfigureAwait(false))
        {
            return Err("RETURN-EXISTS", $"An active {type} return for {period} exists; amend it for a new version.");
        }

        if (request.SubmissionId is { } submissionId)
        {
            var submission = await submissions.FindAsync(submissionId, ct).ConfigureAwait(false);
            if (submission is null)
            {
                return Err("NOT-FOUND", "The submission does not exist in your legal entity.");
            }

            if (submission.SubmissionType != "ANNUAL_RETURN" || !SubmissionStatuses.IsEditable(submission.Status))
            {
                return Err("VALIDATION-BLOCKING", "The submission must be an editable ANNUAL_RETURN submission.");
            }
        }

        var built = await BuildAsync(Guid.NewGuid(), type, year, 1, null, request.SubmissionId, request.Note, ct).ConfigureAwait(false);
        if (built.IsFailure)
        {
            return built.Error!;
        }

        var row = built.Value;
        if (request.SubmissionId is { } linked)
        {
            var attached = await submissions.AttachContentAsync(
                new SubmissionAttachContentRequest
                {
                    Id = linked,
                    Kind = SubmissionAttachContentRequest.KindValue.TaxReturn,
                    RefId = row.ReturnId.ToString("D", CultureInfo.InvariantCulture),
                    Hash = Sha256Hash.Parse(row.FileHash),
                    Label = $"Annual return {row.Number}",
                }, ct).ConfigureAwait(false);
            if (attached.IsFailure)
            {
                db.ChangeTracker.Clear();
                return attached.Error!;
            }
        }

        return await SaveCreatedAsync(row, ct).ConfigureAwait(false);
    }

    private async Task<Result<AnnualReturnView>> SaveCreatedAsync(AnnualReturnRow row, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            return Err("RETURN-EXISTS", "An active return of this type and period already exists.");
        }

        return (await ViewsAsync([row], ct).ConfigureAwait(false))[0];
    }

    /// <summary>Reads the source, validates and adds the return row with its lines and history (not yet saved).</summary>
    private async Task<Result<AnnualReturnRow>> BuildAsync(Guid id, string type, int year, int version, AnnualReturnRow? previous, Guid? submissionId, string? note, CancellationToken ct)
    {
        if (services.GetService<IResidentialPropertyPolicySource>() is not { } source)
        {
            return Err("RETURN-SOURCE-UNAVAILABLE", "No residential property policy source is bound; the return cannot be generated (fail closed).");
        }

        var rules = Rules;
        var from = new BusinessDate(new DateOnly(year, 1, 1));
        var to = new BusinessDate(new DateOnly(year, 12, 31));
        var policies = await source.ListAsync(from.Value, to.Value, ct).ConfigureAwait(false);
        var findings = await ValidateAsync(policies, rules, from, to, ct).ConfigureAwait(false);
        var legalEntity = LegalEntity;
        var now = Now;
        var number = previous is null ? $"RET-{type}-{year}" : $"RET-{type}-{year}-V{version}";
        var capital = policies.Where(p => p.InsuredCapital is > 0).Sum(p => p.InsuredCapital!.Value);
        var row = new AnnualReturnRow
        {
            ReturnId = id,
            LegalEntityId = legalEntity,
            Number = number,
            ReturnType = type,
            ReferencePeriod = year.ToString(CultureInfo.InvariantCulture),
            PeriodFrom = from,
            PeriodTo = to,
            Version = version,
            AmendedFromId = previous?.ReturnId,
            SubmissionId = submissionId ?? previous?.SubmissionId,
            Status = ReturnStatuses.Draft,
            RecordCount = policies.Count,
            ControlTotals = Serialize(new List<AnnualReturnControlTotal>
            {
                new() { Name = "recordCount", Value = policies.Count.ToString(CultureInfo.InvariantCulture) },
                new() { Name = "insuredCapitalTotal", Value = capital.ToString(CultureInfo.InvariantCulture) },
            }),
            FileName = $"{number}.csv",
            FileHash = Sha256Hash.ComputeUtf8(FileText(policies)).Value,
            RulesVersion = rules.Version,
            RulesLegalStatus = rules.Status,
            DueDate = rules.ReturnDue(year),
            PreparedBy = Actor,
            Participants = Serialize(ActorKeys),
            Note = note,
            CreatedAt = now,
            RecordVersion = 1,
        };
        ApplyFindings(row, findings);
        var lineNo = 0;
        foreach (var p in policies)
        {
            db.Add(new AnnualReturnLineRow
            {
                LineId = Guid.NewGuid(),
                ReturnId = id,
                LegalEntityId = legalEntity,
                LineNo = ++lineNo,
                PolicyNumber = p.PolicyNumber ?? string.Empty,
                Data = Serialize(p),
            });
        }

        db.Add(row);
        History(row, "TRANSITION", null, ReturnStatuses.Draft, previous is null ? $"Generated: {policies.Count} records, {row.BlockingCount} blocking findings." : $"Amendment of version {previous.Version}: {policies.Count} records.");
        return row;
    }

    public async Task<Result<AnnualReturnView>> ValidateAsync(AnnualReturnValidateRequest request, CancellationToken ct)
    {
        var loaded = await LoadAsync(request.Id, ct).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var row = loaded.Value;
        if (row.Status != ReturnStatuses.Draft)
        {
            return Err("RETURN-STATE", "Only a DRAFT return can be validated again.");
        }

        var lines = await db.Set<AnnualReturnLineRow>().AsNoTracking().Where(l => l.ReturnId == row.ReturnId).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var policies = lines.Select(l => JsonSerializer.Deserialize<ResidentialPropertyPolicy>(l.Data, Json)!).ToList();
        var rules = Rules;
        ApplyFindings(row, await ValidateAsync(policies, rules, row.PeriodFrom, row.PeriodTo, ct).ConfigureAwait(false));
        row.RulesVersion = rules.Version;
        row.RulesLegalStatus = rules.Status;
        row.DueDate = rules.ReturnDue(int.Parse(row.ReferencePeriod, CultureInfo.InvariantCulture));
        History(row, "TRANSITION", row.Status, row.Status, $"Validated: {row.BlockingCount} blocking, {row.WarningCount} warnings.");
        return await SaveAsync(row, ct).ConfigureAwait(false);
    }

    private void AddParticipants(AnnualReturnRow row) =>
        row.Participants = Serialize(JsonSerializer.Deserialize<List<string>>(row.Participants, Json)!.Concat(ActorKeys).Distinct(StringComparer.Ordinal));

    public async Task<Result<AnnualReturnView>> ApproveAsync(AnnualReturnApproveRequest request, CancellationToken ct)
    {
        var loaded = await LoadAsync(request.Id, ct).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var row = loaded.Value;
        var comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
        return request.Decision == AnnualReturnApproveRequest.DecisionValue.Request
            ? await RequestApprovalAsync(row, comment, ct).ConfigureAwait(false)
            : await DecideAsync(row, request.Decision == AnnualReturnApproveRequest.DecisionValue.Approve, comment, ct).ConfigureAwait(false);
    }

    private async Task<Result<AnnualReturnView>> RequestApprovalAsync(AnnualReturnRow row, string? comment, CancellationToken ct)
    {
        if (row.Status != ReturnStatuses.Draft)
        {
            return Err("RETURN-STATE", "Approval can be requested for a DRAFT return only.");
        }

        if (row.BlockingCount > 0 || row.RecordCount == 0)
        {
            return Err("VALIDATION-BLOCKING", $"The return has {row.BlockingCount} blocking findings; resolve them before approval is requested.");
        }

        if (UnverifiedRules(row) is { } unverified)
        {
            return unverified;
        }

        var hash = ContentHash(row);
        try
        {
            var response = await approvals.RequestAsync(
                new ApprovalRequestRequest
                {
                    Type = ReturnApproval.Type,
                    ObjectRef = ReturnApproval.Subject(row.ReturnId),
                    PayloadHash = hash,
                    Authority = new ApprovalAuthority
                    {
                        Type = ReturnApproval.Type,
                        Codes = new Dictionary<string, string>(StringComparer.Ordinal) { [ReturnApproval.ReturnTypeDimension] = row.ReturnType },
                    },
                    ReferralRole = ReturnApproval.ReferralRole,
                    Editors = JsonSerializer.Deserialize<List<string>>(row.Participants, Json),
                    Reason = $"Annual return {row.Number} ({row.ReturnType} {row.ReferencePeriod}, {row.RecordCount} records)" + (comment is null ? string.Empty : ": " + comment),
                },
                CommandOptions.New(),
                ct).ConfigureAwait(false);
            row.ApprovalRequestId = response.Request.RequestId;
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }

        row.ContentHash = hash.Value;
        row.ApprovalStatus = ReturnApprovalStatuses.Pending;
        row.RequestedBy = Actor;
        AddParticipants(row);
        Transition(row, ReturnStatuses.Ready, comment ?? "Approval requested.");
        return await SaveAsync(row, ct).ConfigureAwait(false);
    }

    private async Task<Result<AnnualReturnView>> DecideAsync(AnnualReturnRow row, bool approve, string? comment, CancellationToken ct)
    {
        if (row.Status != ReturnStatuses.Ready || row.ApprovalStatus != ReturnApprovalStatuses.Pending || row.ApprovalRequestId is not { } requestId || row.ContentHash is null)
        {
            return Err("RETURN-STATE", "Only a READY return with an open approval can be approved or rejected.");
        }

        var participants = JsonSerializer.Deserialize<List<string>>(row.Participants, Json)!;
        if (ActorKeys.Any(k => participants.Contains(k, StringComparer.Ordinal)))
        {
            return Err("APPROVAL-SAME-USER", "The person who prepared, changed or requested approval of a return cannot decide it (maker is not checker).");
        }

        var hash = ContentHash(row);
        if (hash.Value != row.ContentHash)
        {
            return Err("RETURN-STATE", "The return changed after approval was requested.");
        }

        if (approve && UnverifiedRules(row) is { } unverified)
        {
            return unverified;
        }

        try
        {
            await approvals.DecideAsync(
                new ApprovalDecideRequest
                {
                    RequestId = requestId,
                    PayloadHash = hash,
                    Decision = approve ? ApprovalDecideRequest.DecisionValue.Approve : ApprovalDecideRequest.DecisionValue.Reject,
                    Comment = comment,
                },
                CommandOptions.New(),
                ct).ConfigureAwait(false);
            if (approve)
            {
                var verified = await approvals.VerifyForExecutionAsync(
                    new ApprovalVerifyForExecutionRequest { RequestId = requestId, Hash = hash, Type = ReturnApproval.Type, ObjectRef = ReturnApproval.Subject(row.ReturnId) },
                    ct).ConfigureAwait(false);
                if (!verified.Ok || verified.Authority.Type != ReturnApproval.Type)
                {
                    return Err("RETURN-NOT-APPROVED", "The approval does not cover this return's content.");
                }
            }
        }
        catch (DomainException ex)
        {
            return ex.Error.Code.Module == ModuleCode.PLT && ex.Error.Code.Name is "SELF-APPROVAL" or "EDITOR-CANNOT-APPROVE"
                ? Err("APPROVAL-SAME-USER", "The approver took part in the content (maker is not checker).")
                : ex.Error;
        }

        if (approve)
        {
            row.ApprovalStatus = ReturnApprovalStatuses.Approved;
            row.ApprovedBy = Actor;
            History(row, "TRANSITION", row.Status, row.Status, comment ?? "Approved.");
        }
        else
        {
            row.ApprovalStatus = ReturnApprovalStatuses.None;
            row.ApprovalRequestId = null;
            row.ContentHash = null;
            row.RequestedBy = null;
            Transition(row, ReturnStatuses.Draft, comment ?? "Approval rejected.");
        }

        return await SaveAsync(row, ct).ConfigureAwait(false);
    }

    public async Task<Result<AnnualReturnView>> SubmitAsync(AnnualReturnSubmitRequest request, CancellationToken ct)
    {
        var loaded = await LoadAsync(request.Id, ct).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var row = loaded.Value;
        if (row.Status != ReturnStatuses.Ready)
        {
            return Err("RETURN-STATE", "Only a READY return can be submitted; a submitted one is never changed.");
        }

        if (row.ApprovalStatus != ReturnApprovalStatuses.Approved || row.ContentHash is null || ContentHash(row).Value != row.ContentHash)
        {
            return Err("RETURN-NOT-APPROVED", "The return needs an approval of its current content before it is submitted.");
        }

        if (UnverifiedRules(row) is { } unverified)
        {
            return unverified;
        }

        row.FilingChannel = request.Channel.Trim();
        row.FiledAt = request.FiledAt ?? Now;
        row.Filer = string.IsNullOrWhiteSpace(request.Filer) ? Actor : request.Filer.Trim();
        row.FilingReference = request.FilingReference.Trim();
        Transition(row, ReturnStatuses.Submitted, $"Filed through {row.FilingChannel}, reference {row.FilingReference}.");
        events.Publish(new OutgoingEvent(
            EventDescriptor.From(AnnualReturnSubmittedV1.Descriptor), "AnnualReturn", row.ReturnId.ToString("D", CultureInfo.InvariantCulture),
            new AnnualReturnSubmittedV1
            {
                ReturnId = row.ReturnId,
                ReturnType = row.ReturnType,
                Period = DateRange.Of(row.PeriodFrom, row.PeriodTo.AddDays(1)),
                Receipt = row.FilingReference,
            },
            BusinessKeys.Empty.With("returnId", row.ReturnId.ToString("D", CultureInfo.InvariantCulture))) { OccurredAt = Now });
        return await SaveAsync(row, ct).ConfigureAwait(false);
    }

    public async Task<Result<AnnualReturnView>> RecordReceiptAsync(AnnualReturnRecordReceiptRequest request, CancellationToken ct)
    {
        var loaded = await LoadAsync(request.Id, ct).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var row = loaded.Value;
        if (row.Status != ReturnStatuses.Submitted)
        {
            return Err("RETURN-STATE", "A receipt can be recorded for a SUBMITTED return only.");
        }

        row.ReceiptOutcome = request.Outcome.ToString().ToUpperInvariant();
        row.ReceiptReference = request.Reference.Trim();
        row.ReceiptNote = request.Note?.Trim();
        row.ReceiptAt = Now;
        Transition(row, row.ReceiptOutcome, request.Note);
        return await SaveAsync(row, ct).ConfigureAwait(false);
    }

    public async Task<Result<AnnualReturnView>> AmendAsync(AnnualReturnAmendRequest request, CancellationToken ct)
    {
        var loaded = await LoadAsync(request.Id, ct).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var previous = loaded.Value;
        if (previous.Status is not (ReturnStatuses.Acknowledged or ReturnStatuses.Rejected))
        {
            return Err("RETURN-STATE", "Only an ACKNOWLEDGED or REJECTED return can be amended.");
        }

        if (services.GetService<IResidentialPropertyPolicySource>() is null)
        {
            return Err("RETURN-SOURCE-UNAVAILABLE", "No residential property policy source is bound; the return cannot be built again (fail closed).");
        }

        // The unique "one active return" index needs the old row out of the way first (the command runs in one transaction).
        var reason = request.Reason.Trim();
        Transition(previous, ReturnStatuses.Superseded, $"Superseded by an amendment: {reason}");
        previous.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            return Err("RETURN-STATE", "The return was already amended or changed meanwhile.");
        }

        var built = await BuildAsync(Guid.NewGuid(), previous.ReturnType, int.Parse(previous.ReferencePeriod, CultureInfo.InvariantCulture), previous.Version + 1, previous, previous.SubmissionId, reason, ct)
            .ConfigureAwait(false);
        if (built.IsFailure)
        {
            throw new DomainException(built.Error!);
        }

        var saved = await SaveCreatedAsync(built.Value, ct).ConfigureAwait(false);
        return saved;
    }
}
