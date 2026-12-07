using System.Buffers;
using System.Buffers.Text;
using System.Text;
using System.Text.Unicode;
using VYaml.Parser;

namespace Seiton.Core.Linting.Lockfile;

/// <summary>
/// Parses the v0.0.2 and v0.0.3 lockfile fields used by linting. A structural validation error
/// rejects the whole file so linting never uses a partial result.
/// </summary>
internal static class ActionsLockfileParser
{
    /// <summary>Size limit of the format (1 MiB).</summary>
    internal const int MaxUtf8Bytes = 1 << 20;

    private const int MaxYamlNestDepth = 8;
    private const int MaxDisplayLength = 80;
    private const string GitHubHostname = "github.com";

    private static readonly byte[] s_byteOrderMark = [0xEF, 0xBB, 0xBF];
    private static readonly SearchValues<char> s_forbiddenRefChars = SearchValues.Create(" ~^:?*[\\" + (char)0x7F);

    internal static ActionsLockfileParseResult Parse(byte[] utf8Yaml)
    {
        if (utf8Yaml.Length > MaxUtf8Bytes)
        {
            return new ActionsLockfileParseResult(null, $"file exceeds {MaxUtf8Bytes} bytes");
        }

        try
        {
            return new ActionsLockfileParseResult(Read(utf8Yaml), null);
        }
        catch (LockfileFormatException ex)
        {
            return new ActionsLockfileParseResult(null, ex.Message, ex.VersionError);
        }
        catch (Exception ex)
        {
            // VYaml reports malformed input with several exception types.
            return new ActionsLockfileParseResult(null, $"invalid YAML: {Display(ex.Message)}");
        }
    }

    private static ActionsLockfile Read(byte[] utf8Yaml)
    {
        ValidateText(utf8Yaml);

        // The version decides which fields are valid, so a file of another version reports its version
        // instead of the first field that is unknown here.
        var version = ReadVersion(utf8Yaml);
        ValidateVersion(version);

        var source = new LineSource(utf8Yaml);
        var parser = OpenRootMapping(utf8Yaml);
        var workflows = new Dictionary<string, List<Pin>>(StringComparer.Ordinal);
        var dependencies = new Dictionary<Pin, Dependency>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (parser.CurrentEventType != ParseEventType.MappingEnd)
        {
            var (key, line) = ReadKey(ref parser, seen);
            switch (key)
            {
                case "version":
                    source.RequireInlineScalar(line, "version", isInteger: false);
                    ReadNullableString(ref parser, "version", line);
                    break;
                case "workflows":
                    ReadWorkflows(ref parser, line, workflows);
                    break;
                case "dependencies":
                    ReadDependencies(ref parser, source, line, version, dependencies);
                    break;
                default:
                    throw Error(line, $"unknown field '{Display(key)}'");
            }
        }

        // Malformed YAML after the root mapping is reported only when it is read.
        while (parser.Read())
        {
            if (parser.CurrentEventType == ParseEventType.DocumentStart)
            {
                throw new LockfileFormatException("file has more than one YAML document");
            }
        }

        return Build(workflows, dependencies);
    }

    /// <summary>
    /// Rejects text that another YAML parser could read in another way. NEL, LS, and PS are line breaks only in
    /// YAML 1.1, so a document marker behind one of them in a comment hides the rest of the file from some parsers.
    /// </summary>
    private static void ValidateText(ReadOnlySpan<byte> utf8Yaml)
    {
        if (!Utf8.IsValid(utf8Yaml))
        {
            throw new LockfileFormatException("file is not valid UTF-8");
        }

        var line = 1;
        var isLineStart = true;
        var index = utf8Yaml.StartsWith(s_byteOrderMark) ? s_byteOrderMark.Length : 0;
        while (index < utf8Yaml.Length)
        {
            Rune.DecodeFromUtf8(utf8Yaml[index..], out var rune, out var length);
            var isLineFeed = rune.Value == '\n';
            var isCarriageReturnOfCrLf = rune.Value == '\r' && index + 1 < utf8Yaml.Length && utf8Yaml[index + 1] == (byte)'\n';
            if ((Rune.IsControl(rune) && !isLineFeed && !isCarriageReturnOfCrLf) || rune.Value is 0x2028 or 0x2029 or 0xFEFF)
            {
                throw Error(line, $"unsupported character U+{rune.Value:X4}");
            }

            if (isLineStart && rune.Value == '%')
            {
                throw Error(line, "YAML directives are not supported");
            }

            isLineStart = isLineFeed;
            line += isLineFeed ? 1 : 0;
            index += length;
        }
    }

