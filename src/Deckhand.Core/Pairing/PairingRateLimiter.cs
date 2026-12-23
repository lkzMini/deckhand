namespace Deckhand.Core.Pairing;

/// <summary>
/// Sliding-window rate limiter for pairing attempts, enforced per source address and globally.
/// </summary>
public sealed class PairingRateLimiter
{
    public const int PerSourceLimit = 5;
    public const int GlobalLimit = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Queue<DateTimeOffset>> _bySource = new(StringComparer.Ordinal);
    private readonly Queue<DateTimeOffset> _global = new();

    public PairingRateLimiter(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>
    /// Records an attempt when allowed. Returns false with <paramref name="retryAfter"/> when limited.
    /// </summary>
    public bool TryAcquire(string source, out TimeSpan retryAfter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            Prune(_global, now);
            if (!_bySource.TryGetValue(source, out var attempts))
            {
                attempts = new Queue<DateTimeOffset>();
                _bySource[source] = attempts;
            }

            Prune(attempts, now);

            if (attempts.Count >= PerSourceLimit)
            {
                retryAfter = RetryAfter(attempts.Peek(), now);
                return false;
            }

            if (_global.Count >= GlobalLimit)
            {
                retryAfter = RetryAfter(_global.Peek(), now);
                return false;
            }

            attempts.Enqueue(now);
            _global.Enqueue(now);
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    private static void Prune(Queue<DateTimeOffset> timestamps, DateTimeOffset now)
    {
        while (timestamps.Count > 0 && now - timestamps.Peek() >= Window)
        {
            timestamps.Dequeue();
        }
    }

    private static TimeSpan RetryAfter(DateTimeOffset oldest, DateTimeOffset now)
    {
        var remaining = oldest + Window - now;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(1);
    }
}
