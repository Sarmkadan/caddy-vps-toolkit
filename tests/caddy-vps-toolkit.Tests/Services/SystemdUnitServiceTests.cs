#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using CaddyVpsToolkit.Core;
using CaddyVpsToolkit.Services;
using FluentAssertions;
using Xunit;

namespace CaddyVpsToolkit.Tests.Services
{
    /// <summary>
    /// Tests for the pure helpers of <see cref="SystemdUnitService"/> (no systemd required).
    /// </summary>
    [Trait("Category", "Unit")]
    public sealed class SystemdUnitServiceTests
    {
        // ─── MapActiveStateOutput ─────────────────────────────────────────────

        [Theory]
        [InlineData("active", ServiceStatus.Running)]
        [InlineData("inactive", ServiceStatus.Stopped)]
        [InlineData("activating", ServiceStatus.Restarting)]
        [InlineData("failed", ServiceStatus.Failed)]
        [InlineData("deactivating", ServiceStatus.Unknown)]
        [InlineData("reloading", ServiceStatus.Unknown)]
        [InlineData("", ServiceStatus.Unknown)]
        [InlineData("   ", ServiceStatus.Unknown)]
        public void MapActiveStateOutput_KnownAndUnknownStates_MapsAsExpected(string output, ServiceStatus expected)
        {
            SystemdUnitService.MapActiveStateOutput(output).Should().Be(expected);
        }

        [Theory]
        [InlineData("active\n", ServiceStatus.Running)]
        [InlineData("  inactive\r\n", ServiceStatus.Stopped)]
        [InlineData("failed\n", ServiceStatus.Failed)]
        public void MapActiveStateOutput_TrailingWhitespace_IsIgnored(string output, ServiceStatus expected)
        {
            SystemdUnitService.MapActiveStateOutput(output).Should().Be(expected);
        }

        [Fact]
        public void MapActiveStateOutput_Null_ReturnsUnknown()
        {
            SystemdUnitService.MapActiveStateOutput(null).Should().Be(ServiceStatus.Unknown);
        }

        // ─── ValidateUnitName ─────────────────────────────────────────────────

        [Theory]
        [InlineData("nginx.service")]
        [InlineData("my-app.service")]
        [InlineData("getty@tty1.service")]
        [InlineData("app_v2.service")]
        public void ValidateUnitName_PlainNames_DoesNotThrow(string unitName)
        {
            Action act = () => SystemdUnitService.ValidateUnitName(unitName);
            act.Should().NotThrow();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void ValidateUnitName_NullOrWhitespace_ThrowsArgumentException(string? unitName)
        {
            Action act = () => SystemdUnitService.ValidateUnitName(unitName);
            act.Should().Throw<ArgumentException>().WithParameterName("unitName");
        }

        [Theory]
        [InlineData("-x.service")]
        [InlineData("--property=ExecStart")]
        [InlineData("--no-block")]
        public void ValidateUnitName_LeadingDash_ThrowsArgumentException(string unitName)
        {
            Action act = () => SystemdUnitService.ValidateUnitName(unitName);
            act.Should().Throw<ArgumentException>().WithParameterName("unitName");
        }

        [Theory]
        [InlineData("my app.service")]
        [InlineData("nginx.service --now")]
        [InlineData("tab\tname.service")]
        [InlineData("line\nbreak.service")]
        [InlineData("ctrl\u0001.service")]
        [InlineData("trailing.service ")]
        public void ValidateUnitName_WhitespaceOrControlCharacters_ThrowsArgumentException(string unitName)
        {
            Action act = () => SystemdUnitService.ValidateUnitName(unitName);
            act.Should().Throw<ArgumentException>().WithParameterName("unitName");
        }

        // ─── TryParseSystemdDurationUsec ──────────────────────────────────────

        [Theory]
        [InlineData("90s", 90_000_000UL)]
        [InlineData("1min 30s", 90_000_000UL)]
        [InlineData("2min", 120_000_000UL)]
        [InlineData("500ms", 500_000UL)]
        [InlineData("250us", 250UL)]
        [InlineData("1h 2min 3s 4ms 5us", 3_723_004_005UL)]
        [InlineData("1d", 86_400_000_000UL)]
        [InlineData("1w", 604_800_000_000UL)]
        [InlineData("1month", 2_629_800_000_000UL)]
        [InlineData("1y", 31_557_600_000_000UL)]
        [InlineData("1.5s", 1_500_000UL)]
        [InlineData("1min 30.5s", 90_500_000UL)]
        [InlineData("0", 0UL)]
        [InlineData("  1min 30s  ", 90_000_000UL)]
        public void TryParseSystemdDurationUsec_ValidDurations_ReturnsMicroseconds(string value, ulong expected)
        {
            var parsed = SystemdUnitService.TryParseSystemdDurationUsec(value, out var usec);

            parsed.Should().BeTrue();
            usec.Should().Be(expected);
        }

        [Fact]
        public void TryParseSystemdDurationUsec_Infinity_ReturnsUlongMaxValue()
        {
            var parsed = SystemdUnitService.TryParseSystemdDurationUsec("infinity", out var usec);

            parsed.Should().BeTrue();
            usec.Should().Be(ulong.MaxValue);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("abc")]
        [InlineData("5")]
        [InlineData("1foo")]
        [InlineData("-1s")]
        [InlineData("1min abc")]
        [InlineData("1.2.3s")]
        [InlineData("s")]
        [InlineData("1e3s")]
        [InlineData("99999999999999999999999999999s")]
        public void TryParseSystemdDurationUsec_InvalidInput_ReturnsFalseAndZero(string? value)
        {
            var parsed = SystemdUnitService.TryParseSystemdDurationUsec(value, out var usec);

            parsed.Should().BeFalse();
            usec.Should().Be(0UL);
        }
    }
}
