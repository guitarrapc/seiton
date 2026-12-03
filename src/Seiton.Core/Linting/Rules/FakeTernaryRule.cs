using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Linting.Rules;

/// <summary>Flags the <c>&amp;&amp; ... || ...</c> fake ternary pattern which has surprising short-circuit behavior.</summary>
public sealed class FakeTernaryRule() : RuleBase(RuleId.FakeTernary)
{
    public override string Name => "Fake Ternary Rule";

    public override void VisitJobPre(JobRef job)
    {
        ValidateCondition(job.If, job, default);
    }

    public override void VisitStep(StepRef step)
    {
        ValidateCondition(step.If, default, step);
    }

    private void ValidateCondition(StringRef condition, JobRef job, StepRef step)
    {
        if (!condition.HasValue || Config.Utf8Yaml is null)
        {
            return;
        }

        var raw = condition.UnescapedValue;
        if (raw.Length == 0)
        {
            return;
        }

        var expression = ExpressionScanHelpers.TryExtractExpressionBody(raw, out var body) ? body : raw;

        var parseResult = Config.ParseExpression(expression);
        if (!parseResult.HasRoot || parseResult.Diagnostics.Length > 0)
        {
            return;
        }

        if (!ContainsFakeTernary(parseResult.RootNode, parseResult.Nodes, parseResult.Arguments, expression))
        {
            return;
        }

        const string message = "avoid fake ternary pattern 'cond && a || b'; use a case expression (or equivalent explicit branching)";
        if (job.HasValue)
        {
            AddJobWarning(job, message, condition.Range);
        }

        if (step.HasValue)
        {
            AddStepWarning(step, message, condition.Range);
        }
    }

    private static bool ContainsFakeTernary(int nodeId, ExpressionNode[] nodes, int[] arguments, ReadOnlySpan<byte> expression)
    {
        if (nodeId < 0 || nodeId >= nodes.Length)
        {
            return false;
        }

        var node = nodes[nodeId];
        if (node.Kind == ExpressionNodeKind.Binary && node.Operator == ExpressionOperator.Or)
        {
            var previous = -1;
            return ContainsFakeTernaryInChain(nodeId, ref previous, nodes, arguments, expression);
        }

        return node.Kind switch
        {
            ExpressionNodeKind.Unary => ContainsFakeTernary(node.Left, nodes, arguments, expression),
            ExpressionNodeKind.Binary => ContainsFakeTernary(node.Left, nodes, arguments, expression)
                || ContainsFakeTernary(node.Right, nodes, arguments, expression),
            ExpressionNodeKind.MemberAccess or ExpressionNodeKind.WildcardAccess =>
                ContainsFakeTernary(node.Left, nodes, arguments, expression),
            ExpressionNodeKind.IndexAccess => ContainsFakeTernary(node.Left, nodes, arguments, expression)
                || ContainsFakeTernary(node.Right, nodes, arguments, expression),
            ExpressionNodeKind.FunctionCall => ContainsFakeTernary(node.Left, nodes, arguments, expression)
                || ContainsFakeTernaryInArguments(node, nodes, arguments, expression),
            _ => false,
        };
    }

    /// <summary>
    /// Visits the operands of a chain of <c>||</c> in order. The grouping of the chain does not change its value, so an
    /// operand <c>cond &amp;&amp; a</c> is checked with the operand after it as <c>b</c>, wherever it is in the tree.
    /// </summary>
    private static bool ContainsFakeTernaryInChain(int nodeId, ref int previous, ExpressionNode[] nodes, int[] arguments, ReadOnlySpan<byte> expression)
    {
        if (nodeId < 0 || nodeId >= nodes.Length)
        {
            return false;
        }

        var node = nodes[nodeId];
        if (node.Kind == ExpressionNodeKind.Binary && node.Operator == ExpressionOperator.Or)
        {
            return ContainsFakeTernaryInChain(node.Left, ref previous, nodes, arguments, expression)
                || ContainsFakeTernaryInChain(node.Right, ref previous, nodes, arguments, expression);
        }

        if (previous >= 0 && IsFakeTernary(previous, nodeId, nodes, arguments, expression))
        {
            return true;
        }

        previous = nodeId;
        return ContainsFakeTernary(nodeId, nodes, arguments, expression);
    }

    private static bool IsFakeTernary(int operand, int next, ExpressionNode[] nodes, int[] arguments, ReadOnlySpan<byte> expression)
    {
        if (nodes[operand].Kind != ExpressionNodeKind.Binary || nodes[operand].Operator != ExpressionOperator.And)
        {
            return false;
        }

        // When the condition is true, the value is the last operand of the chain of &&, in any grouping.
        var trueArm = nodes[operand].Right;
        while (trueArm >= 0
            && trueArm < nodes.Length
            && nodes[trueArm].Kind == ExpressionNodeKind.Binary
            && nodes[trueArm].Operator == ExpressionOperator.And)
        {
            trueArm = nodes[trueArm].Right;
        }

        if (trueArm < 0 || trueArm >= nodes.Length)
        {
            return false;
        }

        return !IsBooleanValued(trueArm, nodes, arguments, expression) || !IsBooleanValued(next, nodes, arguments, expression);
    }

    /// <summary>
    /// The type inference takes <c>a &amp;&amp; b</c> and <c>a || b</c> as any type, because their value is one of the operands.
    /// That value is a boolean when both operands are.
    /// </summary>
    private static bool IsBooleanValued(int nodeId, ExpressionNode[] nodes, int[] arguments, ReadOnlySpan<byte> expression)
    {
        if (nodeId >= 0
            && nodeId < nodes.Length
            && nodes[nodeId].Kind == ExpressionNodeKind.Binary
            && nodes[nodeId].Operator is ExpressionOperator.And or ExpressionOperator.Or)
        {
            return IsBooleanValued(nodes[nodeId].Left, nodes, arguments, expression)
                && IsBooleanValued(nodes[nodeId].Right, nodes, arguments, expression);
        }

        return IsBooleanType(ExpressionSemanticAnalyzer.InferType(nodeId, nodes, arguments, expression));
    }

    private static bool ContainsFakeTernaryInArguments(
        ExpressionNode node,
        ExpressionNode[] nodes,
        int[] arguments,
        ReadOnlySpan<byte> expression)
    {
        for (var i = 0; i < node.ArgCount; i++)
        {
            var argIndex = node.ArgStart + i;
            if (argIndex < 0 || argIndex >= arguments.Length)
            {
                continue;
            }

            if (ContainsFakeTernary(arguments[argIndex], nodes, arguments, expression))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBooleanType(ExprType type)
    {
        return type is BoolExprType;
    }
}
