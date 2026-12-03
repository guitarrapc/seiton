using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

/// <summary>
/// The parser and the rules walk an expression recursively, so a deep expression can overflow the stack, which ends the process.
/// GitHub rejects an expression that is deeper than 50, and counts a chain of <c>&amp;&amp;</c> or <c>||</c> as one level.
/// </summary>
public sealed class ExpressionDepthTests
{
    private const string GitHubDepth = "exceeded max expression depth 50";
    private const string TooDeep = "expression is nested too deeply to check";

    // A leaf is one level, and each operator, access, call, or '!' around it adds one.
    [Test]
    [Arguments("member", 49)]
    [Arguments("index", 49)]
    [Arguments("not", 49)]
    [Arguments("call", 49)]
    [Arguments("call without arguments", 49)]
    [Arguments("equal", 49)]
    [Arguments("and in or", 49)]
    [Arguments("17th argument", 48)]
    public async Task Parse_DepthOf50_IsAccepted(string kind, int levels)
    {
        await Assert.That(DepthErrors(Expression(kind, levels))).IsEmpty();
    }

    [Test]
    [Arguments("member", 50)]
    [Arguments("index", 50)]
    [Arguments("not", 50)]
    [Arguments("call", 50)]
    [Arguments("call without arguments", 50)]
    [Arguments("equal", 50)]
    [Arguments("and in or", 50)]
    [Arguments("17th argument", 49)]
    public async Task Parse_DepthOf51_IsAnError(string kind, int levels)
    {
        await Assert.That(DepthErrors(Expression(kind, levels))).IsEquivalentTo([GitHubDepth]);
    }

    // GitHub has no node for a pair of parentheses, and joins a chain of the same operator into one node.
    [Test]
    [Arguments("parentheses", 99)]
    [Arguments("parentheses", 100)]
    [Arguments("or", 6999)]
    [Arguments("and", 6999)]
    [Arguments("or of ands", 1000)]
    public async Task Parse_LevelsThatGitHubDoesNotCount_AreAccepted(string kind, int levels)
    {
        await Assert.That(DepthErrors(Expression(kind, levels))).IsEmpty();
    }

    // A chain of || is one level for GitHub and a shallow tree for the parser, so a long one has no depth error.
    [Test]
    [Arguments("parentheses", 600, TooDeep)]
    [Arguments("not", 100000, TooDeep)]
    [Arguments("member", 100000, GitHubDepth)]
    [Arguments("index", 2000, GitHubDepth)]
    [Arguments("call", 2000, TooDeep)]
    [Arguments("chain of calls", 100000, TooDeep)]
    [Arguments("equal", 100000, GitHubDepth)]
    [Arguments("or", 100000, null)]
    [Arguments("unclosed", 3000, TooDeep)]
    public async Task Check_DeepExpression_DoesNotOverflowTheStack(string kind, int levels, string? expected)
    {
        var expression = Expression(kind, levels);
        var errors = OnSmallStack(() =>
        {
            using var result = new LintEngine().Check(Workflow(expression), ".github/workflows/a.yml");
            return result.Diagnostics.Select(x => x.Message).ToArray();
        });

        var depthErrors = errors.Where(x => x.EndsWith(GitHubDepth, StringComparison.Ordinal) || x.EndsWith(TooDeep, StringComparison.Ordinal));
        await Assert.That(depthErrors.Select(x => x[(x.LastIndexOf(": ", StringComparison.Ordinal) + 2)..]).Distinct()).IsEquivalentTo(expected is null ? Array.Empty<string>() : [expected]);
    }

    // A level is a chain of 8 + 2^k operands, with the level below as the first operand of its balanced part. That operand
    // is 1 + k nodes below the top. 40 levels with k = 9 and 9 levels with k = 10 around a leaf are 500 deep, and one more
    // level with k = 10 is 501 deep. GitHub counts 50 for both.
    [Test]
    [Arguments(9, false)]
    [Arguments(10, true)]
    public async Task Parse_TreeAtTheLimit_IsAnErrorOnlyOverIt(int levelsWithLargerChains, bool isError)
    {
        var expression = "x";
        for (var level = 0; level < 49; level++)
        {
            var op = level % 2 == 0 ? "&&" : "||";
            var chain = Enumerable.Repeat("1", 8 + (1 << (level < levelsWithLargerChains ? 10 : 9))).ToArray();
            chain[8] = "(" + expression + ")";
            expression = string.Join(op, chain);
        }

        await Assert.That(DepthErrors(expression)).IsEquivalentTo(isError ? [TooDeep] : Array.Empty<string>());
    }

    // The same operand is wrong once in the part of a chain with one node for each operator, and once in its balanced part.
    [Test]
    public async Task Parse_MissingOperand_IsReportedBehindItInEachPartOfAChain()
    {
        var places = new List<int>();
        foreach (var operands in (int[])[5, 12])
        {
            var chain = Enumerable.Repeat("a", operands).ToArray();
            chain[^2] = "\"s\"";
            var expression = string.Join(" || ", chain);
            var error = ExpressionParser.Parse(Encoding.UTF8.GetBytes(expression)).Diagnostics.Single(x => x.Message.StartsWith("operator", StringComparison.Ordinal));
            places.Add(error.Location.Start - expression.IndexOf('"', StringComparison.Ordinal));
        }

        await Assert.That(places[1]).IsEqualTo(places[0]);
    }

