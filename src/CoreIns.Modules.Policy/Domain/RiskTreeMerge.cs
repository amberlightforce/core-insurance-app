using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.SharedKernel.Json;

namespace CoreIns.Modules.Policy.Domain;

/// <summary>One field-level (or whole-element) difference of two risk trees (<c>pol.Job.compareVersions</c>).</summary>
/// <param name="Path">Stable key: <c>vehicles[&lt;key&gt;]</c> or <c>vehicles[&lt;key&gt;].field</c>.</param>
/// <param name="Change">ADDED, REMOVED or CHANGED.</param>
/// <param name="Before">JSON text of the value on the source side; null when it has none.</param>
/// <param name="After">JSON text of the value on the target side; null when it has none.</param>
internal sealed record TreeChange(string Path, string Section, string ElementKey, string? Field, string Change, string? Before, string? After);

/// <summary>A conflict of a three-way merge (<c>pol.Job.rebase</c>).</summary>
/// <param name="Kind">FIELD_CHANGED, ELEMENT_REMOVED_BY_OTHER or ELEMENT_REMOVED_BY_YOU.</param>
internal sealed record TreeConflict(string Section, string ElementKey, string? Field, string Kind, string? Original, string? Yours, string? Theirs);

/// <summary>The merged tree, the conflicts (the tree holds their side's value for each) and how many of your changes applied without one.</summary>
internal sealed record TreeMerge(JsonObject Tree, IReadOnlyList<TreeConflict> Conflicts, int Applied);

/// <summary>
/// The risk tree as a JSON document, with its elements addressable by a stable key: vehicles and drivers by locator, coverage
/// selections by coverage code and element locator, question sets by code (REQ-POL-036). Field-level comparison and the
/// three-way merge of a rebase (REQ-POL-064, REQ-POL-100, REQ-POL-101) work on this form; values are compared by their canonical
/// JSON (object members sorted), so member order never shows up as a difference.
/// </summary>
internal static class RiskTreeJson
{
    /// <summary>The sections of a risk tree, in the order results are reported.</summary>
    public static readonly string[] Sections = ["vehicles", "drivers", "coverages", "questionSets"];

    public const string Manual = "MANUAL";

    public static JsonObject ToNode(RiskTree tree) => JsonSerializer.SerializeToNode(tree, SharedKernelJson.Options)!.AsObject();

    public static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    public static RiskTree FromNode(JsonObject node) => node.Deserialize<RiskTree>(SharedKernelJson.Options)
                                                      ?? throw new InvalidOperationException("The merged risk tree is null.");

    /// <summary>The key of an element within its section.</summary>
    public static string Key(string section, JsonObject element) => section switch
    {
        "coverages" => $"{Text(element, "coverageCode")}@{Text(element, "elementLocator")}",
        "questionSets" => Text(element, "questionSetCode"),
        "drivers" => Text(element, "locator") is { Length: > 0 } driver ? driver : "party:" + Text(element, "partyId"),
        _ => Text(element, "locator") is { Length: > 0 } vehicle ? vehicle : "plate:" + Text(element, "plate"),
    };

    /// <summary>The elements of a section by key (the last of two equal keys wins), in tree order.</summary>
    public static List<KeyValuePair<string, JsonObject>> Elements(JsonObject tree, string section)
    {
        var result = new List<KeyValuePair<string, JsonObject>>();
        if (tree[section] is not JsonArray array)
        {
            return result;
        }

        foreach (var node in array)
        {
            if (node is JsonObject element)
            {
                var key = Key(section, element);
                var existing = result.FindIndex(p => string.Equals(p.Key, key, StringComparison.Ordinal));
                if (existing >= 0)
                {
                    result[existing] = new KeyValuePair<string, JsonObject>(key, element);
                }
                else
                {
                    result.Add(new KeyValuePair<string, JsonObject>(key, element));
                }
            }
        }

        return result;
    }

    /// <summary>Canonical JSON text of a node (object members sorted ordinally, no whitespace); null for no value.</summary>
    public static string? Canon(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        var builder = new StringBuilder();
        Write(builder, node);
        return builder.ToString();
    }

    public static string Path(string section, string key, string? field = null) => field is null ? $"{section}[{key}]" : $"{section}[{key}].{field}";

