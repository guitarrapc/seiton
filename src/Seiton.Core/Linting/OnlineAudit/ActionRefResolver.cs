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
public sealed class ActionRefResolver(HttpClient httpClient, GitHubNetworkConfig githubConfig) : IActionRefResolver
{
    /// <summary>The most tag pages of 100 that one repository may cost.</summary>
    internal const int MaxTagPages = 10;

    private static readonly Uri PublicApiBaseUri = new("https://api.github.com/");
    private static readonly Uri PublicWebBaseUri = new("https://github.com/");
    private static readonly string[] TokenEnvVars = ["SEITON_GITHUB_TOKEN", "GITHUB_TOKEN"];

    private readonly HttpClient httpClient = httpClient;
    private readonly GitHubNetworkConfig githubConfig = githubConfig;
    private readonly ConcurrentDictionary<string, ActionRefResolution> cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<TagCommits>>> tagCache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<ActionRefResolution> ResolveAsync(
        string owner,
        string repo,
        string reference,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = string.Concat(owner, "/", repo, "@", reference);
        if (cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var token = ResolveToken();
        var resolved = IsFullCommitSha(reference)
            ? await ResolveCommitAsync(owner, repo, reference, token, cancellationToken)
            : await ResolveSymbolicRefAsync(owner, repo, reference, token, cancellationToken);

        cache.TryAdd(cacheKey, resolved);
        return resolved;
    }

    private async Task<ActionRefResolution> ResolveCommitAsync(
        string owner,
        string repo,
        string sha,
        string token,
        CancellationToken cancellationToken)
    {
        if (!await CommitExistsWithFallbackAsync(owner, repo, sha, token, cancellationToken))
        {
            return new ActionRefResolution(
                CommitExists: false,
                HasBranchReference: false,
                HasTagReference: false,
                IsTaggedCommit: false,
                Reachability: CommitReachability.Unknown);
        }

        // Tags are read once per repository; each lookup waits for the shared read with its own timeout.
        var tags = await tagCache
            .GetOrAdd(string.Concat(owner, "/", repo), _ => new Lazy<Task<TagCommits>>(() => ReadTagCommitsAsync(owner, repo, token)))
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

        var reachability = await GetReachabilityAsync(owner, repo, sha, token, cancellationToken);
        return new ActionRefResolution(
            CommitExists: true,
            HasBranchReference: false,
            HasTagReference: false,
            IsTaggedCommit: false,
            Reachability: reachability,
            IsTagListComplete: tags.IsComplete);
    }

    private async Task<ActionRefResolution> ResolveSymbolicRefAsync(
        string owner,
        string repo,
        string reference,
        string token,
        CancellationToken cancellationToken)
    {
        var branchExists = await RefExistsWithFallbackAsync(owner, repo, "heads", reference, token, cancellationToken);
        var tagExists = await RefExistsWithFallbackAsync(owner, repo, "tags", reference, token, cancellationToken);
        return new ActionRefResolution(
            CommitExists: false,
            HasBranchReference: branchExists,
            HasTagReference: tagExists,
            IsTaggedCommit: false,
            Reachability: CommitReachability.Unknown);
    }

    /// <summary>
    /// From cheap to costly: the head of a branch, GitHub's web lookup of the branches and tags that contain the
    /// commit (github.com only), and the history of the default branch. Only the web lookup can show that no branch or
    /// tag contains the commit; when it cannot answer, the result stays unknown.
    /// </summary>
    private async Task<CommitReachability> GetReachabilityAsync(
        string owner,
        string repo,
        string sha,
        string token,
        CancellationToken cancellationToken)
    {
        if (await IsBranchHeadWithFallbackAsync(owner, repo, sha, token, cancellationToken))
        {
            return CommitReachability.Reachable;
        }

        if (string.IsNullOrWhiteSpace(githubConfig.GhesApiUrl))
        {
            var web = await GetBranchCommitsAsync(owner, repo, sha, cancellationToken);
            if (web != CommitReachability.Unknown)
            {
                return web;
            }
        }

        return await IsInDefaultBranchAsync(owner, repo, sha, token, cancellationToken)
            ? CommitReachability.Reachable
            : CommitReachability.Unknown;
    }

    private async Task<bool> CommitExistsWithFallbackAsync(
        string owner,
        string repo,
        string sha,
        string token,
        CancellationToken cancellationToken)
    {
        var path = $"repos/{owner}/{repo}/commits/{sha}";
        var response = await SendGetWithFallbackAsync(path, token, cancellationToken);
        if (response is null)
        {
            return false;
        }

        using (response)
        {
            // GitHub answers 422 for a SHA that the repository does not have.
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
            {
                return false;
            }

            response.EnsureSuccessStatusCode();
            return true;
        }
    }

    private async Task<bool> RefExistsWithFallbackAsync(
        string owner,
        string repo,
        string namespaceName,
        string reference,
        string token,
        CancellationToken cancellationToken)
    {
        var encodedReference = Uri.EscapeDataString(reference);
        var path = $"repos/{owner}/{repo}/git/ref/{namespaceName}/{encodedReference}";
        var response = await SendGetWithFallbackAsync(path, token, cancellationToken);
        if (response is null)
        {
            return false;
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return false;
            }

            response.EnsureSuccessStatusCode();
            return true;
        }
    }

