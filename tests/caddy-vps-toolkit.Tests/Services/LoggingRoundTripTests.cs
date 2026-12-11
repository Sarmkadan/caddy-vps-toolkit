#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CaddyVpsToolkit.Domain.Models;
using CaddyVpsToolkit.Middleware;
using CaddyVpsToolkit.Services;
using CaddyVpsToolkit.Utilities;
using FluentAssertions;
using Xunit;

namespace CaddyVpsToolkit.Tests.Services
{
    /// <summary>
    /// Verifies that the log files written by <see cref="FileLogger"/> are read back correctly by
    /// <see cref="LogAggregationService"/>, and covers <see cref="MemoryLogger"/> concurrency and capacity.
    /// Each test uses its own temporary directory, which is removed when the test finishes.
    /// </summary>
    [Trait("Category", "Integration")]
    public sealed class LoggingRoundTripTests : IDisposable
    {
        private readonly string _tempDir;

        /// <summary>
        /// Initializes a new instance of the <see cref="LoggingRoundTripTests"/> class with a fresh temporary directory.
        /// </summary>
        public LoggingRoundTripTests()
        {
            _tempDir = PathUtilities.SafeCombine(Path.GetTempPath(), $"logging-roundtrip-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempDir);
        }

        /// <summary>
        /// Deletes the temporary directory created for the test.
        /// </summary>
        public void Dispose()
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }

        /// <summary>
        /// Verifies that entries written at every level are returned with canonical level names and the
        /// exact UTC instant that was written.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation.</returns>
        [Fact]
        public async Task FileLogger_EntriesAtEachLevel_ReadBackWithNormalisedLevelAndWrittenUtcInstant()
        {
            // Arrange
            var logPath = PathUtilities.SafeCombine(_tempDir, "app.log");
            var logger = new FileLogger(logPath, LogLevel.Debug, consoleOutput: false);

            await logger.LogDebugAsync("debug-msg");
            await logger.LogInfoAsync("info-msg");
            await logger.LogWarningAsync("warning-msg");
            await logger.LogErrorAsync("error-msg");

            var written = ReadWrittenTimestamps(logPath);
            var sut = new LogAggregationService(_tempDir);

            // Act
            var result = await sut.GetLogsAsync(new LogQueryOptions { Lines = 100 });

            // Assert
            result.Should().HaveCount(4);
            AssertEntry(result, "debug-msg", "Debug", written);
            AssertEntry(result, "info-msg", "Info", written);
            AssertEntry(result, "warning-msg", "Warning", written);
            AssertEntry(result, "error-msg", "Error", written);
        }

        /// <summary>
        /// Verifies that a <see cref="FileLogger"/> configured with a minimum level drops lower-level entries.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation.</returns>
        [Fact]
        public async Task FileLogger_MinLevelWarning_WritesOnlyWarningAndErrorEntries()
        {
            // Arrange
            var logPath = PathUtilities.SafeCombine(_tempDir, "app.log");
            var logger = new FileLogger(logPath, LogLevel.Warning, consoleOutput: false);

            await logger.LogDebugAsync("debug-msg");
            await logger.LogInfoAsync("info-msg");
            await logger.LogWarningAsync("warning-msg");
            await logger.LogErrorAsync("error-msg");

            var sut = new LogAggregationService(_tempDir);

            // Act
            var result = await sut.GetLogsAsync(new LogQueryOptions { Lines = 100 });

            // Assert
            result.Select(e => e.Message).Should().BeEquivalentTo("warning-msg", "error-msg");
        }

