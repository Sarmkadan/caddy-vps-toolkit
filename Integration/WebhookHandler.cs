#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace CaddyVpsToolkit.Integration
{
    /// <summary>
    /// Webhook event types that can be triggered by the system
    /// </summary>
    public enum WebhookEventType
    {
        ServiceCreated,
        ServiceDeleted,
        ServiceStatusChanged,
        HealthCheckFailed,
        HealthCheckRecovered,
        ConfigurationUpdated
    }

    /// <summary>
    /// Webhook registration and delivery system.
    /// Allows external systems to be notified of important events.
    /// </summary>
    public interface IWebhookHandler
    {
        void Register(string url, WebhookEventType eventType);
        void Unregister(string url, WebhookEventType eventType);
        Task<bool> TriggerAsync(WebhookEventType eventType, object payload);
    }

    public sealed class WebhookHandler : IWebhookHandler
    {
        private readonly Dictionary<WebhookEventType, List<WebhookRegistration>> _registrations = new();
        private readonly object _sync = new();
        private readonly IHttpClient _httpClient;

        public WebhookHandler(IHttpClient httpClient)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        }

        public void Register(string url, WebhookEventType eventType)
        {
            Register(url, eventType, null);
        }

        /// <summary>
        /// Registers <paramref name="url"/> for <paramref name="eventType"/>. A repeated registration of the
        /// same URL for the same event is ignored, keeping the secret from the first registration.
        /// </summary>
        /// <param name="url">Absolute http or https URL.</param>
        /// <param name="eventType">Event to subscribe to.</param>
        /// <param name="secret">
        /// HMAC-SHA256 key. When <c>null</c>, deliveries carry no <c>X-Webhook-Signature</c> header.
        /// When set, it must not be empty or whitespace.
        /// </param>
        /// <exception cref="ArgumentException">The URL is empty or not an absolute http/https URL, or the secret is empty or whitespace.</exception>
        public void Register(string url, WebhookEventType eventType, string? secret)
        {
            ValidateUrl(url);

            if (secret is not null && string.IsNullOrWhiteSpace(secret))
                throw new ArgumentException("Secret cannot be empty or whitespace when provided", nameof(secret));

            lock (_sync)
            {
                if (!_registrations.TryGetValue(eventType, out var registrations))
                {
                    registrations = new List<WebhookRegistration>();
                    _registrations[eventType] = registrations;
                }

                if (registrations.Exists(r => r.Url == url))
                    return;

                registrations.Add(new WebhookRegistration(url, secret));
            }
        }

        public void Unregister(string url, WebhookEventType eventType)
        {
            if (string.IsNullOrEmpty(url))
                throw new ArgumentException("URL required", nameof(url));

            lock (_sync)
            {
                if (_registrations.TryGetValue(eventType, out var registrations))
                    registrations.RemoveAll(r => r.Url == url);
            }
        }

        /// <summary>
        /// Delivers the event to a snapshot of the registrations for <paramref name="eventType"/>, concurrently.
        /// Registrations changed during delivery do not affect the current call.
        /// </summary>
        /// <returns><c>true</c> if every delivery succeeded (or there were no registrations); <c>false</c> if any failed or threw.</returns>
        public async Task<bool> TriggerAsync(WebhookEventType eventType, object payload)
        {
            if (payload == null)
                throw new ArgumentNullException(nameof(payload));

            List<WebhookRegistration> snapshot;
            lock (_sync)
            {
                if (!_registrations.TryGetValue(eventType, out var registrations))
                    return true;

                snapshot = new List<WebhookRegistration>(registrations);
            }

            var timestamp = DateTime.UtcNow;
            var body = new WebhookPayload
            {
                EventType = eventType.ToString(),
                Timestamp = timestamp,
                Data = new Dictionary<string, object> { ["payload"] = payload }
            };
            var timestampHeader = new DateTimeOffset(timestamp).ToUnixTimeSeconds()
                .ToString(CultureInfo.InvariantCulture);

            var results = await Task.WhenAll(snapshot.Select(
                registration => DeliverAsync(registration, body, timestampHeader)));

            return results.All(delivered => delivered);
        }

        public List<string> GetRegistrations(WebhookEventType eventType)
        {
            lock (_sync)
            {
                return _registrations.TryGetValue(eventType, out var registrations)
                    ? registrations.Select(r => r.Url).ToList()
                    : new List<string>();
            }
        }

        private async Task<bool> DeliverAsync(WebhookRegistration registration, WebhookPayload body, string timestampHeader)
        {
            try
            {
                var headers = new Dictionary<string, string>
                {
                    ["X-Webhook-Event"] = body.EventType,
                    ["X-Webhook-Timestamp"] = timestampHeader
                };

                if (registration.Secret is not null)
                    headers["X-Webhook-Signature"] = "sha256=" + ComputeSignature(registration.Secret, body);

                var response = await _httpClient.PostAsync<object>(registration.Url, body, headers);
                return response.IsSuccess;
            }
            catch
            {
                return false;
            }
        }

        // HttpClientWrapper.PostAsync sends JsonSerializer.Serialize(data) with default options, and
        // WebhookPayload is the body it receives. Serializing the same instance with the same default
        // options here yields the identical UTF-8 bytes, so the signature matches the bytes on the wire.
        // Changing the serializer options in either place breaks verification by receivers.
        private static string ComputeSignature(string secret, WebhookPayload body)
        {
            var json = JsonSerializer.Serialize(body);
            var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(json));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static void ValidateUrl(string url)
        {
            if (string.IsNullOrEmpty(url))
                throw new ArgumentException("URL required", nameof(url));

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new ArgumentException("URL must be an absolute http or https URL", nameof(url));
        }

        private sealed record WebhookRegistration(string Url, string? Secret);
    }

    /// <summary>
    /// Standard webhook payload format
    /// </summary>
    public sealed class WebhookPayload
    {
        [JsonPropertyName("event_type")]
        public string EventType { get; set; }

        [JsonPropertyName("timestamp")]
        public DateTime Timestamp { get; set; }

        [JsonPropertyName("data")]
        public Dictionary<string, object> Data { get; set; }

        public WebhookPayload()
        {
            Data = new Dictionary<string, object>();
            Timestamp = DateTime.UtcNow;
        }
    }
}
