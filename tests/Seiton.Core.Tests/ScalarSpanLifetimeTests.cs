using System.Text;
using System.Text.RegularExpressions;
using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Tests;

/// <summary>The YAML reader reuses the buffer of a scalar, so its bytes are not valid any more when the reader moves.</summary>
public sealed partial class ScalarSpanLifetimeTests
{
    // The value is longer than the key, shorter, has no text, or has more than one scalar.
    [Test]
    [Arguments("[defgh]")]
    [Arguments("[x]")]
    [Arguments("[]")]
    [Arguments("[~, defgh]")]
    [Arguments("{k: v}")]
    public async Task Parse_ValueIsNotAString_MessageHasTheKey(string value)
    {
        using var workflow = Parse($$"""
            on: push
            jobs:
              a:
                runs-on: ubuntu-24.04
                outputs: {abc: {{value}}, "d e": {{value}}}
                steps:
                  - uses: actions/checkout@v5
                    with: {abc: {{value}}, 'd e': {{value}}}
              b:
                uses: ./.github/workflows/b.yml
                with: {abc: {{value}}, "d e": {{value}}}
                secrets: {ABC: {{value}}, "D E": {{value}}}
              c: &c
                uses: ./.github/workflows/b.yml
                with: {abc: {{value}}}
              d: *c
            """, "wf.yml");
        using var action = Parse($$"""
            name: a
            description: a
            runs:
              using: composite
              steps:
                - uses: actions/checkout@v5
                  with: {abc: {{value}}, d: {{value}}}
            """, "action.yml");

        await Assert.That(workflow.Diagnostics.Select(x => x.Message).Where(x => x.EndsWith(" must be string", StringComparison.Ordinal))).IsEquivalentTo(
        [
            "jobs.'a'.outputs.abc must be string",
            "jobs.'a'.outputs.d e must be string",
            "jobs.'a'.steps[1] with.abc must be string",
            "jobs.'a'.steps[1] with.d e must be string",
            "jobs.'b'.with.abc must be string",
            "jobs.'b'.with.d e must be string",
            "jobs.'b'.secrets.ABC must be string",
            "jobs.'b'.secrets.D E must be string",
            "jobs.'c'.with.abc must be string",
            "jobs.'d'.with.abc must be string",
        ]);
        await Assert.That(action.Diagnostics.Select(x => x.Message).Where(x => x.EndsWith(" must be string", StringComparison.Ordinal))).IsEquivalentTo(
        [
            "steps[1] with.abc must be string",
            "steps[1] with.d must be string",
        ]);
    }

    // The reader stops in the value, because the alias in it is over the limit of nodes.
    [Test]
    public async Task Parse_ReaderStopsInTheValue_MessageHasTheKey()
    {
        var node = string.Join(",", Enumerable.Repeat("x", 98));
        var aliases = string.Join(",", Enumerable.Repeat("*a ", 300));

        using var result = Parse($"on: push\nfoo: &a [{node}]\nbar: &b [{aliases}]\njobs: {{d: {{uses: ./.github/workflows/b.yml, with: {{abc: *b }}}}}}\n", "wf.yml");

        await Assert.That(result.HasFatalError).IsTrue();
        await Assert.That(result.Diagnostics.Select(x => x.Message)).Contains("jobs.'d'.with.abc must be string");
    }

    // The message is written after the reader has moved past the key, so it takes the key from the source, as written.
    [Test]
    public async Task Parse_EscapedKeyOfAValueThatIsNotAString_MessageHasTheKeyAsWritten()
    {
        using var result = Parse("""
            on: push
            jobs:
              a:
                runs-on: ubuntu-24.04
                outputs: {"a\x41": [x]}
                steps: [{run: x}]
            """, "wf.yml");

        await Assert.That(result.Diagnostics.Select(x => x.Message)).Contains("jobs.'a'.outputs.a\\x41 must be string");
    }

