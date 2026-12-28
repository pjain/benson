using System.Text.RegularExpressions;
using Benson.Core.Networking;

namespace Benson.Core.Audio;

/// <summary>
/// "Mute", said to Benson about itself: done at once and without the model, as "stop" is. One rule: it is told to mute, and
/// nothing but Benson itself is named. "Mute the video", "can you mute when I'm in a call?" and all the rest go to the
/// model, which can mute Benson too (<c>mute_self</c>).
/// </summary>
public enum MuteOrder
{
    /// <summary>"Mute yourself", "mute the microphone": nothing else can be meant.</summary>
    Itself,
    /// <summary>"Mute" and nothing more. "The video" may still follow, and while something plays it is about that.</summary>
    Alone
}

public static partial class MuteOrders
{
    private static readonly string[] Leads =
    [
        "by the way", "btw", "actually", "just", "oh", "alright", "all right", "now", "uh", "um", "umm", "er", "erm", "ah", "hmm", "so", "okay", "ok",
        "hey", "well"
    ];
    private static readonly string[] Ends = [" please", " now", " again", " thanks", " thank you"];

    /// <summary>How long nothing more was said before it counts: the sentence may go on.</summary>
    public static int QuietMs(this MuteOrder order) => order == MuteOrder.Itself ? 120 : 250;

    /// <param name="verb">"unmute" for a muted Benson that is typed to.</param>
    public static MuteOrder? Read(string said, string wakeWord, string verb = "mute")
    {
        if (WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(said)) return null;
        var names = WakePhraseChoice.Names(wakeWord);
        string text = Trim(said), before;
        do
        {
            before = text;
            text = Trim(WakeWordMatcher.StripPoliteLead(text));
            foreach (string lead in Leads)
                if (text.Length > lead.Length && text.StartsWith(lead, StringComparison.OrdinalIgnoreCase) && !char.IsLetter(text[lead.Length])) text = Trim(text[lead.Length..]);
            foreach (string name in names) text = WakeWordMatcher.StripLeadingWakeWord(text, name) ?? text;
            foreach (string end in Ends)
                if (text.EndsWith(end, StringComparison.OrdinalIgnoreCase)) text = Trim(text[..^end.Length]);
            foreach (string name in names)
                if (VoiceTurnPolicy.FindWakeMatchRanges(text, name) is [.., var last] && last.Start > 0 && last.End == text.Length) text = Trim(text[..last.Start]);
        } while (text != before);

        string[] words = NoLetters().Split(text.ToLowerInvariant());
        if (words[0] != verb) return null;
        return string.Join(' ', words[1..]) switch
        {
            "" => MuteOrder.Alone,
            "yourself" or "your self" => MuteOrder.Itself,
            _ when words is [_, "mic" or "mike" or "microphone"] or [_, "the" or "your" or "my", "mic" or "mike" or "microphone"] => MuteOrder.Itself,
            _ => null
        };
    }

    private static string Trim(string text) => WakeWordMatcher.TrimWhitespaceAndPunctuation(text);

    [GeneratedRegex(@"[^\p{L}]+")]
    private static partial Regex NoLetters();
}
