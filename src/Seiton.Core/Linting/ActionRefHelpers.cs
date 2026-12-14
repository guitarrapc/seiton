using System.Buffers;
using System.Buffers.Text;
using System.Runtime.CompilerServices;
using System.Text;

namespace Seiton.Core.Linting;

/// <summary>Unified remote <c>uses:</c> parsing (<c>owner/repo[@path]@ref</c>) and policy wildcard matching.</summary>
internal readonly ref struct ParsedActionRef
{
    private readonly ReadOnlySpan<byte> _uses;
    private readonly int _at;

    internal ParsedActionRef(ReadOnlySpan<byte> uses, int at)
    {
        _uses = uses;
        _at = at;
    }

    public ReadOnlySpan<byte> ActionPath => _uses[.._at];

    public ReadOnlySpan<byte> Ref => _uses[(_at + 1)..];
}

internal static class ActionRefHelpers
{
    internal static StringComparer FileSystemPathComparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsSelfRepositoryUses(ReadOnlySpan<byte> uses) => uses.StartsWith("$/"u8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsLocalActionUses(ReadOnlySpan<byte> uses)
        => uses.StartsWith("./"u8) || uses.StartsWith("../"u8) || IsSelfRepositoryUses(uses);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsLocalReusableWorkflowUses(ReadOnlySpan<byte> uses)
        => uses.StartsWith("./"u8) || IsSelfRepositoryUses(uses);

    /// <summary>
    /// Validates GitHub remote <c>uses</c> shape (not a local <c>./</c>, <c>../</c>, or <c>$/</c> reference, nor <c>docker://</c>) and splits <c>actionPath</c> / <c>ref</c> at the last <c>@</c>.
    /// </summary>
    internal static bool TryParseRemoteUses(ReadOnlySpan<byte> uses, out ParsedActionRef parsed)
    {
        parsed = default;
        if (uses.IsEmpty || IsLocalActionUses(uses) || uses.StartsWith("docker://"u8))
        {
            return false;
        }

        var at = uses.LastIndexOf((byte)'@');
        if (at <= 0 || at + 1 >= uses.Length)
        {
            return false;
        }

        var left = uses[..at];
        var firstSlash = left.IndexOf((byte)'/');
        if (firstSlash <= 0 || firstSlash + 1 >= left.Length)
        {
            return false;
        }

        var secondSegment = left[(firstSlash + 1)..];
        if (secondSegment.IsEmpty)
        {
            return false;
        }

        if (secondSegment.IndexOf((byte)'/') == 0)
        {
            return false;
        }

        parsed = new ParsedActionRef(uses, at);
        return true;
    }

    internal static bool TryParseActionReference(string usesRef, out string owner, out string repo, out string reference)
    {
        owner = string.Empty;
        repo = string.Empty;
        reference = string.Empty;
        if (string.IsNullOrEmpty(usesRef))
        {
            return false;
        }

        var max = Encoding.UTF8.GetMaxByteCount(usesRef.Length);
        byte[]? rented = null;
        var buf = max <= 512 ? stackalloc byte[512] : (rented = ArrayPool<byte>.Shared.Rent(max));
        try
        {
            var n = Encoding.UTF8.GetBytes(usesRef, buf);
            if (!TryParseRemoteUses(buf[..n], out var parsed))
            {
                return false;
            }

            reference = Encoding.UTF8.GetString(parsed.Ref);
            return TrySplitOwnerRepoFromActionPath(parsed.ActionPath, out owner, out repo);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    /// <summary>First two path segments as UTF-8 spans (before further <c>/</c> path).</summary>
    internal static bool TryParseOwnerRepoSegments(ReadOnlySpan<byte> actionPath, out ReadOnlySpan<byte> owner, out ReadOnlySpan<byte> repo)
    {
        owner = default;
        repo = default;
        var slash1 = actionPath.IndexOf((byte)'/');
        if (slash1 <= 0 || slash1 + 1 >= actionPath.Length)
        {
            return false;
        }

        var rest = actionPath[(slash1 + 1)..];
        var slash2 = rest.IndexOf((byte)'/');
        if (slash2 == 0)
        {
            return false;
        }

        var ownerSpan = actionPath[..slash1];
        var repoSpan = slash2 < 0 ? rest : rest[..slash2];
        if (ownerSpan.IsEmpty || repoSpan.IsEmpty)
        {
            return false;
        }

        owner = ownerSpan;
        repo = repoSpan;
        return true;
    }

    /// <summary>
    /// Whether <paramref name="owner"/> and <paramref name="repo"/> use only the characters GitHub allows in account and
    /// repository names. They go into API request paths unescaped, and the request URI turns <c>\</c> into <c>/</c> and
    /// removes <c>.</c> and <c>..</c> segments, so another name can send the request to another repository.
    /// </summary>
    internal static bool IsGitHubOwnerAndRepo(string owner, string repo)
    {
        return IsGitHubOwner(owner) && IsGitHubRepo(repo);
    }

    /// <inheritdoc cref="IsGitHubOwnerAndRepo(string, string)"/>
    internal static bool IsGitHubOwnerAndRepo(ReadOnlySpan<byte> owner, ReadOnlySpan<byte> repo)
    {
        return !owner.IsEmpty
            && !owner.ContainsAnyExcept(GitHubOwnerChars)
            && !repo.IsEmpty
            && !repo.SequenceEqual("."u8)
            && !repo.SequenceEqual(".."u8)
            && !repo.ContainsAnyExcept(GitHubRepoChars);
    }

    internal static bool IsGitHubOwner(string owner)
    {
        return owner.Length > 0 && IsAsciiIn(owner, GitHubOwnerChars);
    }

    internal static bool IsGitHubRepo(string repo)
    {
        return repo.Length > 0 && repo is not ("." or "..") && IsAsciiIn(repo, GitHubRepoChars);
    }

    private static bool IsAsciiIn(string value, SearchValues<byte> allowed)
    {
        foreach (var c in value)
        {
            if (!char.IsAscii(c) || !allowed.Contains((byte)c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Letters, digits and <c>-</c>. Managed user accounts add <c>_</c>.</summary>
    private static readonly SearchValues<byte> GitHubOwnerChars = SearchValues.Create("-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz"u8);

    private static readonly SearchValues<byte> GitHubRepoChars = SearchValues.Create("-.0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz"u8);

    /// <summary>First two path segments as separate strings (case preserved), for API / resolution.</summary>
    internal static bool TrySplitOwnerRepoFromActionPath(ReadOnlySpan<byte> actionPath, out string owner, out string repo)
    {
        if (!TryParseOwnerRepoSegments(actionPath, out var ownerSpan, out var repoSpan))
        {
            owner = string.Empty;
            repo = string.Empty;
            return false;
        }

        owner = Encoding.UTF8.GetString(ownerSpan);
        repo = Encoding.UTF8.GetString(repoSpan);
        return true;
    }

    /// <summary>
    /// Writes ASCII-lowercased <c>owner/repo</c> UTF-8 into <paramref name="scratch"/>; <paramref name="key"/> slices that buffer.
    /// </summary>
    internal static bool TryGetOwnerRepoPolicyKey(ReadOnlySpan<byte> actionPath, Span<byte> scratch, out ReadOnlySpan<byte> key)
    {
        key = default;
        if (!TryParseOwnerRepoSegments(actionPath, out var owner, out var repo))
        {
            return false;
        }

        var needed = owner.Length + 1 + repo.Length;
        if (scratch.Length < needed)
        {
            return false;
        }

        var o = 0;
        for (var i = 0; i < owner.Length; i++)
        {
            scratch[o++] = AsciiLowerByte(owner[i]);
        }

        scratch[o++] = (byte)'/';
        for (var i = 0; i < repo.Length; i++)
        {
            scratch[o++] = AsciiLowerByte(repo[i]);
        }

        key = scratch[..needed];
        return true;
    }

    private static byte AsciiLowerByte(byte b) => b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;

    /// <summary>
    /// Path-style wildcard used by <c>forbidden-uses</c> (<c>*</c> / <c>?</c>; <c>*</c> may span <c>/</c>).
    /// Distinct from <see cref="GlobMatch"/> (segment-oriented <c>*</c> / <c>**</c>).
    /// </summary>
    internal static bool WildcardMatchUsesPolicy(ReadOnlySpan<byte> text, ReadOnlySpan<byte> pattern)
    {
        var textIndex = 0;
        var patternIndex = 0;
        var starIndex = -1;
        var matchIndex = 0;

        while (textIndex < text.Length)
        {
            if (patternIndex < pattern.Length
                && (pattern[patternIndex] == (byte)'?' || pattern[patternIndex] == text[textIndex]))
            {
                patternIndex++;
                textIndex++;
                continue;
            }

            if (patternIndex < pattern.Length && pattern[patternIndex] == (byte)'*')
            {
                starIndex = patternIndex;
                matchIndex = textIndex;
                patternIndex++;
                continue;
            }

            if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                matchIndex++;
                textIndex = matchIndex;
                continue;
            }

            return false;
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == (byte)'*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }

    /// <summary>
    /// Char-based wildcard match using <c>*</c> (match any sequence) and <c>?</c> (match single char).
    /// Same algorithm as <see cref="WildcardMatchUsesPolicy"/> but operates on <see cref="char"/> spans.
    /// </summary>
    internal static bool WildcardMatch(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern)
    {
        var textIndex = 0;
        var patternIndex = 0;
        var starIndex = -1;
        var matchIndex = 0;

        while (textIndex < text.Length)
        {
            if (patternIndex < pattern.Length
                && (pattern[patternIndex] == '?' || pattern[patternIndex] == text[textIndex]))
            {
                patternIndex++;
                textIndex++;
                continue;
            }

            if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex;
                matchIndex = textIndex;
                patternIndex++;
                continue;
            }

            if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                matchIndex++;
                textIndex = matchIndex;
                continue;
            }

            return false;
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }

    internal static bool IsFullCommitSha(string reference)
    {
        if (reference.Length != 40)
        {
            return false;
        }

        for (var i = 0; i < reference.Length; i++)
        {
            var ch = reference[i];
            var isDigit = ch is >= '0' and <= '9';
            var isLowerHex = ch is >= 'a' and <= 'f';
            var isUpperHex = ch is >= 'A' and <= 'F';
            if (!isDigit && !isLowerHex && !isUpperHex)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsFullCommitSha(ReadOnlySpan<byte> reference)
    {
        if (reference.Length != 40)
        {
            return false;
        }

        for (var i = 0; i < reference.Length; i++)
        {
            var ch = reference[i];
            var isDigit = ch is >= (byte)'0' and <= (byte)'9';
            var isLowerHex = ch is >= (byte)'a' and <= (byte)'f';
            var isUpperHex = ch is >= (byte)'A' and <= (byte)'F';
            if (!isDigit && !isLowerHex && !isUpperHex)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsSha256DigestPinned(ReadOnlySpan<byte> image)
    {
        var at = image.LastIndexOf((byte)'@');
        if (at < 0 || at + 1 >= image.Length)
        {
            return false;
        }

        var digest = image[(at + 1)..];
        if (!digest.StartsWith("sha256:"u8))
        {
            return false;
        }

        var hash = digest["sha256:"u8.Length..];
        if (hash.Length != 64)
        {
            return false;
        }

        for (var i = 0; i < hash.Length; i++)
        {
            var b = hash[i];
            var isDigit = b is >= (byte)'0' and <= (byte)'9';
            var isLowerHex = b is >= (byte)'a' and <= (byte)'f';
            var isUpperHex = b is >= (byte)'A' and <= (byte)'F';
            if (!isDigit && !isLowerHex && !isUpperHex)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool TryExtractRefVersionMajor(ReadOnlySpan<byte> reference, out int major)
    {
        major = 0;
        if (reference.Length < 2 || reference[0] is not ((byte)'v' or (byte)'V'))
        {
            return false;
        }

        var end = 1;
        while (end < reference.Length && IsAsciiDigit(reference[end]))
        {
            end++;
        }

        if (end == 1)
        {
            return false;
        }

        var digits = reference[1..end];
        return Utf8Parser.TryParse(digits, out major, out var consumed) && consumed == digits.Length;
    }

    internal static bool TryExtractPathVersionMajor(ReadOnlySpan<byte> actionPath, out int major)
    {
        major = 0;
        var slash1 = actionPath.IndexOf((byte)'/');
        if (slash1 <= 0 || slash1 + 1 >= actionPath.Length)
        {
            return false;
        }

        var remainder = actionPath[(slash1 + 1)..];
        var slash2 = remainder.IndexOf((byte)'/');
        if (slash2 <= 0)
        {
            return TryExtractMajorFromPathSegment(slash2 < 0 ? remainder : remainder[..slash2], out major);
        }

        var repo = remainder[..slash2];
        if (TryExtractMajorFromPathSegment(repo, out major))
        {
            return true;
        }

        var subPath = remainder[(slash2 + 1)..];
        while (subPath.Length > 0)
        {
            var slash = subPath.IndexOf((byte)'/');
            var segment = slash < 0 ? subPath : subPath[..slash];
            if (TryExtractMajorFromPathSegment(segment, out major))
            {
                return true;
            }

            if (slash < 0)
            {
                break;
            }

            subPath = subPath[(slash + 1)..];
        }

        return false;
    }

    private static bool TryExtractMajorFromPathSegment(ReadOnlySpan<byte> segment, out int major)
    {
        major = 0;
        if (segment.Length == 0)
        {
            return false;
        }

        var trimmed = TrimKnownYamlExtension(segment);
        if (trimmed.Length < 2)
        {
            return false;
        }

        var candidateStart = -1;
        if ((trimmed[0] is (byte)'v' or (byte)'V') && IsAsciiDigit(trimmed[1]))
        {
            candidateStart = 1;
        }
        else
        {
            for (var i = 1; i + 1 < trimmed.Length; i++)
            {
                if ((trimmed[i - 1] is (byte)'-' or (byte)'_')
                    && (trimmed[i] is (byte)'v' or (byte)'V')
                    && IsAsciiDigit(trimmed[i + 1]))
                {
                    candidateStart = i + 1;
                    break;
                }
            }
        }

        if (candidateStart < 0)
        {
            return false;
        }

        var end = candidateStart;
        while (end < trimmed.Length && IsAsciiDigit(trimmed[end]))
        {
            end++;
        }

        var digits = trimmed[candidateStart..end];
        return Utf8Parser.TryParse(digits, out major, out var consumed) && consumed == digits.Length;
    }

    private static ReadOnlySpan<byte> TrimKnownYamlExtension(ReadOnlySpan<byte> segment)
    {
        if (segment.EndsWith(".yml"u8))
        {
            return segment[..^4];
        }

        if (segment.EndsWith(".yaml"u8))
        {
            return segment[..^5];
        }

        return segment;
    }

    private static bool IsAsciiDigit(byte value) => value is >= (byte)'0' and <= (byte)'9';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string NormalizePath(string path)
    {
        if (path.IndexOf('\\') < 0)
        {
            return path;
        }

        return path.Replace('\\', '/');
    }

    internal static string TrimCurrentDirectoryPrefix(string path)
    {
        var normalized = NormalizePath(path);
        var start = 0;
        while (start + 2 <= normalized.Length
            && normalized[start] == '.'
            && normalized[start + 1] == '/')
        {
            start += 2;
        }

        return start == 0 ? normalized : normalized[start..];
    }

    internal static string TrimLocalReferencePrefix(string path)
    {
        var normalized = NormalizePath(path);
        return normalized.StartsWith("$/", StringComparison.Ordinal)
            ? normalized[2..]
            : TrimCurrentDirectoryPrefix(normalized);
    }

    /// <param name="repositoryRoot">The repository root of the linted file, from <see cref="TryGetRepositoryRoot(string, out string)"/>. Null or empty when the file has none.</param>
    internal static string ResolveLocalReferenceBaseDirectory(string workflowFilePath, string localPath, string? repositoryRoot)
    {
        var normalizedLocalPath = NormalizePath(localPath);
        if (normalizedLocalPath.StartsWith("$/", StringComparison.Ordinal))
        {
            return repositoryRoot ?? string.Empty;
        }

        var workflowDirectory = Path.GetDirectoryName(workflowFilePath);
        if (string.IsNullOrEmpty(workflowDirectory))
        {
            return string.Empty;
        }

        // ./ starts at the repository root and not at this file's directory, also in a composite action.
        if (normalizedLocalPath.StartsWith("./", StringComparison.Ordinal))
        {
            var githubDirectoryRoot = TryGetGithubDirectoryRoot(workflowFilePath, out var markerRoot) ? markerRoot : null;
            var root = SelectLocalReferenceRoot(githubDirectoryRoot, repositoryRoot);
            if (root is not null)
            {
                return root;
            }
        }

        return NormalizePath(workflowDirectory);
    }

    /// <summary>
    /// Picks the root that <c>./</c> starts from: the directory above the last <c>.github/</c> of the file path, else the repository root.
    /// The directory above <c>.github/</c> wins over a nearer <c>.git</c>, so a repository checked out or added as a submodule under <c>.github/</c> resolves from the outer workspace, as GitHub does.
    /// The exception is a checkout directory named <c>.github</c>, such as an organization's <c>.github</c> repository: there the last <c>.github/</c> of the path is the checkout itself.
    /// </summary>
    /// <param name="githubDirectoryRoot">The directory above the last <c>.github/</c> of the file path, or null or empty when the path has none.</param>
    /// <param name="repositoryRoot">The repository root of the file, or null or empty when it has none.</param>
    internal static string? SelectLocalReferenceRoot(string? githubDirectoryRoot, string? repositoryRoot)
    {
        if (string.IsNullOrEmpty(githubDirectoryRoot))
        {
            return string.IsNullOrEmpty(repositoryRoot) ? null : repositoryRoot;
        }

        return !string.IsNullOrEmpty(repositoryRoot) && IsGithubDirectoryOf(repositoryRoot, githubDirectoryRoot)
            ? repositoryRoot
            : githubDirectoryRoot;
    }

    /// <summary>Whether <paramref name="repositoryRoot"/> is the <c>.github</c> directory right below <paramref name="githubDirectoryRoot"/>.</summary>
    private static bool IsGithubDirectoryOf(string repositoryRoot, string githubDirectoryRoot)
    {
        const string githubDirectory = "/.github";
        if (!repositoryRoot.EndsWith(githubDirectory, StringComparison.OrdinalIgnoreCase)
            || !Path.IsPathFullyQualified(repositoryRoot)
            || !Path.IsPathFullyQualified(githubDirectoryRoot))
        {
            return false;
        }

        // The file path can keep a .. segment, a short name or a repeated separator, which the repository root does not have.
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(NormalizeRootPrefix(repositoryRoot[..^githubDirectory.Length])));
        var directoryAboveGithub = Path.TrimEndingDirectorySeparator(Path.GetFullPath(githubDirectoryRoot));
        return FileSystemPathComparer.Equals(NormalizePath(parent), NormalizePath(directoryAboveGithub));
    }

    internal static bool TryGetRepositoryRoot(string filePath, out string repositoryRoot)
        => TryGetRepositoryRoot(filePath, cache: null, out repositoryRoot);

    /// <param name="cache">Keeps what the disk said about each directory. Without it, each call asks the disk.</param>
    internal static bool TryGetRepositoryRoot(string filePath, RepositoryRootCache? cache, out string repositoryRoot)
    {
        if (Path.IsPathFullyQualified(filePath))
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
            while (!string.IsNullOrEmpty(directory))
            {
                if (cache?.HasGitEntry(directory) ?? HasGitEntry(directory))
                {
                    repositoryRoot = NormalizePath(directory);
                    return true;
                }

                directory = Path.GetDirectoryName(directory);
            }
        }

        return TryGetGithubDirectoryRoot(filePath, out repositoryRoot);
    }

    /// <summary>Whether <paramref name="directory"/> has a <c>.git</c> directory or file on disk.</summary>
    internal static bool HasGitEntry(string directory)
    {
        var gitEntry = Path.Combine(directory, ".git");
        return Directory.Exists(gitEntry) || File.Exists(gitEntry);
    }

    internal static bool TryGetGithubDirectoryRoot(string filePath, out string repositoryRoot)
    {
        var normalizedPath = NormalizePath(filePath);
        const string marker = "/.github/";
        var index = normalizedPath.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index >= 0)
        {
            repositoryRoot = NormalizeRootPrefix(normalizedPath[..index]);
            return true;
        }

        const string markerAtEnd = "/.github";
        if (normalizedPath.EndsWith(markerAtEnd, StringComparison.OrdinalIgnoreCase))
        {
            repositoryRoot = NormalizeRootPrefix(normalizedPath[..^markerAtEnd.Length]);
            return true;
        }

        repositoryRoot = string.Empty;
        return false;
    }

    /// <summary>
    /// Ensures that a sliced repository root prefix is a valid rooted directory path.
    /// Handles edge cases where the prefix is empty (Unix root) or a bare drive letter (Windows root).
    /// </summary>
    private static string NormalizeRootPrefix(string prefix)
    {
        if (prefix.Length == 0)
        {
            return "/";
        }

        // Windows bare drive letter (e.g. "C:") needs a trailing slash to be a valid rooted path
        if (prefix.Length == 2 && prefix[1] == ':')
        {
            return string.Concat(prefix, "/");
        }

        return prefix;
    }

    internal static string? NormalizeFullPath(string baseDirectory, string relativePath)
    {
        try
        {
            var normalizedRelativePath = NormalizePath(relativePath);
            var isSelfRepository = normalizedRelativePath.StartsWith("$/", StringComparison.Ordinal);
            var fullPath = NormalizePath(Path.GetFullPath(Path.Combine(baseDirectory, TrimLocalReferencePrefix(normalizedRelativePath))));
            if (isSelfRepository && !IsPathWithinBaseDirectory(baseDirectory, fullPath))
            {
                return null;
            }

            return fullPath;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Whether the file is a reparse point, such as a symbolic link. Use it for the metadata file in a <c>$/</c> action directory:
    /// <see cref="NormalizeFullPath"/> checked the directory and the entries above it, but not the file in it.
    /// </summary>
    internal static bool IsReparsePointFile(string filePath)
    {
        try
        {
            return (File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// Whether <paramref name="fullPath"/> is inside the root that <c>./</c> starts from for <paramref name="filePath"/>: the bound of <c>./</c> and <c>../</c>.
    /// Call it before any disk access on a <c>./</c> or <c>../</c> path. The check is lexical, so a path outside, such as a UNC path, is never opened.
    /// </summary>
    /// <param name="filePath">The linted file.</param>
    /// <param name="repositoryRoot">The repository root of the linted file, or null or empty when it has none.</param>
    /// <param name="fallbackBase">The bound when the file has no repository root and no <c>.github</c> directory.</param>
    /// <param name="fullPath">A full path from <see cref="NormalizeFullPath"/>.</param>
    internal static bool IsWithinLocalReferenceRoot(string filePath, string? repositoryRoot, string fallbackBase, string fullPath)
    {
        var githubDirectoryRoot = TryGetGithubDirectoryRoot(NormalizePath(filePath), out var markerRoot) ? markerRoot : null;
        var bound = SelectLocalReferenceRoot(githubDirectoryRoot, repositoryRoot) ?? fallbackBase;
        try
        {
            return IsPathLexicallyWithin(bound, fullPath);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Whether an entry on the way to <paramref name="fullPath"/> is a symbolic link or junction whose target is outside the root that
    /// <c>./</c> starts from. Call it only for a path that <see cref="IsWithinLocalReferenceRoot"/> accepted, and before any other disk access
    /// on the path: it reads the entries inside the root, but never opens a link target.
    /// A link that stays inside, such as a shared action linked into <c>.github/actions</c>, is accepted.
    /// </summary>
    internal static bool HasLinkOutsideLocalReferenceRoot(string filePath, string? repositoryRoot, string fallbackBase, string fullPath)
    {
        var githubDirectoryRoot = TryGetGithubDirectoryRoot(NormalizePath(filePath), out var markerRoot) ? markerRoot : null;
        return HasLinkOutside(SelectLocalReferenceRoot(githubDirectoryRoot, repositoryRoot) ?? fallbackBase, fullPath);
    }

    /// <summary>The most links that <see cref="HasLinkOutside"/> follows for one path. More is treated as a link outside.</summary>
    private const int MaxLinksToFollow = 40;

    /// <summary>
    /// Whether an entry between <paramref name="root"/> (excluded) and <paramref name="fullPath"/> (included) is a link whose final target
    /// is outside <paramref name="root"/>. <paramref name="fullPath"/> must be lexically inside <paramref name="root"/>.
    /// Call it before any other disk access on <paramref name="fullPath"/>.
    /// </summary>
    /// <remarks>
    /// It never opens a link target. It walks from <paramref name="root"/> down, one entry at a time, and every entry it reads has
    /// only verified directories above it, so the system follows no link. It reads the attributes of an entry and the text of a link,
    /// and checks the text of the target before it goes on. On Windows, opening a link to a UNC path sends the user's NTLM credentials
    /// to that host, so a check that resolved the target first would leak them before it rejected the path.
    /// </remarks>
    internal static bool HasLinkOutside(string root, string fullPath)
    {
        try
        {
            var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var pending = SplitRelativePath(normalizedRoot, Path.GetFullPath(fullPath));
            var current = normalizedRoot;
            var followed = 0;
            var index = 0;
            while (index < pending.Count)
            {
                var entry = Path.Combine(current, pending[index]);
                FileAttributes attributes;
                try
                {
                    // Reads the entry itself. It does not follow the entry when the entry is a link.
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    // Nothing below a missing entry exists, so no link leads anywhere.
                    return false;
                }

                var linkTarget = (attributes & FileAttributes.ReparsePoint) == 0
                    ? null
                    : (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(entry).LinkTarget : new FileInfo(entry).LinkTarget;
                if (linkTarget is null)
                {
                    current = entry;
                    index++;
                    continue;
                }

                if (++followed > MaxLinksToFollow)
                {
                    return true;
                }

                var target = Path.GetFullPath(Path.IsPathRooted(linkTarget) ? StripLocalDevicePrefix(linkTarget) : Path.Combine(current, linkTarget));
                if (!IsPathLexicallyWithin(normalizedRoot, target))
                {
                    return true;
                }

                // Go on from the target: its own entries can be links too.
                var rest = pending.GetRange(index + 1, pending.Count - index - 1);
                pending = SplitRelativePath(normalizedRoot, target);
                pending.AddRange(rest);
                current = normalizedRoot;
                index = 0;
            }

            return false;
        }
        catch
        {
            return true;
        }
    }

    private static List<string> SplitRelativePath(string root, string fullPath)
    {
        var parts = new List<string>();
        foreach (var part in Path.GetRelativePath(root, fullPath).Split(DirectorySeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part != ".")
            {
                parts.Add(part);
            }
        }

        return parts;
    }

    private static readonly char[] DirectorySeparators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    /// <summary>A junction can store its target as <c>\\?\C:\...</c> or <c>\??\C:\...</c>. A UNC target keeps its prefix and stays outside.</summary>
    private static string StripLocalDevicePrefix(string path)
        => (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal))
            && !path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith(@"\??\UNC\", StringComparison.OrdinalIgnoreCase)
                ? path[4..]
                : path;

    /// <summary>Whether the full path <paramref name="fullPath"/> is in <paramref name="baseDirectory"/>, by the text of the paths only.</summary>
    internal static bool IsPathLexicallyWithin(string baseDirectory, string fullPath)
    {
        var relative = Path.GetRelativePath(baseDirectory, fullPath);
        return !(Path.IsPathRooted(relative)
            || string.Equals(relative, "..", StringComparison.Ordinal)
            || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private static bool IsPathWithinBaseDirectory(string baseDirectory, string fullPath)
    {
        if (!IsPathLexicallyWithin(baseDirectory, fullPath))
        {
            return false;
        }

        var normalizedBase = Path.GetFullPath(baseDirectory);
        var current = Path.GetFullPath(fullPath);
        while (!FileSystemPathComparer.Equals(current, normalizedBase))
        {
            if ((File.Exists(current) || Directory.Exists(current))
                && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || FileSystemPathComparer.Equals(parent, current))
            {
                return false;
            }

            current = parent;
        }

        return true;
    }

    internal static bool GlobMatch(string pattern, string path, int pathStart = 0)
    {
        if (pattern.Length == 0)
        {
            return path.Length == pathStart;
        }

        var normalizedPattern = pattern.Replace('\\', '/');
        var normalizedPath = path.Replace('\\', '/');
        return GlobMatchCore(normalizedPattern, normalizedPath.AsSpan(pathStart), 0, 0, null);
    }

    private static bool GlobMatchCore(string pattern, ReadOnlySpan<char> path, int patternIndex, int pathIndex, Dictionary<(int PatternIndex, int PathIndex), bool>? cache)
    {
        if (cache is not null && cache.TryGetValue((patternIndex, pathIndex), out var cached))
        {
            return cached;
        }

        var patternLength = pattern.Length;
        var pathLength = path.Length;

        while (patternIndex < patternLength)
        {
            var ch = pattern[patternIndex];
            if (ch == '*')
            {
                // Only a star can revisit a pair of positions.
                cache ??= [];
                var isDoubleStar = patternIndex + 1 < patternLength && pattern[patternIndex + 1] == '*';
                if (isDoubleStar)
                {
                    patternIndex += 2;
                    while (patternIndex < patternLength && pattern[patternIndex] == '*')
                    {
                        patternIndex++;
                    }

                    if (patternIndex >= patternLength)
                    {
                        cache[(patternIndex, pathIndex)] = true;
                        return true;
                    }

                    // When ** is followed by /, also try matching the rest after /
                    // at the current path position (zero-segment match).
                    if (pattern[patternIndex] == '/')
                    {
                        if (GlobMatchCore(pattern, path, patternIndex + 1, pathIndex, cache))
                        {
                            cache[(patternIndex, pathIndex)] = true;
                            return true;
                        }
                    }

                    for (var cursor = pathIndex; cursor <= pathLength; cursor++)
                    {
                        if (GlobMatchCore(pattern, path, patternIndex, cursor, cache))
                        {
                            cache[(patternIndex, pathIndex)] = true;
                            return true;
                        }
                    }

                    cache[(patternIndex, pathIndex)] = false;
                    return false;
                }

                patternIndex++;
                for (var cursor = pathIndex; ; cursor++)
                {
                    if (GlobMatchCore(pattern, path, patternIndex, cursor, cache))
                    {
                        cache[(patternIndex, pathIndex)] = true;
                        return true;
                    }

                    if (cursor >= pathLength || path[cursor] == '/')
                    {
                        break;
                    }
                }

                cache[(patternIndex, pathIndex)] = false;
                return false;
            }

            if (pathIndex >= pathLength)
            {
                cache?[(patternIndex, pathIndex)] = false;
                return false;
            }

            if (ch == '?')
            {
                if (path[pathIndex] == '/')
                {
                    cache?[(patternIndex, pathIndex)] = false;
                    return false;
                }

                patternIndex++;
                pathIndex++;
                continue;
            }

            if (ch != path[pathIndex])
            {
                cache?[(patternIndex, pathIndex)] = false;
                return false;
            }

            patternIndex++;
            pathIndex++;
        }

        var result = pathIndex == pathLength;
        cache?[(patternIndex, pathIndex)] = result;
        return result;
    }

    /// <summary>
    /// Builds a GitHub tree URL from an action reference string (e.g., "actions/setup-node@v4"
    /// → "https://github.com/actions/setup-node/tree/v4").
    /// Returns null if the reference cannot be parsed.
    /// </summary>
    internal static string? BuildGitHubUrl(string actionRef)
    {
        if (!TryParseActionReference(actionRef, out var owner, out var repo, out var reference))
        {
            return null;
        }

        return $"https://github.com/{owner}/{repo}/tree/{reference}";
    }
}