    // Most errors are about a value of the wrong type, so each value of each fixture is replaced by a sequence.
    [Test]
    public async Task Parse_ReaderThatReusesItsBuffer_GivesTheSameDiagnostics()
    {
        var different = new List<string>();
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(FixturesDirectory(), "*.y*ml", SearchOption.AllDirectories))
        {
            var lines = (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n").Split('\n');
            for (var i = -1; i < lines.Length; i++)
            {
                var changed = (string[])lines.Clone();
                if (i >= 0)
                {
                    var key = KeyOfLine().Match(lines[i]);
                    if (!key.Success)
                    {
                        continue;
                    }

                    changed[i] = $"{key.Value} [zzzzzzzz, yyyyyyyy]";
                }

                var source = Encoding.UTF8.GetBytes(string.Join('\n', changed));
                count++;
                if (Diagnostics(source, reuse: true) != Diagnostics(source, reuse: false))
                {
                    different.Add($"{Path.GetFileName(file)}:{i + 1}");
                }
            }
        }

        await Assert.That(count).IsGreaterThan(5000);
        await Assert.That(different).IsEmpty();
    }

    private static string Diagnostics(byte[] source, bool reuse)
    {
        using var arena = AstArena.Rent(source);
        var reader = new CopyingReader(source, reuse);
        try
        {
            var result = WorkflowParser.ParseWithReader(ref reader, arena, source);
            return string.Join('\n', result.Diagnostics.Select(x => $"{x.Location.StartLine}:{x.Location.StartColumn} {x.Message} {x.Help}"));
        }
        finally
        {
            reader.Dispose();
        }
    }

    private static string FixturesDirectory()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "tests", "Seiton.Core.Tests", "fixtures")))
        {
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException("fixtures");
        }

        return Path.Combine(directory, "tests", "Seiton.Core.Tests", "fixtures");
    }

    private static ParseResult Parse(string yaml, string path) => WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml.ReplaceLineEndings("\n")), path);

    [GeneratedRegex(@"^\s*(- )?[\w.-]+:")]
    private static partial Regex KeyOfLine();

    /// <summary>Copies the bytes of a scalar, and with <c>reuse</c> overwrites the copies when it moves.</summary>
    private ref struct CopyingReader(byte[] source, bool reuse) : IYamlStreamReader
    {
        private VYamlStreamAdapter _inner = new(source);
        private readonly List<byte[]> _copies = [];
        private readonly bool _reuse = reuse;

        public readonly YamlEventKind CurrentKind => _inner.CurrentKind;

        public readonly bool End => _inner.End;

        public TextPosition CurrentStart => _inner.CurrentStart;

        public TextPosition CurrentEnd => _inner.CurrentEnd;

        public ReadOnlySpan<byte> GetScalarUtf8()
        {
            var copy = _inner.GetScalarUtf8().ToArray();
            _copies.Add(copy);
            return copy;
        }

        public bool Read()
        {
            Move();
            return _inner.Read();
        }

        public void SkipHeader() => _inner.SkipHeader();

        public void SkipCurrentNode()
        {
            Move();
            _inner.SkipCurrentNode();
        }

        public Utf8Slice GetScalarSlice() => _inner.GetScalarSlice();

        public string? GetScalarString() => _inner.GetScalarString();

        public ScalarTag GetScalarTag() => _inner.GetScalarTag();

        public bool IsScalarQuoted() => _inner.IsScalarQuoted();

        public bool IsExplicitNull() => _inner.IsExplicitNull();

        public TextPosition ComputePositionFromOffset(int offset) => _inner.ComputePositionFromOffset(offset);

        public readonly int AnchorAndAliasCountBeforeCurrent => _inner.AnchorAndAliasCountBeforeCurrent;

        public readonly bool IsInAnchoredNode => _inner.IsInAnchoredNode;

        public readonly TextPosition CurrentSourceStart => _inner.CurrentSourceStart;

        public void Dispose() => _inner.Dispose();

        private readonly void Move()
        {
            foreach (var copy in _copies)
            {
                if (_reuse)
                {
                    copy.AsSpan().Fill((byte)'#');
                }
            }

            _copies.Clear();
        }
    }
}
