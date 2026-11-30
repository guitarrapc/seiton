using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Linting.Rules;

/// <summary>Flags <c>if:</c> conditions that are missing the <c>${{ }}</c> expression wrapper and offers an auto-fix.</summary>
public sealed class IfExprWrapperRule() : RuleBase(RuleId.IfExprWrapper)
{
    private const string FixDescription = "wrap in ${{ }}";

    // §9: Diagnostic message deduplication — cache last emitted message for repeated conditions
    private byte[]? _lastYaml;
    private Utf8Slice _lastSlice;
    private string? _lastMessage;
    private string? _lastFixText;
    private bool _lastContainsMarker;

    public override string Name => "If Expression Wrapper Rule";

    public override void VisitWorkflowPre(WorkflowRef workflow)
    {
        base.VisitWorkflowPre(workflow);
        // Reset cache on new file to avoid stale offset references
        _lastYaml = null;
        _lastMessage = null;
        _lastFixText = null;
        _lastSlice = default;
    }

    public override void VisitJobPre(JobRef job)
    {
        ValidateCondition(job.If, job, default);

        // snapshot.if
        var snapshot = job.Snapshot;
        if (snapshot.HasValue)
        {
            ValidateCondition(snapshot.If, job, default);
        }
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

        // The condition is the YAML value: a quoted scalar may write it with escapes.
        var raw = condition.UnescapedValue;
        if (raw.Length == 0)
        {
            return;
        }

        // Already wrapped in ${{ }} — nothing to do
        if (ExpressionScanHelpers.TryExtractExpressionBody(raw, out _))
        {
            return;
        }

        // Skip bare boolean literals: true, false
        if (raw.SequenceEqual("true"u8) || raw.SequenceEqual("false"u8))
        {
            return;
        }

        // Skip bare status check functions: always(), failure(), cancelled(), success()
        if (IsBareStatusFunction(raw))
        {
            return;
        }

        // Determine if auto-fix is safe
        var containsMarker = ExpressionScanHelpers.ContainsExpressionMarker(raw);
        var canFix = CanOfferAutoFix(raw, containsMarker);

        // This is an expression without ${{ }} wrapper — emit warning with optional auto-fix
        var slice = condition.Slice;
        var range = condition.Range;
        var (message, fixText) = GetOrBuildDiagnosticStrings(slice, raw, Config.Utf8Yaml, containsMarker);

        DiagnosticFix? fix = null;
        if (canFix && TryBuildFixEdit(condition, slice, raw, fixText, out var edit))
        {
            fix = new DiagnosticFix(FixDescription, [edit]);
        }

        if (job.HasValue)
        {
            if (fix is { } f)
            {
                AddJobWarning(job, message, range, f);
            }
            else
            {
                AddJobWarning(job, message, range);
            }
        }

        if (step.HasValue)
        {
            if (fix is { } f)
            {
                AddStepWarning(step, message, range, f);
            }
            else
            {
                AddStepWarning(step, message, range);
            }
        }
    }

