#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CaddyVpsToolkit.Configuration;
using CaddyVpsToolkit.Core;
using CaddyVpsToolkit.Data;
using CaddyVpsToolkit.Domain.Models;
using CaddyVpsToolkit.Results;
using CaddyVpsToolkit.Services;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace CaddyVpsToolkit.Tests.Cli
{
    /// <summary>
    /// Tests for <see cref="CliCommandHandler"/> exit codes and output.
    /// Console output is redirected, so the class shares a collection to avoid interleaving with other tests.
    /// </summary>
    [Collection("Console")]
    [Trait("Category", "Unit")]
    public sealed class CliCommandHandlerTests : IDisposable
    {
        private readonly TextWriter _originalOut;
        private readonly TextWriter _originalErr;
        private readonly StringWriter _out = new();
        private readonly StringWriter _err = new();

        /// <summary>
        /// Redirects Console output into buffers for assertions.
        /// </summary>
        public CliCommandHandlerTests()
        {
            _originalOut = Console.Out;
            _originalErr = Console.Error;
            Console.SetOut(_out);
            Console.SetError(_err);
        }

        /// <summary>
        /// Restores the original console writers.
        /// </summary>
        public void Dispose()
        {
            Console.SetOut(_originalOut);
            Console.SetError(_originalErr);
            _out.Dispose();
            _err.Dispose();
        }

        /// <summary>
        /// An unknown command returns exit code 1 and reports it on stderr.
        /// </summary>
        [Fact]
        public async Task HandleAsync_UnknownCommand_ReturnsOne()
        {
            var sut = CreateHandler(new FakeBackupService(), CreateSystemd());

            var exitCode = await sut.HandleAsync(new[] { "no-such-command" });

            exitCode.Should().Be(1);
            _err.ToString().Should().Contain("Unknown command: no-such-command");
        }

        /// <summary>
        /// backup-verify returns 0 and reports matching checksums when the stored and computed values agree.
        /// </summary>
        [Fact]
        public async Task HandleAsync_BackupVerifyMatch_ReturnsZeroAndReportsMatch()
        {
            var backup = new FakeBackupService
            {
                VerifyResult = new BackupManifest.BackupIntegrityResult(new BackupManifest { Sha256Checksum = "abc123" }, "abc123")
            };
            var sut = CreateHandler(backup, CreateSystemd());

            var exitCode = await sut.HandleAsync(new[] { "backup-verify", "/backups/site.json" });

            exitCode.Should().Be(0);
            backup.VerifiedPath.Should().Be("/backups/site.json");
            var output = _out.ToString();
            output.Should().Contain("Stored SHA-256:   abc123");
            output.Should().Contain("Computed SHA-256: abc123");
            output.Should().Contain("Checksum match: YES");
        }

        /// <summary>
        /// backup-verify returns 1 and reports both checksums when they differ.
        /// </summary>
        [Fact]
        public async Task HandleAsync_BackupVerifyMismatch_ReturnsOneAndReportsMismatch()
        {
            var backup = new FakeBackupService
            {
                VerifyResult = new BackupManifest.BackupIntegrityResult("abc123", "def456", new BackupManifest())
            };
            var sut = CreateHandler(backup, CreateSystemd());

            var exitCode = await sut.HandleAsync(new[] { "backup-verify", "/backups/site.json" });

            exitCode.Should().Be(1);
            var output = _out.ToString();
            output.Should().Contain("Stored SHA-256:   abc123");
            output.Should().Contain("Computed SHA-256: def456");
            output.Should().Contain("Checksum match: NO");
        }

        /// <summary>
        /// backup-verify without a path returns 1 and does not call the backup service.
        /// </summary>
        [Fact]
        public async Task HandleAsync_BackupVerifyWithoutPath_ReturnsOne()
        {
            var backup = new FakeBackupService();
            var sut = CreateHandler(backup, CreateSystemd());

            var exitCode = await sut.HandleAsync(new[] { "backup-verify" });

            exitCode.Should().Be(1);
            backup.VerifiedPath.Should().BeNull();
            _err.ToString().Should().Contain("Backup file path required");
        }

        /// <summary>
        /// version succeeds without touching the systemd service, even when its construction would throw.
        /// </summary>
        [Fact]
        public async Task HandleAsync_Version_DoesNotResolveSystemdService()
        {
            var systemd = new Lazy<SystemdUnitService>(() => throw new SystemdOperationException("systemctl not found"));
            var sut = CreateHandler(new FakeBackupService(), systemd);

            var exitCode = await sut.HandleAsync(new[] { "version" });

            exitCode.Should().Be(0);
            systemd.IsValueCreated.Should().BeFalse();
            _out.ToString().Should().Contain(AppConstants.AppName);
        }

        private static Lazy<SystemdUnitService> CreateSystemd()
        {
            return new Lazy<SystemdUnitService>(() => throw new SystemdOperationException("systemctl not found"));
        }

        private static CliCommandHandler CreateHandler(IBackupService backup, Lazy<SystemdUnitService> systemd)
        {
            var serviceManager = new ServiceManagementService(Substitute.For<IServiceRepository>());

            return new CliCommandHandler(
                serviceManager,
                new HealthMonitoringService(Substitute.For<IHealthCheckRepository>(), serviceManager, new UpstreamManagementOptions()),
                new CaddyConfigurationService(serviceManager),
                systemd,
                new ConfigurationService(Substitute.For<IConfigurationRepository>()),
                backup,
                new FakeLogAggregationService(),
                new FakeSslCertificateMonitoringService());
        }

        /// <summary>
        /// Hand-written <see cref="IBackupService"/> that records the verified path and returns a canned result.
        /// </summary>
        private sealed class FakeBackupService : IBackupService
        {
            /// <summary>Gets or sets the result returned by <see cref="VerifyBackupAsync"/>.</summary>
            public BackupManifest.BackupIntegrityResult? VerifyResult { get; set; }

            /// <summary>Gets the path passed to the last <see cref="VerifyBackupAsync"/> call, or null if never called.</summary>
            public string? VerifiedPath { get; private set; }

            public Task<string> CreateBackupAsync(string? outputPath = null, string description = "")
                => throw new InvalidOperationException("Not used by these tests.");

            public Task<BackupManifest> RestoreBackupAsync(string backupFilePath)
                => throw new InvalidOperationException("Not used by these tests.");

            public Task<BackupManifest.BackupIntegrityResult> VerifyBackupAsync(string backupFilePath)
            {
                VerifiedPath = backupFilePath;
                return Task.FromResult(VerifyResult ?? throw new InvalidOperationException("VerifyResult not set."));
            }

            public Task<IReadOnlyList<string>> ListBackupsAsync(string? backupDirectory = null)
                => throw new InvalidOperationException("Not used by these tests.");
        }

        /// <summary>
        /// Hand-written <see cref="ILogAggregationService"/> with no log sources.
        /// </summary>
        private sealed class FakeLogAggregationService : ILogAggregationService
        {
            public Task<IReadOnlyList<LogEntry>> GetLogsAsync(LogQueryOptions? options = null)
                => Task.FromResult<IReadOnlyList<LogEntry>>(Array.Empty<LogEntry>());

            public IReadOnlyList<string> GetLogSources() => Array.Empty<string>();
        }

        /// <summary>
        /// Hand-written <see cref="ISslCertificateMonitoringService"/> that performs no network checks.
        /// </summary>
        private sealed class FakeSslCertificateMonitoringService : ISslCertificateMonitoringService
        {
            public Task<Result<SslCertificateCheckResult>> CheckCertificateAsync(string domain, CancellationToken cancellationToken = default)
                => throw new InvalidOperationException("Not used by these tests.");

            public Task<IReadOnlyList<SslCertificateCheckResult>> CheckAllServicesAsync(IEnumerable<ManagedService> services, CancellationToken cancellationToken = default)
                => Task.FromResult<IReadOnlyList<SslCertificateCheckResult>>(Array.Empty<SslCertificateCheckResult>());

            public Task SendRenewalAlertsAsync(IEnumerable<SslCertificateCheckResult> results, CancellationToken cancellationToken = default)
                => Task.CompletedTask;
        }
    }
}
