using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Platform.Errors;
using CoreIns.Rules;
using CoreIns.SharedKernel;

namespace CoreIns.Modules.Rating.Domain;

/// <summary>
/// One driver of a vehicle: the facts pricing uses (REQ-RAT-031). The driver's element id is only used to assign the driver to a
/// vehicle and never reaches the worksheet.
/// </summary>
internal sealed record DriverRisk(DateOnly BirthDate, int ClaimsLast5Years);

/// <summary>
/// The motor private car risk tree RAT rates (the artefact's input schema, REQ-RAT-031). It follows the PFC product MOTOR-GR
/// elements and field codes (<c>vehicle</c> and <c>driver</c>); the coverage codes are the product's (MTPL, OWN-DAMAGE, WINDSCREEN).
/// Fields the product declares but pricing does not use are accepted and ignored (and never reach the worksheet or its hash);
/// anything else is rejected.
/// <para>
/// A <see cref="MotorRisk"/> is the rating unit of one vehicle with the drivers that drive it. A risk tree is either the single form
/// (<c>vehicle</c> + <c>driver</c>, one unit) or the repeated form (<c>vehicles[]</c> + <c>drivers[]</c>, one unit per vehicle, BO-RAT-10).
/// In the repeated form each driver names the vehicle it drives in <c>vehicleElementId</c>; a driver without it drives every vehicle.
/// The rate tables read all the unit's drivers: the age factor is the youngest driver's, the claims factor is the largest claim count.
/// </para>
/// </summary>
internal sealed record MotorRisk(
    string VehicleElementId,
    DateOnly FirstRegistrationDate,
    int EngineCc,
    decimal? VehicleValue,
    string Usage,
    IReadOnlyList<DriverRisk> Drivers,
    IReadOnlyList<string> Coverages)
{
    /// <summary>Upper bound on vehicles (and on drivers) in one segment.</summary>
    public const int MaxElements = 100;

    private static readonly string[] VehicleFields =
    [
        "elementId", "registrationNumber", "make", "model", "firstRegistrationYear", "engineCapacityCc", "powerKw", "fuelType", "vehicleValue",
        "usage", "garagingPostcode", "ownerType",
    ];

    private static readonly string[] DriverFields = ["elementId", "dateOfBirth", "licenceIssueDate", "bonusMalusClass", "claimsLast5Years"];

    /// <summary>The birth dates of the drivers; the youngest (latest date) sets the age factor.</summary>
    public IEnumerable<DateOnly> DriverBirthDates => Drivers.Select(d => d.BirthDate);

    /// <summary>The largest claim count among the drivers (one driver: that driver's).</summary>
    public int ClaimsLast5Years => Drivers.Max(d => d.ClaimsLast5Years);

    /// <summary>
    /// Parses a risk tree that holds exactly one vehicle (the single form, or <c>vehicles</c> with one entry). Several vehicles are
    /// <see cref="ParseAll"/>'s.
    /// </summary>
    public static MotorRisk Parse(JsonElement tree, string segmentId)
    {
        var all = ParseAll(tree, segmentId);
        return all.Count == 1
            ? all[0]
            : throw Input($"segments[{segmentId}].riskTree", "Exactly one vehicle is expected here.");
    }

    /// <summary>
    /// Parses and validates a risk tree into one rating unit per vehicle, ordered as sent. Attributes the schema does not declare are
    /// rejected (REQ-RAT-033, RAT-ERR-INPUT-UNDECLARED); missing or malformed values are RAT-ERR-INPUT. The result is the normalised input.
    /// </summary>
    public static IReadOnlyList<MotorRisk> ParseAll(JsonElement tree, string segmentId)
    {
        var path = $"segments[{segmentId}].riskTree";
        var root = Object(tree, path);
        Declared(root, path, "vehicle", "driver", "vehicles", "drivers", "coverages");
        var single = root.TryGetProperty("vehicle", out _) || root.TryGetProperty("driver", out _);
        var repeated = root.TryGetProperty("vehicles", out _) || root.TryGetProperty("drivers", out _);
        if (single && repeated)
        {
            throw Input(path, "Send either vehicle and driver, or vehicles and drivers, not both.");
        }

        var vehicles = new List<(JsonElement Element, string Path)>();
        var drivers = new List<(JsonElement Element, string Path)>();
        if (repeated)
        {
            var vehicleArray = Required(root, "vehicles", path);
            var driverArray = Required(root, "drivers", path);
            foreach (var (array, name, list) in new[] { (vehicleArray, "vehicles", vehicles), (driverArray, "drivers", drivers) })
            {
                if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() is 0 or > MaxElements)
                {
                    throw Input($"{path}.{name}", $"Send 1 to {MaxElements} entries.");
                }

                var i = 0;
                foreach (var entry in array.EnumerateArray())
                {
                    list.Add((Object(entry, $"{path}.{name}[{i}]"), $"{path}.{name}[{i}]"));
                    i++;
                }
            }
        }
        else
        {
            vehicles.Add((Object(Required(root, "vehicle", path), path + ".vehicle"), path + ".vehicle"));
            drivers.Add((Object(Required(root, "driver", path), path + ".driver"), path + ".driver"));
        }

        var vehicleFields = repeated ? [.. VehicleFields, "coverages"] : VehicleFields;
        var driverFields = repeated ? [.. DriverFields, "vehicleElementId"] : DriverFields;
        foreach (var (element, elementPath) in vehicles)
        {
            Declared(element, elementPath, vehicleFields);
        }

        foreach (var (element, elementPath) in drivers)
        {
            Declared(element, elementPath, driverFields);
        }

        var shared = root.TryGetProperty("coverages", out var sharedArray) && sharedArray.ValueKind != JsonValueKind.Null
            ? ParseCoverages(sharedArray, path + ".coverages")
            : null;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var parsedDrivers = new List<(string? Vehicle, DriverRisk Driver)>();
        foreach (var (element, elementPath) in drivers)
        {
            var claims = element.TryGetProperty("claimsLast5Years", out var count) && count.ValueKind != JsonValueKind.Null
                ? Integer(count, elementPath + ".claimsLast5Years", 0, 50)
                : 0;
            parsedDrivers.Add((OptionalString(element, "vehicleElementId"), new DriverRisk(Date(Required(element, "dateOfBirth", elementPath), elementPath + ".dateOfBirth"), claims)));
        }

        var risks = new List<MotorRisk>();
        for (var i = 0; i < vehicles.Count; i++)
        {
            var (vehicle, vehiclePath) = vehicles[i];
            var elementId = OptionalString(vehicle, "elementId") ?? (repeated ? $"vehicle-{i + 1}" : "vehicle-1");
            if (!ids.Add(elementId))
            {
                throw Input(vehiclePath + ".elementId", "Vehicle element ids must be unique within the segment.");
            }

            var own = vehicle.TryGetProperty("coverages", out var ownArray) && ownArray.ValueKind != JsonValueKind.Null
                ? ParseCoverages(ownArray, vehiclePath + ".coverages")
                : shared ?? throw Input(path + ".coverages", "The value is required.");
            var assigned = parsedDrivers.Where(d => d.Vehicle is null || d.Vehicle == elementId).Select(d => d.Driver)
                .OrderBy(d => d.BirthDate).ThenBy(d => d.ClaimsLast5Years).ToList();
            if (assigned.Count == 0)
            {
                throw Input(vehiclePath, "Every vehicle needs at least one driver.");
            }

            var year = Integer(Required(vehicle, "firstRegistrationYear", vehiclePath), vehiclePath + ".firstRegistrationYear", 1950, 2100);
            risks.Add(new MotorRisk(
                elementId,
                new DateOnly(year, 1, 1),
                Integer(Required(vehicle, "engineCapacityCc", vehiclePath), vehiclePath + ".engineCapacityCc", 1, 20000),
                vehicle.TryGetProperty("vehicleValue", out var value) && value.ValueKind != JsonValueKind.Null ? Money(value, vehiclePath + ".vehicleValue") : null,
                OptionalString(vehicle, "usage") ?? "PRIVATE",
                assigned,
                own));
        }

        foreach (var (vehicleId, _) in parsedDrivers.Where(d => d.Vehicle is not null))
        {
            if (!ids.Contains(vehicleId!))
            {
                throw Input(path + ".drivers", $"A driver names vehicle {vehicleId}, which is not in the segment.");
            }
        }

        return risks;
    }

    private static IReadOnlyList<string> ParseCoverages(JsonElement coverageArray, string path)
    {
        if (coverageArray.ValueKind != JsonValueKind.Array || coverageArray.GetArrayLength() == 0)
        {
            throw Input(path, "Select at least one coverage.");
        }

        var coverages = new List<string>();
        foreach (var c in coverageArray.EnumerateArray())
        {
            var code = c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (string.IsNullOrWhiteSpace(code) || coverages.Contains(code, StringComparer.Ordinal))
            {
                throw Input(path, "Coverage codes must be non-empty and listed once.");
            }

            coverages.Add(code);
        }

        return [.. coverages.Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Rebuilds a risk from its normalised form (<see cref="ToNormalised"/>) for reperformance: the whole-year ages are exact at the basis
    /// date, so the first-registration year and a birth date on the basis day give the same rating facts.
    /// </summary>
    public static MotorRisk FromNormalised(System.Text.Json.Nodes.JsonNode risk, DateOnly basis)
    {
        var vehicle = risk["vehicle"] ?? throw new DomainException(DomainError.Of(ModuleCode.RAT, "DOMAIN", "A stored input has no vehicle."));
        var driverNodes = risk["drivers"] is JsonArray many
            ? many.OfType<JsonNode>().ToList()
            : [risk["driver"] ?? throw new DomainException(DomainError.Of(ModuleCode.RAT, "DOMAIN", "A stored input has no driver."))];
        var valueText = vehicle["vehicleValue"]?.GetValue<string>();
        return new MotorRisk(
            vehicle["elementId"]?.GetValue<string>() ?? "vehicle-1",
            new DateOnly(basis.Year - vehicle["ageYears"]!.GetValue<int>(), 1, 1),
            vehicle["engineCapacityCc"]!.GetValue<int>(),
            valueText is null ? null : decimal.Parse(valueText, CultureInfo.InvariantCulture),
            vehicle["usage"]?.GetValue<string>() ?? "PRIVATE",
            [.. driverNodes.Select(d => new DriverRisk(basis.AddYears(-d["ageYears"]!.GetValue<int>()), d["claimsLast5Years"]!.GetValue<int>()))],
            [.. risk["coverages"]!.AsArray().Select(c => c!.GetValue<string>())]);
    }

    /// <summary>
    /// The normalised input as canonical-JSON friendly nodes, for the input hash (REQ-RAT-032): only what pricing uses, decimals at a canonical
    /// scale, and the derived ages on <paramref name="basis"/> instead of birth date and registration year (the price depends on the age, not the date).
    /// One driver keeps the single-driver form (<c>driver</c>, so existing worksheet hashes do not change); several drivers are <c>drivers</c>.
    /// </summary>
    public JsonObject ToNormalised(DateOnly basis)
    {
        JsonObject Driver(DriverRisk d) => new() { ["ageYears"] = WholeYears(d.BirthDate, basis), ["claimsLast5Years"] = d.ClaimsLast5Years };
        var result = new JsonObject
        {
            ["vehicle"] = new JsonObject
            {
                ["elementId"] = VehicleElementId,
                ["ageYears"] = WholeYears(FirstRegistrationDate, basis),
                ["engineCapacityCc"] = EngineCc,
                ["vehicleValue"] = VehicleValue?.ToString("F2", CultureInfo.InvariantCulture),
                ["usage"] = Usage,
            },
        };
        if (Drivers.Count == 1)
        {
            result["driver"] = Driver(Drivers[0]);
        }
        else
        {
            result["drivers"] = new JsonArray(Drivers.Select(d => (JsonNode)Driver(d)).ToArray());
        }

        result["coverages"] = new JsonArray(Coverages.Select(c => (JsonNode)c).ToArray());
        return result;
    }

    private static int WholeYears(DateOnly from, DateOnly to)
    {
        var years = to.Year - from.Year;
        return from.AddYears(years) > to ? years - 1 : years;
    }

    private static JsonElement Object(JsonElement element, string path) =>
        element.ValueKind == JsonValueKind.Object ? element : throw Input(path, "An object is expected.");

    private static JsonElement Required(JsonElement parent, string name, string path) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : throw Input($"{path}.{name}", "The value is required.");

    private static string? OptionalString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void Declared(JsonElement obj, string path, params string[] names)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (!names.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new DomainException(DomainError.Of(
                    ModuleCode.RAT, "INPUT-UNDECLARED", $"{path}.{property.Name} is not declared in the rating input schema."));
            }
        }
    }

    private static DateOnly Date(JsonElement element, string path) =>
        element.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(element.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw Input(path, "A date (yyyy-MM-dd) is expected.");

    private static int Integer(JsonElement element, string path, int min, int max) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value) && value >= min && value <= max
            ? value
            : throw Input(path, $"A whole number from {min} to {max} is expected.");

    /// <summary>An amount as a number, a decimal string, or a money object with an <c>amount</c> (the wire form of a PFC MONEY field).</summary>
    private static decimal Money(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("amount", out var amount))
        {
            element = amount;
        }

        var text = element.ValueKind switch
        {
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.String => element.GetString(),
            _ => null,
        };

        // Exact or rejected (D-ARC-27): plain decimal digits only, at most two decimals, no rounding on the way in.
        // The value is normalised to scale 2 so that 70004 and 70004.00 are the same input.
        if (text is null || !IsPlainAmount(text)
            || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value is <= 0m or > 100_000_000m)
        {
            throw Input(path, "A positive amount with at most two decimals is expected.");
        }

        // IsPlainAmount admits only zeros beyond the second decimal, so truncating to two places is exact (NX-EC-02: no rounding of input).
        return decimal.Round(value, 2, MidpointRounding.ToZero) + 0.00m;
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

    private static DomainException Input(string path, string message) =>
        new(DomainError.Of(ModuleCode.RAT, "INPUT", $"{path}: {message}"));
}

