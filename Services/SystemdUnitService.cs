#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CaddyVpsToolkit.Core;
using CaddyVpsToolkit.Domain.Models;
using CaddyVpsToolkit.Utilities;

namespace CaddyVpsToolkit.Services
{
    /// <summary>
    /// Service for managing systemd unit files and service operations
    /// </summary>
    public sealed class SystemdUnitService
    {
        public SystemdUnitService()
        {
            // Verify systemd is available
            VerifySystemdAvailable();
        }

        /// <summary>
        /// Create and enable a systemd unit for a service.
        /// When <paramref name="dryRun"/> is <c>true</c>, prints the content that would be written
        /// without touching disk or reloading the systemd daemon.
        /// </summary>
        public async Task<bool> CreateUnitFileAsync(SystemdUnitConfig config, ManagedService service, bool dryRun = false)
        {
            ArgumentNullException.ThrowIfNull(config);
            ArgumentNullException.ThrowIfNull(service);

            config.Validate();

            try
            {
                var content = config.GenerateSystemdContent();
                var filePath = PathUtilities.SafeCombine(AppConstants.SystemdUnitsDirectory, config.UnitName);

                if (dryRun)
                {
                    Console.WriteLine($"[dry-run] Would write systemd unit to: {filePath}");
                    Console.WriteLine("[dry-run] --- begin unit content ---");
                    Console.WriteLine(content);
                    Console.WriteLine("[dry-run] --- end unit content ---");
                    Console.WriteLine("[dry-run] Would run: systemctl daemon-reload");
                    return true;
                }

                if (!Directory.Exists(AppConstants.SystemdUnitsDirectory))
                    throw new SystemdOperationException($"Systemd directory not found: {AppConstants.SystemdUnitsDirectory}");

                await File.WriteAllTextAsync(filePath, content);

                // Reload systemd daemon
                await ExecuteSystemdCommandAsync("daemon-reload");

                return true;
            }
            catch (Exception ex)
            {
                throw new SystemdOperationException($"Failed to create unit file: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Delete a systemd unit file
        /// </summary>
        public async Task<bool> DeleteUnitFileAsync(string unitName)
        {
            if (string.IsNullOrWhiteSpace(unitName))
                throw new ArgumentException("Unit name is required", nameof(unitName));

            try
            {
                var filePath = PathUtilities.SafeCombine(AppConstants.SystemdUnitsDirectory, unitName);

                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                    await ExecuteSystemdCommandAsync("daemon-reload");
                    return true;
                }

                return false;
            }
            catch (Exception ex)
            {
                throw new SystemdOperationException($"Failed to delete unit file: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Start a service
        /// </summary>
        public async Task<bool> StartServiceAsync(string unitName)
        {
            return await ExecuteServiceCommandAsync("start", unitName);
        }

        /// <summary>
        /// Stop a service
        /// </summary>
        public async Task<bool> StopServiceAsync(string unitName)
        {
            return await ExecuteServiceCommandAsync("stop", unitName);
        }

        /// <summary>
        /// Restart a service
        /// </summary>
        public async Task<bool> RestartServiceAsync(string unitName)
        {
            return await ExecuteServiceCommandAsync("restart", unitName);
        }

        /// <summary>
        /// Reload service configuration
        /// </summary>
        public async Task<bool> ReloadServiceAsync(string unitName)
        {
            return await ExecuteServiceCommandAsync("reload", unitName);
        }

        /// <summary>
        /// Enable service to start on boot
        /// </summary>
        public async Task<bool> EnableServiceAsync(string unitName)
        {
            return await ExecuteServiceCommandAsync("enable", unitName);
        }

        /// <summary>
        /// Disable service from starting on boot
        /// </summary>
        public async Task<bool> DisableServiceAsync(string unitName)
        {
            return await ExecuteServiceCommandAsync("disable", unitName);
        }

        /// <summary>
        /// Get service status
        /// </summary>
        public async Task<ServiceStatus> GetServiceStatusAsync(string unitName)
        {
            ValidateUnitName(unitName);

            try
            {
                // is-active exits non-zero for inactive/failed/activating units; the state is on stdout either way
                var output = await ExecuteCommandAsync("systemctl", new[] { "is-active", unitName }, captureOutput: true, throwOnNonZeroExit: false);

                return MapActiveStateOutput(output);
            }
            catch
            {
                return ServiceStatus.Unknown;
            }
        }

        /// <summary>
        /// Check if unit file exists
        /// </summary>
        public bool UnitFileExists(string unitName)
        {
            var filePath = PathUtilities.SafeCombine(AppConstants.SystemdUnitsDirectory, unitName);
            return File.Exists(filePath);
        }

        /// <summary>
        /// Generate unit file content preview without writing to disk
        /// </summary>
        /// <param name="config">The systemd unit configuration</param>
        /// <returns>The generated unit file content</returns>
        public string GenerateUnitPreview(SystemdUnitConfig config)
        {
        if (config is null)
        throw new ArgumentNullException(nameof(config));

        config.Validate();

        return config.GenerateSystemdContent();
        }

        /// <summary>
        /// Get unit file content
        /// </summary>
        public async Task<string> GetUnitFileContentAsync(string unitName)
        {
            var filePath = PathUtilities.SafeCombine(AppConstants.SystemdUnitsDirectory, unitName);

            if (!File.Exists(filePath))
                throw new SystemdOperationException($"Unit file not found: {unitName}");

            return await File.ReadAllTextAsync(filePath);
        }

        /// <summary>
        /// List all service units
        /// </summary>
        public async Task<List<string>> ListUnitsAsync()
        {
            try
            {
                var units = new List<string>();
                var directory = new DirectoryInfo(AppConstants.SystemdUnitsDirectory);

                if (!directory.Exists)
                    return units;

                var files = directory.GetFiles("*.service");
                foreach (var file in files)
                {
                    units.Add(file.Name);
                }

                return units;
            }
            catch (Exception ex)
            {
                throw new SystemdOperationException($"Failed to list units: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Get unit status details
        /// </summary>
        public async Task<SystemdUnitStatus> GetDetailedStatusAsync(string unitName)
        {
            ValidateUnitName(unitName);

            try
            {
                var statusOutput = await ExecuteCommandAsync("systemctl", new[] { "show", unitName }, captureOutput: true);
                var status = new SystemdUnitStatus { UnitName = unitName };

                var lines = statusOutput.Split(new[] { "\n" }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    if (line.StartsWith("ActiveState="))
                        status.ActiveState = line.Substring("ActiveState=".Length);
                    else if (line.StartsWith("Type="))
                        status.Type = line.Substring("Type=".Length);
                    else if (line.StartsWith("ExecMainPID="))
                    {
                        if (int.TryParse(line.Substring("ExecMainPID=".Length), out int pid))
                            status.MainPid = pid;
                    }
                    else if (line.StartsWith("TimeoutStartUSec="))
                    {
                        if (TryParseSystemdDurationUsec(line.Substring("TimeoutStartUSec=".Length), out ulong timeout))
                            status.TimeoutStartUsec = timeout;
                    }
                }

                return status;
            }
            catch (Exception ex)
            {
                throw new SystemdOperationException($"Failed to get status: {ex.Message}", ex);
            }
        }

        private async Task<bool> ExecuteServiceCommandAsync(string command, string unitName)
        {
            ValidateUnitName(unitName);

            try
            {
                await ExecuteCommandAsync("systemctl", new[] { command, unitName });
                return true;
            }
            catch (Exception ex)
            {
                throw new SystemdOperationException($"Failed to {command} service: {ex.Message}", ex);
            }
        }

        private async Task<bool> ExecuteSystemdCommandAsync(string command)
        {
            try
            {
                await ExecuteCommandAsync("systemctl", new[] { command });
                return true;
            }
            catch (Exception ex)
            {
                throw new SystemdOperationException($"Systemd command failed: {ex.Message}", ex);
            }
        }

        private async Task<string> ExecuteCommandAsync(string program, string[] arguments, bool captureOutput = false, bool throwOnNonZeroExit = true)
        {
            ArgumentException.ThrowIfNullOrEmpty(program);
            ArgumentNullException.ThrowIfNull(arguments);

            var psi = new ProcessStartInfo
            {
                FileName = program,
                RedirectStandardOutput = captureOutput,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            // ArgumentList passes each element as a single argv entry, so unit names are never re-split
            foreach (var argument in arguments)
                psi.ArgumentList.Add(argument);

            using (var process = Process.Start(psi))
            {
                var outputTask = captureOutput ? process.StandardOutput.ReadToEndAsync() : Task.FromResult("");
                var errorTask = process.StandardError.ReadToEndAsync();

                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(AppConstants.SystemdCommandTimeoutSeconds));
                try
                {
                    await process.WaitForExitAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException)
                {
                    // Kill the entire process tree to ensure all child processes are terminated
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException)
                    {
                        // The process exited between the timeout and the kill
                    }

                    // Pipes close once the tree is gone; drain them before reporting the timeout
                    await Task.WhenAll(outputTask, errorTask);
                    throw new TimeoutException($"Command '{program} {string.Join(" ", arguments)}' timed out");
                }

                await Task.WhenAll(outputTask, errorTask);

                if (throwOnNonZeroExit && process.ExitCode != 0)
                    throw new SystemdOperationException($"Command failed with exit code {process.ExitCode}: {await errorTask}");

                return await outputTask;
            }
        }

        /// <summary>
        /// Maps the stdout of <c>systemctl is-active</c> to a <see cref="ServiceStatus"/>.
        /// </summary>
        /// <param name="output">Captured stdout; surrounding whitespace is ignored.</param>
        /// <returns>The mapped status, or <see cref="ServiceStatus.Unknown"/> for null, empty or unrecognised states (e.g. <c>deactivating</c>, <c>reloading</c>).</returns>
        internal static ServiceStatus MapActiveStateOutput(string? output)
        {
            return output?.Trim() switch
            {
                "active" => ServiceStatus.Running,
                "inactive" => ServiceStatus.Stopped,
                "activating" => ServiceStatus.Restarting,
                "failed" => ServiceStatus.Failed,
                _ => ServiceStatus.Unknown
            };
        }

        /// <summary>
        /// Rejects unit names that systemctl would read as an option or that would not remain a single argument.
        /// </summary>
        /// <param name="unitName">The unit name to check.</param>
        /// <exception cref="ArgumentException">Thrown when the name is null, empty or whitespace, starts with '-', or contains whitespace or control characters.</exception>
        internal static void ValidateUnitName(string? unitName)
        {
            if (string.IsNullOrWhiteSpace(unitName))
                throw new ArgumentException("Unit name is required", nameof(unitName));

            if (unitName[0] == '-')
                throw new ArgumentException("Unit name must not start with '-'", nameof(unitName));

            foreach (var c in unitName)
            {
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                    throw new ArgumentException("Unit name must not contain whitespace or control characters", nameof(unitName));
            }
        }

        // Microseconds per suffix as printed by systemd's format_timespan. Month and year use systemd's
        // fixed lengths (30.4375 and 365.25 days).
        private static readonly Dictionary<string, decimal> DurationUnitsUsec = new(StringComparer.Ordinal)
        {
            ["us"] = 1m,
            ["ms"] = 1_000m,
            ["s"] = 1_000_000m,
            ["min"] = 60_000_000m,
            ["h"] = 3_600_000_000m,
            ["d"] = 86_400_000_000m,
            ["w"] = 604_800_000_000m,
            ["month"] = 2_629_800_000_000m,
            ["y"] = 31_557_600_000_000m
        };

        /// <summary>
        /// Parses a systemd human-readable duration such as <c>1min 30s</c>, <c>500ms</c> or <c>1.5s</c> into microseconds.
        /// </summary>
        /// <param name="value">The duration text. Components are separated by spaces; a bare <c>0</c> is accepted.</param>
        /// <param name="usec">On success, the duration in microseconds with fractions truncated; <c>infinity</c> yields <see cref="ulong.MaxValue"/>. Otherwise 0.</param>
        /// <returns><c>true</c> if parsed; <c>false</c> for null, empty, unknown units, malformed numbers, a bare non-zero number, or overflow.</returns>
        internal static bool TryParseSystemdDurationUsec(string? value, out ulong usec)
        {
            usec = 0;
            var text = value?.Trim();

            if (string.IsNullOrEmpty(text))
                return false;

            if (text == "infinity")
            {
                usec = ulong.MaxValue;
                return true;
            }

            try
            {
                decimal total = 0;
                foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var numberLength = 0;
                    while (numberLength < token.Length && (char.IsAsciiDigit(token[numberLength]) || token[numberLength] == '.'))
                        numberLength++;

                    if (numberLength == 0)
                        return false;

                    if (!decimal.TryParse(token.AsSpan(0, numberLength), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
                        return false;

                    var unit = token.Substring(numberLength);
                    if (unit.Length == 0)
                    {
                        // systemd prints a bare "0" for a zero duration; any other bare number is ambiguous
                        if (amount != 0)
                            return false;
                        continue;
                    }

                    if (!DurationUnitsUsec.TryGetValue(unit, out var factor))
                        return false;

                    total += amount * factor;
                }

                if (total > ulong.MaxValue)
                    return false;

                usec = (ulong)decimal.Truncate(total);
                return true;
            }
            catch (OverflowException)
            {
                usec = 0;
                return false;
            }
        }

        private void VerifySystemdAvailable()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "systemctl",
                    Arguments = "--version",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using (var process = Process.Start(psi))
                {
                    process.WaitForExit(5000);
                    if (process.ExitCode != 0)
                        throw new SystemdOperationException("Systemd is not available");
                }
            }
            catch (Exception ex)
            {
                throw new SystemdOperationException("Failed to verify systemd availability", ex);
            }
        }
    }

    public sealed class SystemdUnitStatus
    {
        public string UnitName { get; set; }
        public string ActiveState { get; set; }
        public string Type { get; set; }
        public int MainPid { get; set; }
        public ulong TimeoutStartUsec { get; set; }

        public override string ToString() => $"{nameof(SystemdUnitStatus)} {{ UnitName = {UnitName}, ActiveState = {ActiveState}, Type = {Type}, MainPid = {MainPid}, TimeoutStartUsec = {TimeoutStartUsec} }}";
    }
}
