using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Linting.Rules;

/// <summary>
/// Flags <c>if:</c> conditions of composite steps using block scalars (<c>|</c> or <c>&gt;</c>) with
/// fenced expressions that become truthy because the scalar preserves a trailing line break.
/// </summary>
public sealed class UnsoundConditionRule() : RuleBase(RuleId.UnsoundCondition)
{
    public override string Name => "Unsound Condition Rule";

    // Workflow conditions lose the line breaks that trigger this rule.
    public override bool SupportsDocumentKind(DocumentKind documentKind)
        => documentKind == DocumentKind.ActionMetadata;

    public override void VisitStep(StepRef step)
    {
        ValidateCondition(step.If, step, step.IfKeyRange);
    }

    private void ValidateCondition(StringRef condition, StepRef step, TextRange? ifKeyRange)
    {
        if (!condition.HasValue || Config.Utf8Yaml is null)
        {
            return;
        }

        var raw = condition.Value;
        if (raw.IsEmpty || raw[^1] != (byte)'\n')
        {
            return;
        }

        if (!ExpressionScanHelpers.TryExtractExpressionBody(raw, out _))
        {
            return;
        }

        var diagRange = condition.Range;
        var yaml = Config.Utf8Yaml;
        var indicator = FindBlockIndicator(yaml, diagRange, ifKeyRange);

        var canStrip = HasSingleExpression(TrailingLineBreaks.Trim(raw));
        var message = canStrip
            ? "if: condition uses block scalar with fenced expression; trailing newline makes it always truthy; use strip chomping (|- or >-)"
            : "if: condition uses block scalar with fenced expression; trailing newline makes it always truthy; remove text outside the expression and use strip chomping (|- or >-)";

        DiagnosticFix? fix = null;
        if (indicator is { } range)
        {
            diagRange = range;
            if (canStrip)
            {
                fix = BuildFix(yaml, range.Start);
            }
        }

        if (fix is { } f)
        {
            AddStepWarning(step, message, diagRange, f);
        }
        else
        {
            AddStepWarning(step, message, diagRange);
        }
    }

    private static bool HasSingleExpression(ReadOnlySpan<byte> value)
    {
        // Strip chomping cannot remove text after the first unquoted closing delimiter.
        var inString = false;
        for (var i = 3; i + 1 < value.Length; i++)
        {
            if (value[i] == (byte)'\'')
            {
                inString = !inString;
            }
            else if (!inString && value[i] == (byte)'}' && value[i + 1] == (byte)'}')
            {
                return i + 2 == value.Length;
            }
        }

        return false;
    }

    private static TextRange? FindBlockIndicator(ReadOnlySpan<byte> yaml, TextRange contentRange, TextRange? ifKeyRange)
    {
        if (ifKeyRange is not { } key || contentRange.StartLine <= key.StartLine || contentRange.Start <= key.Start)
        {
            return null;
        }

        var source = yaml[key.Start..contentRange.Start];
        var separator = source.IndexOfAny((byte)':', (byte)'\r', (byte)'\n');
        if (separator < 0 || source[separator] != (byte)':')
        {
            return null;
        }

        // The indicator comes before any header comment that could also contain '|' or '>'.
        var offset = separator + 1;
        while (offset < source.Length && source[offset] is (byte)' ' or (byte)'\t')
        {
            offset++;
        }
        if (offset == source.Length || source[offset] is not ((byte)'|' or (byte)'>'))
        {
            return null;
        }

        var column = key.StartColumn + offset;
        return new TextRange(key.Start + offset, 1, key.StartLine, column, key.StartLine, column + 1);
    }

    private static DiagnosticFix? BuildFix(ReadOnlySpan<byte> yaml, int indicatorOffset)
    {
        var chompingOffset = indicatorOffset + 1;
        if (chompingOffset < yaml.Length && yaml[chompingOffset] is >= (byte)'1' and <= (byte)'9')
        {
            chompingOffset++;
        }

        var chomping = chompingOffset < yaml.Length ? yaml[chompingOffset] : (byte)0;
        if (chomping == (byte)'-')
        {
            return null;
        }

        // YAML allows the indent digit on either side of the chomping indicator.
        var edit = new TextEdit(chompingOffset, chomping == (byte)'+' ? 1 : 0, "-");
        return new DiagnosticFix("use strip chomping to remove trailing line breaks", [edit]);
    }
}
