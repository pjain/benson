namespace Benson.Core.Audio;

/// <summary>
/// How a command that began with Benson's name was said: the name, and the few words in front of it. The word rules that
/// wake Benson cannot tell "Benson, open flights" from "Benson is really good at finding flights", so a small model reads
/// the sentence as a whole before anything is done about it (the name check in <c>JarvisOrchestrator</c>).
/// </summary>
/// <param name="Lead">The last words before the name ("yeah so", "I was telling"), as the live transcript has them.</param>
/// <param name="Name">The name, with its 's when it was said with one.</param>
/// <param name="WokeBenson">The name woke Benson, so a sentence that was only about it puts Benson back to sleep.</param>
public sealed record SpokenAddress(string Lead, string Name, bool WokeBenson)
{
    /// <summary>Enough to tell who is being spoken to. What was said earlier stays on this computer.</summary>
    public const int MaxLeadWords = 12;

    /// <param name="live">The live transcript when the name was heard.</param>
    public static SpokenAddress Heard(string live, string wakeWord, bool wokeBenson)
    {
        live ??= string.Empty;
        wakeWord = (wakeWord ?? string.Empty).Trim();
        var range = VoiceTurnPolicy.DirectAddressWakeRange(live, wakeWord);
        if (range is null && VoiceTurnPolicy.FindWakeMatchRanges(live, wakeWord) is { Count: > 0 } mentions)
            range = mentions[^1];

        var before = range is { } r ? live[..r.Start] : string.Empty;
        var words = before.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        // "Benson's really quick now": what follows the name decides who is meant, and the 's is part of that.
        var heard = range is { } h ? live[h.Start..h.End].Replace('\u2019', '\'') : string.Empty;
        var name = wakeWord.Length == 0 ? string.Empty : char.ToUpperInvariant(wakeWord[0]) + wakeWord[1..];
        if (heard.EndsWith("'s", StringComparison.OrdinalIgnoreCase)) name += "'s";
        return new SpokenAddress(string.Join(' ', words.TakeLast(MaxLeadWords)), name, wokeBenson);
    }

    /// <summary>
    /// Open-mic speech in its final wording, when the name in it only shows there: the live transcript wrote something else.
    /// Null unless the cleanup took the name off the front of <paramref name="command"/>.
    /// </summary>
    public static SpokenAddress? HeardInFinalWording(string text, string command, string wakeWord)
    {
        if (command == text.Trim().Trim(',').Trim()) return null;
        if (VoiceTurnPolicy.DirectAddressWakeRange(text, wakeWord) is null &&
            VoiceTurnPolicy.FindWakeMatchRanges(text, wakeWord).Count == 0) return null;
        return Heard(text, wakeWord, wokeBenson: false);
    }

    /// <summary>The sentence as it was said, with <paramref name="command"/> (what follows the name) in its final wording.</summary>
    public string Sentence(string command) =>
        string.Join(' ', new[] { Lead, Name, command }.Where(part => !string.IsNullOrEmpty(part)));
}
