#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using CaddyVpsToolkit.Core;
using CaddyVpsToolkit.Domain.Models;
using CaddyVpsToolkit.Utilities;

namespace CaddyVpsToolkit.Services
{
    /// <summary>
    /// Service for generating and managing Caddy reverse proxy configurations.
    /// </summary>
    public class CaddyConfigurationService
    {
        private readonly ServiceManagementService _serviceManager;

        /// <summary>
        /// Initializes a new instance of the <see cref="CaddyConfigurationService"/> class.
        /// </summary>
        /// <param name="serviceManager">The service manager.</param>
        protected CaddyConfigurationService() { }
        public CaddyConfigurationService(ServiceManagementService serviceManager)
        {
            _serviceManager = serviceManager ?? throw new ArgumentNullException(nameof(serviceManager));
        }

        /// <summary>
        /// Generate Caddyfile content for all services with routes.
        /// </summary>
        /// <param name="globalConfig">The global Caddy configuration.</param>
        /// <param name="routes">The list of Caddy routes.</param>
        /// <returns>The generated Caddyfile content.</returns>
        public async Task<string> GenerateCaddyfileAsync(CaddyConfig globalConfig, List<CaddyRoute> routes)
        {
            if (globalConfig is null)
                throw new ArgumentNullException(nameof(globalConfig));

            if (routes is null)
                routes = new List<CaddyRoute>();

            globalConfig.Validate();
            globalConfig.SetDefaultValues();

        // Detect route conflicts before generating configuration
        DetectRouteConflicts(routes);

            var sb = new StringBuilder();

            // Global configuration
            sb.AppendLine(globalConfig.GenerateCaddyfileGlobals());
            sb.AppendLine();

            // Generate route blocks
            var activeRoutes = routes.Where(r => r.IsActive).ToList();
            foreach (var route in activeRoutes)
            {
                route.Validate();
                sb.AppendLine(GenerateRouteBlock(route));
            }

            if (activeRoutes.Count == 0)
            {
                sb.AppendLine("# No active routes configured");
            }

            return sb.ToString();
        }

