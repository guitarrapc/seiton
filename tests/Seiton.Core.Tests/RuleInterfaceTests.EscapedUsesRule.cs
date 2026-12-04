using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    [Test]
    [Arguments("ok-plain", "actions/checkout@v4")]
    [Arguments("ok-single-quoted", "'actions/checkout@v4'")]
    [Arguments("ok-double-quoted", "\"actions/checkout@v4\"")]
    [Arguments("ok-double-quoted-local", "\"./.github/actions/a\"")]
    [Arguments("ok-double-quoted-docker", "\"docker://alpine:3\"")]
    [Arguments("ok-plain-backslash", "actions/cache@v\\x34")]
    [Arguments("ok-single-quoted-backslash", "'actions/cache@v\\x34'")]
    [Arguments("ok-literal-block", "|-\n          actions/checkout@v4")]
    [Arguments("ok-folded-block", ">-\n          actions/checkout@v4")]
    [Arguments("ok-flow-mapping", "{uses: \"actions/checkout@v4\"}")]
    public async Task RuleRegression_EscapedUsesRule_StepWithoutEscapes_NotReported(string name, string uses)
    {
        var yaml = uses.StartsWith('{')
            ? $"on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - {uses}\n"
            : $"on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - uses: {uses}\n";

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "escaped-uses.yml");

        await Assert.That(result.Diagnostics.Where(static x => x.RuleId == "escaped-uses")).IsEmpty().Because(name);
    }

    [Test]
    public async Task RuleRegression_EscapedUsesRule_EscapesOutsideUses_NotReported()
    {
        var yaml = """
            on: push
            env:
              A: "\x41"
            jobs:
              build:
                if: 'github.ref == ''refs/heads/main'''
                runs-on: ubuntu-latest
                steps:
                  - name: "n\x61me"
                    uses: actions/checkout@v4
                    with:
                      ref: "m\x61in"
                  - run: "echo \x41"
              reuse:
                uses: "o/r/.github/workflows/a.yml@v1"
                with:
                  a: "\x41"
            """;

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "escaped-uses.yml");

        await Assert.That(result.Diagnostics.Where(static x => x.RuleId == "escaped-uses")).IsEmpty();
    }

    [Test]
    public async Task RuleRegression_EscapedUsesRule_ActionMetadataWithoutEscapes_NotReported()
    {
        var yaml = "name: a\ndescription: a\nruns:\n  using: composite\n  steps:\n    - uses: \"actions/checkout@v4\"\n";

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "action.yml");

        await Assert.That(result.Diagnostics.Where(static x => x.RuleId == "escaped-uses")).IsEmpty();
    }

    [Test]
    [Arguments("\"\\x65vil-org/a@v1\"", "evil-org/a@v1")]
    [Arguments("\"actions/cache\\x40v4\"", "actions/cache@v4")]
    [Arguments("\"actions/cache@v\\u0034\"", "actions/cache@v4")]
    [Arguments("\"actions\\\\checkout@v4\"", "actions\\\\checkout@v4")]
    [Arguments("'a''b/c@v1'", "a\\x27b/c@v1")]
    [Arguments("\"actions/checkout\\\n          @v4\"", "actions/checkout@v4")]
    [Arguments("\"actions/checkout\n          @v4\"", "actions/checkout @v4")]
    [Arguments("\"./.github/actions/\\x61\"", "./.github/actions/a")]
    [Arguments("\"docker://alpine\\x3a3\"", "docker://alpine:3")]
    public async Task RuleRegression_EscapedUsesRule_StepWithEscapes_ReportedAsError(string uses, string value)
    {
        var yaml = $"on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - uses: {uses}\n";

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "escaped-uses.yml");
        var diagnostic = result.Diagnostics.Single(static x => x.RuleId == "escaped-uses");

        await Assert.That(diagnostic.Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(diagnostic.Message).IsEqualTo($"uses value is written with YAML escapes or line breaks; GitHub reads it as '{value}'");
        await Assert.That(diagnostic.Location.Start).IsEqualTo(yaml.IndexOf(uses[0], yaml.IndexOf("uses: ", StringComparison.Ordinal)) + 1);
        await Assert.That(diagnostic.Location.Length).IsEqualTo(Encoding.UTF8.GetByteCount(uses[1..^1]));
        if (uses.Contains('\n'))
        {
            await Assert.That(diagnostic.Location.EndLine).IsEqualTo(diagnostic.Location.StartLine + 1);
        }
    }

    [Test]
    public async Task RuleRegression_EscapedUsesRule_StepInFlowMapping_Reported()
    {
        var yaml = "on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - {uses: \"a\\x2fb@v1\", id: x}\n";

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "escaped-uses.yml");
        var diagnostic = result.Diagnostics.Single(static x => x.RuleId == "escaped-uses");

        await Assert.That(diagnostic.Message).EndsWith("GitHub reads it as 'a/b@v1'");
        await Assert.That(diagnostic.Location.Start).IsEqualTo(yaml.IndexOf('"') + 1);
    }

    [Test]
    public async Task RuleRegression_EscapedUsesRule_ReusableWorkflowCall_Reported()
    {
        var yaml = "on: push\njobs:\n  reuse:\n    uses: \"o/r/.github/workflows/a.yml@v\\x31\"\n";

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "escaped-uses.yml");
        var diagnostic = result.Diagnostics.Single(static x => x.RuleId == "escaped-uses");

        await Assert.That(diagnostic.Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(diagnostic.Message).IsEqualTo("jobs.'reuse'.uses value is written with YAML escapes or line breaks; GitHub reads it as 'o/r/.github/workflows/a.yml@v1'");
        await Assert.That(diagnostic.Location.Start).IsEqualTo(yaml.IndexOf('"') + 1);
    }

    [Test]
    public async Task RuleRegression_EscapedUsesRule_ActionMetadataStep_Reported()
    {
        var yaml = "name: a\ndescription: a\nruns:\n  using: composite\n  steps:\n    - uses: \"actions/c\\x61che@v4\"\n";

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "action.yml");
        var diagnostic = result.Diagnostics.Single(static x => x.RuleId == "escaped-uses");

        await Assert.That(diagnostic.Message).EndsWith("GitHub reads it as 'actions/cache@v4'");
        await Assert.That(diagnostic.Location.Start).IsEqualTo(yaml.IndexOf('"') + 1);
    }

    [Test]
    [Arguments("\"actions/checkout@v4\\e[2K\"", "actions/checkout@v4\\x1B[2K")]
    [Arguments("\"actions/checkout@v4\\t\"", "actions/checkout@v4\\x09")]
    [Arguments("\"actions/checkout@v4\\u202E\"", "actions/checkout@v4\\u202E")]
    [Arguments("\"actions/checkout@v4\\u2028\"", "actions/checkout@v4\\u2028")]
    [Arguments("\"actions/checkout@v4\\U000110BD\"", "actions/checkout@v4\\U000110BD")]
    [Arguments("\"actions/checkout@v4\\\\x09\"", "actions/checkout@v4\\\\x09")]
    [Arguments("\"actions/checkout@v\\u00E9\"", "actions/checkout@vé")]
    [Arguments("\"actions/checkout@v\\U0001F431\"", "actions/checkout@v🐱")]
    public async Task RuleRegression_EscapedUsesRule_ValuePreview_PreservesPrintableTextAndEscapesSpecialCharacters(string uses, string shown)
    {
        var yaml = $"on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - uses: {uses}\n";

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "escaped-uses.yml");
        var diagnostic = result.Diagnostics.Single(static x => x.RuleId == "escaped-uses");

        await Assert.That(diagnostic.Message).EndsWith($"GitHub reads it as '{shown}'");
    }

    [Test]
    [Arguments(128, "", "", false)]
    [Arguments(128, "b", "", true)]
    [Arguments(127, "\\U0001F431", "", true)]
    [Arguments(126, "\\U0001F431", "🐱", false)]
    [Arguments(127, "\\t", "", true)]
    public async Task RuleRegression_EscapedUsesRule_ValuePreview_FitsWholeCharacters(int prefixLength, string suffix, string shownSuffix, bool truncated)
    {
        const string decodedPrefix = "actions/checkout@v4";
        var padding = new string('a', prefixLength - decodedPrefix.Length);
        var yaml = $"on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - uses: \"actions/checkout@v\\x34{padding}{suffix}\"\n";

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "escaped-uses.yml");
        var diagnostic = result.Diagnostics.Single(static x => x.RuleId == "escaped-uses");

        var marker = truncated ? " (truncated)" : "";
        await Assert.That(diagnostic.Message).EndsWith($"GitHub reads it as '{decodedPrefix}{padding}{shownSuffix}'{marker}");
    }

    [Test]
    public async Task RuleRegression_EscapedUsesRule_LongJobId_ShowsOnlyAPrefix()
    {
        var id = new string('a', 256);
        var yaml = $"on: push\njobs:\n  {id}:\n    uses: \"o/r/.github/workflows/a.yml@v\\x31\"\n";

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "escaped-uses.yml");
        var diagnostic = result.Diagnostics.Single(static x => x.RuleId == "escaped-uses");

        await Assert.That(diagnostic.Message).StartsWith($"jobs.'{id[..128]}' (truncated).uses ");
    }
}