    private static string? ReadVersion(byte[] utf8Yaml)
    {
        var parser = OpenRootMapping(utf8Yaml);
        while (parser.CurrentEventType != ParseEventType.MappingEnd)
        {
            var (key, line) = ReadKey(ref parser, seen: null);
            if (key == "version")
            {
                return ReadNullableString(ref parser, "version", line);
            }

            parser.SkipCurrentNode();
        }

        return null;
    }

    private static void ValidateVersion(string? version)
    {
        if (string.IsNullOrEmpty(version))
        {
            throw new LockfileFormatException("version is required");
        }

        if (version is "v0.0.2" or "v0.0.3")
        {
            return;
        }

        var isNewer = Version.TryParse(version.AsSpan().TrimStart('v'), out var parsed) && parsed > new Version(0, 0, 3);
        throw new LockfileFormatException(
            $"version '{Display(version)}' is not supported (supported: v0.0.2, v0.0.3)",
            version == "v0.0.1" ? ActionsLockfileVersionError.Older : isNewer ? ActionsLockfileVersionError.Newer : ActionsLockfileVersionError.None);
    }

    private static YamlParser OpenRootMapping(byte[] utf8Yaml)
    {
        var parser = YamlParser.FromBytes(utf8Yaml);
        parser.MaxDepth = MaxYamlNestDepth;

        // Nothing -> StreamStart -> DocumentStart -> root
        while (parser.CurrentEventType is ParseEventType.Nothing or ParseEventType.StreamStart or ParseEventType.DocumentStart)
        {
            if (!parser.Read())
            {
                break;
            }
        }

        if (parser.CurrentEventType != ParseEventType.MappingStart)
        {
            throw new LockfileFormatException("lockfile must be a mapping");
        }

        RejectNodeProperties(ref parser);
        Next(ref parser);
        return parser;
    }

    private static ActionsLockfile Build(Dictionary<string, List<Pin>> workflows, Dictionary<Pin, Dependency> dependencies)
    {
        var result = new Dictionary<string, ActionsLockfilePin[]>(workflows.Count, StringComparer.Ordinal);
        var all = new Dictionary<Pin, ActionsLockfilePin>();
        var locked = new List<ActionsLockfilePin>();
        foreach (var (path, pins) in workflows)
        {
            locked.Clear();
            foreach (var pin in pins)
            {
                if (!dependencies.TryGetValue(pin, out var dependency) || !dependency.CanLock)
                {
                    continue;
                }

                if (!all.TryGetValue(pin, out var lockedPin))
                {
                    lockedPin = new ActionsLockfilePin(
                        Encoding.UTF8.GetBytes(pin.Owner),
                        Encoding.UTF8.GetBytes(pin.Repo),
                        Encoding.UTF8.GetBytes(pin.Reference),
                        dependency.Sha1Commit);
                    all.Add(pin, lockedPin);
                }

                locked.Add(lockedPin);
            }

            result.Add(path, [.. locked]);
        }

        return new ActionsLockfile(result, [.. all.Values]);
    }

    private static void ReadWorkflows(ref YamlParser parser, int line, Dictionary<string, List<Pin>> workflows)
    {
        if (!TryEnterMapping(ref parser, line, "workflows"))
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (parser.CurrentEventType != ParseEventType.MappingEnd)
        {
            var (path, pathLine) = ReadKey(ref parser, seen);
            if (!IsValidWorkflowPath(path))
            {
                throw Error(pathLine, $"invalid workflow path '{Display(path)}'");
            }

            var pins = new List<Pin>();
            ReadPins(ref parser, pathLine, $"workflow '{Display(path)}'", pins);
            workflows.Add(path, pins);
        }

        Next(ref parser);
    }