    /// <summary>Reads the commits of the tags, at most <see cref="MaxTagPages"/> pages. Not cancellable, because lookups share it.</summary>
    private async Task<TagCommits> ReadTagCommitsAsync(string owner, string repo, string token)
    {
        var commits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var page = 1; page <= MaxTagPages; page++)
        {
            var path = page == 1
                ? $"repos/{owner}/{repo}/tags?per_page=100"
                : $"repos/{owner}/{repo}/tags?per_page=100&page={page}";
            var response = await SendGetWithFallbackAsync(path, token, CancellationToken.None);
            if (response is null)
            {
                return new TagCommits(commits, IsComplete: true);
            }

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

    private async Task<bool> IsBranchHeadWithFallbackAsync(
        string owner,
        string repo,
        string sha,
        string token,
        CancellationToken cancellationToken)
    {
        var path = $"repos/{owner}/{repo}/commits/{sha}/branches-where-head";
        var response = await SendGetWithFallbackAsync(path, token, cancellationToken);
        if (response is null)
        {
            return false;
        }

        using (response)
        {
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
        catch (Exception ex) when (ex is JsonException or HttpRequestException)
        {
            return CommitReachability.Unknown;
        }
    }

    /// <summary>Whether the default branch contains the commit. Any failure answers <c>false</c>.</summary>
    private async Task<bool> IsInDefaultBranchAsync(
        string owner,
        string repo,
        string sha,
        string token,
        CancellationToken cancellationToken)
    {
        try
        {
            string? defaultBranch;
            using (var repository = await SendGetWithFallbackAsync($"repos/{owner}/{repo}", token, cancellationToken))
            {
                if (repository is null || !repository.IsSuccessStatusCode)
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

            using var compare = await SendGetWithFallbackAsync($"repos/{owner}/{repo}/compare/{Uri.EscapeDataString(defaultBranch)}...{sha}", token, cancellationToken);
            if (compare is null || !compare.IsSuccessStatusCode)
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

    private async Task<HttpResponseMessage?> SendGetWithFallbackAsync(
        string relativePath,
        string token,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(githubConfig.GhesApiUrl))
        {
            var ghesBaseUri = NormalizeApiBaseUri(githubConfig.GhesApiUrl!);
            var ghesResponse = await SendGetAsync(ghesBaseUri, relativePath, token, "application/vnd.github+json", cancellationToken);
            if (ghesResponse.IsSuccessStatusCode)
            {
                return ghesResponse;
            }

            if (!githubConfig.GhesFallback || ghesResponse.StatusCode != HttpStatusCode.NotFound)
            {
                return ghesResponse;
            }

            ghesResponse.Dispose();
        }

        return await SendGetAsync(PublicApiBaseUri, relativePath, token, "application/vnd.github+json", cancellationToken);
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
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        var client = httpClient;
        return await client.SendAsync(request, cancellationToken);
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
