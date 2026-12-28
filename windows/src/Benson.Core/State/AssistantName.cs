using Benson.Core.Networking;

namespace Benson.Core.State;

/// <summary>
/// What this Benson is called: the name chosen for it, wherever it speaks of itself or is spoken to. "Benson" stays where
/// the app or the project is meant: in the system's own lists, updates, downloads, About, licences, files and logs.
/// </summary>
public static class AssistantName
{
    public const string Standard = "Benson";
    private static volatile string s_current = Standard;

    public static string Current => s_current;

    /// <summary>Follows the wake phrase of the app that runs, from its start on.</summary>
    public static void Follow(AppState state)
    {
        Follow(state.WakeWord);
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppState.WakeWord)) Follow(state.WakeWord);
        };
    }

    internal static void Follow(string wakeWord) => s_current = WakePhraseChoice.AssistantName(wakeWord) is { Length: > 0 } name ? name : Standard;
}
