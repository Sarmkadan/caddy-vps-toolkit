#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using CaddyVpsToolkit.Integration;
using FluentAssertions;
using Xunit;

namespace CaddyVpsToolkit.Tests
{
    [Trait("Category", "Unit")]
    public class WebhookHandlerTests
    {
        private const string Url = "https://hooks.example.com/a";

        [Fact]
        public async Task TriggerAsync_WithSecret_SignsExactBodyBytesWithHmacSha256()
        {
            const string secret = "test-secret";
            var http = new FakeHttpClient();
            var handler = new WebhookHandler(http);
            handler.Register(Url, WebhookEventType.ServiceCreated, secret);

            var delivered = await handler.TriggerAsync(WebhookEventType.ServiceCreated, new { Name = "svc" });

            delivered.Should().BeTrue();
            var delivery = http.Deliveries.Should().ContainSingle().Subject;
            delivery.Headers.Should().ContainKey("X-Webhook-Signature");

            // Independent check: HMAC over the UTF-8 JSON that is sent on the wire.
            var json = JsonSerializer.Serialize(delivery.Body);
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
            var expected = "sha256=" + Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
            delivery.Headers!["X-Webhook-Signature"].Should().Be(expected);
        }

        [Fact]
        public async Task TriggerAsync_SendsSnakeCaseBodyAndEventHeaders()
        {
            var http = new FakeHttpClient();
            var handler = new WebhookHandler(http);
            handler.Register(Url, WebhookEventType.ServiceCreated, "test-secret");

            await handler.TriggerAsync(WebhookEventType.ServiceCreated, new { Name = "svc" });

            var delivery = http.Deliveries.Should().ContainSingle().Subject;
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(delivery.Body));
            doc.RootElement.TryGetProperty("event_type", out var eventType).Should().BeTrue();
            eventType.GetString().Should().Be("ServiceCreated");
            doc.RootElement.TryGetProperty("timestamp", out _).Should().BeTrue();
            doc.RootElement.TryGetProperty("data", out var data).Should().BeTrue();
            data.TryGetProperty("payload", out _).Should().BeTrue();

            delivery.Headers!["X-Webhook-Event"].Should().Be("ServiceCreated");
            long.TryParse(delivery.Headers["X-Webhook-Timestamp"], NumberStyles.None, CultureInfo.InvariantCulture, out _)
                .Should().BeTrue();
        }

        [Fact]
        public async Task TriggerAsync_WithoutSecret_OmitsSignatureHeader()
        {
            var http = new FakeHttpClient();
            var handler = new WebhookHandler(http);
            handler.Register(Url, WebhookEventType.ServiceCreated);

            var delivered = await handler.TriggerAsync(WebhookEventType.ServiceCreated, new { Name = "svc" });

            delivered.Should().BeTrue();
            var delivery = http.Deliveries.Should().ContainSingle().Subject;
            delivery.Headers.Should().NotContainKey("X-Webhook-Signature");
        }

        [Fact]
        public async Task TriggerAsync_OneFailingEndpoint_DoesNotBlockOthers()
        {
            const string failing = "https://hooks.example.com/fail";
            const string okOne = "https://hooks.example.com/ok1";
            const string okTwo = "https://hooks.example.com/ok2";
            var http = new FakeHttpClient
            {
                Respond = url => url == failing
                    ? throw new InvalidOperationException("endpoint down")
                    : Task.FromResult(true)
            };
            var handler = new WebhookHandler(http);
            handler.Register(failing, WebhookEventType.HealthCheckFailed);
            handler.Register(okOne, WebhookEventType.HealthCheckFailed);
            handler.Register(okTwo, WebhookEventType.HealthCheckFailed);

            var delivered = await handler.TriggerAsync(WebhookEventType.HealthCheckFailed, new { Service = "x" });

            delivered.Should().BeFalse();
            http.Deliveries.Select(d => d.Url).Should().BeEquivalentTo(new[] { failing, okOne, okTwo });
        }

