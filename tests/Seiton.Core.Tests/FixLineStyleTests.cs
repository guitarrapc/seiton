using System.Text;
using Seiton.Core.Linting;

namespace Seiton.Core.Tests;

public sealed class FixLineStyleTests
{
    private const string Document = """
        on:
            issues:
        jobs:
            build:
                runs-on: ubuntu-24.04
                steps:
                    - uses: actions/checkout@v4
                    - uses: actions/checkout@v4
                      with:
                          ref: main
                    - run: echo "${{ github.event.issue.title }}"
                    - env:
                          A: b
                      run: echo "${{ github.event.issue.title }}"
        """;

    [Test]
    [Arguments("\n")]
    [Arguments("\r\n")]
    public async Task Check_FixThatInsertsLines_UsesLineEndingAndIndentationOfTheDocument(string lineEnding)
    {
        var yaml = (Document + "\n").ReplaceLineEndings(lineEnding);
        var config = new LintConfig { Fix = new FixConfig { Enabled = true, Defaults = new FixDefaultsConfig { JobTimeoutMinutes = 30 } } };
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "wf.yml", config);

        var inserted = new List<string>();
        foreach (var diagnostic in result.CopyDiagnostics())
        {
            foreach (var edit in diagnostic.Fix?.Edits ?? [])
            {
                if (edit.Length == 0)
                {
                    inserted.Add($"{yaml.AsSpan(0, edit.Offset).Count('\n')} {diagnostic.RuleId}: {edit.NewText.Replace("\r\n", "|").Replace("\n", lineEnding == "\n" ? "|" : "(LF)")}");
                }
            }
        }

        await Assert.That(inserted).IsEquivalentTo(
        [
            "5 job-permissions-required:         permissions:|            contents: read|",
            "5 job-timeout-minutes-required:         timeout-minutes: 30|",
            "7 checkout-persist-credentials:               with:|                  persist-credentials: false|",
            "9 checkout-persist-credentials:                   persist-credentials: false|",
            "11 template-injection:               env:|                  GITHUB_EVENT_ISSUE_TITLE: ${{ github.event.issue.title }}|",
            "13 template-injection:                   GITHUB_EVENT_ISSUE_TITLE: ${{ github.event.issue.title }}|",
        ]);
    }
}
