namespace Benson.Core.Security;

/// <summary>What the field with the keyboard is for, when someone writes a message.</summary>
public enum MessageField
{
    /// <summary>The message itself, or a field that does not say.</summary>
    Message,
    /// <summary>Finds a person, a chat or a page: Enter picks what was found.</summary>
    Search,
    /// <summary>Who the message goes to, or its subject: Enter moves on.</summary>
    Address
}

/// <summary>
/// When a send needs no question first. A message to a person is typed where it goes, and then Benson asks whether to
/// send it. Only a prompt to an AI assistant goes at once, and only when it is plainly the user's own: they named the
/// assistant, and the text is their own words, so nothing Benson read from a page or the screen leaves the computer.
/// The hard-block list is never affected. The same rules as <c>OutboundSendPolicy</c> on the Mac.
/// </summary>
public static class OutboundSendPolicy
{
    /// <summary>AI assistants, by what people call them, and their sites. A prompt sent there is not a message to a person.</summary>
    private static readonly (string Name, string[] Hosts)[] Assistants =
    [
        ("gemini", ["gemini.google.com"]), ("ai studio", ["aistudio.google.com"]), ("notebooklm", ["notebooklm.google.com"]),
        ("chatgpt", ["chatgpt.com", "chat.openai.com"]), ("claude", ["claude.ai"]), ("perplexity", ["perplexity.ai"]),
        ("copilot", ["copilot.microsoft.com", "copilot.cloud.microsoft"]), ("grok", ["grok.com"]), ("deepseek", ["chat.deepseek.com"]),
        ("poe", ["poe.com"]), ("le chat", ["chat.mistral.ai"]), ("mistral", ["chat.mistral.ai"]), ("meta ai", ["meta.ai"]),
        ("qwen", ["chat.qwen.ai"]), ("kimi", ["kimi.com", "kimi.ai"]), ("huggingchat", ["huggingface.co"]), ("phind", ["phind.com"]),
        ("duck.ai", ["duck.ai"])
    ];

    private static readonly HashSet<string> SearchLabels = new(StringComparer.Ordinal)
    {
        "search", "find", "filter", "jump", "suche", "suchen", "rechercher", "recherche", "buscar", "zoeken", "zoek", "cerca",
        "pesquisar"
    };

    private static readonly HashSet<string> AddressLabels = new(StringComparer.Ordinal)
    {
        "to", "cc", "bcc", "to recipients", "recipients", "add recipients", "subject", "add a subject", "an", "betreff",
        "a", "\u00E0", "para", "aan", "objet", "asunto", "onderwerp", "oggetto", "assunto"
    };