    private static void ReadDependencies(ref YamlParser parser, LineSource source, int line, string? version, Dictionary<Pin, Dependency> dependencies)
    {
        if (!TryEnterMapping(ref parser, line, "dependencies"))
        {
            return;
        }

        while (parser.CurrentEventType != ParseEventType.MappingEnd)
        {
            var (key, keyLine) = ReadKey(ref parser, seen: null);
            var pin = ParsePin(key, keyLine);

            // Keys that differ only by owner or repository case name the same pin.
            if (!dependencies.TryAdd(pin, default))
            {
                throw Error(keyLine, $"duplicate key '{Display(key)}'");
            }

            dependencies[pin] = ReadDependency(ref parser, source, keyLine, key, pin, version);
        }

        Next(ref parser);
    }

    /// <summary>Reads and validates one entry.</summary>
    private static Dependency ReadDependency(ref YamlParser parser, LineSource source, int keyLine, string key, Pin pin, string? version)
    {
        if (parser.CurrentEventType != ParseEventType.MappingStart)
        {
            throw Error(keyLine, $"dependency '{Display(key)}' must be a mapping");
        }

        string? reference = null;
        string? commit = null;
        var hasOwnerId = false;
        var hasRepoId = false;
        var isHomeHost = true;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        Next(ref parser);
        while (parser.CurrentEventType != ParseEventType.MappingEnd)
        {
            var (field, line) = ReadKey(ref parser, seen);
            switch (field)
            {
                case "ref":
                    source.RequireInlineScalar(line, field, isInteger: false);
                    reference = ReadNullableString(ref parser, field, line) ?? string.Empty;
                    if (reference.Length > 0 && !IsAcceptedRef(reference) && !IsOwnSha(pin, reference))
                    {
                        throw Error(line, $"ref '{Display(reference)}' of dependency '{Display(key)}' is not a tag or branch name that GitHub accepts");
                    }

                    break;
                case "commit":
                    source.RequireInlineScalar(line, field, isInteger: false);
                    commit = ReadNullableString(ref parser, field, line) ?? string.Empty;
                    if (!IsValidCommit(commit))
                    {
                        throw Error(line, $"invalid commit '{Display(commit)}' for dependency '{Display(key)}'");
                    }

                    break;
                case "owner_id":
                    ReadPositiveInteger(ref parser, source, field, line, key);
                    hasOwnerId = true;
                    break;
                case "repo_id":
                    ReadPositiveInteger(ref parser, source, field, line, key);
                    hasRepoId = true;
                    break;
                case "hostname" when version != "v0.0.2":
                    source.RequireInlineScalar(line, field, isInteger: false);
                    var hostname = ReadNullableString(ref parser, field, line) ?? string.Empty;
                    if (!IsValidHostname(hostname))
                    {
                        throw Error(line, $"invalid hostname '{Display(hostname)}' for dependency '{Display(key)}'");
                    }

                    isHomeHost = hostname == GitHubHostname;
                    break;
                case "uses":
                    ReadPins(ref parser, line, $"uses of dependency '{Display(key)}'", pins: null);
                    break;
                default:
                    throw Error(line, $"unknown field '{Display(field)}' for dependency '{Display(key)}'");
            }
        }

        Next(ref parser);

        if (reference is null || commit is null || !hasOwnerId || !hasRepoId)
        {
            var missing = reference is null ? "ref" : commit is null ? "commit" : !hasOwnerId ? "owner_id" : "repo_id";
            throw Error(keyLine, $"missing field '{missing}' for dependency '{Display(key)}'");
        }

        if (IsFullSha(pin.Reference))
        {
            // The key is a commit, and ref records the tag or branch that it came from.
            if (reference.Length == 0)
            {
                throw Error(keyLine, $"ref '' does not match the key of dependency '{Display(key)}'");
            }

            if (!commit.AsSpan(commit.IndexOf('-') + 1).Equals(pin.Reference, StringComparison.OrdinalIgnoreCase))
            {
                throw Error(keyLine, $"commit does not match the key of dependency '{Display(key)}'");
            }

            // GitHub rejects this entry, but not the lockfile.
            return new Dependency(isHomeHost && !IsOwnSha(pin, reference), GetSha1Digest(commit));
        }

        if (reference != pin.Reference)
        {
            throw Error(keyLine, $"ref '{Display(reference)}' does not match the key of dependency '{Display(key)}'");
        }

        return new Dependency(isHomeHost, GetSha1Digest(commit));
    }

