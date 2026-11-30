using System.Buffers.Text;
using System.Text;
using VYaml.Parser;

namespace Seiton.Core.Linting.Lockfile;

/// <summary>
/// Parses the workflow dependency lockfile. The accepted shape follows the authoritative definition in
/// <c>github/actions-lockfile</c> (schema v0.0.2 and v0.0.3): a lockfile that GitHub would reject must not
/// relax any rule, so every deviation is an error and no partial result is returned.
/// </summary>
internal static class ActionsLockfileParser
{
    /// <summary>Size limit of the authoritative parser (1 MiB).</summary>
    internal const int MaxUtf8Bytes = 1 << 20;

    private const int MaxYamlNestDepth = 8;
    private const int MaxDisplayLength = 80;
    private const string GitHubHostname = "github.com";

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
            return new ActionsLockfileParseResult(null, ex.Message);
        }
        catch (Exception ex)
        {
            // VYaml reports malformed input with several exception types.
            return new ActionsLockfileParseResult(null, $"invalid YAML: {Display(ex.Message)}");
        }
    }

    private static ActionsLockfile Read(byte[] utf8Yaml)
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

        string? version = null;
        var workflows = new Dictionary<string, List<Pin>>(StringComparer.Ordinal);
        var dependencies = new Dictionary<Pin, bool>();
        var hostnameLine = 0;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        parser.Read();
        while (parser.CurrentEventType != ParseEventType.MappingEnd)
        {
            var (key, line) = ReadKey(ref parser, seen);
            switch (key)
            {
                case "version":
                    version = ReadNullableString(ref parser, "version", line);
                    break;
                case "workflows":
                    ReadWorkflows(ref parser, line, workflows);
                    break;
                case "dependencies":
                    ReadDependencies(ref parser, line, dependencies, ref hostnameLine);
                    break;
                default:
                    throw Error(line, $"unknown field '{Display(key)}'");
            }
        }

        // Malformed YAML after the root mapping is reported only when it is read.
        while (parser.Read())
        {
        }

        ValidateVersion(version, hostnameLine);
        return Build(workflows, dependencies);
    }

    private static void ValidateVersion(string? version, int hostnameLine)
    {
        if (string.IsNullOrEmpty(version))
        {
            throw new LockfileFormatException("version is required");
        }

        if (version is not ("v0.0.2" or "v0.0.3"))
        {
            throw new LockfileFormatException($"version '{Display(version)}' is not supported (supported: v0.0.2, v0.0.3)");
        }

        // v0.0.3 introduced hostname.
        if (hostnameLine > 0 && version == "v0.0.2")
        {
            throw Error(hostnameLine, "unknown field 'hostname'");
        }
    }

    private static ActionsLockfile Build(Dictionary<string, List<Pin>> workflows, Dictionary<Pin, bool> dependencies)
    {
        var result = new Dictionary<string, ActionsLockfilePin[]>(workflows.Count, StringComparer.Ordinal);
        var locked = new List<ActionsLockfilePin>();
        foreach (var (path, pins) in workflows)
        {
            locked.Clear();
            foreach (var pin in pins)
            {
                // A listed pin counts only when its resolved entry exists on the home host.
                if (dependencies.TryGetValue(pin, out var isHomeHost) && isHomeHost)
                {
                    locked.Add(new ActionsLockfilePin(
                        Encoding.UTF8.GetBytes(pin.Owner),
                        Encoding.UTF8.GetBytes(pin.Repo),
                        Encoding.UTF8.GetBytes(pin.Reference)));
                }
            }

            result.Add(path, [.. locked]);
        }

        return new ActionsLockfile(result);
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

        parser.Read();
    }

    private static void ReadDependencies(ref YamlParser parser, int line, Dictionary<Pin, bool> dependencies, ref int hostnameLine)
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
            if (!dependencies.TryAdd(pin, false))
            {
                throw Error(keyLine, $"duplicate key '{Display(key)}'");
            }

            dependencies[pin] = ReadDependency(ref parser, keyLine, key, pin, ref hostnameLine);
        }

        parser.Read();
    }

    /// <summary>Reads and validates one entry. Returns <c>true</c> when it is on the home host.</summary>
    private static bool ReadDependency(ref YamlParser parser, int keyLine, string key, Pin pin, ref int hostnameLine)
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
        parser.Read();
        while (parser.CurrentEventType != ParseEventType.MappingEnd)
        {
            var (field, line) = ReadKey(ref parser, seen);
            switch (field)
            {
                case "ref":
                    reference = ReadNullableString(ref parser, "ref", line) ?? string.Empty;
                    break;
                case "commit":
                    commit = ReadNullableString(ref parser, "commit", line) ?? string.Empty;
                    if (!IsValidCommit(commit))
                    {
                        throw Error(line, $"invalid commit '{Display(commit)}' for dependency '{Display(key)}'");
                    }

                    break;
                case "owner_id":
                    ReadPositiveInteger(ref parser, "owner_id", line, key);
                    hasOwnerId = true;
                    break;
                case "repo_id":
                    ReadPositiveInteger(ref parser, "repo_id", line, key);
                    hasRepoId = true;
                    break;
                case "hostname":
                    var hostname = ReadNullableString(ref parser, "hostname", line) ?? string.Empty;
                    if (!IsValidHostname(hostname))
                    {
                        throw Error(line, $"invalid hostname '{Display(hostname)}' for dependency '{Display(key)}'");
                    }

                    isHomeHost = hostname == GitHubHostname;
                    hostnameLine = hostnameLine == 0 ? line : hostnameLine;
                    break;
                case "uses":
                    ReadPins(ref parser, line, $"uses of dependency '{Display(key)}'", pins: null);
                    break;
                default:
                    throw Error(line, $"unknown field '{Display(field)}' for dependency '{Display(key)}'");
            }
        }

        parser.Read();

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
        }
        else if (reference != pin.Reference)
        {
            throw Error(keyLine, $"ref '{Display(reference)}' does not match the key of dependency '{Display(key)}'");
        }

        return isHomeHost;
    }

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

        parser.Read();
        while (parser.CurrentEventType != ParseEventType.SequenceEnd)
        {
            if (parser.CurrentEventType != ParseEventType.Scalar)
            {
                throw Error(line, $"entry of {owner} must be a string");
            }

            var pin = ParsePin(ReadScalar(ref parser), line);
            pins?.Add(pin);
        }

        parser.Read();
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

        parser.Read();
        return true;
    }

    private static bool TrySkipNull(ref YamlParser parser)
    {
        if (parser.CurrentEventType != ParseEventType.Scalar || !parser.IsNullScalar())
        {
            return false;
        }

        parser.Read();
        return true;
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

    private static void ReadPositiveInteger(ref YamlParser parser, string name, int line, string key)
    {
        if (parser.CurrentEventType == ParseEventType.Scalar && !parser.IsNullScalar())
        {
            var value = parser.GetScalarAsUtf8();
            if (Utf8Parser.TryParse(value, out long number, out var consumed) && consumed == value.Length && number > 0)
            {
                parser.Read();
                return;
            }
        }

        throw Error(line, $"{name} must be a positive integer for dependency '{Display(key)}'");
    }

    private static string ReadScalar(ref YamlParser parser)
    {
        var value = parser.IsNullScalar() ? string.Empty : Encoding.UTF8.GetString(parser.GetScalarAsUtf8());
        parser.Read();
        return value;
    }

    /// <summary>Parses <c>OWNER/REPO@REF</c>. A sub-action path or a <c>:</c> in the ref is not a pin.</summary>
    private static Pin ParsePin(string value, int line)
    {
        var at = value.IndexOf('@');
        if (at > 0 && at < value.Length - 1)
        {
            var slash = value.IndexOf('/');
            if (slash > 0
                && slash < at - 1
                && value.IndexOf('/', slash + 1, at - slash - 1) < 0
                && value.IndexOf(':', at + 1) < 0)
            {
                var reference = value[(at + 1)..];
                return new Pin(
                    value[..slash].ToLowerInvariant(),
                    value[(slash + 1)..at].ToLowerInvariant(),
                    IsFullSha(reference) ? reference.ToLowerInvariant() : reference);
            }
        }

        throw Error(line, $"invalid pin '{Display(value)}' (expected OWNER/REPO@REF)");
    }

    private static bool IsValidWorkflowPath(string path)
    {
        if (path.Length == 0 || path[0] == '/')
        {
            return false;
        }

        foreach (var c in path)
        {
            if (c is <= '\u001F' or '\u007F' or '\\' or ':')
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

    private static bool IsFullSha(string reference) => reference.Length is 40 or 64 && IsHex(reference);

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
            if (char.IsControl(chars[i]) || chars[i] is '\u2028' or '\u2029')
            {
                chars[i] = ' ';
            }
        }

        return isTruncated ? string.Concat(chars, "...") : new string(chars);
    }

    private static LockfileFormatException Error(int line, string message)
        => new(line > 0 ? $"line {line}: {message}" : message);

    private readonly record struct Pin(string Owner, string Repo, string Reference);

    private sealed class LockfileFormatException(string message) : Exception(message);
}
