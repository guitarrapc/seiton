using System.Globalization;
using System.Buffers;
using System.Text;
using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Linting.Rules;

/// <summary>
/// Flags a step or job <c>uses:</c> whose YAML value is not its source text, such as <c>"actions/cache@v\x34"</c>.
/// Other rules read <c>uses:</c> as written, so they do not see the reference that GitHub runs.
/// </summary>
public sealed class EscapedUsesRule() : RuleBase(RuleId.EscapedUses)
{
    private const int MaxDisplayLength = 128;
    private const string Help = "write the reference without escapes or line breaks. Other rules read the text as written, so they do not see the reference that GitHub runs";

    public override string Name => "Escaped Uses Rule";

    public override void VisitJobPre(JobRef job)
    {
        var uses = job.WorkflowCall.Uses;
        if (!uses.HasEscapes)
        {
            return;
        }

        AddJobError(job, BuildMessage(uses.UnescapedValue, job.Id), uses.Range, Help);
    }

    public override void VisitStep(StepRef step)
    {
        if (step.Exec.Kind != StepExecKind.Action)
        {
            return;
        }

        var uses = step.Exec.AsAction().Uses;
        if (!uses.HasEscapes)
        {
            return;
        }

        AddStepError(step, BuildMessage(uses.UnescapedValue), uses.Range, Help);
    }

    private static string BuildMessage(ReadOnlySpan<byte> value, StringRef jobId = default)
    {
        // Invalid input can be arbitrarily long, so format only what fits in the preview.
        Span<char> preview = stackalloc char[MaxDisplayLength];
        var prefix = "";
        if (jobId.HasValue)
        {
            var idLength = WritePreview(jobId.Value, preview, out var idTruncation);
            prefix = $"jobs.'{preview[..idLength]}'{idTruncation}.";
        }

        var length = WritePreview(value, preview, out var truncation);
        return $"{prefix}uses value is written with YAML escapes or line breaks; GitHub reads it as '{preview[..length]}'{truncation}";
    }

    private static int WritePreview(ReadOnlySpan<byte> value, Span<char> preview, out string truncation)
    {
        var written = 0;
        while (!value.IsEmpty)
        {
            if (Rune.DecodeFromUtf8(value, out var rune, out var consumed) != OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                consumed = 1;
            }

            var count = WriteDisplayRune(rune, preview[written..]);
            if (count == 0)
            {
                break;
            }

            written += count;
            value = value[consumed..];
        }

        truncation = value.IsEmpty ? "" : " (truncated)";
        return written;
    }

    private static int WriteDisplayRune(Rune rune, Span<char> destination)
    {
        // Escape literal backslashes so they cannot be mistaken for escapes added to the preview.
        if (rune.Value == '\\')
        {
            if (destination.Length < 2) return 0;
            destination[0] = '\\';
            destination[1] = '\\';
            return 2;
        }

        // Control and format characters can change how the diagnostic is rendered.
        if (rune.Value == '\'' || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
        {
            var (marker, digits, format) = rune.Value switch
            {
                <= 0xFF => ('x', 2, "X2"),
                <= 0xFFFF => ('u', 4, "X4"),
                _ => ('U', 8, "X8"),
            };
            if (destination.Length < digits + 2) return 0;
            destination[0] = '\\';
            destination[1] = marker;
            rune.Value.TryFormat(destination[2..], out _, format, CultureInfo.InvariantCulture);
            return digits + 2;
        }

        return rune.TryEncodeToUtf16(destination, out var written) ? written : 0;
    }
}
