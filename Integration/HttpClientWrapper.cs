#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using CaddyVpsToolkit.Utilities;

namespace CaddyVpsToolkit.Integration
{
    /// <summary>
    /// Wrapper around HttpClient with built‑in retry, timeout, and error handling.
    /// Abstracts HTTP communication for cleaner service code.
    /// </summary>
    public interface IHttpClient
    {
        Task<HttpResponse<T>> GetAsync<T>(string url, Dictionary<string, string>? headers = null);
        Task<HttpResponse<T>> PostAsync<T>(string url, object data, Dictionary<string, string>? headers = null);
        Task<HttpResponse<T>> PutAsync<T>(string url, object data, Dictionary<string, string>? headers = null);
        Task<HttpResponse<string>> DeleteAsync(string url, Dictionary<string, string>? headers = null);
    }

    public sealed class HttpClientWrapper : IHttpClient, IDisposable
    {
        private const int DefaultTimeoutMs = 30_000;

        private static readonly HashSet<string> ContentHeaderNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Allow", "Content-Disposition", "Content-Encoding", "Content-Language", "Content-Length",
            "Content-Location", "Content-MD5", "Content-Range", "Content-Type", "Expires", "Last-Modified"
        };

        private readonly HttpClient _client;
        private readonly IRetryPolicy _retryPolicy;
        private readonly int _timeoutMs;

        /// <summary>
        /// Primary constructor that receives a fully configured <see cref="HttpClientWrapperOptions"/>
        /// instance. This moves the previously hard‑coded timeout and retry policy into a
        /// strongly‑typed options class that can be bound from configuration.
        /// </summary>
        /// <param name="options">Configuration options; if <c>null</c>, defaults are used.</param>
        public HttpClientWrapper(HttpClientWrapperOptions? options = null)
            : this(new HttpClient(), options)
        {
        }

        /// <summary>
        /// Test seam that sends requests through <paramref name="handler"/> instead of the network.
        /// </summary>
        /// <param name="handler">Message handler that receives every request; not disposed by this wrapper.</param>
        /// <param name="options">Configuration options; if <c>null</c>, defaults are used.</param>
        internal HttpClientWrapper(HttpMessageHandler handler, HttpClientWrapperOptions? options = null)
            : this(new HttpClient(handler), options)
        {
        }

        private HttpClientWrapper(HttpClient client, HttpClientWrapperOptions? options)
        {
            var opts = options ?? new HttpClientWrapperOptions();

            _timeoutMs = opts.TimeoutMs;
            _retryPolicy = opts.RetryPolicy ?? new NoRetryPolicy();

            _client = client;
            _client.Timeout = TimeSpan.FromMilliseconds(_timeoutMs);
        }

        /// <summary>
        /// Releases the underlying <see cref="HttpClient"/>. Safe to call more than once.
        /// </summary>
        public void Dispose() => _client.Dispose();

        /// <summary>
        /// Backward‑compatible overload that mirrors the original signature.
        /// It forwards to the options‑based constructor, preserving existing call‑sites.
        /// </summary>
        /// <param name="timeoutMs">Timeout in milliseconds (default 30 000).</param>
        /// <param name="retryPolicy">Retry policy; if <c>null</c>, a <see cref="NoRetryPolicy"/> is used.</param>
        public HttpClientWrapper(int timeoutMs = DefaultTimeoutMs, IRetryPolicy? retryPolicy = null)
            : this(new HttpClientWrapperOptions { TimeoutMs = timeoutMs, RetryPolicy = retryPolicy })
        {
        }

        public async Task<HttpResponse<T>> GetAsync<T>(
            string url,
            Dictionary<string, string>? headers = null)
        {
            if (url == null)
                throw new ArgumentNullException(nameof(url));
            if (string.IsNullOrWhiteSpace(url))
                throw new ArgumentException("URL cannot be empty", nameof(url));
            ValidateHeaders(headers);
            return await SendAsync<T>(() => CreateRequest(HttpMethod.Get, url, headers));
        }

        public async Task<HttpResponse<T>> PostAsync<T>(
            string url,
            object data,
            Dictionary<string, string>? headers = null)
        {
            if (url == null)
                throw new ArgumentNullException(nameof(url));
            if (string.IsNullOrWhiteSpace(url))
                throw new ArgumentException("URL cannot be empty", nameof(url));
            ValidateHeaders(headers);
            return await SendAsync<T>(() => CreateRequest(HttpMethod.Post, url, headers, CreateJsonContent(data)));
        }

        public async Task<HttpResponse<T>> PutAsync<T>(
            string url,
            object data,
            Dictionary<string, string>? headers = null)
        {
            if (url == null)
                throw new ArgumentNullException(nameof(url));
            if (string.IsNullOrWhiteSpace(url))
                throw new ArgumentException("URL cannot be empty", nameof(url));
            ValidateHeaders(headers);
            return await SendAsync<T>(() => CreateRequest(HttpMethod.Put, url, headers, CreateJsonContent(data)));
        }

