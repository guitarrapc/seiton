using System.Net;
using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.PinRemediation;

namespace Seiton.Core.Tests;

public sealed class GitHubActionShaResolverTests
{
    [Test]
    public async Task TryGetSkipReasonForUsesRef_ThrowsArgumentNull_WhenUsesRefIsNull()
    {
        try
        {
            _ = GitHubActionShaResolver.TryGetSkipReasonForUsesRef(null!, new FixPinningConfig(), out _);
            throw new Exception("Expected ArgumentNullException was not thrown.");
        }
        catch (ArgumentNullException ex)
        {
            await Assert.That(ex.ParamName).IsEqualTo("usesRef");
        }
    }

    [Test]
    public async Task TryGetSkipReasonForUsesRef_ThrowsArgumentNull_WhenPinningConfigIsNull()
    {
        try
        {
            _ = GitHubActionShaResolver.TryGetSkipReasonForUsesRef("actions/checkout@v4", null!, out _);
            throw new Exception("Expected ArgumentNullException was not thrown.");
        }
        catch (ArgumentNullException ex)
        {
            await Assert.That(ex.ParamName).IsEqualTo("pinningConfig");
        }
    }

    // The request URI turns the first and last names into repos/victim/repo, which the stub answers with a commit.
    [Test]
    [Arguments("evil", @"x\..\..\victim\repo")]
    [Arguments("evil", "..")]
    [Arguments("evil/../victim", "repo")]
    public async Task ResolveAsync_NameGitHubCannotHave_SkipsWithoutRequest(string owner, string repo)
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/victim/repo/git/ref/tags/v1",
            """{ "object": { "type": "commit", "sha": "0123456789abcdef0123456789abcdef01234567" } }""");
        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });

        var resolution = await resolver.ResolveAsync(owner, repo, "v1");

        await Assert.That(resolution.Sha).IsNull();
        await Assert.That(resolution.SkipReason).Contains("not a GitHub repository name");
        await Assert.That(handler.RequestedUris).IsEmpty();
    }

    [Test]
    public async Task TryGetSkipReasonForUsesRef_NameGitHubCannotHave_GivesReason()
    {
        var skipped = GitHubActionShaResolver.TryGetSkipReasonForUsesRef(@"evil/x\..\..\victim\repo@v1", new FixPinningConfig(), out var reason);

        await Assert.That(skipped).IsTrue();
        await Assert.That(reason).Contains("not a GitHub repository name");
    }

    [Test]
    public async Task ResolveAsync_ReturnsCommitSha_ForDirectTagReference()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/git/ref/tags/v4",
            """
            {
              "object": {
                "type": "commit",
                "sha": "0123456789abcdef0123456789abcdef01234567"
              }
            }
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });

        var resolution = await resolver.ResolveAsync("actions", "checkout", "v4");

        await Assert.That(resolution.Sha).IsEqualTo("0123456789abcdef0123456789abcdef01234567");
        await Assert.That(resolution.TagComment).IsEqualTo("v4");
    }

    [Test]
    public async Task ResolveAsync_FollowsAnnotatedTag_ToCommitSha()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/cache/git/ref/tags/v3.3.1",
            """
            {
              "object": {
                "type": "tag",
                "sha": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
              }
            }
            """);
        handler.AddJson(
            "https://api.github.com/repos/actions/cache/git/tags/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            """
            {
              "object": {
                "type": "commit",
                "sha": "fedcba9876543210fedcba9876543210fedcba98"
              }
            }
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });

        var resolution = await resolver.ResolveAsync("actions", "cache", "v3.3.1");

        await Assert.That(resolution.Sha).IsEqualTo("fedcba9876543210fedcba9876543210fedcba98");
        await Assert.That(resolution.TagComment).IsEqualTo("v3.3.1");
    }

    // With ghes-fallback, the host is decided once per repository, as for the online rules (§4.5.7): GHES, or
    // github.com when GHES answers 404 for the repository. One resolution never combines the answers of the two hosts.
    private const string GhesApiUrl = "https://ghes.example.com/api/v3";
    private static readonly GitHubNetworkConfig GhesWithFallback = new() { GhesApiUrl = GhesApiUrl, GhesFallback = true };

    [Test]
    public async Task ResolveAsync_GhesFallback_RepositoryNotOnGhes_ResolvesOnGitHubCom()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddStatus($"{GhesApiUrl}/repos/actions/setup-go", HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/tags/v5",
            """{ "object": { "type": "commit", "sha": "1111111111111111111111111111111111111111" } }""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, GhesWithFallback);
        var resolution = await resolver.ResolveAsync("actions", "setup-go", "v5");

        await Assert.That(resolution.Sha).IsEqualTo("1111111111111111111111111111111111111111");
        await Assert.That(handler.RequestedUris).Contains($"{GhesApiUrl}/repos/actions/setup-go");
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith($"{GhesApiUrl}/repos/actions/setup-go/", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_GhesFallback_RepositoryNotOnGhes_ResolvesEveryRefOnGitHubCom()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddStatus($"{GhesApiUrl}/repos/actions/setup-go", HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/tags/v5.0.0",
            """{ "object": { "type": "commit", "sha": "1111111111111111111111111111111111111111" } }""");
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/tags/v4.0.0",
            """{ "object": { "type": "commit", "sha": "2222222222222222222222222222222222222222" } }""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, GhesWithFallback);
        var v5 = await resolver.ResolveAsync("actions", "setup-go", "v5.0.0");
        var v4 = await resolver.ResolveAsync("actions", "setup-go", "v4.0.0");

        await Assert.That(v5.Sha).IsEqualTo("1111111111111111111111111111111111111111");
        await Assert.That(v4.Sha).IsEqualTo("2222222222222222222222222222222222222222");
        await Assert.That(handler.RequestedUris.Count(static uri => uri == $"{GhesApiUrl}/repos/actions/setup-go")).IsEqualTo(1);
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith($"{GhesApiUrl}/repos/actions/setup-go/", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_GhesFallback_RepositoryOnGhes_ResolvesOnGhes()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson($"{GhesApiUrl}/repos/actions/setup-go", """{ "default_branch": "main" }""");
        handler.AddJson(
            $"{GhesApiUrl}/repos/actions/setup-go/git/ref/tags/v5.0.0",
            """{ "object": { "type": "commit", "sha": "3333333333333333333333333333333333333333" } }""");
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/tags/v5.0.0",
            """{ "object": { "type": "commit", "sha": "1111111111111111111111111111111111111111" } }""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, GhesWithFallback);
        var resolution = await resolver.ResolveAsync("actions", "setup-go", "v5.0.0");

        await Assert.That(resolution.Sha).IsEqualTo("3333333333333333333333333333333333333333");
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith("https://api.github.com/", StringComparison.Ordinal))).IsFalse();
    }

    // The case that wrote a commit of another repository into a workflow: the GHES repository lacks the ref, and the
    // repository of the same name on github.com has it.
    [Test]
    public async Task ResolveAsync_GhesFallback_RepositoryOnGhesWithoutRef_IsNotPinnedToGitHubComCommit()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson($"{GhesApiUrl}/repos/actions/setup-go", """{ "default_branch": "main" }""");
        handler.AddStatus($"{GhesApiUrl}/repos/actions/setup-go/git/ref/tags/v5", HttpStatusCode.NotFound);
        handler.AddStatus($"{GhesApiUrl}/repos/actions/setup-go/git/ref/heads/v5", HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/tags/v5",
            """{ "object": { "type": "commit", "sha": "1111111111111111111111111111111111111111" } }""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, GhesWithFallback);

        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync("actions", "setup-go", "v5"));
        await Assert.That(handler.RequestedUris).Contains($"{GhesApiUrl}/repos/actions/setup-go/git/ref/heads/v5");
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith("https://api.github.com/", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_GhesFallback_RepositoryOnGhes_MinAgeDoesNotReadGitHubComReleasesOrTags()
    {
        var oldDate = DateTimeOffset.UtcNow.AddDays(-30).ToString("O");
        var handler = new StubHttpMessageHandler();
        handler.AddJson($"{GhesApiUrl}/repos/actions/setup-go", """{ "default_branch": "main" }""");
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/releases?per_page=100",
            $$"""[ { "tag_name": "v5.0.0", "published_at": "{{oldDate}}" } ]""");
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/tags?per_page=100",
            """[ { "name": "v5.0.0", "commit": { "sha": "1111111111111111111111111111111111111111" } } ]""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 7 }, GhesWithFallback);
        var resolution = await resolver.ResolveAsync("actions", "setup-go", "v5");

        await Assert.That(resolution.Sha).IsNull();
        await Assert.That(resolution.SkipReason).Contains("no eligible tag");
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith("https://api.github.com/", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    [Arguments(HttpStatusCode.InternalServerError)]
    [Arguments(HttpStatusCode.Forbidden)]
    [Arguments(HttpStatusCode.Unauthorized)]
    public async Task ResolveAsync_GhesFallback_RepositoryLookupFails_SendsNothingToGitHubCom(HttpStatusCode status)
    {
        var handler = new StubHttpMessageHandler();
        handler.AddStatus($"{GhesApiUrl}/repos/actions/setup-go", status);
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/tags/v5",
            """{ "object": { "type": "commit", "sha": "1111111111111111111111111111111111111111" } }""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, GhesWithFallback);

        await Assert.ThrowsAsync<HttpRequestException>(() => resolver.ResolveAsync("actions", "setup-go", "v5"));
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith("https://api.github.com/", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_WithoutGhesFallback_RepositoryNotOnGhes_SendsNothingToGitHubCom()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/tags/v5",
            """{ "object": { "type": "commit", "sha": "1111111111111111111111111111111111111111" } }""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, new GitHubNetworkConfig { GhesApiUrl = GhesApiUrl });

        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync("actions", "setup-go", "v5"));
        await Assert.That(handler.RequestedUris).Contains($"{GhesApiUrl}/repos/actions/setup-go/git/ref/tags/v5");
        await Assert.That(handler.RequestedUris).DoesNotContain($"{GhesApiUrl}/repos/actions/setup-go");
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith("https://api.github.com/", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_GhesFallback_RepositoryOnGhes_IsLookedUpOnceForAllRefs()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson($"{GhesApiUrl}/repos/actions/setup-go", """{ "default_branch": "main" }""");
        handler.AddJson(
            $"{GhesApiUrl}/repos/actions/setup-go/git/ref/tags/v5.0.0",
            """{ "object": { "type": "commit", "sha": "3333333333333333333333333333333333333333" } }""");
        handler.AddJson(
            $"{GhesApiUrl}/repos/actions/setup-go/git/ref/tags/v4.0.0",
            """{ "object": { "type": "commit", "sha": "4444444444444444444444444444444444444444" } }""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, GhesWithFallback);
        var v5 = await resolver.ResolveAsync("actions", "setup-go", "v5.0.0");
        var v4 = await resolver.ResolveAsync("actions", "setup-go", "v4.0.0");

        await Assert.That(v5.Sha).IsEqualTo("3333333333333333333333333333333333333333");
        await Assert.That(v4.Sha).IsEqualTo("4444444444444444444444444444444444444444");
        await Assert.That(handler.RequestedUris.Count(static uri => uri == $"{GhesApiUrl}/repos/actions/setup-go")).IsEqualTo(1);
    }

    // The stub answers 500 to both lookups. A second lookup on GHES shows that the first failure was not kept as the
    // host of the repository.
    [Test]
    public async Task ResolveAsync_GhesFallback_FailedRepositoryLookup_IsNotKept()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddStatus($"{GhesApiUrl}/repos/actions/setup-go", HttpStatusCode.InternalServerError);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, GhesWithFallback);
        await Assert.ThrowsAsync<HttpRequestException>(() => resolver.ResolveAsync("actions", "setup-go", "v5.0.0"));
        await Assert.ThrowsAsync<HttpRequestException>(() => resolver.ResolveAsync("actions", "setup-go", "v5.0.0"));

        await Assert.That(handler.RequestedUris.Count(static uri => uri == $"{GhesApiUrl}/repos/actions/setup-go")).IsEqualTo(2);
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith("https://api.github.com/", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_GhesFallback_RepositoryNotOnGhes_MinAgeReadsGitHubComOnly()
    {
        var oldDate = DateTimeOffset.UtcNow.AddDays(-30).ToString("O");
        var handler = new StubHttpMessageHandler();
        handler.AddStatus($"{GhesApiUrl}/repos/actions/setup-go", HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/releases?per_page=100",
            $$"""[ { "tag_name": "v5.0.0", "published_at": "{{oldDate}}" } ]""");
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/tags/v5.0.0",
            """{ "object": { "type": "commit", "sha": "1111111111111111111111111111111111111111" } }""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 7 }, GhesWithFallback);
        var resolution = await resolver.ResolveAsync("actions", "setup-go", "v5");

        await Assert.That(resolution.Sha).IsEqualTo("1111111111111111111111111111111111111111");
        await Assert.That(resolution.TagComment).IsEqualTo("v5.0.0");
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith($"{GhesApiUrl}/repos/actions/setup-go/", StringComparison.Ordinal))).IsFalse();
    }

    // network.timeout-seconds limits each request (§4.5.7). Three requests of 400 ms each take longer than the limit
    // of 1 s in all, and the resolution still succeeds.
    [Test]
    public async Task ResolveAsync_TimeoutAppliesToEachRequest_NotToTheirSum()
    {
        const string sha = "0f877adfd3890a2333b954ab9a43d45c4b48e456";
        var handler = new StubHttpMessageHandler { Delay = TimeSpan.FromMilliseconds(400) };
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1",
            $$"""{ "object": { "type": "commit", "sha": "{{sha}}" } }""");
        handler.AddJson(
            $"https://api.github.com/repos/guitarrapc/setup-seiton/commits/{sha}",
            """{ "commit": { "committer": { "date": "2024-01-01T00:00:00Z" } } }""");
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/tags?per_page=100",
            $$"""[ { "name": "v1.0.2", "commit": { "sha": "{{sha}}" } } ]""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, requestTimeout: TimeSpan.FromSeconds(1));
        var resolution = await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1");

        await Assert.That(resolution.Sha).IsEqualTo(sha);
        await Assert.That(resolution.TagComment).IsEqualTo("v1.0.2");
        await Assert.That(handler.RequestedUris.Count).IsEqualTo(3);
    }

    [Test]
    public async Task ResolveAsync_RequestLongerThanTimeout_ThrowsTimeoutException()
    {
        var handler = new StubHttpMessageHandler { Delay = TimeSpan.FromSeconds(10) };
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/tags/v5.0.0",
            """{ "object": { "type": "commit", "sha": "1111111111111111111111111111111111111111" } }""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, requestTimeout: TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAsync<TimeoutException>(() => resolver.ResolveAsync("actions", "setup-go", "v5.0.0"));
    }

    [Test]
    public async Task ResolveAsync_GhesFallback_RepositoryLookupTimesOut_SendsNothingToGitHubCom()
    {
        var handler = new StubHttpMessageHandler { Delay = TimeSpan.FromSeconds(10) };
        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, GhesWithFallback, TimeSpan.FromMilliseconds(200));

        // The second call must look the repository up again, because a lookup that timed out decides no host.
        await Assert.ThrowsAsync<TimeoutException>(() => resolver.ResolveAsync("actions", "setup-go", "v5"));
        await Assert.ThrowsAsync<TimeoutException>(() => resolver.ResolveAsync("actions", "setup-go", "v5"));
        await Assert.That(handler.RequestedUris).IsEquivalentTo([$"{GhesApiUrl}/repos/actions/setup-go", $"{GhesApiUrl}/repos/actions/setup-go"]);
    }

    // One resolver serves every repository of a run. The answer for one repository must not decide the host of
    // another. Otherwise a repository on GHES would be read from github.com after another repository got a 404, and
    // a repository that GHES does not have would be read from GHES after another repository was found there.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ResolveAsync_GhesFallback_HostIsDecidedForEachRepository(bool notOnGhesFirst)
    {
        var handler = new StubHttpMessageHandler();
        handler.AddStatus($"{GhesApiUrl}/repos/actions/setup-go", HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/tags/v5.0.0",
            """{ "object": { "type": "commit", "sha": "1111111111111111111111111111111111111111" } }""");
        handler.AddJson($"{GhesApiUrl}/repos/actions/cache", """{ "default_branch": "main" }""");
        handler.AddJson(
            $"{GhesApiUrl}/repos/actions/cache/git/ref/tags/v4.0.0",
            """{ "object": { "type": "commit", "sha": "3333333333333333333333333333333333333333" } }""");
        handler.AddJson(
            "https://api.github.com/repos/actions/cache/git/ref/tags/v4.0.0",
            """{ "object": { "type": "commit", "sha": "2222222222222222222222222222222222222222" } }""");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, GhesWithFallback);
        ActionShaResolution setupGo;
        ActionShaResolution cache;
        if (notOnGhesFirst)
        {
            setupGo = await resolver.ResolveAsync("actions", "setup-go", "v5.0.0");
            cache = await resolver.ResolveAsync("actions", "cache", "v4.0.0");
        }
        else
        {
            cache = await resolver.ResolveAsync("actions", "cache", "v4.0.0");
            setupGo = await resolver.ResolveAsync("actions", "setup-go", "v5.0.0");
        }

        await Assert.That(setupGo.Sha).IsEqualTo("1111111111111111111111111111111111111111");
        await Assert.That(cache.Sha).IsEqualTo("3333333333333333333333333333333333333333");
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith("https://api.github.com/repos/actions/cache/", StringComparison.Ordinal))).IsFalse();
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith($"{GhesApiUrl}/repos/actions/setup-go/", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_CallerCancellation_IsNotReportedAsTimeout()
    {
        var handler = new StubHttpMessageHandler { Delay = TimeSpan.FromSeconds(10) };
        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 }, requestTimeout: TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAsync<TaskCanceledException>(() => resolver.ResolveAsync("actions", "setup-go", "v5.0.0", cts.Token));
    }

    // A config file in the linted repository can set ghes-api-url and fix.pinning.enable-network. A request goes to the
    // GHES origin only when GITHUB_API_URL names it. Otherwise nothing is sent, not even to api.github.com: the GHES
    // answer decides whether github.com is asked.
    [Test]
    [Arguments(null, false)]
    [Arguments("https://ghes.example.com/api/v3", true)]
    [Arguments("https://other.example.com/api/v3", false)]
    [NotInParallel("SEITON_GITHUB_TOKEN")]
    public async Task ResolveAsync_Ghes_SendsOnlyToTrustedOrigin(string? trustedGhesApiUrl, bool trusted)
    {
        const string Ghes = "https://ghes.example.com/api/v3/repos/actions/setup-go";
        const string Public = "https://api.github.com/repos/actions/setup-go/git/ref/tags/v5";
        var handler = new StubHttpMessageHandler();
        handler.AddStatus(Ghes, HttpStatusCode.NotFound);
        handler.AddJson(Public, """{ "object": { "type": "commit", "sha": "1111111111111111111111111111111111111111" } }""");
        var previous = Environment.GetEnvironmentVariable("SEITON_GITHUB_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("SEITON_GITHUB_TOKEN", "test-token");
            var resolver = new GitHubActionShaResolver(
                new HttpClient(handler),
                new FixPinningConfig { MinAgeDays = 0 },
                new GitHubNetworkConfig { GhesApiUrl = "https://ghes.example.com/api/v3", GhesFallback = true },
                trustedGhesApiUrl: trustedGhesApiUrl);
            if (trusted)
            {
                _ = await resolver.ResolveAsync("actions", "setup-go", "v5");
            }
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync("actions", "setup-go", "v5"));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("SEITON_GITHUB_TOKEN", previous);
        }

        await Assert.That(handler.RequestedUris.Count > 0).IsEqualTo(trusted);
        await Assert.That(handler.AuthorizedUris.Contains(Ghes)).IsEqualTo(trusted);
        await Assert.That(handler.AuthorizedUris.Contains(Public)).IsEqualTo(trusted);
    }

    [Test]
    public async Task ResolveAsync_ReturnsNull_WhenReferenceMatchesSkipRules()
    {
        var handler = new StubHttpMessageHandler();
        var resolver = CreateResolver(
            handler,
            new FixPinningConfig
            {
                ExcludeBranches = ["main"],
                IgnoreActions = [new IgnoreActionEntry("actions/checkout", "*")],
            });

        var skippedBranch = await resolver.ResolveAsync("actions", "checkout", "main");
        var skippedAction = await resolver.ResolveAsync("actions", "checkout", "v4");

        await Assert.That(skippedBranch.Sha).IsNull();
        await Assert.That(skippedBranch.TagComment).IsNull();
        await Assert.That(skippedBranch.SkipReason).IsEqualTo("pinning skipped: ref 'main' matches fix.pinning.exclude-branches for 'actions/checkout'");
        await Assert.That(skippedAction.Sha).IsNull();
        await Assert.That(skippedAction.TagComment).IsNull();
        await Assert.That(skippedAction.SkipReason).IsEqualTo("pinning skipped: 'actions/checkout@v4' matches fix.pinning.ignore-actions");
        await Assert.That(handler.RequestedUris).IsEmpty();
    }

    [Test]
    public async Task ResolveAsync_ReturnsNull_WhenTagIsTooNew_ForLightweightTag()
    {
        var recentDate = DateTimeOffset.UtcNow.AddDays(-1).ToString("o");
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/releases?per_page=100",
            $$"""
            [
              {
                "tag_name": "v4",
                "published_at": "{{recentDate}}"
              }
            ]
            """);
        handler.AddJson("https://api.github.com/repos/actions/checkout/tags?per_page=100", "[]");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 14 });
        var resolution = await resolver.ResolveAsync("actions", "checkout", "v4");

        await Assert.That(resolution.Sha).IsNull();
        await Assert.That(resolution.TagComment).IsNull();
        await Assert.That(resolution.SkipReason).Contains("min-age-days=14");
    }

    [Test]
    public async Task ResolveAsync_ReturnsNull_WhenTagIsTooNew_ForAnnotatedTag()
    {
        var recentDate = DateTimeOffset.UtcNow.AddDays(-1).ToString("o");
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/cache/releases?per_page=100",
            $$"""
            [
              {
                "tag_name": "v3.3.1",
                "published_at": "{{recentDate}}"
              }
            ]
            """);
        handler.AddJson("https://api.github.com/repos/actions/cache/tags?per_page=100", "[]");

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 14 });
        var resolution = await resolver.ResolveAsync("actions", "cache", "v3.3.1");

        await Assert.That(resolution.Sha).IsNull();
        await Assert.That(resolution.TagComment).IsNull();
    }

    [Test]
    public async Task ResolveAsync_ReturnsSha_WhenTagIsOldEnough()
    {
        var oldDate = DateTimeOffset.UtcNow.AddDays(-30).ToString("o");
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/releases?per_page=100",
            $$"""
            [
              {
                "tag_name": "v4",
                "published_at": "{{oldDate}}"
              }
            ]
            """);
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/git/ref/tags/v4",
            """
            {
              "object": {
                "type": "commit",
                "sha": "0123456789abcdef0123456789abcdef01234567"
              }
            }
            """);
        handler.AddJson("https://api.github.com/repos/actions/checkout/tags?per_page=100", "[]");
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/commits/0123456789abcdef0123456789abcdef01234567",
            $$"""
            {
              "sha": "0123456789abcdef0123456789abcdef01234567",
              "commit": {
                "committer": {
                  "date": "{{oldDate}}"
                }
              }
            }
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 14 });
        var resolution = await resolver.ResolveAsync("actions", "checkout", "v4");

        await Assert.That(resolution.Sha).IsEqualTo("0123456789abcdef0123456789abcdef01234567");
        await Assert.That(resolution.TagComment).IsEqualTo("v4");
    }

    [Test]
    public async Task ResolveAsync_ReturnsSha_WhenMinAgeDaysIsZero_DisablesAgeCheck()
    {
        var recentDate = DateTimeOffset.UtcNow.AddDays(-1).ToString("o");
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/git/ref/tags/v4",
            """
            {
              "object": {
                "type": "commit",
                "sha": "0123456789abcdef0123456789abcdef01234567"
              }
            }
            """);
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/commits/0123456789abcdef0123456789abcdef01234567",
            $$"""
            {
              "sha": "0123456789abcdef0123456789abcdef01234567",
              "commit": {
                "committer": {
                  "date": "{{recentDate}}"
                }
              }
            }
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });
        var resolution = await resolver.ResolveAsync("actions", "checkout", "v4");

        await Assert.That(resolution.Sha).IsEqualTo("0123456789abcdef0123456789abcdef01234567");
        await Assert.That(resolution.TagComment).IsEqualTo("v4");
    }

    [Test]
    public async Task ResolveAsync_FallsBackToBranchReference_WhenTagReferenceIsMissing_AndMinAgeDaysIsZero()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddStatus(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1",
            HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/heads/v1",
            """
            {
              "object": {
                "type": "commit",
                "sha": "0f877adfd3890a2333b954ab9a43d45c4b48e456"
              }
            }
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });
        var resolution = await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1");

        await Assert.That(resolution.Sha).IsEqualTo("0f877adfd3890a2333b954ab9a43d45c4b48e456");
        await Assert.That(resolution.TagComment).IsEqualTo("v1");
        await Assert.That(handler.RequestedUris).Contains("https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1");
        await Assert.That(handler.RequestedUris).Contains("https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/heads/v1");
    }

    [Test]
    public async Task ResolveAsync_PrefersConcreteTagComment_WhenBranchAliasResolvesToTaggedCommit()
    {
        const string sharedSha = "0f877adfd3890a2333b954ab9a43d45c4b48e456";
        var handler = new StubHttpMessageHandler();
        handler.AddStatus(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1",
            HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/heads/v1",
            $$"""
            {
              "object": {
                "type": "commit",
                "sha": "{{sharedSha}}"
              }
            }
            """);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/tags?per_page=100",
            $$"""
            [
              {
                "name": "v1.0.2",
                "commit": {
                  "sha": "{{sharedSha}}"
                }
              }
            ]
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });
        var resolution = await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1");

        await Assert.That(resolution.Sha).IsEqualTo(sharedSha);
        await Assert.That(resolution.TagComment).IsEqualTo("v1.0.2");
    }

    [Test]
    public async Task ResolveAsync_PrefersConcreteTagComment_WhenMajorTagDirectlyResolvesToTaggedCommit()
    {
        const string sharedSha = "0f877adfd3890a2333b954ab9a43d45c4b48e456";
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1",
            $$"""
            {
              "object": {
                "type": "commit",
                "sha": "{{sharedSha}}"
              }
            }
            """);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/tags?per_page=100",
            $$"""
            [
              {
                "name": "v1.0.2",
                "commit": {
                  "sha": "{{sharedSha}}"
                }
              },
              {
                "name": "v1.0.1",
                "commit": {
                  "sha": "{{sharedSha}}"
                }
              }
            ]
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });
        var resolution = await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1");

        await Assert.That(resolution.Sha).IsEqualTo(sharedSha);
        await Assert.That(resolution.TagComment).IsEqualTo("v1.0.2");
    }

    [Test]
    public async Task ResolveAsync_PrefersHighestSemverTagComment_WhenMultipleCompatibleTagsPointToSameCommit()
    {
        const string sharedSha = "0f877adfd3890a2333b954ab9a43d45c4b48e456";
        var handler = new StubHttpMessageHandler();
        handler.AddStatus(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1",
            HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/heads/v1",
            $$"""
            {
              "object": {
                "type": "commit",
                "sha": "{{sharedSha}}"
              }
            }
            """);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/tags?per_page=100",
            $$"""
            [
              {
                "name": "v1",
                "commit": {
                  "sha": "{{sharedSha}}"
                }
              },
              {
                "name": "v1.0.2",
                "commit": {
                  "sha": "{{sharedSha}}"
                }
              },
              {
                "name": "v1.0.1",
                "commit": {
                  "sha": "{{sharedSha}}"
                }
              }
            ]
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });
        var resolution = await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1");

        await Assert.That(resolution.Sha).IsEqualTo(sharedSha);
        await Assert.That(resolution.TagComment).IsEqualTo("v1.0.2");
    }

    [Test]
    public async Task ResolveAsync_KeepsBranchAliasComment_WhenNoCompatibleTagPointsToResolvedCommit()
    {
        const string branchSha = "0f877adfd3890a2333b954ab9a43d45c4b48e456";
        var handler = new StubHttpMessageHandler();
        handler.AddStatus(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1",
            HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/heads/v1",
            $$"""
            {
              "object": {
                "type": "commit",
                "sha": "{{branchSha}}"
              }
            }
            """);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/tags?per_page=100",
            """
            [
              {
                "name": "v1.0.2",
                "commit": {
                  "sha": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
                }
              }
            ]
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });
        var resolution = await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1");

        await Assert.That(resolution.Sha).IsEqualTo(branchSha);
        await Assert.That(resolution.TagComment).IsEqualTo("v1");
    }

    [Test]
    public async Task ResolveAsync_CachesCanonicalTagComment_PerVersionFamily()
    {
        const string sharedSha = "0f877adfd3890a2333b954ab9a43d45c4b48e456";
        var handler = new StubHttpMessageHandler();
        handler.AddStatus(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1",
            HttpStatusCode.NotFound);
        handler.AddStatus(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v2",
            HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/heads/v1",
            $$"""
            {
              "object": {
                "type": "commit",
                "sha": "{{sharedSha}}"
              }
            }
            """);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/heads/v2",
            $$"""
            {
              "object": {
                "type": "commit",
                "sha": "{{sharedSha}}"
              }
            }
            """);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/tags?per_page=100",
            $$"""
            [
              {
                "name": "v1.0.2",
                "commit": {
                  "sha": "{{sharedSha}}"
                }
              },
              {
                "name": "v2.0.1",
                "commit": {
                  "sha": "{{sharedSha}}"
                }
              }
            ]
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });
        var v1Resolution = await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1");
        var v2Resolution = await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v2");

        await Assert.That(v1Resolution.TagComment).IsEqualTo("v1.0.2");
        await Assert.That(v2Resolution.TagComment).IsEqualTo("v2.0.1");
    }

    [Test]
    public async Task ResolveAsync_DoesNotQueryTagsForCanonicalization_WhenMinAgeAlreadySelectedConcreteTag()
    {
        var oldDate = DateTimeOffset.UtcNow.AddDays(-30).ToString("o");
        const string sharedSha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/releases?per_page=100",
            $$"""
            [
              {
                "tag_name": "v1.0.2",
                "published_at": "{{oldDate}}"
              }
            ]
            """);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1.0.2",
            $$"""
            {
              "object": {
                "type": "commit",
                "sha": "{{sharedSha}}"
              }
            }
            """);
        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 14 });
        var resolution = await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1");

        await Assert.That(resolution.Sha).IsEqualTo(sharedSha);
        await Assert.That(resolution.TagComment).IsEqualTo("v1.0.2");
        await Assert.That(handler.RequestedUris.Count(uri =>
            uri == "https://api.github.com/repos/guitarrapc/setup-seiton/tags?per_page=100")).IsEqualTo(0);
    }

    [Test]
    public async Task ResolveAsync_GhesFallback_CanonicalTagLookup_DoesNotReadGitHubCom_ForRepositoryOnGhes()
    {
        const string sharedSha = "0f877adfd3890a2333b954ab9a43d45c4b48e456";
        var handler = new StubHttpMessageHandler();
        handler.AddJson($"{GhesApiUrl}/repos/guitarrapc/setup-seiton", """{ "default_branch": "main" }""");
        handler.AddStatus(
            "https://ghes.example.com/api/v3/repos/guitarrapc/setup-seiton/git/ref/tags/v1",
            HttpStatusCode.NotFound);
        handler.AddJson(
            "https://ghes.example.com/api/v3/repos/guitarrapc/setup-seiton/git/ref/heads/v1",
            $$"""
            {
              "object": {
                "type": "commit",
                "sha": "{{sharedSha}}"
              }
            }
            """);
        handler.AddStatus(
            "https://ghes.example.com/api/v3/repos/guitarrapc/setup-seiton/tags?per_page=100",
            HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/tags?per_page=100",
            $$"""
            [
              {
                "name": "v1.0.2",
                "commit": {
                  "sha": "{{sharedSha}}"
                }
              }
            ]
            """);

        var resolver = CreateResolver(
            handler,
            new FixPinningConfig { MinAgeDays = 0 },
            new GitHubNetworkConfig
            {
                GhesApiUrl = "https://ghes.example.com/api/v3",
                GhesFallback = true,
            });
        var resolution = await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1");

        await Assert.That(resolution.Sha).IsEqualTo(sharedSha);
        await Assert.That(resolution.TagComment).IsEqualTo("v1");
        await Assert.That(handler.RequestedUris).Contains("https://ghes.example.com/api/v3/repos/guitarrapc/setup-seiton/tags?per_page=100");
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith("https://api.github.com/", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_DoesNotPerformCanonicalTagLookup_WhenRefIsAlreadyConcreteSemverTag()
    {
        const string sha = "0f877adfd3890a2333b954ab9a43d45c4b48e456";
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1.0.2",
            $$"""
            {
              "object": {
                "type": "commit",
                "sha": "{{sha}}"
              }
            }
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });
        var resolution = await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1.0.2");

        await Assert.That(resolution.Sha).IsEqualTo(sha);
        await Assert.That(resolution.TagComment).IsEqualTo("v1.0.2");
        await Assert.That(handler.RequestedUris.Any(uri =>
            uri == "https://api.github.com/repos/guitarrapc/setup-seiton/tags?per_page=100")).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_Throws_WhenTagAndBranchReferencesAreMissing()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddStatus(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1",
            HttpStatusCode.NotFound);
        handler.AddStatus(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/heads/v1",
            HttpStatusCode.NotFound);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });

        await Assert.That(async () => await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1"))
            .Throws<InvalidOperationException>();
        await Assert.That(handler.RequestedUris).Contains("https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1");
        await Assert.That(handler.RequestedUris).Contains("https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/heads/v1");
    }

    [Test]
    public async Task ResolveAsync_DoesNotFallbackToBranch_WhenTagLookupFailsWithNon404()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddStatus(
            "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1",
            HttpStatusCode.Forbidden);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });

        await Assert.That(async () => await resolver.ResolveAsync("guitarrapc", "setup-seiton", "v1"))
            .Throws<InvalidOperationException>();
        await Assert.That(handler.RequestedUris).Contains("https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/tags/v1");
        await Assert.That(handler.RequestedUris.Count(uri => uri == "https://api.github.com/repos/guitarrapc/setup-seiton/git/ref/heads/v1"))
            .IsEqualTo(0);
    }

    [Test]
    public async Task ResolveAsync_SelectsOlderEligibleReleaseCandidate_WhenNewestReleaseIsTooNew()
    {
        var recentDate = DateTimeOffset.UtcNow.AddDays(-1).ToString("o");
        var oldDate = DateTimeOffset.UtcNow.AddDays(-30).ToString("o");
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/releases?per_page=100",
            $$"""
            [
              {
                "tag_name": "v4.2.0",
                "published_at": "{{recentDate}}"
              },
              {
                "tag_name": "v4.1.0",
                "published_at": "{{oldDate}}"
              }
            ]
            """);
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/git/ref/tags/v4.1.0",
            """
            {
              "object": {
                "type": "commit",
                "sha": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
              }
            }
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 14 });
        var resolution = await resolver.ResolveAsync("actions", "checkout", "v4");

        await Assert.That(resolution.Sha).IsEqualTo("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        await Assert.That(resolution.TagComment).IsEqualTo("v4.1.0");
        await Assert.That(handler.RequestedUris).Contains("https://api.github.com/repos/actions/checkout/git/ref/tags/v4.1.0");
        await Assert.That(handler.RequestedUris.Count(uri => uri == "https://api.github.com/repos/actions/checkout/git/ref/tags/v4.2.0"))
          .IsEqualTo(0);
    }

    [Test]
    public async Task ResolveAsync_FallsBackToTags_WhenNoEligibleReleaseCandidates()
    {
        var recentDate = DateTimeOffset.UtcNow.AddDays(-1).ToString("o");
        var oldDate = DateTimeOffset.UtcNow.AddDays(-30).ToString("o");
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/releases?per_page=100",
            $$"""
            [
              {
                "tag_name": "v4.2.0",
                "published_at": "{{recentDate}}"
              }
            ]
            """);
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/tags?per_page=100",
            """
            [
              {
                "name": "v4.2.0",
                "commit": {
                  "sha": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
                }
              },
              {
                "name": "v4.1.0",
                "commit": {
                  "sha": "cccccccccccccccccccccccccccccccccccccccc"
                }
              }
            ]
            """);
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/commits/bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            $$"""
            {
              "commit": {
                "committer": {
                  "date": "{{recentDate}}"
                }
              }
            }
            """);
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/commits/cccccccccccccccccccccccccccccccccccccccc",
            $$"""
            {
              "commit": {
                "committer": {
                  "date": "{{oldDate}}"
                }
              }
            }
            """);
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/git/ref/tags/v4.1.0",
            """
            {
              "object": {
                "type": "commit",
                "sha": "dddddddddddddddddddddddddddddddddddddddd"
              }
            }
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 14 });
        var resolution = await resolver.ResolveAsync("actions", "checkout", "v4");

        await Assert.That(resolution.Sha).IsEqualTo("dddddddddddddddddddddddddddddddddddddddd");
        await Assert.That(resolution.TagComment).IsEqualTo("v4.1.0");
    }

    [Test]
    public async Task ResolveAsync_CachesSuccessfulResolution()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/git/ref/tags/v4",
            """
            {
              "object": {
                "type": "commit",
                "sha": "0123456789abcdef0123456789abcdef01234567"
              }
            }
            """);

        var resolver = CreateResolver(handler, new FixPinningConfig { MinAgeDays = 0 });

        var first = await resolver.ResolveAsync("actions", "checkout", "v4");
        var second = await resolver.ResolveAsync("actions", "checkout", "v4");

        await Assert.That(first.Sha).IsEqualTo(second.Sha);
        await Assert.That(handler.RequestedUris.Count(uri => uri == "https://api.github.com/repos/actions/checkout/git/ref/tags/v4"))
            .IsEqualTo(1);
    }

    private static GitHubActionShaResolver CreateResolver(
        StubHttpMessageHandler handler,
        FixPinningConfig? pinningConfig = null,
        GitHubNetworkConfig? githubConfig = null,
        TimeSpan? requestTimeout = null)
    {
        var client = new HttpClient(handler);
        return new GitHubActionShaResolver(client, pinningConfig ?? new FixPinningConfig(), githubConfig ?? new GitHubNetworkConfig(), requestTimeout, githubConfig?.GhesApiUrl);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _responses = new(StringComparer.Ordinal);

        /// <summary>How long each request takes before it answers. The wait ends when the request is canceled.</summary>
        public TimeSpan Delay { get; init; }

        public List<string> RequestedUris { get; } = [];

        public List<string> AuthorizedUris { get; } = [];

        public void AddJson(string uri, string json, HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            _responses[uri] = () => new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }

        public void AddStatus(string uri, HttpStatusCode statusCode)
        {
            _responses[uri] = () => new HttpResponseMessage(statusCode);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.ToString();
            lock (RequestedUris)
            {
                RequestedUris.Add(uri);
                if (request.Headers.Authorization is not null)
                {
                    AuthorizedUris.Add(uri);
                }
            }

            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            if (_responses.TryGetValue(uri, out var responseFactory))
            {
                return responseFactory();
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
