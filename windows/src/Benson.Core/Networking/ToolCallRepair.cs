using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Audio;

namespace Benson.Core.Networking;

/// <summary>
/// Puts small, plain mistakes in an <c>execute_batch</c> call right, so that a slip of a cheap model costs no extra
/// round trip. It only reshapes what the model wrote: wrong JSON types ("true" for true, "120" for 120, a key string for
/// a list of keys), a stray wrapper around the plan, a lone step where a list was expected, a step name with a typo or in
/// the wrong case. It never adds a step, never fills in what the model did not give, and never takes a typo for one of
/// the steps that run commands or scripts.
/// </summary>
internal static class ToolCallRepair
{
    /// <summary>Every step Benson can do: those the model is told of, and those that only old replies have.</summary>
    internal static readonly HashSet<string> ValidOps =
    [
        "annotate", "draw", "wait_ms", "wait_for",
        .. JsonNode.Parse(JarvisPrompts.ExecuteBatchSchemaJson)!["properties"]!["actions"]!["items"]!["properties"]!["op"]!["enum"]!.AsArray().Select(op => (string)op!)
    ];

    /// <summary>The model must name these exactly.</summary>
    private static readonly string[] ExactOnlyOps = ["shell", "applescript", "cdp_eval"];

    // ---------------- names and words ----------------

