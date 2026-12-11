#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CaddyVpsToolkit.Middleware
{
    /// <summary>
    /// Rate limiting implementation to prevent abuse of operations.
    /// Uses token bucket algorithm for flexible rate limiting with burst capacity.
    /// </summary>
    public interface IRateLimiter
    {
        Task<bool> AllowAsync(string key);
    }

    /// <summary>
    /// Token bucket rate limiter - allows burst traffic up to bucket size,
    /// then enforces per-second rate limit. Common in production systems.
    /// </summary>
    public sealed class TokenBucketRateLimiter : IRateLimiter
    {
        /// <summary>Minimum time between eviction sweeps of idle keys.</summary>
        private const double SweepIntervalSeconds = 60;

        private readonly Dictionary<string, TokenBucket> _buckets = new();
        private readonly int _capacity;
        private readonly int _refillRatePerSecond;
        private readonly TimeProvider _timeProvider;
        private readonly object _lockObject = new();
        private long _lastSweepTimestamp;

        /// <summary>
        /// Creates a token bucket limiter with one bucket per key.
        /// </summary>
        /// <param name="capacity">Tokens each new key starts with and the maximum a bucket can hold. Must be positive.</param>
        /// <param name="refillRatePerSecond">Tokens added to each bucket per second; 0 disables refill. Must not be negative.</param>
        /// <param name="timeProvider">Clock used for refill and eviction; defaults to <see cref="TimeProvider.System"/>.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="capacity"/> is not positive or <paramref name="refillRatePerSecond"/> is negative.</exception>
        public TokenBucketRateLimiter(int capacity, int refillRatePerSecond, TimeProvider? timeProvider = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
            ArgumentOutOfRangeException.ThrowIfNegative(refillRatePerSecond);

            _capacity = capacity;
            _refillRatePerSecond = refillRatePerSecond;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _lastSweepTimestamp = _timeProvider.GetTimestamp();
        }

        /// <summary>Number of keys currently held in memory; used by tests to verify eviction.</summary>
        internal int TrackedKeyCount
        {
            get
            {
                lock (_lockObject)
                {
                    return _buckets.Count;
                }
            }
        }

        public async Task<bool> AllowAsync(string key)
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("Key required", nameof(key));

            lock (_lockObject)
            {
                long now = _timeProvider.GetTimestamp();
                SweepIfDue(now);

                if (!_buckets.TryGetValue(key, out var bucket))
                {
                    bucket = new TokenBucket(_capacity, _refillRatePerSecond, _timeProvider, now);
                    _buckets[key] = bucket;
                }

                return bucket.TryConsume(now);
            }
        }

        // Removes buckets that would behave exactly like a freshly created one.
        private void SweepIfDue(long now)
        {
            if (_timeProvider.GetElapsedTime(_lastSweepTimestamp, now).TotalSeconds < SweepIntervalSeconds)
                return;

            _lastSweepTimestamp = now;
            foreach (var key in _buckets.Where(pair => pair.Value.IsFullAt(now)).Select(pair => pair.Key).ToList())
            {
                _buckets.Remove(key);
            }
        }

        private sealed class TokenBucket
        {
            private double _tokens;
            private readonly int _capacity;
            private readonly int _refillRate;
            private readonly TimeProvider _timeProvider;
            private long _lastRefillTimestamp;

            public TokenBucket(int capacity, int refillRate, TimeProvider timeProvider, long now)
            {
                _capacity = capacity;
                _refillRate = refillRate;
                _timeProvider = timeProvider;
                _tokens = capacity;
                _lastRefillTimestamp = now;
            }

            public bool TryConsume(long now)
            {
                RefillTokens(now);

                if (_tokens >= 1)
                {
                    _tokens--;
                    return true;
                }

                return false;
            }

            /// <summary>
            /// True when the bucket holds a full capacity of tokens at <paramref name="now"/>. This is reached once a key
            /// has been idle for a full refill period (capacity / refillRate seconds), and a full bucket is
            /// indistinguishable from a new one, so it can be evicted without changing behaviour.
            /// Does not mutate state.
            /// </summary>
            public bool IsFullAt(long now)
            {
                double elapsedSeconds = _timeProvider.GetElapsedTime(_lastRefillTimestamp, now).TotalSeconds;
                return Math.Min(_capacity, _tokens + elapsedSeconds * _refillRate) >= _capacity;
            }

            private void RefillTokens(long now)
            {
                var timePassed = _timeProvider.GetElapsedTime(_lastRefillTimestamp, now).TotalSeconds;
                var tokensToAdd = timePassed * _refillRate;

                _tokens = Math.Min(_capacity, _tokens + tokensToAdd);
                _lastRefillTimestamp = now;
            }
        }
    }

    /// <summary>
    /// Simple fixed-window rate limiter - counts requests in fixed time windows.
    /// Simpler than token bucket but can allow brief bursts at window boundaries.
    /// </summary>
    public sealed class FixedWindowRateLimiter : IRateLimiter
    {
        private const int DefaultWindowSeconds = 60;

        /// <summary>Minimum time between eviction sweeps of expired windows.</summary>
        private const double SweepIntervalSeconds = 60;

        private readonly Dictionary<string, RequestWindow> _windows = new();
        private readonly int _maxRequestsPerWindow;
        private readonly int _windowSizeSeconds;
        private readonly TimeProvider _timeProvider;
        private readonly object _lockObject = new();
        private long _lastSweepTimestamp;

        /// <summary>
        /// Creates a fixed-window limiter that allows up to <paramref name="maxRequests"/> per key in each window.
        /// </summary>
        /// <param name="maxRequests">Requests allowed per key in one window. Must be positive.</param>
        /// <param name="windowSeconds">Length of each window in seconds. Must be positive.</param>
        /// <param name="timeProvider">Clock used for window boundaries and eviction; defaults to <see cref="TimeProvider.System"/>.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maxRequests"/> or <paramref name="windowSeconds"/> is not positive.</exception>
        public FixedWindowRateLimiter(int maxRequests, int windowSeconds = DefaultWindowSeconds, TimeProvider? timeProvider = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRequests);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowSeconds);

            _maxRequestsPerWindow = maxRequests;
            _windowSizeSeconds = windowSeconds;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _lastSweepTimestamp = _timeProvider.GetTimestamp();
        }

        /// <summary>Number of keys currently held in memory; used by tests to verify eviction.</summary>
        internal int TrackedKeyCount
        {
            get
            {
                lock (_lockObject)
                {
                    return _windows.Count;
                }
            }
        }

        public async Task<bool> AllowAsync(string key)
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("Key required", nameof(key));

            lock (_lockObject)
            {
                long now = _timeProvider.GetTimestamp();
                SweepIfDue(now);

                if (!_windows.TryGetValue(key, out var window))
                {
                    window = new RequestWindow(now);
                    _windows[key] = window;
                }

                // Check if window has expired
                if (IsExpired(window, now))
                {
                    window.StartTimestamp = now;
                    window.RequestCount = 0;
                }

                if (window.RequestCount < _maxRequestsPerWindow)
                {
                    window.RequestCount++;
                    return true;
                }

                return false;
            }
        }

        private bool IsExpired(RequestWindow window, long now) =>
            _timeProvider.GetElapsedTime(window.StartTimestamp, now).TotalSeconds >= _windowSizeSeconds;

        // Removes expired windows: the next request for such a key starts a new window anyway.
        private void SweepIfDue(long now)
        {
            if (_timeProvider.GetElapsedTime(_lastSweepTimestamp, now).TotalSeconds < SweepIntervalSeconds)
                return;

            _lastSweepTimestamp = now;
            foreach (var key in _windows.Where(pair => IsExpired(pair.Value, now)).Select(pair => pair.Key).ToList())
            {
                _windows.Remove(key);
            }
        }

        private sealed class RequestWindow
        {
            public RequestWindow(long startTimestamp)
            {
                StartTimestamp = startTimestamp;
            }

            public long StartTimestamp { get; set; }
            public int RequestCount { get; set; }
        }
    }
}