        [Fact]
        public async Task TriggerAsync_RegisterDuringDelivery_DoesNotThrow()
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var http = new FakeHttpClient
            {
                Respond = async url =>
                {
                    if (url == Url)
                    {
                        entered.TrySetResult();
                        await release.Task;
                    }
                    return true;
                }
            };
            var handler = new WebhookHandler(http);
            handler.Register(Url, WebhookEventType.ConfigurationUpdated);

            var trigger = handler.TriggerAsync(WebhookEventType.ConfigurationUpdated, new { Rev = 1 });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var register = () => handler.Register("https://hooks.example.com/b", WebhookEventType.ConfigurationUpdated);
            register.Should().NotThrow();

            release.SetResult();
            var delivered = await trigger.WaitAsync(TimeSpan.FromSeconds(5));

            delivered.Should().BeTrue();
            // The in-flight delivery works from a snapshot, so the new URL is not part of this call.
            http.Deliveries.Select(d => d.Url).Should().ContainSingle().Which.Should().Be(Url);
            handler.GetRegistrations(WebhookEventType.ConfigurationUpdated).Should()
                .BeEquivalentTo(new[] { Url, "https://hooks.example.com/b" });
        }

        [Fact]
        public async Task Register_DuplicateUrl_IsIgnored()
        {
            var http = new FakeHttpClient();
            var handler = new WebhookHandler(http);
            handler.Register(Url, WebhookEventType.ServiceDeleted);
            handler.Register(Url, WebhookEventType.ServiceDeleted, "late-secret");

            handler.GetRegistrations(WebhookEventType.ServiceDeleted).Should().ContainSingle();
            await handler.TriggerAsync(WebhookEventType.ServiceDeleted, new { });

            var delivery = http.Deliveries.Should().ContainSingle().Subject;
            delivery.Headers.Should().NotContainKey("X-Webhook-Signature");
        }

        [Fact]
        public async Task Unregister_StopsDelivery()
        {
            var http = new FakeHttpClient();
            var handler = new WebhookHandler(http);
            handler.Register(Url, WebhookEventType.ServiceStatusChanged, "test-secret");
            handler.Unregister(Url, WebhookEventType.ServiceStatusChanged);

            var delivered = await handler.TriggerAsync(WebhookEventType.ServiceStatusChanged, new { });

            delivered.Should().BeTrue();
            http.Deliveries.Should().BeEmpty();
        }

        [Theory]
        [InlineData("ftp://hooks.example.com/a")]
        [InlineData("file:///etc/passwd")]
        [InlineData("/relative/path")]
        public void Register_NonHttpUrl_Throws(string url)
        {
            var handler = new WebhookHandler(new FakeHttpClient());

            var act = () => handler.Register(url, WebhookEventType.ServiceCreated);

            act.Should().Throw<ArgumentException>();
        }

        private sealed record Delivery(string Url, object Body, Dictionary<string, string>? Headers);

        private sealed class FakeHttpClient : IHttpClient
        {
            private readonly ConcurrentQueue<Delivery> _deliveries = new();

            /// <summary>Decides the outcome of each POST: <c>true</c> for success, a fault for an exception.</summary>
            public Func<string, Task<bool>> Respond { get; init; } = _ => Task.FromResult(true);

            public IReadOnlyCollection<Delivery> Deliveries => _deliveries.ToArray();

            public async Task<HttpResponse<T>> PostAsync<T>(string url, object data, Dictionary<string, string>? headers = null)
            {
                _deliveries.Enqueue(new Delivery(url, data, headers));
                var ok = await Respond(url);
                return new HttpResponse<T> { IsSuccess = ok, StatusCode = ok ? 200 : 500 };
            }

            public Task<HttpResponse<T>> GetAsync<T>(string url, Dictionary<string, string>? headers = null)
                => throw new NotSupportedException();

            public Task<HttpResponse<T>> PutAsync<T>(string url, object data, Dictionary<string, string>? headers = null)
                => throw new NotSupportedException();

            public Task<HttpResponse<string>> DeleteAsync(string url, Dictionary<string, string>? headers = null)
                => throw new NotSupportedException();
        }
    }
}
