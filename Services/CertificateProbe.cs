#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using CaddyVpsToolkit.Domain.Models;
using CaddyVpsToolkit.Results;

namespace CaddyVpsToolkit.Services
{
    /// <summary>
    /// Result of a certificate probe operation containing either the certificate info or error details.
    /// </summary>
    public sealed class CertificateProbeResult
    {
        /// <summary>The host that was probed.</summary>
        public string Host { get; init; } = string.Empty;

        /// <summary>The port that was probed.</summary>
        public int Port { get; init; }

        /// <summary>The SNI host name used during the TLS handshake.</summary>
        public string SniHost { get; init; } = string.Empty;

        /// <summary>Whether the probe succeeded and certificate data was retrieved.</summary>
        public bool IsSuccess { get; init; }

        /// <summary>The certificate information when the probe succeeded; null on failure.</summary>
        public SslCertificateInfo? Certificate { get; init; }

        /// <summary>Error message when the probe failed; null on success.</summary>
        public string? ErrorMessage { get; init; }

        /// <summary>Error code categorizing the failure; null on success.</summary>
        public string? ErrorCode { get; init; }

        /// <summary>UTC timestamp when the probe was performed.</summary>
        public DateTime ProbedAt { get; init; } = DateTime.UtcNow;

        /// <summary>Creates a successful probe result with certificate data.</summary>
        public static CertificateProbeResult Success(string host, int port, string sniHost, SslCertificateInfo certificate)
        {
            ArgumentException.ThrowIfNullOrEmpty(host);
            ArgumentNullException.ThrowIfNull(certificate);

            return new CertificateProbeResult
            {
                Host = host,
                Port = port,
                SniHost = sniHost,
                IsSuccess = true,
                Certificate = certificate,
                ProbedAt = DateTime.UtcNow
            };
        }

        /// <summary>Creates a failed probe result with error details.</summary>
        public static CertificateProbeResult Failure(string host, int port, string sniHost, string errorMessage, string errorCode)
        {
            ArgumentException.ThrowIfNullOrEmpty(host);
            ArgumentException.ThrowIfNullOrEmpty(errorMessage);
            ArgumentException.ThrowIfNullOrEmpty(errorCode);

            return new CertificateProbeResult
            {
                Host = host,
                Port = port,
                SniHost = sniHost,
                IsSuccess = false,
                ErrorMessage = errorMessage,
                ErrorCode = errorCode,
                ProbedAt = DateTime.UtcNow
            };
        }
    }

    /// <summary>
    /// Probes a remote endpoint via TLS and extracts certificate metadata without validating the chain.
    /// Designed for inspection purposes: retrieves ExpiresAt, NotBefore, Issuer, Subject, and SANs.
    /// </summary>
    public sealed class CertificateProbe
    {
        private const int DefaultHttpsPort = 443;
        private const int DefaultTimeoutMs = 10_000;

        /// <summary>
        /// Probes the specified host and port, retrieving the TLS certificate metadata.
        /// </summary>
        /// <param name="host">The host name or IP address to connect to.</param>
        /// <param name="port">The TCP port to connect to. Defaults to 443.</param>
        /// <param name="sniHost">The SNI host name to send during the TLS handshake. Defaults to <paramref name="host"/>.</param>
        /// <param name="timeout">The connection and handshake timeout. Defaults to 10 seconds.</param>
        /// <param name="cancellationToken">Cancellation token for the operation.</param>
        /// <returns>A <see cref="CertificateProbeResult"/> containing either the certificate data or error information.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="host"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException"><paramref name="host"/> is empty or <paramref name="port"/> is not in range 1-65535.</exception>
        public async Task<CertificateProbeResult> ProbeAsync(
            string host,
            int port = DefaultHttpsPort,
            string? sniHost = null,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(host);
            ArgumentException.ThrowIfNullOrEmpty(host);
            ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

            var effectiveSniHost = string.IsNullOrWhiteSpace(sniHost) ? host : sniHost;
            var effectiveTimeout = timeout ?? TimeSpan.FromMilliseconds(DefaultTimeoutMs);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(effectiveTimeout);

            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(host, port, cts.Token);

                using var ssl = new SslStream(
                    tcp.GetStream(),
                    leaveInnerStreamOpen: false,
                    RemoteCertificateValidationCallback);

                var sslOptions = new SslClientAuthenticationOptions
                {
                    TargetHost = effectiveSniHost,
                    RemoteCertificateValidationCallback = (_, _, _, _) => true
                };

                await ssl.AuthenticateAsClientAsync(sslOptions, cts.Token);

                var x509 = ssl.RemoteCertificate as X509Certificate2;
                if (x509 is null)
                {
                    return CertificateProbeResult.Failure(
                        host,
                        port,
                        effectiveSniHost,
                        "No certificate received from the remote endpoint.",
                        "NO_CERTIFICATE");
                }

                var sanList = ExtractSubjectAlternativeNames(x509);

                var certInfo = new SslCertificateInfo
                {
                    Domain = host,
                    Subject = x509.Subject,
                    Issuer = x509.Issuer,
                    IssuedAt = x509.NotBefore.ToUniversalTime(),
                    ExpiresAt = x509.NotAfter.ToUniversalTime(),
                    SubjectAlternativeNames = sanList
                };

                return CertificateProbeResult.Success(host, port, effectiveSniHost, certInfo);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                return CertificateProbeResult.Failure(
                    host,
                    port,
                    effectiveSniHost,
                    $"Connection or handshake timed out after {effectiveTimeout.TotalSeconds:F0} seconds.",
                    "TIMEOUT");
            }
            catch (SocketException ex)
            {
                return CertificateProbeResult.Failure(
                    host,
                    port,
                    effectiveSniHost,
                    $"Socket error: {ex.Message}",
                    "SOCKET_ERROR");
            }
            catch (System.Security.Authentication.AuthenticationException ex)
            {
                return CertificateProbeResult.Failure(
                    host,
                    port,
                    effectiveSniHost,
                    $"TLS handshake failed: {ex.Message}",
                    "TLS_HANDSHAKE_ERROR");
            }
            catch (Exception ex)
            {
                return CertificateProbeResult.Failure(
                    host,
                    port,
                    effectiveSniHost,
                    $"Unexpected error: {ex.Message}",
                    "UNEXPECTED_ERROR");
            }
        }

