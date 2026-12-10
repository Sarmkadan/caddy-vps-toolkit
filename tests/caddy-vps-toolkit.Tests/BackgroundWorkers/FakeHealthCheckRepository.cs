#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CaddyVpsToolkit.Data;
using CaddyVpsToolkit.Domain.Models;

namespace CaddyVpsToolkit.Tests.BackgroundWorkers
{
    /// <summary>
    /// In-memory <see cref="IHealthCheckRepository"/> that counts <see cref="DeleteOlderThanAsync"/> calls
    /// and can be configured to fail every delete. Only the delete path is used by the workers under test.
    /// </summary>
    internal sealed class FakeHealthCheckRepository : IHealthCheckRepository
    {
        private readonly bool _throwOnDelete;
        private int _deleteCalls;

        /// <summary>
        /// Initializes a new instance of the <see cref="FakeHealthCheckRepository"/> class.
        /// </summary>
        /// <param name="throwOnDelete">When true, every delete fails with <see cref="InvalidOperationException"/>.</param>
        public FakeHealthCheckRepository(bool throwOnDelete = false)
        {
            _throwOnDelete = throwOnDelete;
        }

        /// <summary>
        /// Gets the number of times <see cref="DeleteOlderThanAsync"/> has been invoked, including failed calls.
        /// </summary>
        public int DeleteCallCount => Volatile.Read(ref _deleteCalls);

        /// <inheritdoc />
        public Task<bool> DeleteOlderThanAsync(DateTime cutoffDate)
        {
            Interlocked.Increment(ref _deleteCalls);

            if (_throwOnDelete)
                throw new InvalidOperationException("database is locked");

            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public Task<HealthCheckResult> GetLatestAsync(string serviceId) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<List<HealthCheckResult>> GetRecentAsync(string serviceId, int hours) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<List<HealthCheckResult>> GetByServiceIdAsync(string serviceId) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<string> AddAsync(HealthCheckResult result) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<HealthCheckStatistics> GetStatisticsAsync(string serviceId, DateTime from, DateTime to) => throw new NotSupportedException();
    }
}
