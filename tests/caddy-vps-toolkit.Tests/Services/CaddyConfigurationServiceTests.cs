#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
    /// Tests for the <see cref="CaddyConfigurationService"/> class.
    /// </summary>
    public sealed class CaddyConfigurationServiceTests
    {
        private readonly IServiceRepository _serviceRepositoryMock;
        private readonly ServiceManagementService _serviceManager;
        private readonly CaddyConfigurationService _sut;

        /// <summary>
        /// Initializes a new instance of the <see cref="CaddyConfigurationServiceTests"/> class.
        /// Sets up the necessary mocks and service instances for testing.
        /// </summary>
        public CaddyConfigurationServiceTests()
        {
            _serviceRepositoryMock = Substitute.For<IServiceRepository>();
            _serviceManager = new ServiceManagementService(_serviceRepositoryMock);
            _sut = new CaddyConfigurationService(_serviceManager);
        }

        /// <summary>
        /// Verifies that <see cref="CaddyConfigurationService.GenerateCaddyfileAsync(CaddyConfig, IEnumerable{CaddyRoute})"/>
        /// throws an <see cref="ArgumentNullException"/> when the global configuration is null.
        /// </summary>
        /// <returns>A task representing the asynchronous operation.</returns>
        [Fact]
        public async Task GenerateCaddyfileAsync_WithNullGlobalConfig_ShouldThrowArgumentNullException()
        {
            // Act
            Func<Task> act = async () => await _sut.GenerateCaddyfileAsync(null!, new List<CaddyRoute>());

            // Assert
            await act.Should().ThrowAsync<ArgumentNullException>();
        }

        /// <summary>
        /// Verifies that <see cref="CaddyConfigurationService.GenerateCaddyfileAsync(CaddyConfig, IEnumerable{CaddyRoute})"/>
        /// returns a non-empty Caddyfile string containing the expected route block and reverse proxy configuration
        /// when provided with valid inputs.
        /// </summary>
        /// <returns>A task representing the asynchronous operation.</returns>
        [Fact]
        public async Task GenerateCaddyfileAsync_WithValidInputs_ShouldReturnString()
        {
            // Arrange
            var config = new CaddyConfig { AdminEmail = "admin@example.com" };
            var routes = new List<CaddyRoute>
            {
                new CaddyRoute { Domain = "test.com", UpstreamUrl = "http://localhost:8080", IsActive = true }
            };

            // Act
            var result = await _sut.GenerateCaddyfileAsync(config, routes);

            // Assert
            result.Should().NotBeNullOrWhiteSpace();
            result.Should().Contain("test.com {");
            result.Should().Contain("reverse_proxy http://localhost:8080");
        }

        /// <summary>
        /// Verifies that <see cref="CaddyConfigurationService.GenerateRouteBlock(CaddyRoute)"/>
        /// throws an <see cref="ArgumentNullException"/> when the route argument is null.
        /// </summary>
        /// <returns>A task representing the asynchronous operation.</returns>
        [Fact]
        public void GenerateRouteBlock_WithNullRoute_ShouldThrowArgumentNullException()
        {
            // Act
            Action act = () => _sut.GenerateRouteBlock(null!);

            // Assert
            act.Should().Throw<ArgumentNullException>();
        }

        /// <summary>
        /// Verifies that <see cref="CaddyConfigurationService.GenerateRouteForService(ManagedService, string)"/>
        /// correctly creates a <see cref="CaddyRoute"/> with the expected domain and upstream URL
        /// when provided with a valid service and domain.
        /// </summary>
        /// <returns>A task representing the asynchronous operation.</returns>
        [Fact]
        public void GenerateRouteForService_WithValidService_ShouldCreateRoute()
        {
            // Arrange
            var service = new ManagedService { Id = Guid.NewGuid().ToString(), HostBinding = "127.0.0.1", Port = 5000 };
            
            // Act
            var result = _sut.GenerateRouteForService(service, "app.test.com");

            // Assert
            result.Should().NotBeNull();
            result.Domain.Should().Be("app.test.com");
            result.UpstreamUrl.Should().Be("http://127.0.0.1:5000");
        }

        /// <summary>
        /// Verifies that <see cref="CaddyConfigurationService.GenerateRouteForService(ManagedService, string)"/>
        /// throws an <see cref="ArgumentNullException"/> when the service argument is null.
        /// </summary>
        /// <returns>A task representing the asynchronous operation.</returns>
        [Fact]
        public void GenerateRouteForService_WithNullService_ShouldThrowArgumentNullException()
        {
            // Act
            Action act = () => _sut.GenerateRouteForService(null!, "domain.com");

            // Assert
            act.Should().Throw<ArgumentNullException>();
        }

        /// <summary>
        /// Verifies that <see cref="CaddyConfigurationService.ValidateCaddyfileAsync(string)"/>
        /// throws an <see cref="ArgumentException"/> when the provided Caddyfile content is empty.
        /// </summary>
        /// <returns>A task representing the asynchronous operation.</returns>
        [Fact]
        public async Task ValidateCaddyfileAsync_WithEmptyContent_ShouldThrowArgumentException()
        {
            // Act
            Func<Task> act = async () => await _sut.ValidateCaddyfileAsync(string.Empty);

            // Assert
            await act.Should().ThrowAsync<ArgumentException>();
        }

        /// <summary>
        /// Verifies that a route with a non-root path gets a <c>path</c> matcher of <c>&lt;path&gt;*</c>.
        /// </summary>
        [Fact]
        public void GenerateCaddyJsonAsync_WithNonRootPath_ShouldEmitPathMatcher()
        {
            // Arrange
            var routes = new List<CaddyRoute> { CreateJsonRoute("app.example.com", "/api") };

            // Act
            using var doc = JsonDocument.Parse(_sut.GenerateCaddyJsonAsync(new CaddyConfig(), routes));

            // Assert
            var match = JsonRoutes(doc)[0].GetProperty("match")[0];
            match.GetProperty("host")[0].GetString().Should().Be("app.example.com");
            match.GetProperty("path")[0].GetString().Should().Be("/api*");
        }

        /// <summary>
        /// Verifies that StripPath adds a <c>rewrite</c> handler with <c>strip_path_prefix</c> before the reverse proxy.
        /// </summary>
        [Fact]
        public void GenerateCaddyJsonAsync_WithStripPath_ShouldPrependRewriteHandler()
        {
            // Arrange
            var route = CreateJsonRoute("app.example.com", "/api");
            route.StripPath = true;

            // Act
            using var doc = JsonDocument.Parse(_sut.GenerateCaddyJsonAsync(new CaddyConfig(), new List<CaddyRoute> { route }));

            // Assert
            var handlers = JsonRoutes(doc)[0].GetProperty("handle");
            handlers.GetArrayLength().Should().Be(2);
            handlers[0].GetProperty("handler").GetString().Should().Be("rewrite");
            handlers[0].GetProperty("strip_path_prefix").GetString().Should().Be("/api");
            handlers[1].GetProperty("handler").GetString().Should().Be("reverse_proxy");
        }

        /// <summary>
        /// Verifies that custom headers and the preserved Host header are emitted as <c>headers.request.set</c>
        /// on the reverse-proxy handler, and that timeouts map to the HTTP transport.
        /// </summary>
        [Fact]
        public void GenerateCaddyJsonAsync_WithHeadersAndTimeout_ShouldEmitRequestSetAndTransport()
        {
            // Arrange
            var route = CreateJsonRoute("app.example.com", "/");
            route.PreserveHostHeader = true;
            route.TimeoutSeconds = 45;
            route.CustomHeaders["X-Env"] = "prod";

            // Act
            using var doc = JsonDocument.Parse(_sut.GenerateCaddyJsonAsync(new CaddyConfig(), new List<CaddyRoute> { route }));

            // Assert
            var proxy = JsonRoutes(doc)[0].GetProperty("handle")[0];
            var set = proxy.GetProperty("headers").GetProperty("request").GetProperty("set");
            set.GetProperty("X-Env")[0].GetString().Should().Be("prod");
            set.GetProperty("Host")[0].GetString().Should().Be("{http.request.host}");

            var transport = proxy.GetProperty("transport");
            transport.GetProperty("protocol").GetString().Should().Be("http");
            transport.GetProperty("read_timeout").GetString().Should().Be("45s");
            transport.GetProperty("write_timeout").GetString().Should().Be("45s");
        }

        /// <summary>
        /// Verifies that a route with a custom Host header does not also get a preserved Host property.
        /// </summary>
        [Fact]
        public void GenerateCaddyJsonAsync_WithCustomHostHeaderAndPreserveHost_ShouldEmitSingleHostEntry()
        {
            // Arrange
            var route = CreateJsonRoute("app.example.com", "/");
            route.PreserveHostHeader = true;
            route.CustomHeaders["Host"] = "internal.example";

            // Act
            using var doc = JsonDocument.Parse(_sut.GenerateCaddyJsonAsync(new CaddyConfig(), new List<CaddyRoute> { route }));

            // Assert
            var set = JsonRoutes(doc)[0].GetProperty("handle")[0].GetProperty("headers").GetProperty("request").GetProperty("set");
            set.GetProperty("Host")[0].GetString().Should().Be("internal.example");
            set.EnumerateObject().Count(p => p.Name == "Host").Should().Be(1);
        }

        /// <summary>
        /// Verifies that two routes on the same domain are emitted most-specific path first, with the bare-host
        /// route last, regardless of input order.
        /// </summary>
        [Fact]
        public void GenerateCaddyJsonAsync_WithSameDomainDifferentPaths_ShouldOrderBySpecificity()
        {
            // Arrange
            var routes = new List<CaddyRoute>
            {
                CreateJsonRoute("app.example.com", "/"),
                CreateJsonRoute("app.example.com", "/api"),
                CreateJsonRoute("app.example.com", "/api/v2"),
            };

            // Act
            using var doc = JsonDocument.Parse(_sut.GenerateCaddyJsonAsync(new CaddyConfig(), routes));

            // Assert
            var emitted = JsonRoutes(doc);
            emitted.GetArrayLength().Should().Be(3);
            emitted[0].GetProperty("match")[0].GetProperty("path")[0].GetString().Should().Be("/api/v2*");
            emitted[1].GetProperty("match")[0].GetProperty("path")[0].GetString().Should().Be("/api*");
            emitted[2].GetProperty("match")[0].TryGetProperty("path", out _).Should().BeFalse();
            emitted[2].GetProperty("terminal").GetBoolean().Should().BeTrue();
        }

        /// <summary>
        /// Verifies that inactive routes are not emitted.
        /// </summary>
        [Fact]
        public void GenerateCaddyJsonAsync_WithInactiveRoute_ShouldSkipIt()
        {
            // Arrange
            var inactive = CreateJsonRoute("off.example.com", "/");
            inactive.IsActive = false;
            var routes = new List<CaddyRoute> { CreateJsonRoute("on.example.com", "/"), inactive };

            // Act
            using var doc = JsonDocument.Parse(_sut.GenerateCaddyJsonAsync(new CaddyConfig(), routes));

            // Assert
            var emitted = JsonRoutes(doc);
            emitted.GetArrayLength().Should().Be(1);
            emitted[0].GetProperty("match")[0].GetProperty("host")[0].GetString().Should().Be("on.example.com");
        }

        /// <summary>
        /// Verifies that the dial address is derived from the scheme's default port when none is given and from
        /// the explicit port otherwise.
        /// </summary>
        [Theory]
        [InlineData("http://localhost:5001", "localhost:5001")]
        [InlineData("https://localhost:8443", "localhost:8443")]
        [InlineData("http://api.internal", "api.internal:80")]
        [InlineData("https://api.internal", "api.internal:443")]
        public void GenerateCaddyJsonAsync_WithUpstreamUrl_ShouldDeriveDialAddress(string upstreamUrl, string expectedDial)
        {
            // Arrange
            var routes = new List<CaddyRoute> { CreateJsonRoute("app.example.com", "/", upstreamUrl) };

            // Act
            using var doc = JsonDocument.Parse(_sut.GenerateCaddyJsonAsync(new CaddyConfig(), routes));

            // Assert
            var upstream = JsonRoutes(doc)[0].GetProperty("handle")[0].GetProperty("upstreams")[0];
            upstream.GetProperty("dial").GetString().Should().Be(expectedDial);
        }

        /// <summary>
        /// Verifies that a host-only route keeps the host matcher, has no path matcher, and proxies to the upstream.
        /// </summary>
        [Fact]
        public void GenerateCaddyJsonAsync_WithHostOnlyRoute_ShouldKeepHostMatcherAndUpstream()
        {
            // Arrange
            var routes = new List<CaddyRoute> { CreateJsonRoute("app.example.com", "/", "http://localhost:5001") };

            // Act
            using var doc = JsonDocument.Parse(_sut.GenerateCaddyJsonAsync(new CaddyConfig(), routes));

            // Assert
            var route = JsonRoutes(doc)[0];
            var match = route.GetProperty("match")[0];
            match.GetProperty("host")[0].GetString().Should().Be("app.example.com");
            match.TryGetProperty("path", out _).Should().BeFalse();

            var handler = route.GetProperty("handle")[0];
            handler.GetProperty("handler").GetString().Should().Be("reverse_proxy");
            handler.GetProperty("upstreams")[0].GetProperty("dial").GetString().Should().Be("localhost:5001");
            handler.TryGetProperty("headers", out _).Should().BeFalse();
        }

        /// <summary>
        /// Verifies that an active route that fails validation is rejected rather than emitted.
        /// </summary>
        [Fact]
        public void GenerateCaddyJsonAsync_WithInvalidActiveRoute_ShouldThrowValidationException()
        {
            // Arrange
            var route = CreateJsonRoute("app.example.com", "/");
            route.TimeoutSeconds = 0;

            // Act
            Action act = () => _sut.GenerateCaddyJsonAsync(new CaddyConfig(), new List<CaddyRoute> { route });

            // Assert
            act.Should().Throw<System.ComponentModel.DataAnnotations.ValidationException>();
        }

        private static CaddyRoute CreateJsonRoute(string domain, string path, string upstreamUrl = "http://localhost:5001") =>
            new CaddyRoute { Domain = domain, Path = path, UpstreamUrl = upstreamUrl, IsActive = true };

        private static JsonElement JsonRoutes(JsonDocument doc) =>
            doc.RootElement.GetProperty("apps").GetProperty("http").GetProperty("servers").GetProperty("default").GetProperty("routes");
    }
}
