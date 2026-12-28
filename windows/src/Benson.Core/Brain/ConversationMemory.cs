using System.Globalization;
using System.Text.Json;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>
/// Keeps what was said and done over a restart: the same short record a long session carries along
/// (<see cref="ActionJournal.CompactedSummaryText"/>), in one file on this computer. No screenshots and nothing read from a
/// page go in it, and keys, card numbers and the like are masked first. "New session" and the switch in Settings delete it.
/// </summary>
public sealed class ConversationMemory(string filePath, Func<bool> isOn)
{
    /// <summary>The switch in Settings, and what it says there.</summary>
    public const string Title = "Remember conversations after a restart";
    public static string Detail => $"Your last 200 requests and {AssistantName.Current}'s answers, kept only on this computer. New session in the menu clears them.";

    /// <summary>Starts the line that says Benson was closed in between.</summary>
    internal const string RestartNote = "- [assistant] Ran: nothing, Benson was closed and opened again";
    private const int WriteAfterMs = 2000;
    private const long MostBytes = 4 * 1024 * 1024;

    /// <param name="SawOutsideText">Text from a web page or a message had a part in this conversation, so Benson keeps asking more often.</param>
    internal sealed record Saved(IReadOnlyList<string> Lines, bool SawOutsideText, DateTimeOffset At);

    private readonly object _lock = new(), _file = new();
    private (IReadOnlyList<ConversationMessage> Messages, bool SawOutsideText)? _waiting;
    private bool _isScheduled;

    /// <summary>Writes the conversation down a moment later, so that a task with many steps writes once.</summary>
    public void Changed(IReadOnlyList<ConversationMessage> messages, bool sawOutsideText)
    {
        if (!isOn()) return;
        lock (_lock)
        {
            _waiting = (messages, sawOutsideText);
            if (_isScheduled) return;
            _isScheduled = true;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(WriteAfterMs).ConfigureAwait(false);
            WriteWaiting();
        });
    }

    /// <summary>For when Benson quits.</summary>
    public void SaveNow() => WriteWaiting();

    public void Forget()
    {
        lock (_lock) _waiting = null;
        lock (_file) Delete(filePath);
    }

    /// <summary>The conversation from before Benson was closed, as the first message of a new session.</summary>
    public (ConversationMessage Message, bool SawOutsideText)? Recall(DateTimeOffset? now = null)
    {
        if (!isOn() || Read() is not { Lines: { } saved } earlier) return null;
        var lines = saved.Where(l => l is not null && (l.StartsWith("- [user] ", StringComparison.Ordinal) || l.StartsWith("- [assistant] ", StringComparison.Ordinal)) && !l.Any(IsLineEnd)).ToList();
        // Opened and closed without a word in between: one note is enough.
        while (lines.Count > 0 && lines[^1].StartsWith(RestartNote, StringComparison.Ordinal)) lines.RemoveAt(lines.Count - 1);
        if (lines.Count == 0) return null;
        static string Day(DateTimeOffset at) => at.ToLocalTime().ToString("MMM d, yyyy, HH:mm", CultureInfo.InvariantCulture);
        lines.Add($"{RestartNote}. All of this was before {Day(earlier.At)}; it is {Day(now ?? DateTimeOffset.Now)} now, and the screen is another one.");
        return (new ConversationMessage(ConversationRole.User, string.Join("\n", lines.Prepend(ActionJournal.CompactionHeader))), earlier.SawOutsideText);
    }

    private static bool IsLineEnd(char c) => c is '\n' or '\r' or '\u000B' or '\u000C' or '\u0085' or '\u2028' or '\u2029';

    private Saved? Read()
    {
        lock (_file)
        {
            try
            {
                if (IsLink(filePath) || new FileInfo(filePath) is not { Exists: true, Length: <= MostBytes }) return null;
                return JsonSerializer.Deserialize<Saved>(File.ReadAllText(filePath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                return null;
            }
        }
    }

    private void WriteWaiting()
    {
        lock (_file)
        {
            (IReadOnlyList<ConversationMessage> Messages, bool SawOutsideText)? next;
            lock (_lock)
            {
                (next, _waiting) = (_waiting, null);
                _isScheduled = false;
            }
            if (next is not { } said || !isOn()) return;
            var lines = ActionJournal.CompactedSummaryText(said.Messages).Split('\n').Skip(1)
                .Select(l => string.Concat(PrivacyRedactor.RedactText(l).Select(c => IsLineEnd(c) ? ' ' : c)))
                .Where(l => l != "- [assistant] Turn observation.").ToList();
            // All that was said was taken back: it was not for Benson.
            if (lines.Count == 0) Delete(filePath);
            else Write(new Saved(lines, said.SawOutsideText, DateTimeOffset.Now));
        }
    }

    private void Write(Saved saved)
    {
        string arriving = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (IsLink(filePath)) return;
            if (Path.GetDirectoryName(filePath) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(arriving, options)) JsonSerializer.Serialize(file, saved);
            File.Move(arriving, filePath, overwrite: true);
        }
        // Not being able to write it down is no reason to stop working.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Delete(arriving);
        }
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null;
}
