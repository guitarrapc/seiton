using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Fixing;
using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    [Test]
    public async Task RuleRegression_UnsoundConditionRule_TableDriven()
    {
        // The rule checks the composite steps of action.yml only. GitHub trims the trailing line
        // breaks of if: in a workflow file (see RuleInterfaceTests.TrailingLineBreaks).
        var cases = new (string Name, string Style, string Value, string[] Expected)[]
        {
            ("ok-plain-fenced-expression", "plain", TrailingLineBreaksExpr, []),
            ("ok-strip-chomping-literal", "|-", TrailingLineBreaksExpr, []),
            ("ok-strip-chomping-folded", ">-", TrailingLineBreaksExpr, []),
            ("ok-no-expression", "|", "true", []),
            ("ng-literal-block-scalar-with-fenced-expr", "|", TrailingLineBreaksExpr, ["always truthy", "strip chomping"]),
            ("ng-folded-block-scalar-with-fenced-expr", ">", TrailingLineBreaksExpr, ["always truthy", "strip chomping"]),
        };

        foreach (var (name, style, value, expected) in cases)
        {
            var messages = LintTrailingLineBreaks(new UnsoundConditionRule(), "unsound-condition", TrailingLineBreaksCompositeIf(style, value), "action.yml");
            await Assert.That(messages).Count().IsEqualTo(expected.Length == 0 ? 0 : 1).Because(name);
            foreach (var e in expected)
            {
                await Assert.That(messages[0]).Contains(e).Because(name);
            }
        }
    }











    // A tag, an anchor or a header comment stands between the key and the content, so only a search that reads past
    // them puts the report and the fix on the indicator. A document with an anchor gets no fix.
    [Test]
    [Arguments("|", "|-")]
    [Arguments("| # note", "|- # note")]
    [Arguments("!!str |", "!!str |-")]
    [Arguments("&c |", null)]
    public async Task UnsoundConditionRule_BlockHeader_ReportsAndFixesAtIndicator(string header, string? fixedHeader)
    {
        var yaml = $"name: a\ndescription: a\nruns:\n  using: composite\n  steps:\n    - if: {header}\n        ${{{{ true }}}}\n      shell: bash\n      run: echo ok\n";
        var source = Encoding.UTF8.GetBytes(yaml);
        using var result = new LintEngine([new UnsoundConditionRule()]).Check(source, "action.yml");
        var diag = result.Diagnostics.Single(static d => d.RuleId == "unsound-condition");

        await Assert.That(diag.Location.StartLine).IsEqualTo(6);
        await Assert.That(diag.Fix is not null).IsEqualTo(fixedHeader is not null);
        if (fixedHeader is not null)
        {
            await Assert.That(Encoding.UTF8.GetString(FixEngine.Apply(source, diag.Fix!.Value.Edits))).Contains($"- if: {fixedHeader}\n");
        }
    }

    // The indicator is on the line below if:, so the report stays on the if: line and the fix edits the indicator line.
    [Test]
    [Arguments("\n        |", "\n        |-")]
    [Arguments(" # note\n        |", " # note\n        |-")]
    public async Task UnsoundConditionRule_IndicatorBelowIfKey_ReportsAtKeyAndFixesIndicator(string afterKey, string fixedAfterKey)
    {
        var yaml = $"name: a\ndescription: a\nruns:\n  using: composite\n  steps:\n    - if:{afterKey}\n        ${{{{ true }}}}\n      shell: bash\n      run: echo ok\n";
        var source = Encoding.UTF8.GetBytes(yaml);
        using var result = new LintEngine([new UnsoundConditionRule()]).Check(source, "action.yml");
        var diag = result.Diagnostics.Single(static d => d.RuleId == "unsound-condition");

        await Assert.That(diag.Location.StartLine).IsEqualTo(6);
        await Assert.That(diag.Fix is not null).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(FixEngine.Apply(source, diag.Fix!.Value.Edits))).Contains($"- if:{fixedAfterKey}\n");
    }

    [Test]
    public async Task UnsoundConditionRule_AutoFix_ReplacesLiteralIndicator()
    {
        var yaml = TrailingLineBreaksCompositeIf("|", "${{ true }}");
        var source = Encoding.UTF8.GetBytes(yaml);
        var engine = new LintEngine([new UnsoundConditionRule()]);
        using var result = engine.Check(source, "action.yml");
        var diag = result.Diagnostics.FirstOrDefault(d => d.RuleId == "unsound-condition");
        await Assert.That(diag.RuleId).IsEqualTo("unsound-condition");
        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedSource = FixEngine.Apply(source, diag.Fix!.Value.Edits);
        await Assert.That(Encoding.UTF8.GetString(fixedSource)).Contains("if: |-\n");
    }

    [Test]
    [Arguments("|+", "|-", TrailingLineBreaksExpr)]
    [Arguments(">2+", ">2-", TrailingLineBreaksExpr)]
    [Arguments("|+2", "|-2", TrailingLineBreaksExpr)]
    [Arguments("|+ # keep this |", "|- # keep this |", TrailingLineBreaksExpr)]
    [Arguments("|+", "|-", "${{ 'it''s }}' != '' }}")]
    public async Task UnsoundConditionRule_AutoFix_ReplacesKeepChomping(string indicator, string expected, string expression)
    {
        var source = Encoding.UTF8.GetBytes(TrailingLineBreaksCompositeIf(indicator, expression));
        var engine = new LintEngine([new UnsoundConditionRule()]);
        using var result = engine.Check(source, "action.yml");
        var diagnostic = result.Diagnostics.Single(d => d.RuleId == "unsound-condition");
        await Assert.That(diagnostic.Fix.HasValue).IsTrue();
        var fixedSource = FixEngine.Apply(source, diagnostic.Fix!.Value.Edits);

        await Assert.That(Encoding.UTF8.GetString(fixedSource)).Contains($"if: {expected}\n");
        using var relint = engine.Check(fixedSource, "action.yml");
        var otherMessages = result.Diagnostics.Where(d => d.RuleId != "unsound-condition").Select(d => d.Message).ToArray();
        await Assert.That(relint.Diagnostics.Select(d => d.Message).ToArray()).IsEquivalentTo(otherMessages);
    }

    [Test]
    [Arguments(TrailingLineBreaksExpr + " ")]
    [Arguments(TrailingLineBreaksExpr + "\n          ")]
    [Arguments(TrailingLineBreaksExpr + " and " + TrailingLineBreaksExpr)]
    public async Task UnsoundConditionRule_TextOutsideExpression_ReportsWithoutFix(string value)
    {
        var yaml = TrailingLineBreaksCompositeIf("|+", value);
        using var result = new LintEngine([new UnsoundConditionRule()]).Check(Encoding.UTF8.GetBytes(yaml), "action.yml");
        var diagnostic = result.Diagnostics.Single(d => d.RuleId == "unsound-condition");
        await Assert.That(diagnostic.Fix.HasValue).IsFalse();
    }
}
