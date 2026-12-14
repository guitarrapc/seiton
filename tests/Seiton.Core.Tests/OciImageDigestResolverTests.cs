using System.Net;
using Seiton.Core.Linting;
using Seiton.Core.Linting.PinRemediation;

namespace Seiton.Core.Tests;

public sealed class OciImageDigestResolverTests
{
    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Test]
    public async Task TryGetSkipReason_ThrowsArgumentNull_WhenImageRefIsNull()
    {
        try
        {
            _ = OciImageDigestResolver.TryGetSkipReason(null!, new FixImagesConfig(), out _);
            throw new Exception("Expected ArgumentNullException was not thrown.");
        }
        catch (ArgumentNullException ex)
        {
            await Assert.That(ex.ParamName).IsEqualTo("imageRef");
        }
    }

    [Test]
    public async Task TryGetSkipReason_ThrowsArgumentNull_WhenConfigIsNull()
    {
        try
        {
            _ = OciImageDigestResolver.TryGetSkipReason("ghcr.io/astral-sh/uv:0.5.4", null!, out _);
            throw new Exception("Expected ArgumentNullException was not thrown.");
        }
        catch (ArgumentNullException ex)
        {
            await Assert.That(ex.ParamName).IsEqualTo("config");
        }
    }

    [Test]
    public async Task ResolveAsync_ReturnsDigest_ForExplicitRegistryTag()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddHead("https://ghcr.io/v2/astral-sh/uv/manifests/0.5.4", Digest);

        var resolver = CreateResolver(handler);

        var resolution = await resolver.ResolveAsync("ghcr.io/astral-sh/uv:0.5.4");

        await Assert.That(resolution.Digest).IsEqualTo(Digest);
        await Assert.That(resolution.SkipReason).IsNull();
        await Assert.That(handler.RequestedUris).Contains("https://ghcr.io/v2/astral-sh/uv/manifests/0.5.4");
    }

    [Test]
    public async Task ResolveAsync_ReturnsNull_ForScratch_AndLatestDefaults()
    {
        var handler = new StubHttpMessageHandler();
        var resolver = CreateResolver(handler);

        var scratch = await resolver.ResolveAsync("scratch");
        var latest = await resolver.ResolveAsync("docker://ghcr.io/astral-sh/uv:latest");
        var implicitLatest = await resolver.ResolveAsync("ghcr.io/astral-sh/uv");

        await Assert.That(scratch.Digest).IsNull();
        await Assert.That(scratch.SkipReason).Contains("exclude-images");
        await Assert.That(latest.Digest).IsNull();
        await Assert.That(latest.SkipReason).Contains("exclude-tags");
        await Assert.That(implicitLatest.Digest).IsNull();
        await Assert.That(implicitLatest.SkipReason).Contains("exclude-tags");
        await Assert.That(handler.RequestedUris).IsEmpty();
    }

    [Test]
    public async Task ResolveAsync_ReturnsSkipReason_ForImplicitLatestServiceStyleRef()
    {
        var handler = new StubHttpMessageHandler();
        var resolver = CreateResolver(handler);

        var resolution = await resolver.ResolveAsync("redis");

        await Assert.That(resolution.Digest).IsNull();
        await Assert.That(resolution.SkipReason).IsEqualTo("pinning skipped: tag 'latest' matches fix.images.exclude-tags");
        await Assert.That(handler.RequestedUris).IsEmpty();
    }

    [Test]
    public async Task ResolveAsync_ReturnsNull_WhenSkipRulesMatch()
    {
        var handler = new StubHttpMessageHandler();
        var resolver = CreateResolver(
            handler,
            new FixImagesConfig
            {
                ExcludeImages = ["ghcr.io/internal/runner"],
                ExcludeTags = ["edge"],
                IgnoreImages = ["ghcr.io/myorg/**"],
            });

        var excludedImage = await resolver.ResolveAsync("ghcr.io/internal/runner:1.0.0");
        var excludedTag = await resolver.ResolveAsync("ghcr.io/astral-sh/uv:edge");
        var ignoredImage = await resolver.ResolveAsync("ghcr.io/myorg/tooling/ci:1.2.3");

        await Assert.That(excludedImage.Digest).IsNull();
        await Assert.That(excludedImage.SkipReason).Contains("exclude-images");
        await Assert.That(excludedTag.Digest).IsNull();
        await Assert.That(excludedTag.SkipReason).Contains("exclude-tags");
        await Assert.That(ignoredImage.Digest).IsNull();
        await Assert.That(ignoredImage.SkipReason).Contains("ignore-images");
        await Assert.That(handler.RequestedUris).IsEmpty();
    }

    [Test]
    public async Task TryGetSkipReason_ExcludeImages_MatchesDockerHubOfficialImageByShortName()
    {
        var config = new FixImagesConfig { ExcludeImages = ["ubuntu"] };

        var implicitRegistry = OciImageDigestResolver.TryGetSkipReason("ubuntu:24.04", config, out var implicitRegistryReason);
        var libraryPath = OciImageDigestResolver.TryGetSkipReason("library/ubuntu:24.04", config, out var libraryPathReason);
        var dockerIoHost = OciImageDigestResolver.TryGetSkipReason("docker.io/library/ubuntu:24.04", config, out var dockerIoHostReason);
        var otherNamespace = OciImageDigestResolver.TryGetSkipReason("myorg/ubuntu:24.04", config, out _);
        var otherRegistryLibrary = OciImageDigestResolver.TryGetSkipReason("ghcr.io/library/ubuntu:24.04", config, out _);

        await Assert.That(implicitRegistry).IsTrue();
        await Assert.That(implicitRegistryReason).IsEqualTo("pinning skipped: image 'ubuntu' matches fix.images.exclude-images");
        await Assert.That(libraryPath).IsTrue();
        await Assert.That(libraryPathReason).IsEqualTo("pinning skipped: image 'ubuntu' matches fix.images.exclude-images");
        await Assert.That(dockerIoHost).IsTrue();
        await Assert.That(dockerIoHostReason).IsEqualTo("pinning skipped: image 'ubuntu' matches fix.images.exclude-images");
        await Assert.That(otherNamespace).IsFalse();
        await Assert.That(otherRegistryLibrary).IsFalse();
    }

    // Docker reads all of these as docker.io/library/ubuntu, so an entry in any of these spellings skips all of them.
    private static readonly string[] DockerHubUbuntuSpellings =
    [
        "ubuntu:24.04",
        "library/ubuntu:24.04",
        "docker.io/ubuntu:24.04",
        "docker.io/library/ubuntu:24.04",
        "index.docker.io/library/ubuntu:24.04",
        "registry-1.docker.io/ubuntu:24.04",
    ];

    [Test]
    [Arguments("ubuntu")]
    [Arguments("library/ubuntu")]
    [Arguments("docker.io/ubuntu")]
    [Arguments("docker.io/library/ubuntu")]
    [Arguments("index.docker.io/library/ubuntu")]
    [Arguments("Registry-1.Docker.io/Library/Ubuntu")]
    public async Task TryGetSkipReason_ExcludeImages_MatchesEveryDockerHubSpelling(string entry)
    {
        var config = new FixImagesConfig { ExcludeImages = [entry] };

        foreach (var imageRef in DockerHubUbuntuSpellings)
        {
            await Assert.That(OciImageDigestResolver.TryGetSkipReason(imageRef, config, out _)).IsTrue().Because(imageRef);
        }
    }

    [Test]
    [Arguments("docker.io/ubuntu")]
    [Arguments("docker.io/library/ubuntu")]
    public async Task TryGetSkipReason_ExcludeImagesWithDockerHubHost_DoesNotMatchOtherRegistries(string entry)
    {
        var config = new FixImagesConfig { ExcludeImages = [entry] };

        await Assert.That(OciImageDigestResolver.TryGetSkipReason("ghcr.io/library/ubuntu:24.04", config, out _)).IsFalse();
        await Assert.That(OciImageDigestResolver.TryGetSkipReason("ghcr.io/ubuntu:24.04", config, out _)).IsFalse();
        await Assert.That(OciImageDigestResolver.TryGetSkipReason("myorg/ubuntu:24.04", config, out _)).IsFalse();
    }

    [Test]
    [Arguments("docker.io/library/*")]
    [Arguments("index.docker.io/library/*")]
    [Arguments("docker.io/ubu*")]
    [Arguments("docker.io/**")]
    public async Task TryGetSkipReason_IgnoreImagesWithDockerHubHost_MatchesEveryDockerHubSpelling(string pattern)
    {
        var config = new FixImagesConfig { IgnoreImages = [pattern] };

        foreach (var imageRef in DockerHubUbuntuSpellings)
        {
            await Assert.That(OciImageDigestResolver.TryGetSkipReason(imageRef, config, out _)).IsTrue().Because(imageRef);
        }

        await Assert.That(OciImageDigestResolver.TryGetSkipReason("ghcr.io/library/ubuntu:24.04", config, out _)).IsFalse();
    }

    [Test]
    public async Task TryGetSkipReason_IgnoreImagesDoubleStarWithDockerHubHost_MatchesImagesOutsideLibrary()
    {
        var config = new FixImagesConfig { IgnoreImages = ["docker.io/**"] };

        await Assert.That(OciImageDigestResolver.TryGetSkipReason("myorg/tool:1.0", config, out _)).IsTrue();
        await Assert.That(OciImageDigestResolver.TryGetSkipReason("docker.io/myorg/tool:1.0", config, out _)).IsTrue();
        await Assert.That(OciImageDigestResolver.TryGetSkipReason("ghcr.io/myorg/tool:1.0", config, out _)).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_SendsNoRequest_WhenAnotherDockerHubSpellingIsExcluded()
    {
        var handler = new StubHttpMessageHandler();
        var resolver = CreateResolver(handler, new FixImagesConfig { ExcludeImages = ["library/ubuntu"] });

        var implicitHost = await resolver.ResolveAsync("ubuntu:24.04");
        var dockerIoHost = await resolver.ResolveAsync("docker.io/ubuntu:24.04");

        await Assert.That(implicitHost.SkipReason).IsEqualTo("pinning skipped: image 'library/ubuntu' matches fix.images.exclude-images");
        await Assert.That(dockerIoHost.SkipReason).IsEqualTo("pinning skipped: image 'library/ubuntu' matches fix.images.exclude-images");
        await Assert.That(handler.RequestedUris).IsEmpty();
    }

    [Test]
    public async Task TryGetSkipReason_Scratch_IsExcludedByImageName_WhenLatestIsNotAnExcludedTag()
    {
        var config = new FixImagesConfig { ExcludeTags = ["edge"] };

        var skipped = OciImageDigestResolver.TryGetSkipReason("scratch", config, out var reason);

        await Assert.That(skipped).IsTrue();
        await Assert.That(reason).IsEqualTo("pinning skipped: image 'scratch' matches fix.images.exclude-images");
    }

    [Test]
    public async Task TryGetSkipReason_IgnoreImages_MatchesDockerHubOfficialImageByShortName()
    {
        var config = new FixImagesConfig { IgnoreImages = ["node*"] };

        var officialImage = OciImageDigestResolver.TryGetSkipReason("node:20", config, out var officialImageReason);
        var otherNamespace = OciImageDigestResolver.TryGetSkipReason("myorg/node:20", config, out _);

        await Assert.That(officialImage).IsTrue();
        await Assert.That(officialImageReason).IsEqualTo("pinning skipped: image 'node' matches fix.images.ignore-images pattern 'node*'");
        await Assert.That(otherNamespace).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_IgnoreImagesReason_UsesMatchedRepositoryPath_WhenPatternMatchesRepositoryPath()
    {
        var handler = new StubHttpMessageHandler();
        var resolver = CreateResolver(
            handler,
            new FixImagesConfig
            {
                IgnoreImages = ["astral-sh/**"],
            });

        var ignoredImage = await resolver.ResolveAsync("ghcr.io/astral-sh/uv:1.2.3");

        await Assert.That(ignoredImage.Digest).IsNull();
        await Assert.That(ignoredImage.SkipReason)
            .IsEqualTo("pinning skipped: image 'astral-sh/uv' matches fix.images.ignore-images pattern 'astral-sh/**'");
        await Assert.That(handler.RequestedUris).IsEmpty();
    }

    [Test]
    public async Task TryGetSkipReason_StaticRules_CanBeReusedAcrossCalls()
    {
        var config = new FixImagesConfig
        {
            ExcludeImages = [" ghcr.io/internal/runner "],
            ExcludeTags = [" edge "],
            IgnoreImages = [" ghcr.io/myorg/** "],
        };

        var staticRules = OciImageDigestResolver.CreateStaticSkipRules(config);

        var excludedByImage = OciImageDigestResolver.TryGetSkipReason(
            "ghcr.io/internal/runner:1.0.0",
            staticRules,
            out var excludedByImageReason);
        var excludedByTag = OciImageDigestResolver.TryGetSkipReason(
            "ghcr.io/astral-sh/uv:edge",
            staticRules,
            out var excludedByTagReason);
        var ignoredByPattern = OciImageDigestResolver.TryGetSkipReason(
            "ghcr.io/myorg/tooling/ci:1.2.3",
            staticRules,
            out var ignoredByPatternReason);

        await Assert.That(excludedByImage).IsTrue();
        await Assert.That(excludedByImageReason).Contains("exclude-images");
        await Assert.That(excludedByTag).IsTrue();
        await Assert.That(excludedByTagReason).Contains("exclude-tags");
        await Assert.That(ignoredByPattern).IsTrue();
        await Assert.That(ignoredByPatternReason).Contains("ignore-images");
    }

    [Test]
    public async Task ResolveAsync_UsesDockerAuths_WhenRegistryCredentialsExist()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var dockerConfigPath = Path.Combine(tempDir, "config.json");
            await File.WriteAllTextAsync(
                dockerConfigPath,
                """
                {
                  "auths": {
                    "https://ghcr.io": {
                      "auth": "dXNlcjp0b2tlbg=="
                    }
                  }
                }
                """);

            var handler = new StubHttpMessageHandler();
            handler.AddHead("https://ghcr.io/v2/astral-sh/uv/manifests/0.5.4", Digest);
            var resolver = CreateResolver(handler, dockerConfigPath: dockerConfigPath);

            var resolution = await resolver.ResolveAsync("ghcr.io/astral-sh/uv:0.5.4");

            await Assert.That(resolution.Digest).IsEqualTo(Digest);
            await Assert.That(handler.LastAuthorizationScheme).IsEqualTo("Basic");
            await Assert.That(handler.LastAuthorizationParameter).IsEqualTo("dXNlcjp0b2tlbg==");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public async Task ResolveAsync_CachesSuccessfulResolution()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddHead("https://ghcr.io/v2/astral-sh/uv/manifests/0.5.4", Digest);
        var resolver = CreateResolver(handler);

        var first = await resolver.ResolveAsync("docker://ghcr.io/astral-sh/uv:0.5.4");
        var second = await resolver.ResolveAsync("ghcr.io/astral-sh/uv:0.5.4");

        await Assert.That(first.Digest).IsEqualTo(second.Digest);
        await Assert.That(handler.RequestedUris.Count(uri => uri == "https://ghcr.io/v2/astral-sh/uv/manifests/0.5.4"))
            .IsEqualTo(1);
    }

    [Test]
    public async Task ResolveAsync_DockerHub_AnonymousImage_UsesBearerTokenFlow()
    {
        // Docker Hub's registry-1.docker.io returns 401 + WWW-Authenticate: Bearer for anonymous
        // requests. The resolver must request a short-lived token from the auth endpoint and
        // retry the HEAD with that token.
        const string manifestUri = "https://registry-1.docker.io/v2/library/node/manifests/20.11.1";
        const string tokenEndpoint = "https://auth.docker.io/token";
        const string bearerToken = "testbearertoken_abcxyz";

        var handler = new StubHttpMessageHandler();
        handler.AddBearerChallenge(
            manifestUri,
            realm: tokenEndpoint,
            service: "registry.docker.io",
            scope: "repository:library/node:pull");
        handler.AddTokenEndpoint(tokenEndpoint, bearerToken);
        handler.AddHeadWithBearer(manifestUri, bearerToken, Digest);

        var resolver = CreateResolver(handler);
        var resolution = await resolver.ResolveAsync("node:20.11.1");

        await Assert.That(resolution.Digest).IsEqualTo(Digest);
        await Assert.That(handler.RequestedUris.Count(u => u == manifestUri)).IsEqualTo(2); // 401 + retry
        await Assert.That(handler.RequestedUris.Any(u => u.StartsWith(tokenEndpoint))).IsTrue();
    }

    [Test]
    public async Task ResolveAsync_ImageNotFound_ReturnsNull()
    {
        // A 404 response means the image does not exist — return null rather than throwing.
        var handler = new StubHttpMessageHandler(); // unregistered URIs return 404 by default
        var resolver = CreateResolver(handler);

        var resolution = await resolver.ResolveAsync("ghcr.io/myorg/nonexistent:1.0.0");

        await Assert.That(resolution.Digest).IsNull();
        await Assert.That(resolution.SkipReason).IsNull();
    }

    [Test]
    public async Task ResolveAsync_ImageNotFoundAfterBearerTokenAuth_ReturnsNull()
    {
        // The registry requires auth (401 first), but after obtaining a bearer token the
        // manifest still returns 404. Should return null rather than throwing.
        const string manifestUri = "https://registry-1.docker.io/v2/library/ghost/manifests/4.0.0";
        const string tokenEndpoint = "https://auth.docker.io/token";
        const string bearerToken = "ghosttoken";

        var handler = new StubHttpMessageHandler();
        handler.AddBearerChallenge(
            manifestUri,
            realm: tokenEndpoint,
            service: "registry.docker.io",
            scope: "repository:library/ghost:pull");
        handler.AddTokenEndpoint(tokenEndpoint, bearerToken);
        // No AddHeadWithBearer — handler falls back to 404 for the authenticated retry.

        var resolver = CreateResolver(handler);
        var resolution = await resolver.ResolveAsync("ghost:4.0.0");

        await Assert.That(resolution.Digest).IsNull();
        await Assert.That(resolution.SkipReason).IsNull();
    }

    // network.timeout-seconds limits each request (§4.5.7). The bearer token flow sends three requests of 400 ms each,
    // longer than the limit of 1 s in all, and the resolution still succeeds.
    [Test]
    public async Task ResolveAsync_TimeoutAppliesToEachRequest_NotToTheirSum()
    {
        const string manifestUri = "https://registry-1.docker.io/v2/library/node/manifests/20.11.1";
        const string tokenEndpoint = "https://auth.docker.io/token";
        const string bearerToken = "testbearertoken_abcxyz";

        var handler = new StubHttpMessageHandler { Delay = TimeSpan.FromMilliseconds(400) };
        handler.AddBearerChallenge(manifestUri, realm: tokenEndpoint, service: "registry.docker.io", scope: "repository:library/node:pull");
        handler.AddTokenEndpoint(tokenEndpoint, bearerToken);
        handler.AddHeadWithBearer(manifestUri, bearerToken, Digest);

        var resolver = CreateResolver(handler, requestTimeout: TimeSpan.FromSeconds(1));
        var resolution = await resolver.ResolveAsync("node:20.11.1");

        await Assert.That(resolution.Digest).IsEqualTo(Digest);
        await Assert.That(handler.RequestedUris.Count).IsEqualTo(3);
    }

    [Test]
    public async Task ResolveAsync_RequestLongerThanTimeout_ThrowsTimeoutException()
    {
        const string manifestUri = "https://ghcr.io/v2/myorg/app/manifests/1.0.0";
        var handler = new StubHttpMessageHandler { Delay = TimeSpan.FromSeconds(10) };
        handler.AddHead(manifestUri, Digest);

        var resolver = CreateResolver(handler, requestTimeout: TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAsync<TimeoutException>(() => resolver.ResolveAsync("ghcr.io/myorg/app:1.0.0"));
    }

    // Only the token request is slow. A token request that fails with a status gives no token, and the resolver then
    // throws InvalidOperationException for the 401. TimeoutException shows that the timeout was not treated as such a
    // failed token request.
    [Test]
    public async Task ResolveAsync_TokenRequestLongerThanTimeout_ThrowsTimeoutException()
    {
        const string manifestUri = "https://registry-1.docker.io/v2/library/node/manifests/20.11.1";
        const string tokenEndpoint = "https://auth.docker.io/token";

        var handler = new StubHttpMessageHandler
        {
            Delay = TimeSpan.FromSeconds(10),
            DelayWhen = static request => request.RequestUri!.ToString().StartsWith(tokenEndpoint, StringComparison.Ordinal),
        };
        handler.AddBearerChallenge(manifestUri, realm: tokenEndpoint, service: "registry.docker.io", scope: "repository:library/node:pull");
        handler.AddTokenEndpoint(tokenEndpoint, "testbearertoken_abcxyz");
        handler.AddHeadWithBearer(manifestUri, "testbearertoken_abcxyz", Digest);

        var resolver = CreateResolver(handler, requestTimeout: TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAsync<TimeoutException>(() => resolver.ResolveAsync("node:20.11.1"));
        await Assert.That(handler.RequestedUris.Count(static uri => uri == manifestUri)).IsEqualTo(1);
    }

    private static OciImageDigestResolver CreateResolver(
        StubHttpMessageHandler handler,
        FixImagesConfig? config = null,
        string? dockerConfigPath = null,
        TimeSpan? requestTimeout = null)
    {
        // Use a non-existent path by default to isolate tests from the host's Docker configuration.
        // CI runners (e.g. GitHub Actions) may have Docker Hub credentials in ~/.docker/config.json,
        // which would bypass the bearer token challenge flow and cause test failures.
        dockerConfigPath ??= Path.Combine(Path.GetTempPath(), "__nonexistent_seiton_test_docker_config__.json");
        return new OciImageDigestResolver(new HttpClient(handler), config ?? new FixImagesConfig(), dockerConfigPath, requestTimeout);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly List<(Func<HttpRequestMessage, bool> Match, Func<HttpRequestMessage, HttpResponseMessage> Respond)> _handlers = [];

        /// <summary>How long each request takes before it answers. The wait ends when the request is canceled.</summary>
        public TimeSpan Delay { get; init; }

        /// <summary>The requests that <see cref="Delay"/> applies to, or null for all.</summary>
        public Func<HttpRequestMessage, bool>? DelayWhen { get; init; }

        public List<string> RequestedUris { get; } = [];
        public string? LastAuthorizationScheme { get; private set; }
        public string? LastAuthorizationParameter { get; private set; }

        public void AddHead(string uri, string digest, HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            _handlers.Add((
                req => req.Method == HttpMethod.Head
                    && req.RequestUri!.ToString() == uri,
                _ =>
                {
                    var response = new HttpResponseMessage(statusCode);
                    response.Headers.Add("Docker-Content-Digest", digest);
                    return response;
                }
            ));
        }

        // Adds a handler that returns 401 + WWW-Authenticate: Bearer for anonymous HEAD requests.
        public void AddBearerChallenge(string headUri, string realm, string? service, string? scope)
        {
            var wwwAuthenticate = BuildWwwAuthHeader(realm, service, scope);
            _handlers.Add((
                req => req.Method == HttpMethod.Head
                    && req.RequestUri!.ToString() == headUri
                    && req.Headers.Authorization is null,
                _ =>
                {
                    var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    response.Headers.TryAddWithoutValidation("WWW-Authenticate", wwwAuthenticate);
                    return response;
                }
            ));
        }

        // Adds a handler for the OCI token endpoint that returns an access_token JSON payload.
        public void AddTokenEndpoint(string tokenBaseUri, string token)
        {
            _handlers.Add((
                req => req.Method == HttpMethod.Get
                    && req.RequestUri!.ToString().StartsWith(tokenBaseUri, StringComparison.Ordinal),
                _ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $"{{\"access_token\":\"{token}\",\"token\":\"{token}\"}}",
                        System.Text.Encoding.UTF8,
                        "application/json"),
                }));
        }

        // Adds a handler for a HEAD request authenticated with a specific Bearer token.
        public void AddHeadWithBearer(string uri, string bearerToken, string digest)
        {
            _handlers.Add((
                req => req.Method == HttpMethod.Head
                    && req.RequestUri!.ToString() == uri
                    && req.Headers.Authorization?.Scheme == "Bearer"
                    && req.Headers.Authorization?.Parameter == bearerToken,
                _ =>
                {
                    var response = new HttpResponseMessage(HttpStatusCode.OK);
                    response.Headers.Add("Docker-Content-Digest", digest);
                    return response;
                }
            ));
        }

        private static string BuildWwwAuthHeader(string realm, string? service, string? scope)
        {
            var sb = new System.Text.StringBuilder("Bearer realm=\"").Append(realm).Append('"');
            if (service is not null)
            {
                sb.Append(",service=\"").Append(service).Append('"');
            }

            if (scope is not null)
            {
                sb.Append(",scope=\"").Append(scope).Append('"');
            }

            return sb.ToString();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.ToString();
            RequestedUris.Add(uri);
            LastAuthorizationScheme = request.Headers.Authorization?.Scheme;
            LastAuthorizationParameter = request.Headers.Authorization?.Parameter;

            if (Delay > TimeSpan.Zero && (DelayWhen is null || DelayWhen(request)))
            {
                await Task.Delay(Delay, cancellationToken);
            }

            foreach (var (match, respond) in _handlers)
            {
                if (match(request))
                {
                    return respond(request);
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
