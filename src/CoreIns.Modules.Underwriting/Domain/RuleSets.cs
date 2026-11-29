using System.Globalization;
using System.Text.Json;
using CoreIns.Platform.Errors;
using CoreIns.Rules;
using CoreIns.Rules.DecisionTables;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Underwriting.Domain;

/// <summary>
/// The risk facts the underwriting rules read, taken from the POL risk snapshot (REQ-UW-055). The snapshot is the same motor
/// risk tree RAT rates: PFC product MOTOR-GR elements <c>vehicle</c> and <c>driver</c>. Fields the rules do not use are ignored.
/// </summary>
internal sealed record UwRisk(
    string VehicleElementId,
    DateOnly FirstRegistrationDate,
    decimal VehicleValue,
    int EngineCc,
    string Usage,
    IReadOnlyList<DateOnly> DriverBirthDates,
    int ClaimsLast5Years)
{
    /// <summary>Reads the snapshot. Missing or malformed values are UW-ERR-SNAPSHOT. A missing vehicle value counts as 0 (no value-based referral).</summary>
    public static UwRisk Parse(JsonElement tree)
    {
        try
        {
            var vehicle = tree.GetProperty("vehicle");
            var driver = tree.GetProperty("driver");
            return new UwRisk(
                vehicle.TryGetProperty("elementId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString()! : "vehicle-1",
                new DateOnly(vehicle.GetProperty("firstRegistrationYear").GetInt32(), 1, 1),
                vehicle.TryGetProperty("vehicleValue", out var value) && value.ValueKind != JsonValueKind.Null ? ReadDecimal(value) : 0m,
                vehicle.GetProperty("engineCapacityCc").GetInt32(),
                vehicle.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.String ? usage.GetString()! : "PRIVATE",
                [DateOnly.ParseExact(driver.GetProperty("dateOfBirth").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture)],
                driver.TryGetProperty("claimsLast5Years", out var claims) && claims.ValueKind == JsonValueKind.Number ? claims.GetInt32() : 0);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException or JsonException or ArgumentOutOfRangeException or OverflowException or ArgumentException)
        {
            throw new DomainException(DomainError.Of(ModuleCode.UW, "SNAPSHOT", $"The risk snapshot is not a valid motor risk: {ex.Message}"));
        }
    }

    /// <summary>
    /// The approval fingerprint (REQ-UW-091, PRD-04 §7.3): SHA-256 (lower-case hex) of every fact the rules read, in a fixed
    /// canonical form, at <paramref name="effectiveDate"/> (the ages the rules compute depend on it). An approval holds while
    /// the fingerprint is unchanged; tolerances per input are later work (every input is EXACT here). The rule set (code,
    /// version, content hash) and the raising rule are part of it, so a new rule-set version invalidates older approvals. The
    /// element id is part of the issue key, not of the facts, and is left out.
    /// </summary>
    public string Fingerprint(DateOnly effectiveDate, string ruleSet, string ruleId)
    {
        var canonical = string.Join(
            '\n',
            "v2",
            "ruleSet=" + ruleSet,
            "rule=" + ruleId,
            "effectiveDate=" + effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "vehicleFirstRegistration=" + FirstRegistrationDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "vehicleValue=" + DecimalRounding.RoundTo(VehicleValue, 2, DecimalRounding.DefaultMoneyMode).ToString("0.00", CultureInfo.InvariantCulture),
            "engineCc=" + EngineCc.ToString(CultureInfo.InvariantCulture),
            "usage=" + Usage,
            "driverBirthDates=" + string.Join(',', DriverBirthDates.Order().Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))),
            "claimsLast5Years=" + ClaimsLast5Years.ToString(CultureInfo.InvariantCulture));
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>
    /// The carry-forward fingerprint (BO-UW-13): the raw facts a rule read and the rule id, without the effective date and the rule-set
    /// version. An approval of the expiring term carries to the renewal job while this is unchanged (ages move with time; the
    /// facts the underwriter saw do not). TODO(hardening): tolerances per input and a cap on consecutive carries.
    /// </summary>
    public string CarryFingerprint(string ruleId)
    {
        var canonical = string.Join(
            '\n',
            "carry-v1",
            "rule=" + ruleId,
            "vehicleFirstRegistration=" + FirstRegistrationDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "vehicleValue=" + DecimalRounding.RoundTo(VehicleValue, 2, DecimalRounding.DefaultMoneyMode).ToString("0.00", CultureInfo.InvariantCulture),
            "engineCc=" + EngineCc.ToString(CultureInfo.InvariantCulture),
            "usage=" + Usage,
            "driverBirthDates=" + string.Join(',', DriverBirthDates.Order().Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))),
            "claimsLast5Years=" + ClaimsLast5Years.ToString(CultureInfo.InvariantCulture));
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>
    /// The facts the rules read at <paramref name="effectiveDate"/> in a form without personal data, stored with POL's evaluation
    /// for the referral workbench (D-USR-13): the vehicle facts as read, the vehicle age and the youngest driver's age band the
    /// rules compute (the birth date is P2 and is never stored by UW).
    /// </summary>
    public UwFactsRecord Derived(DateOnly effectiveDate) => new(
        effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        FirstRegistrationDate.Year,
        WholeYears(FirstRegistrationDate, effectiveDate),
        VehicleValue > 0m ? DecimalRounding.RoundTo(VehicleValue, 2, DecimalRounding.DefaultMoneyMode).ToString("0.00", CultureInfo.InvariantCulture) : null,
        EngineCc,
        Usage,
        DriverBirthDates.Count == 0 ? null : AgeBand(WholeYears(DriverBirthDates.Max(), effectiveDate)),
        ClaimsLast5Years);

    /// <summary>Age bands of the workbench (ReferralDriverAgeBand); the bounds follow the rule thresholds (18, 21).</summary>
    public static string AgeBand(int age) => age switch
    {
        < 18 => "UNDER_18",
        <= 20 => "FROM_18_TO_20",
        <= 24 => "FROM_21_TO_24",
        <= 29 => "FROM_25_TO_29",
        <= 69 => "FROM_30_TO_69",
        _ => "FROM_70",
    };

    /// <summary>Whole years from <paramref name="from"/> to <paramref name="to"/> (the rule engine's ageAt / yearsBetween).</summary>
    public static int WholeYears(DateOnly from, DateOnly to)
    {
        var years = to.Year - from.Year;
        return to < from.AddYears(years) ? years - 1 : years;
    }

    private static decimal ReadDecimal(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("amount", out var amount))
        {
            element = amount;
        }

        var text = element.ValueKind == JsonValueKind.String ? element.GetString() : element.ValueKind == JsonValueKind.Number ? element.GetRawText() : null;
        if (text is null || !IsPlainAmount(text)
            || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            throw new FormatException("the vehicle value must be an amount with at most two decimals");
        }

        return value;
    }

    /// <summary>
    /// Plain decimal text: 1–9 digits, optionally a point and 1–2 decimals followed only by zeros (same language as
    /// <c>^[0-9]{1,9}(\.[0-9]{1,2}0*)?$</c>). Hand-written so that no regex timeout can turn a valid request into a 500 under load.
    /// </summary>
    private static bool IsPlainAmount(string text)
    {
        var point = text.IndexOf('.', StringComparison.Ordinal);
        var whole = point < 0 ? text : text[..point];
        if (whole.Length is < 1 or > 9 || !whole.All(char.IsAsciiDigit))
        {
            return false;
        }

        if (point < 0)
        {
            return true;
        }

        var fraction = text[(point + 1)..];
        return fraction.Length >= 1 && fraction.All(char.IsAsciiDigit) && (fraction.Length <= 2 || fraction[2..].All(c => c == '0'));
    }
}

