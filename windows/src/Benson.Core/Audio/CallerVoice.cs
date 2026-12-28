using Benson.Core.Abstractions;

namespace Benson.Core.Audio;

/// <summary>
/// The voice that called Benson, known from the commands taken since. There is nothing to set up, and it is kept in memory
/// only. From across the room a person is much quieter, but the voice is the same one, so it decides where loudness alone
/// (<see cref="SpeechLoudness"/>) would leave the user out, or let in somebody who sits as close.
/// </summary>
public sealed class CallerVoice
{
    /// <summary>
    /// From here on it is the same person, however quiet. With 36 people in real meetings, two seconds of speech and three
    /// commands to compare with, that holds for all of them close by and for 97 of 100 across the room; for others, 6 to 12.
    /// </summary>
    public const float Same = 0.25f;
    /// <summary>
    /// Below this it is somebody else, however loud: 5 to 6 of 10 others, and nobody who had called that day. In between, the
    /// loudness decides.
    /// </summary>
    public const float Other = 0.10f;
    /// <summary>
    /// With less speech, a person's own voice can look like somebody else's: with 1.0 to 1.5 seconds 3 to 4 of 1000 close by do,
    /// and 2 to 6 of 100 across the room. That is few enough while others are around, of whom 6 to 7 of 10 are told by it.
    /// </summary>
    public const double OtherNeedsSeconds = 1.5;
    /// <summary>
    /// With two seconds of speech and three commands to compare with, this is the limit: 84 to 87 of 100 others are below it,
    /// nobody close by who had called that day, and 3 of 100 across the room (the loudness would leave those out anyway).
    /// </summary>
    public const float OtherWhenSure = 0.20f;
    public const double SureNeedsSeconds = 2.0;
    public const int SureNeedsCommands = 3;
    /// <summary>With less speech than this a voice cannot be told from another.</summary>
    public const double NeededSeconds = 1.0;
    /// <summary>
    /// What little speech can still show is that a voice is the caller's (<see cref="Same"/>): with half a second that holds
    /// for 88 to 94 of 100 of their own words close by, 47 to 61 across the room, and 2 to 3 of 100 words of others.
    /// </summary>
    public const double ShortestSeconds = 0.45;
    private const int Kept = 5;

    private readonly List<float[]> _calls = [];

    public bool IsKnown => _calls.Count > 0;

    /// <summary>How like the caller's voice this one is, from -1 to 1. Null when there is nothing to compare.</summary>
    public float? Likeness(Heard? heard)
    {
        if (heard?.Voice is not { } voice || _calls.Count == 0 || _calls[0].Length != voice.Length) return null;
        var sum = new float[voice.Length];
        foreach (var call in _calls)
            for (int i = 0; i < sum.Length; i++) sum[i] += call[i];
        double dot = 0, a = 0, b = 0;
        for (int i = 0; i < sum.Length; i++) { dot += sum[i] * (double)voice[i]; a += sum[i] * (double)sum[i]; b += voice[i] * (double)voice[i]; }
        return a <= 0 || b <= 0 ? null : (float)(dot / Math.Sqrt(a * b));
    }

    /// <summary>A command was taken. Somebody else who calls Benson by name is the caller from then on.</summary>
    public void Took(Heard? heard, bool called)
    {
        if (heard is not { IsEnough: true, Voice: var voice }) return;
        double norm = Math.Sqrt(voice.Sum(v => (double)v * v));
        if (!(norm > 1e-6)) return;
        float? likeness = Likeness(heard);
        if (likeness < Same)
        {
            // Only a call by name changes whose voice it is.
            if (!called) return;
            _calls.Clear();
        }
        _calls.Add([.. voice.Select(v => (float)(v / norm))]);
        if (_calls.Count > Kept) _calls.RemoveAt(0);
    }

    public void Forget() => _calls.Clear();

    /// <summary>The voice is known, and it is the one that called.</summary>
    public bool IsTheCaller(Heard? heard) => heard is { IsEnough: true } && Likeness(heard) >= Same;

