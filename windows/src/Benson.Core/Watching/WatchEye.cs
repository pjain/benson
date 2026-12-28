namespace Benson.Core.Watching;

/// <summary>
/// Decides when a look at a window is worth a question to the AI, which costs money: when something is new and stands still.
/// What goes on changing at the same places and never means anything (a clock, an advert, a log that runs) is asked about ever
/// more rarely, until it comes to rest. Times are in milliseconds.
/// </summary>
public sealed class WatchEye
{
    private const int Still = 700;
    /// <summary>The first question does not wait any longer for a window that never stands still.</summary>
    private const int First = 3_000;
    /// <summary>Between an answer and the next question.</summary>
    private const int ShortestGap = 2_000;
    /// <summary>What never stands still is asked about all the same, at first after this and then with growing gaps.</summary>
    private const int Restless = 6_000;
    /// <summary>
    /// Where changes have meant nothing before, the window has to rest for longer, and every time that means nothing again for
    /// twice as long. So the end of something is seen soon after it, measured by the breaks it has made on the way.
    /// </summary>
    private const int Rest = 4_000;
    private const int Longest = 300_000;
    /// <summary>The same picture once more. The AI can be wrong, and nothing may move again before somebody does something.</summary>
    private const int SecondLook = 15_000;
    private const int MostJudged = 6;

    private enum Reason { First, Elsewhere, AtRest, Moving, Again }

    /// <summary>What the AI has seen and what meant nothing, the last one last.</summary>
    private readonly List<Glimpse> _judged = [];
    private Glimpse? _last;
    /// <summary>When anything moved, and when something moved where changes may mean something.</summary>
    private long _movedAt, _newsMovedAt;
    /// <summary>Since when it has looked like nothing the AI has seen.</summary>
    private long? _newSince;
    private long? _answeredAt;
    private Reason _reason = Reason.First;
    /// <summary>How often each place has changed without meaning anything, and the ones that have changed since the AI saw it.</summary>
    private int[] _meaningless = [];
    private HashSet<int> _strayed = [];
    private int _restFor = Rest, _gap = Restless;
    private (Glimpse Picture, long At)? _again;

    private bool IsDull(int place) => _meaningless[place] >= 2;

    private void CountStrayed()
    {
        foreach (int place in _strayed) _meaningless[place]++;
        _strayed.Clear();
    }

    /// <summary>To be told every look. True when the AI should be asked about this one.</summary>
    public bool IsWorthAsking(Glimpse now, long time)
    {
        var moved = _last is null ? null : now.ChangesSince(_last);
        if (moved is null) (_meaningless, _strayed) = (new int[now.Places], []);
        if (moved is not { Count: 0 }) _movedAt = time;
        if (moved is null || !moved.All(IsDull)) _newsMovedAt = time;
        if (moved is not null) _strayed.UnionWith(moved);
        _last = now;
        if (!_judged.Exists(now.IsLike)) _newSince ??= time;
        else if (_newSince is not null)
        {
            // It went and came back by itself: a blinking cursor, an advert that goes round.
            CountStrayed();
            _newSince = null;
        }

        if (time - _answeredAt < ShortestGap) return false;
        if (_newSince is not { } since)
            return _again is { } again && now.IsLike(again.Picture) && time >= again.At && time - _newsMovedAt >= Still && Asks(Reason.Again);
        if (_judged.Count == 0) return (time - _newsMovedAt >= Still || time - since >= First) && Asks(Reason.First);
        if (time - _newsMovedAt >= Still && now.ChangesSince(_judged[^1])?.All(IsDull) != true) return Asks(Reason.Elsewhere);
        if (time - _movedAt >= _restFor) return Asks(Reason.AtRest);
        return time - Math.Max(since, _answeredAt ?? 0) >= _gap && Asks(Reason.Moving);
    }

    private bool Asks(Reason why)
    {
        _reason = why;
        return true;
    }

    /// <summary>The AI has seen this picture: it has not happened yet.</summary>
    public void MeantNothing(Glimpse picture, long time)
    {
        if (_judged.Count > 0)
        {
            if (picture.ChangesSince(_judged[^1]) is { } changes) _strayed.UnionWith(changes);
            CountStrayed();
        }
        _strayed.Clear();
        _judged.Add(picture);
        if (_judged.Count > MostJudged) _judged.RemoveAt(0);
        _answeredAt = time;
        _newSince = null;
        _again = _reason is Reason.First or Reason.Elsewhere ? (picture, time + SecondLook) : null;
        if (_reason == Reason.AtRest) _restFor = Math.Min(_restFor * 2, Longest);
        if (_reason == Reason.Moving) _gap = Math.Min(_gap * 2, Longest);
    }

    /// <summary>The question did not get through. It is asked again after a while.</summary>
    public void GotNoAnswer(long time) => _answeredAt = time;

    /// <summary>How long until the next look. Often while something new goes on, and rarely in a window where nothing has for long.</summary>
    public int Pause(long time) => _last is null ? 350 : (time - _newsMovedAt) switch
    {
        < 2_000 => 350,
        < 120_000 => 700,
        < 900_000 => 2_000,
        _ => 4_000
    };
}
