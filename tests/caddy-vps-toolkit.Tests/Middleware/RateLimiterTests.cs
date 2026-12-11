#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Linq;
using System.Threading.Tasks;
using CaddyVpsToolkit.Middleware;
using FluentAssertions;
using Xunit;

namespace CaddyVpsToolkit.Tests.Middleware
{
    /// <summary>
    /// Manually advanced clock. Both wall-clock and monotonic readings move only when <see cref="Advance"/> is called.
    /// </summary>
    internal sealed class ManualTimeProvider : TimeProvider
    {
        private static readonly DateTimeOffset Origin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private long _elapsedTicks;

        public void Advance(TimeSpan delta)
        {
            _elapsedTicks += delta.Ticks;
        }

        public override DateTimeOffset GetUtcNow() => Origin + TimeSpan.FromTicks(_elapsedTicks);

        public override long GetTimestamp() => _elapsedTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    [Trait("Category", "Unit")]
    public class RateLimiterTests
    {
        // ---------------------------------------------------------------- token bucket

        [Fact]
        public async Task TokenBucket_NewKey_AllowsExactlyCapacityThenDenies()
        {
            var clock = new ManualTimeProvider();
            var limiter = new TokenBucketRateLimiter(capacity: 3, refillRatePerSecond: 1, clock);

            var results = new bool[5];
            for (int i = 0; i < results.Length; i++)
            {
                results[i] = await limiter.AllowAsync("k");
            }

            results.Should().Equal(true, true, true, false, false);
        }

        [Fact]
        public async Task TokenBucket_AfterOneRefillInterval_ExactlyOnePermitAvailable()
        {
            // refill 4/s => one token every 0.25 s
            var clock = new ManualTimeProvider();
            var limiter = new TokenBucketRateLimiter(capacity: 2, refillRatePerSecond: 4, clock);
            (await limiter.AllowAsync("k")).Should().BeTrue();
            (await limiter.AllowAsync("k")).Should().BeTrue();
            (await limiter.AllowAsync("k")).Should().BeFalse();

            clock.Advance(TimeSpan.FromSeconds(0.25));

            (await limiter.AllowAsync("k")).Should().BeTrue();
            (await limiter.AllowAsync("k")).Should().BeFalse();
        }

        [Fact]
        public async Task TokenBucket_LongIdle_TokensNeverExceedCapacity()
        {
            var clock = new ManualTimeProvider();
            var limiter = new TokenBucketRateLimiter(capacity: 3, refillRatePerSecond: 10, clock);
            (await limiter.AllowAsync("k")).Should().BeTrue();

            clock.Advance(TimeSpan.FromHours(1));

            var results = new bool[4];
            for (int i = 0; i < results.Length; i++)
            {
                results[i] = await limiter.AllowAsync("k");
            }

            results.Should().Equal(true, true, true, false);
        }

        [Fact]
        public async Task TokenBucket_KeysAreIsolated()
        {
            var clock = new ManualTimeProvider();
            var limiter = new TokenBucketRateLimiter(capacity: 1, refillRatePerSecond: 0, clock);
            (await limiter.AllowAsync("a")).Should().BeTrue();
            (await limiter.AllowAsync("a")).Should().BeFalse();

            (await limiter.AllowAsync("b")).Should().BeTrue();
        }

        [Fact]
        public async Task TokenBucket_FractionalRefill_AccumulatesAcrossCalls()
        {
            // refill 2/s => 0.2 tokens per 100 ms; denied calls must not discard the partial refill
            var clock = new ManualTimeProvider();
            var limiter = new TokenBucketRateLimiter(capacity: 1, refillRatePerSecond: 2, clock);
            (await limiter.AllowAsync("k")).Should().BeTrue();

            for (int i = 0; i < 4; i++)
            {
                clock.Advance(TimeSpan.FromMilliseconds(100));
                (await limiter.AllowAsync("k")).Should().BeFalse($"only {(i + 1) * 0.2:0.0} tokens accumulated");
            }

            clock.Advance(TimeSpan.FromMilliseconds(100));
            (await limiter.AllowAsync("k")).Should().BeTrue();
        }

        [Fact]
        public async Task TokenBucket_ZeroRefill_NeverRefills()
        {
            var clock = new ManualTimeProvider();
            var limiter = new TokenBucketRateLimiter(capacity: 2, refillRatePerSecond: 0, clock);
            (await limiter.AllowAsync("k")).Should().BeTrue();
            (await limiter.AllowAsync("k")).Should().BeTrue();

            clock.Advance(TimeSpan.FromHours(24));

            (await limiter.AllowAsync("k")).Should().BeFalse();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task TokenBucket_NullOrEmptyKey_Throws(string? key)
        {
            var limiter = new TokenBucketRateLimiter(capacity: 1, refillRatePerSecond: 1, new ManualTimeProvider());

            Func<Task> act = () => limiter.AllowAsync(key!);

            await act.Should().ThrowAsync<ArgumentException>();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void TokenBucket_NonPositiveCapacity_Throws(int capacity)
        {
            Action act = () => new TokenBucketRateLimiter(capacity, refillRatePerSecond: 1);

            act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("capacity");
        }

        [Fact]
        public void TokenBucket_NegativeRefillRate_Throws()
        {
            Action act = () => new TokenBucketRateLimiter(capacity: 1, refillRatePerSecond: -1);

            act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("refillRatePerSecond");
        }

        [Fact]
        public async Task TokenBucket_ZeroRefill_DrainedKeyIsNotEvicted()
        {
            // With no refill a drained bucket never becomes full; evicting it would hand the key a fresh allowance.
            var clock = new ManualTimeProvider();
            var limiter = new TokenBucketRateLimiter(capacity: 1, refillRatePerSecond: 0, clock);
            (await limiter.AllowAsync("drained")).Should().BeTrue();
            limiter.TrackedKeyCount.Should().Be(1);

            clock.Advance(TimeSpan.FromSeconds(61));
            (await limiter.AllowAsync("other")).Should().BeTrue();

            limiter.TrackedKeyCount.Should().Be(2);
            (await limiter.AllowAsync("drained")).Should().BeFalse();
        }

        [Fact]
        public async Task TokenBucket_IdleKeysWithRefill_AreEvictedAfterSweep()
        {
            // capacity 2 at 1/s => full after 2 s idle; by 61 s all three keys are full and removable
            var clock = new ManualTimeProvider();
            var limiter = new TokenBucketRateLimiter(capacity: 2, refillRatePerSecond: 1, clock);
            await limiter.AllowAsync("a");
            await limiter.AllowAsync("b");
            await limiter.AllowAsync("c");
            limiter.TrackedKeyCount.Should().Be(3);

            clock.Advance(TimeSpan.FromSeconds(61));
            (await limiter.AllowAsync("d")).Should().BeTrue();

            limiter.TrackedKeyCount.Should().Be(1);
        }

        [Fact]
        public async Task TokenBucket_ConcurrentRequestsOnOneKey_AdmitExactlyCapacity()
        {
            var limiter = new TokenBucketRateLimiter(capacity: 10, refillRatePerSecond: 1, new ManualTimeProvider());

            var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => limiter.AllowAsync("k"))));

