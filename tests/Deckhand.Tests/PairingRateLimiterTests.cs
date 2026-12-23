using Deckhand.Core.Pairing;

namespace Deckhand.Tests;

public sealed class PairingRateLimiterTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly PairingRateLimiter _limiter;

    public PairingRateLimiterTests()
    {
        _limiter = new PairingRateLimiter(_time);
    }

    [Fact]
    public void TryAcquire_BlocksSixthAttemptFromSameSource_AndRecoversAfterWindow()
    {
        for (var i = 0; i < PairingRateLimiter.PerSourceLimit; i++)
        {
            Assert.True(_limiter.TryAcquire("192.168.1.10", out var retryAfter));
            Assert.Equal(TimeSpan.Zero, retryAfter);
        }

        Assert.False(_limiter.TryAcquire("192.168.1.10", out var blockedRetryAfter));
        Assert.Equal(PairingRateLimiter.Window, blockedRetryAfter);

        // Other sources are not blocked by this source's limit.
        Assert.True(_limiter.TryAcquire("192.168.1.11", out _));

        _time.Advance(PairingRateLimiter.Window - TimeSpan.FromSeconds(1));
        Assert.False(_limiter.TryAcquire("192.168.1.10", out var almostRetryAfter));
        Assert.Equal(TimeSpan.FromSeconds(1), almostRetryAfter);

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(_limiter.TryAcquire("192.168.1.10", out _));
    }

    [Fact]
    public void TryAcquire_EnforcesGlobalLimitAcrossSources()
    {
        var sources = 4;
        Assert.Equal(PairingRateLimiter.GlobalLimit, sources * PairingRateLimiter.PerSourceLimit);

        for (var sourceIndex = 0; sourceIndex < sources; sourceIndex++)
        {
            var source = $"10.0.0.{sourceIndex + 1}";
            for (var attempt = 0; attempt < PairingRateLimiter.PerSourceLimit; attempt++)
            {
                Assert.True(_limiter.TryAcquire(source, out _));
            }
        }

        Assert.False(_limiter.TryAcquire("10.0.0.99", out var retryAfter));
        Assert.Equal(PairingRateLimiter.Window, retryAfter);

        _time.Advance(PairingRateLimiter.Window);
        Assert.True(_limiter.TryAcquire("10.0.0.99", out _));
    }

    [Fact]
    public void TryAcquire_DoesNotCountRejectedAttempts()
    {
        for (var i = 0; i < PairingRateLimiter.PerSourceLimit; i++)
        {
            Assert.True(_limiter.TryAcquire("192.168.1.10", out _));
        }

        for (var i = 0; i < 10; i++)
        {
            Assert.False(_limiter.TryAcquire("192.168.1.10", out _));
        }

        _time.Advance(PairingRateLimiter.Window);
        Assert.True(_limiter.TryAcquire("192.168.1.10", out _));
    }
}
