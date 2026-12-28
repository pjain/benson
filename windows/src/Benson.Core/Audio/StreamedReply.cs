namespace Benson.Core.Audio;

/// <summary>
/// What to say of a reply that is still being written: each sentence once, as soon as it is complete, and no more of a
/// reply that somebody silenced. Its owner guards it with a lock.
/// </summary>
public sealed class StreamedReply
{
    private readonly StreamingSentenceChunker _sentences = new();
    private string _soFar = string.Empty;
    private string? _silenced;
    private int _said;

    public bool IsBeingWritten { get; private set; }

    /// <summary>The rest of a silenced reply is not said either. The next reply is.</summary>
    public bool WasSilenced(string text)
    {
        if (_silenced is null) return false;
        if (text.StartsWith(_silenced, StringComparison.Ordinal)) return true;
        _silenced = null;
        return false;
    }

    public void Begin()
    {
        End();
        IsBeingWritten = true;
    }

    /// <summary>The sentences that were not complete the last time.</summary>
    public IReadOnlyList<string> Grow(string soFar)
    {
        if (!IsBeingWritten) return [];
        _soFar = soFar.TrimEnd();
        return Sayable(_sentences.Feed(_soFar));
    }

    /// <summary>The reply is final: the rest of it. Null when nothing of it was said yet, so that it is said from the start.</summary>
    public IReadOnlyList<string>? Finish(string text)
    {
        bool wasSilenced = WasSilenced(text);
        _silenced = null;
        if (wasSilenced) return [];
        if (!IsBeingWritten) return null;
        IsBeingWritten = false;
        return Sayable(_sentences.Finish(text.TrimEnd()).SelectMany(StreamingSentenceChunker.SplitSentences));
    }

    /// <summary>Somebody spoke over it.</summary>
    public void Silence()
    {
        if (IsBeingWritten) _silenced = _soFar;
        End();
    }

    /// <summary>Nothing more of it is said, unless it is written again.</summary>
    public void End()
    {
        IsBeingWritten = false;
        _soFar = string.Empty;
        _said = 0;
        _sentences.Reset();
    }

    /// <summary>Another reply takes its place.</summary>
    public void Forget()
    {
        End();
        _silenced = null;
    }

    private List<string> Sayable(IEnumerable<string> sentences)
    {
        var sayable = new List<string>();
        foreach (string sentence in sentences)
        {
            if (_said >= StreamingSentenceChunker.MaxSpokenCharsPerReply) break;
            string clean = DarianTextSanitizer.SanitizeForSpeech(sentence);
            if (clean.Length == 0) continue;
            sayable.Add(clean);
            _said += clean.Length;
        }
        return sayable;
    }
}