        /// <summary>
        /// Verifies that a file named <c>service-&lt;id&gt;.log</c> yields that identifier as <see cref="LogEntry.ServiceId"/>
        /// and that the <see cref="LogQueryOptions.ServiceId"/> filter matches it case-insensitively.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation.</returns>
        [Fact]
        public async Task ServiceLogFile_ServiceIdIsDerivedFromFileNameAndFilterIsCaseInsensitive()
        {
            // Arrange
            await File.WriteAllTextAsync(
                PathUtilities.SafeCombine(_tempDir, "service-Api-01.log"),
                "[2026-01-01T00:00:00.000Z] [Info] service-msg" + Environment.NewLine);
            await File.WriteAllTextAsync(
                PathUtilities.SafeCombine(_tempDir, "system.log"),
                "[2026-01-01T00:00:01.000Z] [Info] system-msg" + Environment.NewLine);

            var sut = new LogAggregationService(_tempDir);

            // Act
            var all = await sut.GetLogsAsync(new LogQueryOptions { Lines = 100 });
            var filtered = await sut.GetLogsAsync(new LogQueryOptions { Lines = 100, ServiceId = "api-01" });

            // Assert
            all.Should().HaveCount(2);
            all.Single(e => e.Message == "service-msg").ServiceId.Should().Be("Api-01");
            all.Single(e => e.Message == "system-msg").ServiceId.Should().BeNull();

            filtered.Should().HaveCount(1);
            filtered[0].Message.Should().Be("service-msg");
            filtered[0].ServiceId.Should().Be("Api-01");
        }

        /// <summary>
        /// Verifies that <see cref="LogQueryOptions.MinLevel"/> and <see cref="LogQueryOptions.Since"/> filter entries,
        /// that an unknown level string is preserved, and that an unknown minimum level behaves as Info.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation.</returns>
        [Fact]
        public async Task GetLogsAsync_MinLevelAndSince_FilterEntriesAndTreatUnknownLevelAsInfo()
        {
            // Arrange
            await WriteLinesAsync(
                "app.log",
                "[2026-01-01T00:00:00.000Z] [Debug] debug-msg",
                "[2026-01-01T01:00:00.000Z] [Notice] notice-msg",
                "[2026-01-01T02:00:00.000Z] [Warning] warning-msg",
                "[2026-01-01T03:00:00.000Z] [Error] error-msg");

            var sut = new LogAggregationService(_tempDir);
            var since = new DateTime(2026, 1, 1, 0, 30, 0, DateTimeKind.Utc);

            // Act
            var infoAndAbove = await sut.GetLogsAsync(new LogQueryOptions { Lines = 100, MinLevel = "Info" });
            var unknownMin = await sut.GetLogsAsync(new LogQueryOptions { Lines = 100, MinLevel = "Bogus" });
            var warningAndAbove = await sut.GetLogsAsync(new LogQueryOptions { Lines = 100, MinLevel = "Warning" });
            var sinceOnly = await sut.GetLogsAsync(new LogQueryOptions { Lines = 100, Since = since });
            var sinceAndWarning = await sut.GetLogsAsync(new LogQueryOptions { Lines = 100, Since = since, MinLevel = "Warning" });

            // Assert
            infoAndAbove.Select(e => e.Message).Should().BeEquivalentTo("notice-msg", "warning-msg", "error-msg");
            infoAndAbove.Single(e => e.Message == "notice-msg").Level.Should().Be("Notice");

            unknownMin.Select(e => e.Message).Should().BeEquivalentTo("notice-msg", "warning-msg", "error-msg");

            warningAndAbove.Select(e => e.Message).Should().BeEquivalentTo("warning-msg", "error-msg");

            sinceOnly.Select(e => e.Message).Should().BeEquivalentTo("notice-msg", "warning-msg", "error-msg");

            sinceAndWarning.Select(e => e.Message).Should().BeEquivalentTo("warning-msg", "error-msg");
        }

