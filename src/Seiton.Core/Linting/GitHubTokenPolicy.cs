namespace Seiton.Core.Linting;

/// <summary>Which GitHub API origins may receive the GitHub token.</summary>
public static class GitHubTokenPolicy
{
    private static readonly Uri PublicApiOrigin = new("https://api.github.com/");

    /// <summary>
    /// Whether a request to <paramref name="requestUri"/> may carry the GitHub token. A config file in the linted repository
    /// can set <c>ghes-api-url</c>, so the token goes only to api.github.com and to the origin of
    /// <paramref name="trustedGhesApiUrl"/>: the same https scheme, host and port. A host is compared whole, never by suffix.
    /// </summary>
    /// <param name="trustedGhesApiUrl">The GHES API URL from a trusted source (<c>--config</c>, <c>SEITON_CONFIG</c> or <c>GITHUB_API_URL</c>), or null.</param>
    public static bool MayReceiveToken(Uri requestUri, string? trustedGhesApiUrl)
    {
        if (IsSameHttpsOrigin(requestUri, PublicApiOrigin))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(trustedGhesApiUrl)
            && GitHubEnterpriseApiBase.TryValidate(trustedGhesApiUrl.Trim(), out var trusted, out _)
            && IsSameHttpsOrigin(requestUri, trusted);
    }

    private static bool IsSameHttpsOrigin(Uri left, Uri right)
        => string.Equals(left.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && string.Equals(right.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase)
            && left.Port == right.Port;
}
