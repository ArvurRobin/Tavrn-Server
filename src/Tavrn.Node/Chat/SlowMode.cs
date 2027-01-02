using Tavrn.Node.Accounts;

namespace Tavrn.Node.Chat;

/// <summary>
/// Remembers when people have last sent something in channels with slow mode. Only kept in memory: after a restart,
/// everyone can write at once, which does no harm.
/// </summary>
internal sealed class SlowMode
{
    private const int FirstCleanUp = 1024;

    private readonly Lock _lock = new();
    private readonly Dictionary<(AccountId Account, Place Place), DateTimeOffset> _freeAt = [];
    private int _nextCleanUp = FirstCleanUp;

    /// <summary>Returns how long someone still has to wait, or zero.</summary>
    public TimeSpan GetWait(AccountId account, Place place, DateTimeOffset now)
    {
        lock (_lock)
        {
            return _freeAt.TryGetValue((account, place), out DateTimeOffset freeAt) && freeAt > now
                ? freeAt - now
                : TimeSpan.Zero;
        }
    }

    /// <summary>Lets someone wait from now on.</summary>
    public void Note(AccountId account, Place place, TimeSpan pause, DateTimeOffset now)
    {
        lock (_lock)
        {
            _freeAt[(account, place)] = now + pause;
            if (_freeAt.Count < _nextCleanUp)
            {
                return;
            }

            foreach (((AccountId Account, Place Place) key, DateTimeOffset freeAt) in _freeAt)
            {
                if (freeAt <= now)
                {
                    _freeAt.Remove(key);
                }
            }

            // Only looks again once there are twice as many, so that this never happens with every message.
            _nextCleanUp = Math.Max(FirstCleanUp, _freeAt.Count * 2);
        }
    }
}