    /// <summary>The digest of a valid <c>sha1-</c> commit, or null for another algorithm.</summary>
    private static string? GetSha1Digest(string commit)
        => commit.StartsWith("sha1-", StringComparison.OrdinalIgnoreCase) ? commit[5..] : null;

    private static void ReadPins(ref YamlParser parser, int line, string owner, List<Pin>? pins)
    {
        if (TrySkipNull(ref parser))
        {
            return;
        }

        if (parser.CurrentEventType != ParseEventType.SequenceStart)
        {
            throw Error(line, $"{owner} must be a sequence");
        }

        Next(ref parser);
        while (parser.CurrentEventType != ParseEventType.SequenceEnd)
        {
            if (parser.CurrentEventType != ParseEventType.Scalar)
            {
                throw Error(line, $"entry of {owner} must be a string");
            }

            var pin = ParsePin(ReadScalar(ref parser), line);
            pins?.Add(pin);
        }

        Next(ref parser);
    }

    private static bool TryEnterMapping(ref YamlParser parser, int line, string name)
    {
        if (TrySkipNull(ref parser))
        {
            return false;
        }

        if (parser.CurrentEventType != ParseEventType.MappingStart)
        {
            throw Error(line, $"{name} must be a mapping");
        }

        Next(ref parser);
        return true;
    }

    private static bool TrySkipNull(ref YamlParser parser)
    {
        if (parser.CurrentEventType != ParseEventType.Scalar || !parser.IsNullScalar())
        {
            return false;
        }

        Next(ref parser);
        return true;
    }

    private static void Next(ref YamlParser parser)
    {
        parser.Read();
        RejectNodeProperties(ref parser);
    }

    // A tag changes the type of a value, and an alias repeats a value that a reader does not see there.
    private static void RejectNodeProperties(ref YamlParser parser)
    {
        // An alias event has the anchor that it names.
        if (parser.TryGetCurrentTag(out _) || parser.TryGetCurrentAnchor(out _))
        {
            throw Error(parser.CurrentMark.Line, "YAML tags, anchors, and aliases are not supported");
        }
    }

    // Errors name the line of a key: the mark of a value scalar is already at the next token.
    private static (string Key, int Line) ReadKey(ref YamlParser parser, HashSet<string>? seen)
    {
        var line = parser.CurrentMark.Line;
        if (parser.CurrentEventType != ParseEventType.Scalar)
        {
            throw Error(line, "key must be a string");
        }

        var key = ReadScalar(ref parser);
        if (key == "<<")
        {
            throw Error(line, "YAML merge keys are not supported");
        }

        if (seen is not null && !seen.Add(key))
        {
            throw Error(line, $"duplicate key '{Display(key)}'");
        }

        return (key, line);
    }

    private static string? ReadNullableString(ref YamlParser parser, string name, int line)
    {
        if (TrySkipNull(ref parser))
        {
            return null;
        }

        if (parser.CurrentEventType != ParseEventType.Scalar)
        {
            throw Error(line, $"{name} must be a string");
        }

        return ReadScalar(ref parser);
    }

    private static void ReadPositiveInteger(ref YamlParser parser, LineSource source, string name, int line, string key)
    {
        if (parser.CurrentEventType == ParseEventType.Scalar && !parser.IsNullScalar())
        {
            var value = parser.GetScalarAsUtf8();
            if (Utf8Parser.TryParse(value, out long number, out var consumed) && consumed == value.Length && number > 0)
            {
                // VYaml does not tell a quoted number from a plain one.
                source.RequireInlineScalar(line, name, isInteger: true);
                Next(ref parser);
                return;
            }
        }

        throw Error(line, $"{name} must be a positive integer for dependency '{Display(key)}'");
    }

