using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using static Seiton.Core.Linting.ActionRefHelpers;

namespace Seiton.Core.Linting.OnlineAudit;

/// <summary>Resolves GitHub Actions references via the GitHub API to check commit/branch/tag existence.</summary>
public interface IActionRefResolver
{
    /// <summary>Resolves a GitHub Actions reference to determine commit existence, branch, and tag status.</summary>
    public Task<ActionRefResolution> ResolveAsync(
        string owner,
        string repo,
        string reference,
        CancellationToken cancellationToken = default);
}

/// <summary>Whether a commit is in the history of a branch or tag of its repository.</summary>
public enum CommitReachability : byte
{
    /// <summary>The lookup could not decide. Rules do not report on it.</summary>
    Unknown,

    Reachable,

    /// <summary>The repository object storage has the commit, but no branch or tag contains it: a fork can have pushed it.</summary>
    Unreachable,
}

/// <summary>Result of resolving a GitHub Actions reference against the GitHub API.</summary>
/// <param name="IsTaggedCommit">Whether the commit is the commit of a current tag.</param>
/// <param name="IsTagListComplete">Whether the lookup read every tag, so that a commit not found is not the commit of any tag.</param>
public readonly record struct ActionRefResolution(
    bool CommitExists,
    bool HasBranchReference,
    bool HasTagReference,
    bool IsTaggedCommit,
    CommitReachability Reachability,
    bool IsTagListComplete = true);

/// <summary>Default implementation of <see cref="IActionRefResolver"/> using the GitHub REST API.</summary>
/// <param name="requestTimeout">The limit of each request (<c>network.timeout-seconds</c>), or null to add none. A request over it throws <see cref="TimeoutException"/>. The <see cref="HttpClient.Timeout"/> of <paramref name="httpClient"/> still applies.</param>
/// <param name="trustedGhesApiUrl">The GHES API URL from <c>GITHUB_API_URL</c>, or null. A request to another GHES host throws before it is sent: see <see cref="GitHubApiOriginPolicy.EnsureTrustedOrigin"/>.</param>
public sealed class ActionRefResolver(HttpClient httpClient, GitHubNetworkConfig githubConfig, TimeSpan? requestTimeout = null, string? trustedGhesApiUrl = null) : IActionRefResolver
{
    /// <summary>The most tag pages of 100 that one repository may cost.</summary>
    internal const int MaxTagPages = 10;

    private const string ApiAccept = "application/vnd.github+json";

    private static readonly Uri PublicApiBaseUri = new("https://api.github.com/");
    private static readonly Uri PublicWebBaseUri = new("https://github.com/");
    private static readonly string[] TokenEnvVars = ["SEITON_GITHUB_TOKEN", "GITHUB_TOKEN"];

