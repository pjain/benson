using Benson.Core.Accessibility;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>"Switch back": the words that mean the app that was in front before this one, and nothing else.</summary>
internal static class SwitchBackCommand
{
    internal static readonly string[] Turning = ["switch", "swap", "flip", "jump"];
    private static readonly HashSet<string> Earlier = ["previous", "last", "other"];
    private static readonly HashSet<string> Apps = ["app", "application", "program"];

    /// <summary>
    /// Whether <paramref name="command"/>, whole, asks for the app before this one: "switch back", "go back to the last
    /// app". A name ("switch back to Slack") is an ordinary request to open it, and a plain "go back" is the page before.
    /// </summary>
    public static bool Matches(string command)
    {
        if (DesktopCommand.BareWords(command) is not { } words) return false;
        // Speech recognition also writes it as one word: "Switchback."
        string joined = string.Concat(words);
        if (Turning.Any(t => joined == t + "back")) return true;
        return words is [.., var which, var app] && words.Count >= 4 && Apps.Contains(app) && Earlier.Contains(which) && IsWay(words[..^2]);
    }

    /// <summary>Whether <paramref name="command"/>, whole, asks to go back to the app called <paramref name="app"/>: "go back to my terminal", "switch back to Slack".</summary>
    public static bool GoesBackTo(string app, string command)
    {
        if (DesktopCommand.BareWords(command) is not { } way || DesktopCommand.BareWords(app) is not { Count: > 0 } name) return false;
        if (way is [.., var last] && Apps.Contains(last) && name[^1] != last) way.RemoveAt(way.Count - 1);
        if (way.Count <= name.Count || !way[^name.Count..].SequenceEqual(name)) return false;
        way = way[..^name.Count];
        return (way.Contains("back") || way[0] == "return") && IsWay(way);
    }

    private static bool IsWay(List<string> words) =>
        DesktopCommand.Ways.Contains(string.Join(' ', words is [.., "the" or "my"] ? words[..^1] : words));
}

/// <summary>The apps that were in front earlier, newest first, as Alt+Tab has them: windows lie in the order they were last used in.</summary>
internal static class EarlierApps
{
    public static List<OpenWindow> Of(IEnumerable<OpenWindow> windows, RunningAppInfo front) =>
        [.. windows.Where(w => w.App.Pid != front.Pid).DistinctBy(w => w.App.Pid)];
}

/// <summary>
/// Benson opened a page in the browser that was already in front. "Switch back" could then mean the page before, until
/// another app was in front.
/// </summary>
internal readonly record struct PageOpenedInFront(int FrontPid, int PidBefore)
{
    public bool StillCounts(int frontPid, int pidBefore) => FrontPid != 0 && FrontPid == frontPid && PidBefore == pidBefore;
}
