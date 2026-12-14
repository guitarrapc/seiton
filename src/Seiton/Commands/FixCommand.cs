using Seiton.Cli;
using Seiton.Config;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Fixing;
using Seiton.Core.Linting.OnlineAudit;
using Seiton.Core.Linting.PinRemediation;
using Seiton.Core.Parsing;
using Seiton.Output;

namespace Seiton.Commands;

internal static class FixCommand
{
    public static async Task<int> RunAsync(
        string[] files,
        string? config,
        string stdinFilename,
        string[] ignore,
        string? minSeverity,
        OutputFormat format,
        bool oneline,
        ColorMode color,
        bool noColor,
        VerboseLevel verboseLevel,
        bool dryRun,
        bool check,
        bool enablePinNetwork,
        bool enableImageNetwork,
        bool includeActions,
        bool skipAgenticWorkflows = false,
        bool showDiff = false,
        bool formatExplicitlySet = false,
        TextWriter? output = null,
        TextWriter? error = null,
        IActionRefResolver? onlineRefResolver = null)
    {
        var outputWriter = output ?? Console.Out;
        var errorWriter = error ?? Console.Error;
        var resolvedFormat = CliConfigBridge.ResolveOutputFormat(format, formatExplicitlySet);
        if (resolvedFormat is OutputFormat.FlowJson or OutputFormat.FlowMermaid)
        {
            var name = resolvedFormat == OutputFormat.FlowJson ? "flow-json" : "flow-mermaid";
            errorWriter.WriteLine($"{name} is not supported in fix mode; use 'seiton check --format {name}'");
            return ExitCode.InvalidOptions;
        }

        GitHubStepSummaryWriter.Reset();
        var colorEnabled = CliConfigBridge.ResolveColorEnabled(color, noColor);

        // Resolve config
        ConfigPathResolution configResolution;
        try
        {
            configResolution = CliConfigBridge.ResolveConfigPath(config);
        }
        catch (FileNotFoundException ex)
        {
            errorWriter.WriteLine(ex.Message);
            return ExitCode.FatalError;
        }

        var configPath = configResolution.Path;
        var (lintConfig, configDiags) = CliConfigBridge.LoadConfig(configPath, enablePinNetwork, enableImageNetwork);
        if (CheckCommand.HasConfigErrors(configDiags, resolvedFormat, colorEnabled, oneline, errorWriter))
            return ExitCode.FatalError;

        var skipAgentic = skipAgenticWorkflows || lintConfig?.Discovery.SkipAgenticWorkflows == true;
        var verboseLogger = VerboseLogger.Create(verboseLevel, errorWriter);

        if (verboseLevel >= VerboseLevel.Summary)
        {
            lintConfig ??= new LintConfig();
            lintConfig.Verbose = true;
        }

        if (verboseLogger.IsEnabled)
            verboseLogger.Log("config", configResolution.FormatVerboseMessage());

        // Resolve input files
        string[] resolvedFiles;
        try
        {
            resolvedFiles = InputDiscovery.ResolveFiles(files, includeActions, verboseLogger, skipAgentic);
        }
        catch (FileNotFoundException ex)
        {
            errorWriter.WriteLine(ex.Message);
            return ExitCode.FatalError;
        }

        if (resolvedFiles.Length == 0 && !files.Contains("-"))
        {
            errorWriter.WriteLine(includeActions ? "no workflow/action files found" : "no workflow files found");
            return ExitCode.Success;
        }

        // Before any lookup or edit, so that an input the command cannot take fails as such.
        if (resolvedFiles.Contains("-"))
        {
            errorWriter.WriteLine("fix: stdin not supported for fix command");
            return ExitCode.InvalidOptions;
        }

        // Build pin remediation engine if network pin/image resolution is enabled.
        // CLI flags override config; config is used as fallback.
        // GitHub and OCI use separate HttpClients: GitHub bearer calls only follow same-origin redirects;
        // registry clients may rely on cross-origin redirects (e.g. auth challenges).
        PinRemediationEngine? pinRemediation = null;
        HttpClient? githubHttpClient = null;
        HttpClient? ociHttpClient = null;
        var effectivePinNetwork = enablePinNetwork || (lintConfig?.Fix.Pinning.EnableNetwork ?? false);
        var effectiveImageNetwork = enableImageNetwork || (lintConfig?.Fix.Images.EnableNetwork ?? false);
        var trustedGhesApiUrl = CliConfigBridge.ResolveTrustedGhesApiUrl();
        var hasOnlineRule = lintConfig is not null && OnlineAuditSession.HasRefResolutionRule(lintConfig);
        if ((effectivePinNetwork || hasOnlineRule)
            && CliConfigBridge.GetUntrustedGhesHostError(lintConfig, trustedGhesApiUrl) is { } hostError)
        {
            errorWriter.WriteLine(hostError);
            return ExitCode.FatalError;
        }

        if (verboseLogger.IsEnabled)
        {
            WriteEffectiveNetworkConfig(verboseLogger,
                enablePinNetwork, enableImageNetwork,
                lintConfig?.Fix.Pinning,
                lintConfig?.Fix.Images);
        }

        if (effectivePinNetwork || effectiveImageNetwork)
        {
            githubHttpClient = effectivePinNetwork ? GitHubApiHttpClientFactory.CreateForGitHubApi() : null;
            ociHttpClient = effectiveImageNetwork ? new HttpClient() : null;
            var networkConfig = lintConfig?.Network ?? new NetworkConfig();
            var pinningConfig = lintConfig?.Fix.Pinning ?? new FixPinningConfig();
            var imagesConfig = lintConfig?.Fix.Images ?? new FixImagesConfig();
            var requestTimeout = networkConfig.TimeoutSeconds > 0 ? TimeSpan.FromSeconds(networkConfig.TimeoutSeconds) : (TimeSpan?)null;

            IActionShaResolver? shaResolver = effectivePinNetwork
                ? new GitHubActionShaResolver(githubHttpClient!, pinningConfig, networkConfig.GitHub, trustedGhesApiUrl, requestTimeout)
                : null;
            IImageDigestResolver? imageResolver = effectiveImageNetwork
                ? new OciImageDigestResolver(ociHttpClient!, imagesConfig, requestTimeout)
                : null;

            pinRemediation = new PinRemediationEngine(
                shaResolver,
                imageResolver,
                pinningConfig,
                imagesConfig,
                networkConfig);
        }

        try
        {
            var engine = new LintEngine();
            var allDiagnostics = new List<Diagnostic>();
            Dictionary<string, byte[]>? sourceMap = resolvedFormat.UsesRichTextOutput() && !oneline ? new(StringComparer.Ordinal) : null;
            var hasPrintedDiff = false;
            var totalSuppressed = 0;
            Dictionary<string, int>? suppressedByRule = null;
            var excludedCount = 0;
            List<string>? excludedFiles = verboseLogger.IsEnabled ? [] : null;
            var workflowRuleSummaryLogged = false;
            var actionRuleSummaryLogged = false;
            var totalStart = verboseLogger.GetTimestamp();
            var modifiedFileCount = 0;
            var fixAttemptedFileCount = 0;

            // Track per-file fix counts for the fix summary.
            // Key: filePath, Value: number of fixes applied.
            List<(string FilePath, int FixedCount)>? fixedFiles = null;
            Dictionary<string, int>? fixedByRule = verboseLevel >= VerboseLevel.Summary
                ? new Dictionary<string, int>(StringComparer.Ordinal)
                : null;

            // Fix command always builds fixes; enable fix construction for all Check() calls.
            var fixEnabledLintConfig = new LintConfig
            {
                Rules = lintConfig?.Rules,
                Exclusions = lintConfig?.Exclusions,
                Fix = (lintConfig?.Fix ?? new FixConfig()) with { Enabled = true },
                Network = lintConfig?.Network ?? new NetworkConfig(),
                Output = lintConfig?.Output ?? new OutputConfig(),
                Verbose = lintConfig?.Verbose ?? false,
                ConfigFilePath = lintConfig?.ConfigFilePath,
            };

            // Online rules need their targets resolved before the lint that reports on them.
            using var onlineAudit = OnlineAuditSession.Create(fixEnabledLintConfig, onlineRefResolver, trustedGhesApiUrl);
            if (onlineAudit is not null)
            {
                // The final lint of each file resolves the refs that this preparation did not see.
                _ = await onlineAudit.PrepareAsync(resolvedFiles, fixEnabledLintConfig, verboseLogger);
                fixEnabledLintConfig.OnlineAudit = onlineAudit.Results;
            }

            for (var i = 0; i < resolvedFiles.Length; i++)
            {
                var filePath = resolvedFiles[i];
                var utf8Yaml = File.ReadAllBytes(filePath);
                sourceMap?.TryAdd(filePath, utf8Yaml);

                if (ExclusionMatcher.IsFileFullyExcluded(lintConfig?.Exclusions, filePath))
                {
                    excludedCount++;
                    excludedFiles?.Add(filePath);
                }

                if (verboseLogger.LogFileProgress)
                {
                    verboseLogger.Log($"fixing {filePath}...");
                }

                // Check the file. Copy diagnostics immediately so they remain valid
                // even after the owned lint result is disposed before async work.
                OwnedDiagnostics lintDiagnostics;
                var fileStart = verboseLogger.GetTimestamp();
                {
                    using var handle = engine.Check(utf8Yaml, filePath, fixEnabledLintConfig);
                    lintDiagnostics = handle.CopyDiagnostics();
                    if (verboseLogger.IsEnabled)
                    {
                        CheckCommand.AccumulateSuppression(handle.SuppressionSummary, ref totalSuppressed, ref suppressedByRule);
                    }
                    else
                    {
                        totalSuppressed += handle.SuppressionSummary.TotalSuppressed;
                    }

                    if (verboseLogger.IsEnabled)
                    {
                        if (handle.DocumentKind != DocumentKind.Unknown
                            && !CheckCommand.HasLoggedRuleSummaryForKind(handle.DocumentKind, ref workflowRuleSummaryLogged, ref actionRuleSummaryLogged))
                        {
                            CheckCommand.WriteRuleSummary(verboseLogger, handle.ActiveRuleCount, handle.DisabledRuleCount, handle.DisabledRuleIds, handle.DocumentKind);
                            CheckCommand.MarkRuleSummaryLogged(handle.DocumentKind, ref workflowRuleSummaryLogged, ref actionRuleSummaryLogged);
                        }
                    }

                    if (verboseLogger.LogFileProgress)
                    {
                        var fileElapsed = verboseLogger.GetElapsedTime(fileStart);
                        CheckCommand.WriteFileTimingSummary(verboseLogger, filePath, handle.DocumentKind, fileElapsed, handle.DiagnosticCount, handle.SuppressionSummary.TotalSuppressed);
                    }
                }

                // Check whether any local diagnostic has a fix, or pin remediation might add one. A diagnostic that
                // --ignore hides is not fixed.
                var hasLocalFix = false;
                for (var j = 0; j < lintDiagnostics.Length; j++)
                {
                    if (lintDiagnostics[j].Fix != null && !IsIgnored(ignore, lintDiagnostics[j]))
                    {
                        hasLocalFix = true;
                        break;
                    }
                }

                // For --check mode: run pin remediation early to report fixable pin diagnostics.
                // For apply/dry-run: pin remediation runs after local fixes stabilize (Plan B).
                IReadOnlyList<Diagnostic> effectiveDiagnostics = lintDiagnostics;
                if (check && pinRemediation != null && HasPinFixableDiagnostics(lintDiagnostics, ignore))
                {
                    try
                    {
                        var netStart = verboseLogger.GetTimestamp();
                        var remResult = await pinRemediation.RemediateAsync(lintDiagnostics, utf8Yaml);
                        effectiveDiagnostics = remResult.Diagnostics;
                        if (remResult.ResolvedCount > 0 && verboseLogger.IsEnabled)
                        {
                            var netElapsed = verboseLogger.GetElapsedTime(netStart);
                            verboseLogger.Log("network", $"resolved {remResult.ResolvedCount} pin(s) for {filePath} in {CheckCommand.FormatMilliseconds(netElapsed)} ms");
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        WriteFixApplicationError(errorWriter, filePath, ex, verboseLevel >= VerboseLevel.Summary);
                        return ExitCode.FatalError;
                    }
                }

                // Determine if there's any work to do.
                var hasAnyFix = hasLocalFix || (pinRemediation != null && HasPinFixableDiagnostics(lintDiagnostics, ignore));

                if (!hasAnyFix)
                {
                    allDiagnostics.AddRange(effectiveDiagnostics);
                    continue;
                }

                if (check)
                {
                    // --check: report fixable but don't apply.
                    // Summary entries are built after ignore/min-severity filters so the
                    // reported fixable counts match the diagnostics the user actually sees.
                    allDiagnostics.AddRange(effectiveDiagnostics);
                    continue;
                }

                if (dryRun)
                {
                    fixAttemptedFileCount++;
                    // --dry-run: compute fixed YAML via iterative conflict-safe apply, then diff.
                    byte[] dryRunYaml;
                    var dryRunApplied = 0;
                    try
                    {
                        dryRunYaml = ApplyFixesIteratively(engine, utf8Yaml, filePath, fixEnabledLintConfig, ignore, 8, ref dryRunApplied, fixedByRule);
                        if (pinRemediation != null)
                        {
                            var (pinYaml, pinCount) = await ApplyPinRemediationAsync(pinRemediation, engine, dryRunYaml, filePath, fixEnabledLintConfig, ignore, verboseLogger, fixedByRule);
                            dryRunYaml = pinYaml;
                            dryRunApplied += pinCount;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        WriteFixApplicationError(errorWriter, filePath, ex, verboseLevel >= VerboseLevel.Summary);
                        return ExitCode.FatalError;
                    }

                    var dryRunContentChanged = !dryRunYaml.AsSpan().SequenceEqual(utf8Yaml);
                    if (dryRunContentChanged)
                    {
                        TryWriteFixDiff(utf8Yaml, dryRunYaml, filePath, resolvedFormat, outputWriter, errorWriter, ref hasPrintedDiff);
                        modifiedFileCount++;
                        fixedFiles ??= new List<(string, int)>();
                        fixedFiles.Add((filePath, dryRunApplied));
                    }

                    // Relint the hypothetical fixed YAML to report remaining diagnostics,
                    // consistent with the normal fix path's final-lint behavior.
                    using (var dryRunHandle = await CheckFinalAsync(engine, dryRunYaml, filePath, fixEnabledLintConfig, onlineAudit))
                    {
                        await AddFinalDiagnosticsAsync(allDiagnostics, pinRemediation, dryRunHandle, dryRunYaml, ignore);
                    }

                    if (sourceMap is not null && !dryRunYaml.AsSpan().SequenceEqual(utf8Yaml))
                    {
                        sourceMap[filePath] = dryRunYaml;
                    }

                    continue;
                }

                fixAttemptedFileCount++;

                // Stabilize local fixes via conflict-aware iterative application.
                // Each pass re-lints the current YAML to get fresh offsets, avoiding conflicts.
                var currentYaml = utf8Yaml;
                var appliedFixes = 0;
                const int maxFixPasses = 8;

                try
                {
                    currentYaml = ApplyFixesIteratively(engine, currentYaml, filePath, fixEnabledLintConfig, ignore, maxFixPasses, ref appliedFixes, fixedByRule);

                    // Pin remediation on stabilized YAML (案B).
                    // Local inserts are done, so pin edits target correct offsets.
                    if (pinRemediation != null)
                    {
                        var (pinYaml, pinCount) = await ApplyPinRemediationAsync(pinRemediation, engine, currentYaml, filePath, fixEnabledLintConfig, ignore, verboseLogger, fixedByRule);
                        currentYaml = pinYaml;
                        appliedFixes += pinCount;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    WriteFixApplicationError(errorWriter, filePath, ex, verboseLevel >= VerboseLevel.Summary);
                    return ExitCode.FatalError;
                }

                // Final lint to collect remaining diagnostics.
                LintResult? currentHandle = null;
                var applyContentChanged = false;
                try
                {
                    currentHandle = await CheckFinalAsync(engine, currentYaml, filePath, fixEnabledLintConfig, onlineAudit);
                    applyContentChanged = !currentYaml.AsSpan().SequenceEqual(utf8Yaml);
                    if (applyContentChanged)
                    {
                        File.WriteAllBytes(filePath, currentYaml);
                        modifiedFileCount++;
                    }

                    if (showDiff && applyContentChanged)
                    {
                        TryWriteFixDiff(utf8Yaml, currentYaml, filePath, resolvedFormat, outputWriter, errorWriter, ref hasPrintedDiff);
                    }

                    await AddFinalDiagnosticsAsync(allDiagnostics, pinRemediation, currentHandle, currentYaml, ignore);
                    if (sourceMap is not null && applyContentChanged)
                    {
                        sourceMap[filePath] = currentYaml;
                    }
                }
                finally
                {
                    currentHandle?.Dispose();
                }

                if (verboseLogger.LogFileProgress && appliedFixes > 0)
                {
                    verboseLogger.LogFile(filePath, $"applied {appliedFixes} fix(es)");
                }

                if (applyContentChanged)
                {
                    fixedFiles ??= new List<(string, int)>();
                    fixedFiles.Add((filePath, appliedFixes));
                }
            }

            onlineAudit?.WriteWarnings(errorWriter, verboseLogger);

            // Apply ignore patterns
            if (ignore.Length > 0)
            {
                allDiagnostics.RemoveAll(d => DiagnosticsIgnoreFilter.IsIgnored(ignore, d.Message, d.RuleId));
            }

            // Apply min-severity filter
            if (minSeverity is not null)
            {
                var threshold = minSeverity.ToLowerInvariant() switch
                {
                    "error" => DiagnosticSeverity.Error,
                    "warning" => DiagnosticSeverity.Warning,
                    "info" => DiagnosticSeverity.Info,
                    _ => (DiagnosticSeverity?)null,
                };
                if (threshold is not null)
                    allDiagnostics.RemoveAll(d => d.Severity < threshold.Value);
            }

            if (check)
            {
                fixedFiles = CreateCheckSummaryEntries(allDiagnostics);
            }

            if (totalSuppressed > 0 && verboseLogger.IsEnabled)
            {
                var suppressionCounts = suppressedByRule ?? EmptySuppressedByRule;
                CheckCommand.WriteSuppressionSummary(verboseLogger,
                    CheckCommand.CreateAggregatedSuppressionSummary(totalSuppressed, suppressionCounts));
            }
            if (verboseLogger.IsEnabled && excludedFiles is { Count: > 0 })
            {
                CheckCommand.WriteExcludedSummary(verboseLogger, excludedFiles, showAll: verboseLevel >= VerboseLevel.Files);
            }

            var summaryMetadata = new CheckCommand.CheckSummaryMetadata(excludedCount, totalSuppressed);
            var showVerboseSummary = verboseLevel >= VerboseLevel.Summary;

            // In apply/dry-run mode, write fix summary first so combined streams read
            // as: "what changed" -> "what remains". Keep check mode diagnostic-first.
            if (!check && fixedFiles is { Count: > 0 })
            {
                var summaryMode = check ? FixSummaryMode.Check
                    : dryRun ? FixSummaryMode.DryRun
                    : FixSummaryMode.Applied;
                WriteFixSummary(errorWriter, fixedFiles, allDiagnostics, summaryMode, resolvedFormat, showVerboseSummary, fixedByRule);
                // Use "remain" wording only for applied/dry-run (where fixes were/would be applied).
                // In check mode, nothing was changed so "remain" is misleading.
                var useRemainMode = !check;
                CheckCommand.WriteSummary(errorWriter, allDiagnostics, resolvedFiles.Length, resolvedFormat, showVerboseSummary, showExitHint: minSeverity is null, showPerFile: false, metadata: summaryMetadata, isRemainMode: useRemainMode);
            }

            // Output remaining diagnostics
            if (allDiagnostics.Count > 0)
            {
                if (hasPrintedDiff && resolvedFormat.UsesRichTextOutput())
                    outputWriter.WriteLine();
                if (output is null)
                    DiagnosticFormatter.WriteToStandardOutput(allDiagnostics, resolvedFormat, oneline, colorEnabled, sourceMap);
                else
                    DiagnosticFormatter.WriteToTextWriter(outputWriter, allDiagnostics, resolvedFormat, oneline, colorEnabled, sourceMap);
            }

            if (check || fixedFiles is not { Count: > 0 })
            {
                if (fixedFiles is { Count: > 0 } && check)
                {
                    var summaryMode = FixSummaryMode.Check;
                    WriteFixSummary(errorWriter, fixedFiles, allDiagnostics, summaryMode, resolvedFormat, showVerboseSummary, fixedByRule);
                    CheckCommand.WriteSummary(errorWriter, allDiagnostics, resolvedFiles.Length, resolvedFormat, showVerboseSummary, showExitHint: minSeverity is null, showPerFile: false, metadata: summaryMetadata, isRemainMode: false);
                }
                else
                {
                    CheckCommand.WriteSummary(errorWriter, allDiagnostics, resolvedFiles.Length, resolvedFormat, showVerboseSummary, showExitHint: minSeverity is null, showPerFile: false, metadata: summaryMetadata);
                }
            }

            if (verboseLogger.IsEnabled)
                CheckCommand.WriteFixTotalTiming(
                    verboseLogger,
                    resolvedFiles.Length,
                    modifiedFileCount,
                    verboseLogger.GetElapsedTime(totalStart),
                    dryRun: dryRun);

            var fixableRemainingCount = 0;
            for (var i = 0; i < allDiagnostics.Count; i++)
            {
                if (allDiagnostics[i].Fix is null)
                    continue;

                fixableRemainingCount++;
            }

            if (!check && fixAttemptedFileCount > 0 && modifiedFileCount == 0)
            {
                WriteNoFilesModifiedHint(errorWriter, fixAttemptedFileCount, fixableRemainingCount, dryRun);
            }

            // Hints for pin diagnostics that remain
            if (allDiagnostics.Count > 0)
            {
                CheckCommand.WriteNetworkFixHint(errorWriter, allDiagnostics, effectivePinNetwork, effectiveImageNetwork);
                CheckCommand.WriteLockfileHint(errorWriter, allDiagnostics, effectivePinNetwork);
            }

            if (check && fixableRemainingCount > 0)
                return ExitCode.LintIssuesFound;

            return CheckCommand.HasActionableDiagnostics(allDiagnostics) ? ExitCode.LintIssuesFound : ExitCode.Success;
        }
        catch (OnlineAuditFailedException ex)
        {
            errorWriter.WriteLine($"error: online audit failed: {ex.Message}");
            return ExitCode.FatalError;
        }
        finally
        {
            githubHttpClient?.Dispose();
            ociHttpClient?.Dispose();
        }
    }

    private static List<(string FilePath, int Fixed)>? CreateCheckSummaryEntries(List<Diagnostic> diagnostics)
    {
        Dictionary<string, int>? fixableByFile = null;
        for (var i = 0; i < diagnostics.Count; i++)
        {
            if (diagnostics[i].Fix is null || diagnostics[i].FilePath is not { } filePath)
            {
                continue;
            }

            fixableByFile ??= new Dictionary<string, int>(StringComparer.Ordinal);
            ref var count = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(fixableByFile, filePath, out _);
            count++;
        }

        if (fixableByFile is null || fixableByFile.Count == 0)
        {
            return null;
        }

        var entries = new List<(string FilePath, int Fixed)>(fixableByFile.Count);
        foreach (var kvp in fixableByFile)
        {
            entries.Add((kvp.Key, kvp.Value));
        }

        return entries;
    }

    internal static void WriteEffectiveNetworkConfig(
        VerboseLogger logger,
        bool enablePinNetwork,
        bool enableImageNetwork,
        FixPinningConfig? pinningConfig,
        FixImagesConfig? imagesConfig)
    {
        var effectivePin = enablePinNetwork || (pinningConfig?.EnableNetwork ?? false);
        var pinSource = enablePinNetwork ? "--enable-pin-network" : pinningConfig?.HasEnableNetwork == true ? "config" : "default";
        logger.Log("config", $"fix.pinning.enable-network={(effectivePin ? "true" : "false")} (source: {pinSource})");

        var effectiveImage = enableImageNetwork || (imagesConfig?.EnableNetwork ?? false);
        var imageSource = enableImageNetwork ? "--enable-image-network" : imagesConfig?.HasEnableNetwork == true ? "config" : "default";
        logger.Log("config", $"fix.images.enable-network={(effectiveImage ? "true" : "false")} (source: {imageSource})");
    }

    internal static string[] CreateFixApplicationErrorLines(string filePath, Exception ex, bool verbose)
    {
        // Normalize message to single line — exception messages can contain newlines
        // which would break the structured error:/hint:/detail: output format.
        var message = ex.Message.ReplaceLineEndings(" ");
        var conflictHint = ex is FixApplyConflictException
            ? verbose
                ? "hint: overlapping fixes were detected (see conflicting rule-id(s) in the message). See detail lines below, or exclude one of the conflicting rules for this file."
                : "hint: overlapping fixes were detected (see conflicting rule-id(s) in the message). Re-run with --verbose for details, or exclude one of the conflicting rules for this file."
            : "hint: this may indicate conflicting lint rules or a bug in fix generation. Please report this issue.";

        if (!verbose)
        {
            return
            [
                $"error: fix failed for {filePath}: {message}",
                conflictHint
            ];
        }

        // Exception.ToString() preserves the exception type, message, inner exceptions,
        // and stack frames. Prefix each line with "detail:" to keep the structured
        // error:/hint:/detail: output format intact.
        var detail = ex.ToString();
        var detailLines = detail.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var result = new string[2 + detailLines.Length];
        result[0] = $"error: fix failed for {filePath}: {message}";
        result[1] = conflictHint;
        for (var i = 0; i < detailLines.Length; i++)
        {
            result[2 + i] = $"detail: {detailLines[i].TrimEnd()}";
        }

        return result;
    }

    private static void WriteFixApplicationError(TextWriter errorWriter, string filePath, Exception ex, bool verbose)
    {
        var lines = CreateFixApplicationErrorLines(filePath, ex, verbose);
        for (var i = 0; i < lines.Length; i++)
        {
            errorWriter.WriteLine(lines[i]);
        }
    }

    internal enum FixSummaryMode { Applied, DryRun, Check }

    internal static void WriteNoFilesModifiedHint(TextWriter writer, int fixAttemptedFileCount, int fixableRemainingCount, bool dryRun)
    {
        if (fixAttemptedFileCount <= 0)
        {
            return;
        }

        var verb = dryRun ? "would be modified" : "modified";
        var fileWord = fixAttemptedFileCount == 1 ? "file" : "files";
        if (fixableRemainingCount > 0)
        {
            var issueWord = fixableRemainingCount == 1 ? "issue" : "issues";
            var issueVerb = fixableRemainingCount == 1 ? "remains" : "remain";
            writer.WriteLine($"hint: no files {verb} ({fixAttemptedFileCount} {fileWord} processed; {fixableRemainingCount} fixable {issueWord} {issueVerb})");
            return;
        }

        writer.WriteLine($"hint: no files {verb} ({fixAttemptedFileCount} {fileWord} processed)");
    }

    internal static void WriteFixSummary(
        TextWriter writer,
        List<(string FilePath, int FixedCount)> fixedFiles,
        List<Diagnostic> remainingDiagnostics,
        FixSummaryMode mode = FixSummaryMode.Applied,
        OutputFormat format = OutputFormat.Text,
        bool verbose = false,
        IReadOnlyDictionary<string, int>? fixedByRule = null)
    {
        if (GitHubStepSummaryWriter.TryAppend(format, jobSummary =>
                WriteFixSummaryContent(jobSummary, fixedFiles, remainingDiagnostics, mode, verbose, fixedByRule)))
        {
            if (!verbose && ShouldOfferPerRuleFixBreakdownHint(fixedFiles, fixedByRule))
            {
                writer.WriteLine("hint: re-run with --verbose for a per-rule fix breakdown");
            }

            return;
        }

        WriteFixSummaryContent(writer, fixedFiles, remainingDiagnostics, mode, verbose, fixedByRule);

        if (!verbose && ShouldOfferPerRuleFixBreakdownHint(fixedFiles, fixedByRule))
        {
            writer.WriteLine("hint: re-run with --verbose for a per-rule fix breakdown");
        }
    }

    private static bool ShouldOfferPerRuleFixBreakdownHint(
        List<(string FilePath, int FixedCount)> fixedFiles,
        IReadOnlyDictionary<string, int>? fixedByRule)
    {
        if (fixedByRule is { Count: > 0 })
        {
            return true;
        }

        for (var i = 0; i < fixedFiles.Count; i++)
        {
            if (fixedFiles[i].FixedCount > 0)
            {
                return true;
            }
        }

        return false;
    }

    private static void WriteFixSummaryContent(
        TextWriter writer,
        List<(string FilePath, int FixedCount)> fixedFiles,
        List<Diagnostic> remainingDiagnostics,
        FixSummaryMode mode,
        bool verbose,
        IReadOnlyDictionary<string, int>? fixedByRule)
    {
        // Compute per-file remaining counts from the filtered diagnostics list.
        // Use a dictionary keyed by file path for O(1) lookup.
        Dictionary<string, int>? remainingByFile = null;
        for (var i = 0; i < remainingDiagnostics.Count; i++)
        {
            var file = remainingDiagnostics[i].FilePath;
            if (file is null) continue;
            remainingByFile ??= new Dictionary<string, int>(StringComparer.Ordinal);
            ref var count = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(remainingByFile, file, out _);
            count++;
        }

        // Build a set of files that had fixes for fast lookup
        var fixedFileSet = new HashSet<string>(fixedFiles.Count, StringComparer.Ordinal);
        for (var i = 0; i < fixedFiles.Count; i++)
            fixedFileSet.Add(fixedFiles[i].FilePath);

        // Pre-compute totals for the summary line (which now goes first).
        var totalFixed = 0;
        var totalRemaining = 0;
        for (var i = 0; i < fixedFiles.Count; i++)
        {
            var (filePath, fixedCount) = fixedFiles[i];
            var remaining = 0;
            remainingByFile?.TryGetValue(filePath, out remaining);
            if (mode == FixSummaryMode.Check)
                remaining = Math.Max(0, remaining - fixedCount);
            totalFixed += fixedCount;
            totalRemaining += remaining;
        }

        // Also count remaining from unfixed files
        if (remainingByFile is not null)
        {
            foreach (var kvp in remainingByFile)
            {
                if (!fixedFileSet.Contains(kvp.Key))
                    totalRemaining += kvp.Value;
            }
        }

        // Per-file detail as table
        // Build combined list of all files (fixed + unfixed with remaining)
        var allFileEntries = new List<(string FilePath, int Fixed, int Remaining)>(fixedFiles.Count);
        for (var i = 0; i < fixedFiles.Count; i++)
        {
            var (filePath, fixedCount) = fixedFiles[i];
            var remaining = 0;
            remainingByFile?.TryGetValue(filePath, out remaining);

            // In check mode, allDiagnostics includes fixable issues (they weren't applied).
            // Subtract fixable count to show only non-fixable "remaining" issues.
            if (mode == FixSummaryMode.Check)
                remaining = Math.Max(0, remaining - fixedCount);

            allFileEntries.Add((filePath, fixedCount, remaining));
        }

        // Add unfixed files with remaining diagnostics
        if (remainingByFile is not null)
        {
            foreach (var kvp in remainingByFile)
            {
                if (!fixedFileSet.Contains(kvp.Key))
                    allFileEntries.Add((kvp.Key, 0, kvp.Value));
            }
        }

        if (allFileEntries.Count == 0) return;

        // Total summary line FIRST (action taken / overview)
        var totalFound = totalFixed + totalRemaining;
        var totalFiles = allFileEntries.Count;
        var fileWord = totalFiles == 1 ? "file" : "files";
        if (mode == FixSummaryMode.Check)
        {
            writer.WriteLine($"{totalFixed} of {totalFound} {(totalFound == 1 ? "issue" : "issues")} fixable in {totalFiles} {fileWord} ({totalRemaining} remaining)");
        }
        else
        {
            var totalVerb = mode == FixSummaryMode.DryRun ? "Would fix" : "Fixed";
            writer.WriteLine($"{totalVerb} {totalFixed} of {totalFound} {(totalFound == 1 ? "issue" : "issues")} in {totalFiles} {fileWord} ({totalRemaining} remaining)");
        }

        // Sort by total count (fixed + remaining) descending, then by file name for determinism
        allFileEntries.Sort((a, b) =>
        {
            var totalA = a.Fixed + a.Remaining;
            var totalB = b.Fixed + b.Remaining;
            var byCount = totalB.CompareTo(totalA);
            return byCount != 0 ? byCount : string.Compare(Path.GetFileName(a.FilePath), Path.GetFileName(b.FilePath), StringComparison.Ordinal);
        });

        // Mode-specific column header for the "fixed" column
        var fixColumnHeader = mode switch
        {
            FixSummaryMode.DryRun => "Would Fix",
            FixSummaryMode.Check => "Fixable",
            _ => "Fixed",
        };
        var fixHeaderLen = fixColumnHeader.Length;
        const string remainingHeader = "Remaining";
        var remainHeaderLen = remainingHeader.Length;

        // Compute column widths
        var maxFileLen = 4; // "File".Length
        var maxFixLen = fixHeaderLen;
        var maxRemainLen = remainHeaderLen;
        for (var i = 0; i < allFileEntries.Count; i++)
        {
            var name = Path.GetFileName(allFileEntries[i].FilePath);
            if (name.Length > maxFileLen) maxFileLen = name.Length;
            var fixDigits = CheckCommand.CountDigits(allFileEntries[i].Fixed);
            var remDigits = CheckCommand.CountDigits(allFileEntries[i].Remaining);
            if (fixDigits > maxFixLen) maxFixLen = fixDigits;
            if (remDigits > maxRemainLen) maxRemainLen = remDigits;
        }

        // Write table with blank line separator
        writer.WriteLine();

        // Header row
        writer.Write("| File");
        writer.Write(new string(' ', maxFileLen - 4));
        writer.Write(" | ");
        writer.Write(fixColumnHeader);
        writer.Write(new string(' ', maxFixLen - fixHeaderLen));
        writer.Write(" | ");
        writer.Write(remainingHeader);
        writer.Write(new string(' ', maxRemainLen - remainHeaderLen));
        writer.WriteLine(" |");

        // Separator row (right-aligned numeric columns)
        writer.Write('|');
        writer.Write(new string('-', maxFileLen + 2));
        writer.Write('|');
        writer.Write(new string('-', maxFixLen + 1));
        writer.Write(":|");
        writer.Write(new string('-', maxRemainLen + 1));
        writer.WriteLine(":|");

        // Data rows
        for (var i = 0; i < allFileEntries.Count; i++)
        {
            var (filePath, fixedCount, remaining) = allFileEntries[i];
            var displayName = Path.GetFileName(filePath);

            writer.Write("| ");
            writer.Write(displayName);
            writer.Write(new string(' ', maxFileLen - displayName.Length));
            writer.Write(" | ");
            var fixStr = fixedCount.ToString();
            writer.Write(new string(' ', maxFixLen - fixStr.Length));
            writer.Write(fixStr);
            writer.Write(" | ");
            var remStr = remaining.ToString();
            writer.Write(new string(' ', maxRemainLen - remStr.Length));
            writer.Write(remStr);
            writer.WriteLine(" |");
        }

        if (verbose && totalFixed > 0)
        {
            var perRuleCounts = mode == FixSummaryMode.Check
                ? BuildFixableCountsByRule(remainingDiagnostics)
                : fixedByRule;
            if (perRuleCounts is { Count: > 0 })
            {
                CheckCommand.WritePerRuleCountTable(writer, perRuleCounts, GetFixPerRuleColumnHeader(mode));
            }
        }
    }

    private static string GetFixPerRuleColumnHeader(FixSummaryMode mode) => mode switch
    {
        FixSummaryMode.DryRun => "Would Fix",
        FixSummaryMode.Check => "Fixable",
        _ => "Fixed",
    };

    private static Dictionary<string, int>? BuildFixableCountsByRule(IReadOnlyList<Diagnostic> diagnostics)
    {
        Dictionary<string, int>? ruleCounts = null;
        for (var i = 0; i < diagnostics.Count; i++)
        {
            var diagnostic = diagnostics[i];
            if (diagnostic.Fix is null || diagnostic.RuleId is not { } ruleId)
            {
                continue;
            }

            ruleCounts ??= new Dictionary<string, int>(StringComparer.Ordinal);
            ref var count = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(ruleCounts, ruleId, out _);
            count++;
        }

        return ruleCounts;
    }

    private static void RecordFixedByRule(Dictionary<string, int>? fixedByRule, ReadOnlySpan<Diagnostic> batch)
    {
        if (fixedByRule is null || batch.Length == 0)
        {
            return;
        }

        for (var i = 0; i < batch.Length; i++)
        {
            var ruleId = batch[i].RuleId;
            if (ruleId is null)
            {
                continue;
            }

            ref var count = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(fixedByRule, ruleId, out _);
            count++;
        }
    }

    private static readonly IReadOnlyDictionary<string, int> EmptySuppressedByRule =
        new Dictionary<string, int>(StringComparer.Ordinal);

    private static void TryWriteFixDiff(
        byte[] originalYaml,
        byte[] fixedYaml,
        string filePath,
        OutputFormat resolvedFormat,
        TextWriter outputWriter,
        TextWriter errorWriter,
        ref bool hasPrintedDiff)
    {
        if (fixedYaml.AsSpan().SequenceEqual(originalYaml))
        {
            return;
        }

        var diff = FixEngine.BuildUnifiedDiffFromBytes(originalYaml, fixedYaml, filePath);
        if (diff.Length == 0)
        {
            return;
        }

        // When output format is non-text (json/sarif), diff goes to stderr
        // to keep stdout as pure machine-parseable output.
        var diffWriter = resolvedFormat.UsesRichTextOutput() ? outputWriter : errorWriter;
        diffWriter.Write(diff);
        hasPrintedDiff = true;
    }

    /// <summary>
    /// Applies local fixes iteratively: each pass re-lints to get fresh offsets,
    /// avoiding overlapping edit conflicts. Within each pass, selects a non-conflicting
    /// subset when multiple fixes target the same offset. Diagnostics that <paramref name="ignore"/> hides are not fixed.
    /// </summary>
    private static byte[] ApplyFixesIteratively(
        LintEngine engine,
        byte[] currentYaml,
        string filePath,
        LintConfig fixEnabledLintConfig,
        string[] ignore,
        int maxPasses,
        ref int appliedFixes,
        Dictionary<string, int>? fixedByRule = null)
    {
        for (var pass = 0; pass < maxPasses; pass++)
        {
            using var handle = engine.Check(currentYaml, filePath, fixEnabledLintConfig);
            if (!handle.HasFixableDiagnostics)
                break;

            var fixable = WithoutIgnored(handle.FixableDiagnostics, ignore);
            if (fixable.Length == 0)
                break;

            var batch = SelectNonConflictingBatch(fixable);
            var nextYaml = FixEngine.Apply(currentYaml, batch);
            if (nextYaml.AsSpan().SequenceEqual(currentYaml))
                break;

            appliedFixes += batch.Length;
            RecordFixedByRule(fixedByRule, batch);
            currentYaml = nextYaml;
        }

        return currentYaml;
    }

    /// <summary>
    /// Applies pin remediation on stabilized YAML, then applies the resulting fixes.
    /// Returns the number of pins actually applied (0 if nothing changed). Diagnostics that <paramref name="ignore"/> hides
    /// are not fixed.
    /// </summary>
    private static async Task<(byte[] Yaml, int AppliedCount)> ApplyPinRemediationAsync(
        PinRemediationEngine pinRemediation,
        LintEngine engine,
        byte[] currentYaml,
        string filePath,
        LintConfig fixEnabledLintConfig,
        string[] ignore,
        VerboseLogger verboseLogger,
        Dictionary<string, int>? fixedByRule = null)
    {
        var yaml = currentYaml;
        var appliedCount = 0;
        const int maxPinPasses = 8;

        for (var pass = 0; pass < maxPinPasses; pass++)
        {
            using var handle = engine.Check(yaml, filePath, fixEnabledLintConfig);
            if (!HasPinFixableDiagnostics(handle.Diagnostics, ignore))
            {
                break;
            }

            var netStart = verboseLogger.GetTimestamp();
            var remResult = await pinRemediation.RemediateAsync(handle.CopyDiagnostics(), yaml);
            if (remResult.ResolvedCount == 0)
            {
                break;
            }

            if (verboseLogger.IsEnabled)
            {
                var netElapsed = verboseLogger.GetElapsedTime(netStart);
                verboseLogger.Log("network", $"resolved {remResult.ResolvedCount} pin(s) for {filePath} in {CheckCommand.FormatMilliseconds(netElapsed)} ms");
            }

            var pinFixable = PinFixableDiagnostics(remResult.Diagnostics, ignore).ToArray();
            if (pinFixable.Length == 0)
            {
                break;
            }

            var batch = SelectNonConflictingBatch(pinFixable);
            if (batch.Length == 0)
            {
                break;
            }

            var nextYaml = FixEngine.Apply(yaml, batch);
            if (nextYaml.AsSpan().SequenceEqual(yaml))
            {
                break;
            }

            appliedCount += batch.Length;
            RecordFixedByRule(fixedByRule, batch);
            yaml = nextYaml;

            if (batch.Length == pinFixable.Length)
            {
                break;
            }
        }

        return (yaml, appliedCount);
    }

    /// <summary>
    /// The final lint of a file. A fix can write refs that the online audit has not resolved, such as a pinned SHA;
    /// they are resolved, and the file is linted again to report on them.
    /// </summary>
    private static async Task<LintResult> CheckFinalAsync(LintEngine engine, byte[] yaml, string filePath, LintConfig config, OnlineAuditSession? onlineAudit)
    {
        var result = engine.Check(yaml, filePath, config);
        if (onlineAudit is null)
        {
            return result;
        }

        bool hasNewTargets;
        try
        {
            hasNewTargets = await onlineAudit.ResolvePendingAsync(engine.ActiveOnlineRules);
        }
        catch
        {
            result.Dispose();
            throw;
        }

        if (!hasNewTargets)
        {
            return result;
        }

        result.Dispose();
        return engine.Check(yaml, filePath, config);
    }

    private static async Task AddFinalDiagnosticsAsync(
        List<Diagnostic> allDiagnostics,
        PinRemediationEngine? pinRemediation,
        LintResult lintResult,
        byte[] yaml,
        string[] ignore)
    {
        if (pinRemediation is null || !HasPinFixableDiagnostics(lintResult.Diagnostics, ignore))
        {
            allDiagnostics.AddRange(lintResult.Diagnostics.AsSpan());
            return;
        }

        var remResult = await pinRemediation.RemediateAsync(lintResult.CopyDiagnostics(), yaml);
        allDiagnostics.AddRange(remResult.Diagnostics);
    }

    /// <summary>
    /// Selects a non-conflicting subset from fixable diagnostics. Diagnostics whose
    /// edits overlap or share the same offset with an already-selected edit are deferred
    /// to the next pass. Uses a greedy offset-ordered approach.
    /// </summary>
    internal static Diagnostic[] SelectNonConflictingBatch(Diagnostic[] fixableDiagnostics)
    {
        if (fixableDiagnostics.Length <= 1)
            return fixableDiagnostics;

        // For each diagnostic, collect all its edit ranges and find the min offset for sorting.
        // Then process diagnostics in order of their earliest edit offset, selecting those
        // whose edit ranges don't overlap with already-accepted edits.
        var diagRanges = new (int minOffset, int diagIndex)[fixableDiagnostics.Length];
        var totalEditCount = 0;
        for (var i = 0; i < fixableDiagnostics.Length; i++)
        {
            var fix = fixableDiagnostics[i].Fix!.Value;
            var minOff = int.MaxValue;
            for (var j = 0; j < fix.Edits.Length; j++)
            {
                if (fix.Edits[j].Offset < minOff)
                {
                    minOff = fix.Edits[j].Offset;
                }

                totalEditCount++;
            }

            diagRanges[i] = (minOff, i);
        }

        // Stable tie-break by diagIndex ensures deterministic batch selection
        // when multiple diagnostics share the same minOffset (the conflict scenario).
        Array.Sort(diagRanges, static (a, b) =>
        {
            var cmp = a.minOffset.CompareTo(b.minOffset);
            return cmp != 0 ? cmp : a.diagIndex.CompareTo(b.diagIndex);
        });

        // Track occupied ranges (offset, end) from selected diagnostics.
        var occupiedCount = 0;
        var occupied = new (int offset, int end)[totalEditCount];
        var selectedIndices = new int[fixableDiagnostics.Length];
        var selectedCount = 0;

        for (var i = 0; i < diagRanges.Length; i++)
        {
            var diagIdx = diagRanges[i].diagIndex;
            var fix = fixableDiagnostics[diagIdx].Fix!.Value;

            // Check if any edit of this diagnostic conflicts with occupied ranges.
            var conflicts = false;
            for (var j = 0; j < fix.Edits.Length; j++)
            {
                var editOffset = fix.Edits[j].Offset;
                var editEnd = editOffset + fix.Edits[j].Length;
                // For 0-length inserts, treat end as offset+1 to keep conflict checks
                // consistent with how occupied ranges are recorded below.
                if (editEnd == editOffset) editEnd = editOffset + 1;

                for (var k = 0; k < occupiedCount; k++)
                {
                    // Overlap: intervals [editOffset, editEnd) and [occupied.offset, occupied.end) intersect.
                    if (editOffset < occupied[k].end && editEnd > occupied[k].offset)
                    {
                        conflicts = true;
                        break;
                    }
                }

                if (conflicts) break;
            }

            if (!conflicts)
            {
                selectedIndices[selectedCount++] = diagIdx;
                for (var j = 0; j < fix.Edits.Length; j++)
                {
                    var editOffset = fix.Edits[j].Offset;
                    var editEnd = editOffset + fix.Edits[j].Length;
                    // For 0-length inserts, treat end as offset+1 to prevent same-offset conflicts
                    if (editEnd == editOffset) editEnd = editOffset + 1;
                    occupied[occupiedCount++] = (editOffset, editEnd);
                }
            }
        }

        if (selectedCount == fixableDiagnostics.Length)
            return fixableDiagnostics;

        var result = new Diagnostic[selectedCount];
        for (var i = 0; i < selectedCount; i++)
        {
            result[i] = fixableDiagnostics[selectedIndices[i]];
        }

        return result;
    }

    /// <summary>
    /// Checks if there are diagnostics that pin remediation could resolve
    /// (unpinned-image, or unpinned-uses with a uses-ref, without an existing fix, and not hidden by <paramref name="ignore"/>).
    /// </summary>
    internal static bool HasPinFixableDiagnostics(IReadOnlyList<Diagnostic> diagnostics, string[] ignore)
    {
        for (var i = 0; i < diagnostics.Count; i++)
        {
            var diagnostic = diagnostics[i];
            if (diagnostic.Fix is not null || IsIgnored(ignore, diagnostic))
            {
                continue;
            }

            if (diagnostic.RuleId == "unpinned-image"
                || (diagnostic.RuleId == "unpinned-uses" && PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out _)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns only the pin-rule diagnostics (unpinned-uses/unpinned-image) that have a fix attached and are not hidden by
    /// <paramref name="ignore"/>. Used to ensure non-pin diagnostics with fixes don't bypass conflict-aware selection.
    /// </summary>
    internal static IEnumerable<Diagnostic> PinFixableDiagnostics(IReadOnlyList<Diagnostic> diagnostics, string[] ignore)
    {
        for (var i = 0; i < diagnostics.Count; i++)
        {
            var d = diagnostics[i];
            if (d.Fix is not null && d.RuleId is "unpinned-uses" or "unpinned-image" && !IsIgnored(ignore, d))
            {
                yield return d;
            }
        }
    }

    /// <summary>Whether <c>--ignore</c> hides <paramref name="diagnostic"/>. Fix mode does not fix a hidden diagnostic.</summary>
    private static bool IsIgnored(string[] ignore, in Diagnostic diagnostic)
        => ignore.Length > 0 && DiagnosticsIgnoreFilter.IsIgnored(ignore, diagnostic.Message, diagnostic.RuleId);

    /// <summary>
    /// <paramref name="fixable"/> without the diagnostics that <paramref name="ignore"/> hides. Returns the same array when
    /// nothing is hidden.
    /// </summary>
    internal static Diagnostic[] WithoutIgnored(Diagnostic[] fixable, string[] ignore)
    {
        if (ignore.Length == 0)
            return fixable;

        var keptCount = 0;
        for (var i = 0; i < fixable.Length; i++)
        {
            if (!IsIgnored(ignore, fixable[i]))
                keptCount++;
        }

        if (keptCount == fixable.Length)
            return fixable;

        var kept = new Diagnostic[keptCount];
        var next = 0;
        for (var i = 0; i < fixable.Length; i++)
        {
            if (!IsIgnored(ignore, fixable[i]))
                kept[next++] = fixable[i];
        }

        return kept;
    }
}
