#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Diagnostics;
using System.Threading.Tasks;
using CaddyVpsToolkit.BackgroundWorkers;
using CaddyVpsToolkit.Middleware;
using FluentAssertions;
using Xunit;

namespace CaddyVpsToolkit.Tests.BackgroundWorkers
{
    /// <summary>
    /// Unit tests for the <see cref="MaintenanceWorker"/> class.
    /// </summary>
    [Trait("Category", "Unit")]
    public sealed class MaintenanceWorkerTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void Constructor_NonPositiveInterval_Throws(int intervalSeconds)
        {
            var act = () => new MaintenanceWorker(new FakeHealthCheckRepository(), new MemoryLogger(), intervalSeconds, 30);

            act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("intervalSeconds");
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void Constructor_NonPositiveRetention_Throws(int retentionDays)
        {
            var act = () => new MaintenanceWorker(new FakeHealthCheckRepository(), new MemoryLogger(), 3600, retentionDays);

            act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("retentionDays");
        }

        [Fact]
        public async Task RepositoryThatAlwaysThrows_IsCalledBoundedTimes()
        {
            var repository = new FakeHealthCheckRepository(throwOnDelete: true);
            var logger = new MemoryLogger();
            var sut = new MaintenanceWorker(repository, logger, intervalSeconds: 1, retentionDays: 30);

            await sut.StartAsync();
            await WaitUntilAsync(() => repository.DeleteCallCount >= 1, TimeSpan.FromSeconds(5));
            await Task.Delay(200);
            await sut.StopAsync();

            // The next pass waits a full interval (1s), so only the first attempt fits in this window.
            repository.DeleteCallCount.Should().BeInRange(1, 2);
        }

        [Fact]
        public async Task StartAsync_CalledTwice_StartsSingleLoop()
        {
            var repository = new FakeHealthCheckRepository();
            var sut = new MaintenanceWorker(repository, new MemoryLogger(), intervalSeconds: 1, retentionDays: 30);

            await sut.StartAsync();
            await sut.StartAsync();
            await WaitUntilAsync(() => repository.DeleteCallCount >= 1, TimeSpan.FromSeconds(5));
            await Task.Delay(150);
            await sut.StopAsync();

            repository.DeleteCallCount.Should().Be(1);
        }

        [Fact]
        public async Task StopAsync_CalledRepeatedly_LeavesWorkerStopped()
        {
            var sut = new MaintenanceWorker(new FakeHealthCheckRepository(), new MemoryLogger(), intervalSeconds: 1, retentionDays: 30);

            await sut.StartAsync();
            sut.IsRunning.Should().BeTrue();

            await sut.StopAsync();
            await sut.StopAsync();

            sut.IsRunning.Should().BeFalse();
        }

        [Fact]
        public async Task StopAsync_WithoutStart_IsNoOp()
        {
            var sut = new MaintenanceWorker(new FakeHealthCheckRepository(), new MemoryLogger());

            await sut.StopAsync();

            sut.IsRunning.Should().BeFalse();
        }

        private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        {
            var clock = Stopwatch.StartNew();
            while (!condition())
            {
                if (clock.Elapsed > timeout)
                    throw new TimeoutException("Condition was not met in time.");

                await Task.Delay(10);
            }
        }
    }
}