        public async Task<HttpResponse<string>> DeleteAsync(
            string url,
            Dictionary<string, string>? headers = null)
        {
            if (url == null)
                throw new ArgumentNullException(nameof(url));
            if (string.IsNullOrWhiteSpace(url))
                throw new ArgumentException("URL cannot be empty", nameof(url));
            ValidateHeaders(headers);
            return await SendAsync<string>(() => CreateRequest(HttpMethod.Delete, url, headers));
        }

        /// <summary>
        /// Validates headers before any retry attempt, so caller errors surface as exceptions
        /// instead of being folded into a failed <see cref="HttpResponse{T}"/>.
        /// </summary>
        private static void ValidateHeaders(Dictionary<string, string>? headers)
        {
            if (headers is null)
                return;

            foreach (var kvp in headers)
            {
                if (kvp.Value == null)
                    throw new ArgumentException("Header value cannot be null", nameof(kvp.Value));
            }
        }

        private static HttpContent CreateJsonContent(object data)
        {
            return new StringContent(
                JsonSerializer.Serialize(data),
                System.Text.Encoding.UTF8,
                "application/json"
            );
        }

        private static HttpRequestMessage CreateRequest(
            HttpMethod method,
            string url,
            Dictionary<string, string>? headers,
            HttpContent? content = null)
        {
            var request = new HttpRequestMessage(method, url) { Content = content };

            if (headers is not null)
            {
                foreach (var kvp in headers)
                {
                    // Headers.Add throws for content headers, so route those to the content when there is one.
                    if (content is not null && ContentHeaderNames.Contains(kvp.Key))
                    {
                        content.Headers.Remove(kvp.Key);
                        content.Headers.TryAddWithoutValidation(kvp.Key, kvp.Value);
                    }
                    else
                    {
                        request.Headers.TryAddWithoutValidation(kvp.Key, kvp.Value);
                    }
                }
            }

            return request;
        }

        /// <summary>
        /// Sends a freshly built request on each attempt. Transient statuses are raised as
        /// <see cref="TransientStatusException"/> so the retry policy sees them.
        /// </summary>
        private Task<HttpResponse<T>> SendAsync<T>(Func<HttpRequestMessage> createRequest)
        {
            return ExecuteAsync<T>(async () =>
            {
                using var request = createRequest();
                using var response = await _client.SendAsync(request);
                var parsed = await ParseResponse<T>(response);

                if (IsTransientStatus(parsed.StatusCode))
                    throw new TransientStatusException(parsed);

                return parsed;
            });
        }

        private static bool IsTransientStatus(int statusCode)
        {
            return (HttpStatusCode)statusCode is HttpStatusCode.RequestTimeout
                or HttpStatusCode.TooManyRequests
                or HttpStatusCode.InternalServerError
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout;
        }

        private async Task<HttpResponse<T>> ParseResponse<T>(HttpResponseMessage response)
        {
            var content = await response.Content.ReadAsStringAsync();
            var statusCode = (int)response.StatusCode;
            var statusError = response.IsSuccessStatusCode ? null : DescribeStatus(response);

            try
            {
                T? data = default;
                if (typeof(T) == typeof(string))
                    data = (T)(object)content;
                else if (!string.IsNullOrWhiteSpace(content))
                    data = JsonSerializer.Deserialize<T>(content);

                return new HttpResponse<T>
                {
                    StatusCode = statusCode,
                    IsSuccess = response.IsSuccessStatusCode,
                    Data = data,
                    Error = statusError,
                    RawContent = content
                };
            }
            catch (Exception ex)
            {
                // A parse failure must not hide the real status of a non-success response.
                return new HttpResponse<T>
                {
                    StatusCode = statusCode,
                    IsSuccess = false,
                    Error = statusError ?? ex.Message,
                    RawContent = content
                };
            }
        }

        private static string DescribeStatus(HttpResponseMessage response)
        {
            return $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();
        }

        private async Task<HttpResponse<T>> ExecuteAsync<T>(Func<Task<HttpResponse<T>>> operation)
        {
            try
            {
                return await _retryPolicy.ExecuteAsync(operation);
            }
            catch (TransientStatusException ex) when (ex.Response is HttpResponse<T> last)
            {
                // Retries are exhausted (or none configured): report the last real response.
                return last;
            }
            catch (Exception ex)
            {
                return new HttpResponse<T>
                {
                    IsSuccess = false,
                    Error = ex.Message
                };
            }
        }

        /// <summary>
        /// Internal signal that a response carried a transient status code.
        /// </summary>
        private sealed class TransientStatusException : Exception
        {
            public TransientStatusException(object response)
                : base("Transient HTTP status")
            {
                Response = response;
            }

            /// <summary>The parsed <c>HttpResponse&lt;T&gt;</c> to return when retries stop.</summary>
            public object Response { get; }
        }
    }

    /// <summary>
    /// HTTP response wrapper with status, data, and error information
    /// </summary>
    public sealed class HttpResponse<T>
    {
        public int StatusCode { get; set; }
        public bool IsSuccess { get; set; }
        public T? Data { get; set; }
        public string? Error { get; set; }
        public string? RawContent { get; set; }
    }
}
