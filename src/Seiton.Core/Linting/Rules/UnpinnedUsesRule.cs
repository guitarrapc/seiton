using System.Buffers;
using System.Text;
using Seiton.Core.Linting.Lockfile;
using Seiton.Core.Linting.PinRemediation;
using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

using static Seiton.Core.Linting.ActionRefHelpers;
using static Seiton.Core.Parsing.SpanHelpers;

namespace Seiton.Core.Linting.Rules;

/// <summary>Flags action references not pinned to a full commit SHA.</summary>
public sealed class UnpinnedUsesRule() : RuleBase(RuleId.UnpinnedUses)
{
    private static readonly string s_createLockfileHelp =
        $"from the repository root, run '{LockfileCommand.Build()}' to lock actions in {ActionsLockfile.RelativePath}";

    // Cache last-produced "not pinned" message and decoded text to avoid repeated string allocation
    // for the same action ref (common: all steps use the same action)
    private Utf8Slice _lastUnpinnedStepUsesSlice;
    private string? _lastUnpinnedStepMessage;
    private string? _lastDecodedUsesText;

    private IgnoreEntry[] _ignoreEntries = [];

    // Track owners for which we have already emitted a help hint (once per owner per workflow).
    // Two-level cache: fast byte-span check for the last owner (hot path), HashSet for multi-owner (rare).
    private readonly HashSet<string> _hintedOwners = new(StringComparer.OrdinalIgnoreCase);
    private byte[]? _lastHintedOwnerBytes;

    private bool _isWorkflow;
    private bool _lockfileHelpEmitted; // once per workflow
    private string? _lockedStepHelp;

    // The last message of a step in a file that the lockfile manages (same reason as _lastUnpinnedStepMessage).
    private Utf8Slice _lastLockedStepUsesSlice;
    private string? _lastLockedStepMessage;

    public override string Name => "Unpinned Uses Rule";

    public override void SetConfig(LintConfig config)
    {
        base.SetConfig(config);
        var ruleConfig = config.GetRuleConfig(Id);
        var ignoreActions = ruleConfig?.IgnoreActions;
        if (ignoreActions is { Count: > 0 })
        {
            _ignoreEntries = new IgnoreEntry[ignoreActions.Count];
            for (var i = 0; i < ignoreActions.Count; i++)
            {
                var rule = ignoreActions[i];
                var patternBytes = Encoding.UTF8.GetBytes(NormalizeAsciiLower(rule.Pattern));
                byte[][]? refsBytes = null;
                if (rule.Refs is { Count: > 0 })
                {
                    refsBytes = new byte[rule.Refs.Count][];
                    for (var j = 0; j < rule.Refs.Count; j++)
                    {
                        refsBytes[j] = Encoding.UTF8.GetBytes(rule.Refs[j]);
                    }
                }

                _ignoreEntries[i] = new IgnoreEntry(patternBytes, refsBytes);
            }
        }
        else
        {
            _ignoreEntries = [];
        }
    }

    public override void VisitWorkflowPre(WorkflowRef workflow)
    {
        base.VisitWorkflowPre(workflow);
        _isWorkflow = true;
        ResetFileState();
    }

    public override void VisitActionMetadataPre(ActionMetadataRef metadata)
    {
        base.VisitActionMetadataPre(metadata);
        _isWorkflow = false;
        ResetFileState();
    }

    private void ResetFileState()
    {
        // Clear per-source cache — slice offsets are invalid across different source bytes.
        _lastUnpinnedStepUsesSlice = default;
        _lastUnpinnedStepMessage = null;
        _lastDecodedUsesText = null;
        _hintedOwners.Clear();
        _lastHintedOwnerBytes = null;
        _lockfileHelpEmitted = false;
        _lockedStepHelp = null;
        _lastLockedStepUsesSlice = default;
        _lastLockedStepMessage = null;
    }

