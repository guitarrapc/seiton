using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;

using static Seiton.Core.Linting.ActionRefHelpers;

namespace Seiton.Core.Linting.PinRemediation;

/// <summary>Resolves OCI container image tags to content-addressable digests via registry APIs.</summary>
public sealed class OciImageDigestResolver : IImageDigestResolver
{
    private static readonly string[] ManifestAcceptHeaders =
    [
        "application/vnd.oci.image.index.v1+json",
        "application/vnd.oci.image.manifest.v1+json",
        "application/vnd.docker.distribution.manifest.list.v2+json",
        "application/vnd.docker.distribution.manifest.v2+json",
    ];
    private static readonly ConditionalWeakTable<FixImagesConfig, StaticSkipRulesBox> StaticSkipRulesCache = new();

    private readonly HttpClient _httpClient;
    private readonly FixImagesConfig _config;
    private readonly string? _dockerConfigPath;
    private readonly TimeSpan? _requestTimeout;
    private readonly ConcurrentDictionary<string, string> _successCache = new(StringComparer.Ordinal);
    private readonly string[] _normalizedExcludeImages;
    private readonly string[] _normalizedExcludeTags;
    private readonly string[] _normalizedIgnoreImages;
    private volatile DockerAuthConfig? _dockerAuthConfig;

    /// <summary>Creates a new <see cref="OciImageDigestResolver"/> with the specified HTTP client and image configuration.</summary>
    /// <param name="requestTimeout">The limit of each request (<c>network.timeout-seconds</c>), or null to add none. A request over it throws <see cref="TimeoutException"/>. The <see cref="HttpClient.Timeout"/> of <paramref name="httpClient"/> still applies.</param>
    public OciImageDigestResolver(HttpClient httpClient, FixImagesConfig config, TimeSpan? requestTimeout = null)
        : this(httpClient, config, dockerConfigPath: null, requestTimeout)
    {
    }

    internal OciImageDigestResolver(HttpClient httpClient, FixImagesConfig config, string? dockerConfigPath, TimeSpan? requestTimeout = null)
    {
        _httpClient = httpClient;
        _config = config;
        _dockerConfigPath = dockerConfigPath;
        _requestTimeout = requestTimeout;
        _normalizedExcludeImages = NormalizeImageEntries(config.ExcludeImages);
        _normalizedExcludeTags = NormalizeEntries(config.ExcludeTags);
        _normalizedIgnoreImages = NormalizeImageEntries(config.IgnoreImages);
    }

    /// <summary>
    /// Resolves the given OCI image reference to a pinned digest reference by querying the registry API.
    /// </summary>
    /// <param name="imageRef"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    /// <exception cref="InvalidOperationException"></exception>
    public async Task<ImageDigestResolution> ResolveAsync(string imageRef, CancellationToken cancellationToken = default)
    {
        if (!TryParseImageReference(imageRef, out var parsed))
        {
            throw new InvalidOperationException($"Failed to parse OCI image reference '{imageRef}'.");
        }

        if (parsed.AlreadyPinned)
        {
            return default;
        }

        if (TryGetSkipReason(parsed, _normalizedExcludeImages, _normalizedExcludeTags, _normalizedIgnoreImages, out var skipReason))
        {
            return ImageDigestResolution.Skipped(skipReason);
        }

        if (_successCache.TryGetValue(parsed.CacheKey, out var cachedDigest))
        {
            return ImageDigestResolution.Resolved(cachedDigest);
        }

        var client = _httpClient;
        var manifestUri = BuildManifestUri(parsed);
        var storedAuth = ResolveAuthorizationHeader(parsed.RegistryHost);

        var digest = await ResolveDigestAsync(client, manifestUri, storedAuth, imageRef, cancellationToken);
        if (digest is not null)
        {
            _successCache.TryAdd(parsed.CacheKey, digest);
            return ImageDigestResolution.Resolved(digest);
        }

        return default;
    }

