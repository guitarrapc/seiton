using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Tests;

// Quoted scalars whose source text differs from the decoded value (parser spec §2.6): a
// double-quoted scalar with `\` escapes, or a single-quoted scalar with a doubled `''`.
// The reader must still find the scalar in the source, and must not disturb its neighbours.
public sealed partial class ParserTests
{
    // `run:` on line 8 starts at column 9, so the opening quote is at column 14 and the text at 15.
    private static string EscapedRunWorkflow(char quote, string sourceText) => $$"""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - name: first
                shell: bash
                run: {{quote}}{{sourceText}}{{quote}}
              - name: second
                shell: bash
                run: echo ok
        """;

    [Test]
    [Arguments('"', "echo \\\"hi\\\"")]       // \" escaped quote
    [Arguments('"', "echo C:\\\\tmp")]        // \\ escaped backslash
    [Arguments('"', "echo a\\tb")]            // \t
    [Arguments('"', "echo a\\nb")]            // \n: the decoded value has a line break, the source does not
    [Arguments('"', "echo a\\rb")]            // \r
    [Arguments('"', "echo \\x41")]            // \xHH
    [Arguments('"', "echo \\xE9")]            // \xHH above ASCII: two bytes when decoded
    [Arguments('"', "echo \\u3042")]          // \uHHHH
    [Arguments('"', "echo \\U0001F600")]      // \UHHHHHHHH
    [Arguments('"', "\\uD83D\\uDE00")]        // one character as a surrogate pair
    [Arguments('"', "a\\ b\\0c\\ed\\Ne\\_f")] // \<space> \0 \e \N \_
    [Arguments('"', "echo it\\'s")]           // \' is not in YAML 1.2, but VYaml reads it as '
    [Arguments('\'', "echo ''hi''")]          // '' doubled quote
    [Arguments('\'', "it''s")]
    public async Task Parse_QuotedScalarWithEscapes_IsLocatedAtItsSourceText(char quote, string sourceText)
    {
        await AssertEscapedRun(quote, sourceText, expectedText: sourceText, expectedColumn: 15);
    }

    // A string node is a slice of the source. When the source text of the scalar holds the decoded
    // value, the node is that part, so its text is the value.
    [Test]
    [Arguments('"', "feature\\\\", "feature\\", 15)]  // `feature\\` begins with its value `feature\`
    [Arguments('"', "\\\\", "\\", 15)]
    [Arguments('"', "\\\"", "\"", 16)]                // `\"` ends with its value `"`
    [Arguments('"', "\\\\\\\\x", "\\\\x", 17)]        // `\\\\x` ends with its value `\\x`
    [Arguments('\'', "''a", "'a", 16)]
    [Arguments('\'', "''''", "''", 15)]
    public async Task Parse_QuotedScalarWithEscapes_WhoseSourceTextHoldsTheValue_IsLocatedAtTheValue(char quote, string sourceText, string value, int expectedColumn)
    {
        await AssertEscapedRun(quote, sourceText, expectedText: value, expectedColumn);
    }

    private static async Task AssertEscapedRun(char quote, string sourceText, string expectedText, int expectedColumn)
    {
        using var result = ParseWorkflow(EscapedRunWorkflow(quote, sourceText));
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);
        var first = job.Steps[0];
        var second = job.Steps[1];
        var run = first.Exec.AsRun().Run;

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(run.Decode()).IsEqualTo(expectedText);
        await Assert.That(run.Quoted).IsTrue();
        await Assert.That(run.Range.StartLine).IsEqualTo(8);
        await Assert.That(run.Range.StartColumn).IsEqualTo(expectedColumn);