/// <summary>The facts the rate tables and step expressions read (one rating of one coverage).</summary>
internal static class RatingFacts
{
    public static InputSchema Schema { get; } = InputSchema.Define()
        .Variable("coverage", RuleType.String)
        .Variable("effectiveDate", RuleType.Date)
        .Variable("vehicleFirstRegistration", RuleType.Date)
        .Variable("vehicleValue", RuleType.Decimal)
        .Variable("engineCc", RuleType.Int)
        .Variable("usage", RuleType.String)
        .Variable("driverBirthDates", RuleType.ListOf(RuleType.Date))
        .Variable("claimsLast5Years", RuleType.Int)
        .Build();

    public static InputSchema StepSchema { get; } = InputSchema.Define()
        .Variable("coverage", RuleType.String)
        .Variable("vehicleValue", RuleType.Decimal)
        .Variable("running", RuleType.Decimal)
        .Variable("value", RuleType.Decimal)
        .Variable("basis", RuleType.String)
        .Build();

    public static RuleInputs For(MotorRisk risk, string coverage, DateOnly effectiveDate) => Schema.NewInputs()
        .Set("coverage", coverage)
        .Set("effectiveDate", effectiveDate)
        .Set("vehicleFirstRegistration", risk.FirstRegistrationDate)
        .Set("vehicleValue", risk.VehicleValue ?? 0m)
        .Set("engineCc", risk.EngineCc)
        .Set("usage", risk.Usage)
        .Set("driverBirthDates", RuleValue.List(risk.DriverBirthDates.Select(d => (RuleValue)d)))
        .Set("claimsLast5Years", risk.ClaimsLast5Years)
        .Build();
}
