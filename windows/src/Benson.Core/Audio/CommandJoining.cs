namespace Benson.Core.Audio;

/// <summary>
/// Speech that goes on right after its command was handed over ("translate the selected text ... into Spanish") belongs to
/// that command: while the command has done nothing yet, the two are heard again as one and it starts over with all of it.
/// This is what the voice side needs from the side that runs commands.
/// </summary>
/// <param name="RunningTask">The running task, if any.</param>
/// <param name="CanJoin">True while the task is running and has done nothing on the computer.</param>
/// <param name="Hold">The person is still speaking: the task takes no new step and asks nothing new until it is clear what they say.</param>
/// <param name="Release">What they said was not for the command after all: carry on.</param>
/// <param name="Join">
/// Starts the task over with the whole sentence, or with the same words and what was heard after them when that may have
/// been somebody else. Null when it acted or ended in the meantime.
/// </param>
/// <param name="WaitsForMore">The model took the command for half a sentence, so what is said next belongs to it, also later.</param>
public sealed record CommandJoining(
    Func<Guid?> RunningTask,
    Func<Guid, bool> CanJoin,
    Action<Guid> Hold,
    Action Release,
    Func<Guid, string, string?, bool, Guid?> Join,
    Func<Guid, bool>? WaitsForMore = null)
{
    /// <summary>Speech that begins this soon after the command was handed over still continues it (the Mac has the same window).</summary>
    public const double WindowSeconds = 1.5;
    /// <summary>The recognizer writes the first word a moment after it was said.</summary>
    private const double RecognitionLagSeconds = 1.0;

    /// <param name="onsetAfterCommitSeconds">Where in the audio the speech began, counted from the hand-over.</param>
    /// <param name="sinceCommitSeconds">Time since the hand-over, now that its first words are known.</param>
    public static bool Continues(double onsetAfterCommitSeconds, double sinceCommitSeconds) =>
        onsetAfterCommitSeconds <= WindowSeconds && sinceCommitSeconds <= WindowSeconds + RecognitionLagSeconds;

    /// <summary>
    /// What the caller says this soon after their last words to Benson goes with them, also when the task has done something
    /// by then and the two can no longer be joined: the rest of a message often reads like talk about somebody else.
    /// </summary>
    public const double RestSeconds = 3.0;

    /// <summary>
    /// It goes by the voice and the time, never by the words. A voice that is not known for sure is judged as other speech is.
    /// </summary>
    public static bool IsTheRest(double gap, bool isTheCaller) => isTheCaller && gap is >= 0 and <= RestSeconds;

    /// <summary>True when the command, heard again with what followed, has the words it had.</summary>
    public static bool AddsNothing(string first, string whole)
    {
        static string[] Words(string s) => s.ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim('.', ',', '!', '?', ':', ';', '"', '¿', '¡', '…')).Where(w => w.Length > 0).ToArray();
        return Words(first).SequenceEqual(Words(whole));
    }

    /// <summary>
    /// Whether the recording still holds the command from its first word on: not when it is too long ago, or when what was
    /// recorded before a later moment may no longer be used (Benson's own sound, or others who talked).
    /// </summary>
    public static bool IsWhole(long commandStart, long end, long usableFrom, long kept) =>
        commandStart >= usableFrom && end - commandStart <= kept;

    /// <summary>
    /// Handing a command over takes a while on a slow computer, and the person may have gone on speaking in it. Where the
    /// sound after the command begins (positions in the recording), or null when nobody spoke since.
    /// </summary>
    public static long? StartOfWhatFollowed(long mutedUntil, long committedUntil, long lastSpeech)
    {
        long since = Math.Max(mutedUntil, committedUntil);
        return lastSpeech > since ? since : null;
    }
}
