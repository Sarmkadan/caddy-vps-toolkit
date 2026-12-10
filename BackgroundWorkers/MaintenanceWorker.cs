#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Threading;
using System.Threading.Tasks;
using CaddyVpsToolkit.Data;
using CaddyVpsToolkit.Middleware;

namespace CaddyVpsToolkit.BackgroundWorkers
{
    /// <summary>
    /// Background worker for cleanup and maintenance tasks.
    /// Removes old health check records and performs database optimization.
    /// Runs periodically to maintain system performance.
    /// </summary>
    public sealed class MaintenanceWorker : IBackgroundWorker
    {
        private readonly IHealthCheckRepository _healthCheckRepo;
        private readonly ILogger _logger;
        private readonly int _intervalSeconds;
        private readonly int _retentionDays;
        private readonly object _lifecycleLock = new();
        private CancellationTokenSource _cancellationTokenSource;
        private Task _workerTask;

        /// <summary>
        /// Initializes a new instance of the <see cref="MaintenanceWorker"/> class.
        /// </summary>
        /// <param name="intervalSeconds">Delay between maintenance passes, in seconds. Must be positive.</param>
        /// <param name="retentionDays">Age in days after which health check records are deleted. Must be positive.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="intervalSeconds"/> or <paramref name="retentionDays"/> is not positive.</exception>
        public MaintenanceWorker(
            IHealthCheckRepository healthCheckRepo,
            ILogger logger,
            int intervalSeconds = 3600,
            int retentionDays = 30)
        {
            _healthCheckRepo = healthCheckRepo ?? throw new ArgumentNullException(nameof(healthCheckRepo));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            if (intervalSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(intervalSeconds), "Interval must be positive.");

            if (retentionDays <= 0)
                throw new ArgumentOutOfRangeException(nameof(retentionDays), "Retention days must be positive.");

            _intervalSeconds = intervalSeconds;
            _retentionDays = retentionDays;
        }

        /// <summary>
        /// Starts the worker loop. Calling it while the worker is already running has no effect.
        /// </summary>
        public async Task StartAsync()
        {
            lock (_lifecycleLock)
            {
                if (_cancellationTokenSource is not null)
                    return;

                _cancellationTokenSource = new CancellationTokenSource();
                _workerTask = RunWorkerAsync(_cancellationTokenSource.Token);
            }

            await _logger.LogInfoAsync($"Maintenance worker started (interval: {_intervalSeconds}s, retention: {_retentionDays}d)");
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
                // Expected
            }
            finally
            {
                cancellationTokenSource.Dispose();
            }

            await _logger.LogInfoAsync("Maintenance worker stopped");
        }

        private async Task RunWorkerAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await PerformMaintenanceAsync();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    await _logger.LogErrorAsync($"Maintenance worker error: {ex.Message}");
                }

                // Wait for next interval; runs after failures too so a persistent error cannot spin the loop
                await Task.Delay(TimeSpan.FromSeconds(_intervalSeconds), cancellationToken);
            }
        }

        private async Task PerformMaintenanceAsync()
        {
            var cutoffDate = DateTime.UtcNow.AddDays(-_retentionDays);

            try
            {
                // Clean old health check records
                var deleted = await _healthCheckRepo.DeleteOlderThanAsync(cutoffDate);
                if (deleted)
                {
                    await _logger.LogInfoAsync("Cleaned old health check records");
                }
            }
            catch (Exception ex)
            {
                await _logger.LogErrorAsync($"Failed to clean old health records: {ex.Message}");
            }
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

        public string WorkerName => "MaintenanceWorker";
    }
}
