using Benson.Core.Models;

namespace Benson.Core.State;

/// <summary>
/// The pointer belongs to the user. Benson takes it for a click and puts it back where it was. It stays where Benson left it
/// only while the next step needs it there, or when the user has moved it in the meantime.
/// </summary>
/// <param name="now">Where the pointer is. Null when that cannot be known: then it is never moved back.</param>
/// <param name="move">Puts it somewhere.</param>
public sealed class BorrowedPointer(Func<PointD?> now, Action<PointD> move)
{
    /// <summary>How long an app has to notice the click before the pointer goes. Nobody waits for this.</summary>
    public const int SettlesForMs = 60;

    private readonly object _lock = new();
    private PointD? _home;
    private PointD _left;
    private int _turn;

    /// <summary>Benson is about to move it. Still at the place where Benson left it, it goes back to the place before that.</summary>
    public void Take()
    {
        lock (_lock)
        {
            _turn++;
            var here = now();
            if (_home is null || !IsWhereItWasLeft(here)) _home = here;
        }
    }

    /// <summary>Benson has done its step at <paramref name="at"/>. The number is for <see cref="GiveBack"/>.</summary>
    public int Leave(PointD at)
    {
        lock (_lock)
        {
            _left = at;
            return _turn;
        }
    }

    /// <summary>Puts it back, unless Benson has taken it again or the user has it.</summary>
    public void GiveBack(int number)
    {
        lock (_lock)
        {
            if (number != _turn || _home is not { } home) return;
            _home = null;
            if (IsWhereItWasLeft(now())) move(home);
        }
    }

    /// <summary>Benson has done its step at <paramref name="at"/>. The pointer goes back a moment later, and nothing waits for that.</summary>
    public void GiveBackSoon(PointD at)
    {
        int number = Leave(at);
        _ = Task.Run(async () =>
        {
            await Task.Delay(SettlesForMs).ConfigureAwait(false);
            try { GiveBack(number); } catch { }
        });
    }

    private bool IsWhereItWasLeft(PointD? here) => here is { } point && point.DistanceTo(_left) < 2;
}