/// <summary>The stored form of <see cref="UwRisk.Derived"/> (uw.evaluation.facts, camelCase JSON). No personal data.</summary>
internal sealed record UwFactsRecord(
    string EffectiveDate,
    int FirstRegistrationYear,
    int VehicleAgeYears,
    string? VehicleValue,
    int EngineCc,
    string Usage,
    string? YoungestDriverAgeBand,
    int ClaimsLast5Years);

internal sealed record RuleVariableDto(string Name, string Type, string Expression);

internal sealed record RuleColumnDto(string Name, string Type, string Expression);

internal sealed record RuleOutputDto(string Name, string Type);

/// <summary>
/// What the workbench shows for a referral rule (D-SL5): the derived fact the rule reads and its declared threshold, copied from the
/// rule's own condition (the illustrative thresholds; never a new number). A rule without it declares no limit.
/// </summary>
internal sealed record RuleExplainDto(string Fact, string Limit);

internal sealed record RuleRowDto(string Id, List<string> Conditions, List<string> Outputs, RuleExplainDto? Explain = null);

/// <summary>One test case of a rule-set version (REQ-UW-038): a risk and the rule ids that must hit.</summary>
internal sealed record RuleTestCaseDto(
    string Name, string FirstRegistrationYear, string VehicleValue, int EngineCc, string Usage, List<string> DriverBirthDates,
    int ClaimsLast5Years, string EffectiveDate, List<string> ExpectedRuleIds);