    private static string ReadScalar(ref YamlParser parser)
    {
        var value = parser.IsNullScalar() ? string.Empty : Encoding.UTF8.GetString(parser.GetScalarAsUtf8());
        Next(ref parser);
        return value;
    }

    /// <summary>Parses <c>OWNER/REPO@REF</c>. A sub-action path or a ref that GitHub does not accept is not a pin.</summary>
    private static Pin ParsePin(string value, int line)
    {
        var at = value.IndexOf('@');
        if (at > 0 && at < value.Length - 1)
        {
            var slash = value.IndexOf('/');
            var reference = value[(at + 1)..];
            if (slash > 0
                && slash < at - 1
                && IsNameSegment(value.AsSpan(0, slash))
                && IsNameSegment(value.AsSpan(slash + 1, at - slash - 1))
                && IsAcceptedPinRef(reference))
            {
                return new Pin(value[..slash].ToLowerInvariant(), value[(slash + 1)..at].ToLowerInvariant(), reference);
            }
        }

        throw Error(line, $"invalid pin '{Display(value)}' (expected OWNER/REPO@REF)");
    }

    private static bool IsNameSegment(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.'))
            {
                return false;
            }
        }

        return value is not ("" or "." or "..");
    }

    /// <summary>Whether a pin can have the ref: a full SHA, or an accepted ref without <c>@</c>.</summary>
    internal static bool IsAcceptedPinRef(ReadOnlySpan<char> reference)
        => IsFullSha(reference) || (IsAcceptedRef(reference) && !reference.Contains('@'));

    /// <summary>
    /// A short tag or branch name: a valid Git ref name that is not a <c>refs/</c> name, not a commit,
    /// and not shaped like <c>git describe</c> output.
    /// </summary>
    private static bool IsAcceptedRef(ReadOnlySpan<char> reference)
    {
        if (reference.IsEmpty
            || reference.ContainsAny(s_forbiddenRefChars)
            || reference.ContainsAnyInRange((char)0, (char)0x1F)
            || reference is "@"
            || reference.IndexOf("@{") >= 0
            || reference[0] is '-' or '/'
            || reference[^1] is '/' or '.'
            || reference.IndexOf("..") >= 0
            || reference.IndexOf("//") >= 0
            || reference.StartsWith("refs/")
            || IsFullSha(reference)
            || IsDescribeName(reference))
        {
            return false;
        }

        foreach (var range in reference.Split('/'))
        {
            var component = reference[range];
            if (component.StartsWith('.') || component.EndsWith(".lock"))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsOwnSha(Pin pin, string reference)
        => IsFullSha(pin.Reference) && pin.Reference.Equals(reference, StringComparison.OrdinalIgnoreCase);

    private static bool IsDescribeName(ReadOnlySpan<char> reference)
    {
        var hash = reference.LastIndexOf("-g");
        return hash >= 0 && reference.Length - hash - 2 >= 4 && IsHex(reference[(hash + 2)..]);
    }

    private static bool IsValidWorkflowPath(string path)
    {
        if (path.Length == 0 || path[0] == '/')
        {
            return false;
        }

        foreach (var c in path)
        {
            if (char.IsControl(c) || c is '\\' or ':')
            {
                return false;
            }
        }

        foreach (var segment in path.AsSpan().Split('/'))
        {
            if (path.AsSpan()[segment] is "..")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary><c>sha1-</c> with 40 or <c>sha256-</c> with 64 hexadecimal digits.</summary>
    private static bool IsValidCommit(string commit)
    {
        var dash = commit.IndexOf('-');
        if (dash <= 0)
        {
            return false;
        }

        var algorithm = commit.AsSpan(0, dash);
        var digest = commit.AsSpan(dash + 1);
        var expectedLength = algorithm.Equals("sha1", StringComparison.OrdinalIgnoreCase) ? 40
            : algorithm.Equals("sha256", StringComparison.OrdinalIgnoreCase) ? 64
            : 0;
        return expectedLength > 0 && digest.Length == expectedLength && IsHex(digest);
    }

    private static bool IsFullSha(ReadOnlySpan<char> reference) => reference.Length is 40 or 64 && IsHex(reference);

    private static bool IsHex(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary><c>github.com</c> or one lowercase tenant label under <c>ghe.com</c>.</summary>
    private static bool IsValidHostname(string hostname)
    {
        if (hostname == GitHubHostname)
        {
            return true;
        }

        const string TenantSuffix = ".ghe.com";
        if (!hostname.EndsWith(TenantSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        var label = hostname.AsSpan(0, hostname.Length - TenantSuffix.Length);
        if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-')
        {
            return false;
        }

        foreach (var c in label)
        {
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Bounds untrusted text, keeps the error on a single line, and removes terminal control characters.</summary>
    private static string Display(string value)
    {
        var isTruncated = value.Length > MaxDisplayLength;
        var chars = value.AsSpan(0, isTruncated ? MaxDisplayLength : value.Length).ToArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (char.IsControl(chars[i]) || (int)chars[i] is 0x2028 or 0x2029)
            {
                chars[i] = ' ';
            }
        }

        return isTruncated ? string.Concat(chars, "...") : new string(chars);
    }

    private static LockfileFormatException Error(int line, string message)
        => new(line > 0 ? $"line {line}: {message}" : message);

    private readonly record struct Pin(string Owner, string Repo, string Reference);

    /// <param name="CanLock">Whether the entry can lock a step.</param>
    /// <param name="Sha1Commit">The locked commit when the entry records a SHA-1 commit.</param>
    private readonly record struct Dependency(bool CanLock, string? Sha1Commit);

    private sealed class LockfileFormatException(string message, ActionsLockfileVersionError versionError = ActionsLockfileVersionError.None)
        : Exception(message)
    {
        public ActionsLockfileVersionError VersionError { get; } = versionError;
    }

    /// <summary>The source lines, for checks that the parser events do not allow.</summary>
    private sealed class LineSource
    {
        private readonly byte[] _utf8Yaml;
        private readonly List<int> _lineStarts = [0];

        public LineSource(byte[] utf8Yaml)
        {
            _utf8Yaml = utf8Yaml;
            for (var i = 0; i < utf8Yaml.Length; i++)
            {
                if (utf8Yaml[i] == (byte)'\n')
                {
                    _lineStarts.Add(i + 1);
                }
            }

            for (var i = 0; i < _lineStarts.Count; i++)
            {
                // The YAML parser can report a later line for the first key of a flow mapping that starts a line.
                var line = utf8Yaml.AsSpan(_lineStarts[i]);
                if ((i == 0 && line.StartsWith(s_byteOrderMark) ? line[s_byteOrderMark.Length..] : line).TrimStart((byte)' ').StartsWith("{"u8))
                {
                    throw Error(i + 1, "a flow mapping at the start of a line is not supported");
                }
            }
        }

        /// <summary>
        /// Requires a plain or quoted value on the line of its key. Parsers disagree on a value that starts on
        /// the next line at the indentation of its key.
        /// </summary>
        public void RequireInlineScalar(int line, string field, bool isInteger)
        {
            var value = GetValueText(line, Encoding.UTF8.GetBytes(field));
            var isAccepted = !value.IsEmpty && (isInteger
                ? value[0] is >= (byte)'0' and <= (byte)'9'
                : value[0] is not ((byte)'#' or (byte)'|' or (byte)'>'));
            if (!isAccepted)
            {
                throw Error(line, isInteger ? $"{field} must be a plain integer on the line of its key in a block mapping" : $"{field} must be on the line of its key in a block mapping");
            }
        }

        private ReadOnlySpan<byte> GetValueText(int line, ReadOnlySpan<byte> field)
        {
            if (line < 1 || line > _lineStarts.Count)
            {
                return default;
            }

            var start = _lineStarts[line - 1];
            var end = line < _lineStarts.Count ? _lineStarts[line] : _utf8Yaml.Length;
            var text = _utf8Yaml.AsSpan(start, end - start);
            var key = text.IndexOf(field);
            if (key < 0)
            {
                return default;
            }

            var afterKey = text[(key + field.Length)..];
            var colon = afterKey.IndexOf((byte)':');
            return colon < 0 ? default : afterKey[(colon + 1)..].Trim(" \r\n"u8);
        }
    }
}