    /// <summary>The difference <paramref name="source"/> to <paramref name="target"/>, in a stable order; symmetric: swapping the sides mirrors every entry.</summary>
    public static List<TreeChange> Diff(JsonObject source, JsonObject target)
    {
        var changes = new List<TreeChange>();
        foreach (var section in Sections)
        {
            var a = Elements(source, section).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            var b = Elements(target, section).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            foreach (var key in a.Keys.Union(b.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var hasA = a.TryGetValue(key, out var left);
                var hasB = b.TryGetValue(key, out var right);
                if (hasA && !hasB)
                {
                    changes.Add(new TreeChange(Path(section, key), section, key, null, "REMOVED", Canon(left), null));
                }
                else if (!hasA && hasB)
                {
                    changes.Add(new TreeChange(Path(section, key), section, key, null, "ADDED", null, Canon(right)));
                }
                else
                {
                    foreach (var field in left!.Select(p => p.Key).Union(right!.Select(p => p.Key), StringComparer.Ordinal).Order(StringComparer.Ordinal))
                    {
                        var before = Canon(left![field]);
                        var after = Canon(right![field]);
                        if (!string.Equals(before, after, StringComparison.Ordinal))
                        {
                            changes.Add(new TreeChange(Path(section, key, field), section, key, field, "CHANGED", before, after));
                        }
                    }
                }
            }
        }

        return changes;
    }

    /// <summary>
    /// Three-way merge of <paramref name="mine"/> (the draft) and <paramref name="theirs"/> (the term's tree now) against
    /// <paramref name="original"/> (the tree the job started from), per element and per field: a change only one side made is taken;
    /// both sides changing the same thing differently is a conflict, and so is removing an element the other side changed. The
    /// merged tree holds theirs for every conflict until a person decides (nothing is dropped silently, REQ-POL-101).
    /// </summary>
    public static TreeMerge Merge(JsonObject original, JsonObject mine, JsonObject theirs)
    {
        var result = new JsonObject();
        var conflicts = new List<TreeConflict>();
        var applied = 0;
        foreach (var section in Sections)
        {
            var o = Elements(original, section).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            var m = Elements(mine, section).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            var t = Elements(theirs, section);
            var tByKey = t.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            var keys = t.Select(p => p.Key).Concat(m.Keys.Where(k => !tByKey.ContainsKey(k))).ToList();
            var merged = new JsonArray();
            foreach (var key in keys)
            {
                o.TryGetValue(key, out var ov);
                m.TryGetValue(key, out var mv);
                tByKey.TryGetValue(key, out var tv);
                var oc = Canon(ov);
                var mc = Canon(mv);
                var tc = Canon(tv);

                JsonObject? take;
                if (string.Equals(mc, tc, StringComparison.Ordinal))
                {
                    take = tv;
                }
                else if (string.Equals(mc, oc, StringComparison.Ordinal))
                {
                    take = tv; // only they changed it
                }
                else if (string.Equals(tc, oc, StringComparison.Ordinal))
                {
                    take = mv; // only you changed it
                    applied++;
                }
                else if (tv is null)
                {
                    conflicts.Add(new TreeConflict(section, key, null, "ELEMENT_REMOVED_BY_OTHER", oc, mc, null));
                    take = null;
                }
                else if (mv is null)
                {
                    conflicts.Add(new TreeConflict(section, key, null, "ELEMENT_REMOVED_BY_YOU", oc, null, tc));
                    take = tv;
                }
                else
                {
                    take = MergeFields(section, key, ov, mv, tv, conflicts, ref applied);
                }

                if (take is not null)
                {
                    merged.Add(take.DeepClone());
                }
            }

            result[section] = merged;
        }

        return new TreeMerge(result, conflicts, applied);
    }

    /// <summary>Applies the decision "accept yours" of a conflict to a merged tree (discarding yours needs no change: the tree already holds theirs).</summary>
    public static bool AcceptYours(JsonObject tree, string section, string key, string? field, string kind, string? yours)
    {
        var array = tree[section] as JsonArray;
        if (array is null)
        {
            array = [];
            tree[section] = array;
        }

        var index = IndexOf(array, section, key);
        switch (kind)
        {
            case "ELEMENT_REMOVED_BY_OTHER":
                if (index >= 0 || yours is null)
                {
                    return false;
                }

                array.Add(JsonNode.Parse(yours));
                return true;
            case "ELEMENT_REMOVED_BY_YOU":
                if (index < 0)
                {
                    return false;
                }

                array.RemoveAt(index);
                return true;
            case "FIELD_CHANGED":
                if (index < 0 || field is null || array[index] is not JsonObject element)
                {
                    return false;
                }

                if (yours is null)
                {
                    element.Remove(field);
                }
                else
                {
                    element[field] = JsonNode.Parse(yours);
                }

                return true;
            default:
                return false;
        }
    }

    private static JsonObject MergeFields(string section, string key, JsonObject? original, JsonObject mine, JsonObject theirs, List<TreeConflict> conflicts, ref int applied)
    {
        var merged = new JsonObject();
        var fields = theirs.Select(p => p.Key).Concat(mine.Select(p => p.Key).Where(f => !theirs.ContainsKey(f))).ToList();
        foreach (var field in fields)
        {
            var oc = original is null ? null : Canon(original[field]);
            var mc = Canon(mine[field]);
            var tc = Canon(theirs[field]);
            JsonNode? take;
            if (string.Equals(mc, tc, StringComparison.Ordinal) || string.Equals(mc, oc, StringComparison.Ordinal))
            {
                take = theirs[field];
            }
            else if (string.Equals(tc, oc, StringComparison.Ordinal))
            {
                take = mine[field];
                applied++;
            }
            else
            {
                conflicts.Add(new TreeConflict(section, key, field, "FIELD_CHANGED", oc, mc, tc));
                take = theirs[field];
            }

            if (take is not null)
            {
                merged[field] = take.DeepClone();
            }
        }

        // Fields only the original had and neither side kept stay removed.
        return merged;
    }

    private static int IndexOf(JsonArray array, string section, string key)
    {
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is JsonObject element && string.Equals(Key(section, element), key, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static string Text(JsonObject element, string name) => element[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : element[name]?.ToJsonString() ?? string.Empty;

    private static void Write(StringBuilder builder, JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                builder.Append('{');
                var first = true;
                foreach (var pair in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    first = false;
                    builder.Append(JsonSerializer.Serialize(pair.Key)).Append(':');
                    if (pair.Value is null)
                    {
                        builder.Append("null");
                    }
                    else
                    {
                        Write(builder, pair.Value);
                    }
                }

                builder.Append('}');
                break;
            case JsonArray array:
                builder.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0)
                    {
                        builder.Append(',');
                    }

                    if (array[i] is { } item)
                    {
                        Write(builder, item);
                    }
                    else
                    {
                        builder.Append("null");
                    }
                }

                builder.Append(']');
                break;
            default:
                builder.Append(node.ToJsonString());
                break;
        }
    }
}
