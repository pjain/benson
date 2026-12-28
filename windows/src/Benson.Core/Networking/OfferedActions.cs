using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Benson.Core.Networking;

/// <summary>
/// The actions a model is told about. One that is switched off is left out: while it was offered it was tried, turned
/// down, and cost the user a turn.
/// </summary>
internal static class OfferedActions
{
    private static readonly HashSet<string> None = [];
    private static readonly ConcurrentDictionary<string, JsonNode> Schemas = new(StringComparer.Ordinal);

    /// <summary>Fields that only these actions have.</summary>
    private static readonly (string Name, string[] Of)[] Fields = [("command", ["shell"]), ("script", ["applescript", "cdp_eval"])];

    internal static IReadOnlySet<string> SwitchedOff(bool commandsAreOn, bool browserScriptsAreOn)
    {
        var off = new HashSet<string>(StringComparer.Ordinal);
        if (!commandsAreOn) off.UnionWith(["shell", "applescript"]);
        if (!browserScriptsAreOn) off.Add("cdp_eval");
        return off;
    }

    /// <summary>The schema without the actions in <paramref name="off"/>. Built once for each set of switches, so it stays the same from request to request.</summary>
    internal static JsonNode Schema(JsonNode whole, IReadOnlySet<string> off) =>
        off.Count == 0 ? whole : Schemas.GetOrAdd(string.Join(',', off.Order(StringComparer.Ordinal)), _ => Trimmed(whole, off));

    private static JsonNode Trimmed(JsonNode whole, IReadOnlySet<string> off)
    {
        var schema = whole.DeepClone();
        var fields = schema["properties"]!["actions"]!["items"]!["properties"]!.AsObject();
        var op = fields["op"]!.AsObject();
        op["enum"] = new JsonArray(op["enum"]!.AsArray().Select(name => (string)name!).Where(name => !off.Contains(name)).Select(name => (JsonNode?)name).ToArray());
        op["description"] = ((string)op["description"]!).Replace(ScriptNote(None), ScriptNote(off), StringComparison.Ordinal);
        fields["label"]!["description"] = ((string)fields["label"]!["description"]!).Replace(LabelNote(None), LabelNote(off), StringComparison.Ordinal);
        fields["at"]!["description"] = ((string)fields["at"]!["description"]!).Replace(LaterNote(None), LaterNote(off), StringComparison.Ordinal);
        foreach (var field in Fields.Where(f => f.Of.All(off.Contains))) fields.Remove(field.Name);
        return schema;
    }

    /// <summary>When the scripts are for.</summary>
    internal static string ScriptNote(IReadOnlySet<string> off) => Named(["applescript", "shell", "cdp_eval"], off) is { Length: > 0 } scripts
        ? $" Look, click and type first: {scripts} are only for what that cannot do, or what would take many repeated steps." : string.Empty;

    internal static string LabelNote(IReadOnlySet<string> off) => Named(["shell", "applescript", "cdp_eval"], off) is { Length: > 0 } scripts
        ? $"For {scripts}, always: what it does, for the user to read before they allow it. In their language, no technical words, at most 12 words, starting with a verb (\"Move the two PDFs into Receipts\"). Otherwise the name"
        : "The name";

    internal static string LaterNote(IReadOnlySet<string> off) => off.Contains("shell") ? string.Empty : ", never a waiting `shell` command";

    /// <summary>"`a`, `b` and `c`", without those in <paramref name="off"/>.</summary>
    internal static string Named(IEnumerable<string> ops, IReadOnlySet<string> off)
    {
        var names = ops.Where(op => !off.Contains(op)).Select(op => $"`{op}`").ToList();
        return names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";
    }
}
