using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using CoreIns.Platform.Expressions;
using CoreIns.Rules;
using PlatformDiagnostic = CoreIns.Platform.Expressions.ExpressionDiagnostic;

namespace CoreIns.Host.Hosting;

/// <summary>The <see cref="IExpressionEngine"/> over <c>CoreIns.Rules</c> (BO-PLT-09): declared types in, typed compile, bounded evaluation, JSON out.</summary>
internal sealed class RulesExpressionEngine : IExpressionEngine
{
    private static readonly RuleErrorCode[] CostCodes =
    [
        RuleErrorCode.ExpressionTooLong, RuleErrorCode.DepthExceeded, RuleErrorCode.CostExceeded, RuleErrorCode.Timeout,
        RuleErrorCode.RegexTimeout, RuleErrorCode.LimitExceeded, RuleErrorCode.Cancelled,
    ];

    public ExpressionOutcome Run(string expression, IReadOnlyDictionary<string, string> declaredTypes, JsonElement? inputs, bool evaluate)
    {
        InputSchema schema;
        Dictionary<string, RuleType> types;
        try
        {
            types = declaredTypes.ToDictionary(kv => kv.Key, kv => ParseType(kv.Value), StringComparer.Ordinal);
            var schemaBuilder = InputSchema.Define();
            foreach (var (name, type) in types.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                schemaBuilder.Variable(name, type);
            }

            schema = schemaBuilder.Build();
        }
        catch (ArgumentException ex)
        {
            return Bad(ex.Message);
        }

        var compiled = RuleEnvironment.Create(schema).TryCompile(expression);
        if (!compiled.IsSuccess)
        {
            return new ExpressionOutcome
            {
                Failure = compiled.Errors.Any(e => CostCodes.Contains(e.Code)) ? ExpressionFailure.Cost : ExpressionFailure.Type,
                Errors = [.. compiled.Errors.Select(e => new PlatformDiagnostic(e.CodeText, e.Message, e.Position?.Line, e.Position?.Column))],
            };
        }

        var expr = compiled.Expression!;
        var outcome = new ExpressionOutcome { ResultType = expr.ResultType.ToString(), ContentHash = expr.ContentHash };
        if (!evaluate)
        {
            return outcome;
        }

        if (inputs is { } given && given.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined))
        {
            return Bad("inputs must be a JSON object.");
        }

        var root = inputs is { ValueKind: JsonValueKind.Object } obj ? obj : (JsonElement?)null;
        RuleInputs ruleInputs;
        try
        {
            var builder = schema.NewInputs();
            foreach (var (name, type) in types)
            {
                if (root is { } r && r.TryGetProperty(name, out var value))
                {
                    builder.Set(name, ToRuleValue(value, type, name));
                }
                else if (!type.IsNullable)
                {
                    return Bad($"input '{name}' is declared but not given.");
                }
            }

            ruleInputs = builder.Build();
        }
        catch (RuleInputException ex)
        {
            return Bad($"{ex.Path}: {ex.Message}");
        }
        catch (ArgumentException ex)
        {
            return Bad(ex.Message);
        }

        var result = expr.Evaluate(ruleInputs);
        if (result.Error is { } error)
        {
            return outcome with
            {
                Failure = CostCodes.Contains(error.Code) ? ExpressionFailure.Cost : ExpressionFailure.Evaluation,
                Errors = [new PlatformDiagnostic(error.CodeText, error.Message, error.Position?.Line, error.Position?.Column)],
            };
        }

        return outcome with { Value = ToJson(result.Value!) };
    }

    private static ExpressionOutcome Bad(string message) =>
        new() { Failure = ExpressionFailure.BadRequest, Errors = [new PlatformDiagnostic("INPUT-INVALID", message, null, null)] };

    /// <summary>Parses <c>int|decimal|string|bool|date|timestamp|duration|list&lt;T&gt;</c>, each with an optional trailing <c>?</c>.</summary>
    internal static RuleType ParseType(string text)
    {
        var t = text.Trim();
        var nullable = t.EndsWith('?');
        if (nullable)
        {
            t = t[..^1];
        }

        RuleType type = t switch
        {
            "int" => RuleType.Int,
            "decimal" => RuleType.Decimal,
            "string" => RuleType.String,
            "bool" => RuleType.Bool,
            "date" => RuleType.Date,
            "timestamp" => RuleType.Timestamp,
            "duration" => RuleType.Duration,
            _ when t.StartsWith("list<", StringComparison.Ordinal) && t.EndsWith('>') => RuleType.ListOf(ParseType(t[5..^1])),
            _ => throw new ArgumentException($"unknown declared type '{text}'."),
        };
        return nullable ? type.Nullable() : type;
    }

    private static RuleValue ToRuleValue(JsonElement value, RuleType type, string path)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return type.IsNullable ? RuleValue.Null : throw new RuleInputException(path, "null is not allowed here");
        }

        switch (type.Kind)
        {
            case RuleTypeKind.Int when value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var i):
                return i;
            case RuleTypeKind.Decimal when value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var d):
                return d;
            case RuleTypeKind.Decimal when value.ValueKind == JsonValueKind.String
                                           && decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var ds):
                return ds;
            case RuleTypeKind.String when value.ValueKind == JsonValueKind.String:
                return value.GetString()!;
            case RuleTypeKind.Bool when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return value.GetBoolean();
            case RuleTypeKind.Date when value.ValueKind == JsonValueKind.String
                                        && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date):
                return date;
            case RuleTypeKind.Timestamp when value.ValueKind == JsonValueKind.String
                                             && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts):
                return ts;
            case RuleTypeKind.Duration when value.ValueKind == JsonValueKind.String && TryDuration(value.GetString(), out var duration):
                return duration;
            case RuleTypeKind.List when value.ValueKind == JsonValueKind.Array:
                var items = new List<RuleValue>();
                var index = 0;
                foreach (var element in value.EnumerateArray())
                {
                    items.Add(ToRuleValue(element, type.ElementType!, $"{path}[{index++}]"));
                }

                return RuleValue.List(items);
            default:
                throw new RuleInputException(path, $"expected {type}");
        }
    }

    private static bool TryDuration(string? text, out TimeSpan duration)
    {
        duration = default;
        try
        {
            duration = XmlConvert.ToTimeSpan(text ?? string.Empty);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static JsonNode? ToJson(RuleValue value) => value switch
    {
        NullValue => null,
        IntValue i => JsonValue.Create(i.Value),
        DecimalValue d => JsonValue.Create(d.Value),
        StringValue s => JsonValue.Create(s.Value),
        BoolValue b => JsonValue.Create(b.Value),
        DateValue d => JsonValue.Create(d.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        TimestampValue t => JsonValue.Create(t.Value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture)),
        DurationValue d => JsonValue.Create(XmlConvert.ToString(d.Value)),
        ListValue l => new JsonArray([.. l.Items.Select(ToJson)]),
        MapValue m => new JsonArray([.. m.Entries.Select(e => (JsonNode?)new JsonObject { ["key"] = ToJson(e.Key), ["value"] = ToJson(e.Value) })]),
        _ => JsonValue.Create(value.ToString()),
    };
}
