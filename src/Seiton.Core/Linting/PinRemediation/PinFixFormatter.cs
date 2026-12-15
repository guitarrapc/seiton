using System.Text;
using Seiton.Core.Parsing;

using static Seiton.Core.Linting.ActionRefHelpers;

namespace Seiton.Core.Linting.PinRemediation;

/// <summary>Builds <see cref="DiagnosticFix"/> edits that pin action references to commit SHAs or image digests.</summary>
public static class PinFixFormatter
{
    /// <summary>Builds a <see cref="DiagnosticFix"/> that pins an action reference to the resolved commit SHA.</summary>
    public static DiagnosticFix? BuildActionsShaFix(
        Diagnostic diagnostic,
        string sha40,
        string tagComment,
        byte[] utf8Yaml)
    {
        if (!PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out var usesRef))
        {
            return null;
        }

        var at = usesRef.LastIndexOf('@');
        if (at < 0 || at + 1 >= usesRef.Length)
        {
            return null;
        }

        var currentRef = usesRef[(at + 1)..];
        if (IsFullCommitSha(currentRef))
        {
            return null;
        }

        // The SHA and the tag come from an API response. Anything else could write more YAML into the workflow.
        if (!IsFullCommitSha(sha40) || !IsSafeTagComment(tagComment))
        {
            return null;
        }

        if (!TryFindValue(diagnostic, usesRef, utf8Yaml, out var start, out var length))
        {
            return null;
        }

        var replacement = usesRef[..(at + 1)] + sha40;
        if (TryFindCommentOffset(utf8Yaml, start, start + length, out var commentOffset))
        {
            replacement += Encoding.UTF8.GetString(utf8Yaml.AsSpan((start + length)..commentOffset)) + " # " + tagComment;
            length = commentOffset - start;
        }

        return new DiagnosticFix("Pin action reference to resolved SHA", [new TextEdit(start, length, replacement)]);
    }

    /// <summary>Builds a <see cref="DiagnosticFix"/> that pins an image reference to the resolved digest.</summary>
    public static DiagnosticFix? BuildImageDigestFix(
        Diagnostic diagnostic,
        string digest,
        byte[] utf8Yaml)
    {
        if (!PinDiagnosticMetadata.TryGetImageRef(diagnostic, out var imageRef))
        {
            return null;
        }

        if (imageRef.Contains("@sha256:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return TryFindValue(diagnostic, imageRef, utf8Yaml, out var start, out var length)
            ? new DiagnosticFix("Pin image reference to resolved digest", [new TextEdit(start, length, imageRef + "@" + digest)])
            : null;
    }

    /// <summary>Whether <paramref name="tagComment"/> can follow <c># </c> on the line: not empty, with no white space or control character. Git tag names have neither.</summary>
    private static bool IsSafeTagComment(string tagComment)
    {
        if (tagComment.Length == 0)
        {
            return false;
        }

        foreach (var ch in tagComment)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryFindValue(Diagnostic diagnostic, string value, byte[] utf8Yaml, out int start, out int length)
    {
        // The rules do not accept a pin with white space after it, such as the line break at the end of a block scalar.
        if (char.IsWhiteSpace(value[^1]))
        {
            start = 0;
            length = 0;
            return false;
        }

        var valueBytes = Encoding.UTF8.GetBytes(value);
        length = valueBytes.Length;
        return TryFindReplacementOffset(utf8Yaml, valueBytes, Math.Max(0, diagnostic.Location.Start), out start);
    }

    /// <summary>
    /// Finds where a comment can follow the value at <paramref name="start"/>, which is after the closing quote of a quoted value.
    /// Returns <c>false</c> when a comment would become part of the value or hide the rest of the line.
    /// </summary>
    private static bool TryFindCommentOffset(ReadOnlySpan<byte> source, int start, int end, out int commentOffset)
    {
        commentOffset = end;

        // A quote in a plain or block scalar belongs to the value, so a quote after the value is a closing quote.
        if (end < source.Length && source[end] is (byte)'"' or (byte)'\'')
        {
            commentOffset++;
        }
        else if (CanBeInBlockScalar(source[..start]))
        {
            return false;
        }

        var rest = source[commentOffset..].TrimStart(" \t"u8);
        return rest.IsEmpty || rest[0] is (byte)'\r' or (byte)'\n' or (byte)'#';
    }

    private static bool CanBeInBlockScalar(ReadOnlySpan<byte> beforeValue)
    {
        var lineStart = beforeValue.LastIndexOf((byte)'\n') + 1;
        if (!beforeValue[lineStart..].Trim(" \t"u8).IsEmpty)
        {
            return false;
        }

        // A plain scalar can be on the line after its key too. A block scalar header ends with ':' only in a comment.
        var previousLines = beforeValue[..lineStart].TrimEnd(" \t\r\n"u8);
        var previousLine = previousLines[(previousLines.LastIndexOf((byte)'\n') + 1)..];
        return !previousLine.EndsWith(":"u8) || previousLine.Contains((byte)'#');
    }

    /// <summary>
    /// Locates <paramref name="oldBytes"/> using the diagnostic anchor (typically the <c>@ref</c> span).
    /// Avoids matching the file's first occurrence when the same action reference appears multiple times.
    /// </summary>
    internal static bool TryFindReplacementOffset(
        ReadOnlySpan<byte> source,
        ReadOnlySpan<byte> oldBytes,
        int anchorOffset,
        out int offset)
    {
        offset = 0;
        if (oldBytes.IsEmpty || source.IsEmpty)
        {
            return false;
        }

        anchorOffset = Math.Clamp(anchorOffset, 0, source.Length);

        // Prefer the occurrence whose byte span contains the diagnostic anchor.
        var windowStart = Math.Max(0, anchorOffset - oldBytes.Length + 1);
        var windowEnd = Math.Min(source.Length, anchorOffset + oldBytes.Length);
        if (windowStart < windowEnd)
        {
            var window = source[windowStart..windowEnd];
            var searchFrom = 0;
            while (searchFrom < window.Length)
            {
                var relative = window[searchFrom..].IndexOf(oldBytes);
                if (relative < 0)
                {
                    break;
                }

                var candidate = windowStart + searchFrom + relative;
                if (candidate <= anchorOffset && anchorOffset < candidate + oldBytes.Length)
                {
                    offset = candidate;
                    return true;
                }

                searchFrom += relative + 1;
            }
        }

        // Fallback when the diagnostic range spans the full replacement value.
        var forward = source[anchorOffset..].IndexOf(oldBytes);
        if (forward >= 0)
        {
            offset = anchorOffset + forward;
            return true;
        }

        return false;
    }
}