    /// <param name="heard">Null when there is no voice model, or too little was said. Then the loudness alone decides.</param>
    public SpeechLoudness.Speaker WhoSpoke(SpeechLoudness.Speaker byLoudness, Heard? heard, bool othersAround = false) => (heard is { IsEnough: true } ? Likeness(heard) : null) switch
    {
        >= Same => SpeechLoudness.Speaker.User,
        < Other when heard!.Seconds >= (othersAround ? NeededSeconds : OtherNeedsSeconds) => SpeechLoudness.Speaker.SomebodyElse,
        < OtherWhenSure when heard!.Seconds >= SureNeedsSeconds && _calls.Count >= SureNeedsCommands => SpeechLoudness.Speaker.SomebodyElse,
        _ => byLoudness,
    };

    /// <summary>
    /// The same for words without Benson's name, once somebody else was heard. What follows theirs and cannot be told by the
    /// voice is theirs too: with others talking, the user says the name when in doubt. A person's own next words are more than
    /// 3 dB louder in 14 to 21 of 100 cases, more than 8 dB in 2 to 4 (4148 pauses in real meetings), so only a voice that much
    /// louder is another one, if it is as loud as the user as well.
    /// </summary>
    /// <param name="loudness">Of these words.</param>
    /// <param name="began">When these words began.</param>
    /// <param name="others">What was left out last, unless the user was heard since.</param>
    /// <param name="othersLastHeard">When anybody else was heard at all.</param>
    /// <param name="isAnswer">Benson has asked something. Answers are short, and come from whoever was asked.</param>
    public SpeechLoudness.Speaker WhoSpoke(SpeechLoudness.Speaker byLoudness, Heard? heard, float loudness, double began,
        OthersHeard? others, double? othersLastHeard, bool isAnswer)
    {
        if (isAnswer) return WhoSpoke(byLoudness, heard);
        var who = WhoSpoke(byLoudness, heard, othersAround: began - othersLastHeard <= OthersHeard.AroundSeconds);
        if (others is null || Likeness(heard) >= Same) return who;
        bool goesOn = who switch
        {
            SpeechLoudness.Speaker.SomebodyElse => true,
            SpeechLoudness.Speaker.Maybe => others.GoOn(loudness, began, louderBy: IsKnown ? float.PositiveInfinity : SpeechLoudness.MaybeDb),
            // With no voice to compare with, longer sentences of the user could not be told either.
            _ => IsKnown && others.GoOn(loudness, began, louderBy: SpeechLoudness.SomebodyElseDb),
        };
        return goesOn ? SpeechLoudness.Speaker.SomebodyElse : who;
    }

    /// <summary>
    /// What the voice in front said, without the pauses and without anybody quieter behind it. Empty when that is too little
    /// to know a voice by.
    /// </summary>
    public static short[] Speech(ReadOnlySpan<short> samples, double atLeast = NeededSeconds)
    {
        const int frame = SpeechLoudness.Frame, around = 5;
        float loudness = SpeechLoudness.Of(samples);
        if (loudness <= SpeechLoudness.Nothing) return [];
        double least = Math.Pow(10, (loudness - SpeechLoudness.PauseDb) / 10) * 32_768.0 * 32_768.0 * frame;
        int n = samples.Length / frame, keepUntil = -1;
        var kept = new List<short>(samples.Length);
        var loud = new bool[n];
        for (int i = 0; i < n; i++)
        {
            double sum = 0;
            foreach (short s in samples.Slice(i * frame, frame)) sum += (double)s * s;
            loud[i] = sum >= least;
        }
        for (int i = 0; i < n; i++)
        {
            // A soft sound next to a loud one belongs to the word.
            if (i + around < n && loud[i + around]) keepUntil = i + 2 * around;
            else if (i < around && loud[i]) keepUntil = i + around;
            if (i <= keepUntil) foreach (short s in samples.Slice(i * frame, frame)) kept.Add(s);
        }
        return kept.Count < atLeast * 16_000 ? [] : [.. kept];
    }

    /// <summary>The voice in this audio, or null when there is no model or too little speech. Takes about 30 ms.</summary>
    public static Heard? Hear(IVoiceModel? model, ReadOnlySpan<short> samples)
    {
        if (model is not { IsReady: true }) return null;
        var speech = Speech(samples, atLeast: ShortestSeconds);
        return speech.Length == 0 || model.VoiceOf(speech) is not { } voice ? null : new Heard(voice, speech.Length / 16_000.0);
    }

    /// <param name="Seconds">How much speech it is known from.</param>
    public sealed record Heard(float[] Voice, double Seconds)
    {
        /// <summary>Enough to go by. With less, it only counts right after others.</summary>
        public bool IsEnough => Seconds >= NeededSeconds;
    }
}