    /// <summary>Determines whether auto-fix is safe for this condition.</summary>
    private static bool CanOfferAutoFix(ReadOnlySpan<byte> raw, bool containsMarker)
    {
        // Block scalars (trailing newline) — fix would break YAML structure
        if (raw.Length > 0 && raw[raw.Length - 1] is (byte)'\n' or (byte)'\r')
        {
            return false;
        }

        // Multi-line source content (internal newline) — block scalar, fix would break structure
        if (raw.IndexOfAny((byte)'\n', (byte)'\r') >= 0)
        {
            return false;
        }

        // Contains ${{ marker but isn't a clean wrapper — fix would nest markers
        if (containsMarker)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Builds the edit. A quoted condition loses its quotes only when the wrapped value is a
    /// valid plain scalar at that place. Otherwise the quotes and the source text stay, and
    /// <c>${{ }}</c> is written inside the quotes.
    /// </summary>
    private bool TryBuildFixEdit(StringRef condition, Utf8Slice slice, ReadOnlySpan<byte> value, string fixText, out TextEdit edit)
    {
        edit = default;
        var source = Config.Utf8Yaml;
        if (source is null)
        {
            return false;
        }

        if (!condition.Quoted)
        {
            // A plain scalar has no quotes that could keep the wrapper inside a flow collection.
            if (!EndsItsLine(source, slice.Offset + slice.Length))
            {
                return false;
            }

            edit = new TextEdit(slice.Offset, slice.Length, fixText);
            return true;
        }

        // The slice of a quoted scalar is the text between its quotes. A node can also show only
        // the part of that text that is the value (`"a\\"`), and then no edit of the slice is safe.
        var open = slice.Offset - 1;
        var close = slice.Offset + slice.Length;
        if (open < 0
            || close >= source.Length
            || source[open] is not ((byte)'\'' or (byte)'"')
            || source[close] != source[open])
        {
            return false;
        }

        if (IsSafeAsPlainScalar(value) && EndsItsLine(source, close + 1))
        {
            edit = new TextEdit(open, slice.Length + 2, fixText);
            return true;
        }

        var sourceText = System.Text.Encoding.UTF8.GetString(source, slice.Offset, slice.Length);
        edit = new TextEdit(slice.Offset, slice.Length, $"${{{{ {sourceText} }}}}");
        return true;
    }

    // `: ` starts a mapping value and ` #` starts a comment, so a plain scalar cannot hold them.
    // A control character needs an escape, which only a double-quoted scalar has.
    private static bool IsSafeAsPlainScalar(ReadOnlySpan<byte> value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var b = value[i];
            if (b < 0x20 || b == 0x7F)
            {
                return false;
            }

            if (i + 1 < value.Length
                && ((b == (byte)':' && value[i + 1] == (byte)' ') || (b == (byte)' ' && value[i + 1] == (byte)'#')))
            {
                return false;
            }
        }

        return true;
    }

    // In a flow collection `{`, `}`, `[`, `]` and `,` are indicators, and the wrapped value holds
    // `{` and `}`. A scalar in a flow collection is followed by one of them on its line.
    private static bool EndsItsLine(byte[] source, int index)
    {
        while (index < source.Length && source[index] is (byte)' ' or (byte)'\t')
        {
            index++;
        }

        return index >= source.Length || source[index] is (byte)'\n' or (byte)'\r' or (byte)'#';
    }

    private (string Message, string FixText) GetOrBuildDiagnosticStrings(Utf8Slice currentSlice, ReadOnlySpan<byte> value, byte[] utf8Yaml, bool containsMarker)
    {
        // §9: reuse cached strings when the same condition bytes repeat (same file only)
        if (_lastMessage is not null
            && _lastContainsMarker == containsMarker
            && ReferenceEquals(_lastYaml, utf8Yaml)
            && currentSlice.Length == _lastSlice.Length
            && utf8Yaml.AsSpan(currentSlice.Offset, currentSlice.Length)
                .SequenceEqual(utf8Yaml.AsSpan(_lastSlice.Offset, _lastSlice.Length)))
        {
            return (_lastMessage, _lastFixText!);
        }

        // Trim trailing whitespace/newlines (block scalars include trailing \n)
        var rawSpan = value;
        while (rawSpan.Length > 0 && rawSpan[rawSpan.Length - 1] is (byte)'\n' or (byte)'\r' or (byte)' ' or (byte)'\t')
        {
            rawSpan = rawSpan[..^1];
        }

        var rawText = System.Text.Encoding.UTF8.GetString(rawSpan);

        var message = containsMarker
            ? $"if: condition \"{rawText}\" is not properly wrapped in ${{{{ }}}}; use a single ${{{{ expression }}}}"
            : $"if: condition \"{rawText}\" is missing ${{{{ }}}} wrapper; expressions should be wrapped in ${{{{ }}}}";
        var fixText = $"${{{{ {rawText} }}}}";

        _lastYaml = utf8Yaml;
        _lastSlice = currentSlice;
        _lastMessage = message;
        _lastFixText = fixText;
        _lastContainsMarker = containsMarker;

        return (message, fixText);
    }

    private static bool IsBareStatusFunction(ReadOnlySpan<byte> raw)
    {
        return raw.SequenceEqual("always()"u8)
            || raw.SequenceEqual("failure()"u8)
            || raw.SequenceEqual("cancelled()"u8)
            || raw.SequenceEqual("success()"u8);
    }
}
