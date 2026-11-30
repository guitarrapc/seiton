using static Seiton.Core.Parsing.SpanHelpers;

namespace Seiton.Core.Parsing;

public static partial class WorkflowParser
{
    internal static StringNodeId MayParseExpression<TReader>(
        ref TReader reader, AstArena arena,
        ref PooledBuffer<Diagnostic> diagnostics,
        ExpressionValidationContext context)
        where TReader : IYamlStreamReader, allows ref struct
    {
        if (reader.End || reader.CurrentKind != YamlEventKind.Scalar)
        {
            return default;
        }

        var isQuoted = reader.IsScalarQuoted();
        var slice = reader.GetScalarSlice();
        var valueUtf8 = reader.GetScalarUtf8();
        var mark = valueUtf8.Length > 0
            ? reader.ComputePositionFromOffset(slice.Offset)
            : reader.CurrentStart;
        var hasExpression = ExpressionScanHelpers.ContainsExpressionMarker(valueUtf8);
        var node = AddStringValue(arena, slice, isQuoted, BuildScalarLocation(mark, valueUtf8.Length), valueUtf8);

        if (hasExpression)
        {
            var firstDiagnostic = diagnostics.Count;
            ValidateExpressionText(
                valueUtf8,
                BuildScalarLocation(mark, valueUtf8.Length),
                context,
                ref diagnostics,
                parseWholeValueIfNoEmbedded: false);
            MoveExpressionDiagnosticsToSource(ref reader, arena, node, ref diagnostics, firstDiagnostic);
        }

        reader.Read();
        return hasExpression ? node : default;
    }

    internal static StringNodeId ParseExpression<TReader>(ref TReader reader, AstArena arena, ref PooledBuffer<Diagnostic> diagnostics, ExpressionValidationContext context, string errorMessage)
        where TReader : IYamlStreamReader, allows ref struct
    {
        var node = ParseExpression(ref reader, arena, ref diagnostics, context, out var needsError, out var errorMark);
        if (needsError) AddError(ref diagnostics, errorMessage, errorMark);
        return node;
    }

    internal static StringNodeId ParseExpression<TReader>(ref TReader reader, AstArena arena, ref PooledBuffer<Diagnostic> diagnostics, ExpressionValidationContext context, out bool needsError, out TextPosition errorMark)
        where TReader : IYamlStreamReader, allows ref struct
    {
        needsError = false;
        errorMark = default;

        if (reader.End)
        {
            return default;
        }

        if (reader.CurrentKind != YamlEventKind.Scalar)
        {
            needsError = true;
            errorMark = reader.CurrentStart;
            reader.SkipCurrentNode();
            return default;
        }

        var isQuoted = reader.IsScalarQuoted();
        var slice = reader.GetScalarSlice();
        var valueUtf8 = reader.GetScalarUtf8();
        var mark = valueUtf8.Length > 0
            ? reader.ComputePositionFromOffset(slice.Offset)
            : reader.CurrentStart;
        var firstDiagnostic = diagnostics.Count;
        ValidateExpressionText(
            valueUtf8,
            BuildScalarLocation(mark, valueUtf8.Length),
            context,
            ref diagnostics,
            parseWholeValueIfNoEmbedded: true,
            allowStatusCheckFunctions: true);

        var node = AddStringValue(arena, slice, isQuoted, BuildScalarLocation(mark, valueUtf8.Length), valueUtf8);
        MoveExpressionDiagnosticsToSource(ref reader, arena, node, ref diagnostics, firstDiagnostic);

        reader.Read();
        return node;
    }

    private static StringNodeId ParseStringAndValidateExpression<TReader>(ref TReader reader, AstArena arena, ref PooledBuffer<Diagnostic> diagnostics, ExpressionValidationContext context, SectionText errorMessage, bool parseWholeValueIfNoEmbedded)
        where TReader : IYamlStreamReader, allows ref struct
    {
        var node = ParseStringAndValidateExpression(ref reader, arena, ref diagnostics, context, out var needsError, out var errorMark, parseWholeValueIfNoEmbedded);
        if (needsError) AddError(ref diagnostics, errorMessage.ToString(), errorMark);
        return node;
    }