    private readonly HttpClient httpClient = httpClient;
    private readonly GitHubNetworkConfig githubConfig = githubConfig;
    private readonly TimeSpan? requestTimeout = requestTimeout;
    private readonly ConcurrentDictionary<string, ActionRefResolution> cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Uri> apiBaseUriCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Task<TagCommits>>> tagCache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<ActionRefResolution> ResolveAsync(
        string owner,
        string repo,
        string reference,
        CancellationToken cancellationToken = default)
    {
        if (!IsGitHubOwner(owner))
        {
            throw new ArgumentException($"'{owner}' is not a GitHub account name.", nameof(owner));
        }

        if (!IsGitHubRepo(repo))
        {
            throw new ArgumentException($"'{repo}' is not a GitHub repository name.", nameof(repo));
        }

        var cacheKey = string.Concat(owner, "/", repo, "@", reference);
        if (cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var token = ResolveToken();
        var apiBaseUri = await GetApiBaseUriAsync(owner, repo, token, cancellationToken);
        var resolved = IsFullCommitSha(reference)
            ? await ResolveCommitAsync(apiBaseUri, owner, repo, reference, token, cancellationToken)
            : await ResolveSymbolicRefAsync(apiBaseUri, owner, repo, reference, token, cancellationToken);

        cache.TryAdd(cacheKey, resolved);
        return resolved;
    }

    /// <summary>
    /// The API host of a repository. It is decided once per repository, so that one result never combines the answers
    /// of GHES and github.com. With <c>ghes-fallback</c>, a repository that GHES does not have (404) is read from github.com.
    /// </summary>
    private async Task<Uri> GetApiBaseUriAsync(string owner, string repo, string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(githubConfig.GhesApiUrl))
        {
            return PublicApiBaseUri;
        }

        var ghesBaseUri = NormalizeApiBaseUri(githubConfig.GhesApiUrl!);
        if (!githubConfig.GhesFallback)
        {
            return ghesBaseUri;
        }

        var repositoryKey = string.Concat(owner, "/", repo);
        if (apiBaseUriCache.TryGetValue(repositoryKey, out var cached))
        {
            return cached;
        }

        Uri apiBaseUri;
        using (var response = await SendGetAsync(ghesBaseUri, $"repos/{owner}/{repo}", token, ApiAccept, cancellationToken))
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                apiBaseUri = PublicApiBaseUri;
            }
            else
            {
                response.EnsureSuccessStatusCode();
                apiBaseUri = ghesBaseUri;
            }
        }

        apiBaseUriCache.TryAdd(repositoryKey, apiBaseUri);
        return apiBaseUri;
    }

    private async Task<ActionRefResolution> ResolveCommitAsync(
        Uri apiBaseUri,
        string owner,
        string repo,
        string sha,
        string token,
        CancellationToken cancellationToken)
    {
        if (!await CommitExistsAsync(apiBaseUri, owner, repo, sha, token, cancellationToken))
        {
            return new ActionRefResolution(
                CommitExists: false,
                HasBranchReference: false,
                HasTagReference: false,
                IsTaggedCommit: false,
                Reachability: CommitReachability.Unknown);
        }

        // Tags are read once per repository, and the lookups wait for the shared read.
        var tags = await tagCache
            .GetOrAdd(string.Concat(owner, "/", repo), _ => new Lazy<Task<TagCommits>>(() => ReadTagCommitsAsync(apiBaseUri, owner, repo, token)))
            .Value
            .WaitAsync(cancellationToken);
        if (tags.Commits.Contains(sha))
        {
            return new ActionRefResolution(
                CommitExists: true,
                HasBranchReference: false,
                HasTagReference: false,
                IsTaggedCommit: true,
                Reachability: CommitReachability.Reachable);
        }

        var reachability = await GetReachabilityAsync(apiBaseUri, owner, repo, sha, token, cancellationToken);
        return new ActionRefResolution(
            CommitExists: true,
            HasBranchReference: false,
            HasTagReference: false,
            IsTaggedCommit: false,
            Reachability: reachability,
            IsTagListComplete: tags.IsComplete);
    }

    private async Task<ActionRefResolution> ResolveSymbolicRefAsync(
        Uri apiBaseUri,
        string owner,
        string repo,
        string reference,
        string token,
        CancellationToken cancellationToken)
    {
        var branchExists = await RefExistsAsync(apiBaseUri, owner, repo, "heads", reference, token, cancellationToken);
        var tagExists = await RefExistsAsync(apiBaseUri, owner, repo, "tags", reference, token, cancellationToken);
        return new ActionRefResolution(
            CommitExists: false,
            HasBranchReference: branchExists,
            HasTagReference: tagExists,
            IsTaggedCommit: false,
            Reachability: CommitReachability.Unknown);
    }

    /// <summary>
    /// From cheap to costly: the head of a branch, GitHub's web lookup of the branches and tags that contain the
    /// commit (a repository on github.com only), and the history of the default branch. Only the web lookup can show
    /// that no branch or tag contains the commit; when it cannot answer, the result stays unknown.
    /// </summary>
    private async Task<CommitReachability> GetReachabilityAsync(
        Uri apiBaseUri,
        string owner,
        string repo,
        string sha,
        string token,
        CancellationToken cancellationToken)
    {
        if (await IsBranchHeadAsync(apiBaseUri, owner, repo, sha, token, cancellationToken))
        {
            return CommitReachability.Reachable;
        }

        if (apiBaseUri == PublicApiBaseUri)
        {
            var web = await GetBranchCommitsAsync(owner, repo, sha, cancellationToken);
            if (web != CommitReachability.Unknown)
            {
                return web;
            }
        }

        return await IsInDefaultBranchAsync(apiBaseUri, owner, repo, sha, token, cancellationToken)
            ? CommitReachability.Reachable
            : CommitReachability.Unknown;
    }

    private async Task<bool> CommitExistsAsync(
        Uri apiBaseUri,
        string owner,
        string repo,
        string sha,
        string token,
        CancellationToken cancellationToken)
    {
        using var response = await SendGetAsync(apiBaseUri, $"repos/{owner}/{repo}/commits/{sha}", token, ApiAccept, cancellationToken);

        // GitHub answers 422 for a SHA that the repository does not have.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    private async Task<bool> RefExistsAsync(
        Uri apiBaseUri,
        string owner,
        string repo,
        string namespaceName,
        string reference,
        string token,
        CancellationToken cancellationToken)
    {
        var encodedReference = Uri.EscapeDataString(reference);
        var path = $"repos/{owner}/{repo}/git/ref/{namespaceName}/{encodedReference}";
        using var response = await SendGetAsync(apiBaseUri, path, token, ApiAccept, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    /// <summary>
    /// Reads the commits of the tags, at most <see cref="MaxTagPages"/> pages. Not cancellable, because lookups share
    /// it; the request timeout still limits each page.
    /// </summary>
    private async Task<TagCommits> ReadTagCommitsAsync(Uri apiBaseUri, string owner, string repo, string token)
    {
        var commits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var page = 1; page <= MaxTagPages; page++)
        {
            var path = page == 1
                ? $"repos/{owner}/{repo}/tags?per_page=100"
                : $"repos/{owner}/{repo}/tags?per_page=100&page={page}";
            var response = await SendGetAsync(apiBaseUri, path, token, ApiAccept, CancellationToken.None);
            using (response)
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return new TagCommits(commits, IsComplete: true);
                }

                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(CancellationToken.None);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: CancellationToken.None);
                if (document.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var tag in document.RootElement.EnumerateArray())
                    {
                        if (tag.ValueKind == JsonValueKind.Object
                            && tag.TryGetProperty("commit", out var commit)
                            && commit.ValueKind == JsonValueKind.Object
                            && commit.TryGetProperty("sha", out var shaNode)
                            && shaNode.GetString() is { } tagSha)
                        {
                            commits.Add(tagSha);
                        }
                    }
                }

                if (!HasNextPage(response))
                {
                    return new TagCommits(commits, IsComplete: true);
                }
            }
        }

        return new TagCommits(commits, IsComplete: false);
    }

    private static bool HasNextPage(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var values))
        {
            return false;
        }

        foreach (var value in values)
        {
            if (value.Contains("rel=\"next\"", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<bool> IsBranchHeadAsync(
        Uri apiBaseUri,
        string owner,
        string repo,
        string sha,
        string token,
        CancellationToken cancellationToken)
    {
        using var response = await SendGetAsync(apiBaseUri, $"repos/{owner}/{repo}/commits/{sha}/branches-where-head", token, ApiAccept, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return document.RootElement.ValueKind == JsonValueKind.Array
            && document.RootElement.GetArrayLength() > 0;
    }

    /// <summary>
    /// Asks the web endpoint that GitHub's own commit page uses. It is not part of the REST API, so any failure
    /// leaves the answer unknown. It takes no token: the token is for the API host only.
    /// </summary>
    private async Task<CommitReachability> GetBranchCommitsAsync(
        string owner,
        string repo,
        string sha,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendGetAsync(PublicWebBaseUri, $"{owner}/{repo}/branch_commits/{sha}", token: string.Empty, "application/json", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return CommitReachability.Unknown;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("branches", out var branches) || branches.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Array)
            {
                return CommitReachability.Unknown;
            }

            return branches.GetArrayLength() == 0 && tags.GetArrayLength() == 0
                ? CommitReachability.Unreachable
                : CommitReachability.Reachable;
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or TimeoutException)
        {
            return CommitReachability.Unknown;
        }
    }

    /// <summary>Whether the default branch contains the commit. Any failure answers <c>false</c>.</summary>
    private async Task<bool> IsInDefaultBranchAsync(
        Uri apiBaseUri,
        string owner,
        string repo,
        string sha,
        string token,
        CancellationToken cancellationToken)
    {
        try
        {
            string? defaultBranch;
            using (var repository = await SendGetAsync(apiBaseUri, $"repos/{owner}/{repo}", token, ApiAccept, cancellationToken))
            {
                if (!repository.IsSuccessStatusCode)
                {
                    return false;
                }

                await using var stream = await repository.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                defaultBranch = document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("default_branch", out var node)
                    && node.ValueKind == JsonValueKind.String
                        ? node.GetString()
                        : null;
            }

            if (string.IsNullOrEmpty(defaultBranch))
            {
                return false;
            }

            using var compare = await SendGetAsync(apiBaseUri, $"repos/{owner}/{repo}/compare/{Uri.EscapeDataString(defaultBranch)}...{sha}", token, ApiAccept, cancellationToken);
            if (!compare.IsSuccessStatusCode)
            {
                return false;
            }

            await using var compareStream = await compare.Content.ReadAsStreamAsync(cancellationToken);
            using var comparison = await JsonDocument.ParseAsync(compareStream, cancellationToken: cancellationToken);

            // The base contains the head when the head is behind it or the same commit.
            return comparison.RootElement.ValueKind == JsonValueKind.Object
                && comparison.RootElement.TryGetProperty("status", out var status)
                && status.ValueKind == JsonValueKind.String
                && status.GetString() is "behind" or "identical";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<HttpResponseMessage> SendGetAsync(
        Uri baseUri,
        string relativePath,
        string token,
        string accept,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, relativePath));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Seiton", "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        // The web lookup goes to github.com without the token. Every other request goes to a trusted API origin.
        if (!(string.IsNullOrWhiteSpace(token) && GitHubApiOriginPolicy.IsGitHubWebOrigin(request.RequestUri!)))
        {
            GitHubApiOriginPolicy.EnsureTrustedOrigin(request.RequestUri!, trustedGhesApiUrl);
        }

        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (requestTimeout is { } limit)
        {
            timeout.CancelAfter(limit);
        }

        try
        {
            // The default completion option reads the body before it returns, so the timeout covers the body too.
            return await httpClient.SendAsync(request, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The request to '{request.RequestUri}' timed out.", ex);
        }
    }

    private string ResolveToken()
    {
        for (var i = 0; i < TokenEnvVars.Length; i++)
        {
            var envVar = TokenEnvVars[i];
            if (string.IsNullOrWhiteSpace(envVar))
            {
                continue;
            }

            var value = Environment.GetEnvironmentVariable(envVar);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return string.Empty;
    }

    private static Uri NormalizeApiBaseUri(string apiBaseUrl) => GitHubEnterpriseApiBase.ToRequestBaseUri(apiBaseUrl);

    private sealed record TagCommits(HashSet<string> Commits, bool IsComplete);
}
