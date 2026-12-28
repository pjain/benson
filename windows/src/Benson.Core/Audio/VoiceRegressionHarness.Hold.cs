namespace Benson.Core.Audio;

/// <summary>Speech while a task runs: how long new steps wait for it, and whether it is read as meant for Benson.</summary>
public static partial class VoiceRegressionHarness
{
    /// <param name="IsRedirected">The words were read as a correction or an answer, so the model would plan again with them.</param>
    /// <param name="HeldMs">
    /// How long new steps waited, 0 when nothing started a hold. For a correction: until it ended, plus the longest wait for its text.
    /// </param>
    /// <param name="IsCutOff">The hold let go while the speaker was still talking.</param>
    public readonly record struct HoldOutcome(string Text, bool IsRedirected, int HeldMs, bool IsCutOff = false);

    /// <summary>
    /// Replays speech during a task through <see cref="VoiceHoldPolicy"/>, judged every 100 ms as in the orchestrator. The
    /// speech begins at 0 ms, its first word is written down after <paramref name="firstWordMs"/>, and each later one
    /// <paramref name="wordMs"/> and its gap after the one before.
    /// </summary>
    /// <param name="msAfterCommand">The speech began this long after a command.</param>
    /// <param name="startsOnWords">False replays the old rule, by which any sound started a hold.</param>
    public static HoldOutcome ReplayVoiceHold(string text, IReadOnlyList<int>? gapsMs = null, int wordMs = 260, int firstWordMs = 350,
        string wakeWord = "benson", bool needsName = false, int? msAfterCommand = null, bool startsOnWords = true)
    {
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var writtenAt = new int[words.Length];
        for (int i = 0, at = firstWordMs; i < words.Length; i++)
        {
            writtenAt[i] = at;
            at += wordMs + (gapsMs is not null && i < gapsMs.Count ? Math.Max(gapsMs[i], 0) : 0);
        }
        int? began = startsOnWords ? null : 0;
        // A pause that was taken for the end, and the words that were heard by then.
        (int Since, int Heard)? waiting = null;
        int now = 0;
        while (now <= 20_000)
        {
            int heard = writtenAt.Count(at => at <= now);
            string partial = string.Join(' ', words.Take(heard));
            bool hasPaused = heard > 0 && now - writtenAt[heard - 1] >= VoiceHoldPolicy.EndOfSpeechMs;
            bool hasEnded = hasPaused && heard == words.Length;
            if (began is not { } start)
            {
                if (VoiceHoldPolicy.ShouldStartHold(partial, msAfterCommand, wakeWord, needsName)) began = now;
                else if (words.Length == 0 || hasEnded) return new(text, IsRedirected: false, HeldMs: 0);
                else now += 100;
                continue;
            }
            int heldMs = now - start;
            if (waiting is { } pause)
            {
                if (heard > pause.Heard && VoiceHoldPolicy.ContinuesAfterPause(heldMs)) waiting = null;
                else if (now - pause.Since >= VoiceHoldPolicy.SteeringGraceMs) return new(text, hasEnded, heldMs, IsCutOff: !hasEnded);
                else
                {
                    now += 100;
                    continue;
                }
            }
            bool isOver = hasPaused || (words.Length == 0 && heldMs >= VoiceHoldPolicy.NoWordsReleaseMs);
            switch (VoiceHoldPolicy.Decide(partial, heldMs, isOver, wakeWord, needsName).Step)
            {
                case VoiceHoldStep.Release: return new(text, IsRedirected: false, heldMs, IsCutOff: heard < words.Length);
                case VoiceHoldStep.Redirect when hasEnded: return new(text, IsRedirected: true, heldMs + VoiceHoldPolicy.SteeringGraceMs);
                case VoiceHoldStep.Redirect: waiting = (now, heard); break;
                default: now += 100; break;
            }
        }
        return new(text, IsRedirected: false, now - (began ?? now));
    }

    /// <param name="FalseRedirects">Speech that was not meant for Benson and was read as a correction.</param>
    /// <param name="OthersP50Ms">How long that speech held new steps.</param>
    /// <param name="CommandsP50Ms">How long new instructions held them, with the longest wait for their text.</param>
    /// <param name="CommandsCutOff">Instructions whose hold let go before they were over.</param>
    /// <param name="NoiseHolds">How many sounds that are no request held new steps, see <see cref="NoiseAfterCommands"/>.</param>
    public sealed record HoldReport(
        IReadOnlyList<string> FalseRedirects, int OthersP50Ms, int OthersMaxMs, int OthersCount,
        int CommandsP50Ms, int CommandsMaxMs, int CommandRedirects, IReadOnlyList<string> CommandsCutOff, int CommandCount,
        int NoiseHolds, int NoiseCount, int NoiseTotalMs, int NoiseMaxMs)
    {
        public string Summary =>
            $"voice hold: {FalseRedirects.Count}/{OthersCount} false redirects on speech not meant for Benson, held p50 {OthersP50Ms} ms, max {OthersMaxMs} ms; " +
            $"mid-task commands held p50 {CommandsP50Ms} ms, max {CommandsMaxMs} ms ({CommandRedirects}/{CommandCount} re-planned, {CommandsCutOff.Count} let go mid-sentence); " +
            $"noise and command tails held {NoiseHolds}/{NoiseCount}, {NoiseTotalMs} ms in all, max {NoiseMaxMs} ms";
    }

    /// <summary>
    /// After each command of the corpus: noise without words, its last word heard again, a "please" or "thanks", and noise later
    /// in the task.
    /// </summary>
    public static IEnumerable<(string Text, int MsAfterCommand)> NoiseAfterCommands(Corpus corpus) =>
        corpus.Utterances.SelectMany(u => new[]
        {
            (string.Empty, 80),
            (u.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty, 150),
            ("please", 250),
            ("thanks", 400),
            (string.Empty, 2_500)
        });

    public static HoldReport ReportHolds(Corpus corpus, bool startsOnWords = true)
    {
        var others = corpus.SideConversation.Concat(corpus.WakeNegatives.Select(n => n.Text))
            .Select(text => ReplayVoiceHold(text, wakeWord: corpus.WakeWord, startsOnWords: startsOnWords)).ToList();
        var commands = corpus.Utterances
            .Select(u => ReplayVoiceHold(u.Text, u.GapsMs, wakeWord: corpus.WakeWord, startsOnWords: startsOnWords)).ToList();
        var noise = NoiseAfterCommands(corpus)
            .Select(n => ReplayVoiceHold(n.Text, wakeWord: corpus.WakeWord, msAfterCommand: n.MsAfterCommand, startsOnWords: startsOnWords).HeldMs).ToList();
        static List<int> Sorted(IEnumerable<HoldOutcome> holds) => [.. holds.Select(h => h.HeldMs).Order()];
        var othersMs = Sorted(others);
        var commandsMs = Sorted(commands);
        return new HoldReport(
            [.. others.Where(h => h.IsRedirected).Select(h => h.Text)], Percentile(othersMs, 0.5), othersMs.LastOrDefault(), others.Count,
            Percentile(commandsMs, 0.5), commandsMs.LastOrDefault(), commands.Count(h => h.IsRedirected),
            [.. commands.Where(h => h.IsCutOff).Select(h => h.Text)], commands.Count,
            noise.Count(ms => ms > 0), noise.Count, noise.Sum(), noise.DefaultIfEmpty().Max());
    }
}