/// <summary>An underwriting rule set version as stored: a decision table, its metadata and its test cases (REQ-UW-030..032, -038).</summary>
internal sealed record RuleSetDto(
    string Code,
    string Version,
    string ProductCode,
    string Checkpoint,
    string EffectiveFrom,
    string DataStatus,
    string Note,
    string HitPolicy,
    List<RuleVariableDto> Variables,
    List<RuleColumnDto> Inputs,
    List<RuleOutputDto> Outputs,
    List<RuleRowDto> Rules,
    List<RuleTestCaseDto> TestCases);

/// <summary>A rule set compiled on the shared rule engine.</summary>
internal sealed class CompiledRuleSet
{
    public static readonly InputSchema Schema = InputSchema.Define()
        .Variable("effectiveDate", RuleType.Date)
        .Variable("vehicleFirstRegistration", RuleType.Date)
        .Variable("vehicleValue", RuleType.Decimal)
        .Variable("engineCc", RuleType.Int)
        .Variable("usage", RuleType.String)
        .Variable("driverBirthDates", RuleType.ListOf(RuleType.Date))
        .Variable("claimsLast5Years", RuleType.Int)
        .Build();

    private CompiledRuleSet(RuleSetDto dto, CompiledDecisionTable table)
    {
        Dto = dto;
        Table = table;
    }

    public RuleSetDto Dto { get; }

    public CompiledDecisionTable Table { get; }

    public string Hash => Table.ContentHash;

    public static RuleInputs Facts(UwRisk risk, DateOnly effectiveDate) => Schema.NewInputs()
        .Set("effectiveDate", effectiveDate)
        .Set("vehicleFirstRegistration", risk.FirstRegistrationDate)
        .Set("vehicleValue", risk.VehicleValue)
        .Set("engineCc", risk.EngineCc)
        .Set("usage", risk.Usage)
        .Set("driverBirthDates", RuleValue.List(risk.DriverBirthDates.Select(d => (RuleValue)d)))
        .Set("claimsLast5Years", risk.ClaimsLast5Years)
        .Build();

    /// <summary>Compiles the table and refuses a version whose test cases do not pass or do not cover every rule (REQ-UW-036, -038, -040).</summary>
    public static CompiledRuleSet Compile(RuleSetDto dto)
    {
        try
        {
            var table = BuildTable(dto);
            var readiness = table.CheckActivationReadiness(BuildCases(dto), requireEveryRuleCovered: true);
            if (!readiness.CanActivate)
            {
                throw new DomainException(DomainError.Of(ModuleCode.UW, "RULESET-UNRESOLVED", $"Rule set {dto.Code} {dto.Version} cannot be activated: {readiness.RefusalReason}"));
            }

            return new CompiledRuleSet(dto, table);
        }
        catch (RuleCompileException ex)
        {
            throw new DomainException(DomainError.Of(ModuleCode.UW, "RULESET-UNRESOLVED", $"Rule set {dto.Code} does not compile: {ex.Message}"));
        }
    }

