#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.RegularExpressions;

namespace CaddyVpsToolkit.Domain.Models
{
    /// <summary>
    /// Systemd unit configuration for service management
    /// </summary>
    public sealed class SystemdUnitConfig
    {
        private static readonly Regex UnitNameRegex = new(
            @"^[A-Za-z0-9][A-Za-z0-9:_.@-]*\.service\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        private static readonly Regex EnvironmentKeyRegex = new(
            @"^[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        public string Id { get; set; } = Guid.NewGuid().ToString();

        [Required]
        public string ServiceId { get; set; }

        [Required]
        public string UnitName { get; set; }

        [Required]
        public string ExecStart { get; set; }

        public string ExecReload { get; set; }

        public string ExecStop { get; set; }

        public string User { get; set; } = "root";

        public string Group { get; set; } = "root";

        public RestartPolicy RestartPolicy { get; set; } = RestartPolicy.Always;

        public int RestartDelaySeconds { get; set; } = 10;

        public int StartLimitIntervalSec { get; set; } = 300;

        public int StartLimitBurst { get; set; } = 5;

        public string Type { get; set; } = "simple";

        public string StandardOutput { get; set; } = "journal";

        public string StandardError { get; set; } = "journal";

        public Dictionary<string, string> Environment { get; set; } = new();

        public List<string> EnvironmentFiles { get; set; } = new();

        public List<string> After { get; set; } = new() { "network.target" };

        public List<string> Wants { get; set; } = new();

        public string WorkingDirectory { get; set; }

        public bool LimitNoFile { get; set; }

        public int LimitNoFileValue { get; set; } = 65535;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(UnitName))
                throw new ValidationException("Unit name is required");

            if (!UnitNameRegex.IsMatch(UnitName))
                throw new ValidationException("Unit name must be a file name ending in .service using only letters, digits, '-', '_', '.', ':' and '@'");

            if (string.IsNullOrWhiteSpace(ExecStart))
                throw new ValidationException("ExecStart is required");

            if (string.IsNullOrWhiteSpace(User))
                throw new ValidationException("User is required");

            if (RestartDelaySeconds < 0)
                throw new ValidationException("Restart delay cannot be negative");

            if (RestartPolicy == RestartPolicy.OnExitStatus)
                throw new ValidationException("Restart policy OnExitStatus is not supported by systemd");

            RejectControlCharacters(ExecStart, nameof(ExecStart));
            RejectControlCharacters(ExecReload, nameof(ExecReload));
            RejectControlCharacters(ExecStop, nameof(ExecStop));
            RejectControlCharacters(User, nameof(User));
            RejectControlCharacters(Group, nameof(Group));
            RejectControlCharacters(WorkingDirectory, nameof(WorkingDirectory));
            RejectControlCharacters(Type, nameof(Type));
            RejectControlCharacters(StandardOutput, nameof(StandardOutput));
            RejectControlCharacters(StandardError, nameof(StandardError));
            RejectControlCharactersInEach(After, nameof(After));
            RejectControlCharactersInEach(Wants, nameof(Wants));
            RejectControlCharactersInEach(EnvironmentFiles, nameof(EnvironmentFiles));

            foreach (var env in Environment)
            {
                if (env.Key is null || !EnvironmentKeyRegex.IsMatch(env.Key))
                    throw new ValidationException("Environment variable names must match [A-Za-z_][A-Za-z0-9_]*");

                RejectControlCharacters(env.Value, "Environment value");
            }
        }

        private static void RejectControlCharacters(string? value, string fieldName)
        {
            if (value is not null && value.Any(char.IsControl))
                throw new ValidationException($"{fieldName} must not contain control characters or newlines");
        }

        private static void RejectControlCharactersInEach(IEnumerable<string?> values, string fieldName)
        {
            foreach (var value in values)
                RejectControlCharacters(value, fieldName);
        }

        private static string ToSystemdRestartValue(RestartPolicy policy) => policy switch
        {
            RestartPolicy.No => "no",
            RestartPolicy.Always => "always",
            RestartPolicy.OnSuccess => "on-success",
            RestartPolicy.OnFailure => "on-failure",
            RestartPolicy.OnAbnormal => "on-abnormal",
            RestartPolicy.OnWatchdog => "on-watchdog",
            _ => throw new ValidationException($"Restart policy {policy} is not supported by systemd")
        };

        /// <summary>
        /// Escapes an Environment= value for a double-quoted systemd assignment: backslash and double quote
        /// are backslash-escaped and '%' is doubled so systemd does not expand it as a specifier.
        /// </summary>
        private static string EscapeEnvironmentValue(string? value) =>
            (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%");

        public string GenerateSystemdContent()
        {
            var lines = new List<string>
            {
                "[Unit]",
                $"Description=Service unit for {UnitName}",
                $"After={string.Join(" ", After)}",
            };

            if (Wants.Any())
                lines.Add($"Wants={string.Join(" ", Wants)}");

            lines.Add("");
            lines.Add("[Service]");
            lines.Add($"Type={Type}");
            lines.Add($"User={User}");
            lines.Add($"Group={Group}");

            if (!string.IsNullOrWhiteSpace(WorkingDirectory))
                lines.Add($"WorkingDirectory={WorkingDirectory}");

            lines.Add($"ExecStart={ExecStart}");

            if (!string.IsNullOrWhiteSpace(ExecReload))
                lines.Add($"ExecReload={ExecReload}");

            if (!string.IsNullOrWhiteSpace(ExecStop))
                lines.Add($"ExecStop={ExecStop}");

            lines.Add($"Restart={ToSystemdRestartValue(RestartPolicy)}");
            lines.Add($"RestartSec={RestartDelaySeconds}");
            lines.Add($"StandardOutput={StandardOutput}");
            lines.Add($"StandardError={StandardError}");
            lines.Add($"StartLimitIntervalSec={StartLimitIntervalSec}");
            lines.Add($"StartLimitBurst={StartLimitBurst}");

            foreach (var env in Environment)
                lines.Add($"Environment=\"{env.Key}={EscapeEnvironmentValue(env.Value)}\"");

            foreach (var envFile in EnvironmentFiles)
                lines.Add($"EnvironmentFile={envFile}");

            if (LimitNoFile)
                lines.Add($"LimitNOFILE={LimitNoFileValue}");

            lines.Add("");
            lines.Add("[Install]");
            lines.Add("WantedBy=multi-user.target");

            return string.Join("\n", lines);
        }

        /// <summary>
        /// Returns a concise summary of the key unit fields
        /// (service, unit name, exec start, user, type, restart policy)
        /// </summary>
        /// <returns>A single-line summary of this systemd unit configuration</returns>
        public override string ToString()
        {
            return $"SystemdUnitConfig {{ ServiceId={ServiceId}, UnitName={UnitName}, ExecStart={ExecStart}, User={User}, Type={Type}, RestartPolicy={RestartPolicy} }}";
        }
    }

    public enum RestartPolicy
    {
        No,
        Always,
        OnSuccess,
        OnFailure,
        OnAbnormal,
        OnWatchdog,
        OnExitStatus
    }
}
