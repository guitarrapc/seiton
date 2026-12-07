using System.Text;
using Seiton.Core.Linting;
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











    [Test]
    public async Task UnsoundConditionRule_AutoFix_ReplacesLiteralIndicator()
    {
        var yaml = TrailingLineBreaksCompositeIf("|", "${{ true }}");
        var engine = new LintEngine([new UnsoundConditionRule()]);
        using var result = engine.Check(Encoding.UTF8.GetBytes(yaml), "action.yml");
        var diag = result.Diagnostics.FirstOrDefault(d => d.RuleId == "unsound-condition");
        await Assert.That(diag.RuleId).IsEqualTo("unsound-condition");
        await Assert.That(diag.Fix is not null).IsTrue();
        await Assert.That(diag.Fix!.Value.Edits[0].NewText).IsEqualTo("|-");
    }
}
