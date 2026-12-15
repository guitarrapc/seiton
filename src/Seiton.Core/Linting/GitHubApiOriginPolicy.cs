namespace Seiton.Core.Linting;

/// <summary>Which GitHub API origins Seiton may send requests to.</summary>
public static class GitHubApiOriginPolicy
{
    private static readonly Uri PublicApiOrigin = new("https://api.github.com/");
    private static readonly Uri PublicWebOrigin = new("https://github.com/");

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> unless <see cref="IsTrustedOrigin"/> accepts <paramref name="requestUri"/>.
    /// Call it before every request, so that a request to another host is never sent.
    /// </summary>
    public static void EnsureTrustedOrigin(Uri requestUri, string? trustedGhesApiUrl)
    {
        if (!IsTrustedOrigin(requestUri, trustedGhesApiUrl))
        {
            throw new InvalidOperationException(
                $"Seiton does not send requests to '{requestUri.GetLeftPart(UriPartial.Authority)}' because GITHUB_API_URL does not name that host.");
        }
    }

    /// <summary>
    /// Whether Seiton may send a request, with the GitHub token, to <paramref name="requestUri"/>. A config file in the linted
    /// repository can set <c>ghes-api-url</c>, so only api.github.com and the origin of <paramref name="trustedGhesApiUrl"/>
    /// are accepted: the same https scheme, host and port. A host is compared whole, never by suffix. Another host gets no
    /// request at all, with or without the token: its answers, such as the SHA of a pin fix, cannot be trusted either.
    /// </summary>
    /// <param name="trustedGhesApiUrl">The GHES API URL from <c>GITHUB_API_URL</c>, which the Actions runner sets, or null.</param>
    public static bool IsTrustedOrigin(Uri requestUri, string? trustedGhesApiUrl)
    {
        if (IsSameHttpsOrigin(requestUri, PublicApiOrigin))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(trustedGhesApiUrl)
            && GitHubEnterpriseApiBase.TryValidate(trustedGhesApiUrl.Trim(), out var trusted, out _)
            && IsSameHttpsOrigin(requestUri, trusted);
    }

    /// <summary>Whether <paramref name="requestUri"/> is on github.com, the web host. A request there must not carry the token.</summary>
    internal static bool IsGitHubWebOrigin(Uri requestUri) => IsSameHttpsOrigin(requestUri, PublicWebOrigin);

    private static bool IsSameHttpsOrigin(Uri left, Uri right)
        => string.Equals(left.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && string.Equals(right.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase)
            && left.Port == right.Port;
}
