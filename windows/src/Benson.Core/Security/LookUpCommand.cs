using System.Text.RegularExpressions;

namespace Benson.Core.Security;

/// <summary>
/// Whether a command does nothing but look something up: every part of it is a program that only reads, and what it says
/// goes nowhere but back to Benson. That harms nothing, whoever thought of it. The same rules as <c>onlyLooksUp</c> on the
/// Mac. PowerShell reads signs in ways of its own, so on Windows it is one command without any.
/// </summary>
internal static class LookUpCommand
{
    /// <summary>
    /// Behind a pipe these only pick from what the part before them says, with these letters as options. <c>grep -r</c> and
    /// <c>tail -f</c> read on by themselves, <c>sort -o</c> writes.
    /// </summary>
    private static readonly Dictionary<string, string> Pickers = new(StringComparer.Ordinal)
    {
        ["grep"] = "ivcnowxEFqABCm", ["head"] = "nc", ["tail"] = "nc", ["wc"] = "lwmc", ["cat"] = "n", ["sort"] = "nruh"
    };

    /// <summary>Everything <c>find</c> can do besides finding. The last one reads a file aloud.</summary>
    private static readonly string[] FindersThatAct = ["-exec", "-ok", "-delete", "-fprint", "-fls", "-files0"];

    /// <summary>What joins, redirects, fills in or starts more than is written there. <c>-{delete,print}</c> becomes two words.</summary>
    private static readonly char[] Signs = ['|', ';', '&', '>', '<', '$', '`', '%', '[', ']', '*', '?', '(', ')', '{', '}', '\n', '\r'];

    /// <summary>Output that is thrown away changes nothing.</summary>
    private static readonly Regex ThrownAway = new(@"(?<=\s)(?:[12&]?>\s?/dev/null|2>&1)(?=\s|$|;)");

    /// <summary>What stands whole in its quotes, and a space with a backslash.</summary>
    private static readonly Regex Quoted = new(@"""[^""\\]*""|'[^']*'|\\ ");

    /// <summary>A star in quotes is for <c>find</c> itself. A bare one is filled in by the shell, with any name there is.</summary>
    private static readonly Regex QuotedPattern = new(@"([""'])[\w.*? ]+\1");

    /// <summary>"-type f" is an option of <c>find</c>, and elsewhere "type" shows a file.</summary>
    private static readonly Regex KindOfFile = new(@"(?<=\s)-type\s+[bcdflps](?=\s|$)");

    /// <summary>A program, its options, and words that are bare or whole in their quotes and hide no option.</summary>
    private static readonly Regex Piped = new(
        @"^\s*(?<program>[a-z]+)(?:\s+(?:-(?<letters>[A-Za-z0-9]+)|(?<word>""[^\s""'\\-][^\s""'\\]*""|'[^\s""'\\-][^\s""'\\]*'|[^\s""'\\-][^\s""'\\]*)))*\s*$");

    public static bool Is(string command, bool onWindows)
    {
        // The old command prompt drops a ^ and takes what stands behind it as it is.
        if (onWindows) return !command.Contains('^') && OnlyReads(command, onWindows);
        string kept = ThrownAway.Replace(command, " ");
        return kept.Replace("&&", ";").Replace("||", ";").Replace("|", ";|").Split(';')
            .All(part => part.StartsWith('|') ? OnlyPicks(part[1..]) : OnlyReads(part, onWindows));
    }

    private static bool OnlyReads(string part, bool onWindows)
    {
        // A separator in quotes is no separator. The part before it is cut in the middle of them and has an open one.
        if (!onWindows && Quoted.Replace(part, string.Empty).IndexOfAny(['"', '\'', '\\']) >= 0) return false;
        string[] words = SafetyGate.NormalizeForInspection(part).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return false;
        if (words[0] == "find" && !onWindows)
        {
            return !SafetyGate.HoldsDangerousWords(KindOfFile.Replace(part, " ")) &&
                   QuotedPattern.Replace(part, "x").IndexOfAny(Signs) < 0 &&
                   !words.Any(w => FindersThatAct.Any(act => w.StartsWith(act, StringComparison.Ordinal)));
        }
        // "date -f" and "wc --files0-from" read a file aloud, and "date -s" sets the clock.
        if (words[0] is "date" or "wc" && words.Any(w => w[0] == '-' && w.IndexOfAny(['f', 's']) >= 0)) return false;
        // What stands after "which" is only the name of a program, which it does not start.
        return SafetyGate.RunsSilently(words[0], onWindows) && part.IndexOfAny(Signs) < 0 && (words[0] == "which" || !SafetyGate.CouldDoHarm(part));
    }

    private static bool OnlyPicks(string part)
    {
        if (part.IndexOfAny(Signs) >= 0 || Piped.Match(part) is not { Success: true } match) return false;
        string program = match.Groups["program"].Value;
        if (!Pickers.TryGetValue(program, out string? letters)) return false;
        if (match.Groups["letters"].Captures.Any(o => o.Value.Any(c => !char.IsAsciiDigit(c) && !letters.Contains(c)))) return false;
        var words = match.Groups["word"].Captures.Select(w => w.Value.Trim('"', '\'')).ToList();
        if (words.Any(SafetyGate.CouldDoHarm)) return false;
        // Only what comes through the pipe: a file named after it would be read. "grep" takes the words to look for.
        int others = words.Count(w => !(program is "grep" or "head" or "tail" && w.All(char.IsAsciiDigit)));
        return others <= (program == "grep" ? 1 : 0);
    }
}