            results.Count(allowed => allowed).Should().Be(10);
        }

        // ---------------------------------------------------------------- fixed window

        [Fact]
        public async Task FixedWindow_AllowsExactlyMaxRequestsPerWindow()
        {
            var clock = new ManualTimeProvider();
            var limiter = new FixedWindowRateLimiter(maxRequests: 3, windowSeconds: 10, clock);

            var results = new bool[5];
            for (int i = 0; i < results.Length; i++)
            {
                results[i] = await limiter.AllowAsync("k");
            }

            results.Should().Equal(true, true, true, false, false);
        }

        [Fact]
        public async Task FixedWindow_CounterResets_WhenWindowElapses()
        {
            var clock = new ManualTimeProvider();
            var limiter = new FixedWindowRateLimiter(maxRequests: 3, windowSeconds: 10, clock);
            for (int i = 0; i < 3; i++)
            {
                await limiter.AllowAsync("k");
            }
            (await limiter.AllowAsync("k")).Should().BeFalse();

            clock.Advance(TimeSpan.FromSeconds(10));

            var results = new bool[4];
            for (int i = 0; i < results.Length; i++)
            {
                results[i] = await limiter.AllowAsync("k");
            }
            results.Should().Equal(true, true, true, false);
        }

        [Fact]
        public async Task FixedWindow_RequestAtBoundary_StartsNewWindow_RequestBeforeDoesNot()
        {
            var clock = new ManualTimeProvider();
            var limiter = new FixedWindowRateLimiter(maxRequests: 1, windowSeconds: 10, clock);
            (await limiter.AllowAsync("k")).Should().BeTrue();

            clock.Advance(TimeSpan.FromSeconds(9.999));
            (await limiter.AllowAsync("k")).Should().BeFalse("window started 9.999 s ago, still open");

            clock.Advance(TimeSpan.FromMilliseconds(1));
            (await limiter.AllowAsync("k")).Should().BeTrue("exactly windowSeconds after the window start");
        }

        [Fact]
        public async Task FixedWindow_KeysAreIsolated()
        {
            var clock = new ManualTimeProvider();
            var limiter = new FixedWindowRateLimiter(maxRequests: 1, windowSeconds: 10, clock);
            (await limiter.AllowAsync("a")).Should().BeTrue();
            (await limiter.AllowAsync("a")).Should().BeFalse();

            (await limiter.AllowAsync("b")).Should().BeTrue();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task FixedWindow_NullOrEmptyKey_Throws(string? key)
        {
            var limiter = new FixedWindowRateLimiter(maxRequests: 1, windowSeconds: 10, new ManualTimeProvider());

            Func<Task> act = () => limiter.AllowAsync(key!);

            await act.Should().ThrowAsync<ArgumentException>();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void FixedWindow_NonPositiveMaxRequests_Throws(int maxRequests)
        {
            Action act = () => new FixedWindowRateLimiter(maxRequests, windowSeconds: 10);

            act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("maxRequests");
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void FixedWindow_NonPositiveWindowSeconds_Throws(int windowSeconds)
        {
            Action act = () => new FixedWindowRateLimiter(maxRequests: 1, windowSeconds);

            act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("windowSeconds");
        }

        [Fact]
        public async Task FixedWindow_ExpiredKeysAreEvicted_AfterSweep()
        {
            var clock = new ManualTimeProvider();
            var limiter = new FixedWindowRateLimiter(maxRequests: 1, windowSeconds: 10, clock);
            await limiter.AllowAsync("a");
            await limiter.AllowAsync("b");
            limiter.TrackedKeyCount.Should().Be(2);

            clock.Advance(TimeSpan.FromSeconds(61));
            (await limiter.AllowAsync("c")).Should().BeTrue();

            limiter.TrackedKeyCount.Should().Be(1);
        }

        [Fact]
        public async Task FixedWindow_ConcurrentRequestsOnOneKey_AdmitExactlyMax()
        {
            var limiter = new FixedWindowRateLimiter(maxRequests: 10, windowSeconds: 60, new ManualTimeProvider());

            var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => limiter.AllowAsync("k"))));

            results.Count(allowed => allowed).Should().Be(10);
        }
    }
}