    public override void VisitJobPre(JobRef job)
    {
        var workflowCall = job.WorkflowCall;
        if (!workflowCall.HasValue || Config.Utf8Yaml is null)
        {
            return;
        }

        var uses = workflowCall.Uses.Value;
        var usesLocation = BuildUsesLocation(workflowCall);
        if (IsLocalReusableWorkflowUses(uses))
        {
            if (uses.IndexOf((byte)'@') >= 0)
            {
                var localJobId = job.Id.Decode();
                var localRefLocation = BuildRefLocation(workflowCall.Uses.Slice, uses, Config.Utf8Yaml, usesLocation);
                AddJobWarning(
                    job,
                    $"jobs.'{localJobId}'.uses local reusable workflow reference must not contain '@ref'",
                    localRefLocation);
            }

            return;
        }

        // ../ prefix is not valid for reusable workflows (only ./ is allowed).
        // ReusableWorkflowRule owns this diagnostic; silently return to avoid double-reporting.
        if (uses.StartsWith("../"u8))
        {
            return;
        }

        if (!TryParseRemoteUses(uses, out var parsedJob))
        {
            var formatJobId = job.Id.Decode();
            var invalidUsesText = workflowCall.Uses.Decode();
            AddJobError(
                job,
                $"jobs.'{formatJobId}'.uses '{invalidUsesText}' has invalid reference format; expected owner/repo/path@ref",
                usesLocation);
            return;
        }

        if (IsFullCommitSha(parsedJob.Ref))
        {
            return;
        }

        if (IsIgnoredAction(parsedJob.ActionPath, parsedJob.Ref))
        {
            if (Config.Verbose)
            {
                var ignoredUsesText = workflowCall.Uses.Decode();
                AddJobInfo(job, $"ignored '{ignoredUsesText}' (matched ignore-actions pattern)", usesLocation);
            }

            return;
        }

        var jobId = job.Id.Decode();
        var usesText = workflowCall.Uses.Decode();
        var url = ActionRefHelpers.BuildGitHubUrl(usesText);
        var urlSuffix = url is not null ? $". see {url}" : "";
        var help = BuildOwnerHintOnce(parsedJob.ActionPath);
        var usesRefLocation = BuildRefLocation(workflowCall.Uses.Slice, uses, Config.Utf8Yaml, usesLocation);
        AddJobWarning(job, $"jobs.'{jobId}'.uses '{usesText}' is not pinned to a full-length commit SHA{urlSuffix} (fixable with --fix --enable-pin-network)", usesRefLocation, PinDiagnosticMetadata.ForUsesRef(usesText), help);
    }

    public override void VisitStep(StepRef step)
    {
        if (step.Exec.Kind != StepExecKind.Action || Config.Utf8Yaml is null)
        {
            return;
        }

        var actionExec = step.Exec.AsAction();
        var usesRef = actionExec.Uses;
        var uses = usesRef.UnescapedValue;
        if (uses.Length == 0)
        {
            // Empty uses value: the parser already reported an error for this step.
            return;
        }
        var usesLocation = actionExec.UsesKeyRange ?? actionExec.Uses.Range;
        if (uses.StartsWith("docker://"u8))
        {
            if (uses.Length <= "docker://"u8.Length)
            {
                AddStepError(step, "'docker://' must include an image reference", usesLocation);
            }
            else if (uses[^1] == (byte)':')
            {
                // Tag portion is empty: "docker://image:" → flag it
                var imageDisplay = Encoding.UTF8.GetString(uses);
                // Remove trailing colon for display (matches actionlint format)
                if (imageDisplay.EndsWith(':'))
                {
                    imageDisplay = imageDisplay[..^1];
                }

                AddStepError(step, $"tag of Docker action should not be empty: \"{imageDisplay}\"", usesLocation);
            }

            return;
        }

        if (IsLocalActionUses(uses))
        {
            if (IsSelfRepositoryUses(uses)
                && !string.IsNullOrEmpty(Config.Network.GitHub.GhesApiUrl))
            {
                AddStepError(
                    step,
                    "self-repository references beginning with '$/' are not available on GitHub Enterprise Server",
                    usesLocation);
                return;
            }

            if (uses.IndexOf((byte)'@') >= 0)
            {
                AddStepWarning(step, "local action uses must not contain '@ref'", BuildRefLocation(usesRef, uses, usesLocation));
                return;
            }

            ValidateLocalActionResolution(step, uses, usesLocation);
            return;
        }

        if (!TryParseRemoteUses(uses, out var parsedStep))
        {
            var invalidUsesText = Encoding.UTF8.GetString(uses);
            AddStepError(
                step,
                $"'{invalidUsesText}' has invalid reference format; expected owner/repo[/path]@ref",
                usesLocation);
            return;
        }

        if (IsFullCommitSha(parsedStep.Ref))
        {
            return;
        }

        if (IsIgnoredAction(parsedStep.ActionPath, parsedStep.Ref))
        {
            if (Config.Verbose)
            {
                var ignoredUsesText = Encoding.UTF8.GetString(uses);
                AddStepInfo(step, $"ignored '{ignoredUsesText}' (matched ignore-actions pattern)", usesLocation);
            }

            return;
        }

        var workflowLock = Config.GetWorkflowLock(_isWorkflow);
        if (IsManagedByLockfile(workflowLock) && TryCheckLockedStep(step, actionExec.Uses, uses, parsedStep, workflowLock, usesLocation))
        {
            return;
        }

        var message = GetUnpinnedStepMessage(usesRef, uses, parsedStep, out var sourceText);
        var help = BuildOwnerHintOnce(parsedStep.ActionPath);
        var usesRefLocation = BuildRefLocation(usesRef, uses, usesLocation);
        if (workflowLock.Status is not (WorkflowLockStatus.NoLockfile or WorkflowLockStatus.NotOnboarded) || !WorkflowLock.CanCover(uses))
        {
            if (sourceText is not null)
            {
                AddStepWarning(step, message, usesRefLocation, PinDiagnosticMetadata.ForUsesRef(sourceText), help);
            }
            else
            {
                AddStepWarning(step, message, usesRefLocation, help);
            }

            return;
        }

        // Without a lockfile the command locks every workflow, so it names none.
        var lockTarget = workflowLock.Status == WorkflowLockStatus.NotOnboarded ? workflowLock.WorkflowPath! : string.Empty;
        var metadata = sourceText is not null ? PinDiagnosticMetadata.ForUsesRefAndLockfile(sourceText, lockTarget) : PinDiagnosticMetadata.ForLockfile(lockTarget);
        if (_lockfileHelpEmitted)
        {
            AddStepWarning(step, message, usesRefLocation, metadata, help);
            return;
        }

        _lockfileHelpEmitted = true;
        var lockHelp = workflowLock.Status == WorkflowLockStatus.NotOnboarded
            ? $"from the repository root, run '{LockfileCommand.Build(lockTarget)}' to add this workflow to {ActionsLockfile.RelativePath}"
            : s_createLockfileHelp;
        AddStepWarning(
            step,
            message,
            usesRefLocation,
            metadata,
            help is null ? lockHelp : $"{help}. {lockHelp}");
    }

