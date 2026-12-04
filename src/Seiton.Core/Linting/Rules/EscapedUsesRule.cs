using System.Globalization;
using System.Text;
using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Linting.Rules;

/// <summary>
/// Flags a step or job <c>uses:</c> whose YAML value is not its source text, such as <c>"actions/cache@v\x34"</c>.
/// Other rules read <c>uses:</c> as written, so they do not see the reference that GitHub runs.
/// </summary>
public sealed class EscapedUsesRule() : RuleBase(RuleId.EscapedUses)
{
    private const string Help = "write the reference without escapes or line breaks. Other rules read the text as written, so they do not see the reference that GitHub runs";

    public override string Name => "Escaped Uses Rule";

    public override void VisitJobPre(JobRef job)
    {
        var uses = job.WorkflowCall.Uses;
        if (!uses.HasEscapes)
        {
            return;
        }

        AddJobError(job, $"jobs.'{job.Id.Decode()}'.uses value is written with YAML escapes or line breaks; GitHub reads it as '{Display(uses.UnescapedValue)}'", uses.Range, Help);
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

        AddStepError(step, $"uses value is written with YAML escapes or line breaks; GitHub reads it as '{Display(uses.UnescapedValue)}'", uses.Range, Help);
    }

    /// <summary>
    /// Decodes <paramref name="value"/> for a message. A control, format, or line separator character would act on the
    /// terminal or move text, so it is written as a YAML escape (<c>\x1B</c>, <c>\u202E</c>).
    /// </summary>
    private static string Display(ReadOnlySpan<byte> value)
    {
        var text = Encoding.UTF8.GetString(value);
        StringBuilder? builder = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            {
                builder?.Append(c);
                continue;
            }

            builder ??= new StringBuilder(text, 0, i, text.Length + 8);
            builder.Append(c <= 0xFF ? $"\\x{(int)c:X2}" : $"\\u{(int)c:X4}");
        }

        return builder?.ToString() ?? text;
    }
}
