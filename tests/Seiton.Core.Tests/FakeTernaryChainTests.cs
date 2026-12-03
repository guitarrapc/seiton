using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

/// <summary>
/// The rule looks at each operand of a chain of <c>||</c> and the operand after it. The grouping of the chain and its length
/// do not change the value, so they do not change the result.
/// </summary>
public sealed class FakeTernaryChainTests
{
    [Test]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(8)]
    [Arguments(9)]
    [Arguments(12)]
    [Arguments(20)]
    public async Task Check_AndOperandWithAnOperandAfterIt_IsReportedAtEachPosition(int operands)
    {
        var reported = new StringBuilder();
        for (var position = 0; position < operands; position++)
        {
            var chain = Enumerable.Range(0, operands).Select(i => $"inputs.v{i}").ToArray();
            chain[position] = "inputs.c && 'x'";
            reported.Append(IsReported(string.Join(" || ", chain)) ? 'R' : '.');
        }

        // The last operand has no operand after it.
        await Assert.That(reported.ToString()).IsEqualTo(new string('R', operands - 1) + ".");
    }

    [Test]
    [Arguments("inputs.c && 'x' || 'y'")]
    [Arguments("inputs.a || inputs.c && 'x' || 'y'")]
    [Arguments("(inputs.a || inputs.c && 'x') || 'y'")]
    [Arguments("inputs.a || (inputs.c && 'x' || 'y')")]
    [Arguments("inputs.a || (inputs.c && 'x') || 'y'")]
    [Arguments("inputs.a || inputs.c && 'x' || inputs.d && 'z'")]
    [Arguments("!(inputs.a || inputs.c && 'x' || 'y')")]
    [Arguments("contains(inputs.a || inputs.c && 'x' || 'y', 'x')")]
    [Arguments("inputs.a || !(inputs.c && 'x' || 'y')")]
    [Arguments("inputs.a || inputs.c && true || 'y'")]
    [Arguments("inputs.a || inputs.c && 'x' || false")]
    [Arguments("inputs.c && inputs.d && inputs.e && inputs.f && inputs.g && inputs.h && inputs.i && inputs.j && inputs.k && 'x' || 'y'")]
    [Arguments("inputs.c && true || github.ref == 'a' && 'y'")]
    [Arguments("inputs.c && (github.ref == 'a' || 'x') || false")]
    [Arguments("inputs.c && true || inputs.d && github.ref == 'a'")]
    [Arguments("inputs.c && (inputs.d || github.ref == 'a') || false")]
    public async Task Check_FakeTernary_IsReported(string expression)
    {
        await Assert.That(IsReported(expression)).IsTrue();
    }

    [Test]
    [Arguments("inputs.a || inputs.c && 'x'")]
    [Arguments("inputs.c && true || false")]
    [Arguments("inputs.a || inputs.c && true || false")]
    [Arguments("inputs.a || inputs.c && 'x' && true || false")]
    [Arguments("inputs.c && inputs.d && inputs.e && inputs.f && inputs.g && inputs.h && inputs.i && inputs.j && inputs.k && true || false")]
    [Arguments("(inputs.a || inputs.c) && 'x'")]
    [Arguments("inputs.a || inputs.b || inputs.c")]
    // A && or || of booleans is a boolean, so a and b are booleans here.
    [Arguments("github.event_name == 'push' && github.ref == 'refs/heads/main' || github.event_name == 'workflow_dispatch' && inputs.deploy == 'true'")]
    [Arguments("github.event_name == 'schedule' || github.event_name == 'push' && github.ref == 'refs/heads/main' || !cancelled() && inputs.deploy == 'true'")]
    [Arguments("inputs.c && (github.ref == 'a' || github.ref == 'b') || github.ref == 'c'")]
    public async Task Check_NoFakeTernary_IsNotReported(string expression)
    {
        await Assert.That(IsReported(expression)).IsFalse();
    }

    private static bool IsReported(string expression)
    {
        var yaml = $"on: push\njobs:\n  d:\n    runs-on: ubuntu-24.04\n    steps:\n      - if: ${{{{ {expression} }}}}\n        run: x\n";
        using var result = new LintEngine([new FakeTernaryRule()]).Check(Encoding.UTF8.GetBytes(yaml), ".github/workflows/a.yml");
        return result.Diagnostics.Any(x => x.RuleId == "fake-ternary");
    }
}
