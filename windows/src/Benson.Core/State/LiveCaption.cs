using Benson.Core.Security;

namespace Benson.Core.State;

/// <summary>
/// The user's words in the bar while they speak: agreed words, then a dimmed tail. Apart from <see cref="AppState"/>, so
/// that every few words redraw one line and nothing else.
/// </summary>
public sealed class LiveCaption
{
    private readonly object _lock = new();
    private (string Confirmed, string Uncertain) _words = (string.Empty, string.Empty);

    /// <summary>Raised on the thread that heard them.</summary>
    public event Action? Changed;

    public (string Confirmed, string Uncertain) Words { get { lock (_lock) return _words; } }
    public bool HasText => Words != (string.Empty, string.Empty);

    /// <summary>For screen readers.</summary>
    public string Spoken => $"Hearing: {string.Join(' ', new[] { Words.Confirmed, Words.Uncertain }.Where(w => w.Length > 0))}";

    public void Update(string confirmed, string uncertain)
    {
        var words = (confirmed.Length == 0 ? confirmed : PrivacyRedactor.RedactText(confirmed), uncertain.Length == 0 ? uncertain : PrivacyRedactor.RedactText(uncertain));
        lock (_lock)
        {
            if (_words == words) return;
            _words = words;
        }
        Changed?.Invoke();
    }

    public void Clear() => Update(string.Empty, string.Empty);

    /// <summary>The newest words that fit in the bar. What was said first goes first.</summary>
    public static (string Confirmed, string Uncertain) Fitting((string Confirmed, string Uncertain) words, Func<string, bool> fits)
    {
        var confirmed = words.Confirmed.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var uncertain = words.Uncertain.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        bool isCut = false;
        while (confirmed.Count + uncertain.Count > 1 && !fits((isCut ? "\u2026" : string.Empty) + string.Join(' ', confirmed.Concat(uncertain))))
        {
            isCut = true;
            (confirmed.Count > 0 ? confirmed : uncertain).RemoveAt(0);
        }
        if (isCut)
        {
            var first = confirmed.Count > 0 ? confirmed : uncertain;
            first[0] = "\u2026" + first[0];
        }
        return (string.Join(' ', confirmed), string.Join(' ', uncertain));
    }
}
