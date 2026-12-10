#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CaddyVpsToolkit.Integration;
using CaddyVpsToolkit.Utilities;
using FluentAssertions;
using Xunit;

namespace CaddyVpsToolkit.Tests
{
    [Trait("Category", "Unit")]
    public class HttpClientWrapperTests
    {
        private sealed record Ack(bool Ok);

        [Fact]
        public async Task PostAsync_EmptyNoContent_ReportsSuccessWithDefaultData()
        {
            using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
            using var client = new HttpClientWrapper(handler);

            var result = await client.PostAsync<object>("http://localhost/hook", new { Event = "x" });

            result.IsSuccess.Should().BeTrue();
            result.StatusCode.Should().Be(204);
            result.Data.Should().BeNull();
            result.Error.Should().BeNull();
        }

        [Fact]
        public async Task GetAsync_NonJsonServerError_KeepsStatusAndReportsStatusAsError()
        {
            using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("<html>oops</html>")
            });
            using var client = new HttpClientWrapper(handler, new HttpClientWrapperOptions
            {
                RetryPolicy = new NoRetryPolicy()
            });

            var result = await client.GetAsync<Ack>("http://localhost/status");

            result.IsSuccess.Should().BeFalse();
            result.StatusCode.Should().Be(500);
            result.RawContent.Should().Be("<html>oops</html>");
            result.Error.Should().Contain("500");
            result.Error.Should().NotContain("JsonException");
        }

        [Fact]
        public async Task PostAsync_ServiceUnavailableThenOk_RetriesAndSucceeds()
        {
            using var handler = new StubHandler(attempt => attempt == 1
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"Ok\":true}")
                });
            using var client = new HttpClientWrapper(handler, new HttpClientWrapperOptions
            {
                RetryPolicy = new ExponentialBackoffRetryPolicy(maxRetries: 3, initialDelayMs: 1)
            });

            var result = await client.PostAsync<Ack>("http://localhost/hook", new { Event = "x" });

            handler.CallCount.Should().Be(2);
            result.IsSuccess.Should().BeTrue();
            result.StatusCode.Should().Be(200);
            result.Data.Should().NotBeNull();
            result.Data!.Ok.Should().BeTrue();
        }

        [Fact]
        public async Task GetAsync_TransientStatusRetriesExhausted_ReturnsLastResponse()
        {
            using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("busy")
            });
            using var client = new HttpClientWrapper(handler, new HttpClientWrapperOptions
            {
                RetryPolicy = new ExponentialBackoffRetryPolicy(maxRetries: 2, initialDelayMs: 1)
            });

            var result = await client.GetAsync<string>("http://localhost/status");

            handler.CallCount.Should().Be(3);
            result.IsSuccess.Should().BeFalse();
            result.StatusCode.Should().Be(503);
            result.RawContent.Should().Be("busy");
            result.Error.Should().Contain("503");
        }

        [Fact]
        public async Task GetAsync_TransportExceptionRetriesExhausted_ReturnsFailedResponse()
        {
            using var handler = new StubHandler(_ => throw new HttpRequestException("boom"));
            using var client = new HttpClientWrapper(handler, new HttpClientWrapperOptions
            {
                RetryPolicy = new ExponentialBackoffRetryPolicy(maxRetries: 2, initialDelayMs: 1)
            });

            var result = await client.GetAsync<string>("http://localhost/status");

            handler.CallCount.Should().Be(3);
            result.IsSuccess.Should().BeFalse();
            result.Error.Should().Contain("boom");
        }

        [Fact]
        public async Task PostAsync_NullHeaderValue_ThrowsArgumentException()
        {
            using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
            using var client = new HttpClientWrapper(handler);
            var headers = new System.Collections.Generic.Dictionary<string, string>
            {
                ["X-Token"] = null!
            };

            var act = () => client.PostAsync<object>("http://localhost/hook", new { }, headers);

            await act.Should().ThrowAsync<ArgumentException>();
            handler.CallCount.Should().Be(0);
        }

        [Fact]
        public async Task PostAsync_ContentTypeHeader_AppliedToContentWithoutThrowing()
        {
            using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
            using var client = new HttpClientWrapper(handler);
            var headers = new System.Collections.Generic.Dictionary<string, string>
            {
                ["Content-Type"] = "text/plain"
            };

            var result = await client.PostAsync<object>("http://localhost/hook", new { }, headers);

            result.IsSuccess.Should().BeTrue();
            handler.LastContentType.Should().Be("text/plain");
        }

        /// <summary>
        /// Message handler that returns a response built from the 1-based attempt number.
        /// </summary>
        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<int, HttpResponseMessage> _respond;

            public StubHandler(Func<int, HttpResponseMessage> respond)
            {
                _respond = respond;
            }

            public int CallCount { get; private set; }

            public string? LastContentType { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                CallCount++;
                LastContentType = request.Content?.Headers.ContentType?.ToString();
                return Task.FromResult(_respond(CallCount));
            }
        }
    }
}