    private static bool IsManagedByLockfile(in WorkflowLock workflowLock)
        => workflowLock.Status is WorkflowLockStatus.Onboarded or WorkflowLockStatus.ActionMetadata or WorkflowLockStatus.Unusable;

    /// <summary>
    /// Handles a step whose ref the lockfile records, or may record. A report carries no uses-ref: a SHA needs a
    /// lockfile entry of its own, so pinning would make the file disagree with the lockfile.
    /// Returns <c>false</c> when the lockfile does not concern the step.
    /// </summary>
    private bool TryCheckLockedStep(StepRef step, StringRef uses, ReadOnlySpan<byte> usesValue, ParsedActionRef parsed, in WorkflowLock workflowLock, TextRange usesLocation)
    {
        var isCovered = workflowLock.Covers(usesValue);
        if (isCovered && workflowLock.Status == WorkflowLockStatus.Onboarded)
        {
            if (Config.Verbose)
            {
                AddStepInfo(step, $"ignored '{Encoding.UTF8.GetString(usesValue)}' (locked by {ActionsLockfile.RelativePath})", usesLocation);
            }

            return true;
        }

        if (!isCovered && workflowLock.Status == WorkflowLockStatus.ActionMetadata)
        {
            return false;
        }

        // The help is on every report, because suppression can remove any of them.
        var message = GetLockedStepMessage(uses, usesValue, workflowLock.Status);
        var location = BuildRefLocation(uses.Slice, uses.SourceIndexOf(parsed.ActionPath.Length), Config.Utf8Yaml!, usesLocation);
        if (workflowLock.Status == WorkflowLockStatus.Onboarded && !WorkflowLock.CanCover(usesValue))
        {
            AddStepWarning(step, message, location, "Seiton does not match this form of reference with the lockfile. Use owner/repo[/path]@ref with a short tag or branch name");
            return true;
        }

        var help = _lockedStepHelp ??= BuildLockedStepHelp(workflowLock);
        if (workflowLock.Status == WorkflowLockStatus.Onboarded)
        {
            AddStepWarning(step, message, location, PinDiagnosticMetadata.ForLockfile(workflowLock.WorkflowPath!), help);
        }
        else
        {
            AddStepWarning(step, message, location, help);
        }

        return true;
    }