        /// <summary>
        /// Verifies that <see cref="LogAggregationService.TailAsync"/> returns the newest entries across all files,
        /// applies the level filter case-insensitively, and rejects a non-positive line count.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation.</returns>
        [Fact]
        public async Task TailAsync_ReturnsNewestAcrossFilesAppliesLevelFilterAndRejectsNonPositiveLines()
        {
            // Arrange
            await WriteLinesAsync(
                "a.log",
                "[2026-01-01T00:00:00.000Z] [Info] a1",
                "[2026-01-01T00:02:00.000Z] [Error] a2");
            await WriteLinesAsync(
                "b.log",
                "[2026-01-01T00:01:00.000Z] [Info] b1",
                "[2026-01-01T00:03:00.000Z] [Warning] b2");

            var sut = new LogAggregationService(_tempDir);

            // Act
            var newestThree = await sut.TailAsync(null, 3);
            var errorsOnly = await sut.TailAsync(null, 10, "error");
            Func<Task> zeroLines = () => sut.TailAsync(null, 0);
            Func<Task> negativeLines = () => sut.TailAsync(null, -1);

            // Assert
            newestThree.Select(e => e.Message).Should().Equal("b2", "a2", "b1");
            errorsOnly.Select(e => e.Message).Should().Equal("a2");

            await zeroLines.Should().ThrowAsync<ArgumentOutOfRangeException>();
            await negativeLines.Should().ThrowAsync<ArgumentOutOfRangeException>();
        }

        /// <summary>
        /// Verifies that a timestamp without an offset is read as UTC regardless of the host time zone,
        /// and that a timestamp with an explicit offset is converted to UTC.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation.</returns>
        [Fact]
        public async Task GetLogsAsync_TimestampWithoutOffset_IsReadAsUtc()
        {
            // Arrange
            await WriteLinesAsync(
                "app.log",
                "[2026-01-01 12:00:00] [INFO] no-offset-msg",
                "[2026-01-01T12:00:00.000+02:00] [Info] offset-msg");

            var sut = new LogAggregationService(_tempDir);

            // Act
            var result = await sut.GetLogsAsync(new LogQueryOptions { Lines = 100 });

            // Assert
            var noOffset = result.Single(e => e.Message == "no-offset-msg");
            noOffset.Timestamp.Should().Be(new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
            noOffset.Timestamp.Kind.Should().Be(DateTimeKind.Utc);
            noOffset.Level.Should().Be("Info");

            var offset = result.Single(e => e.Message == "offset-msg");
            offset.Timestamp.Should().Be(new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc));
            offset.Timestamp.Kind.Should().Be(DateTimeKind.Utc);
        }

        /// <summary>
        /// Verifies that malformed lines and continuation lines such as stack traces are skipped without throwing.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation.</returns>
        [Fact]
        public async Task GetLogsAsync_MalformedAndContinuationLines_AreSkipped()
        {
            // Arrange
            await WriteLinesAsync(
                "app.log",
                "[2026-01-01T00:00:00.000Z] [Info] good-msg",
                "this is not a log line",
                "   at Some.Type.Method() in /src/file.cs:line 1",
                "Exception: boom",
                "[not-a-timestamp] [Info] bad-timestamp-msg",
                "[2026-13-45T00:00:00.000Z] [Info] bad-date-msg",
                "[2026-01-01T00:00:00.000Z] missing-level-msg",
                "",
                "[2026-01-01T00:00:01.000Z] [Warning] also-good-msg");

            var sut = new LogAggregationService(_tempDir);

            // Act
            Func<Task<IReadOnlyList<LogEntry>>> read = () => sut.GetLogsAsync(new LogQueryOptions { Lines = 100 });

            // Assert
            await read.Should().NotThrowAsync();
            var result = await read();
            result.Select(e => e.Message).Should().BeEquivalentTo("good-msg", "also-good-msg");
        }