    public static bool TryGetSkipReason(string imageRef, FixImagesConfig config, out string reason)
    {
        ArgumentNullException.ThrowIfNull(imageRef);
        ArgumentNullException.ThrowIfNull(config);

        if (!TryParseImageReference(imageRef, out var parsed) || parsed.AlreadyPinned)
        {
            reason = string.Empty;
            return false;
        }

        var staticRules = StaticSkipRulesCache
            .GetValue(config, static c => new StaticSkipRulesBox(CreateStaticSkipRules(c)))
            .Rules;
        return TryGetSkipReason(parsed, staticRules.ExcludeImages, staticRules.ExcludeTags, staticRules.IgnoreImages, out reason);
    }

    internal static StaticSkipRules CreateStaticSkipRules(FixImagesConfig config)
    {
        return new StaticSkipRules(
            NormalizeImageEntries(config.ExcludeImages),
            NormalizeEntries(config.ExcludeTags),
            NormalizeImageEntries(config.IgnoreImages));
    }

    internal static bool TryGetSkipReason(string imageRef, in StaticSkipRules staticRules, out string reason)
    {
        if (!TryParseImageReference(imageRef, out var parsed) || parsed.AlreadyPinned)
        {
            reason = string.Empty;
            return false;
        }

        return TryGetSkipReason(parsed, staticRules.ExcludeImages, staticRules.ExcludeTags, staticRules.IgnoreImages, out reason);
    }

