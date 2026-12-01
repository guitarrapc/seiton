using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

public sealed class NoExpandHereDocTests
{
    [Test]
    [Arguments("", new int[0])]
    [Arguments("a\nb\n", new int[0])]
    [Arguments("cat <<'EOF'\nbody\n\nEOF\nafter\n", new[] { 2, 3 })]
    [Arguments("cat <<\"EOF\"\nbody\nEOF\nafter", new[] { 2 })]
    // The shell expands the body when the terminator has no quotes.
    [Arguments("cat <<EOF\nbody\nEOF\n", new int[0])]
    [Arguments("cat <<'EOF'\nEOF\nafter\n", new int[0])]
    [Arguments("cat <<'EOF'\r\nbody\r\nEOF\r\nafter\r\n", new[] { 2 })]
    [Arguments("  cat <<'EOF'\n  body\n  EOF\n  after\n", new[] { 2 })]
    // Only the indentation of the first line is removed before the terminator.
    [Arguments("  cat <<'EOF'\n    EOF\n EOF\nbody\n", new[] { 2 })]
    [Arguments("  cat <<'EOF'\n  \tEOF\n  EOF\n", new[] { 2 })]
    [Arguments("  cat <<-'EOF'\n  \tbody\n  \tEOF\n  after\n", new[] { 2 })]
    // A heredoc without its terminator goes on to the end of the document.
    [Arguments("cat <<'EOF'\nbody\nEOF2\n", new[] { 2, 3 })]
    [Arguments("cat <<'EOF'\nbody", new[] { 2 })]
    // A start inside a body is text.
    [Arguments("cat <<'A'\ncat <<'B'\nA\nafter\nB\n", new[] { 2 })]
    [Arguments("cat <<'A'\na\nA\nbetween\ncat <<'B'\nb\nb\nB\nafter\n", new[] { 2, 6, 7 })]
    [Arguments("cat <<'A'\nA\ncat <<'B'\nb\nB\ncat <<'C'\nC\n", new[] { 4 })]
    public async Task IsInsideNoExpandHereDoc_EveryOffset_IsTheLineInABody(string document, int[] bodyLines)
    {
        var utf8 = Encoding.UTF8.GetBytes(document);
        var config = new LintConfig { Utf8Yaml = utf8 };
        var mismatches = new List<string>();
        var line = 1;
        for (var offset = 0; offset < utf8.Length; offset++)
        {
            var inside = RunContextDirectUseAnalyzer.IsInsideNoExpandHereDoc(config, offset);
            if (inside != bodyLines.Contains(line))
            {
                mismatches.Add($"line {line}, offset {offset}: {inside}");
            }

            line += utf8[offset] == (byte)'\n' ? 1 : 0;
        }

        await Assert.That(mismatches).IsEmpty();
        await Assert.That(RunContextDirectUseAnalyzer.IsInsideNoExpandHereDoc(config, -1)).IsFalse();
        await Assert.That(RunContextDirectUseAnalyzer.IsInsideNoExpandHereDoc(config, utf8.Length)).IsFalse();
    }

    [Test]
    public async Task IsInsideNoExpandHereDoc_NextDocument_IsScannedAgain()
    {
        var config = new LintConfig();
        config.PrepareForRun("cat <<'EOF'\nbody\nEOF\n"u8.ToArray(), null, "wf.yml", null, null, null, null);
        var first = RunContextDirectUseAnalyzer.IsInsideNoExpandHereDoc(config, 13);

        config.PrepareForRun("cat <<EOF\nbody\nEOF\n# 22\n"u8.ToArray(), null, "wf.yml", null, null, null, null);
        var second = RunContextDirectUseAnalyzer.IsInsideNoExpandHereDoc(config, 13);

        await Assert.That(first).IsTrue();
        await Assert.That(second).IsFalse();
    }
}
