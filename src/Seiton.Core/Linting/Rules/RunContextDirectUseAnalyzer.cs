using Seiton.Core.Linting.Fixing;
using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

using static Seiton.Core.Parsing.SpanHelpers;
using static Seiton.Core.Parsing.ExpressionScanHelpers;

namespace Seiton.Core.Linting.Rules;

/// <summary>
/// Shared scanning, location-building, and fix-generation utilities for
/// RunEnvContextDirectUseRule, RunInputsContextDirectUseRule, and RunSecretsContextDirectUseRule.
/// </summary>
internal static class RunContextDirectUseAnalyzer
{
    internal delegate bool SimpleReferenceParser(ReadOnlySpan<byte> expression, out string name);

    // Expression Location

    internal static TextRange BuildExpressionLocation(byte[] utf8Yaml, StringRef runNode, int bodyStart, int nextSearchStart, int[] lineStarts)
    {
        // bodyStart and nextSearchStart are indexes in the YAML value of the run node.
        var sourceStart = runNode.SourceIndexOf(bodyStart - 3);
        var absoluteStart = runNode.Slice.Offset + sourceStart;
        var absoluteLength = runNode.SourceIndexOf(nextSearchStart) - sourceStart;
        if (absoluteStart < 0 || absoluteLength <= 0)
        {
            return runNode.Range;
        }

        var start = OffsetToLineColumn(lineStarts, absoluteStart);
        var end = OffsetToLineColumn(lineStarts, absoluteStart + absoluteLength - 1);
        return new TextRange(
            Start: absoluteStart,
            Length: absoluteLength,
            StartLine: start.Line,
            StartColumn: start.Column,
            EndLine: end.Line,
            EndColumn: end.Column);
    }

    // Shell Detection

    /// <summary>
    /// Resolves effective shell with fallback: step.Shell → job.Defaults.Run.Shell → workflow.Defaults.Run.Shell.
    /// Returns <c>true</c> for PowerShell, <c>false</c> for POSIX shells, or <c>null</c> when the shell
    /// is expression-valued (dynamic) and the correct fix syntax cannot be determined at lint time.
    /// </summary>
    internal static bool? IsPowerShellWithDefaults(StepRef step, JobRef currentJob, WorkflowRef currentWorkflow, byte[] utf8Yaml)
    {
        // Priority 1: step-level shell
        if (step.Exec.Kind == StepExecKind.Run)
        {
            var run = step.Exec.AsRun();
            if (run.Shell.HasValue)
            {
                if (ContainsExpressionMarker(run.Shell))
                {
                    return null;
                }

                return IsPowerShell(run.Shell, utf8Yaml);
            }
        }

        // Priority 2: job defaults
        var jobShell = currentJob.Defaults.Run.Shell;
        if (jobShell.HasValue)
        {
            if (ContainsExpressionMarker(jobShell))
            {
                return null;
            }

            return IsPowerShell(jobShell, utf8Yaml);
        }

        // Priority 3: workflow defaults
        var wfShell = currentWorkflow.Defaults.Run.Shell;
        if (wfShell.HasValue)
        {
            if (ContainsExpressionMarker(wfShell))
            {
                return null;
            }

            return IsPowerShell(wfShell, utf8Yaml);
        }

        return false;
    }

    internal static bool ContainsExpressionMarker(StringRef node)
        => node.Expression.HasValue || ExpressionScanHelpers.ContainsExpressionMarker(node.Value);