        /// <summary>
        /// Probes multiple endpoints in parallel and returns results for each.
        /// </summary>
        /// <param name="endpoints">Collection of (host, port, optional SNI host) tuples to probe.</param>
        /// <param name="timeout">The connection and handshake timeout per endpoint. Defaults to 10 seconds.</param>
        /// <param name="cancellationToken">Cancellation token for the operation.</param>
        /// <returns>A list of <see cref="CertificateProbeResult"/> for each endpoint.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="endpoints"/> is <see langword="null"/>.</exception>
        public async Task<IReadOnlyList<CertificateProbeResult>> ProbeMultipleAsync(
            IEnumerable<(string Host, int Port, string? SniHost)> endpoints,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(endpoints);

            var endpointList = endpoints.ToList();
            var tasks = endpointList.Select(e => ProbeAsync(e.Host, e.Port, e.SniHost, timeout, cancellationToken));
            var results = await Task.WhenAll(tasks);
            return results.ToList().AsReadOnly();
        }

        /// <summary>
        /// Callback that accepts all certificates without validation, enabling inspection of expired or self-signed certificates.
        /// </summary>
        private static bool RemoteCertificateValidationCallback(
            object sender,
            X509Certificate? certificate,
            X509Chain? chain,
            SslPolicyErrors sslPolicyErrors)
        {
            // Always return true to capture the certificate chain for inspection purposes.
            // The caller can inspect sslPolicyErrors via the result if needed.
            return true;
        }

        /// <summary>
        /// Extracts Subject Alternative Names (SANs) from the certificate.
        /// </summary>
        private static IEnumerable<string> ExtractSubjectAlternativeNames(X509Certificate2 certificate)
        {
            var sanList = new List<string>();

            try
            {
                var sanExtension = certificate.Extensions["2.5.29.17"]; // Subject Alternative Name OID
                if (sanExtension is null)
                {
                    return sanList;
                }

                var asnData = sanExtension.RawData;
                if (asnData is null || asnData.Length == 0)
                {
                    return sanList;
                }

                // Parse the ASN.1 encoded SAN extension
                // Format: SEQUENCE OF GeneralName
                // GeneralName: [2] IA5String for DNS names, [7] IA5String for IP addresses
                var reader = new Asn1Reader(asnData);
                if (reader.MoveNext() && reader.Tag == 0x30) // SEQUENCE
                {
                    var sequenceData = reader.GetPayload();
                    var seqReader = new Asn1Reader(sequenceData);
                    while (seqReader.MoveNext())
                    {
                        // DNS name (tag 0x82 = context-specific 2)
                        if (seqReader.Tag == 0x82)
                        {
                            var dnsName = System.Text.Encoding.ASCII.GetString(seqReader.GetPayload());
                            sanList.Add(dnsName);
                        }
                        // IP address (tag 0x87 = context-specific 7)
                        else if (seqReader.Tag == 0x87)
                        {
                            var ipBytes = seqReader.GetPayload();
                            if (ipBytes.Length == 4 || ipBytes.Length == 16)
                            {
                                var ip = new System.Net.IPAddress(ipBytes);
                                sanList.Add(ip.ToString());
                            }
                        }
                    }
                }
            }
            catch
            {
                // If SAN parsing fails, return empty list rather than throwing
            }

            return sanList;
        }

        /// <summary>
        /// Minimal ASN.1 reader for parsing SAN extension data.
        /// </summary>
        private sealed class Asn1Reader
        {
            private readonly byte[] _data;
            private int _offset;

            public byte Tag { get; private set; }
            public int Length { get; private set; }

            public Asn1Reader(byte[] data)
            {
                _data = data;
                _offset = 0;
            }

            public bool MoveNext()
            {
                if (_offset >= _data.Length)
                    return false;

                Tag = _data[_offset++];
                Length = ReadLength();
                return true;
            }

            public byte[] GetPayload()
            {
                if (_offset + Length > _data.Length)
                    return Array.Empty<byte>();

                var payload = new byte[Length];
                Array.Copy(_data, _offset, payload, 0, Length);
                _offset += Length;
                return payload;
            }

            private int ReadLength()
            {
                if (_offset >= _data.Length)
                    return 0;

                var first = _data[_offset++];
                if ((first & 0x80) == 0)
                    return first;

                var lengthBytes = first & 0x0F;
                if (lengthBytes > 4 || _offset + lengthBytes > _data.Length)
                    return 0;

                int length = 0;
                for (int i = 0; i < lengthBytes; i++)
                {
                    length = (length << 8) | _data[_offset++];
                }
                return length;
            }
        }
    }
}