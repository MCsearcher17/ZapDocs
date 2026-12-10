namespace ZapDocs.Converters.Word;

/// <summary>One-shot timer that runs a callback when an operation takes too long. Dispose when the operation ends.</summary>
internal sealed class Watchdog : IDisposable
{
    private readonly object _gate = new();
    private readonly Timer _timer;
    private readonly Action _onTimeout;
    private bool _disposed;
    private volatile bool _fired;

    public Watchdog(Action onTimeout, TimeSpan timeout)
    {
        _onTimeout = onTimeout;
        _timer = new Timer(OnTick, null, timeout, Timeout.InfiniteTimeSpan);
    }

    /// <summary>True when the timeout elapsed before <see cref="Dispose"/> was called.</summary>
    public bool Fired => _fired;

    private void OnTick(object? state)
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _fired = true;
        }

        try { _onTimeout(); }
        catch { /* never throw from a timer callback */ }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
        _timer.Dispose();
    }
}
