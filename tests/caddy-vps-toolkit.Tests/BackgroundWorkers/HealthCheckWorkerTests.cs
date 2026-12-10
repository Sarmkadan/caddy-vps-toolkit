#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using CaddyVpsToolkit.BackgroundWorkers;
using CaddyVpsToolkit.Configuration;
using CaddyVpsToolkit.Data;
using CaddyVpsToolkit.Domain.Models;
using CaddyVpsToolkit.Middleware;
using CaddyVpsToolkit.Services;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace CaddyVpsToolkit.Tests.BackgroundWorkers
{
    /// <summary>
    /// Unit tests for the <see cref="HealthCheckWorker"/> class.
    /// </summary>
    [Trait("Category", "Unit")]
    public sealed class HealthCheckWorkerTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void Constructor_NonPositiveInterval_Throws(int intervalSeconds)
        {
            var act = () => CreateWorker(new FakeHealthCheckRepository(), out _, intervalSeconds: intervalSeconds);

            act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("intervalSeconds");
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void Constructor_NonPositiveErrorBackoff_Throws(int errorBackoffMs)
        {
            var act = () => CreateWorker(new FakeHealthCheckRepository(), out _, errorBackoffMs: errorBackoffMs);

            act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("errorBackoffMs");
        }

        [Fact]
        public async Task ServiceListThatAlwaysThrows_IsRetriedBoundedTimes()
        {
            var serviceRepository = Substitute.For<IServiceRepository>();
            var calls = 0;
            serviceRepository.GetAllAsync().Returns(_ =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromException<List<ManagedService>>(new InvalidOperationException("database is locked"));
            });

            var logger = new MemoryLogger();
            var sut = CreateWorker(new FakeHealthCheckRepository(), serviceRepository, logger, errorBackoffMs: 20);

            await sut.StartAsync();
            await WaitUntilAsync(() => Volatile.Read(ref calls) >= 1, TimeSpan.FromSeconds(5));
            await Task.Delay(300);
            await sut.StopAsync();

            // Exponential backoff (20ms, 40ms, 80ms, ...) keeps retries logarithmic in the window length.
            Volatile.Read(ref calls).Should().BeInRange(1, 10);
            logger.GetLogs().Should().HaveCountLessThanOrEqualTo(10);
        }

        [Fact]
        public async Task StartAsync_CalledTwice_StartsSingleLoop()
        {
            var serviceRepository = Substitute.For<IServiceRepository>();
            var calls = 0;
            serviceRepository.GetAllAsync().Returns(_ =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(new List<ManagedService>());
            });

            var sut = CreateWorker(new FakeHealthCheckRepository(), serviceRepository, new MemoryLogger(), intervalSeconds: 1, jitterPercent: 0);

            await sut.StartAsync();
            await sut.StartAsync();
            await WaitUntilAsync(() => Volatile.Read(ref calls) >= 1, TimeSpan.FromSeconds(5));
            await Task.Delay(150);
            await sut.StopAsync();

            Volatile.Read(ref calls).Should().Be(1);
        }

        [Fact]
        public async Task StopAsync_CalledRepeatedly_LeavesWorkerStopped()
        {
            var sut = CreateWorker(new FakeHealthCheckRepository(), out _, intervalSeconds: 1, jitterPercent: 0);

            await sut.StartAsync();
            sut.IsRunning.Should().BeTrue();

            await sut.StopAsync();
            await sut.StopAsync();

            sut.IsRunning.Should().BeFalse();
        }

        [Fact]
        public async Task StopAsync_WithoutStart_IsNoOp()
        {
            var sut = CreateWorker(new FakeHealthCheckRepository(), out _);

            await sut.StopAsync();

            sut.IsRunning.Should().BeFalse();
        }

        private static HealthCheckWorker CreateWorker(
            IHealthCheckRepository healthRepository,
            out IServiceRepository serviceRepository,
            int intervalSeconds = 300,
            double jitterPercent = 0.1,
            int errorBackoffMs = 5000)
        {
            serviceRepository = Substitute.For<IServiceRepository>();
            serviceRepository.GetAllAsync().Returns(Task.FromResult(new List<ManagedService>()));
            return CreateWorker(healthRepository, serviceRepository, new MemoryLogger(), intervalSeconds, jitterPercent, errorBackoffMs);
        }

        private static HealthCheckWorker CreateWorker(
            IHealthCheckRepository healthRepository,
            IServiceRepository serviceRepository,
            ILogger logger,
            int intervalSeconds = 300,
            double jitterPercent = 0.1,
            int errorBackoffMs = 5000)
        {
            var serviceManager = new ServiceManagementService(serviceRepository);
            var healthMonitor = new HealthMonitoringService(healthRepository, serviceManager, new UpstreamManagementOptions());
            return new HealthCheckWorker(healthMonitor, serviceManager, logger, intervalSeconds, jitterPercent, errorBackoffMs);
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