    private static string BuildLockedStepHelp(in WorkflowLock workflowLock) => workflowLock.Status switch
    {
        WorkflowLockStatus.Onboarded =>
            $"from the repository root, run '{LockfileCommand.Build(workflowLock.WorkflowPath!)}' to lock it. GitHub fails the run of a workflow in the lockfile when one of its actions has no entry",
        WorkflowLockStatus.ActionMetadata =>
            $"{ActionsLockfile.RelativePath} records this ref. A workflow in it that calls this action needs an entry for the SHA as well. Call the action as '$/', pin the ref, and run '{LockfileCommand.ForUnknownWorkflow}' for that workflow in the same change",
        _ => $"{ActionsLockfile.RelativePath} cannot be used: {workflowLock.Error}. {BuildUnusableLockfileAdvice(workflowLock)}",
    };

    private static string BuildUnusableLockfileAdvice(in WorkflowLock workflowLock) => workflowLock.VersionError switch
    {
        ActionsLockfileVersionError.Newer => "Update Seiton to read it",
        ActionsLockfileVersionError.Older =>
            $"From the repository root, run '{(workflowLock.WorkflowPath is { } path ? LockfileCommand.Build(path) : LockfileCommand.ForUnknownWorkflow)}' to upgrade it",
        _ => "From the repository root, run 'gh actions-lock --verify' to check it",
    };

    private string GetLockedStepMessage(StringRef uses, ReadOnlySpan<byte> usesValue, WorkflowLockStatus status)
    {
        // A value with escapes is not kept, because another scalar with the same source text can be another value.
        var usesSlice = uses.Slice;
        if (!uses.HasEscapes
            && _lastLockedStepMessage is not null
            && usesSlice.Length == _lastLockedStepUsesSlice.Length
            && usesSlice.AsSpan(Config.Utf8Yaml!).SequenceEqual(_lastLockedStepUsesSlice.AsSpan(Config.Utf8Yaml!)))
        {
            return _lastLockedStepMessage;
        }

        var usesText = Encoding.UTF8.GetString(usesValue);
        var url = ActionRefHelpers.BuildGitHubUrl(usesText);
        var urlSuffix = url is not null ? $". see {url}" : "";
        var lockState = status switch
        {
            WorkflowLockStatus.Onboarded => $" and is not covered for this workflow by {ActionsLockfile.RelativePath}",
            WorkflowLockStatus.Unusable => $" and {ActionsLockfile.RelativePath} cannot be used",
            _ => $" but is recorded in {ActionsLockfile.RelativePath}",
        };
        var message = $"'{usesText}' is not pinned to a full-length commit SHA{lockState}{urlSuffix}";
        if (!uses.HasEscapes)
        {
            _lastLockedStepUsesSlice = usesSlice;
            _lastLockedStepMessage = message;
        }

        return message;
    }

    /// <summary>
    /// Returns a config-snippet help hint for the given action path's owner, or null if the owner
    /// has already been hinted in this workflow run (deduplication).
    /// Uses a two-level cache: fast byte-span check for the common repeated-owner case,
    /// then HashSet fallback for multi-owner workflows.
    /// </summary>
    private string? BuildOwnerHintOnce(ReadOnlySpan<byte> actionPath)
    {
        if (!TryParseOwnerRepoSegments(actionPath, out var ownerSpan, out _))
        {
            return null;
        }

        // Fast path: if the owner bytes match the last-seen owner, skip entirely (zero allocation)
        if (_lastHintedOwnerBytes is not null
            && ownerSpan.Length == _lastHintedOwnerBytes.Length
            && ownerSpan.SequenceEqual(_lastHintedOwnerBytes))
        {
            return null;
        }

        // Slow path: materialize owner string for HashSet check (case-insensitive dedup)
        var owner = Encoding.UTF8.GetString(ownerSpan);
        if (!_hintedOwners.Add(owner))
        {
            // Already hinted (different case variant) — update last-seen cache to avoid future allocs
            _lastHintedOwnerBytes = ownerSpan.ToArray();
            return null;
        }

        // First time seeing this owner — cache bytes and build hint
        _lastHintedOwnerBytes = ownerSpan.ToArray();
        return $"to ignore this owner, add to .github/seiton.yaml: rules: {{ unpinned-uses: {{ ignore-actions: [{{ owner: \"{owner}/*\" }}] }} }}";
    }

