using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    // A `uses:` is reported when its YAML value is not its source text. Seiton does not decode it, so the other rules
    // read the text as written. Text that only looks like an escape is not an escape.
    [Test]
    [Arguments("ok-plain", "actions/checkout@v4")]
    [Arguments("ok-single-quoted", "'actions/checkout@v4'")]
    [Arguments("ok-double-quoted", "\"actions/checkout@v4\"")]
    [Arguments("ok-double-quoted-local", "\"./.github/actions/a\"")]
    [Arguments("ok-double-quoted-docker", "\"docker://alpine:3\"")]
    [Arguments("ok-plain-backslash", "actions/cache@v\\x34")]          // a plain scalar has no escapes
    [Arguments("ok-single-quoted-backslash", "'actions/cache@v\\x34'")] // a single-quoted scalar has no backslash escapes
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

    // The message names the YAML value, which GitHub runs.
    [Test]
    [Arguments("\"\\x65vil-org/a@v1\"", "evil-org/a@v1")]                     // \xHH in the owner
    [Arguments("\"actions/cache\\x40v4\"", "actions/cache@v4")]              // the separator
    [Arguments("\"actions/cache@v\\u0034\"", "actions/cache@v4")]            // \uHHHH
    [Arguments("\"actions\\\\checkout@v4\"", "actions\\checkout@v4")]       // a single-character escape
    [Arguments("'a''b/c@v1'", "a'b/c@v1")]                                   // '' in a single-quoted scalar
    [Arguments("\"actions/checkout\\\n          @v4\"", "actions/checkout@v4")] // an escaped line break joins the lines
    [Arguments("\"actions/checkout\n          @v4\"", "actions/checkout @v4")] // a line break is a space
    [Arguments("\"./.github/actions/\\x61\"", "./.github/actions/a")]       // a local action
    [Arguments("\"docker://alpine\\x3a3\"", "docker://alpine:3")]           // a container image
    public async Task RuleRegression_EscapedUsesRule_StepWithEscapes_ReportedAsError(string uses, string value)
    {
        var yaml = $"on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - uses: {uses}\n";

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "escaped-uses.yml");
        var diagnostic = result.Diagnostics.Single(static x => x.RuleId == "escaped-uses");

        await Assert.That(diagnostic.Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(diagnostic.Message).IsEqualTo($"uses value is written with YAML escapes or line breaks; GitHub reads it as '{value}'");
        await Assert.That(diagnostic.Location.Start).IsEqualTo(yaml.IndexOf(uses[0], yaml.IndexOf("uses: ", StringComparison.Ordinal)) + 1);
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

    // A control character of the value would act on the terminal that shows the message, so it is written as an escape.
    [Test]
    [Arguments("\"actions/checkout@v4\\e[2K\"", "actions/checkout@v4\\x1B[2K")]
    [Arguments("\"actions/checkout@v4\\t\"", "actions/checkout@v4\\x09")]
    [Arguments("\"actions/checkout@v4\\u202E\"", "actions/checkout@v4\\u202E")] // a bidirectional override
    [Arguments("\"actions/checkout@v4\\u2028\"", "actions/checkout@v4\\u2028")] // a line separator
    [Arguments("\"actions/checkout@v\\u00E9\"", "actions/checkout@vé")]          // a printable character stays
    public async Task RuleRegression_EscapedUsesRule_ControlCharacterInValue_IsWrittenAsEscape(string uses, string shown)
    {
        var yaml = $"on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - uses: {uses}\n";

        using var result = new LintEngine([new EscapedUsesRule()]).Check(Encoding.UTF8.GetBytes(yaml), "escaped-uses.yml");
        var diagnostic = result.Diagnostics.Single(static x => x.RuleId == "escaped-uses");

        await Assert.That(diagnostic.Message).EndsWith($"GitHub reads it as '{shown}'");
    }
}