    /// <summary>Compiles the decision table of a definition without the test-case gate (authoring: <see cref="RuleSetAnalysis"/>).</summary>
    internal static CompiledDecisionTable BuildTable(RuleSetDto dto)
    {
        var environment = RuleEnvironment.Create(Schema);
        var definition = new DecisionTableDefinition(
            new DecisionTableMetadata(dto.Code, dto.Version, DecisionTableStatus.Active, DateOnly.ParseExact(dto.EffectiveFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture)),
            Enum.Parse<HitPolicy>(dto.HitPolicy, ignoreCase: true),
            [.. dto.Inputs.Select(i => new InputColumn(i.Name, ParseType(i.Type), i.Expression))],
            [.. dto.Outputs.Select(o => new OutputColumn(o.Name, ParseType(o.Type)))],
            [.. dto.Rules.Select(r => new DecisionRule(r.Id, r.Conditions, r.Outputs))])
        {
            Variables = [.. dto.Variables.Select(v => new TableVariable(v.Name, ParseType(v.Type), v.Expression))],
        };
        return CompiledDecisionTable.Compile(definition, environment);
    }

    internal static List<DecisionTableTestCase> BuildCases(RuleSetDto dto) => [.. dto.TestCases.Select(BuildCase)];

    internal static DecisionTableTestCase BuildCase(RuleTestCaseDto c) => new(
        c.Name,
        Facts(
            new UwRisk(
                "vehicle-1", new DateOnly(int.Parse(c.FirstRegistrationYear, CultureInfo.InvariantCulture), 1, 1),
                decimal.Parse(c.VehicleValue, CultureInfo.InvariantCulture), c.EngineCc, c.Usage,
                [.. c.DriverBirthDates.Select(d => DateOnly.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture))], c.ClaimsLast5Years),
            DateOnly.ParseExact(c.EffectiveDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)),
        c.ExpectedRuleIds);

    private static RuleType ParseType(string type) => type switch
    {
        "string" => RuleType.String,
        "int" => RuleType.Int,
        "decimal" => RuleType.Decimal,
        "date" => RuleType.Date,
        "bool" => RuleType.Bool,
        _ => throw new DomainException(DomainError.Of(ModuleCode.UW, "RULESET-UNRESOLVED", $"Unknown column type '{type}'.")),
    };
}

internal static class RuleSetJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize(RuleSetDto dto) => JsonSerializer.Serialize(dto, Options);

    public static RuleSetDto Deserialize(string json) => JsonSerializer.Deserialize<RuleSetDto>(json, Options)!;
}

/// <summary>
/// The rule sets of PFC product MOTOR-GR 1.0: UW-MOTOR-GR-Q (PRE_QUOTE: eligibility declines) and UW-MOTOR-GR-B (PRE_BIND: the declines
/// again plus the referrals), the codes its <c>uwRuleSets</c> reference names. <b>The thresholds are illustrative</b>, like the rating
/// tables (D-SLC-04): they exercise the referral and decline paths and are not an underwriting guideline.
/// </summary>
internal static class BuiltInRuleSets
{
    public const string QuoteCode = "UW-MOTOR-GR-Q";
    public const string BindCode = "UW-MOTOR-GR-B";
    public const string RenewalCode = "UW-MOTOR-GR-R";
    public const string Note = "ILLUSTRATIVE TEST DATA. These thresholds are made up for development and tests; they are not an approved underwriting guideline.";

    public const string FactDriverAge = "youngestDriverAge";
    public const string FactVehicleAge = "vehicleAgeYears";
    public const string FactVehicleValue = "vehicleValue";

    private static RuleRowDto R(string id, string[] conditions, params string[] outputs) => new(id, [.. conditions], [.. outputs]);

    private static RuleRowDto WithExplain(RuleRowDto rule, string fact, string limit) => rule with { Explain = new RuleExplainDto(fact, limit) };

