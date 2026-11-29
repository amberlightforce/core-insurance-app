using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CoreIns.Modules.Migration.Contracts.Spi;

/// <summary>One sample payload an importer is exercised with in a dry run (BO-MIG-05).</summary>
/// <param name="Name">Sample name, shown as the failing element.</param>
/// <param name="ObjectType">Importer object type.</param>
/// <param name="LegacyId">Legacy id (never written: dry run).</param>
/// <param name="Payload">The sample payload.</param>
/// <param name="Valid">True: the importer must accept it. False: it must refuse it with <paramref name="ExpectedErrorCode"/>.</param>
/// <param name="ExpectedErrorCode">Code an invalid sample must return (default <c>MIG-ERR-VALIDATION</c>).</param>
/// <param name="EnvironmentCodes">For a valid sample: failure codes meaning reference data is not set up in this environment (not exercised, not a failure).</param>
public sealed record ConformanceSample(
    string Name, string ObjectType, string LegacyId, JsonElement Payload, bool Valid, string? ExpectedErrorCode = null, IReadOnlyList<string>? EnvironmentCodes = null);

/// <summary>Sample payloads of one module's importer; they live next to the importer (<c>MigrationImport/ConformanceSamples.json</c>).</summary>
public interface IMigrationConformanceSamples
{
    /// <summary>The module code.</summary>
    string ModuleName { get; }

    /// <summary>The samples.</summary>
    IReadOnlyList<ConformanceSample> Samples { get; }
}

/// <summary>
/// Samples loaded from the module assembly's embedded <c>{Assembly}.MigrationImport.ConformanceSamples.json</c>
/// (<c>{"module":"PTY","samples":[{name,objectType,legacyId,valid,expectedErrorCode?,environmentCodes?,payload}]}</c>).
/// The tokens <c>{{now-12d}}</c> (UTC instant) and <c>{{date-3d}}</c> (date) are replaced by a time relative to now.
/// </summary>
public sealed partial class EmbeddedConformanceSamples : IMigrationConformanceSamples
{
    private EmbeddedConformanceSamples(string module, IReadOnlyList<ConformanceSample> samples)
    {
        ModuleName = module;
        Samples = samples;
    }

    /// <inheritdoc />
    public string ModuleName { get; }

    /// <inheritdoc />
    public IReadOnlyList<ConformanceSample> Samples { get; }

    /// <summary>Loads the samples embedded in <paramref name="assembly"/>; relative-time tokens count from <paramref name="now"/> (the caller's clock).</summary>
    public static EmbeddedConformanceSamples Load(Assembly assembly, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var name = assembly.GetName().Name + ".MigrationImport.ConformanceSamples.json";
        using var stream = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Embedded resource {name} is missing.");
        using var reader = new StreamReader(stream);
        var text = Expand(reader.ReadToEnd(), now);
        using var document = JsonDocument.Parse(text);
        var module = document.RootElement.GetProperty("module").GetString() ?? throw new InvalidOperationException("Samples need a module.");
        var samples = new List<ConformanceSample>();
        foreach (var element in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            var codes = element.TryGetProperty("environmentCodes", out var env) ? env.EnumerateArray().Select(c => c.GetString()!).ToList() : null;
            samples.Add(new ConformanceSample(
                element.GetProperty("name").GetString()!, element.GetProperty("objectType").GetString()!, element.GetProperty("legacyId").GetString()!,
                element.GetProperty("payload").Clone(), element.GetProperty("valid").GetBoolean(),
                element.TryGetProperty("expectedErrorCode", out var code) ? code.GetString() : null, codes));
        }

        return new EmbeddedConformanceSamples(module, samples);
    }

    private static string Expand(string text, DateTimeOffset now) =>
        Token().Replace(text, m =>
        {
            var at = now.UtcDateTime.AddTicks(TimeSpan.TicksPerDay * long.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture));
            return m.Groups["kind"].Value == "now" ? at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) : at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        });

    [GeneratedRegex(@"\{\{(?<kind>now|date)(?<n>[+-]\d+)d\}\}")]
    private static partial Regex Token();
}
