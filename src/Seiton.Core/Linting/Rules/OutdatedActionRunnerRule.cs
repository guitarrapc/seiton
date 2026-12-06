using System.Text;
using Seiton.Core.Generated;
using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Linting.Rules;

/// <summary>
/// Reports popular actions that declare a retired JavaScript runtime.
/// Node 16 or older is an error. Node 20 is a warning for GitHub Cloud.
/// The runtime generation of each major comes from <c>maxDeprecatedMajorVersion</c> and <c>maxNode20MajorVersion</c>
/// in <c>data/sources/popular-actions/targets.json</c>.
/// </summary>
public sealed class OutdatedActionRunnerRule() : RuleBase(RuleId.OutdatedActionRunner)
{
    private bool _isGhes;
    // Keep source offsets so checking for a repeat does not allocate a decoded ref.
    private Utf8Slice _lastUsesSlice;
    private string? _lastMessage;

    public override string Name => "Outdated Action Runner Rule";

    public override void SetConfig(LintConfig config)
    {
        base.SetConfig(config);
        _isGhes = !string.IsNullOrEmpty(config.Network.GitHub.GhesApiUrl);
        // A slice points into one source; a new source invalidates it.
        _lastUsesSlice = default;
        _lastMessage = null;
    }

    public override void VisitStep(StepRef step)
    {
        if (step.Exec.Kind != StepExecKind.Action || Config.Utf8Yaml is null)
        {
            return;
        }

        var actionExec = step.Exec.AsAction();
        var usesValue = actionExec.Uses.Value;
        if (usesValue.IsEmpty)
        {
            return;
        }

        if (!PopularActions.TryGet(usesValue, out var spec))
        {
            return;
        }

        // The catalog's latest runtime can differ from the runtime of an older major.
        if (TryExtractMajorVersion(usesValue, out var majorVersion))
        {
            var maxDeprecated = spec.GetMaxDeprecatedMajorVersion();
            if (maxDeprecated > 0 && majorVersion <= maxDeprecated)
            {
                AddStepError(step, GetCachedMessage(actionExec.Uses, "node16 or older"), actionExec.Uses.Range);
                return;
            }

            var maxNode20 = spec.GetMaxNode20MajorVersion();
            if (maxNode20 > 0 && majorVersion <= maxNode20)
            {
                if (!_isGhes)
                {
                    AddStepWarning(step, GetCachedMessage(actionExec.Uses, "node20"), actionExec.Uses.Range);
                }

                return;
            }
        }

        var runsUsing = spec.GetRunsUsing();
        var severity = GetRuntimeSeverity(runsUsing);
        if (severity is null || (_isGhes && severity == DiagnosticSeverity.Warning))
        {
            return;
        }

        var message = GetCachedMessage(actionExec.Uses, runtime: null, runsUsing);
        if (severity == DiagnosticSeverity.Error)
        {
            AddStepError(step, message, actionExec.Uses.Range);
        }
        else
        {
            AddStepWarning(step, message, actionExec.Uses.Range);
        }
    }

    // Leave the catalog runtime as UTF-8 until a new message is needed.
    private string GetCachedMessage(StringRef uses, string? runtime, ReadOnlySpan<byte> runsUsing = default)
    {
        if (_lastMessage is not null && uses.Value.SequenceEqual(_lastUsesSlice.AsSpan(Config.Utf8Yaml)))
        {
            return _lastMessage;
        }

        _lastUsesSlice = uses.Slice;
        _lastMessage = BuildMessage(uses.Decode(), runtime ?? Encoding.UTF8.GetString(runsUsing));
        return _lastMessage;
    }

    private string BuildMessage(string uses, string runtime)
        => _isGhes
            ? $"the runner of \"{uses}\" action is {runtime}. update the action's version to use a runtime supported by your GitHub Enterprise Server version"
            : $"the runner of \"{uses}\" action is {runtime}, which GitHub Actions no longer provides. GitHub runs the action on Node 24 instead. update the action's version to fix this issue";

    /// <summary>
    /// Extracts the major version number from a uses value like "actions/checkout@v3".
    /// Returns false if the version tag is missing, doesn't start with 'v', or isn't a valid number.
    /// </summary>
    internal static bool TryExtractMajorVersion(ReadOnlySpan<byte> usesValue, out int majorVersion)
    {
        majorVersion = 0;
        var atIndex = usesValue.IndexOf((byte)'@');
        if (atIndex < 0 || atIndex + 2 >= usesValue.Length)
        {
            return false;
        }

        var versionPart = usesValue.Slice(atIndex + 1);

        // Must start with 'v' or 'V'
        if (versionPart[0] != (byte)'v' && versionPart[0] != (byte)'V')
        {
            return false;
        }

        versionPart = versionPart.Slice(1);

        // Parse digits until non-digit or end
        var result = 0;
        var hasDigit = false;
        for (var i = 0; i < versionPart.Length; i++)
        {
            var b = versionPart[i];
            if (b is >= (byte)'0' and <= (byte)'9')
            {
                result = result * 10 + (b - (byte)'0');
                hasDigit = true;
            }
            else
            {
                break; // stop at first non-digit (e.g. '.', '-')
            }
        }

        if (!hasDigit)
        {
            return false;
        }

        majorVersion = result;
        return true;
    }

    /// <summary>
    /// Returns the GitHub Cloud severity for a matching retired runtime, or null when no runtime matches.
    /// The catalog stores the value as written in <c>action.yml</c>, so the comparison is exact.
    /// </summary>
    internal static DiagnosticSeverity? GetRuntimeSeverity(ReadOnlySpan<byte> runsUsing)
    {
        if (runsUsing.SequenceEqual("node12"u8) || runsUsing.SequenceEqual("node16"u8))
        {
            return DiagnosticSeverity.Error;
        }

        if (runsUsing.SequenceEqual("node20"u8))
        {
            return DiagnosticSeverity.Warning;
        }

        return null;
    }
}