    private static StringNodeId ParseStringAndValidateExpression<TReader>(ref TReader reader, AstArena arena, ref PooledBuffer<Diagnostic> diagnostics, ExpressionValidationContext context, out bool needsError, out TextPosition errorMark, bool parseWholeValueIfNoEmbedded)
        where TReader : IYamlStreamReader, allows ref struct
    {
        needsError = false;
        errorMark = default;

        if (reader.End)
        {
            return default;
        }

        if (reader.CurrentKind != YamlEventKind.Scalar)
        {
            needsError = true;
            errorMark = reader.CurrentStart;
            reader.SkipCurrentNode();
            return default;
        }

        var isQuoted = reader.IsScalarQuoted();
        var slice = reader.GetScalarSlice();
        return AddStringAndValidateExpression(ref reader, arena, ref diagnostics, context, isQuoted, slice, parseWholeValueIfNoEmbedded);
    }

    /// <summary>
    /// Adds the current scalar as a string node and validates its expressions.
    /// <paramref name="isQuoted"/> and <paramref name="slice"/> are passed in because the caller
    /// may have read them already: a second read of the same scalar searches the source from
    /// behind the scalar, and does not find one whose source text is not its value.
    /// </summary>
    private static StringNodeId AddStringAndValidateExpression<TReader>(ref TReader reader, AstArena arena, ref PooledBuffer<Diagnostic> diagnostics, ExpressionValidationContext context, bool isQuoted, Utf8Slice slice, bool parseWholeValueIfNoEmbedded)
        where TReader : IYamlStreamReader, allows ref struct
    {
        var valueUtf8 = reader.GetScalarUtf8();
        var mark = valueUtf8.Length > 0
            ? reader.ComputePositionFromOffset(slice.Offset)
            : reader.CurrentStart;
        var range = BuildScalarLocation(mark, valueUtf8.Length);
        var firstDiagnostic = diagnostics.Count;
        ValidateExpressionText(
            valueUtf8,
            range,
            context,
            ref diagnostics,
            parseWholeValueIfNoEmbedded);

        var node = AddStringValue(arena, slice, isQuoted, range, valueUtf8);
        MoveExpressionDiagnosticsToSource(ref reader, arena, node, ref diagnostics, firstDiagnostic);

        reader.Read();
        return node;
    }

    /// <summary>
    /// Expression diagnostics are computed on the YAML value. For a quoted scalar with escapes, an
    /// offset in the value is not an offset in the document, so each diagnostic from
    /// <paramref name="first"/> on is moved to where its text is written (parser spec §2.6).
    /// </summary>
    private static void MoveExpressionDiagnosticsToSource<TReader>(ref TReader reader, AstArena arena, StringNodeId node, ref PooledBuffer<Diagnostic> diagnostics, int first)
        where TReader : IYamlStreamReader, allows ref struct
    {
        if (diagnostics.Count == first || !arena.HasStringUnescapedValue(node))
        {
            return;
        }

        var valueStart = arena.GetStringSlice(node).Offset;
        for (var i = first; i < diagnostics.Count; i++)
        {
            var diagnostic = diagnostics.AsSpan()[i];
            var index = diagnostic.Location.Start - valueStart;
            if (index < 0)
            {
                continue;
            }

            var start = valueStart + arena.GetStringSourceIndex(node, index);
            var end = valueStart + arena.GetStringSourceIndex(node, index + diagnostic.Location.Length);
            var startMark = reader.ComputePositionFromOffset(start);
            var endMark = end - 1 > start ? reader.ComputePositionFromOffset(end - 1) : startMark;
            diagnostics.Replace(i, diagnostic with
            {
                Location = new TextRange(start, Math.Max(end - start, 1), startMark.Line, startMark.Col, endMark.Line, endMark.Col),
            });
        }
    }