    private static bool HasSameOwnerRepoAndRef(ReadOnlySpan<byte> source, ParsedActionRef value)
        => TryParseRemoteUses(source, out var parsed)
            && parsed.Ref.SequenceEqual(value.Ref)
            && TryParseOwnerRepoSegments(parsed.ActionPath, out var owner, out var repo)
            && TryParseOwnerRepoSegments(value.ActionPath, out var valueOwner, out var valueRepo)
            && owner.SequenceEqual(valueOwner)
            && repo.SequenceEqual(valueRepo);

    /// <summary>
    /// Returns the message, which names the YAML value, and in <paramref name="sourceText"/> the source text that a pin fix
    /// edits, or null when the value has no pin fix.
    /// </summary>
    private string GetUnpinnedStepMessage(StringRef usesRef, ReadOnlySpan<byte> uses, ParsedActionRef parsed, out string? sourceText)
    {
        // A message is kept for equal source text. A value with escapes is not kept, because another scalar with the same
        // source text can be another value.
        if (usesRef.HasEscapes)
        {
            // A pin fix edits the source text and resolves the owner, repository and ref written there. They must be the
            // owner, repository and ref of the value.
            sourceText = HasSameOwnerRepoAndRef(usesRef.Value, parsed) ? Decode(usesRef.Slice) : null;
            return FormatUnpinnedStepMessage(Encoding.UTF8.GetString(uses), isPinnable: sourceText is not null);
        }

        var usesSlice = usesRef.Slice;
        if (_lastUnpinnedStepMessage is not null
            && usesSlice.Offset == _lastUnpinnedStepUsesSlice.Offset
            && usesSlice.Length == _lastUnpinnedStepUsesSlice.Length)
        {
            sourceText = _lastDecodedUsesText!;
            return _lastUnpinnedStepMessage;
        }

        // Different slice — check content equality for same-text-different-position
        if (_lastUnpinnedStepMessage is not null
            && Config.Utf8Yaml is not null
            && usesSlice.Length == _lastUnpinnedStepUsesSlice.Length
            && usesSlice.AsSpan(Config.Utf8Yaml).SequenceEqual(_lastUnpinnedStepUsesSlice.AsSpan(Config.Utf8Yaml)))
        {
            _lastUnpinnedStepUsesSlice = usesSlice;
            sourceText = _lastDecodedUsesText!;
            return _lastUnpinnedStepMessage;
        }

        sourceText = Decode(usesSlice);
        var msg = FormatUnpinnedStepMessage(sourceText, isPinnable: true);
        _lastUnpinnedStepUsesSlice = usesSlice;
        _lastUnpinnedStepMessage = msg;
        _lastDecodedUsesText = sourceText;
        return msg;
    }

    private static string FormatUnpinnedStepMessage(string usesText, bool isPinnable)
    {
        var url = ActionRefHelpers.BuildGitHubUrl(usesText);
        var urlSuffix = url is not null ? $". see {url}" : "";
        var fixable = isPinnable ? " (fixable with --fix --enable-pin-network)" : "";
        return $"'{usesText}' is not pinned to a full-length commit SHA{urlSuffix}{fixable}";
    }

    /// <summary>The range from the <c>@</c> of a step's <paramref name="uses"/>, which is its YAML value, to the end of its source text.</summary>
    private TextRange BuildRefLocation(StringRef usesRef, ReadOnlySpan<byte> uses, TextRange fallback)
    {
        var at = uses.LastIndexOf((byte)'@');
        if (at < 0 || at + 1 >= uses.Length)
        {
            return fallback;
        }

        return BuildRefLocation(usesRef.Slice, usesRef.SourceIndexOf(at), Config.Utf8Yaml!, fallback);
    }

    private TextRange BuildRefLocation(Utf8Slice usesValue, ReadOnlySpan<byte> uses, byte[] source, TextRange fallback)
    {
        var at = uses.LastIndexOf((byte)'@');
        if (at < 0 || at + 1 >= uses.Length)
        {
            return fallback;
        }

        return BuildRefLocation(usesValue, at, source, fallback);
    }