        /// <summary>
        /// Verifies that once the log file exceeds the size limit it is moved to <c>&lt;path&gt;.&lt;timestamp&gt;</c>
        /// and subsequent entries go to a new file.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation.</returns>
        [Fact]
        public async Task FileLogger_WhenFileExceedsLimit_MovesOldFileToTimestampedBackup()
        {
            // Arrange
            var logPath = PathUtilities.SafeCombine(_tempDir, "app.log");
            var logger = new FileLogger(logPath, LogLevel.Info, consoleOutput: false, maxLogSizeBytes: 200);

            // Each entry is roughly 140 bytes, so the file is only rotated before the third write.
            await logger.LogInfoAsync("first".PadRight(100, 'x'));
            await logger.LogInfoAsync("second".PadRight(100, 'x'));
            await logger.LogInfoAsync("third".PadRight(100, 'x'));

            // Act
            var backups = Directory.GetFiles(_tempDir, "app.log.*")
                .Where(f => Regex.IsMatch(Path.GetFileName(f), @"^app\.log\.\d{8}_\d{6}$"))
                .ToArray();

            // Assert
            backups.Should().HaveCount(1);

            var backupContent = await File.ReadAllTextAsync(backups[0]);
            backupContent.Should().Contain("first" + new string('x', 95));
            backupContent.Should().Contain("second" + new string('x', 94));
            backupContent.Should().NotContain("third");

            var currentContent = await File.ReadAllTextAsync(logPath);
            currentContent.Should().Contain("third" + new string('x', 95));
            currentContent.Should().NotContain("first");
            currentContent.Should().NotContain("second");
        }

        /// <summary>
        /// Verifies that concurrent writers to a <see cref="MemoryLogger"/> do not lose entries.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation.</returns>
        [Fact]
        public async Task MemoryLogger_SixteenParallelWritersOfThousandMessages_KeepsAllEntries()
        {
            // Arrange
            var logger = new MemoryLogger(LogLevel.Debug);

            // Act
            var writers = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
            {
                for (var i = 0; i < 1000; i++)
                    await logger.LogInfoAsync("msg");
            }));
            await Task.WhenAll(writers);

            // Assert
            logger.GetLogs().Should().HaveCount(16000);
        }

        /// <summary>
        /// Verifies that a <see cref="MemoryLogger"/> with a cap keeps only the newest entries.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation.</returns>
        [Fact]
        public async Task MemoryLogger_WithMaxEntries_DropsOldestEntries()
        {
            // Arrange
            var logger = new MemoryLogger(LogLevel.Debug, maxEntries: 3);

            // Act
            for (var i = 1; i <= 5; i++)
                await logger.LogInfoAsync($"m{i}");

            var logs = logger.GetLogs();

            // Assert
            logs.Should().HaveCount(3);
            logs[0].Should().EndWith(" m3");
            logs[1].Should().EndWith(" m4");
            logs[2].Should().EndWith(" m5");
        }

        /// <summary>
        /// Verifies that a non-positive entry cap is rejected.
        /// </summary>
        [Fact]
        public void MemoryLogger_WithNonPositiveMaxEntries_Throws()
        {
            // Arrange
            Func<MemoryLogger> zero = () => new MemoryLogger(LogLevel.Debug, maxEntries: 0);

            // Act & Assert
            zero.Should().Throw<ArgumentOutOfRangeException>();
        }

        private async Task WriteLinesAsync(string fileName, params string[] lines)
        {
            await File.WriteAllLinesAsync(PathUtilities.SafeCombine(_tempDir, fileName), lines);
        }

        // Maps each message in a FileLogger output file to the UTC instant that was written for it.
        private static Dictionary<string, DateTime> ReadWrittenTimestamps(string logPath)
        {
            var written = new Dictionary<string, DateTime>();
            foreach (var line in File.ReadAllLines(logPath))
            {
                // Format: "[<timestamp>] [<level>] <message>"
                var parts = line.Split("] ", 3);
                var timestamp = DateTime.ParseExact(
                    parts[0].TrimStart('['),
                    "o",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind);
                written[parts[2]] = timestamp;
            }

            return written;
        }

        private static void AssertEntry(
            IReadOnlyList<LogEntry> result,
            string message,
            string expectedLevel,
            IReadOnlyDictionary<string, DateTime> written)
        {
            var entry = result.Single(e => e.Message == message);
            entry.Level.Should().Be(expectedLevel);
            entry.Timestamp.Kind.Should().Be(DateTimeKind.Utc);
            entry.Timestamp.Should().Be(written[message]);
        }
    }
}