    private static FloatNodeId ParseFloatOrExpression<TReader>(ref TReader reader, AstArena arena, ref PooledBuffer<Diagnostic> diagnostics, ExpressionValidationContext context, string errorMessage)
        where TReader : IYamlStreamReader, allows ref struct
    {
        var node = ParseFloatOrExpression(ref reader, arena, ref diagnostics, context, out var needsError, out var errorMark);
        if (needsError) AddError(ref diagnostics, errorMessage, errorMark);
        return node;
    }

    private static FloatNodeId ParseFloatOrExpression<TReader>(ref TReader reader, AstArena arena, ref PooledBuffer<Diagnostic> diagnostics, ExpressionValidationContext context, out bool needsError, out TextPosition errorMark)
        where TReader : IYamlStreamReader, allows ref struct
    {
        needsError = false;
        errorMark = default;

        if (reader.End)
        {
            return default;
        }

        if (reader.CurrentKind != YamlEventKind.Scalar)
        {
            needsError = true;
            errorMark = reader.CurrentStart;
            reader.SkipCurrentNode();
            return default;
        }

        // IsScalarQuoted must be called BEFORE GetScalarSlice: GetScalarSlice advances
        // _scalarSliceCursor, causing IsScalarQuoted to search from a wrong position and
        // match the wrong occurrence when duplicate byte patterns exist.
        var isQuoted = reader.IsScalarQuoted();
        var slice = reader.GetScalarSlice();
        var valueUtf8 = reader.GetScalarUtf8();
        var tag = reader.GetScalarTag();
        var mark = valueUtf8.Length > 0
            ? reader.ComputePositionFromOffset(slice.Offset)
            : reader.CurrentStart;
        var range = BuildScalarLocation(mark, valueUtf8.Length);

        if (TryParseDouble(valueUtf8, tag, out var value))
        {
            // Quoted strings that happen to parse as numbers are not valid float literals
            if (isQuoted)
            {
                needsError = true;
                errorMark = mark;
                reader.Read();
                return default;
            }

            var floatNode = arena.AddFloat(value, range);
            reader.Read();
            return floatNode;
        }

        var expressionNode = AddStringAndValidateExpression(ref reader, arena, ref diagnostics, context, isQuoted, slice, parseWholeValueIfNoEmbedded: false);
        if (!expressionNode.HasValue)
        {
            return default;
        }

        // If the string doesn't contain an expression, it's not a valid number
        if (!ExpressionScanHelpers.ContainsExpressionMarker(expressionNode, arena))
        {
            needsError = true;
            errorMark = mark;
            return default;
        }

        return arena.AddFloat(0, expressionNode, range);
    }

    private static IntNodeId ParseIntOrExpression<TReader>(ref TReader reader, AstArena arena, ref PooledBuffer<Diagnostic> diagnostics, ExpressionValidationContext context, out bool needsError, out TextPosition errorMark)
        where TReader : IYamlStreamReader, allows ref struct
    {
        needsError = false;
        errorMark = default;

        if (reader.End)
        {
            return default;
        }

        if (reader.CurrentKind != YamlEventKind.Scalar)
        {
            needsError = true;
            errorMark = reader.CurrentStart;
            reader.SkipCurrentNode();
            return default;
        }

        // IsScalarQuoted must be called BEFORE GetScalarSlice (see ParseFloatOrExpression).
        var isQuoted = reader.IsScalarQuoted();
        var slice = reader.GetScalarSlice();
        var valueUtf8 = reader.GetScalarUtf8();
        var tag = reader.GetScalarTag();
        var mark = valueUtf8.Length > 0
            ? reader.ComputePositionFromOffset(slice.Offset)
            : reader.CurrentStart;
        var range = BuildScalarLocation(mark, valueUtf8.Length);

        if (TryParseInt64(valueUtf8, tag, out var value))
        {
            // Quoted strings that happen to parse as numbers are not valid integer literals
            if (isQuoted)
            {
                needsError = true;
                errorMark = mark;
                reader.Read();
                return default;
            }

            var intNode = arena.AddInt(value, range);
            reader.Read();
            return intNode;
        }

        var expressionNode = AddStringAndValidateExpression(ref reader, arena, ref diagnostics, context, isQuoted, slice, parseWholeValueIfNoEmbedded: false);
        if (!expressionNode.HasValue)
        {
            return default;
        }

        // If the string doesn't contain an expression, it's not a valid integer
        if (!ExpressionScanHelpers.ContainsExpressionMarker(expressionNode, arena))
        {
            needsError = true;
            errorMark = mark;
            return default;
        }

        return arena.AddInt(0, expressionNode, range);
    }

