using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>The words of a command that opens or goes to one thing.</summary>
internal static class OpenPhrases
{
    /// <summary>Longest first, so "open up" wins over "open".</summary>
    public static readonly string[] Prefixes =
    [
        "open up ", "open ", "go onto ", "go on ", "go to ", "head to ", "navigate to ", "take me to ", "switch to ", "pull up ", "bring up ",
        "launch ", "start ", "visit ", "show me ", "get on "
    ];

    /// <summary>Courtesy words after the name that are not part of it ("open X please", "open X for me").</summary>
    private static readonly string[] Courtesies = [" for me please", " please", " for me", " right now", " now", " real quick", " quickly", " thanks", " thank you"];
    private static readonly char[] Edges = [.. " \t\r\n.!?,;:"];

    /// <summary>
    /// The site or app that <paramref name="command"/> names, without articles, a trailing "app", "tab" or "site" and polite
    /// words. Null when it does not start with one of <see cref="Prefixes"/>. What only leads into the command is gone already.
    /// </summary>
    public static string? Target(string command)
    {
        string cleaned = command.Trim(Edges);
        if (Prefixes.FirstOrDefault(p => cleaned.StartsWith(p, StringComparison.OrdinalIgnoreCase)) is not { } prefix) return null;
        string target = cleaned[prefix.Length..].Trim(Edges);
        foreach (string article in new[] { "the ", "my " })
            if (target.StartsWith(article, StringComparison.OrdinalIgnoreCase)) target = target[article.Length..].Trim(Edges);
        while (Courtesies.FirstOrDefault(c => target.Length > c.Length && target.EndsWith(c, StringComparison.OrdinalIgnoreCase)) is { } polite)
            target = target[..^polite.Length].Trim(Edges);
        foreach (string suffix in new[] { " app", " tab", " website", " site" })
            if (target.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) target = target[..^suffix.Length].Trim(Edges);
        return target;
    }

    /// <summary>The name in a command that only opens or goes to one thing ("open critter"), null for anything longer.</summary>
    public static string? Name(string command) =>
        Target(command) is { } target && target.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length is >= 1 and <= 4 && !VoiceCommandParsers.LooksLikeMultiStepGoal(target)
            ? target : null;
}
