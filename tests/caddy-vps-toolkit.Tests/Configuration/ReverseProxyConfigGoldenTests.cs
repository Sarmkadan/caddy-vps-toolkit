#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CaddyVpsToolkit.Configuration;
using CaddyVpsToolkit.Utilities;
using FluentAssertions;
using Xunit;

namespace CaddyVpsToolkit.Tests.Configuration
{
    /// <summary>
    /// Pins the byte-exact Caddyfile output of <see cref="ReverseProxyConfig.ToCaddyfileSnippet"/>
    /// against golden files stored in <c>Configuration/Golden/ReverseProxyConfig</c>.
    /// </summary>
    [Trait("Category", "Unit")]
    public sealed class ReverseProxyConfigGoldenTests
    {
        private static readonly string[] CaseNames =
        {
            "minimal",
            "path-prefix-weighted",
            "explicit-policy",
        };

        /// <summary>Builds the configuration for a named golden case.</summary>
        /// <param name="name">One of the golden case names.</param>
        internal static ReverseProxyConfig BuildCase(string name)
        {
            switch (name)
            {
                case "minimal":
                    {
                        var config = new ReverseProxyConfig { Domain = "app.example.com" };
                        config.AddUpstream("localhost:8080");
                        return config;
                    }

                case "path-prefix-weighted":
                    {
                        var config = new ReverseProxyConfig
                        {
                            Domain = "api.example.com",
                            PathPrefix = "/api",
                            DialTimeoutSeconds = 5,
                            ResponseHeaderTimeoutSeconds = 60,
                            ExtraHeaders = new Dictionary<string, string>
                            {
                                ["X-Frame-Options"] = "DENY",
                                ["Strict-Transport-Security"] = "max-age=31536000",
                            },
                        };
                        config.AddUpstream("127.0.0.1:3000", 3);
                        config.AddUpstream("http://10.0.0.2:3001/", 1);
                        config.AddUpstream("[::1]:9000", 2);
                        return config;
                    }

                case "explicit-policy":
                    {
                        var config = new ReverseProxyConfig
                        {
                            Domain = "web.example.com",
                            PathPrefix = "   ",
                            LoadBalancingPolicy = "least_conn",
                            ExtraHeaders = new Dictionary<string, string>
                            {
                                ["Cache-Control"] = "no-store",
                            },
                        };
                        config.AddUpstream("a.internal:8080", 2);
                        config.AddUpstream("b.internal:8080", 1);
                        return config;
                    }

                default:
                    throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown golden case.");
            }
        }

        /// <summary>Returns the path of the golden file for a case inside the test output directory.</summary>
        private static string GoldenPath(string name) =>
            PathUtilities.SafeCombine(AppContext.BaseDirectory, "Configuration", "Golden", "ReverseProxyConfig", name + ".caddyfile");

        /// <summary>
        /// Verifies that rendering each golden case produces exactly the bytes stored in its golden file.
        /// </summary>
        [Theory]
        [MemberData(nameof(AllCases))]
        public void ToCaddyfileSnippet_MatchesGoldenFileByteForByte(string name)
        {
            // Arrange
            var expected = File.ReadAllBytes(GoldenPath(name));
            var config = BuildCase(name);

            // Act
            var actual = Encoding.UTF8.GetBytes(config.ToCaddyfileSnippet());

            // Assert
            actual.Should().Equal(expected);
        }

        /// <summary>Supplies every golden case name to the theory.</summary>
        public static IEnumerable<object[]> AllCases()
        {
            foreach (var name in CaseNames)
                yield return new object[] { name };
        }
    }
}
