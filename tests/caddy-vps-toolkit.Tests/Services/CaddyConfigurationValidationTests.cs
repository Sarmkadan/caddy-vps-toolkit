#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CaddyVpsToolkit.Core;
using CaddyVpsToolkit.Data;
using CaddyVpsToolkit.Domain.Models;
using CaddyVpsToolkit.Services;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace CaddyVpsToolkit.Tests.Services
{
    /// <summary>
    /// Tests for the validation paths of <see cref="CaddyConfigurationService"/>:
    /// <see cref="CaddyConfigurationService.ValidateConfiguration(CaddyConfig, List{CaddyRoute})"/>,
    /// <see cref="CaddyConfigurationService.ValidateCaddyfileAsync(string)"/> and route conflict
    /// detection performed by the generation methods.
    /// </summary>
    [Trait("Category", "Unit")]
    public sealed class CaddyConfigurationValidationTests
    {
        private readonly CaddyConfigurationService _sut;

        /// <summary>
        /// Initializes a new instance of the <see cref="CaddyConfigurationValidationTests"/> class.
        /// </summary>
        public CaddyConfigurationValidationTests()
        {
            var serviceRepositoryMock = Substitute.For<IServiceRepository>();
            var serviceManager = new ServiceManagementService(serviceRepositoryMock);
            _sut = new CaddyConfigurationService(serviceManager);
        }

        /// <summary>
        /// Builds a route. The TLS DNS provider defaults to a non-empty value so that the
        /// non-localhost TLS warning does not fire unless a test asks for it with an empty provider.
        /// </summary>
        private static CaddyRoute CreateRoute(
            string id,
            string domain,
            string? path = "/",
            string? upstream = "http://localhost:5000",
            bool isActive = true,
            string? tlsDnsProvider = "cloudflare") =>
            new CaddyRoute
            {
                Id = id,
                Domain = domain,
                Path = path!,
                UpstreamUrl = upstream!,
                IsActive = isActive,
                EnableHttps = true,
                TlsDnsProvider = tlsDnsProvider!
            };

        #region ValidateConfiguration

        /// <summary>
        /// Verifies that <c>ValidateConfiguration</c> throws <see cref="ArgumentNullException"/>
        /// when the global configuration is null.
        /// </summary>
        [Fact]
        public void ValidateConfiguration_WithNullGlobalConfig_ShouldThrowArgumentNullException()
        {
            // Act
            Action act = () => _sut.ValidateConfiguration(null!, new List<CaddyRoute>());

            // Assert
            act.Should().Throw<ArgumentNullException>();
        }

        /// <summary>
        /// Verifies that <c>ValidateConfiguration</c> returns an empty list when the routes argument is null.
        /// </summary>
        [Fact]
        public void ValidateConfiguration_WithNullRoutes_ShouldReturnEmptyList()
        {
            // Act
            var findings = _sut.ValidateConfiguration(new CaddyConfig(), null!);

            // Assert
            findings.Should().BeEmpty();
        }

        /// <summary>
        /// Verifies that two active routes whose site addresses differ only by letter case are reported
        /// as a single duplicate-site error, because the duplicate check is case-insensitive.
        /// </summary>
        [Fact]
        public void ValidateConfiguration_WithActiveRoutesDifferingOnlyByCase_ShouldReportOneDuplicateError()
        {
            // Arrange
            var routes = new List<CaddyRoute>
            {
                CreateRoute("a", "Example.com"),
                CreateRoute("b", "example.com")
            };

            // Act
            var findings = _sut.ValidateConfiguration(new CaddyConfig(), routes);

            // Assert
            findings.Should().ContainSingle(f => f.Severity == "error" && f.Message.StartsWith("Duplicate site address"));
        }

        /// <summary>
        /// Verifies that an inactive route does not take part in the duplicate-site check.
        /// </summary>
        [Fact]
        public void ValidateConfiguration_WithInactiveDuplicate_ShouldIgnoreIt()
        {
            // Arrange
            var routes = new List<CaddyRoute>
            {
                CreateRoute("a", "example.com"),
                CreateRoute("b", "example.com", isActive: false)
            };

            // Act
            var findings = _sut.ValidateConfiguration(new CaddyConfig(), routes);

            // Assert
            findings.Should().BeEmpty();
        }

        /// <summary>
        /// Verifies that an active route with an empty upstream URL yields an error finding.
        /// </summary>
        [Fact]
        public void ValidateConfiguration_WithEmptyUpstream_ShouldReportError()
        {
            // Arrange
            var routes = new List<CaddyRoute> { CreateRoute("a", "example.com", upstream: string.Empty) };

            // Act
            var findings = _sut.ValidateConfiguration(new CaddyConfig(), routes);

            // Assert
            findings.Should().ContainSingle(f => f.Severity == "error" && f.Message.Contains("empty upstream URL"));
        }

        /// <summary>
        /// Verifies that a non-localhost domain with HTTPS enabled and no TLS DNS provider yields a warning.
        /// </summary>
        [Fact]
        public void ValidateConfiguration_WithNonLocalhostHttpsWithoutDnsProvider_ShouldReportWarning()
        {
            // Arrange
            var routes = new List<CaddyRoute> { CreateRoute("a", "app.example.com", tlsDnsProvider: string.Empty) };

            // Act
            var findings = _sut.ValidateConfiguration(new CaddyConfig(), routes);

            // Assert
            findings.Should().ContainSingle(f => f.Severity == "warning" && f.Message.Contains("app.example.com"));
        }

        /// <summary>
        /// Verifies that a non-localhost domain with a TLS DNS provider configured yields no TLS warning.
        /// </summary>
        [Fact]
        public void ValidateConfiguration_WithNonLocalhostHttpsAndDnsProvider_ShouldNotReportWarning()
        {
            // Arrange
            var routes = new List<CaddyRoute> { CreateRoute("a", "app.example.com", tlsDnsProvider: "cloudflare") };

            // Act
            var findings = _sut.ValidateConfiguration(new CaddyConfig(), routes);

            // Assert
            findings.Should().BeEmpty();
        }

        /// <summary>
        /// Verifies that localhost-style domains are exempt from the TLS warning.
        /// </summary>
        /// <param name="domain">The localhost-style domain.</param>
        [Theory]
        [InlineData("localhost")]
        [InlineData("127.0.0.1")]
        [InlineData("::1")]
        [InlineData("LOCALHOST")]
        public void ValidateConfiguration_WithLocalhostDomain_ShouldNotReportTlsWarning(string domain)
        {
            // Arrange
            var routes = new List<CaddyRoute> { CreateRoute("a", domain, tlsDnsProvider: string.Empty) };

            // Act
            var findings = _sut.ValidateConfiguration(new CaddyConfig(), routes);

            // Assert
            findings.Should().BeEmpty();
        }

        /// <summary>
        /// Verifies that <c>localhost.example</c> is treated as local by <c>IsLocalhost</c>, so no TLS warning is raised.
        /// </summary>
        [Fact]
        public void ValidateConfiguration_WithLocalhostDotDomain_ShouldTreatAsLocalhost()
        {
            // Arrange
            var routes = new List<CaddyRoute> { CreateRoute("a", "localhost.example", tlsDnsProvider: string.Empty) };

            // Act
            var findings = _sut.ValidateConfiguration(new CaddyConfig(), routes);

            // Assert
            findings.Should().BeEmpty();
        }

        /// <summary>
        /// Pins the current behaviour of <c>IsLocalhost</c> for <c>localhost.example.com</c>: the
        /// <c>StartsWith("localhost.")</c> rule classifies it as local, so no TLS warning is raised.
        /// NOTE: this is most likely wrong. <c>localhost.example.com</c> is a public DNS name under
        /// <c>example.com</c> that can get a real certificate, and the warning should be raised for it.
        /// If <c>IsLocalhost</c> is tightened (for example to match only <c>localhost</c> and
        /// <c>*.localhost</c>), this assertion must be flipped.
        /// </summary>
        [Fact]
        public void ValidateConfiguration_WithLocalhostPrefixedPublicDomain_CurrentlyTreatedAsLocalhost()
        {
            // Arrange
            var routes = new List<CaddyRoute> { CreateRoute("a", "localhost.example.com", tlsDnsProvider: string.Empty) };

            // Act
            var findings = _sut.ValidateConfiguration(new CaddyConfig(), routes);

            // Assert
            findings.Should().BeEmpty();
        }

        #endregion

        #region GenerateCaddyfileAsync / GenerateCaddyJsonAsync route conflicts

        /// <summary>
        /// Verifies that two active routes with the same Domain and Path throw <see cref="CaddyOperationException"/>
        /// and that the message names both route IDs and both upstreams.
        /// </summary>
        [Fact]
        public async Task GenerateCaddyfileAsync_WithSameDomainAndPath_ShouldThrowNamingBothRoutes()
        {
            // Arrange
            var routes = new List<CaddyRoute>
            {
                CreateRoute("route-a", "app.example.com", "/api", "http://localhost:5001"),
                CreateRoute("route-b", "app.example.com", "/api", "http://localhost:5002")
            };

            // Act
            Func<Task> act = async () => await _sut.GenerateCaddyfileAsync(new CaddyConfig(), routes);

            // Assert
            var assertion = await act.Should().ThrowAsync<CaddyOperationException>();
            assertion.Which.Message.Should().Contain("route-a").And.Contain("route-b");
            assertion.Which.Message.Should().Contain("http://localhost:5001").And.Contain("http://localhost:5002");
        }

        /// <summary>
        /// Verifies that <c>GenerateCaddyJsonAsync</c> applies the same conflict detection as the Caddyfile path.
        /// </summary>
        [Fact]
        public void GenerateCaddyJsonAsync_WithSameDomainAndPath_ShouldThrowCaddyOperationException()
        {
            // Arrange
            var routes = new List<CaddyRoute>
            {
                CreateRoute("route-a", "app.example.com"),
                CreateRoute("route-b", "app.example.com")
            };

            // Act
            Action act = () => _sut.GenerateCaddyJsonAsync(new CaddyConfig(), routes);

            // Assert
            act.Should().Throw<CaddyOperationException>().WithMessage("*route-a*route-b*");
        }

        /// <summary>
        /// Verifies that a null path and the root path <c>/</c> are treated as the same matcher key.
        /// </summary>
        [Fact]
        public async Task GenerateCaddyfileAsync_WithNullPathAndRootPath_ShouldDetectConflict()
        {
            // Arrange
            var routes = new List<CaddyRoute>
            {
                CreateRoute("route-a", "app.example.com", path: null),
                CreateRoute("route-b", "app.example.com", path: "/")
            };

            // Act
            Func<Task> act = async () => await _sut.GenerateCaddyfileAsync(new CaddyConfig(), routes);

            // Assert
            await act.Should().ThrowAsync<CaddyOperationException>();
        }

        /// <summary>
        /// Verifies that an inactive route with the same Domain and Path does not cause a conflict.
        /// </summary>
        [Fact]
        public async Task GenerateCaddyfileAsync_WithInactiveDuplicate_ShouldNotThrow()
        {
            // Arrange
            var routes = new List<CaddyRoute>
            {
                CreateRoute("route-a", "app.example.com"),
                CreateRoute("route-b", "app.example.com", isActive: false)
            };

            // Act
            Func<Task> act = async () => await _sut.GenerateCaddyfileAsync(new CaddyConfig(), routes);

            // Assert
            await act.Should().NotThrowAsync();
        }

        /// <summary>
        /// Verifies that domains differing only by letter case are detected as a conflict, because DNS
        /// names are case-insensitive and Caddy would serve both site blocks for the same host.
        /// </summary>
        [Fact]
        public async Task GenerateCaddyfileAsync_WithDomainsDifferingOnlyByCase_ShouldDetectConflict()
        {
            // Arrange
            var routes = new List<CaddyRoute>
            {
                CreateRoute("route-a", "Example.com"),
                CreateRoute("route-b", "example.com")
            };

            // Act
            Func<Task> act = async () => await _sut.GenerateCaddyfileAsync(new CaddyConfig(), routes);

            // Assert
            await act.Should().ThrowAsync<CaddyOperationException>();
        }

        #endregion

        #region ValidateCaddyfileAsync

        /// <summary>
        /// Verifies that <c>ValidateCaddyfileAsync</c> throws <see cref="ArgumentException"/> for empty content.
        /// </summary>
        [Fact]
        public async Task ValidateCaddyfileAsync_WithEmptyContent_ShouldThrowArgumentException()
        {
            // Act
            Func<Task> act = async () => await _sut.ValidateCaddyfileAsync(string.Empty);

            // Assert
            await act.Should().ThrowAsync<ArgumentException>();
        }

        /// <summary>
        /// Verifies that balanced braces yield <c>true</c>.
        /// </summary>
        [Fact]
        public async Task ValidateCaddyfileAsync_WithBalancedBraces_ShouldReturnTrue()
        {
            // Arrange
            const string content = "example.com {\n    reverse_proxy localhost:8080\n}\n";

            // Act
            var result = await _sut.ValidateCaddyfileAsync(content);

            // Assert
            result.Should().BeTrue();
        }

        /// <summary>
        /// Verifies that an extra closing brace throws with the unmatched-closing-brace message.
        /// </summary>
        [Fact]
        public async Task ValidateCaddyfileAsync_WithExtraClosingBrace_ShouldThrowUnmatchedClosing()
        {
            // Arrange
            const string content = "example.com {\n    reverse_proxy localhost:8080\n}\n}\n";

            // Act
            Func<Task> act = async () => await _sut.ValidateCaddyfileAsync(content);

            // Assert
            await act.Should().ThrowAsync<CaddyOperationException>()
                .WithMessage("Invalid Caddyfile: unmatched closing brace");
        }

        /// <summary>
        /// Verifies that a missing closing brace throws with the unmatched-opening-braces message.
        /// </summary>
        [Fact]
        public async Task ValidateCaddyfileAsync_WithMissingClosingBrace_ShouldThrowUnmatchedOpening()
        {
            // Arrange
            const string content = "example.com {\n    reverse_proxy localhost:8080\n";

            // Act
            Func<Task> act = async () => await _sut.ValidateCaddyfileAsync(content);

            // Assert
            await act.Should().ThrowAsync<CaddyOperationException>()
                .WithMessage("Invalid Caddyfile: unmatched opening braces");
        }

        /// <summary>
        /// Verifies that braces on comment lines are ignored by the brace count.
        /// </summary>
        [Fact]
        public async Task ValidateCaddyfileAsync_WithBracesInComments_ShouldIgnoreThem()
        {
            // Arrange
            const string content = "# example.com {  this comment opens a brace\n" +
                                   "example.com {\n" +
                                   "    # } stray closing brace in a comment\n" +
                                   "    reverse_proxy localhost:8080\n" +
                                   "}\n";

            // Act
            var result = await _sut.ValidateCaddyfileAsync(content);

            // Assert
            result.Should().BeTrue();
        }

        /// <summary>
        /// Verifies that CRLF line endings are handled and balanced content still validates.
        /// </summary>
        [Fact]
        public async Task ValidateCaddyfileAsync_WithCrlfLineEndings_ShouldReturnTrue()
        {
            // Arrange
            const string content = "example.com {\r\n    reverse_proxy localhost:8080\r\n}\r\n";

            // Act
            var result = await _sut.ValidateCaddyfileAsync(content);

            // Assert
            result.Should().BeTrue();
        }

        /// <summary>
        /// Verifies that a Caddy placeholder such as <c>{http.request.host}</c> inside a directive
        /// does not change the brace balance.
        /// </summary>
        [Fact]
        public async Task ValidateCaddyfileAsync_WithPlaceholderInDirective_ShouldReturnTrue()
        {
            // Arrange
            const string content = "example.com {\n    header X-Host {http.request.host}\n    reverse_proxy localhost:8080\n}\n";

            // Act
            var result = await _sut.ValidateCaddyfileAsync(content);

            // Assert
            result.Should().BeTrue();
        }

        #endregion
    }
}
