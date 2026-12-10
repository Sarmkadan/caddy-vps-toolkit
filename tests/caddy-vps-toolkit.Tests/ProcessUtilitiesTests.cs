#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using CaddyVpsToolkit.Utilities;
using Xunit;

namespace CaddyVpsToolkit.Tests
{
    /// <summary>
    /// Unit tests for <see cref="ProcessUtilities"/>, covering asynchronous process execution,
    /// timeout handling, and the output resolution behavior of
    /// <see cref="ProcessUtilities.ProcessResult.GetOutput"/>.
    /// </summary>
    public class ProcessUtilitiesTests
    {
        /// <summary>
        /// Verifies that executing a simple cross-platform echo command succeeds, exits with code 0,
        /// captures the echoed text in the standard output, and that
        /// <see cref="ProcessUtilities.ProcessResult.GetOutput"/> returns the standard output when no error occurred.
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_ShouldReturnSuccessAndCaptureOutput()
        {
            // Use a simple command that exists on both Windows and Linux.
            // On Linux we use /bin/echo, on Windows we use cmd /c echo.
            string command;
            string arguments;

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                command = "cmd";
                arguments = "/c echo HelloWorld";
            }
            else
            {
                command = "/bin/echo";
                arguments = "HelloWorld";
            }

            var result = await ProcessUtilities.ExecuteAsync(command, arguments, timeoutMs: 5000);

            Assert.True(result.IsSuccess, $"Process should succeed, but got error: {result.Error}");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("HelloWorld", result.Output.Trim());
            // GetOutput should return the standard output when there is no error.
            Assert.Equal(result.Output.Trim(), result.GetOutput().Trim());
        }

        /// <summary>
        /// Verifies that invoking a command which exits with a non-zero code ("dotnet invalidcommand")
        /// reports IsSuccess as false, a non-zero exit code, a non-empty error stream, and that
        /// <see cref="ProcessUtilities.ProcessResult.GetOutput"/> falls back to the error text.
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_WhenCommandFails_ShouldReturnErrorAndIsSuccessFalse()
        {
            // Invoke a command that will exit with a non‑zero code.
            // Using 'dotnet' with an invalid argument works on both platforms.
            var result = await ProcessUtilities.ExecuteAsync("dotnet", "invalidcommand", timeoutMs: 5000);

            Assert.False(result.IsSuccess);
            Assert.NotEqual(0, result.ExitCode);
            // The error stream should contain something informative.
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
            // GetOutput should return the error string because Error is non‑empty.
            Assert.Equal(result.Error, result.GetOutput());
        }