    private async Task<string?> ResolveDigestAsync(
        HttpClient client,
        Uri manifestUri,
        AuthenticationHeaderValue? storedAuth,
        string imageRef,
        CancellationToken cancellationToken)
    {
        using var initialResponse = await SendHeadRequestAsync(client, manifestUri, storedAuth, cancellationToken);

        // Image does not exist — return null instead of throwing.
        if (initialResponse.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        // OCI bearer token challenge flow (RFC 6750 / Docker auth spec).
        // Triggered when the registry returns 401 and we have no stored credentials.
        // This covers anonymous access to Docker Hub official images, which requires
        // obtaining a short-lived bearer token from auth.docker.io before the HEAD retry.
        if (initialResponse.StatusCode == HttpStatusCode.Unauthorized && storedAuth is null)
        {
            var bearerToken = await TryAcquireBearerTokenAsync(client, initialResponse, cancellationToken);
            if (bearerToken is not null)
            {
                using var authResponse = await SendHeadRequestAsync(
                    client, manifestUri,
                    new AuthenticationHeaderValue("Bearer", bearerToken),
                    cancellationToken);

                // Image may not exist even after successful auth.
                if (authResponse.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }

                return ExtractDigest(authResponse, imageRef, manifestUri);
            }
        }

        return ExtractDigest(initialResponse, imageRef, manifestUri);
    }

    private async Task<HttpResponseMessage> SendHeadRequestAsync(
        HttpClient client,
        Uri manifestUri,
        AuthenticationHeaderValue? auth,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, manifestUri);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Seiton", "1.0"));
        for (var i = 0; i < ManifestAcceptHeaders.Length; i++)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(ManifestAcceptHeaders[i]));
        }

        if (auth is not null)
        {
            request.Headers.Authorization = auth;
        }

        return await SendWithTimeoutAsync(client, request, cancellationToken);
    }

    /// <summary>Sends one request within <c>network.timeout-seconds</c>. The default completion option reads the body before it returns, so the limit covers the body too.</summary>
    private async Task<HttpResponseMessage> SendWithTimeoutAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_requestTimeout is { } limit)
        {
            timeout.CancelAfter(limit);
        }

        try
        {
            return await client.SendAsync(request, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The request to '{request.RequestUri}' timed out.", ex);
        }
    }

    private static string ExtractDigest(HttpResponseMessage response, string imageRef, Uri requestUri)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Failed to resolve OCI digest for '{imageRef}' via '{requestUri}' (status {(int)response.StatusCode}).");
        }

        if (!response.Headers.TryGetValues("Docker-Content-Digest", out var digestValues))
        {
            throw new InvalidOperationException(
                $"Registry response for '{imageRef}' did not include Docker-Content-Digest header.");
        }

        var digest = digestValues.FirstOrDefault();
        if (!IsSha256Digest(digest))
        {
            throw new InvalidOperationException(
                $"Registry response for '{imageRef}' returned invalid digest '{digest ?? string.Empty}'.");
        }

        return digest!;
    }

    // Parses the WWW-Authenticate: Bearer header and fetches a short-lived token
    // from the registry's auth endpoint. Returns null when the challenge cannot be
    // fulfilled (missing realm, non-HTTPS endpoint, or token endpoint failure).
    private async Task<string?> TryAcquireBearerTokenAsync(
        HttpClient client,
        HttpResponseMessage challengeResponse,
        CancellationToken cancellationToken)
    {
        var wwwAuth = challengeResponse.Headers.WwwAuthenticate
            .FirstOrDefault(h => string.Equals(h.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase));
        if (wwwAuth?.Parameter is null)
        {
            return null;
        }

        if (!TryParseBearerChallenge(wwwAuth.Parameter, out var realm, out var service, out var scope))
        {
            return null;
        }

        // Security: only follow HTTPS auth endpoints to prevent credential exposure.
        if (!Uri.TryCreate(realm, UriKind.Absolute, out var realmUri)
            || !string.Equals(realmUri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var tokenUri = BuildTokenUri(realmUri, service, scope);
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Get, tokenUri);
        tokenRequest.Headers.UserAgent.Add(new ProductInfoHeaderValue("Seiton", "1.0"));

        using var tokenResponse = await SendWithTimeoutAsync(client, tokenRequest, cancellationToken);
        if (!tokenResponse.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await tokenResponse.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        // Docker Hub returns both "access_token" and "token"; prefer "access_token" per OAuth2 spec.
        if (doc.RootElement.TryGetProperty("access_token", out var accessToken))
        {
            return accessToken.GetString();
        }

        if (doc.RootElement.TryGetProperty("token", out var tokenProp))
        {
            return tokenProp.GetString();
        }

        return null;
    }

    private static bool TryParseBearerChallenge(string parameter, out string? realm, out string? service, out string? scope)
    {
        realm = null;
        service = null;
        scope = null;

        var remaining = parameter.AsSpan();
        while (remaining.Length > 0)
        {
            remaining = remaining.TrimStart();
            var eq = remaining.IndexOf('=');
            if (eq < 0)
            {
                break;
            }

            var key = remaining[..eq].TrimEnd();
            remaining = remaining[(eq + 1)..];

            string? value;
            if (remaining.Length > 0 && remaining[0] == '"')
            {
                remaining = remaining[1..];
                var close = remaining.IndexOf('"');
                if (close < 0)
                {
                    break;
                }

                value = remaining[..close].ToString();
                remaining = remaining[(close + 1)..];
                if (remaining.Length > 0 && remaining[0] == ',')
                {
                    remaining = remaining[1..];
                }
            }
            else
            {
                var comma = remaining.IndexOf(',');
                if (comma < 0)
                {
                    value = remaining.ToString();
                    remaining = [];
                }
                else
                {
                    value = remaining[..comma].ToString();
                    remaining = remaining[(comma + 1)..];
                }
            }

            if (key.Equals("realm", StringComparison.OrdinalIgnoreCase))
            {
                realm = value;
            }
            else if (key.Equals("service", StringComparison.OrdinalIgnoreCase))
            {
                service = value;
            }
            else if (key.Equals("scope", StringComparison.OrdinalIgnoreCase))
            {
                scope = value;
            }
        }

        return realm is not null;
    }

    private static Uri BuildTokenUri(Uri realm, string? service, string? scope)
    {
        var hasService = !string.IsNullOrEmpty(service);
        var hasScope = !string.IsNullOrEmpty(scope);
        if (!hasService && !hasScope)
        {
            return realm;
        }

        var realmStr = realm.ToString();
        var sep = realmStr.Contains('?') ? "&" : "?";
        var query = (hasService, hasScope) switch
        {
            (true, true) => $"{sep}service={Uri.EscapeDataString(service!)}&scope={Uri.EscapeDataString(scope!)}",
            (true, false) => $"{sep}service={Uri.EscapeDataString(service!)}",
            _ => $"{sep}scope={Uri.EscapeDataString(scope!)}",
        };

        return new Uri(realmStr + query);
    }

    private const string OfficialImagePrefix = "library/";
    private const string DockerHubHost = "docker.io";

    private static bool TryGetSkipReason(
        ParsedImageReference parsed,
        string[] normalizedExcludeImages,
        string[] normalizedExcludeTags,
        string[] normalizedIgnoreImages,
        out string reason)
    {
        if (PinRemediationTextHelpers.ContainsExact(normalizedExcludeImages, parsed.MatchName))
        {
            reason = $"pinning skipped: image '{parsed.MatchName}' matches fix.images.exclude-images";
            return true;
        }

        if (PinRemediationTextHelpers.ContainsExact(normalizedExcludeImages, parsed.RepositoryPath))
        {
            reason = $"pinning skipped: image '{parsed.RepositoryPath}' matches fix.images.exclude-images";
            return true;
        }

        var officialImageName = parsed.HasOfficialImageName
            ? parsed.RepositoryPath.AsSpan(OfficialImagePrefix.Length)
            : default;
        if (!officialImageName.IsEmpty
            && PinRemediationTextHelpers.ContainsExact(normalizedExcludeImages, officialImageName))
        {
            reason = $"pinning skipped: image '{officialImageName}' matches fix.images.exclude-images";
            return true;
        }

        if (PinRemediationTextHelpers.ContainsExact(normalizedExcludeTags, parsed.Reference))
        {
            reason = $"pinning skipped: tag '{parsed.Reference}' matches fix.images.exclude-tags";
            return true;
        }

        for (var i = 0; i < normalizedIgnoreImages.Length; i++)
        {
            var pattern = normalizedIgnoreImages[i];
            if (GlobMatch(pattern, parsed.MatchName))
            {
                reason = $"pinning skipped: image '{parsed.MatchName}' matches fix.images.ignore-images pattern '{pattern}'";
                return true;
            }

            if (GlobMatch(pattern, parsed.RepositoryPath))
            {
                reason = $"pinning skipped: image '{parsed.RepositoryPath}' matches fix.images.ignore-images pattern '{pattern}'";
                return true;
            }

            if (!officialImageName.IsEmpty && GlobMatch(pattern, parsed.RepositoryPath, OfficialImagePrefix.Length))
            {
                reason = $"pinning skipped: image '{officialImageName}' matches fix.images.ignore-images pattern '{pattern}'";
                return true;
            }
        }

        reason = string.Empty;
        return false;
    }

    private AuthenticationHeaderValue? ResolveAuthorizationHeader(string registryHost)
    {
        var dockerAuthConfig = _dockerAuthConfig;
        if (dockerAuthConfig is null)
        {
            dockerAuthConfig = LoadDockerAuthConfig(_dockerConfigPath);
            _dockerAuthConfig = dockerAuthConfig;
        }

        if (!dockerAuthConfig.TryGetAuthorization(registryHost, out var authValue))
        {
            return null;
        }

        return new AuthenticationHeaderValue("Basic", authValue);
    }

    private static Uri BuildManifestUri(ParsedImageReference parsed)
    {
        return new Uri($"https://{parsed.RegistryHost}/v2/{parsed.RepositoryPath}/manifests/{Uri.EscapeDataString(parsed.Reference)}");
    }

    private static string[] NormalizeEntries(IReadOnlyList<string> values)
    {
        if (values.Count == 0)
        {
            return [];
        }

        var list = new List<string>(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            var value = NormalizeValue(values[i]);
            if (value.Length > 0)
            {
                list.Add(value);
            }
        }

        return [.. list];
    }

    private static string[] NormalizeImageEntries(IReadOnlyList<string> values)
    {
        var entries = NormalizeEntries(values);
        for (var i = 0; i < entries.Length; i++)
        {
            entries[i] = ToDockerHubName(entries[i]);
        }

        return entries;
    }

    /// <summary>
    /// Writes a name on a Docker Hub host as Docker reads it: the host is <c>docker.io</c>, and a name with one segment is
    /// an official image under <c>library/</c>. <c>**</c> spans segments, so a pattern with it is not one segment.
    /// </summary>
    private static string ToDockerHubName(string entry)
    {
        var slash = entry.IndexOf('/');
        if (slash < 0 || !IsDockerHubHost(entry[..slash]))
        {
            return entry;
        }

        var path = entry[(slash + 1)..];
        if (path.Length > 0 && !path.Contains('/') && !path.Contains("**", StringComparison.Ordinal))
        {
            path = OfficialImagePrefix + path;
        }

        return DockerHubHost + "/" + path;
    }

    private static string NormalizeValue(string value)
    {
        return value.Trim().ToLowerInvariant();
    }

    private static bool TryParseImageReference(string imageRef, out ParsedImageReference parsed)
    {
        parsed = default;

        if (string.IsNullOrWhiteSpace(imageRef))
        {
            return false;
        }

        var normalized = imageRef.StartsWith("docker://", StringComparison.OrdinalIgnoreCase)
            ? imageRef["docker://".Length..]
            : imageRef;
        normalized = normalized.Trim();
        if (normalized.Length == 0)
        {
            return false;
        }

        var at = normalized.LastIndexOf('@');
        if (at >= 0)
        {
            var digest = normalized[(at + 1)..];
            if (IsSha256Digest(digest))
            {
                parsed = new ParsedImageReference(
                    RegistryHost: string.Empty,
                    RepositoryPath: string.Empty,
                    MatchName: string.Empty,
                    HasOfficialImageName: false,
                    Reference: string.Empty,
                    CacheKey: string.Empty,
                    AlreadyPinned: true);
                return true;
            }
        }

        var slash = normalized.IndexOf('/');
        var firstSegment = slash >= 0 ? normalized[..slash] : normalized;
        var hasExplicitRegistry = slash >= 0
            && (firstSegment.Contains('.') || firstSegment.Contains(':') || string.Equals(firstSegment, "localhost", StringComparison.OrdinalIgnoreCase));

        string registryHost;
        string repositoryPath;
        if (hasExplicitRegistry)
        {
            registryHost = firstSegment;
            repositoryPath = slash >= 0 ? normalized[(slash + 1)..] : string.Empty;
        }
        else
        {
            registryHost = "registry-1.docker.io";
            repositoryPath = normalized;
        }

        if (repositoryPath.Length == 0)
        {
            return false;
        }

        var lastSlash = repositoryPath.LastIndexOf('/');
        var lastColon = repositoryPath.LastIndexOf(':');
        string reference;
        string namedReference;
        if (lastColon > lastSlash)
        {
            reference = repositoryPath[(lastColon + 1)..];
            namedReference = repositoryPath[..lastColon];
        }
        else
        {
            reference = "latest";
            namedReference = repositoryPath;
        }

        // A name without a host is on Docker Hub. Docker reads a Docker Hub name with one segment as an official image.
        var isDockerHub = IsDockerHubHost(NormalizeValue(registryHost));
        if (isDockerHub && !namedReference.Contains('/'))
        {
            namedReference = OfficialImagePrefix + namedReference;
        }

        var normalizedNamedReference = NormalizeValue(namedReference);
        var normalizedReference = NormalizeValue(reference);
        var matchName = (isDockerHub ? DockerHubHost : NormalizeValue(registryHost)) + "/" + normalizedNamedReference;

        // Other registries can have a library namespace without Docker Hub's short names.
        var hasOfficialImageName = isDockerHub
            && normalizedNamedReference.StartsWith(OfficialImagePrefix, StringComparison.Ordinal)
            && normalizedNamedReference.IndexOf('/', OfficialImagePrefix.Length) < 0;

        parsed = new ParsedImageReference(
            RegistryHost: NormalizeValue(registryHost),
            RepositoryPath: normalizedNamedReference,
            MatchName: matchName,
            HasOfficialImageName: hasOfficialImageName,
            Reference: normalizedReference,
            CacheKey: NormalizeValue(registryHost) + "/" + normalizedNamedReference + ":" + normalizedReference,
            AlreadyPinned: false);
        return true;
    }

    private static bool IsDockerHubHost(string normalizedHost)
        => normalizedHost is "registry-1.docker.io" or "docker.io" or "index.docker.io";

    private static bool IsSha256Digest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest) || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var hash = digest["sha256:".Length..];
        if (hash.Length != 64)
        {
            return false;
        }

        for (var i = 0; i < hash.Length; i++)
        {
            var c = hash[i];
            var isDigit = c is >= '0' and <= '9';
            var isLowerHex = c is >= 'a' and <= 'f';
            var isUpperHex = c is >= 'A' and <= 'F';
            if (!isDigit && !isLowerHex && !isUpperHex)
            {
                return false;
            }
        }

        return true;
    }

    private static DockerAuthConfig LoadDockerAuthConfig(string? dockerConfigPath)
    {
        var configPath = ResolveDockerConfigPath(dockerConfigPath);
        if (configPath is null || !File.Exists(configPath))
        {
            return DockerAuthConfig.Empty;
        }

        using var stream = File.OpenRead(configPath);
        using var document = JsonDocument.Parse(stream);
        if (!document.RootElement.TryGetProperty("auths", out var authsElement)
            || authsElement.ValueKind != JsonValueKind.Object)
        {
            return DockerAuthConfig.Empty;
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var authEntry in authsElement.EnumerateObject())
        {
            if (authEntry.Value.ValueKind != JsonValueKind.Object
                || !authEntry.Value.TryGetProperty("auth", out var authValueElement))
            {
                continue;
            }

            var authValue = authValueElement.GetString();
            if (string.IsNullOrWhiteSpace(authValue))
            {
                continue;
            }

            var host = NormalizeRegistryKey(authEntry.Name);
            if (host.Length == 0)
            {
                continue;
            }

            map[host] = authValue;
        }

        return map.Count == 0 ? DockerAuthConfig.Empty : new DockerAuthConfig(map);
    }

    private static string? ResolveDockerConfigPath(string? dockerConfigPath)
    {
        if (!string.IsNullOrWhiteSpace(dockerConfigPath))
        {
            return dockerConfigPath;
        }

        var dockerConfigDir = Environment.GetEnvironmentVariable("DOCKER_CONFIG");
        if (!string.IsNullOrWhiteSpace(dockerConfigDir))
        {
            return Path.Combine(dockerConfigDir, "config.json");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            return Path.Combine(home, ".docker", "config.json");
        }

        return null;
    }

    private static string NormalizeRegistryKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return NormalizeValue(uri.Host);
        }

        var slash = trimmed.IndexOf('/');
        var host = slash >= 0 ? trimmed[..slash] : trimmed;
        return NormalizeValue(host);
    }
    private readonly record struct ParsedImageReference(
        string RegistryHost,
        string RepositoryPath,
        string MatchName,
        bool HasOfficialImageName,
        string Reference,
        string CacheKey,
        bool AlreadyPinned);

    internal readonly record struct StaticSkipRules(
        string[] ExcludeImages,
        string[] ExcludeTags,
        string[] IgnoreImages);

    private sealed class StaticSkipRulesBox(StaticSkipRules rules)
    {
        public StaticSkipRules Rules { get; } = rules;
    }

    private sealed class DockerAuthConfig(IReadOnlyDictionary<string, string> auths)
    {
        public static DockerAuthConfig Empty { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal));

        public bool TryGetAuthorization(string registryHost, out string authValue)
        {
            if (auths.TryGetValue(registryHost, out var directValue) && !string.IsNullOrEmpty(directValue))
            {
                authValue = directValue;
                return true;
            }

            if (string.Equals(registryHost, "registry-1.docker.io", StringComparison.Ordinal)
                && auths.TryGetValue("index.docker.io", out var dockerHubValue)
                && !string.IsNullOrEmpty(dockerHubValue))
            {
                authValue = dockerHubValue;
                return true;
            }

            authValue = string.Empty;
            return false;
        }
    }
}