    /// <summary>Function words the model may add or drop when it types the user's words.</summary>
    private static readonly HashSet<string> IgnoredWords = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "and", "or", "but", "so", "to", "of", "in", "on", "at", "for", "with", "about", "from",
        "is", "are", "was", "were", "be", "been", "being", "am", "do", "does", "did", "what", "why", "how", "who",
        "when", "where", "which", "that", "this", "these", "those", "it", "its", "i", "you", "your", "me", "my",
        "we", "our", "they", "them", "their", "he", "she", "his", "her", "please", "can", "could", "would", "will",
        "should", "um", "uh", "hey", "hi", "ok", "okay", "yes", "no", "not", "also", "just", "some", "any",
        "there", "here", "if", "then", "than", "as", "by", "up", "out", "into", "doing", "done"
    };

    /// <summary>What the model is told when the user answered the question about a message with something else.</summary>
    internal const string NotSentYetNote =
        "NOT SENT: the message is still typed there. Benson asked the user whether to send it, and LIVE USER STEERING is their answer. If they are happy with it, press Send again. If they want it different, replace the whole text, then press Send: Benson asks again.";

    /// <summary>Told by the field's own name, as a whole ("To:") or by its first word ("Search or start a new chat").</summary>
    public static MessageField Field(string? label, bool isSearchField)
    {
        var words = Words(label);
        if (isSearchField || (words.Count > 0 && SearchLabels.Contains(words[0]))) return MessageField.Search;
        return AddressLabels.Contains(string.Join(' ', words)) ? MessageField.Address : MessageField.Message;
    }

    /// <summary>
    /// True when this is the user's own prompt to an AI assistant they named, so it is sent without asking. A page's
    /// address says which assistant is in front, or else its title; for an app, its name. In a chat or mail app nobody is
    /// an assistant: people are called Claude too.
    /// </summary>
    public static bool IsOwnPromptToAssistant(string? typed, string? userWords, string? app, string? windowTitle, string? browserUrl)
    {
        var said = Words(userWords);
        if (said.Count == 0 || !TextIsUserDictation(typed, userWords)) return false;
        string address = (browserUrl ?? string.Empty).Trim();
        if (address.Length > 0 && SafetyGate.IsBrowserApp(app))
        {
            return SafetyGate.TryNormalizeHttpUrl(address, out var page) && page is not null &&
                   Assistants.Any(a => a.Hosts.Any(h => IsSite(page.Host, h) && (Names(said, a.Name) || Names(said, h))));
        }
        if (SafetyGate.IsMessagingContext(app, windowTitle)) return false;
        var shown = Words(SafetyGate.IsBrowserApp(app) ? windowTitle : app);
        return Assistants.Any(a => Names(shown, a.Name) && Names(said, a.Name));
    }

    /// <summary>
    /// True when <paramref name="typed"/> is made of the user's own words: every word in it that carries meaning was said
    /// (case, punctuation and simple word endings aside), and every number in it was said exactly.
    /// </summary>
    public static bool TextIsUserDictation(string? typed, string? dictated)
    {
        var said = Words(dictated).ToHashSet(StringComparer.Ordinal);
        if (said.Count == 0) return false;
        var stems = said.Select(Stem).ToHashSet(StringComparer.Ordinal);
        bool hasMeaning = false;
        foreach (string word in Words(typed))
        {
            bool hasDigit = word.Any(char.IsNumber);
            if (!hasDigit && IgnoredWords.Contains(word)) continue;
            if (!said.Contains(word) && (hasDigit || !stems.Contains(Stem(word)))) return false;
            hasMeaning = true;
        }
        return hasMeaning;
    }

    /// <summary>
    /// False when the answer holds anything back ("wait", "not like that", "before you send it"). Otherwise the model may
    /// take it as a yes ("that's perfect") and send exactly the message that was asked about.
    /// </summary>
    public static bool MayMeanYes(string? answer)
    {
        var words = Words(answer);
        return words.Count > 0 && !words.Any(w => SubmitPolicy.HoldWords.Contains(w) || w is "no" or "nope" or "nah" or "stop" or "cancel");
    }

    private static bool IsSite(string host, string site)
    {
        string canonical = SafetyGate.CanonicalHost(host);
        return canonical == site || canonical.EndsWith("." + site, StringComparison.Ordinal);
    }

    /// <summary>True when the name is in the words, also when speech recognition split it: "chat GPT".</summary>
    private static bool Names(List<string> words, string name)
    {
        string joined = string.Concat(Words(name));
        for (int from = 0; from < words.Count; from++)
        {
            string run = string.Empty;
            for (int i = from; i < words.Count && run.Length < joined.Length; i++) run += words[i];
            if (run == joined) return true;
        }
        return false;
    }

    private static string Stem(string word)
    {
        foreach (string suffix in (ReadOnlySpan<string>)["ing", "ed", "es", "s", "ly"])
            if (word.Length > suffix.Length + 3 && word.EndsWith(suffix, StringComparison.Ordinal)) return word[..^suffix.Length];
        return word;
    }

    private static List<string> Words(string? text) =>
        SubmitPolicy.Words((text ?? string.Empty).Replace("\u2019", "'").Replace("'", string.Empty), keepDigits: true);
}