        /// <summary>
        /// Verifies that a command exceeding its configured timeout ("sleep 1" with a 10 ms limit)
        /// fails with exit code -1 and the "Process timeout" error message, which
        /// <see cref="ProcessUtilities.ProcessResult.GetOutput"/> then reports.
        /// Skipped on platforms where the 'sleep' executable is unavailable (e.g. Windows).
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_WhenTimeoutOccurs_ShouldReturnTimeoutResult()
        {
            // This test is only reliable on platforms that have the 'sleep' command.
            // Skip on Windows where 'sleep' is not a default executable.
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) &&
                !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return; // skip test on unsupported OS
            }

            // Run a command that sleeps longer than the timeout.
            var result = await ProcessUtilities.ExecuteAsync("sleep", "1", timeoutMs: 10);

            Assert.False(result.IsSuccess);
            Assert.Equal(-1, result.ExitCode);
            Assert.Equal("Process timeout", result.Error);
            // GetOutput should return the timeout error.
            Assert.Equal("Process timeout", result.GetOutput());
        }

        /// <summary>
        /// Verifies that a double-quoted argument containing a space reaches the child process as a single
        /// argument with the surrounding quotes removed. Uses <c>/bin/sh -c 'printf %s "$1"'</c> so the
        /// received value is echoed back exactly. Skipped on platforms without <c>/bin/sh</c>.
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_WhenArgumentIsQuoted_ShouldPassSingleUnquotedArgument()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) &&
                !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return; // skip test on unsupported OS
            }

            // Command line: -c "printf %s \"$1\"" sh "my file.txt"
            var result = await ProcessUtilities.ExecuteAsync(
                "/bin/sh",
                "-c \"printf %s \\\"$1\\\"\" sh \"my file.txt\"",
                timeoutMs: 5000);

            Assert.True(result.IsSuccess, $"Process should succeed, but got error: {result.Error}");
            Assert.Equal("my file.txt", result.Output);
        }

        /// <summary>
        /// Verifies that a backslash-escaped quote inside an unquoted argument (<c>a\"b</c>) is passed to the
        /// child process as a literal quote character, following CommandLineToArgvW rules.
        /// Skipped on platforms without <c>/bin/sh</c>.
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_WhenArgumentContainsEscapedQuote_ShouldPassLiteralQuote()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) &&
                !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return; // skip test on unsupported OS
            }

            // Command line: -c "printf %s \"$1\"" sh a\"b
            var result = await ProcessUtilities.ExecuteAsync(
                "/bin/sh",
                "-c \"printf %s \\\"$1\\\"\" sh a\\\"b",
                timeoutMs: 5000);

            Assert.True(result.IsSuccess, $"Process should succeed, but got error: {result.Error}");
            Assert.Equal("a\"b", result.Output);
        }

        /// <summary>
        /// Verifies that a command producing far more output than <c>maxOutputSize</c> still completes well
        /// before its timeout (the reader keeps draining the pipe), returns exactly <c>maxOutputSize</c>
        /// characters, and reports <see cref="ProcessUtilities.ProcessResult.OutputTruncated"/> as true.
        /// Skipped on platforms without <c>/bin/sh</c>.
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_WhenOutputExceedsLimit_ShouldTruncateWithoutHanging()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) &&
                !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return; // skip test on unsupported OS
            }

            const int maxOutputSize = 64;

            // seq writes roughly 590 KB, far more than the 64 KB pipe buffer, so a reader that stops early would block it.
            var result = await ProcessUtilities.ExecuteAsync(
                "/bin/sh",
                "-c \"seq 1 100000\"",
                maxOutputSize: maxOutputSize,
                maxErrorSize: ProcessUtilities.DefaultMaxErrorSize,
                timeoutMs: 10000);

            Assert.False(result.TimedOut, "Process should not hang on a full pipe after the output cap is reached");
            Assert.True(result.IsSuccess, $"Process should succeed, but got error: {result.Error}");
            Assert.True(result.OutputTruncated);
            Assert.False(result.ErrorTruncated);
            Assert.Equal(maxOutputSize, result.Output.Length);
        }

        /// <summary>
        /// Verifies that the line callback continues to receive every line after the output cap has been
        /// reached, even though the captured <see cref="ProcessUtilities.ProcessResult.Output"/> is truncated.
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_WhenOutputExceedsLimit_LineCallbackStillReceivesAllLines()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) &&
                !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return; // skip test on unsupported OS
            }

            var lines = new System.Collections.Generic.List<string>();

            var result = await ProcessUtilities.ExecuteAsync(
                "/bin/sh",
                "-c \"seq 1 100000\"",
                maxOutputSize: 64,
                maxErrorSize: ProcessUtilities.DefaultMaxErrorSize,
                outputCallback: lines.Add,
                timeoutMs: 10000);

            Assert.False(result.TimedOut, "Process should not hang on a full pipe after the output cap is reached");
            Assert.True(result.OutputTruncated);
            Assert.Equal(100000, lines.Count);
            Assert.Equal("1", lines[0].TrimEnd('\r', '\n'));
            Assert.Equal("100000", lines[lines.Count - 1].TrimEnd('\r', '\n'));
        }

        /// <summary>
        /// Verifies that <see cref="ProcessUtilities.ProcessResult.GetOutput"/> returns the error text
        /// when a result carries both standard output and a non-empty error.
        /// </summary>
        [Fact]
        public void ProcessResult_GetOutput_ReturnsErrorWhenErrorIsPresent()
        {
            var procResult = new ProcessUtilities.ProcessResult
            {
                ExitCode = 1,
                Output = "standard output",
                Error = "some error",
                IsSuccess = false
            };

            Assert.Equal(procResult.Error, procResult.GetOutput());
        }

        /// <summary>
        /// Verifies that <see cref="ProcessUtilities.ProcessResult.GetOutput"/> returns the standard output
        /// when a result completed successfully with no error text.
        /// </summary>
        [Fact]
        public void ProcessResult_GetOutput_ReturnsOutputWhenNoError()
        {
            var procResult = new ProcessUtilities.ProcessResult
            {
                ExitCode = 0,
                Output = "standard output",
                Error = "",
                IsSuccess = true
            };

            Assert.Equal(procResult.Output, procResult.GetOutput());
        }
    }
}
