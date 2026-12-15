using System.Net;
using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.OnlineAudit;

namespace Seiton.Core.Tests;

public sealed class ActionRefResolverTests
{
    [Test]
    public async Task ResolveAsync_ReturnsBranchAndTagPresence_ForSymbolicRef()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/heads/main",
            """
            { "ref": "refs/heads/main" }
            """);
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/tags/main",
            """
            { "ref": "refs/tags/main" }
            """);

        var resolver = CreateResolver(handler);

        var result = await resolver.ResolveAsync("actions", "setup-go", "main");

        await Assert.That(result.HasBranchReference).IsTrue();
        await Assert.That(result.HasTagReference).IsTrue();
    }

    [Test]
    public async Task ResolveAsync_ReturnsCommitReachabilityAndTaggedState_ForPinnedSha()
    {
        var sha = "0123456789abcdef0123456789abcdef01234567";
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            $"https://api.github.com/repos/actions/checkout/commits/{sha}",
            $$"""
            { "sha": "{{sha}}" }
            """
        );
        handler.AddJson(
            "https://api.github.com/repos/actions/checkout/tags?per_page=100",
            $$"""
            [
              {
                "name": "v4",
                "commit": {
                  "sha": "{{sha}}"
                }
              }
            ]
            """
        );

        var resolver = CreateResolver(handler);

        var result = await resolver.ResolveAsync("actions", "checkout", sha);

        await Assert.That(result.CommitExists).IsTrue();
        await Assert.That(result.IsTaggedCommit).IsTrue();
    }

    private const string GhesApiUrl = "https://ghes.example.com/api/v3";
    private static readonly GitHubNetworkConfig GhesWithFallback = new() { GhesApiUrl = GhesApiUrl, GhesFallback = true };

    [Test]
    public async Task ResolveAsync_GhesFallback_RepositoryNotOnGhes_ReadsGitHubCom()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddStatus($"{GhesApiUrl}/repos/actions/setup-go", HttpStatusCode.NotFound);
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/heads/release",
            """
            { "ref": "refs/heads/release" }
            """);
        handler.AddStatus("https://api.github.com/repos/actions/setup-go/git/ref/tags/release", HttpStatusCode.NotFound);

        var result = await CreateResolver(handler, GhesWithFallback).ResolveAsync("actions", "setup-go", "release");

        await Assert.That(result.HasBranchReference).IsTrue();
        await Assert.That(result.HasTagReference).IsFalse();
        await Assert.That(handler.RequestedUris).Contains("https://api.github.com/repos/actions/setup-go/git/ref/heads/release");
        await Assert.That(handler.RequestedUris.Any(static uri => uri.Contains("/git/ref/", StringComparison.Ordinal) && uri.StartsWith(GhesApiUrl, StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_GhesFallback_RepositoryOnGhes_ReadsNothingFromGitHubCom()
    {
        // The tag is on github.com only. A result that mixed the hosts would read the ref as ambiguous.
        var handler = new StubHttpMessageHandler();
        handler.AddJson($"{GhesApiUrl}/repos/actions/setup-go", """{ "default_branch": "main" }""");
        handler.AddJson($"{GhesApiUrl}/repos/actions/setup-go/git/ref/heads/release", """{ "ref": "refs/heads/release" }""");
        handler.AddStatus($"{GhesApiUrl}/repos/actions/setup-go/git/ref/tags/release", HttpStatusCode.NotFound);
        handler.AddJson("https://api.github.com/repos/actions/setup-go/git/ref/tags/release", """{ "ref": "refs/tags/release" }""");
        var resolver = CreateResolver(handler, GhesWithFallback);

        var result = await resolver.ResolveAsync("actions", "setup-go", "release");
        _ = await resolver.ResolveAsync("actions", "setup-go", "v1");

        await Assert.That(result.HasBranchReference).IsTrue();
        await Assert.That(result.HasTagReference).IsFalse();
        await Assert.That(handler.RequestedUris.Any(static uri => uri.StartsWith("https://api.github.com/", StringComparison.Ordinal))).IsFalse();
        // The host is decided once per repository.
        await Assert.That(handler.RequestedUris.Count(static uri => uri == $"{GhesApiUrl}/repos/actions/setup-go")).IsEqualTo(1);
    }

    [Test]
    public async Task ResolveAsync_GhesFallback_RepositoryOnGitHubCom_UsesWebLookup()
    {
        var handler = CommitHandler();
        handler.AddStatus($"{GhesApiUrl}/repos/actions/checkout", HttpStatusCode.NotFound);
        handler.AddJson($"{Api}/tags?per_page=100", TagsJson("ffffffffffffffffffffffffffffffffffffffff"));
        handler.AddJson($"https://github.com/actions/checkout/branch_commits/{Commit}", """{ "branches": [], "tags": [] }""");

        var result = await CreateResolver(handler, GhesWithFallback).ResolveAsync("actions", "checkout", Commit);

        await Assert.That(result.Reachability).IsEqualTo(CommitReachability.Unreachable);
    }

    private const string Api = "https://api.github.com/repos/actions/checkout";
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    [Test]
    public async Task ResolveAsync_CommitNotFound_ReturnsCommitMissing()
    {
        // GitHub answers 422 for a SHA that the repository does not have.
        var handler = new StubHttpMessageHandler();
        handler.AddStatus($"{Api}/commits/{Commit}", HttpStatusCode.UnprocessableEntity);

        var result = await CreateResolver(handler).ResolveAsync("actions", "checkout", Commit);

        await Assert.That(result.CommitExists).IsFalse();
        await Assert.That(handler.RequestedUris.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ResolveAsync_ReadsEveryTagPage()
    {
        var handler = CommitHandler();
        handler.AddJson($"{Api}/tags?per_page=100", TagsJson("ffffffffffffffffffffffffffffffffffffffff"), $"<{Api}/tags?per_page=100&page=2>; rel=\"next\"");
        handler.AddJson($"{Api}/tags?per_page=100&page=2", TagsJson(Commit));

        var result = await CreateResolver(handler).ResolveAsync("actions", "checkout", Commit);

        await Assert.That(result.IsTaggedCommit).IsTrue();
        await Assert.That(result.IsTagListComplete).IsTrue();
        await Assert.That(result.Reachability).IsEqualTo(CommitReachability.Reachable);
    }

    [Test]
    public async Task ResolveAsync_TooManyTagPages_TagListIncomplete()
    {
        var handler = CommitHandler();
        for (var page = 1; page <= 11; page++)
        {
            var uri = page == 1 ? $"{Api}/tags?per_page=100" : $"{Api}/tags?per_page=100&page={page}";
            handler.AddJson(uri, TagsJson("ffffffffffffffffffffffffffffffffffffffff"), $"<{Api}/tags?per_page=100&page={page + 1}>; rel=\"next\"");
        }

        var result = await CreateResolver(handler).ResolveAsync("actions", "checkout", Commit);

        await Assert.That(result.IsTaggedCommit).IsFalse();
        await Assert.That(result.IsTagListComplete).IsFalse();
        await Assert.That(handler.RequestedUris).DoesNotContain($"{Api}/tags?per_page=100&page=11");
    }

    [Test]
    public async Task ResolveAsync_TagListIsReadOncePerRepository()
    {
        const string Other = "1123456789abcdef0123456789abcdef01234567";
        var handler = CommitHandler();
        handler.AddJson($"{Api}/commits/{Other}", $$"""{ "sha": "{{Other}}" }""");
        handler.AddJson($"{Api}/tags?per_page=100", TagsJson(Commit, Other));
        var resolver = CreateResolver(handler);

        _ = await resolver.ResolveAsync("actions", "checkout", Commit);
        _ = await resolver.ResolveAsync("actions", "checkout", Other);

        await Assert.That(handler.RequestedUris.Count(static uri => uri.StartsWith($"{Api}/tags", StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task ResolveAsync_Reachability_UntaggedCommit()
    {
        const string BranchCommits = $"https://github.com/actions/checkout/branch_commits/{Commit}";
        var cases = new (string Name, Action<StubHttpMessageHandler> Arrange, CommitReachability Expected)[]
        {
            ("head of a branch", static h => h.AddJson($"{Api}/commits/{Commit}/branches-where-head", """[{ "name": "main" }]"""), CommitReachability.Reachable),
            ("in the history of a branch", static h => h.AddJson(BranchCommits, """{ "branches": [{ "branch": "main" }], "tags": [] }"""), CommitReachability.Reachable),
            ("in the history of a tag", static h => h.AddJson(BranchCommits, """{ "branches": [], "tags": ["v1"] }"""), CommitReachability.Reachable),
            ("in no history", static h => h.AddJson(BranchCommits, """{ "branches": [], "tags": [] }"""), CommitReachability.Unreachable),
            ("web lookup fails, default branch contains it", static h =>
            {
                h.AddStatus(BranchCommits, HttpStatusCode.TooManyRequests);
                h.AddJson(Api, """{ "default_branch": "main" }""");
                h.AddJson($"{Api}/compare/main...{Commit}", """{ "status": "behind" }""");
            }, CommitReachability.Reachable),
            ("web lookup fails, default branch is identical", static h =>
            {
                h.AddJson(Api, """{ "default_branch": "main" }""");
                h.AddJson($"{Api}/compare/main...{Commit}", """{ "status": "identical" }""");
            }, CommitReachability.Reachable),
            ("web lookup fails, default branch diverged", static h =>
            {
                h.AddJson(Api, """{ "default_branch": "main" }""");
                h.AddJson($"{Api}/compare/main...{Commit}", """{ "status": "diverged" }""");
            }, CommitReachability.Unknown),
            ("web lookup fails, compare fails", static h => h.AddJson(Api, """{ "default_branch": "main" }"""), CommitReachability.Unknown),
            ("web lookup answers no JSON", static h => h.AddJson(BranchCommits, "<html></html>"), CommitReachability.Unknown),
        };

        foreach (var (name, arrange, expected) in cases)
        {
            var handler = CommitHandler();
            handler.AddJson($"{Api}/tags?per_page=100", TagsJson("ffffffffffffffffffffffffffffffffffffffff"));
            arrange(handler);

            var result = await CreateResolver(handler).ResolveAsync("actions", "checkout", Commit);

            await Assert.That(result.CommitExists).IsTrue().Because(name);
            await Assert.That(result.IsTaggedCommit).IsFalse().Because(name);
            await Assert.That(result.Reachability).IsEqualTo(expected).Because(name);
        }
    }

    [Test]
    public async Task ResolveAsync_WebLookup_SendsNoToken()
    {
        var handler = CommitHandler();
        handler.AddJson($"https://github.com/actions/checkout/branch_commits/{Commit}", """{ "branches": [], "tags": [] }""");
        var previous = Environment.GetEnvironmentVariable("SEITON_GITHUB_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("SEITON_GITHUB_TOKEN", "test-token");
            _ = await CreateResolver(handler).ResolveAsync("actions", "checkout", Commit);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SEITON_GITHUB_TOKEN", previous);
        }

        await Assert.That(handler.AuthorizedUris).Contains($"{Api}/commits/{Commit}");
        await Assert.That(handler.AuthorizedUris).DoesNotContain($"https://github.com/actions/checkout/branch_commits/{Commit}");
    }

    // A config file in the linted repository can set ghes-api-url. Requests go only to api.github.com and to the GHES
    // origin that GITHUB_API_URL names: the same scheme, host and port. Another host gets no request at all, because its
    // answers cannot be trusted either.
    [Test]
    [Arguments("https://ghes.example.com/api/v3", null, false)]
    [Arguments("https://attacker.github.io/api/v3", null, false)]
    [Arguments("https://attacker.github.io/api/v3", "https://api.github.com", false)]
    [Arguments("https://ghes.example.com/api/v3", "https://ghes.example.com/api/v3", true)]
    [Arguments("https://ghes.example.com/api/v3", "https://GHES.example.com/api/v3/", true)]
    [Arguments("https://ghes.example.com:8443/api/v3", "https://ghes.example.com/api/v3", false)]
    [Arguments("https://ghes.example.com.attacker.example/api/v3", "https://ghes.example.com/api/v3", false)]
    [Arguments("https://ghes.example.com/api/v3", "http://ghes.example.com/api/v3", false)]
    [Arguments("https://ghes.example.com/api/v3", "not a url", false)]
    [NotInParallel("SEITON_GITHUB_TOKEN")]
    public async Task ResolveAsync_Ghes_SendsOnlyToTrustedOrigin(string ghesApiUrl, string? trustedGhesApiUrl, bool trusted)
    {
        var api = $"{ghesApiUrl}/repos/actions/checkout";
        var handler = new StubHttpMessageHandler();
        handler.AddJson($"{api}/git/ref/heads/main", """{ "ref": "refs/heads/main" }""");
        var previous = Environment.GetEnvironmentVariable("SEITON_GITHUB_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("SEITON_GITHUB_TOKEN", "test-token");
            var resolver = new ActionRefResolver(new HttpClient(handler), new GitHubNetworkConfig { GhesApiUrl = ghesApiUrl }, null, trustedGhesApiUrl);
            if (trusted)
            {
                _ = await resolver.ResolveAsync("actions", "checkout", "main");
            }
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync("actions", "checkout", "main"));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("SEITON_GITHUB_TOKEN", previous);
        }

        await Assert.That(handler.RequestedUris.Count > 0).IsEqualTo(trusted);
        await Assert.That(handler.AuthorizedUris.Count > 0).IsEqualTo(trusted);
    }

    [Test]
    public async Task ResolveAsync_Ghes_SkipsWebLookup()
    {
        const string Ghes = "https://ghes.example.com/api/v3/repos/actions/checkout";
        var handler = new StubHttpMessageHandler();
        handler.AddJson($"{Ghes}/commits/{Commit}", $$"""{ "sha": "{{Commit}}" }""");
        handler.AddJson($"{Ghes}/tags?per_page=100", "[]");
        handler.AddJson(Ghes, """{ "default_branch": "main" }""");
        handler.AddJson($"{Ghes}/compare/main...{Commit}", """{ "status": "diverged" }""");

        var result = await CreateResolver(handler, new GitHubNetworkConfig { GhesApiUrl = "https://ghes.example.com/api/v3" })
            .ResolveAsync("actions", "checkout", Commit);

        await Assert.That(result.Reachability).IsEqualTo(CommitReachability.Unknown);
        await Assert.That(handler.RequestedUris.Any(static uri => uri.Contains("branch_commits", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ResolveAsync_RequestTimeout_LimitsEachRequest()
    {
        var cases = new (string Name, string Reference, Action<StubHttpMessageHandler> Arrange)[]
        {
            ("ref request", "main", static h => h.AddDelay("https://api.github.com/repos/actions/checkout/git/ref/heads/main", Timeout.InfiniteTimeSpan)),
            // Lookups share the tag read, and no lookup can cancel it. The timeout still ends it.
            ("shared tag read", Commit, static h =>
            {
                h.AddJson($"{Api}/commits/{Commit}", $$"""{ "sha": "{{Commit}}" }""");
                h.AddDelay($"{Api}/tags?per_page=100", Timeout.InfiniteTimeSpan);
            }),
        };

        foreach (var (name, reference, arrange) in cases)
        {
            var handler = new StubHttpMessageHandler();
            arrange(handler);
            var resolver = CreateResolver(handler, requestTimeout: TimeSpan.FromMilliseconds(200));

            await Assert.That(async () => await resolver.ResolveAsync("actions", "checkout", reference)).Throws<TimeoutException>().Because(name);
        }
    }

    [Test]
    public async Task ResolveAsync_RequestTimeout_DoesNotLimitTheLookup()
    {
        // Two requests of 600 ms each take longer than the timeout in all.
        var handler = new StubHttpMessageHandler();
        handler.AddJson("https://api.github.com/repos/actions/checkout/git/ref/heads/main", """{ "ref": "refs/heads/main" }""");
        handler.AddDelay("https://api.github.com/repos/actions/checkout/git/ref/heads/main", TimeSpan.FromMilliseconds(600));
        handler.AddDelay("https://api.github.com/repos/actions/checkout/git/ref/tags/main", TimeSpan.FromMilliseconds(600));

        var result = await CreateResolver(handler, requestTimeout: TimeSpan.FromSeconds(1)).ResolveAsync("actions", "checkout", "main");

        await Assert.That(result.HasBranchReference).IsTrue();
    }

    [Test]
    public async Task ResolveAsync_WebLookupTimeout_LeavesReachabilityUnknown()
    {
        // The web lookup is not part of the REST API, so any failure, a timeout included, leaves the answer unknown.
        var handler = CommitHandler();
        handler.AddJson($"{Api}/tags?per_page=100", TagsJson("ffffffffffffffffffffffffffffffffffffffff"));
        handler.AddDelay($"https://github.com/actions/checkout/branch_commits/{Commit}", Timeout.InfiniteTimeSpan);

        var result = await CreateResolver(handler, requestTimeout: TimeSpan.FromMilliseconds(200)).ResolveAsync("actions", "checkout", Commit);

        await Assert.That(result.CommitExists).IsTrue();
        await Assert.That(result.Reachability).IsEqualTo(CommitReachability.Unknown);
    }

    private static StubHttpMessageHandler CommitHandler()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson($"{Api}/commits/{Commit}", $$"""{ "sha": "{{Commit}}" }""");
        return handler;
    }

    private static string TagsJson(params string[] commits)
        => "[" + string.Join(",", commits.Select(static (sha, i) => $$"""{ "name": "v{{i}}", "commit": { "sha": "{{sha}}" } }""")) + "]";

    [Test]
    public async Task ResolveAsync_UsesCache_ForRepeatedRequests()
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson(
            "https://api.github.com/repos/actions/setup-go/git/ref/heads/main",
            """
            { "ref": "refs/heads/main" }
            """);
        handler.AddStatus("https://api.github.com/repos/actions/setup-go/git/ref/tags/main", HttpStatusCode.NotFound);

        var resolver = CreateResolver(handler);

        _ = await resolver.ResolveAsync("actions", "setup-go", "main");
        _ = await resolver.ResolveAsync("actions", "setup-go", "main");

        await Assert.That(handler.RequestedUris.Count(uri => uri == "https://api.github.com/repos/actions/setup-go/git/ref/heads/main")).IsEqualTo(1);
    }

    // The request URI turns the first and last names into repos/victim/repo, which the stub answers.
    [Test]
    [Arguments("evil", @"x\..\..\victim\repo", "repo")]
    [Arguments("evil", "..", "repo")]
    [Arguments("evil/../victim", "repo", "owner")]
    [Arguments("owner.name", "hello-world", "owner")]
    public async Task ResolveAsync_NameGitHubCannotHave_ThrowsBeforeAnyRequest(string owner, string repo, string paramName)
    {
        var handler = new StubHttpMessageHandler();
        handler.AddJson("https://api.github.com/repos/victim/repo/git/ref/heads/v1", """{ "ref": "refs/heads/v1" }""");
        var resolver = CreateResolver(handler);

        var exception = await Assert.ThrowsAsync<ArgumentException>(() => resolver.ResolveAsync(owner, repo, "v1"));
        await Assert.That(exception!.ParamName).IsEqualTo(paramName);
        await Assert.That(handler.RequestedUris).IsEmpty();
    }

    private static ActionRefResolver CreateResolver(
        StubHttpMessageHandler handler,
        GitHubNetworkConfig? config = null,
        TimeSpan? requestTimeout = null)
    {
        return new ActionRefResolver(new HttpClient(handler), config ?? new GitHubNetworkConfig(), requestTimeout, trustedGhesApiUrl: config?.GhesApiUrl);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, HttpResponseMessage> responses = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TimeSpan> delays = new(StringComparer.Ordinal);

        public List<string> RequestedUris { get; } = [];

        public List<string> AuthorizedUris { get; } = [];

        public void AddJson(string uri, string json, string? link = null)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            if (link is not null)
            {
                response.Headers.Add("Link", link);
            }

            responses[uri] = response;
        }

        public void AddStatus(string uri, HttpStatusCode statusCode)
        {
            responses[uri] = new HttpResponseMessage(statusCode);
        }

        /// <summary>Delays the response of <paramref name="uri"/> until <paramref name="delay"/> passes or the request is canceled.</summary>
        public void AddDelay(string uri, TimeSpan delay)
        {
            delays[uri] = delay;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.ToString();
            RequestedUris.Add(uri);
            if (request.Headers.Authorization is not null)
            {
                AuthorizedUris.Add(uri);
            }

            if (delays.TryGetValue(uri, out var delay))
            {
                await Task.Delay(delay, cancellationToken);
            }

            if (responses.TryGetValue(uri, out var response))
            {
                return CloneResponse(response);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage CloneResponse(HttpResponseMessage response)
        {
            var clone = new HttpResponseMessage(response.StatusCode);
            foreach (var header in response.Headers)
            {
                clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            if (response.Content is not null)
            {
                var content = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                clone.Content = new StringContent(content, Encoding.UTF8, response.Content.Headers.ContentType?.MediaType ?? "application/json");
            }

            return clone;
        }
    }
}
