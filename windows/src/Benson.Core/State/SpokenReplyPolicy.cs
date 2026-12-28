using Benson.Core.Audio;

namespace Benson.Core.State;

/// <summary>With spoken replies on, an answer is heard and not shown as well. It is shown only when hearing it is not enough.</summary>
public static class SpokenReplyPolicy
{
    public static bool NeedsText(string reply, bool hasButton, bool isError, bool isComputerSilent) =>
        hasButton || isError || isComputerSilent || HasSomethingToRead(reply);

    /// <summary>Links and code to copy, lists and tables to look through, and more than the voice says out loud.</summary>
    public static bool HasSomethingToRead(string reply)
    {
        if (reply.Length > StreamingSentenceChunker.MaxSpokenCharsPerReply
            || reply.Contains("://", StringComparison.Ordinal) || reply.Contains('`')) return true;
        return reply.Split('\n').Select(line => line.Trim()).Count(line => line.StartsWith('|') || IsListItem(line)) > 1;
    }

    /// <summary>"- milk", "• milk", "2. milk", "2) milk"</summary>
    private static bool IsListItem(string line)
    {
        int gap = line.IndexOf(' ');
        if (gap < 1) return false;
        string mark = line[..gap];
        if (mark is "-" or "*" or "•" or "+") return true;
        return mark.Length is 2 or 3 && (mark[^1] == '.' || mark[^1] == ')') && mark[..^1].All(char.IsDigit);
    }
}
