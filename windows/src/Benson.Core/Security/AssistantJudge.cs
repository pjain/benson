namespace Benson.Core.Security;

/// <summary>
/// Whether an app, site or program that Benson does not know is an AI. The model in use is asked once about each, by its
/// name alone, and anything but a clear yes counts as people: then Benson asks before a message goes there. The same
/// question as <c>AssistantJudge</c> on the Mac.
/// </summary>
internal sealed class AssistantJudge
{
    public const string Instructions = """
        Someone types a message in the named app, website or command line program and sends it. Who gets it?
        ai: only an AI, such as a chatbot, an assistant or a coding agent.
        people: a person, a group or the public, also when an AI reads along.
        Answer with one word: ai, people or unsure.
        """;

    private readonly Dictionary<string, bool> _known = new(StringComparer.Ordinal);

    public static bool IsAI(string answer) => SubmitPolicy.Words(answer, keepDigits: false) is ["ai"];

    /// <param name="ask">Gives the model's answer, or null when it could not be asked: then it is asked again the next time.</param>
    public async Task<bool> IsAssistantAsync(string name, Func<Task<string?>> ask)
    {
        string key = name.Trim().ToLowerInvariant();
        if (key.Length == 0) return false;
        lock (_known)
            if (_known.TryGetValue(key, out bool known)) return known;
        if (await ask().ConfigureAwait(false) is not { } answer) return false;
        lock (_known) return _known[key] = IsAI(answer);
    }
}