    private TextRange BuildRefLocation(Utf8Slice usesValue, int at, byte[] source, TextRange fallback)
    {
        var startOffset = usesValue.Offset + at;
        var endOffset = usesValue.Offset + usesValue.Length;
        if (startOffset < 0 || endOffset > source.Length || startOffset >= endOffset)
        {
            return fallback;
        }

        var lineStarts = Config.GetLineStarts();
        var (startLine, startColumn) = ExpressionScanHelpers.OffsetToLineColumn(lineStarts, startOffset);
        var (endLine, endColumn) = ExpressionScanHelpers.OffsetToLineColumn(lineStarts, endOffset);

        return new TextRange(
            Start: startOffset,
            Length: endOffset - startOffset,
            StartLine: startLine,
            StartColumn: startColumn,
            EndLine: endLine,
            EndColumn: endColumn);
    }

    private void ValidateLocalActionResolution(StepRef step, ReadOnlySpan<byte> uses, TextRange location)
    {
        if (string.IsNullOrEmpty(Config.FilePath)
            || !Path.IsPathFullyQualified(Config.FilePath)
            || !File.Exists(Config.FilePath))
        {
            return;
        }

        var relativePath = Encoding.UTF8.GetString(uses);
        var repositoryRoot = ActionRefHelpers.IsSelfRepositoryUses(uses) ? Config.GetRepositoryRoot() ?? string.Empty : null;
        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(Config.FilePath, relativePath, repositoryRoot);
        if (string.IsNullOrEmpty(baseDirectory))
        {
            return;
        }

        var resolvedPath = ActionRefHelpers.NormalizeFullPath(baseDirectory, relativePath);
        if (resolvedPath is null)
        {
            if (ActionRefHelpers.IsSelfRepositoryUses(uses))
            {
                AddStepError(step, $"invalid self-repository action path '{relativePath}'", location);
            }

            return;
        }

        if (!Directory.Exists(resolvedPath))
        {
            AddStepWarning(step, $"local action path '{relativePath}' does not exist", location);
            return;
        }

        var hasMetadata = File.Exists(Path.Combine(resolvedPath, "action.yml"))
            || File.Exists(Path.Combine(resolvedPath, "action.yaml"));

        if (!hasMetadata)
        {
            AddStepWarning(step, $"local action path '{relativePath}' is missing action.yml or action.yaml", location);
        }
    }

    private bool IsIgnoredAction(ReadOnlySpan<byte> actionPath, ReadOnlySpan<byte> actionRef)
    {
        if (_ignoreEntries.Length == 0)
        {
            return false;
        }

        if (!TryParseOwnerRepoSegments(actionPath, out var owner, out var repo))
        {
            return false;
        }

        var need = owner.Length + 1 + repo.Length;
        Span<byte> scratch = stackalloc byte[need <= 128 ? need : 0];
        byte[]? rented = null;
        if (need > 128)
        {
            rented = ArrayPool<byte>.Shared.Rent(need);
            scratch = rented.AsSpan(0, need);
        }

        try
        {
            // Write ASCII-lowercased owner/repo key directly (avoids re-parsing in TryGetOwnerRepoPolicyKey)
            var o = 0;
            for (var i = 0; i < owner.Length; i++)
            {
                var b = owner[i];
                scratch[o++] = b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;
            }

            scratch[o++] = (byte)'/';
            for (var i = 0; i < repo.Length; i++)
            {
                var b = repo[i];
                scratch[o++] = b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;
            }

            return MatchAnyIgnoreEntry(scratch[..need], actionRef);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private bool MatchAnyIgnoreEntry(ReadOnlySpan<byte> ownerRepoKeyUtf8, ReadOnlySpan<byte> actionRef)
    {
        for (var i = 0; i < _ignoreEntries.Length; i++)
        {
            ref readonly var entry = ref _ignoreEntries[i];
            if (!WildcardMatchUsesPolicy(ownerRepoKeyUtf8, entry.PatternUtf8))
            {
                continue;
            }

            // Owner-only entry (Refs is null): ignore all refs
            if (entry.RefsUtf8 is null)
            {
                return true;
            }

            // Ref-conditional entry: check if action ref matches any configured ref (case-sensitive exact match)
            for (var j = 0; j < entry.RefsUtf8.Length; j++)
            {
                if (actionRef.SequenceEqual(entry.RefsUtf8[j]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Internal ignore entry: pre-encoded pattern and optional ref constraints.</summary>
    private readonly struct IgnoreEntry(byte[] patternUtf8, byte[][]? refsUtf8)
    {
        public readonly byte[] PatternUtf8 = patternUtf8;
        public readonly byte[][]? RefsUtf8 = refsUtf8;
    }
}