    internal static bool IsPowerShell(StringRef shellNode, byte[] utf8Yaml)
    {
        if (!shellNode.HasValue || ContainsExpressionMarker(shellNode))
        {
            return false;
        }

        var shell = shellNode.Value;
        return shell.SequenceEqual("pwsh"u8)
            || shell.SequenceEqual("powershell"u8)
            || shell.SequenceEqual("Pwsh"u8)
            || shell.SequenceEqual("PowerShell"u8)
            || shell.SequenceEqual("PWSH"u8)
            || shell.SequenceEqual("POWERSHELL"u8)
            || EqualsOrdinalIgnoreCaseUtf8(shell, "pwsh"u8)
            || EqualsOrdinalIgnoreCaseUtf8(shell, "powershell"u8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EqualsOrdinalIgnoreCaseUtf8(ReadOnlySpan<byte> value, ReadOnlySpan<byte> lowerExpected)
    {
        if (value.Length != lowerExpected.Length) return false;
        for (var i = 0; i < value.Length; i++)
        {
            var b = value[i];
            // ASCII lowercase: if uppercase A-Z, convert to lowercase
            if (b >= (byte)'A' && b <= (byte)'Z') b = (byte)(b + 32);
            if (b != lowerExpected[i]) return false;
        }
        return true;
    }

    // Env Value Expression Extraction

    internal static bool TryExtractExpressionBody(StringRef node, byte[] utf8Yaml, out ReadOnlySpan<byte> expressionBody)
    {
        expressionBody = [];

        var value = TrimAsciiWhiteSpace(node.Value);
        if (value.Length == 0)
        {
            return false;
        }

        if (TryExtractEmbeddedExpressionBody(value, out expressionBody))
        {
            return true;
        }

        if (!node.Expression.HasValue)
        {
            return false;
        }

        var expression = TrimAsciiWhiteSpace(node.Expression.Value);
        if (TryExtractEmbeddedExpressionBody(expression, out expressionBody))
        {
            return true;
        }

        expressionBody = expression;
        return expressionBody.Length > 0;
    }

    internal static bool TryExtractEmbeddedExpressionBody(ReadOnlySpan<byte> value, out ReadOnlySpan<byte> expressionBody)
    {
        expressionBody = [];
        if (!value.StartsWith("${{"u8) || !value.EndsWith("}}"u8))
        {
            return false;
        }

        expressionBody = TrimAsciiWhiteSpace(value.Slice(3, value.Length - 5));
        return expressionBody.Length > 0;
    }

    // Simple Context Reference Parsing

    internal static bool TryConsumeMemberOrBracketName(ReadOnlySpan<byte> expression, ref int index, out string name)
    {
        name = string.Empty;
        if (!TryConsumeMemberOrBracketNameBounds(expression, ref index, out var nameStart, out var nameLength))
        {
            return false;
        }

        name = DecodeExpressionName(expression, nameStart, nameLength);
        return name.Length > 0;
    }

    internal static bool TryParseSimpleContextReference(ReadOnlySpan<byte> expression, ReadOnlySpan<byte> rootToken, out string name)
    {
        name = string.Empty;
        if (!TryParseSimpleContextReferenceBounds(expression, rootToken, out var nameStart, out var nameLength))
        {
            return false;
        }

        name = Encoding.UTF8.GetString(expression.Slice(nameStart, nameLength));
        return name.Length > 0;
    }

    internal static bool TryParseSimpleContextReferenceBounds(
        ReadOnlySpan<byte> expression,
        ReadOnlySpan<byte> rootToken,
        out int nameStart,
        out int nameLength)
    {
        nameStart = 0;
        nameLength = 0;

        var index = 0;
        if (!ConsumeWordIgnoreCase(expression, ref index, rootToken))
        {
            return false;
        }

        SkipWhiteSpace(expression, ref index);
        return TryConsumeMemberOrBracketNameBounds(expression, ref index, out nameStart, out nameLength);
    }

    internal static bool TryParseSimpleInputsReferenceBounds(
        ReadOnlySpan<byte> expression,
        out bool isGithubEventInputs,
        out int nameStart,
        out int nameLength)
    {
        isGithubEventInputs = false;
        nameStart = 0;
        nameLength = 0;

        var index = 0;
        if (ConsumeWordIgnoreCase(expression, ref index, "inputs"u8))
        {
            SkipWhiteSpace(expression, ref index);
            return TryConsumeGitHubMemberOrBracketNameBounds(expression, ref index, out nameStart, out nameLength);
        }

        index = 0;
        if (!TryConsumeGithubEventInputsRoot(expression, ref index))
        {
            return false;
        }

        isGithubEventInputs = true;
        return TryConsumeGitHubMemberOrBracketNameBounds(expression, ref index, out nameStart, out nameLength);
    }

    internal static bool TryConsumeGithubEventInputsRoot(ReadOnlySpan<byte> expression, ref int index)
    {
        if (!ConsumeWordIgnoreCase(expression, ref index, "github"u8))
        {
            return false;
        }

        SkipWhiteSpace(expression, ref index);
        if (index >= expression.Length || expression[index] != (byte)'.')
        {
            return false;
        }

        index++;
        SkipWhiteSpace(expression, ref index);
        if (!ConsumeWordIgnoreCase(expression, ref index, "event"u8))
        {
            return false;
        }

        SkipWhiteSpace(expression, ref index);
        if (index >= expression.Length || expression[index] != (byte)'.')
        {
            return false;
        }

        index++;
        SkipWhiteSpace(expression, ref index);
        if (!ConsumeWordIgnoreCase(expression, ref index, "inputs"u8))
        {
            return false;
        }

        SkipWhiteSpace(expression, ref index);
        return true;
    }

    internal static bool TryConsumeMemberOrBracketNameBounds(ReadOnlySpan<byte> expression, ref int index, out int nameStart, out int nameLength)
    {
        nameStart = 0;
        nameLength = 0;

        if (index >= expression.Length)
        {
            return false;
        }

        if (expression[index] == (byte)'.')
        {
            index++;
            SkipWhiteSpace(expression, ref index);
            if (!TryReadSimpleIdentifierBounds(expression, ref index, out nameStart, out nameLength))
            {
                return false;
            }

            SkipWhiteSpace(expression, ref index);
            return index == expression.Length;
        }

        if (expression[index] != (byte)'[')
        {
            return false;
        }

        index++;
        SkipWhiteSpace(expression, ref index);
        if (index >= expression.Length)
        {
            return false;
        }

        var quote = expression[index];
        if (quote is not ((byte)'\'' or (byte)'"'))
        {
            return false;
        }

        index++;
        nameStart = index;
        while (index < expression.Length && expression[index] != quote)
        {
            index++;
        }

        if (index >= expression.Length)
        {
            return false;
        }

        nameLength = index - nameStart;
        if (nameLength <= 0 || !IsSimpleIdentifierAscii(expression.Slice(nameStart, nameLength)))
        {
            return false;
        }

        index++;
        SkipWhiteSpace(expression, ref index);
        if (index >= expression.Length || expression[index] != (byte)']')
        {
            return false;
        }

        index++;
        SkipWhiteSpace(expression, ref index);
        return index == expression.Length;
    }

    internal static bool TryConsumeGitHubMemberOrBracketNameBounds(ReadOnlySpan<byte> expression, ref int index, out int nameStart, out int nameLength)
    {
        nameStart = 0;
        nameLength = 0;

        if (index >= expression.Length)
        {
            return false;
        }

        if (expression[index] == (byte)'.')
        {
            index++;
            SkipWhiteSpace(expression, ref index);
            if (!TryReadGitHubIdentifierBounds(expression, ref index, out nameStart, out nameLength))
            {
                return false;
            }

            SkipWhiteSpace(expression, ref index);
            return index == expression.Length;
        }

        if (expression[index] != (byte)'[')
        {
            return false;
        }

        index++;
        SkipWhiteSpace(expression, ref index);
        if (index >= expression.Length)
        {
            return false;
        }

        var quote = expression[index];
        if (quote is not ((byte)'\'' or (byte)'"'))
        {
            return false;
        }

        index++;
        nameStart = index;
        while (index < expression.Length && expression[index] != quote)
        {
            index++;
        }

        if (index >= expression.Length)
        {
            return false;
        }

        nameLength = index - nameStart;
        if (nameLength <= 0 || !IsGitHubIdentifierAscii(expression.Slice(nameStart, nameLength)))
        {
            return false;
        }

        index++;
        SkipWhiteSpace(expression, ref index);
        if (index >= expression.Length || expression[index] != (byte)']')
        {
            return false;
        }

        index++;
        SkipWhiteSpace(expression, ref index);
        return index == expression.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadSimpleIdentifierBounds(ReadOnlySpan<byte> expression, ref int index, out int start, out int length)
    {
        start = 0;
        length = 0;
        if (index >= expression.Length || !IsIdentifierStart(expression[index]))
        {
            return false;
        }

        start = index;
        index++;
        while (index < expression.Length && IsIdentifierPart(expression[index]))
        {
            index++;
        }

        length = index - start;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadGitHubIdentifierBounds(ReadOnlySpan<byte> expression, ref int index, out int start, out int length)
    {
        start = 0;
        length = 0;
        if (index >= expression.Length || !IsIdentifierStart(expression[index]))
        {
            return false;
        }

        start = index;
        index++;
        while (index < expression.Length)
        {
            var b = expression[index];
            if (!(IsIdentifierPart(b) || b == (byte)'-'))
            {
                break;
            }

            index++;
        }

        length = index - start;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string DecodeExpressionName(ReadOnlySpan<byte> expression, int nameStart, int nameLength)
    {
        return Encoding.UTF8.GetString(expression.Slice(nameStart, nameLength));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSimpleIdentifierAscii(ReadOnlySpan<byte> identifier)
    {
        if (identifier.Length == 0 || !IsIdentifierStart(identifier[0]))
        {
            return false;
        }

        for (var i = 1; i < identifier.Length; i++)
        {
            if (!IsIdentifierPart(identifier[i]))
            {
                return false;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsGitHubIdentifierAscii(ReadOnlySpan<byte> identifier)
    {
        if (identifier.Length == 0 || !IsIdentifierStart(identifier[0]))
        {
            return false;
        }

        for (var i = 1; i < identifier.Length; i++)
        {
            var b = identifier[i];
            if (!(IsIdentifierPart(b) || b == (byte)'-'))
            {
                return false;
            }
        }

        return true;
    }

    // AST Root Reference Detection

    internal static bool ContainsContextRootReference(
        int nodeId,
        int parentId,
        ExpressionNode[] nodes,
        int[] arguments,
        ReadOnlySpan<byte> expression,
        ReadOnlySpan<byte> rootToken)
    {
        if (nodeId < 0 || nodeId >= nodes.Length)
        {
            return false;
        }

        var node = nodes[nodeId];
        if (node.Kind == ExpressionNodeKind.Identifier
            && IsContextRootIdentifier(nodeId, parentId, nodes)
            && EqualsAsciiIgnoreCase(node.Token.AsSpan(expression), rootToken))
        {
            return true;
        }

        return node.Kind switch
        {
            ExpressionNodeKind.Unary => ContainsContextRootReference(node.Left, nodeId, nodes, arguments, expression, rootToken),
            ExpressionNodeKind.Binary => ContainsContextRootReference(node.Left, nodeId, nodes, arguments, expression, rootToken)
                || ContainsContextRootReference(node.Right, nodeId, nodes, arguments, expression, rootToken),
            ExpressionNodeKind.MemberAccess => ContainsContextRootReference(node.Left, nodeId, nodes, arguments, expression, rootToken),
            ExpressionNodeKind.WildcardAccess => ContainsContextRootReference(node.Left, nodeId, nodes, arguments, expression, rootToken),
            ExpressionNodeKind.IndexAccess => ContainsContextRootReference(node.Left, nodeId, nodes, arguments, expression, rootToken)
                || ContainsContextRootReference(node.Right, nodeId, nodes, arguments, expression, rootToken),
            ExpressionNodeKind.FunctionCall => ContainsContextRootReferenceInFunction(node, nodeId, nodes, arguments, expression, rootToken),
            _ => false,
        };
    }

    private static bool ContainsContextRootReferenceInFunction(
        ExpressionNode functionCallNode,
        int functionCallNodeId,
        ExpressionNode[] nodes,
        int[] arguments,
        ReadOnlySpan<byte> expression,
        ReadOnlySpan<byte> rootToken)
    {
        if (ContainsContextRootReference(functionCallNode.Left, functionCallNodeId, nodes, arguments, expression, rootToken))
        {
            return true;
        }

        for (var i = 0; i < functionCallNode.ArgCount; i++)
        {
            var argIndex = functionCallNode.ArgStart + i;
            if (argIndex < 0 || argIndex >= arguments.Length)
            {
                continue;
            }

            if (ContainsContextRootReference(arguments[argIndex], functionCallNodeId, nodes, arguments, expression, rootToken))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool ContainsInputsReference(
        int nodeId,
        int parentId,
        ExpressionNode[] nodes,
        int[] arguments,
        ReadOnlySpan<byte> expression)
    {
        if (nodeId < 0 || nodeId >= nodes.Length)
        {
            return false;
        }

        var node = nodes[nodeId];
        if (node.Kind == ExpressionNodeKind.Identifier
            && IsContextRootIdentifier(nodeId, parentId, nodes)
            && EqualsAsciiIgnoreCase(node.Token.AsSpan(expression), "inputs"u8))
        {
            return true;
        }

        if (node.Kind is ExpressionNodeKind.MemberAccess
            or ExpressionNodeKind.IndexAccess
            or ExpressionNodeKind.WildcardAccess)
        {
            if (IsGithubEventInputsChain(node.Left, nodes, expression))
            {
                return true;
            }
        }

        return node.Kind switch
        {
            ExpressionNodeKind.Unary => ContainsInputsReference(node.Left, nodeId, nodes, arguments, expression),
            ExpressionNodeKind.Binary => ContainsInputsReference(node.Left, nodeId, nodes, arguments, expression)
                || ContainsInputsReference(node.Right, nodeId, nodes, arguments, expression),
            ExpressionNodeKind.MemberAccess => ContainsInputsReference(node.Left, nodeId, nodes, arguments, expression),
            ExpressionNodeKind.WildcardAccess => ContainsInputsReference(node.Left, nodeId, nodes, arguments, expression),
            ExpressionNodeKind.IndexAccess => ContainsInputsReference(node.Left, nodeId, nodes, arguments, expression)
                || ContainsInputsReference(node.Right, nodeId, nodes, arguments, expression),
            ExpressionNodeKind.FunctionCall => ContainsInputsReferenceInFunction(node, nodeId, nodes, arguments, expression),
            _ => false,
        };
    }

    internal static bool IsGithubEventInputsChain(int nodeId, ExpressionNode[] nodes, ReadOnlySpan<byte> expression)
    {
        if (nodeId < 0 || nodeId >= nodes.Length)
        {
            return false;
        }

        var node = nodes[nodeId];
        if (node.Kind != ExpressionNodeKind.MemberAccess)
        {
            return false;
        }

        if (!EqualsAsciiIgnoreCase(node.Token.AsSpan(expression), "inputs"u8))
        {
            return false;
        }

        var leftNodeId = node.Left;
        if (leftNodeId < 0 || leftNodeId >= nodes.Length)
        {
            return false;
        }

        var eventNode = nodes[leftNodeId];
        if (eventNode.Kind != ExpressionNodeKind.MemberAccess
            || !EqualsAsciiIgnoreCase(eventNode.Token.AsSpan(expression), "event"u8))
        {
            return false;
        }

        return IsIdentifierNode(eventNode.Left, nodes, expression, "github"u8);
    }

    internal static bool IsIdentifierNode(int nodeId, ExpressionNode[] nodes, ReadOnlySpan<byte> expression, ReadOnlySpan<byte> expected)
    {
        if (nodeId < 0 || nodeId >= nodes.Length)
        {
            return false;
        }

        var node = nodes[nodeId];
        return node.Kind == ExpressionNodeKind.Identifier
            && EqualsAsciiIgnoreCase(node.Token.AsSpan(expression), expected);
    }

    private static bool ContainsInputsReferenceInFunction(
        ExpressionNode functionCallNode,
        int functionCallNodeId,
        ExpressionNode[] nodes,
        int[] arguments,
        ReadOnlySpan<byte> expression)
    {
        if (ContainsInputsReference(functionCallNode.Left, functionCallNodeId, nodes, arguments, expression))
        {
            return true;
        }

        for (var i = 0; i < functionCallNode.ArgCount; i++)
        {
            var argIndex = functionCallNode.ArgStart + i;
            if (argIndex < 0 || argIndex >= arguments.Length)
            {
                continue;
            }

            if (ContainsInputsReference(arguments[argIndex], functionCallNodeId, nodes, arguments, expression))
            {
                return true;
            }
        }

        return false;
    }

    // Env-Mapping Resolution

    internal static bool TryResolveShellVariableNameInEnv(EnvRef env, byte[] utf8Yaml, string targetName, SimpleReferenceParser parser, out string variableName)
    {
        variableName = string.Empty;
        if (env.Vars.Count == 0)
        {
            return false;
        }

        var matches = 0;
        foreach (var pair in env.Vars)
        {
            var envVar = pair.Value;
            var nameBytes = envVar.Name.Value;
            var nameSliceLength = envVar.Name.Slice.Length;

            // Span-based identifier validation — avoids string allocation for non-matching entries
            if (!IsValidIdentifierSpan(nameBytes, nameSliceLength))
            {
                continue;
            }

            if (!TryExtractExpressionBody(envVar.Value, utf8Yaml, out var body)
                || !parser(body, out var candidateName)
                || !string.Equals(candidateName, targetName, StringComparison.Ordinal))
            {
                continue;
            }

            // Only allocate the env var name string after confirming value match
            variableName = Encoding.UTF8.GetString(nameBytes[..nameSliceLength]);
            matches++;
            if (matches > 1)
            {
                return false;
            }
        }

        return matches == 1;
    }

    /// <summary>
    /// Validates that the byte span up to <paramref name="length"/> forms a valid identifier
    /// (starts with letter/underscore, followed by letters/digits/underscores).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidIdentifierSpan(ReadOnlySpan<byte> nameBytes, int length)
    {
        if (length == 0 || nameBytes.Length < length)
        {
            return false;
        }

        if (!IsIdentifierStart(nameBytes[0]))
        {
            return false;
        }

        for (var i = 1; i < length; i++)
        {
            if (!IsIdentifierPart(nameBytes[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool TryResolveShellVariableName(
        EnvRef stepEnv, EnvRef jobEnv, EnvRef workflowEnv,
        byte[] utf8Yaml, string targetName, SimpleReferenceParser parser,
        out string variableName)
    {
        variableName = string.Empty;
        var matchCount = 0;
        if (TryResolveShellVariableNameInEnv(stepEnv, utf8Yaml, targetName, parser, out var stepVariable))
        {
            variableName = stepVariable;
            matchCount++;
        }

        if (TryResolveShellVariableNameInEnv(jobEnv, utf8Yaml, targetName, parser, out var jobVariable))
        {
            variableName = jobVariable;
            matchCount++;
        }

        if (TryResolveShellVariableNameInEnv(workflowEnv, utf8Yaml, targetName, parser, out var workflowVariable))
        {
            variableName = workflowVariable;
            matchCount++;
        }

        return matchCount == 1;
    }

    // Shell Replacement Builders

    internal static bool TryBuildShellVariableReplacementFromExpression(
        ReadOnlySpan<byte> expression,
        int nameStart,
        int nameLength,
        bool isPowerShell,
        bool wrapInDoubleQuotes,
        out string replacement)
    {
        replacement = string.Empty;
        if (nameStart < 0 || nameLength <= 0 || nameStart + nameLength > expression.Length)
        {
            return false;
        }

        return TryBuildShellVariableReplacement(
            expression.Slice(nameStart, nameLength),
            isPowerShell,
            wrapInDoubleQuotes,
            out replacement);
    }

    internal static bool TryBuildShellVariableReplacement(string variableName, bool isPowerShell, bool wrapInDoubleQuotes, out string replacement)
    {
        if (string.IsNullOrEmpty(variableName))
        {
            replacement = string.Empty;
            return false;
        }

        return TryBuildShellVariableReplacement(variableName.AsSpan(), isPowerShell, wrapInDoubleQuotes, out replacement);
    }

    internal static bool TryBuildShellVariableReplacement(ReadOnlySpan<char> variableName, bool isPowerShell, bool wrapInDoubleQuotes, out string replacement)
    {
        replacement = string.Empty;
        if (variableName.Length == 0)
        {
            return false;
        }

        var prefix = isPowerShell ? "$env:" : "${";
        var suffixLength = isPowerShell ? 0 : 1; // '}'
        var quoteChars = wrapInDoubleQuotes ? 2 : 0;
        var totalLength = quoteChars + prefix.Length + variableName.Length + suffixLength;

        char[]? rented = null;
        Span<char> buffer = totalLength <= 128
            ? stackalloc char[totalLength]
            : (rented = ArrayPool<char>.Shared.Rent(totalLength));

        try
        {
            var destination = buffer[..totalLength];
            var index = 0;
            if (wrapInDoubleQuotes)
            {
                destination[index++] = '"';
            }

            prefix.AsSpan().CopyTo(destination[index..]);
            index += prefix.Length;

            variableName.CopyTo(destination[index..]);
            index += variableName.Length;

            if (!isPowerShell)
            {
                destination[index++] = '}';
            }

            if (wrapInDoubleQuotes)
            {
                destination[index] = '"';
            }

            replacement = new string(destination);
            return true;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    internal static bool TryBuildShellVariableReplacement(ReadOnlySpan<byte> variableName, bool isPowerShell, bool wrapInDoubleQuotes, out string replacement)
    {
        replacement = string.Empty;
        if (variableName.Length == 0)
        {
            return false;
        }

        var prefix = isPowerShell ? "$env:" : "${";
        var suffixLength = isPowerShell ? 0 : 1; // '}'
        var quoteChars = wrapInDoubleQuotes ? 2 : 0;
        var totalLength = quoteChars + prefix.Length + variableName.Length + suffixLength;

        char[]? rented = null;
        Span<char> buffer = totalLength <= 128
            ? stackalloc char[totalLength]
            : (rented = ArrayPool<char>.Shared.Rent(totalLength));

        try
        {
            var destination = buffer[..totalLength];
            var index = 0;
            if (wrapInDoubleQuotes)
            {
                destination[index++] = '"';
            }

            prefix.AsSpan().CopyTo(destination[index..]);
            index += prefix.Length;

            for (var i = 0; i < variableName.Length; i++)
            {
                destination[index + i] = (char)variableName[i];
            }

            index += variableName.Length;
            if (!isPowerShell)
            {
                destination[index++] = '}';
            }

            if (wrapInDoubleQuotes)
            {
                destination[index] = '"';
            }

            replacement = new string(destination);
            return true;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    // HereDoc Detection

    internal static bool IsInsideNoExpandHereDoc(LintConfig config, int targetOffset)
    {
        var index = Array.BinarySearch(config.GetNoExpandHereDocBounds(), targetOffset);
        var boundsUpToTarget = index >= 0 ? index + 1 : ~index;
        return boundsUpToTarget % 2 == 1;
    }

    /// <summary>
    /// Finds the bodies of the no-expand heredocs in document order. Each body is two offsets: the start of its
    /// first line, and the start of the terminator line or the end of the document.
    /// </summary>
    internal static int[] FindNoExpandHereDocBounds(byte[] source)
    {
        var bounds = new PooledBuffer<int>(4);
        try
        {
            return FindNoExpandHereDocBounds(source, ref bounds);
        }
        finally
        {
            bounds.Dispose();
        }
    }

    private static int[] FindNoExpandHereDocBounds(byte[] source, ref PooledBuffer<int> bounds)
    {
        var hereDoc = default(HereDocState);
        var bodyStart = -1;
        var lineStart = 0;
        while (lineStart < source.Length)
        {
            var lineEnd = lineStart;
            while (lineEnd < source.Length && source[lineEnd] != (byte)'\n')
            {
                lineEnd++;
            }

            var line = source.AsSpan(lineStart, lineEnd - lineStart);
            if (line.Length > 0 && line[^1] == (byte)'\r')
            {
                line = line[..^1];
            }

            if (bodyStart < 0)
            {
                if (TryParseNoExpandHereDocStart(line, lineStart, out hereDoc))
                {
                    bodyStart = lineEnd + 1;
                }
            }
            else if (IsHereDocTerminator(line, hereDoc, source))
            {
                AddBody(ref bounds, bodyStart, lineStart);
                bodyStart = -1;
            }

            lineStart = lineEnd + 1;
        }

        if (bodyStart >= 0)
        {
            AddBody(ref bounds, bodyStart, source.Length);
        }

        return bounds.Count == 0 ? [] : bounds.ToArray();

        static void AddBody(ref PooledBuffer<int> bounds, int start, int end)
        {
            // Offsets must increase for the search, so an empty body is left out.
            if (start < end)
            {
                bounds.Add(start);
                bounds.Add(end);
            }
        }
    }

    private static bool IsHereDocTerminator(ReadOnlySpan<byte> line, HereDocState hereDoc, byte[] source)
    {
        var candidate = line;
        var yamlIndent = 0;
        while (yamlIndent < candidate.Length && yamlIndent < hereDoc.ContentIndentLength
            && (candidate[yamlIndent] == (byte)' ' || candidate[yamlIndent] == (byte)'\t'))
        {
            yamlIndent++;
        }

        candidate = candidate[yamlIndent..];
        if (hereDoc.StripTabs)
        {
            var trimIndex = 0;
            while (trimIndex < candidate.Length && candidate[trimIndex] == (byte)'\t')
            {
                trimIndex++;
            }

            candidate = candidate[trimIndex..];
        }

        return candidate.SequenceEqual(source.AsSpan(hereDoc.TerminatorOffset, hereDoc.TerminatorLength));
    }

    internal static bool TryParseNoExpandHereDocStart(ReadOnlySpan<byte> line, int lineStartInSource, out HereDocState state)
    {
        state = default;
        var i = 0;
        while (i < line.Length - 1)
        {
            if (line[i] != (byte)'<' || line[i + 1] != (byte)'<')
            {
                i++;
                continue;
            }

            i += 2;
            var stripTabs = false;
            if (i < line.Length && line[i] == (byte)'-')
            {
                stripTabs = true;
                i++;
            }

            while (i < line.Length && (line[i] == (byte)' ' || line[i] == (byte)'\t'))
            {
                i++;
            }

            if (i >= line.Length)
            {
                return false;
            }

            var quote = line[i];
            if (quote is not ((byte)'\'' or (byte)'"'))
            {
                return false;
            }

            i++;
            var start = i;
            while (i < line.Length && line[i] != quote)
            {
                i++;
            }

            if (i <= start || i >= line.Length)
            {
                return false;
            }

            var contentIndentLength = 0;
            while (contentIndentLength < line.Length && (line[contentIndentLength] == (byte)' ' || line[contentIndentLength] == (byte)'\t'))
            {
                contentIndentLength++;
            }

            state = new HereDocState(lineStartInSource + start, i - start, stripTabs, contentIndentLength);
            return true;
        }

        return false;
    }

    internal readonly record struct HereDocState(int TerminatorOffset, int TerminatorLength, bool StripTabs, int ContentIndentLength);

    /// <summary>
    /// Returns true when a direct-use diagnostic should be suppressed for no-expand contexts.
    /// Always suppresses inside no-expand heredoc, and suppresses shell single-quoted contexts
    /// unless strict mode is enabled. <paramref name="targetOffset"/> is the document offset of
    /// the expression, and <paramref name="scriptIndex"/> is its index in the script of
    /// <paramref name="runNode"/>.
    /// </summary>
    internal static bool ShouldSuppressNoExpandDirectUseDiagnostic(LintConfig config, int targetOffset, StringRef runNode, int scriptIndex, bool strict)
    {
        if (IsInsideNoExpandHereDoc(config, targetOffset))
        {
            return true;
        }

        return !strict && IsInsideShellSingleQuotes(runNode, scriptIndex);
    }

    // Single-Quote Detection

    /// <summary>
    /// Returns true when <paramref name="scriptIndex"/> falls inside a shell single-quoted string
    /// of the run script. The script is the YAML value of <paramref name="runNode"/>, not the
    /// document line: the quotes of a quoted YAML scalar are not shell quotes, and a shell quote
    /// inside one may be written with a YAML escape.
    /// </summary>
    internal static bool IsInsideShellSingleQuotes(StringRef runNode, int scriptIndex)
        => IsInsideShellSingleQuotes(runNode.UnescapedValue, scriptIndex);

    /// <summary>
    /// Returns true when <paramref name="targetOffset"/> falls inside a shell single-quoted
    /// string on the same line. Shell single quotes suppress all variable expansion, so
    /// replacing ${{ }} with ${VAR} would be ineffective.
    /// </summary>
    private static bool IsInsideShellSingleQuotes(ReadOnlySpan<byte> source, int targetOffset)
    {
        if (source.Length == 0 || (uint)targetOffset >= (uint)source.Length)
        {
            return false;
        }

        // Find start of the line containing targetOffset
        var lineStart = targetOffset;
        while (lineStart > 0 && source[lineStart - 1] != (byte)'\n')
        {
            lineStart--;
        }

        // Walk from lineStart to targetOffset using a small single-line shell
        // quoting state machine. Single quotes only toggle when not inside
        // double quotes. Double quotes only toggle when not inside single
        // quotes. Backslashes escape the next character outside single quotes.
        var insideSingleQuote = false;
        var insideDoubleQuote = false;
        var escaped = false;
        for (var i = lineStart; i < targetOffset; i++)
        {
            var current = source[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (insideSingleQuote)
            {
                if (current == (byte)'\'')
                {
                    insideSingleQuote = false;
                }

                continue;
            }

            if (current == (byte)'\\')
            {
                escaped = true;
                continue;
            }

            if (current == (byte)'"')
            {
                insideDoubleQuote = !insideDoubleQuote;
                continue;
            }

            if (!insideDoubleQuote && current == (byte)'\'')
            {
                insideSingleQuote = true;
            }
        }

        return insideSingleQuote;
    }

    // Step Env Insertion Utilities

    /// <summary>
    /// Builds a <see cref="TextEdit"/> that inserts an <c>env:</c> entry (or appends to existing step env)
    /// mapping <paramref name="envVarName"/> to <c>${{ expressionString }}</c>.
    /// </summary>
    internal static bool TryBuildStepEnvInsertionEdit(
        LintConfig config, StepRef step,
        string envVarName, string expressionString, out TextEdit edit)
    {
        edit = default;
        if (config.Utf8Yaml is not { } utf8Yaml)
        {
            return false;
        }

        var lineStarts = config.GetLineStarts();
        var lineEnding = config.GetDominantLineEnding();

        var runKeyOffset = FindRunKeyOffset(utf8Yaml, step.Exec.Range.Start);
        if (runKeyOffset < 0 || Utf8YamlLineHelpers.IsScalarInFlowCollection(utf8Yaml, step.Exec.Range.Start + step.Exec.Range.Length))
        {
            return false;
        }

        var runLine = Utf8YamlLineHelpers.FindLineNumberFromOffset(utf8Yaml, lineStarts, runKeyOffset);
        if (runLine < 1)
        {
            return false;
        }

        var stepKeyIndent = GetStepKeyIndentation(utf8Yaml, lineStarts, runLine);

        if (step.Env.Vars.Count > 0)
        {
            if (IsFlowStyleEnv(utf8Yaml, step.Env))
            {
                return false;
            }

            var lastEnvLine = FindLastEnvEntryLine(utf8Yaml, lineStarts, step.Env);
            if (lastEnvLine < 1)
            {
                return false;
            }

            var envKeyLine = FindEnvKeyLine(utf8Yaml, lineStarts, step.Env);
            var childIndent = envKeyLine >= 0
                ? FixFormatting.GetLineIndentation(utf8Yaml, lineStarts, envKeyLine)
                : FixFormatting.GetLineIndentation(utf8Yaml, lineStarts, lastEnvLine);
            var insertOffset = Utf8YamlLineHelpers.FindLineEndOffsetIncludingNewLine(utf8Yaml, lineStarts, lastEnvLine);
            var needsLeadingNewline = insertOffset == utf8Yaml.Length && utf8Yaml.Length > 0 && utf8Yaml[^1] != (byte)'\n';
            var insertText = (needsLeadingNewline ? lineEnding : "")
                + childIndent + envVarName + ": ${{ " + expressionString + " }}" + lineEnding;
            edit = new TextEdit(insertOffset, 0, insertText);
            return true;
        }

        // Empty env mapping (env: {}) cannot be extended by insertion
        if (step.Env.HasValue)
        {
            return false;
        }

        // No existing env: insert env block after the run value
        var childIndentUnit = config.GetIndentationUnit();
        var envChildIndent = stepKeyIndent + childIndentUnit;
        var runEndLine = FindRunEndLine(utf8Yaml, lineStarts, runLine, stepKeyIndent);
        var insertAfterRun = Utf8YamlLineHelpers.FindLineEndOffsetIncludingNewLine(utf8Yaml, lineStarts, runEndLine);
        var needsLeadingNewlineForEnvBlock = insertAfterRun == utf8Yaml.Length && utf8Yaml.Length > 0 && utf8Yaml[^1] != (byte)'\n';
        var envBlock = (needsLeadingNewlineForEnvBlock ? lineEnding : "")
            + stepKeyIndent + "env:" + lineEnding
            + envChildIndent + envVarName + ": ${{ " + expressionString + " }}" + lineEnding;
        edit = new TextEdit(insertAfterRun, 0, envBlock);
        return true;
    }

    /// <summary>Deduplicates an env var name against existing env names in the step/job/workflow scope.</summary>
    internal static string? DeduplicateEnvName(
        string baseName,
        EnvRef stepEnv, EnvRef jobEnv, EnvRef workflowEnv)
    {
        // Fast path: span-based comparison avoids HashSet allocation when no conflict exists
        if (!EnvContainsNameIgnoreCase(baseName, stepEnv)
            && !EnvContainsNameIgnoreCase(baseName, jobEnv)
            && !EnvContainsNameIgnoreCase(baseName, workflowEnv))
        {
            return baseName;
        }

        // Conflict found — need full set for numbered suffix search
        var existing = CollectExistingEnvNames(stepEnv, jobEnv, workflowEnv);
        for (var i = 2; i <= 99; i++)
        {
            var candidate = baseName + "_" + i;
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Checks if any env var in <paramref name="env"/> has a name matching <paramref name="name"/>
    /// (case-insensitive, pure span comparison, zero allocation).
    /// </summary>
    private static bool EnvContainsNameIgnoreCase(string name, EnvRef env)
    {
        if (!env.Vars.HasValue)
        {
            return false;
        }

        foreach (var pair in env.Vars)
        {
            var nameBytes = pair.Value.Name.Value;
            if (EqualsUtf8AsciiIgnoreCase(nameBytes, name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Compares UTF-8 bytes against an ASCII string case-insensitively without allocating.
    /// Assumes both sides contain only ASCII characters.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EqualsUtf8AsciiIgnoreCase(ReadOnlySpan<byte> utf8, string ascii)
    {
        if (utf8.Length != ascii.Length)
        {
            return false;
        }

        for (var i = 0; i < utf8.Length; i++)
        {
            var b = utf8[i];
            var c = (byte)ascii[i];
            if (b >= (byte)'A' && b <= (byte)'Z') b = (byte)(b + 32);
            if (c >= (byte)'A' && c <= (byte)'Z') c = (byte)(c + 32);
            if (b != c)
            {
                return false;
            }
        }

        return true;
    }

    private static HashSet<string> CollectExistingEnvNames(
        EnvRef stepEnv, EnvRef jobEnv, EnvRef workflowEnv)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectEnvNames(stepEnv, names);
        CollectEnvNames(jobEnv, names);
        CollectEnvNames(workflowEnv, names);
        return names;
    }

    private static void CollectEnvNames(EnvRef env, HashSet<string> names)
    {
        if (!env.Vars.HasValue)
        {
            return;
        }

        foreach (var pair in env.Vars)
        {
            var nameBytes = pair.Value.Name.Value;
            var nameIndex = 0;
            if (TryReadIdentifier(nameBytes, ref nameIndex, out var name) && nameIndex == nameBytes.Length)
            {
                names.Add(name);
            }
        }
    }

    internal static int FindLastEnvEntryLine(byte[] utf8Yaml, int[] lineStarts, EnvRef env)
    {
        if (!env.Vars.HasValue)
        {
            return -1;
        }

        var maxEndOffset = 0;
        foreach (var pair in env.Vars)
        {
            var valueRange = pair.Value.Value.Range;
            var endOffset = valueRange.Start + valueRange.Length;
            if (endOffset > maxEndOffset)
            {
                maxEndOffset = endOffset;
            }
        }

        if (maxEndOffset <= 0)
        {
            return -1;
        }

        return Utf8YamlLineHelpers.FindLineNumberFromOffset(utf8Yaml, lineStarts, maxEndOffset - 1);
    }

    internal static int FindEnvKeyLine(byte[] utf8Yaml, int[] lineStarts, EnvRef env)
    {
        if (!env.Vars.HasValue)
        {
            return -1;
        }

        foreach (var pair in env.Vars)
        {
            var nameRange = pair.Value.Name.Range;
            if (nameRange.Start >= 0)
            {
                return Utf8YamlLineHelpers.FindLineNumberFromOffset(utf8Yaml, lineStarts, nameRange.Start);
            }
        }

        return -1;
    }

    internal static bool IsFlowStyleEnv(byte[] utf8Yaml, EnvRef env)
    {
        if (env.Range.Start <= 0 || env.Range.Start > utf8Yaml.Length)
        {
            return false;
        }

        // env.Range.Start points to the first content byte inside the mapping.
        // For flow-style, '{' appears before this position on the same line.
        for (var i = env.Range.Start - 1; i >= 0; i--)
        {
            var b = utf8Yaml[i];
            if (b == (byte)'\n' || b == (byte)'\r')
            {
                break;
            }

            if (b == (byte)'{')
            {
                return true;
            }
        }

        return false;
    }

    internal static int FindRunKeyOffset(byte[] utf8Yaml, int valueStart)
    {
        var pos = Math.Min(valueStart, utf8Yaml.Length);
        while (pos > 0)
        {
            var lineStart = pos - 1;
            while (lineStart > 0 && utf8Yaml[lineStart - 1] != (byte)'\n')
            {
                lineStart--;
            }

            var i = lineStart;
            while (i < pos && utf8Yaml[i] == (byte)' ')
            {
                i++;
            }

            if (i + 1 < pos && utf8Yaml[i] == (byte)'-' && utf8Yaml[i + 1] == (byte)' ')
            {
                i += 2;
            }

            if (i + 3 < pos
                && i < valueStart
                && utf8Yaml[i] == (byte)'r'
                && utf8Yaml[i + 1] == (byte)'u'
                && utf8Yaml[i + 2] == (byte)'n'
                && utf8Yaml[i + 3] == (byte)':')
            {
                return i;
            }

            pos = lineStart;
        }

        return -1;
    }

    internal static string GetStepKeyIndentation(byte[] utf8Yaml, int[] lineStarts, int lineNumber)
    {
        var baseIndent = FixFormatting.GetLineIndentation(utf8Yaml, lineStarts, lineNumber);
        var lineStart = Utf8YamlLineHelpers.FindLineStartOffset(utf8Yaml, lineStarts, lineNumber);
        var offset = lineStart + baseIndent.Length;
        return offset + 1 < utf8Yaml.Length && utf8Yaml[offset] == (byte)'-' && utf8Yaml[offset + 1] == (byte)' '
            ? baseIndent + "  "
            : baseIndent;
    }

    internal static int FindRunEndLine(byte[] utf8Yaml, int[] lineStarts, int runKeyLine, string stepKeyIndent)
    {
        var lastContentLine = runKeyLine;
        var stepKeyIndentLen = stepKeyIndent.Length;
        var currentLine = runKeyLine;
        var pos = Utf8YamlLineHelpers.FindLineStartOffset(utf8Yaml, lineStarts, runKeyLine);

        while (pos < utf8Yaml.Length && utf8Yaml[pos] != (byte)'\n')
        {
            pos++;
        }

        if (pos < utf8Yaml.Length)
        {
            pos++;
        }

        currentLine++;

        while (pos < utf8Yaml.Length)
        {
            var lineStart = pos;
            while (pos < utf8Yaml.Length && utf8Yaml[pos] != (byte)'\n')
            {
                pos++;
            }

            var lineLen = pos - lineStart;
            if (pos < utf8Yaml.Length)
            {
                pos++;
            }

            var indent = 0;
            while (indent < lineLen && utf8Yaml[lineStart + indent] == (byte)' ')
            {
                indent++;
            }

            if (indent >= lineLen || (lineLen > 0 && lineStart + indent < utf8Yaml.Length && utf8Yaml[lineStart + indent] == (byte)'\r' && indent + 1 >= lineLen))
            {
                lastContentLine = currentLine;
                currentLine++;
                continue;
            }

            if (indent > stepKeyIndentLen)
            {
                lastContentLine = currentLine;
                currentLine++;
                continue;
            }

            break;
        }

        return lastContentLine;
    }

    internal static string PathToEnvVarName(string pathString)
    {
        var sb = new StringBuilder(pathString.Length);
        for (var i = 0; i < pathString.Length; i++)
        {
            var c = pathString[i];
            if (c is '.' or '-')
            {
                sb.Append('_');
            }
            else if (c is >= 'a' and <= 'z')
            {
                sb.Append((char)(c - 32));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Reads a GitHub Actions identifier allowing hyphens (e.g. "benchmark-config-path").
    /// Matches the expression parser's identifier behavior.
    /// </summary>
    internal static bool TryReadGitHubIdentifier(ReadOnlySpan<byte> expression, ref int index, out string identifier)
    {
        identifier = string.Empty;
        if (index >= expression.Length)
        {
            return false;
        }

        var b = expression[index];
        if (!((b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'a' && b <= (byte)'z') || b == (byte)'_'))
        {
            return false;
        }

        var start = index;
        index++;
        while (index < expression.Length)
        {
            b = expression[index];
            if (!((b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'a' && b <= (byte)'z')
                || (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'_' || b == (byte)'-'))
            {
                break;
            }

            index++;
        }

        identifier = Encoding.UTF8.GetString(expression[start..index]);
        return true;
    }

    /// <summary>
    /// Like <see cref="TryConsumeMemberOrBracketName"/> but allows hyphens in dot-access identifiers
    /// and bracket-access quoted names, matching GitHub Actions expression parser behavior.
    /// </summary>
    internal static bool TryConsumeGitHubMemberOrBracketName(ReadOnlySpan<byte> expression, ref int index, out string name)
    {
        name = string.Empty;
        if (!TryConsumeGitHubMemberOrBracketNameBounds(expression, ref index, out var nameStart, out var nameLength))
        {
            return false;
        }

        name = DecodeExpressionName(expression, nameStart, nameLength);
        return name.Length > 0;
    }
}
