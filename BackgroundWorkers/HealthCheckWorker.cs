#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CaddyVpsToolkit.Services;
using CaddyVpsToolkit.Middleware;

namespace CaddyVpsToolkit.BackgroundWorkers
{
    /// <summary>
    /// Background worker that periodically performs health checks on all services.
    /// Runs on a configurable interval and logs results for monitoring.
    /// </summary>
    public sealed class HealthCheckWorker : IBackgroundWorker
    {
        private readonly HealthMonitoringService _healthMonitor;
        private readonly ServiceManagementService _serviceManager;
        private readonly ILogger _logger;
        private readonly int _intervalSeconds;
        private readonly double _jitterPercent;
        private readonly int _errorBackoffMs;
        private readonly object _lifecycleLock = new();
        private CancellationTokenSource _cancellationTokenSource;
        private Task _workerTask;

        /// <summary>
        /// Initializes a new instance of the <see cref="HealthCheckWorker"/> class.
        /// </summary>
        /// <param name="intervalSeconds">Base delay between cycles, in seconds. Must be positive.</param>
        /// <param name="jitterPercent">Random spread around the interval, as a fraction in [0, 1].</param>
        /// <param name="errorBackoffMs">Initial delay after a failed cycle, in milliseconds. Must be positive.
        /// Doubles on each consecutive failure, capped at the normal interval.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when an interval or backoff is not positive, or the jitter is outside [0, 1].</exception>
        public HealthCheckWorker(
            HealthMonitoringService healthMonitor,
            ServiceManagementService serviceManager,
            ILogger logger,
            int intervalSeconds = 300,
            double jitterPercent = 0.1,
            int errorBackoffMs = 5000)
        {
            _healthMonitor = healthMonitor ?? throw new ArgumentNullException(nameof(healthMonitor));
            _serviceManager = serviceManager ?? throw new ArgumentNullException(nameof(serviceManager));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            
            if (intervalSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(intervalSeconds), "Interval must be positive.");
            
            if (jitterPercent < 0 || jitterPercent > 1.0)
                throw new ArgumentOutOfRangeException(nameof(jitterPercent), "Jitter percent must be between 0 and 1.");

            if (errorBackoffMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(errorBackoffMs), "Error backoff must be positive.");

            _intervalSeconds = intervalSeconds;
            _jitterPercent = jitterPercent;
            _errorBackoffMs = errorBackoffMs;
        }

        /// <summary>
        /// Starts the worker loop. Calling it while the worker is already running has no effect.
        /// </summary>
        public async Task StartAsync()
        {
            lock (_lifecycleLock)
            {
                if (_cancellationTokenSource is not null)
                    return; // Already running

                _cancellationTokenSource = new CancellationTokenSource();
                _workerTask = RunWorkerAsync(_cancellationTokenSource.Token);
            }

            await _logger.LogInfoAsync($"Health check worker started (interval: {_intervalSeconds}s, jitter: {_jitterPercent:P0})");
        }

        /// <summary>
        /// Cancels the worker loop and waits for it to exit. Safe to call when the worker is not running.
        /// </summary>
        /// <exception cref="Exception">Rethrows a non-cancellation fault from the worker loop after cleanup.</exception>
        public async Task StopAsync()
        {
            CancellationTokenSource cancellationTokenSource;
            Task workerTask;

            lock (_lifecycleLock)
            {
                if (_cancellationTokenSource is null)
                    return;

                cancellationTokenSource = _cancellationTokenSource;
                workerTask = _workerTask;
                _cancellationTokenSource = null;
                _workerTask = null;
            }

            try
            {
                cancellationTokenSource.Cancel();
                await workerTask;
            }
            catch (OperationCanceledException)
            {
                // Expected when cancelling
            }
            finally
            {
                cancellationTokenSource.Dispose();
            }

            await _logger.LogInfoAsync("Health check worker stopped");
        }

        private async Task RunWorkerAsync(CancellationToken cancellationToken)
        {
            var consecutiveFailures = 0;

            while (!cancellationToken.IsCancellationRequested)
            {
                int delayMs;

                try
                {
                    var services = await _serviceManager.GetAllServicesAsync();

                    foreach (var service in services)
                    {
                        if (!service.IsEnabled)
                            continue;

                        try
                        {
                            var result = await _healthMonitor.CheckServiceHealthAsync(service.Id);
                            if (!result.IsHealthy)
                            {
                                await _logger.LogWarningAsync(
                                    $"Service '{service.Name}' is unhealthy. Response: {result.ResponseTimeMs}ms");
                            }
                        }
                        catch (Exception ex)
                        {
                            await _logger.LogErrorAsync($"Health check failed for service '{service.Name}': {ex.Message}");
                        }
                    }

                    consecutiveFailures = 0;
                    delayMs = CalculateIntervalDelayMs();
                }
                catch (OperationCanceledException)
                {
                    throw; // Re-throw cancellation exceptions
                }
                catch (Exception ex)
                {
                    consecutiveFailures++;
                    await _logger.LogErrorAsync($"Health check worker error: {ex.Message}");
                    delayMs = CalculateErrorDelayMs(consecutiveFailures);
                }

                // Always wait between iterations, including after a failure, so a persistent error cannot spin the loop
                await Task.Delay(TimeSpan.FromMilliseconds(delayMs), cancellationToken);
            }
        }

        /// <summary>
        /// Computes the delay before the next cycle: the interval with a random jitter offset to avoid thundering herd.
        /// </summary>
        private int CalculateIntervalDelayMs()
        {
            int baseDelayMs = _intervalSeconds * 1000;
            double jitterRangeMs = baseDelayMs * _jitterPercent;

            // Generate a random offset between -jitterRangeMs and +jitterRangeMs
            double offsetMs = (Random.Shared.NextDouble() * 2 - 1) * jitterRangeMs;

            return (int)(baseDelayMs + offsetMs);
        }

        /// <summary>
        /// Computes the delay after a failed cycle: exponential backoff from the configured initial value, capped at the normal interval.
        /// </summary>
        private int CalculateErrorDelayMs(int consecutiveFailures)
        {
            long intervalMs = (long)_intervalSeconds * 1000;
            int shift = Math.Min(consecutiveFailures - 1, 30);
            long delayMs = (long)_errorBackoffMs << shift;

            return (int)Math.Min(delayMs, intervalMs);
        }

        public bool IsRunning
        {
            get
            {
                lock (_lifecycleLock)
                {
                    return _cancellationTokenSource is not null && !_cancellationTokenSource.Token.IsCancellationRequested;
                }
            }
        }

        public string WorkerName => "HealthCheckWorker";
    }
}