    // 49 levels of chains around a leaf are 50 levels, the deepest that GitHub accepts, and 140 operands of 3 characters
    // fill its 21,000 characters.
    // The first 8 operands of a chain have one node for each operator, and the rest is a balanced tree. Its first leaf is
    // the deepest.
    [Test]
    [Arguments(8, 0)]
    [Arguments(140, 0)]
    [Arguments(140, 8)]
    [Arguments(140, 139)]
    public async Task Check_DeepestExpressionThatGitHubAccepts_IsChecked(int operands, int nested)
    {
        var expression = "x";
        for (var level = 0; level < 49; level++)
        {
            var op = level % 2 == 0 ? "&&" : "||";
            var chain = Enumerable.Repeat("1", operands).ToArray();
            chain[nested] = "(" + expression + ")";
            expression = string.Join(op, chain);
        }

        await Assert.That(expression.Length).IsLessThan(21000);
        var errors = OnSmallStack(() =>
        {
            using var result = new LintEngine().Check(Workflow(expression), ".github/workflows/a.yml");
            return result.Diagnostics.Select(x => x.Message).Where(x => x.Contains("depth", StringComparison.Ordinal) || x.Contains("deeply", StringComparison.Ordinal)).ToArray();
        });

        await Assert.That(errors).IsEmpty();
    }

    // Longer than GitHub allows: 49 levels of chains of 4,096 operands.
    [Test]
    public async Task Parse_TreeTooDeepToWalk_IsAnError()
    {
        var expression = "x";
        for (var level = 0; level < 49; level++)
        {
            var op = level % 2 == 0 ? "&&" : "||";
            expression = string.Join(op, Enumerable.Repeat("1", 4095)) + op + "(" + expression + ")";
        }

        await Assert.That(DepthErrors(expression)).IsEquivalentTo([TooDeep]);
    }

    // Past the limit, the callers return without a node, so the parentheses and operands behind it would be errors.
    [Test]
    [Arguments("parentheses")]
    [Arguments("x || 1 + (")]
    public async Task Parse_TooDeepForTheParser_IsOneError(string kind)
    {
        var expression = kind == "parentheses" ? Expression("parentheses", 101) : "x || " + new string('(', 101) + "1 +" + new string(')', 3);
        var result = ExpressionParser.Parse(Encoding.UTF8.GetBytes(expression));

        await Assert.That(result.Diagnostics.Select(x => x.Message)).IsEquivalentTo([TooDeep]);
        await Assert.That(result.HasRoot).IsFalse();
    }

    // A long chain has the type of a short one.
    [Test]
    [Arguments("0 || ", "1")]
    [Arguments("github.sha && ", "1")]
    [Arguments("1 && ", "'a'")]
    public async Task Parse_LongChain_HasTheTypeOfAShortOne(string operand, string last)
    {
        await Assert.That(TypeOf(string.Concat(Enumerable.Repeat(operand, 3000)) + last)).IsEqualTo(TypeOf(string.Concat(Enumerable.Repeat(operand, 3)) + last));
    }

    private static string TypeOf(string expression)
    {
        var bytes = Encoding.UTF8.GetBytes(expression);
        var result = ExpressionParser.Parse(bytes);
        return result.Diagnostics.Length > 0 ? "error" : ExpressionSemanticAnalyzer.InferType(result.RootNode, result.Nodes, result.Arguments, bytes).ToString() ?? "";
    }

    private static string Expression(string kind, int levels) => kind switch
    {
        "member" => "github" + string.Concat(Enumerable.Repeat(".a", levels)),
        "index" => "github" + string.Concat(Enumerable.Repeat("['a']", levels)),
        "not" => new string('!', levels) + "true",
        "call" => string.Concat(Enumerable.Repeat("format('{0}', ", levels)) + "1" + new string(')', levels),
        "call without arguments" => new string('!', levels) + "success()",
        "chain of calls" => "success" + string.Concat(Enumerable.Repeat("()", levels)),
        "equal" => string.Join(" == ", Enumerable.Repeat("1", levels + 1)),
        "and in or" => string.Concat(Enumerable.Range(0, levels).Select(i => i % 2 == 0 ? "1 && 2 && (" : "1 || 2 || (")) + "1" + new string(')', levels),
        "parentheses" => new string('(', levels) + "1" + new string(')', levels),
        "or" => string.Join(" || ", Enumerable.Repeat("1", levels + 1)),
        "and" => string.Join(" && ", Enumerable.Repeat("github.sha", levels + 1)),
        "or of ands" => string.Join(" || ", Enumerable.Repeat("1 && 2 && 3", levels)),
        "unclosed" => new string('(', levels),
        "17th argument" => "format('{0}'" + string.Concat(Enumerable.Repeat(", 1", 15)) + ", " + new string('!', levels) + "true)",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static byte[] Workflow(string expression) => Encoding.UTF8.GetBytes(
        $"on: push\npermissions: {{}}\njobs:\n  d:\n    runs-on: ubuntu-24.04\n    timeout-minutes: 5\n    steps:\n      - if: ${{{{ {expression} }}}}\n        run: echo ${{{{ {expression} }}}}\n");

    private static List<string> DepthErrors(string expression)
    {
        using var result = WorkflowParser.Parse(Workflow(expression), "wf.yml");
        return result.Diagnostics
            .Select(x => x.Message)
            .Where(x => x.Contains("depth", StringComparison.Ordinal) || x.Contains("deeply", StringComparison.Ordinal))
            .Select(x => x[(x.LastIndexOf(": ", StringComparison.Ordinal) + 2)..])
            .Distinct()
            .ToList();
    }

    // The main thread of a process on Windows has 1 MB of stack.
    private static T OnSmallStack<T>(Func<T> action)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception e)
            {
                error = e;
            }
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();
        return error is null ? result : throw new InvalidOperationException("the check failed", error);
    }
}
