using System.Text;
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

    // Nothing follows the last scalar of a document, so the search for the decoded bytes finds
    // nothing and has no later text to land on.
    [Test]
    [Arguments("'echo ''hi'' x'", "\n")]
    [Arguments("'echo ''hi'' x'", "")]
    [Arguments("\"echo \\\"hi\\\" x\"", "\n")]
    [Arguments("\"echo \\\"hi\\\" x\"", "")]
    public async Task Parse_QuotedScalarWithEscapes_AsLastScalarOfDocument_IsLocatedAtItsSourceText(string scalar, string documentEnd)
    {
        var yaml = "on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - run: " + scalar + documentEnd;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        await Assert.That(result.Diagnostics).IsEmpty();
        await AssertString(job.Steps[0].Exec.AsRun().Run, scalar[1..^1], 6, 15);
    }

    // `Value` stays the source text. `UnescapedValue` is the YAML value, for code that interprets
    // the content (parser spec §2.6).
    [Test]
    [Arguments('\'', "echo ''hi'' x", "echo 'hi' x")]
    [Arguments('"', "echo \\\"hi\\\" x", "echo \"hi\" x")]
    [Arguments('"', "a\\u3042b", "aあb")]
    [Arguments('"', "a\\x41\\tb", "aA\tb")]
    public async Task Parse_QuotedScalarWithEscapes_UnescapedValueIsTheYamlValue(char quote, string sourceText, string yamlValue)
    {
        using var result = ParseWorkflow(EscapedRunWorkflow(quote, sourceText));
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);
        var run = job.Steps[0].Exec.AsRun().Run;

        await Assert.That(run.Decode()).IsEqualTo(sourceText);
        await Assert.That(Encoding.UTF8.GetString(run.UnescapedValue)).IsEqualTo(yamlValue);
    }

    // The three parse paths for a value: a condition, a plain string, and a string checked for
    // embedded expressions.
    [Test]
    public async Task Parse_QuotedScalarWithEscapes_UnescapedValueIsKeptForEachValueKind()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            if: 'github.ref == ''refs/heads/main'''
            steps:
              - name: 'it''s'
                if: 'github.ref == ''a'''
                uses: actions/checkout@v4
                with:
                  ref: '${{ format(''{0}'', github.ref) }}'
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);
        var step = job.Steps[0];
        step.Exec.AsAction().Inputs.TryGetValue("ref"u8, out var input);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Encoding.UTF8.GetString(job.If.UnescapedValue)).IsEqualTo("github.ref == 'refs/heads/main'");
        await Assert.That(Encoding.UTF8.GetString(step.Name.UnescapedValue)).IsEqualTo("it's");
        await Assert.That(Encoding.UTF8.GetString(step.If.UnescapedValue)).IsEqualTo("github.ref == 'a'");
        await Assert.That(Encoding.UTF8.GetString(input.UnescapedValue)).IsEqualTo("${{ format('{0}', github.ref) }}");
        await Assert.That(input.Decode()).IsEqualTo("${{ format(''{0}'', github.ref) }}");
    }

    // For every other scalar the two views are the same bytes: plain scalars, quoted scalars
    // without escapes, quoted scalars whose slice is already the value, and block scalars.
    [Test]
    public async Task Parse_ScalarsWithoutEscapes_UnescapedValueIsValue()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - name: plain
                run: echo ok
              - name: 'quoted'
                run: "feature\\"
              - name: third
                run: |
                  echo "a\"b"
                  echo 'c''d'
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        for (var i = 0; i < job.Steps.Count; i++)
        {
            var name = job.Steps[i].Name;
            var run = job.Steps[i].Exec.AsRun().Run;
            await Assert.That(name.UnescapedValue.SequenceEqual(name.Value)).IsTrue();
            await Assert.That(run.UnescapedValue.SequenceEqual(run.Value)).IsTrue();
            await Assert.That(name.SourceIndexOf(2)).IsEqualTo(2);
            await Assert.That(run.SourceIndexOf(3)).IsEqualTo(3);
        }
    }

    // An index in the YAML value maps back to the index in the source text where that byte is
    // written. An index inside the bytes of one escape maps to the start of the escape.
    [Test]
    //                      source text           value index -> source index
    [Arguments('\'', "echo ''hi'' x", new[] { 0, 5, 6, 8, 9, 11 }, new[] { 0, 5, 7, 9, 11, 13 })]
    [Arguments('"', "echo \\\"hi\\\" x", new[] { 0, 5, 6, 8, 9, 11 }, new[] { 0, 5, 7, 9, 11, 13 })]
    [Arguments('"', "a\\u3042b", new[] { 0, 1, 2, 3, 4, 5 }, new[] { 0, 1, 1, 1, 7, 8 })]
    public async Task Parse_QuotedScalarWithEscapes_SourceIndexOfMapsValueIndexToSourceText(char quote, string sourceText, int[] valueIndexes, int[] sourceIndexes)
    {
        using var result = ParseWorkflow(EscapedRunWorkflow(quote, sourceText));
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);
        var run = job.Steps[0].Exec.AsRun().Run;

        for (var i = 0; i < valueIndexes.Length; i++)
        {
            await Assert.That(run.SourceIndexOf(valueIndexes[i])).IsEqualTo(sourceIndexes[i]);
        }
    }

    // A line break inside a quoted scalar folds to one space. The space maps to the white space
    // that holds the break.
    [Test]
    public async Task Parse_MultiLineQuotedScalarWithEscapes_SourceIndexOfFollowsTheFold()
    {
        var sourceText = "echo ''a''\n          b";
        using var result = ParseWorkflow(EscapedRunWorkflow('\'', sourceText));
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);
        var run = job.Steps[0].Exec.AsRun().Run;

        await Assert.That(Encoding.UTF8.GetString(run.UnescapedValue)).IsEqualTo("echo 'a' b");
        await Assert.That(run.SourceIndexOf(8)).IsEqualTo(sourceText.IndexOf('\n'));
        await Assert.That(run.SourceIndexOf(9)).IsEqualTo(sourceText.IndexOf('b'));
    }

    // An expression error inside an escaped scalar is reported where the text is written. The
    // plain spelling of the same value gives the expected messages and, through the escapes that
    // are written before each error, the expected columns.
    [Test]
    [Arguments("run", "echo ${{ format('{0}', ) }}", '\'', "echo ${{ format(''{0}'', ) }}")]
    [Arguments("run", "echo \"hi\" ${{ 1 + }}", '"', "echo \\\"hi\\\" ${{ 1 + }}")]
    [Arguments("run", "${{ foo( }} 'a'", '\'', "${{ foo( }} ''a''")]   // the escape is after the error
    [Arguments("if", "github.ref == 'a' &&", '\'', "github.ref == ''a'' &&")]
    [Arguments("timeout-minutes", "${{ format('{0}', ) }}", '\'', "${{ format(''{0}'', ) }}")]
    public async Task Parse_QuotedScalarWithEscapes_ExpressionErrorIsReportedAtItsSourcePosition(string key, string plainValue, char quote, string sourceText)
    {
        static string Workflow(string key, string scalar) => $$"""
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - name: first
                    {{key}}: {{scalar}}
                    {{(key == "run" ? "shell: bash" : "run: echo first")}}
                  - name: second
                    run: echo ok
            """;

        // Index in the plain value -> index in the escaped source text. `''` and `\"` are two bytes.
        var sourceIndex = new int[plainValue.Length + 1];
        var s = 0;
        for (var p = 0; p < plainValue.Length; p++)
        {
            sourceIndex[p] = s;
            s += sourceText[s] != plainValue[p] || (quote == '\'' && plainValue[p] == '\'') ? 2 : 1;
        }

        sourceIndex[^1] = s;

        using var plain = ParseWorkflow(Workflow(key, plainValue));
        using var escaped = ParseWorkflow(Workflow(key, quote + sourceText + quote));
        var plainDiagnostics = plain.Diagnostics.ToArray();
        var escapedDiagnostics = escaped.Diagnostics.ToArray();

        // The value starts after `key: `, and one column later behind the opening quote.
        var plainStart = 9 + key.Length + 2;
        await Assert.That(plainDiagnostics.Length).IsGreaterThan(0);
        await Assert.That(escapedDiagnostics.Length).IsEqualTo(plainDiagnostics.Length);
        for (var i = 0; i < plainDiagnostics.Length; i++)
        {
            var expectedColumn = plainStart + 1 + sourceIndex[plainDiagnostics[i].Location.StartColumn - plainStart];
            await Assert.That(escapedDiagnostics[i].Message).IsEqualTo(plainDiagnostics[i].Message);
            await Assert.That(escapedDiagnostics[i].Location.StartLine).IsEqualTo(7);
            await Assert.That(escapedDiagnostics[i].Location.StartColumn).IsEqualTo(expectedColumn);
        }
    }

    // A field that takes a number or an expression reads its scalar twice. The second read must
    // find the same text.
    [Test]
    [Arguments("timeout-minutes: '${{ fromJSON(''10'') }}'")]
    [Arguments("continue-on-error: '${{ github.ref == ''refs/heads/main'' }}'")]
    public async Task Parse_QuotedScalarWithEscapes_InNumberOrBoolField_IsAnExpression(string field)
    {
        var yaml = $$"""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - name: first
                {{field}}
                run: echo first
              - name: second
                run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        await Assert.That(result.Diagnostics).IsEmpty();
        await AssertString(job.Steps[0].Exec.AsRun().Run, "echo first", 8, 14);
        await AssertString(job.Steps[1].Name, "second", 9, 15);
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

    // A node that the parser skips still moves the search position. Otherwise the scalar after it
    // is searched from before the skipped node, and may be found inside it.
    [Test]
    [Arguments("author: \"\\x41\"", "name: A")]      // the skipped value decodes to the next value
    [Arguments("author: 'A''s'", "name: A's")]
    [Arguments("author: A", "name: A")]               // the same without escapes
    [Arguments("author: [x, \"\\x41\"]", "name: A")]  // a skipped sequence
    public async Task Parse_ScalarAfterSkippedNode_IsNotLocatedInsideTheSkippedNode(string skippedLine, string nameLine)
    {
        var yaml = skippedLine + "\n" + nameLine + "\ndescription: text\nruns:\n  using: composite\n  steps:\n    - run: echo ok\n      shell: bash\n";

        using var result = ParseWorkflow(yaml, "action.yml");

        await AssertString(result.ActionMetadata.Name, nameLine["name: ".Length..], 2, 7);
        await AssertString(result.ActionMetadata.Description, "text", 3, 14);
    }

    // The parser matches a known key by its value and does not read its slice. The key still moves
    // the search position. Otherwise its value is searched from before the key, and a value whose
    // text occurs in the key (`shell: sh`) or in an earlier key is found there.
    [Test]
    public async Task Parse_ValueWhoseTextOccursInAKey_IsLocatedAtTheValue()
    {
        var yaml = """
        name: n
        on: push
        jobs:
          j:
            name: n
            runs-on: o
            steps:
              - name: n
                shell: sh
                run: r
              - uses: s
                with:
                  path: path
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("j"u8, out var job);
        var step = job.Steps[0];
        job.Steps[1].Exec.AsAction().Inputs.TryGetValue("path"u8, out var path);

        await AssertString(result.Workflow.Name, "n", 1, 7);
        await AssertString(job.Name, "n", 5, 11);
        await AssertString(job.RunsOn.Labels[0], "o", 6, 14);
        await AssertString(step.Name, "n", 8, 15);
        await AssertString(step.Exec.AsRun().Shell, "sh", 9, 16);
        await AssertString(step.Exec.AsRun().Run, "r", 10, 14);
        await AssertString(job.Steps[1].Exec.AsAction().Uses, "s", 11, 15);
        await AssertString(path, "path", 13, 17);
    }

    [Test]
    public async Task Parse_ActionMetadataValueWhoseTextOccursInAKey_IsLocatedAtTheValue()
    {
        var yaml = "name: n\ndescription: d\nruns:\n  using: composite\n  steps:\n    - run: r\n      shell: sh\n";

        using var result = ParseWorkflow(yaml, "action.yml");

        await AssertString(result.ActionMetadata.Name, "n", 1, 7);
        await AssertString(result.ActionMetadata.Description, "d", 2, 14);
    }

    // The parser may ask for the quoting and the slice of one scalar in any order, and more than
    // once. Each answer is the same.
    [Test]
    public async Task Parse_QuotedScalarWithEscapes_ReadTwice_KeepsItsTextAndQuoting()
    {
        var yaml = """
        on: push
        jobs:
          "\x62uild":
            runs-on: ubuntu-latest
            steps:
              - name: first
                continue-on-error: "${{ \x66alse }}"
                run: echo first
              - name: second
                run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("\\x62uild"u8, out var job);

        await Assert.That(result.Diagnostics.Where(d => d.Message.Contains("must be bool"))).IsEmpty();
        await Assert.That(job.HasValue).IsTrue();
        await Assert.That(job.Id.Quoted).IsTrue();
        await AssertString(job.Steps[0].Exec.AsRun().Run, "echo first", 8, 14);
        await AssertString(job.Steps[1].Name, "second", 9, 15);
    }

    // `#` inside a quoted scalar is not a comment, so a quote that follows it on the same line
    // can still open a scalar.
    [Test]
    public async Task Parse_QuotedScalarWithEscapes_AfterHashInQuotedScalarOnTheSameLine_IsLocated()
    {
        var yaml = """
        on: push
        jobs:
          build: { name: "a # b", runs-on: "\x75buntu-latest", steps: [{ run: echo ok }] }
          other: { name: 'c # d', runs-on: 'it''s', steps: [{ run: echo ok }] }
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var build);
        result.Workflow.Jobs.TryGetValue("other"u8, out var other);

        await AssertString(build.RunsOn.Labels[0], "\\x75buntu-latest", 3, 37);
        await AssertString(build.Steps[0].Exec.AsRun().Run, "echo ok", 3, 71);
        await AssertString(other.RunsOn.Labels[0], "it''s", 4, 37);
        await AssertString(other.Steps[0].Exec.AsRun().Run, "echo ok", 4, 60);
    }

    // After `\` at the end of a line, each empty line is one line feed in the value.
    [Test]
    [Arguments("\"echo a\\\n\n          b\"")]
    [Arguments("\"echo a\\\n\n\n          b\"")]
    [Arguments("\"echo \\\"a\\\"\\\n\n          b\"")]
    public async Task Parse_MultiLineQuotedScalar_EmptyLineAfterEscapedLineBreak_KeepsFollowingScalarsInPlace(string scalar)
    {
        var yaml = "on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - name: first\n        run: " + scalar + "\n      - name: second\n        run: echo ok\n";

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);
        var run = job.Steps[0].Exec.AsRun().Run;
        var lines = scalar.Count(c => c == '\n');

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(run.Decode()).IsEqualTo(scalar[1..^1]);
        await Assert.That(run.Range.StartLine).IsEqualTo(7);
        await Assert.That(run.Range.StartColumn).IsEqualTo(15);
        await AssertString(job.Steps[1].Name, "second", 8 + lines, 15);
        await AssertString(job.Steps[1].Exec.AsRun().Run, "echo ok", 9 + lines, 14);
    }

    // The range of a string node covers its source text. The decoded value of an escaped scalar
    // is shorter, and a range of that length would stop inside the scalar.
    [Test]
    public async Task Parse_QuotedScalarWithEscapes_RangeCoversTheSourceText()
    {
        var yaml = """
        on: push
        cache-mode: "\x77rite"
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - name: 'it''s'
                run: "echo \"hi\""
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);
        var cacheMode = result.Workflow.CacheMode;
        var name = job.Steps[0].Name;
        var run = job.Steps[0].Exec.AsRun().Run;

        // `\x77rite` is columns 14 to 21.
        await Assert.That(cacheMode.Range.StartColumn).IsEqualTo(14);
        await Assert.That(cacheMode.Range.Length).IsEqualTo(8);
        await Assert.That(cacheMode.Range.EndColumn).IsEqualTo(21);
        await Assert.That(name.Range.Length).IsEqualTo("it''s".Length);
        await Assert.That(name.Range.EndColumn).IsEqualTo(name.Range.StartColumn + "it''s".Length - 1);
        await Assert.That(run.Range.Length).IsEqualTo("echo \\\"hi\\\"".Length);
        await Assert.That(run.Range.EndColumn).IsEqualTo(run.Range.StartColumn + "echo \\\"hi\\\"".Length - 1);
    }

    // The decoded value `\` is found inside its own source text `\\`. The position of the scalar
    // is still its opening quote, as for every other quoted scalar.
    [Test]
    [Arguments("\"\\\\\"")]        // "\\"
    [Arguments("\"a\\\\\"")]       // "a\\"
    [Arguments("''''")]            // '''' is the value '
    [Arguments("\"abc\"")]         // no escape
    public async Task Parse_QuotedScalar_ShapeErrorIsReportedAtTheOpeningQuote(string scalar)
    {
        var yaml = "on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps: " + scalar + "\n  other:\n    runs-on: ubuntu-latest\n    steps:\n      - run: echo ok\n";

        using var result = ParseWorkflow(yaml);
        var shapeErrors = result.Diagnostics.Where(d => d.Message.Contains("must be sequence node")).ToArray();

        await Assert.That(shapeErrors.Length).IsEqualTo(1);
        await Assert.That(shapeErrors[0].Location.StartLine).IsEqualTo(5);
        await Assert.That(shapeErrors[0].Location.StartColumn).IsEqualTo(12);
    }

    // Every string node of a value gives its YAML value, also a value that the parser checks
    // against a closed set before it stores the node.
    [Test]
    public async Task Parse_QuotedScalarWithEscapes_InClosedSetValue_KeepsTheUnescapedValue()
    {
        var yaml = """
        on:
          issues:
            types: "\x6fpened"
          pull_request:
            types: ["\x6fpened", 'closed']
        cache-mode: "\x77rite"
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        var issueTypes = result.Workflow.On[0].AsWebhook().Types;
        var pullRequestTypes = result.Workflow.On[1].AsWebhook().Types;
        var cacheMode = result.Workflow.CacheMode;

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(cacheMode.HasEscapes).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(cacheMode.UnescapedValue)).IsEqualTo("write");
        await Assert.That(cacheMode.Decode()).IsEqualTo("\\x77rite");
        await Assert.That(issueTypes[0].HasEscapes).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(issueTypes[0].UnescapedValue)).IsEqualTo("opened");
        await Assert.That(pullRequestTypes[0].HasEscapes).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(pullRequestTypes[0].UnescapedValue)).IsEqualTo("opened");
        await Assert.That(pullRequestTypes[1].HasEscapes).IsFalse();
        await Assert.That(Encoding.UTF8.GetString(pullRequestTypes[1].UnescapedValue)).IsEqualTo("closed");
    }

    // A quoted scalar can continue on the next line. Its range ends where its source text ends:
    // on the last line, at the column of the last byte.
    [Test]
    [Arguments("\"github.ref == 'a' &&\n          github.actor == 'b'\"")]
    [Arguments("'github.ref == ''a'' &&\n          github.actor == ''b'''")]
    [Arguments("\"github.ref == 'a' &&\n\n          github.actor == 'b'\"")]
    public async Task Parse_MultiLineQuotedScalar_RangeEndsOnItsLastLine(string scalar)
    {
        var yaml = "on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - if: " + scalar + "\n        run: echo ok\n";

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);
        var range = job.Steps[0].If.Range;
        var sourceText = scalar[1..^1];
        var lastLine = sourceText[(sourceText.LastIndexOf('\n') + 1)..];

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(range.StartLine).IsEqualTo(6);
        await Assert.That(range.StartColumn).IsEqualTo(14);
        await Assert.That(range.Length).IsEqualTo(sourceText.Length);
        await Assert.That(range.EndLine).IsEqualTo(6 + sourceText.Count(c => c == '\n'));
        await Assert.That(range.EndColumn).IsEqualTo(lastLine.Length);
    }

    private static async Task AssertString(StringRef actual, string expectedText, int expectedLine, int expectedColumn)
    {
        await Assert.That(actual.Decode()).IsEqualTo(expectedText);
        await Assert.That(actual.Range.StartLine).IsEqualTo(expectedLine);
        await Assert.That(actual.Range.StartColumn).IsEqualTo(expectedColumn);
    }
}
