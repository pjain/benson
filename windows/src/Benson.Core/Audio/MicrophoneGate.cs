namespace Benson.Core.Audio;

/// <summary>
/// Closes the microphone while Benson speaks. Sentences come in while others end: whichever was decided last counts, in
/// whatever order the calls arrive, and nobody holds a lock while the listening part does its work.
/// </summary>
public sealed class MicrophoneGate
{
    private readonly object _lock = new();
    private bool _isClosed, _isBusy;
    private int _wanted, _done;

    /// <summary>Called where it is decided, under the lock of the one who decides.</summary>
    public void Want(bool closed)
    {
        lock (_lock)
        {
            _isClosed = closed;
            _wanted++;
        }
    }

    /// <summary>Does what was wanted last. Called without a lock.</summary>
    public void Apply(Action<bool>? close)
    {
        while (true)
        {
            bool closed;
            int wanted;
            lock (_lock)
            {
                // Whoever is at it does this one too.
                if (_isBusy || _done == _wanted) return;
                (_isBusy, closed, wanted) = (true, _isClosed, _wanted);
            }
            try { close?.Invoke(closed); } catch { }
            lock (_lock) (_isBusy, _done) = (false, wanted);
        }
    }
}
