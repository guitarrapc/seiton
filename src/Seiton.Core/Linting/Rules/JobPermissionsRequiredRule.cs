using Seiton.Core.Parsing.Ast;
using Seiton.Core.Parsing;
using Seiton.Core.Linting.Fixing;
using Seiton.Core.Generated;

namespace Seiton.Core.Linting.Rules;

/// <summary>Requires each job to declare explicit <c>permissions:</c> for least-privilege enforcement.</summary>
public sealed class JobPermissionsRequiredRule() : RuleBase(RuleId.JobPermissionsRequired)
{
    public override string Name => "Job Permissions Required Rule";

    private PermissionsRef _workflowPermissions;

    public override void VisitWorkflowPre(WorkflowRef workflow)
    {
        base.VisitWorkflowPre(workflow);
        _workflowPermissions = workflow.Permissions;
    }

    public override void VisitJobPre(JobRef job)
    {
        if (job.Permissions.HasValue)
        {
            return;
        }

        // Decode the job id into a stack buffer so the diagnostic costs a single string
        // (the message itself) instead of message + intermediate job-id string.
        Span<char> jobIdBuffer = stackalloc char[128];
        var jobId = DecodeChars(job.Id.Slice, jobIdBuffer);
        var message = $"jobs.'{jobId}' does not have permissions defined; set explicit permissions to follow least-privilege principle";
        if (Config.Fix.Enabled && Config.Utf8Yaml is not null && TryBuildPermissionsInsertFix(job, Config.Utf8Yaml, out var fix))
        {
            AddJobWarning(job, message, BuildJobLocation(job), fix);
            return;
        }

        AddJobWarning(job, message);
    }

    private bool TryBuildPermissionsInsertFix(JobRef job, byte[] utf8Yaml, out DiagnosticFix fix)
    {
        fix = default;

        if (utf8Yaml.Length == 0 || Utf8YamlLineHelpers.IsFlowMappingValue(utf8Yaml, job.Id))
        {
            return false;
        }

        // A job-level block replaces the workflow-level one, so the inserted block must keep every workflow-level scope.
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!TryAddWorkflowPermissions(merged))
        {
            return false;
        }

        AddRequiredPermissions(job, merged);

        var jobLine = job.Id.Range.StartLine;
        if (jobLine < 1)
        {
            return false;
        }

        var jobEndLine = job.Range.EndLine;
        if (jobEndLine < jobLine + 1)
        {
            jobEndLine = jobLine + 1;
        }

        var lineStarts = Config.GetLineStarts();
        var parentIndent = FixFormatting.GetLineIndentation(utf8Yaml, lineStarts, jobLine);
        var firstChildLine = FindFirstChildLine(utf8Yaml, lineStarts, jobLine + 1, jobEndLine, parentIndent);
        if (firstChildLine < 0)
        {
            return false;
        }

        var scopeStartLine = Math.Max(1, jobLine + 1);
        var scopeEndLine = Math.Max(scopeStartLine, jobEndLine);
        if (!FixFormatting.TryInferIndentation(
                utf8Yaml,
                lineStarts,
                Config.GetIndentationUnit(),
                firstChildLine,
                parentLineNumber: jobLine,
                scopeStartLine: scopeStartLine,
                scopeEndLine: scopeEndLine,
                out var bodyIndent))
        {
            return false;
        }

        var lineEnding = Config.GetDominantLineEnding();
        var permissionsText = BuildPermissionsText(merged, parentIndent, bodyIndent, lineEnding);

        // The line goes right after the job key. Next to runs-on it would have to find where the value of runs-on ends,
        // and a deeper key, such as a matrix variable, can also be named runs-on.
        var insertOffset = Utf8YamlLineHelpers.FindFirstEntryOffset(utf8Yaml, lineStarts, job.Id);
        if (insertOffset < 0)
        {
            return false;
        }

        var insertText = insertOffset > 0 && utf8Yaml[insertOffset - 1] != (byte)'\n'
            ? lineEnding + permissionsText
            : permissionsText;

