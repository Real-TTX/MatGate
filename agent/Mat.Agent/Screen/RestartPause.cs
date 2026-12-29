namespace Matgate.Agent.Screen;

// How long to wait before the next stream: each one may be a question at the Mac, and a session tries again twice a second.
internal sealed class RestartPause
{
    private static readonly int[] Seconds = [1, 10, 60];
    private readonly object _gate = new();
    private int _short;
    private long _until;

    // A stream ended by itself after `ran` milliseconds (0: it never started).
    public void Ended(long ran, long now)
    {
        lock (_gate)
        {
            _short = ran >= 60_000 ? 0 : _short;
            _until = now + (Seconds[Math.Min(_short, Seconds.Length - 1)] * 1000L);
            _short++;
        }
    }

    public long Left(long now)
    {
        lock (_gate)
        {
            if (now - _until > 120_000)
            {
                _short = 0;
            }

            return Math.Max(0, _until - now);
        }
    }
}