    /// <summary>
    /// Detects and reports route conflicts where two or more CaddyRoute entries have identical
    /// host+path matchers. A conflict occurs when two routes have the same Domain and Path combination.
    /// Throws a descriptive exception listing all conflicting routes.
    /// </summary>
    /// <param name="routes">The list of Caddy routes to check for conflicts.</param>
    /// <exception cref="CaddyOperationException">Thrown when route conflicts are detected.</exception>
    private void DetectRouteConflicts(List<CaddyRoute> routes)
    {
        if (routes == null || routes.Count == 0)
            return;

        var activeRoutes = routes.Where(r => r.IsActive).ToList();

        // Group routes by their matcher key (Domain + Path). Paths are case-sensitive; domains are
        // DNS names and compare case-insensitively.
        var routeGroups = activeRoutes
            .GroupBy(r => r.Path ?? "/")
            .SelectMany(pathGroup => pathGroup
                .GroupBy(r => r.Domain, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => (Domain: g.Key, Path: pathGroup.Key, Routes: g.ToList())))
            .ToList();

        if (routeGroups.Count == 0)
            return;

        // Build conflict report
        var conflictReport = new StringBuilder();
        conflictReport.AppendLine("Route conflict detected: Multiple routes share the same host+path matcher.");
        conflictReport.AppendLine("Conflicts must be resolved before applying configuration.");
        conflictReport.AppendLine();

        foreach (var group in routeGroups)
        {
            conflictReport.AppendLine($"Conflict for: {group.Domain}{group.Path}");
            conflictReport.AppendLine("  Routes:");

            foreach (var route in group.Routes)
            {
                var routeInfo = $"    - Route ID: {route.Id ?? "(none)"}";
                if (!string.IsNullOrWhiteSpace(route.ServiceId))
                    routeInfo += $", Service ID: {route.ServiceId}";
                routeInfo += $", Upstream: {route.UpstreamUrl ?? "(none)"}";
                conflictReport.AppendLine(routeInfo);
            }
            conflictReport.AppendLine();
        }

        throw new CaddyOperationException(conflictReport.ToString().Trim());
    }
        /// <summary>
        /// Write Caddyfile to disk.
        /// When <paramref name="dryRun"/> is <c>true</c>, the content that would be written is
        /// printed to stdout and no file is modified — safe to use on production servers before
        /// committing a configuration change.
        /// </summary>
        /// <param name="content">The Caddyfile content.</param>
        /// <param name="filePath">The file path to write to.</param>
        /// <param name="dryRun">Whether to perform a dry run.</param>
        /// <returns>True if the write (or dry run) was successful.</returns>
        public async Task<bool> WriteCaddyfileAsync(string content, string filePath = null, bool dryRun = false)
        {
            if (string.IsNullOrWhiteSpace(content))
                throw new ArgumentException("Content cannot be empty", nameof(content));

            filePath = filePath ?? PathUtilities.SafeCombine(AppConstants.CaddyConfigDirectory, AppConstants.CaddyfileName);

            if (dryRun)
            {
                Console.WriteLine($"[dry-run] Would write Caddyfile to: {filePath}");
                Console.WriteLine("[dry-run] --- begin generated content ---");

                var existingContent = File.Exists(filePath)
                    ? await File.ReadAllTextAsync(filePath)
                    : null;

                if (existingContent is not null)
                    PrintDiff(existingContent, content, filePath);
                else
                    Console.WriteLine(content);

                Console.WriteLine("[dry-run] --- end generated content ---");
                return true;
            }

            try
            {
                var directory = Path.GetDirectoryName(filePath);
                if (!Directory.Exists(directory))
                    Directory.CreateDirectory(directory);

                await File.WriteAllTextAsync(filePath, content);
                return true;
            }
            catch (Exception ex)
            {
                throw new CaddyOperationException($"Failed to write Caddyfile: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Print a simple line-level diff between <paramref name="oldContent"/> and <paramref name="newContent"/>.
        /// </summary>
        /// <param name="oldContent">The old content.</param>
        /// <param name="newContent">The new content.</param>
        /// <param name="filePath">The file path.</param>
        private static void PrintDiff(string oldContent, string newContent, string filePath)
        {
            var oldLines = oldContent.Split('\n');
            var newLines = newContent.Split('\n');
            var maxLen = Math.Max(oldLines.Length, newLines.Length);

            Console.WriteLine($"[dry-run] diff {filePath}");
            for (int i = 0; i < maxLen; i++)
            {
                var oldLine = i < oldLines.Length ? oldLines[i] : null;
                var newLine = i < newLines.Length ? newLines[i] : null;

                if (oldLine == newLine) continue;

                if (oldLine is not null)
                    Console.WriteLine($"-{oldLine}");
                if (newLine is not null)
                    Console.WriteLine($"+{newLine}");
            }
        }

        /// <summary>
        /// Read Caddyfile from disk.
        /// </summary>
        /// <param name="filePath">The file path to read from.</param>
        /// <returns>The Caddyfile content.</returns>
        public async Task<string> ReadCaddyfileAsync(string filePath = null)
        {
            filePath = filePath ?? PathUtilities.SafeCombine(AppConstants.CaddyConfigDirectory, AppConstants.CaddyfileName);

            try
            {
                if (!File.Exists(filePath))
                    throw new CaddyOperationException($"Caddyfile not found at {filePath}");

                return await File.ReadAllTextAsync(filePath);
            }
            catch (Exception ex)
            {
                throw new CaddyOperationException($"Failed to read Caddyfile: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Generate the Caddyfile site block for a single route.
        /// A non-root path is matched with a named matcher inside a <c>handle</c> block while the
        /// site address stays the bare domain. Directives shared by both layouts are emitted by one
        /// helper, and <c>tls</c> is always emitted at site level.
        /// Named matcher identifiers must not contain hyphens; service names are sanitized via
        /// <see cref="CaddyRoute.GetCaddyMatcherName"/> (hyphens replaced with underscores).
        /// </summary>
        /// <param name="route">The Caddy route.</param>
        /// <returns>The generated route block, terminated by a blank line.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="route"/> is null.</exception>
        /// <exception cref="CaddyOperationException">
        /// Thrown when an interpolated value contains a control character or brace, when a single-token
        /// value contains whitespace, a quote, a hash or a backslash, when a header value contains a quote
        /// or backslash, or when basic auth is enabled without a password hash.
        /// The offending value is not included in the message.
        /// </exception>
        public string GenerateRouteBlock(CaddyRoute route)
        {
            if (route is null)
                throw new ArgumentNullException(nameof(route));

            route.Validate();

            var sb = new StringBuilder();
            sb.AppendLine($"{SafeValue(nameof(route.Domain), route.Domain)} {{");

            if (HasNonRootPath(route))
            {
                // Named matcher identifiers in Caddyfile syntax must not contain hyphens;
                // GetCaddyMatcherName() returns an underscore-safe identifier.
                var matcherName = ToCaddyToken("matcher name", route.GetCaddyMatcherName());
                var path = ToCaddyToken(nameof(route.Path), route.Path);
                sb.AppendLine($"    @{matcherName} path {path}*");
                sb.AppendLine($"    handle @{matcherName} {{");
                AppendRouteDirectives(sb, route, "        ");
                sb.AppendLine("    }");
            }
            else
            {
                AppendRouteDirectives(sb, route, "    ");
            }

            if (!string.IsNullOrWhiteSpace(route.TlsDnsProvider))
            {
                sb.AppendLine("    tls {");
                sb.AppendLine($"        dns {ToCaddyToken(nameof(route.TlsDnsProvider), route.TlsDnsProvider)}");
                sb.AppendLine("    }");
            }

            sb.AppendLine("}");
            sb.AppendLine();

            return sb.ToString();
        }

        /// <summary>
        /// Appends the directives that run inside a route's site block or <c>handle</c> block.
        /// </summary>
        /// <param name="sb">The builder to append to.</param>
        /// <param name="route">The validated route.</param>
        /// <param name="indent">The indentation applied to every emitted line.</param>
        private static void AppendRouteDirectives(StringBuilder sb, CaddyRoute route, string indent)
        {
            if (route.StripPath && HasNonRootPath(route))
                sb.AppendLine($"{indent}uri strip_prefix {ToCaddyToken(nameof(route.Path), route.Path)}");

            sb.AppendLine($"{indent}reverse_proxy {ToCaddyToken(nameof(route.UpstreamUrl), route.UpstreamUrl)} {{");
            if (!route.PreserveHostHeader)
                sb.AppendLine($"{indent}    header_up Host {{upstream_hostport}}");
            sb.AppendLine($"{indent}    transport http {{");
            sb.AppendLine($"{indent}        read_timeout {route.TimeoutSeconds}s");
            sb.AppendLine($"{indent}        write_timeout {route.TimeoutSeconds}s");
            sb.AppendLine($"{indent}    }}");
            sb.AppendLine($"{indent}}}");

            if (!string.IsNullOrWhiteSpace(route.RateLimitRule))
                sb.AppendLine($"{indent}rate_limit {SafeValue(nameof(route.RateLimitRule), route.RateLimitRule)}");

            foreach (var header in route.CustomHeaders)
                sb.AppendLine($"{indent}header +{ToCaddyToken("header name", header.Key)} {FormatHeaderValue(header.Value)}");

            if (route.BasicAuthEnabled && !string.IsNullOrWhiteSpace(route.BasicAuthUsername))
            {
                // Dropping the block silently would serve the route without authentication.
                if (string.IsNullOrWhiteSpace(route.BasicAuthPasswordHash))
                    throw new CaddyOperationException("Basic auth requires a password hash");

                sb.AppendLine($"{indent}basic_auth {{");
                sb.AppendLine($"{indent}    {ToCaddyToken(nameof(route.BasicAuthUsername), route.BasicAuthUsername)} {ToCaddyToken(nameof(route.BasicAuthPasswordHash), route.BasicAuthPasswordHash)}");
                sb.AppendLine($"{indent}}}");
            }
        }

        private static bool HasNonRootPath(CaddyRoute route) =>
            !string.IsNullOrWhiteSpace(route.Path) && route.Path != "/";

        /// <summary>
        /// Rejects control characters and braces in a value interpolated into a Caddyfile.
        /// </summary>
        /// <param name="fieldName">The route field name, used in the exception message.</param>
        /// <param name="value">The value to check.</param>
        /// <returns>The value unchanged.</returns>
        /// <exception cref="CaddyOperationException">Thrown when the value contains a rejected character.</exception>
        private static string SafeValue(string fieldName, string value)
        {
            try
            {
                return TemplateValueSanitizer.SanitizeCaddyValue(value);
            }
            catch (ArgumentException)
            {
                // The sanitizer echoes the value in its message, which must not leak into output.
                throw new CaddyOperationException($"Invalid Caddyfile value for {fieldName}: control characters and braces are not allowed.");
            }
        }

        /// <summary>
        /// Validates a value that Caddy reads as a single unquoted token.
        /// </summary>
        /// <param name="fieldName">The route field name, used in the exception message.</param>
        /// <param name="value">The value to check.</param>
        /// <returns>The value unchanged.</returns>
        /// <exception cref="CaddyOperationException">Thrown when the value contains a rejected character or whitespace, quote, hash or backslash.</exception>
        private static string ToCaddyToken(string fieldName, string value)
        {
            var safe = SafeValue(fieldName, value);
            if (safe?.Any(c => char.IsWhiteSpace(c) || c is '"' or '#' or '\\') == true)
                throw new CaddyOperationException($"Invalid Caddyfile value for {fieldName}: whitespace, quotes, '#' and backslashes are not allowed.");

            return safe;
        }

        /// <summary>
        /// Formats a header value for a Caddyfile <c>header</c> directive. Values containing whitespace
        /// or '#' are wrapped in double quotes; an empty value becomes <c>""</c>.
        /// </summary>
        /// <param name="value">The raw header value; null is treated as empty.</param>
        /// <returns>The formatted value.</returns>
        /// <exception cref="CaddyOperationException">Thrown when the value contains a control character, a brace, a double quote or a backslash.</exception>
        private static string FormatHeaderValue(string value)
        {
            var safe = SafeValue("header value", value) ?? string.Empty;
            // Inside quotes Caddy only treats \" as an escape, so quotes and backslashes cannot be
            // written safely without an escaping scheme; they are rejected instead.
            if (safe.Any(c => c is '"' or '\\'))
                throw new CaddyOperationException("Invalid Caddyfile value for header value: quotes and backslashes are not allowed.");

            if (safe.Length == 0)
                return "\"\"";

            if (safe.Any(c => char.IsWhiteSpace(c) || c == '#'))
                return "\"" + safe + "\"";

            return safe;
        }

        /// <summary>
        /// Validate Caddyfile syntax in-process by checking brace balance line by line.
        /// This is a structural check only; it does not invoke the caddy binary and cannot
        /// detect directive-level errors.
        /// </summary>
        /// <param name="content">The Caddyfile content.</param>
        /// <returns>True if the syntax is valid.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="content"/> is null or whitespace.</exception>
        /// <exception cref="CaddyOperationException">Thrown when the content contains unmatched braces.</exception>
        public async Task<bool> ValidateCaddyfileAsync(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                throw new ArgumentException("Content cannot be empty", nameof(content));

            try
            {
                // Basic syntax validation
                var lines = content.Split(new[] { "\n", "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                int braceCount = 0;

                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("#"))
                        continue;

                    braceCount += trimmed.Count(c => c == '{');
                    braceCount -= trimmed.Count(c => c == '}');

                    if (braceCount < 0)
                        throw new CaddyOperationException("Invalid Caddyfile: unmatched closing brace");
                }

                if (braceCount != 0)
                    throw new CaddyOperationException("Invalid Caddyfile: unmatched opening braces");

                return true;
            }
            catch (CaddyOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new CaddyOperationException($"Caddyfile validation failed: {ex.Message}", ex);
            }
        }

    /// <summary>
    /// Validates the Caddy configuration for common problems.
    /// </summary>
    /// <param name="globalConfig">The global Caddy configuration.</param>
    /// <param name="routes">The list of Caddy routes to validate.</param>
    /// <returns>A list of validation findings (severity + message).</returns>
    public List<ConfigurationFinding> ValidateConfiguration(CaddyConfig globalConfig, List<CaddyRoute> routes)
    {
        var findings = new List<ConfigurationFinding>();

        if (globalConfig is null)
            throw new ArgumentNullException(nameof(globalConfig));

        if (routes is null)
            routes = new List<CaddyRoute>();

        // Check 1: Duplicate site addresses
        var siteAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var route in routes.Where(r => r.IsActive))
        {
            var siteAddress = route.GenerateRoutePath();
            if (siteAddresses.Contains(siteAddress))
            {
                findings.Add(new ConfigurationFinding
                {
                    Severity = "error",
                    Message = $"Duplicate site address detected: {siteAddress}"
                });
            }
            else
            {
                siteAddresses.Add(siteAddress);
            }
        }

        // Check 2: Empty upstreams
        foreach (var route in routes.Where(r => r.IsActive))
        {
            if (string.IsNullOrWhiteSpace(route.UpstreamUrl))
            {
                findings.Add(new ConfigurationFinding
                {
                    Severity = "error",
                    Message = $"Route '{route.GenerateRoutePath()}' has an empty upstream URL"
                });
            }
            else if (route.UpstreamUrl.Trim() == "")
            {
                findings.Add(new ConfigurationFinding
                {
                    Severity = "error",
                    Message = $"Route '{route.GenerateRoutePath()}' has a whitespace-only upstream URL"
                });
            }
        }

        // Check 3: Missing TLS settings for non-localhost sites
        foreach (var route in routes.Where(r => r.IsActive && r.EnableHttps))
        {
            if (route.EnableHttps && !IsLocalhost(route.Domain) && string.IsNullOrWhiteSpace(route.TlsDnsProvider))
            {
                findings.Add(new ConfigurationFinding
                {
                    Severity = "warning",
                    Message = $"Non-localhost domain '{route.Domain}' may not have proper TLS configuration. Consider setting TlsDnsProvider or verifying auto-HTTPS is enabled."
                });
            }
        }

        return findings;
    }

    /// <summary>
    /// Helper method to check if a domain is localhost or localhost equivalent.
    /// </summary>
    /// <param name="domain">The domain to check.</param>
    /// <returns>True if the domain is localhost.</returns>
    private static bool IsLocalhost(string domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
            return true;

        var normalized = domain.Trim().ToLowerInvariant();
        return normalized == "localhost" || normalized == "127.0.0.1" || normalized == "::1" || normalized.StartsWith("localhost.");
    }


        /// <summary>
        /// Generate configuration for a service as a Caddy route.
        /// </summary>
        /// <param name="service">The managed service.</param>
        /// <param name="domain">The domain name.</param>
        /// <param name="tlsDnsProvider">The optional TLS DNS provider.</param>
        /// <returns>The generated Caddy route.</returns>
        public CaddyRoute GenerateRouteForService(ManagedService service, string domain, string tlsDnsProvider = null)
        {
            if (service is null)
                throw new ArgumentNullException(nameof(service));

            if (string.IsNullOrWhiteSpace(domain))
                throw new ArgumentException("Domain is required", nameof(domain));

            return new CaddyRoute
            {
                ServiceId = service.Id,
                Domain = domain,
                UpstreamUrl = $"http://{service.HostBinding}:{service.Port}",
                EnableHttps = true,
                AutoRedirectHttp = true,
                PreserveHostHeader = true,
                TimeoutSeconds = 30,
                TlsDnsProvider = tlsDnsProvider
            };
        }

        /// <summary>
        /// Generate Caddy JSON configuration (alternative format).
        /// Emits the admin endpoint, the server listeners derived from the global HTTP/HTTPS
        /// ports, and one reverse-proxy route per active entry in <paramref name="routes"/>.
        /// All values are JSON-escaped by the writer.
        /// </summary>
        /// <param name="globalConfig">The global Caddy configuration.</param>
        /// <param name="routes">The list of Caddy routes.</param>
        /// <returns>The generated JSON configuration.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="globalConfig"/> is null.</exception>
        /// <exception cref="System.ComponentModel.DataAnnotations.ValidationException">Thrown when an active route fails <see cref="CaddyRoute.Validate"/>.</exception>
        public string GenerateCaddyJsonAsync(CaddyConfig globalConfig, List<CaddyRoute> routes)
        {
            ArgumentNullException.ThrowIfNull(globalConfig);
            routes ??= new List<CaddyRoute>();

        // Detect route conflicts before generating configuration
        DetectRouteConflicts(routes);

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();

                writer.WriteStartObject("admin");
                writer.WriteString("listen", FormattableString.Invariant($"{globalConfig.AdminHost}:{globalConfig.AdminPort}"));
                writer.WriteEndObject();

                writer.WriteStartObject("apps");
                writer.WriteStartObject("http");
                writer.WriteStartObject("servers");
                writer.WriteStartObject("default");

                writer.WriteStartArray("listen");
                writer.WriteStringValue(FormattableString.Invariant($":{globalConfig.HttpPort}"));
                writer.WriteStringValue(FormattableString.Invariant($":{globalConfig.HttpsPort}"));
                writer.WriteEndArray();

                var activeRoutes = routes.Where(r => r.IsActive).ToList();
                foreach (var route in activeRoutes)
                    route.Validate();

                // Caddy evaluates routes in order and stops at the first terminal match, so a longer
                // path must precede the bare-host route for the same domain.
                writer.WriteStartArray("routes");
                foreach (var route in activeRoutes.OrderByDescending(r => HasNonRootPath(r) ? r.Path.Length : 0))
                {
                    writer.WriteStartObject();

                    writer.WriteStartArray("match");
                    writer.WriteStartObject();
                    writer.WriteStartArray("host");
                    writer.WriteStringValue(route.Domain);
                    writer.WriteEndArray();
                    if (HasNonRootPath(route))
                    {
                        writer.WriteStartArray("path");
                        writer.WriteStringValue(FormattableString.Invariant($"{route.Path}*"));
                        writer.WriteEndArray();
                    }
                    writer.WriteEndObject();
                    writer.WriteEndArray();

                    writer.WriteStartArray("handle");
                    if (route.StripPath && HasNonRootPath(route))
                    {
                        writer.WriteStartObject();
                        writer.WriteString("handler", "rewrite");
                        writer.WriteString("strip_path_prefix", route.Path);
                        writer.WriteEndObject();
                    }

                    writer.WriteStartObject();
                    writer.WriteString("handler", "reverse_proxy");
                    writer.WriteStartArray("upstreams");
                    writer.WriteStartObject();
                    writer.WriteString("dial", GetDialAddress(route.UpstreamUrl));
                    writer.WriteEndObject();
                    writer.WriteEndArray();
                    WriteRequestHeaders(writer, route);
                    writer.WriteStartObject("transport");
                    writer.WriteString("protocol", "http");
                    writer.WriteString("read_timeout", FormattableString.Invariant($"{route.TimeoutSeconds}s"));
                    writer.WriteString("write_timeout", FormattableString.Invariant($"{route.TimeoutSeconds}s"));
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                    writer.WriteEndArray();

                    writer.WriteBoolean("terminal", true);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();

                writer.WriteEndObject(); // default
                writer.WriteEndObject(); // servers
                writer.WriteEndObject(); // http
                writer.WriteEndObject(); // apps

                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>
        /// Writes the <c>headers.request.set</c> object of a reverse-proxy handler. Nothing is written when the
        /// route has no custom headers and does not preserve the Host header. An explicit custom <c>Host</c>
        /// header takes precedence over <see cref="CaddyRoute.PreserveHostHeader"/> so the JSON never holds two
        /// <c>Host</c> properties.
        /// </summary>
        /// <param name="writer">The writer positioned inside the reverse-proxy handler object.</param>
        /// <param name="route">The validated route.</param>
        private static void WriteRequestHeaders(Utf8JsonWriter writer, CaddyRoute route)
        {
            var hasCustomHost = route.CustomHeaders.Keys.Any(k => string.Equals(k, "Host", StringComparison.OrdinalIgnoreCase));
            var preserveHost = route.PreserveHostHeader && !hasCustomHost;
            if (!preserveHost && route.CustomHeaders.Count == 0)
                return;

            writer.WriteStartObject("headers");
            writer.WriteStartObject("request");
            writer.WriteStartObject("set");
            if (preserveHost)
            {
                writer.WriteStartArray("Host");
                writer.WriteStringValue("{http.request.host}");
                writer.WriteEndArray();
            }

            foreach (var header in route.CustomHeaders)
            {
                writer.WriteStartArray(header.Key);
                writer.WriteStringValue(header.Value ?? string.Empty);
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        /// <summary>
        /// Convert an upstream URL to the host:port dial address expected by Caddy's JSON config.
        /// Falls back to the raw value when it is not an absolute URL.
        /// </summary>
        /// <param name="upstreamUrl">The upstream URL.</param>
        /// <returns>The dial address.</returns>
        private static string GetDialAddress(string upstreamUrl)
        {
            if (Uri.TryCreate(upstreamUrl, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
                return FormattableString.Invariant($"{uri.Host}:{uri.Port}");

            return upstreamUrl;
        }
    }
}