    /// <summary>"openURL", "Open-Url" and "open url" are "open_url".</summary>
    private static string NormalizedOpName(string raw)
    {
        var name = new StringBuilder();
        bool wasLower = false;
        foreach (char c in raw.Trim())
        {
            if (char.IsUpper(c) && wasLower) name.Append('_');
            name.Append(c is '-' or ' ' or '.' ? '_' : char.ToLowerInvariant(c));
            wasLower = char.IsLower(c) || char.IsDigit(c);
        }
        return string.Join('_', name.ToString().Split('_', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// The one step that <paramref name="raw"/> is clearly a spelling of. Null when it is right as it is, or when no
    /// single one is close enough: one letter may be wrong in names of up to five, two in longer ones.
    /// </summary>
    internal static string? CorrectedOp(string? raw)
    {
        if (raw is null || ValidOps.Contains(raw)) return null;
        string name = NormalizedOpName(raw);
        if (ValidOps.Contains(name)) return name;
        if (name.Length < 3) return null;
        var close = ValidOps.Except(ExactOnlyOps).Select(op => (Op: op, Off: WakeWordMatcher.DamerauLevenshtein(name, op)))
            .Where(o => o.Off <= (name.Length <= 5 ? 1 : 2)).OrderBy(o => o.Off).Take(2).ToList();
        return close.Count == 0 || (close.Count == 2 && close[0].Off == close[1].Off) ? null : close[0].Op;
    }

    /// <summary>
    /// "Where do things stand?type_text": a model that writes fast lets the name of its step run on into the words. They
    /// would be typed and sent like that. On its own, or as a word of its own, the name is meant.
    /// </summary>
    internal static string? WithoutOwnName(string? text, string op) =>
        text is not null && op.Contains('_') && text.Length > op.Length && text.EndsWith(op, StringComparison.Ordinal) && !char.IsWhiteSpace(text[^(op.Length + 1)])
            ? text[..^op.Length] : text;

    private static readonly HashSet<string> Modifiers = ["ctrl", "control", "⌃", "cmd", "command", "⌘", "alt", "opt", "option", "⌥", "shift", "⇧", "win", "windows", "meta", "super"];

    private static readonly HashSet<string> NamedKeys =
    [
        "enter", "return", "tab", "space", "spacebar", "backspace", "bksp", "delete", "del", "forwarddelete", "escape", "esc", "up", "down", "left", "right",
        "arrowup", "arrowdown", "arrowleft", "arrowright", "home", "end", "pageup", "pgup", "pagedown", "pgdn", "insert", "ins"
    ];

    /// <summary>The keys when the text is nothing but keys, such as "Ctrl+Left".</summary>
    internal static List<string>? KeysIn(string? text)
    {
        var keys = (text ?? string.Empty).Split('+').Select(k => k.Trim().ToLowerInvariant()).ToList();
        string last = keys[^1];
        bool isKey = NamedKeys.Contains(last) || (last.Length == 1 && last[0] is > ' ' and <= '~') ||
                     (last.Length is 2 or 3 && last[0] == 'f' && int.TryParse(last.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number is >= 1 and <= 24);
        return isKey && keys.SkipLast(1).All(Modifiers.Contains) ? keys : null;
    }

    // ---------------- the shape of the JSON ----------------

    private static readonly HashSet<string> PlanKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "actions", "done", "say", "ignore", "annotate", "need_screenshot", "sleep_listening", "more_steps", "tells_how"
    };
    private static readonly string[] Wrappers = ["execute_batch", "arguments", "parameters", "input", "args", "plan", "tool_input", "function", "params"];
    private static readonly string[] PlanBools = ["ignore", "sleep_listening", "done", "more_steps", "tells_how", "need_screenshot"];
    private static readonly string[] PlanTexts = ["say", "plan"];

    private static readonly string[] Places = ["x", "y", "end_x", "end_y", "width", "height"];
    /// <summary>To round these does not change what is meant.</summary>
    private static readonly string[] Amounts = ["dx", "dy", "ms", "timeout_ms", "delay_s", "seconds"];
    /// <summary>These name something, so only whole numbers will do.</summary>
    private static readonly string[] Numbers = ["id", "ax_id"];
    private static readonly string[] Bools = ["persist", "keep"];
    private static readonly string[] Texts =
    [
        "text", "until", "key", "target", "url", "query", "script", "command", "label", "condition", "then_command", "kind", "color", "target_text",
        "end_target_text", "role", "near", "expect", "path", "destination", "at", "repeats"
    ];
    private static readonly string[] OtherNamesOfOp = ["action", "type", "name", "tool", "operation"];

    /// <summary>The plan with its shape put right. Null when it is no JSON, or when nothing in it could be helped.</summary>
    internal static string? RepairedPlan(string json) => Repaired(json, (root, changes) =>
    {
        if (Unwrapped(root, 0, changes) is not { } plan) return null;
        foreach (string key in PlanBools) FixBool(plan, key, changes);
        foreach (string key in PlanTexts) FixText(plan, key, changes);
        foreach (string key in new[] { "actions", "annotate" })
        {
            if (!plan.ContainsKey(key)) continue;
            var value = plan[key];
            if (value is JsonValue && Text(value) is { } text)
            {
                value = Parsed(text);
                if (value is null && !string.IsNullOrWhiteSpace(text)) continue;
            }
            if (value is null)
            {
                Remove(plan, key, changes);
                continue;
            }
            if (value is JsonObject one)
            {
                plan.Remove(key);
                value = new JsonArray(one);
            }
            if (value != plan[key]) Set(plan, key, value, changes);
            if (value is not JsonArray list) continue;
            foreach (var item in list.OfType<JsonObject>())
            {
                if (key == "actions") FixAction(item, changes);
                else FixAnnotation(item, changes);
            }
        }
        return plan;
    });

    /// <summary>The same for one step.</summary>
    internal static string? RepairedAction(string json) => Repaired(json, (root, changes) =>
    {
        if (root is JsonObject action) FixAction(action, changes);
        return root;
    });

    /// <summary>The JSON object has none of the fields of a plan itself: it is a wrapper, or something else.</summary>
    internal static bool LacksPlanFields(string json)
    {
        try { return JsonNode.Parse(json) is JsonObject o && !o.Any(p => PlanKeys.Contains(p.Key)); }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return false; }
    }

    private static string? Repaired(string json, Func<JsonNode?, List<string>, JsonNode?> repair)
    {
        try
        {
            var changes = new List<string>();
            var repaired = repair(JsonNode.Parse(json), changes);
            return changes.Count > 0 ? repaired?.ToJsonString() : null;
        }
        // Not JSON, or the same field twice.
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The plan inside a stray wrapper (<c>{"execute_batch": {...}}</c>, <c>{"name": ..., "arguments": "..."}</c>), in a list
    /// of one, or in JSON that was encoded twice. Only wrappers that are known, and at most three of them.
    /// </summary>
    private static JsonObject? Unwrapped(JsonNode? value, int depth, List<string> changes)
    {
        if (depth > 3) return null;
        if (Text(value) is { } text && Parsed(text) is { } inside)
        {
            changes.Add("decoded");
            return Unwrapped(inside, depth + 1, changes);
        }
        if (value is JsonArray { Count: 1 } list)
        {
            changes.Add("unwrapped a list");
            return Unwrapped(list[0], depth + 1, changes);
        }
        if (value is not JsonObject o) return null;
        if (o.Any(p => PlanKeys.Contains(p.Key))) return o;
        foreach (string key in Wrappers)
        {
            if (o[key] is not { } inner || Unwrapped(inner, depth + 1, changes) is not { } plan) continue;
            changes.Add($"unwrapped {key}");
            return plan;
        }
        return null;
    }

    private static void FixAction(JsonObject action, List<string> changes)
    {
        if (action["op"] is null)
        {
            foreach (string other in OtherNamesOfOp)
            {
                if (Text(action[other]) is not { } name) continue;
                string op = ValidOps.Contains(name) ? name : NormalizedOpName(name);
                if (!ValidOps.Contains(op)) continue;
                action.Remove(other);
                Set(action, "op", op, changes);
                break;
            }
        }
        // Places as other tools for using a computer take them.
        if (action["x"] is null && action["y"] is null)
        {
            foreach (string key in new[] { "coordinate", "coordinates", "point", "position" })
            {
                var (x, y) = action[key] switch
                {
                    JsonArray { Count: 2 } pair => (Number(pair[0]), Number(pair[1])),
                    JsonObject point => (Number(point["x"]), Number(point["y"])),
                    _ => (null, null)
                };
                if (x is not { } left || y is not { } top) continue;
                action.Remove(key);
                Set(action, "x", left, changes);
                Set(action, "y", top, changes);
                break;
            }
        }
        foreach (string key in Places) FixNumber(action, key, changes);
        foreach (string key in Amounts) FixWhole(action, key, mayRound: true, changes);
        foreach (string key in Numbers) FixWhole(action, key, mayRound: false, changes);
        foreach (string key in Bools) FixBool(action, key, changes);
        foreach (string key in Texts) FixText(action, key, changes);
        if (Text(action["keys"]) is { } keys && keys.Split(['+', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } parts)
            Set(action, "keys", new JsonArray(parts.Select(p => (JsonNode?)p).ToArray()), changes);
        else if (action["keys"] is JsonArray some && some.Any(k => Text(k) is null) && some.All(k => Text(k) is not null || Kind(k) == JsonValueKind.Number))
            Set(action, "keys", new JsonArray(some.Select(k => (JsonNode?)(Text(k) ?? k!.ToJsonString())).ToArray()), changes);
        foreach (var step in (action["steps"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            foreach (string key in new[] { "x", "y", "width", "height" }) FixNumber(step, key, changes);
            FixText(step, "label", changes);
        }
    }

    private static void FixAnnotation(JsonObject drawing, List<string> changes)
    {
        foreach (string key in Places) FixNumber(drawing, key, changes);
        foreach (string key in new[] { "kind", "label", "color", "target_text", "end_target_text" }) FixText(drawing, key, changes);
        FixBool(drawing, "persist", changes);
        FixWhole(drawing, "ax_id", mayRound: false, changes);
    }

    // ---------------- one field ----------------

    private static void Set(JsonObject o, string key, JsonNode? value, List<string> changes)
    {
        o[key] = value;
        changes.Add(key);
    }

    private static void Remove(JsonObject o, string key, List<string> changes)
    {
        o.Remove(key);
        changes.Add(key);
    }

    private static JsonValueKind Kind(JsonNode? value) => value?.GetValueKind() ?? JsonValueKind.Null;
    private static string? Text(JsonNode? value) => Kind(value) == JsonValueKind.String ? (string?)value : null;

    private static JsonNode? Parsed(string text)
    {
        if (text.TrimStart() is not ['{' or '[', ..]) return null;
        try { return JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }

    private static double? Number(JsonNode? value) =>
        double.TryParse(Kind(value) == JsonValueKind.Number ? value!.ToJsonString() : Text(value), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) ? number : null;

    /// <summary>What was left empty is taken out: it reads as not given, and that is what it means.</summary>
    private static bool IsThere(JsonObject o, string key, List<string> changes)
    {
        if (!o.TryGetPropertyValue(key, out var value)) return false;
        if (value is not null) return true;
        Remove(o, key, changes);
        return false;
    }

    private static void FixBool(JsonObject o, string key, List<string> changes)
    {
        if (!IsThere(o, key, changes)) return;
        bool? meant = Kind(o[key]) == JsonValueKind.Number ? Number(o[key]) switch { 0 => false, 1 => true, _ => null }
            : Text(o[key])?.Trim().ToLowerInvariant() switch { "true" or "yes" or "1" => true, "false" or "no" or "0" or "" => false, _ => null };
        if (meant is { } value) Set(o, key, value, changes);
    }

    private static void FixText(JsonObject o, string key, List<string> changes)
    {
        if (IsThere(o, key, changes) && Kind(o[key]) == JsonValueKind.Number) Set(o, key, o[key]!.ToJsonString(), changes);
    }

    private static void FixNumber(JsonObject o, string key, List<string> changes)
    {
        if (IsThere(o, key, changes) && Kind(o[key]) != JsonValueKind.Number && Number(o[key]) is { } value) Set(o, key, value, changes);
    }

    private static void FixWhole(JsonObject o, string key, bool mayRound, List<string> changes)
    {
        if (!IsThere(o, key, changes) || Number(o[key]) is not { } value || Math.Abs(value) > 1e9) return;
        double whole = Math.Round(value, MidpointRounding.AwayFromZero);
        if (o[key]!.ToJsonString() == whole.ToString(CultureInfo.InvariantCulture) || (whole != value && !mayRound)) return;
        Set(o, key, (int)whole, changes);
    }
}