    private static void ParseConditionalExpression<TReader>(ref TReader reader, AstArena arena, ref PooledBuffer<Diagnostic> diagnostics, ExpressionValidationContext context, string shapeError)
        where TReader : IYamlStreamReader, allows ref struct
    {
        _ = ParseExpression(ref reader, arena, ref diagnostics, context, shapeError);
    }

    private static void ValidateExpressionText(ReadOnlySpan<byte> valueUtf8, TextRange valueLocation, ExpressionValidationContext context, ref PooledBuffer<Diagnostic> diagnostics, bool parseWholeValueIfNoEmbedded, bool allowStatusCheckFunctions = false)
    {
        var hasEmbedded = false;
        var i = 0;
        while (i + 3 < valueUtf8.Length)
        {
            if (valueUtf8[i] == (byte)'$' && valueUtf8[i + 1] == (byte)'{' && valueUtf8[i + 2] == (byte)'{')
            {
                hasEmbedded = true;
                var exprStart = i + 3;
                var end = IndexOf(valueUtf8, exprStart, "}}"u8);
                if (end < 0)
                {
                    break;
                }

                var trimmed = TrimAsciiWhiteSpace(valueUtf8, exprStart, end - exprStart);
                if (trimmed.Length > 0)
                {
                    var expressionUtf8 = valueUtf8.Slice(trimmed.Offset, trimmed.Length);
                    var expressionLocation = ShiftLocation(valueLocation, trimmed.Offset, trimmed.Length);
                    ParseAndValidateExpression(expressionUtf8, expressionLocation, context, ref diagnostics, allowStatusCheckFunctions);
                }

                i = end + 2;
                continue;
            }

            i++;
        }

        if (!hasEmbedded && parseWholeValueIfNoEmbedded)
        {
            var trimmed = TrimAsciiWhiteSpace(valueUtf8, 0, valueUtf8.Length);
            if (trimmed.Length <= 0)
            {
                return;
            }

            ParseAndValidateExpression(valueUtf8.Slice(trimmed.Offset, trimmed.Length), ShiftLocation(valueLocation, trimmed.Offset, trimmed.Length), context, ref diagnostics, allowStatusCheckFunctions);
        }
    }

    private static void ParseAndValidateExpression(ReadOnlySpan<byte> expressionUtf8, TextRange expressionLocation, ExpressionValidationContext context, ref PooledBuffer<Diagnostic> diagnostics, bool allowStatusCheckFunctions = false)
    {
        ExpressionParser.ParseAndValidateInline(expressionUtf8, expressionLocation, context, ref diagnostics, allowStatusCheckFunctions);
    }

    private static bool ContainsExpression(ReadOnlySpan<byte> valueUtf8)
    {
        for (var i = 0; i + 2 < valueUtf8.Length; i++)
        {
            if (valueUtf8[i] == (byte)'$'
                && valueUtf8[i + 1] == (byte)'{'
                && valueUtf8[i + 2] == (byte)'{')
            {
                return true;
            }
        }

        return false;
    }
}