        fix = new DiagnosticFix(
            "insert explicit job permissions mapping",
            [new TextEdit(insertOffset, 0, insertText)]);
        return true;
    }

    private static string BuildPermissionsText(Dictionary<string, string> merged, string parentIndent, string bodyIndent, string lineEnding)
    {
        if (merged.Count == 0)
        {
            return bodyIndent + "permissions: {}" + lineEnding;
        }

        // Infer child indent from parentIndent→bodyIndent relationship (add one level)
        var indentUnit = InferIndentUnit(parentIndent, bodyIndent);
        var childIndent = bodyIndent + indentUnit;

        var sb = new System.Text.StringBuilder();
        sb.Append(bodyIndent);
        sb.Append("permissions:");
        sb.Append(lineEnding);
        foreach (var (scope, access) in merged.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            sb.Append(childIndent);
            sb.Append(scope);
            sb.Append(": ");
            sb.Append(access);
            sb.Append(lineEnding);
        }

        return sb.ToString();
    }

    // Copies the workflow-level scopes. Returns false when a job-level block cannot keep their meaning: read-all and
    // write-all, which deny-read-all and deny-write-all replace, and a scope or access that GitHub does not accept.
    private bool TryAddWorkflowPermissions(Dictionary<string, string> merged)
    {
        var permissions = _workflowPermissions;
        if (!permissions.HasValue)
        {
            return true;
        }

        if (permissions.All.HasValue)
        {
            return false;
        }

        if (!permissions.Scopes.HasValue)
        {
            return true;
        }

        foreach (var pair in permissions.Scopes)
        {
            var scope = pair.Value;
            var scopeName = scope.NameText.Decode();
            var value = scope.ValueText.Decode();
            if (!PermissionScopes.IsKnownScope(scopeName)
                || AccessLevel(value) < 0
                || PermissionScopes.GetAllowedValues(scopeName) is not { } allowedValues
                || Array.IndexOf(allowedValues, value) < 0)
            {
                return false;
            }

            Widen(merged, scopeName, value);
        }

        return true;
    }

    private static void AddRequiredPermissions(JobRef job, Dictionary<string, string> merged)
    {
        if (!job.Steps.HasValue)
        {
            return;
        }

        foreach (var step in job.Steps)
        {
            if (step.Exec.Kind != StepExecKind.Action)
            {
                continue;
            }

            var action = step.Exec.AsAction();
            var usesValue = action.Uses.Value;
            if (usesValue.IsEmpty)
            {
                continue;
            }

            if (!PopularActions.TryGet(usesValue, out var spec))
            {
                continue;
            }

            var perms = spec.GetRequiredPermissions();
            for (var i = 0; i < perms.Length; i++)
            {
                var (scope, access) = perms[i];
                Widen(merged, scope, access);
            }
        }
    }

    private static void Widen(Dictionary<string, string> merged, string scope, string access)
    {
        if (!merged.TryGetValue(scope, out var existing) || AccessLevel(access) > AccessLevel(existing))
        {
            merged[scope] = access;
        }
    }

    private static int AccessLevel(string access)
    {
        return access switch
        {
            "none" => 0,
            "read" => 1,
            "write" => 2,
            _ => -1,
        };
    }

    private static string InferIndentUnit(string parentIndent, string bodyIndent)
    {
        // bodyIndent = parentIndent + indentUnit. Derive the unit from the difference.
        if (bodyIndent.Length == 0)
        {
            return "  ";
        }

        if (bodyIndent[0] == '\t')
        {
            if (parentIndent.Length < bodyIndent.Length
                && bodyIndent.StartsWith(parentIndent, StringComparison.Ordinal))
            {
                var tabUnit = bodyIndent[parentIndent.Length..];
                if (tabUnit.Length > 0 && tabUnit.AsSpan().IndexOfAnyExcept('\t') < 0)
                {
                    return tabUnit;
                }
            }

            return "\t";
        }

        if (parentIndent.Length < bodyIndent.Length
            && bodyIndent.StartsWith(parentIndent, StringComparison.Ordinal))
        {
            var spaceUnit = bodyIndent[parentIndent.Length..];
            if (spaceUnit.Length > 0 && spaceUnit.AsSpan().IndexOfAnyExcept(' ') < 0)
            {
                return spaceUnit;
            }
        }

        // Fallback: safer common YAML default
        return "  ";
    }

    private static int FindFirstChildLine(byte[] utf8Yaml, int[] lineStarts, int startLine, int endLine, string parentIndent)
    {
        var currentLine = startLine;
        var pos = Utf8YamlLineHelpers.FindLineStartOffset(utf8Yaml, lineStarts, startLine);

        while (currentLine <= endLine && pos <= utf8Yaml.Length)
        {
            if (pos >= utf8Yaml.Length) break;
            var lineStart = pos;
            while (pos < utf8Yaml.Length && utf8Yaml[pos] != (byte)'\n') pos++;
            var lineEnd = pos;
            if (lineEnd > lineStart && utf8Yaml[lineEnd - 1] == (byte)'\r') lineEnd--;
            if (pos < utf8Yaml.Length) pos++;

            if (IsChildLine(utf8Yaml, lineStart, lineEnd, parentIndent))
                return currentLine;

            currentLine++;
        }
        return -1;
    }

    // True if the line starts with indent, followed immediately by a deeper indentation char (space/tab),
    // and then contains a non-whitespace, non-comment character.
    private static bool IsChildLine(byte[] utf8Yaml, int lineStart, int lineEnd, string parentIndent)
    {
        var lineLen = lineEnd - lineStart;
        if (lineLen == 0) return false;
        // check all-whitespace
        var firstNonWs = lineStart;
        while (firstNonWs < lineEnd && (utf8Yaml[firstNonWs] == (byte)' ' || utf8Yaml[firstNonWs] == (byte)'\t')) firstNonWs++;
        if (firstNonWs >= lineEnd) return false;
        // startsWith parentIndent
        if (lineLen < parentIndent.Length) return false;
        for (var k = 0; k < parentIndent.Length; k++)
            if (utf8Yaml[lineStart + k] != (byte)parentIndent[k]) return false;
        var tailStart = lineStart + parentIndent.Length;
        if (tailStart >= lineEnd) return false;
        var tailByte = utf8Yaml[tailStart];
        if (tailByte != (byte)' ' && tailByte != (byte)'\t') return false;
        // find first non-ws in tail
        var restStart = tailStart;
        while (restStart < lineEnd && (utf8Yaml[restStart] == (byte)' ' || utf8Yaml[restStart] == (byte)'\t')) restStart++;
        return restStart < lineEnd && utf8Yaml[restStart] != (byte)'#';
    }

}