        // The scalars around it keep their own text and position.
        await Assert.That(first.Name.Decode()).IsEqualTo("first");
        await Assert.That(first.Exec.AsRun().Shell.Decode()).IsEqualTo("bash");
        await Assert.That(first.Exec.AsRun().Shell.Range.StartLine).IsEqualTo(7);
        await Assert.That(second.Name.Decode()).IsEqualTo("second");
        await Assert.That(second.Name.Range.StartLine).IsEqualTo(9);
        await Assert.That(second.Exec.AsRun().Shell.Range.StartLine).IsEqualTo(10);
        await Assert.That(second.Exec.AsRun().Run.Decode()).IsEqualTo("echo ok");
        await Assert.That(second.Exec.AsRun().Run.Range.StartLine).IsEqualTo(11);
    }

    // The decoded value `write` occurs later in the file as plain text. The escaped scalar must not
    // be located there.
    [Test]
    public async Task Parse_QuotedScalarWithEscapes_IsNotLocatedAtLaterIdenticalText()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - name: "\x77rite"
                run: echo write
              - name: write
                run: 'it''s'
              - name: it's
                run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        await Assert.That(result.Diagnostics).IsEmpty();
        await AssertString(job.Steps[0].Name, "\\x77rite", 6, 16);
        await AssertString(job.Steps[0].Exec.AsRun().Run, "echo write", 7, 14);
        await AssertString(job.Steps[1].Name, "write", 8, 15);
        await AssertString(job.Steps[1].Exec.AsRun().Run, "it''s", 9, 15);
        await AssertString(job.Steps[2].Name, "it's", 10, 15);
        await AssertString(job.Steps[2].Exec.AsRun().Run, "echo ok", 11, 14);
    }

    // The decoded value occurs earlier in the file. The search must not go back to it.
    [Test]
    public async Task Parse_QuotedScalarWithEscapes_IsNotLocatedAtEarlierIdenticalText()
    {
        var yaml = """
        name: write
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - name: "\x77rite"
                run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        await Assert.That(result.Diagnostics).IsEmpty();
        await AssertString(result.Workflow.Name, "write", 1, 7);
        await AssertString(job.Steps[0].Name, "\\x77rite", 7, 16);
        await AssertString(job.Steps[0].Exec.AsRun().Run, "echo ok", 8, 14);
    }

    [Test]
    public async Task Parse_QuotedScalarWithEscapes_InFlowSequence_IsLocatedPerElement()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ["\x75buntu-latest", 'it''s', self-hosted]
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);
        var labels = job.RunsOn.Labels;

        await Assert.That(labels.Count).IsEqualTo(3);
        await AssertString(labels[0], "\\x75buntu-latest", 4, 16);
        await AssertString(labels[1], "it''s", 4, 36);
        await AssertString(labels[2], "self-hosted", 4, 44);
        await AssertString(job.Steps[0].Exec.AsRun().Run, "echo ok", 6, 14);
    }

    // An alias replays the anchored scalar, so it carries the same source text.
    [Test]
    public async Task Parse_QuotedScalarWithEscapes_BehindAnchor_IsLocatedAndReplayed()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - name: &title "say \"hi\""
                run: echo first
              - name: *title
                run: echo second
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        await AssertString(job.Steps[0].Name, "say \\\"hi\\\"", 6, 23);
        await AssertString(job.Steps[0].Exec.AsRun().Run, "echo first", 7, 14);
        await Assert.That(job.Steps[1].Name.Decode()).IsEqualTo("say \\\"hi\\\"");
        await AssertString(job.Steps[1].Exec.AsRun().Run, "echo second", 9, 14);
    }

    // A quoted scalar may continue on the next line. The line break folds to a space, and `\` at
    // the end of a line removes the break.
    [Test]
    [Arguments("\"echo \\\"a\\\"\n          b\"")]
    [Arguments("\"echo \\\"a\\\"\\\n          b\"")]
    [Arguments("'echo ''a''\n          b'")]
    public async Task Parse_MultiLineQuotedScalarWithEscapes_KeepsFollowingScalarsInPlace(string scalar)
    {
        var yaml = $$"""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - name: first
                run: {{scalar}}
              - name: second
                run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);
        var run = job.Steps[0].Exec.AsRun().Run;

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(run.Decode()).IsEqualTo(scalar[1..^1]);
        await Assert.That(run.Range.StartLine).IsEqualTo(7);
        await Assert.That(run.Range.StartColumn).IsEqualTo(15);
        await AssertString(job.Steps[1].Name, "second", 9, 15);
        await AssertString(job.Steps[1].Exec.AsRun().Run, "echo ok", 10, 14);
    }

    // A diagnostic about an escaped scalar itself is reported on the scalar's line, not on the
    // token that follows it.
    [Test]
    public async Task Parse_QuotedScalarWithEscapes_ShapeErrorIsReportedOnItsLine()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps: "a\x20b"
          other:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);

        var shapeErrors = result.Diagnostics.Where(d => d.Message.Contains("must be sequence node")).ToArray();

        // The position is the opening quote.
        await Assert.That(shapeErrors.Length).IsEqualTo(1);
        await Assert.That(shapeErrors[0].Location.StartLine).IsEqualTo(5);
        await Assert.That(shapeErrors[0].Location.StartColumn).IsEqualTo(12);
        await Assert.That(result.Workflow.Jobs.Count).IsEqualTo(2);
    }

    // Quoted scalars without escapes, plain scalars, and block scalars are found as before.
    [Test]
    public async Task Parse_ScalarsWithBackslashOrQuoteAsPlainText_AreUnchanged()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - name: 'C:\tmp'
                run: echo C:\tmp ''
              - name: ''
                run: |
                  echo "a\"b" \
                    'c''d'
              - name: "plain"
                run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        await AssertString(job.Steps[0].Name, "C:\\tmp", 6, 16);
        await AssertString(job.Steps[0].Exec.AsRun().Run, "echo C:\\tmp ''", 7, 14);
        await Assert.That(job.Steps[1].Exec.AsRun().Run.Range.StartLine).IsEqualTo(10);
        await Assert.That(job.Steps[1].Exec.AsRun().Run.Decode()).StartsWith("echo \"a\\\"b\" \\\n");
        await AssertString(job.Steps[2].Name, "plain", 12, 16);
        await AssertString(job.Steps[2].Exec.AsRun().Run, "echo ok", 13, 14);
    }

    private static async Task AssertString(StringRef actual, string expectedText, int expectedLine, int expectedColumn)
    {
        await Assert.That(actual.Decode()).IsEqualTo(expectedText);
        await Assert.That(actual.Range.StartLine).IsEqualTo(expectedLine);
        await Assert.That(actual.Range.StartColumn).IsEqualTo(expectedColumn);
    }
}