    /// <summary>The built-in explain of a referral rule whose conditions are unchanged (rule sets stored before explain existed).</summary>
    public static RuleExplainDto? BuiltInExplain(string ruleSetCode, RuleRowDto stored)
    {
        var builtIn = (ruleSetCode == BindCode ? Bind("MOTOR-GR") : null)?.Rules.FirstOrDefault(r => r.Id == stored.Id);
        return builtIn is not null && builtIn.Conditions.SequenceEqual(stored.Conditions, StringComparer.Ordinal) ? builtIn.Explain : null;
    }

    private static readonly RuleRowDto[] Declines =
    [
        R("DECLINE-UNDERAGE-DRIVER", ["< 18", "-", "-", "-", "-"], "\"DECLINE\"", "\"DRIVER_UNDERAGE\"", "\"DECLINE\"", "\"PRE_QUOTE\"",
            "\"The driver is under 18.\"", "\"Ο οδηγός είναι κάτω των 18 ετών.\""),
        R("DECLINE-CLAIMS-HISTORY", ["-", "-", "-", ">= 5", "-"], "\"DECLINE\"", "\"CLAIMS_HISTORY\"", "\"DECLINE\"", "\"PRE_QUOTE\"",
            "\"Five or more claims in the last five years.\"", "\"Πέντε ή περισσότερες ζημιές την τελευταία πενταετία.\""),
        R("DECLINE-USAGE", ["-", "-", "-", "-", "== \"BUSINESS\""], "\"DECLINE\"", "\"USAGE_NOT_ELIGIBLE\"", "\"DECLINE\"", "\"PRE_QUOTE\"",
            "\"Business use is not eligible for the private car product.\"", "\"Η επαγγελματική χρήση δεν είναι επιλέξιμη για το ιδιωτικό αυτοκίνητο.\""),
    ];

    private static readonly RuleRowDto[] Referrals =
    [
        WithExplain(R("REFER-YOUNG-DRIVER", ["[18..20]", "-", "-", "-", "-"], "\"REFER\"", "\"DRIVER_AGE_REFERRAL\"", "\"REFER\"", "\"PRE_BIND\"",
            "\"The driver is under 21.\"", "\"Ο οδηγός είναι κάτω των 21 ετών.\""), FactDriverAge, "21"),
        WithExplain(R("REFER-OLD-VEHICLE", ["-", "> 20", "-", "-", "-"], "\"REFER\"", "\"VEHICLE_AGE_REFERRAL\"", "\"REFER\"", "\"PRE_BIND\"",
            "\"The vehicle is older than 20 years.\"", "\"Το όχημα είναι παλαιότερο των 20 ετών.\""), FactVehicleAge, "20"),
        WithExplain(R("REFER-HIGH-VALUE", ["-", "-", "> 100000", "-", "-"], "\"REFER\"", "\"VEHICLE_VALUE_REFERRAL\"", "\"REFER\"", "\"PRE_BIND\"",
            "\"The vehicle value is above 100,000.\"", "\"Η αξία του οχήματος υπερβαίνει τις 100.000.\""), FactVehicleValue, "100000"),
    ];

    /// <summary>
    /// The renewal checkpoint's referrals on top of the bind ones (BO-UW-13): three or four claims in five years renew only after a look
    /// (five or more is a decline already).
    /// </summary>
    private static readonly RuleRowDto[] RenewalReferrals =
    [
        R("REFER-RENEWAL-CLAIMS", ["-", "-", "-", "[3..4]", "-"], "\"REFER\"", "\"RENEWAL_CLAIMS_REFERRAL\"", "\"REFER\"", "\"PRE_BIND\"",
            "\"Three or four claims in the last five years at renewal.\"", "\"Τρεις ή τέσσερις ζημιές την τελευταία πενταετία κατά την ανανέωση.\""),
    ];

    /// <summary>The PRE_QUOTE rule set (declines only).</summary>
    public static RuleSetDto Quote(string productCode) => Build(QuoteCode, productCode, "PRE_QUOTE", Declines, DeclineCases());

