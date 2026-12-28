using System.Numerics;
using System.Text.RegularExpressions;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>How the desktop is uncovered.</summary>
internal enum DesktopMethod
{
    /// <summary>The system's own way, asked for directly instead of through its shortcut.</summary>
    ShowDesktop,
    MinimizeWindows
}

/// <param name="Covered">How much of the screen windows cover, 0 to 1. Null when that could not be read.</param>
/// <param name="Picture">A coarse picture of the screen, 0 when there is none.</param>
internal readonly record struct DesktopState(double? Covered, ulong Picture = 0);

/// <param name="By">What worked. Null when nothing had to be done, or nothing came of it.</param>
internal readonly record struct DesktopOutcome(bool WasThere, DesktopMethod? By = null)
{
    public bool Worked => WasThere || By is not null;

    /// <summary>Said when it did not work; nothing is said when it did.</summary>
    public string Reply => Worked ? string.Empty : "I couldn't show your desktop.";

    /// <summary>The result line a model reads.</summary>
    public string Detail => WasThere ? "the desktop was already showing" : Worked ? "on the desktop now (checked)" : "windows still cover the desktop";
}

/// <summary>
/// "Switch back to my desktop", "show the desktop", "minimise everything": done on this computer, with no model call. It
/// presses no keys. Every method is checked against what the system reports afterwards, and the next one is tried when
/// nothing came of it.
/// </summary>
public static partial class DesktopCommand
{
    // ---------------- the words ----------------

    private static readonly HashSet<string> LeadIns = ["now", "then", "please", "just", "and", "so", "okay", "ok", "hey", "benson", "can", "could", "would", "you", "quickly"];

    private static readonly string[][] Courtesies =
        [["for", "me"], ["real", "quick"], ["right", "now"], ["thank", "you"], ["please"], ["now"], ["again"], ["quick"], ["quickly"], ["thanks"]];

    /// <summary>Getting there: "switch back to", "go to", "take me back to", "back to".</summary>
    internal static readonly HashSet<string> Ways =
    [
        "switch to", "switch back to", "switch over to", "go to", "go back to", "get back to", "get to", "jump to",
        "jump back to", "return to", "come back to", "head to", "head back to", "move to", "move back to", "back to",
        "take me to", "take me back to", "bring me to", "bring me back to", "get me to", "get me back to",
        "send me to", "send me back to", "put me on", "put me back on", "show", "show me", "reveal", "bring up", "pull up"
    ];

    private static readonly HashSet<string> Desktops =
    [
        "desktop", "my desktop", "the desktop", "our desktop", "desk top", "my desk top", "the desk top",
        "the pc desktop", "my pc desktop", "the windows desktop", "my windows desktop", "the normal desktop", "my normal desktop"
    ];

    private static readonly HashSet<string> Minimising = ["minimise", "minimize", "hide"];

    private static readonly HashSet<string> Everything =
    [
        "everything", "all windows", "all the windows", "all my windows", "all of my windows", "all of the windows",
        "all these windows", "every window", "all apps", "all the apps", "all my apps", "all open windows"
    ];

    /// <summary>
    /// Whether <paramref name="command"/>, whole, asks for the desktop. The name has to end the sentence and stand alone:
    /// "the Claude desktop app", "my desktop folder", "the desktop site", "GitHub Desktop" and "desktop 2" are something else.
    /// </summary>
    internal static bool Matches(string command)
    {
        if (BareWords(command) is not { Count: > 0 } words) return false;
        string said = string.Join(' ', words);
        if (Desktops.Any(d => said.EndsWith($" {d}", StringComparison.Ordinal) && Ways.Contains(said[..^(d.Length + 1)]))) return true;
        return Minimising.Contains(words[0]) && Everything.Contains(string.Join(' ', words.Skip(1)));
    }

    /// <summary>The words of a short command without what only leads into it or is polite. Null for a longer sentence.</summary>
    internal static List<string>? BareWords(string command)
    {
        if (Split(command).Count > 14) return null;
        var words = WithoutLeadIn(command);
        while (Courtesies.FirstOrDefault(tail => words.Count > tail.Length && words[^tail.Length..].SequenceEqual(tail)) is { } polite)
            words.RemoveRange(words.Count - polite.Length, polite.Length);
        return words;
    }

    internal static List<string> Split(string command) => [.. WordPattern().Matches(command.ToLowerInvariant()).Select(static m => m.Value)];

    /// <summary>The words of a command of any length, from the first that asks for something.</summary>
    internal static List<string> WithoutLeadIn(string command)
    {
        var words = Split(command);
        while (words.Count > 1 && LeadIns.Contains(words[0])) words.RemoveAt(0);
        return words;
    }

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}']+")]
    private static partial Regex WordPattern();

    /// <summary>What a model may name as an app to open when it means the desktop.</summary>
    internal static bool IsDesktopTarget(string? target) =>
        target?.Trim().ToLowerInvariant() is { } name && (Desktops.Contains(name) || name == "show desktop");

    // ---------------- how ----------------

    /// <summary>Up to this much of the screen may still be covered (a small window's edge, a floating panel).</summary>
    private const double ClearlyUncovered = 0.05;
    /// <summary>Bits of the coarse picture that differ when most of the screen does.</summary>
    private const int DifferentPictureBits = 14;
    private const int CheckMs = 1_300, CheckEveryMs = 60;

    /// <summary>Nothing when nothing covers the desktop: the system's own way is a switch and would bring the windows back.</summary>
    internal static DesktopMethod[] Methods(DesktopState state) =>
        state.Covered is <= ClearlyUncovered ? [] : [DesktopMethod.ShowDesktop, DesktopMethod.MinimizeWindows];

    /// <summary>Whether <paramref name="now"/> is what was asked for, going by the windows and never by words on screen.</summary>
    internal static bool Succeeded(DesktopState before, DesktopState now)
    {
        if (now.Covered is { } covered && (covered <= ClearlyUncovered || before.Covered is > 0 and var was && covered < was * 0.3)) return true;
        return before.Picture != 0 && now.Picture != 0 && BitOperations.PopCount(before.Picture ^ now.Picture) >= DifferentPictureBits;
    }

    /// <summary>Tries each method in turn until the state says it worked.</summary>
    /// <param name="perform">False when this method cannot be tried here.</param>
    internal static async Task<DesktopOutcome> RunAsync(Func<DesktopState> state, Func<DesktopMethod, bool> perform, Func<int, Task> pause, CancellationToken ct)
    {
        var before = state();
        if (Methods(before) is not { Length: > 0 } methods) return new(WasThere: true);
        foreach (var method in methods)
        {
            ct.ThrowIfCancellationRequested();
            if (!perform(method)) continue;
            for (int waited = 0; waited < CheckMs; waited += CheckEveryMs)
            {
                if (Succeeded(before, state())) return new(false, method);
                await pause(CheckEveryMs).ConfigureAwait(false);
            }
        }
        return new(false);
    }

    /// <summary>The share of <paramref name="screen"/> that windows cover, read on a grid of points. Null without a screen.</summary>
    public static double? CoveredShare(IEnumerable<RectD> windows, RectD screen)
    {
        const int columns = 32, rows = 20;
        if (screen.IsEmpty) return null;
        RectD[] frames = [.. windows];
        int covered = 0;
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                double x = screen.X + (column + 0.5) * screen.Width / columns, y = screen.Y + (row + 0.5) * screen.Height / rows;
                if (frames.Any(f => f.Contains(x, y))) covered++;
            }
        return (double)covered / (rows * columns);
    }
}