    /// <summary>The PRE_BIND rule set (declines and referrals).</summary>
    public static RuleSetDto Bind(string productCode) => Build(BindCode, productCode, "PRE_BIND", [.. Declines, .. Referrals], [.. DeclineCases(), .. ReferralCases()]);

    /// <summary>The RENEWAL rule set: the declines, the bind referrals and the renewal-only referral.</summary>
    public static RuleSetDto Renewal(string productCode) => Build(
        RenewalCode, productCode, "RENEWAL", [.. Declines, .. Referrals, .. RenewalReferrals],
        [.. DeclineCases(), .. ReferralCases(), Case("refer-renewal-claims", "2020", "15000.00", 1400, "PRIVATE", ["1985-06-15"], 3, ["REFER-RENEWAL-CLAIMS"])]);

    private static RuleSetDto Build(string code, string productCode, string checkpoint, RuleRowDto[] rules, List<RuleTestCaseDto> cases) => new(
        code, "1.0", productCode, checkpoint, "2026-01-01", "ILLUSTRATIVE_TEST_DATA", Note, "Collect",
        StandardVariables(), StandardInputs(), StandardOutputs(), [.. rules], cases);

    /// <summary>The derived variables of the standard motor table (rule authoring starts from these columns).</summary>
    public static List<RuleVariableDto> StandardVariables() =>
    [
        new("youngestDriverAge", "int", "ageAt(max(driverBirthDates), effectiveDate)"),
        new("vehicleAgeYears", "int", "yearsBetween(vehicleFirstRegistration, effectiveDate)"),
    ];

    /// <summary>The condition columns of the standard motor table.</summary>
    public static List<RuleColumnDto> StandardInputs() =>
    [
        new("driverAgeIn", "int", "youngestDriverAge"),
        new("vehicleAgeIn", "int", "vehicleAgeYears"),
        new("vehicleValueIn", "decimal", "vehicleValue"),
        new("claimsIn", "int", "claimsLast5Years"),
        new("usageIn", "string", "usage"),
    ];

    /// <summary>The output columns every rule set must have (the evaluation reads them by name).</summary>
    public static List<RuleOutputDto> StandardOutputs() =>
        [new("ruleType", "string"), new("issueType", "string"), new("severity", "string"), new("blockingPoint", "string"), new("messageEn", "string"), new("messageEl", "string")];

    private static List<RuleTestCaseDto> DeclineCases() =>
    [
        Case("accept-typical", "2020", "15000.00", 1400, "PRIVATE", ["1985-06-15"], 0, []),
        Case("decline-underage", "2020", "15000.00", 1400, "PRIVATE", ["2009-06-15"], 0, ["DECLINE-UNDERAGE-DRIVER"]),
        Case("decline-claims", "2020", "15000.00", 1400, "PRIVATE", ["1985-06-15"], 5, ["DECLINE-CLAIMS-HISTORY"]),
        Case("decline-usage", "2020", "15000.00", 1400, "BUSINESS", ["1985-06-15"], 0, ["DECLINE-USAGE"]),
    ];

    private static List<RuleTestCaseDto> ReferralCases() =>
    [
        Case("refer-young-driver", "2020", "15000.00", 1400, "PRIVATE", ["2007-06-15"], 0, ["REFER-YOUNG-DRIVER"]),
        Case("refer-old-vehicle", "2001", "3000.00", 1400, "PRIVATE", ["1985-06-15"], 0, ["REFER-OLD-VEHICLE"]),
        Case("refer-high-value", "2025", "120000.00", 3000, "PRIVATE", ["1985-06-15"], 0, ["REFER-HIGH-VALUE"]),
    ];

    private static RuleTestCaseDto Case(
        string name, string firstRegistrationYear, string value, int cc, string usage, string[] birthDates, int claims, string[] expected) =>
        new(name, firstRegistrationYear, value, cc, usage, [.. birthDates], claims, "2026-11-01", [.. expected]);
}
