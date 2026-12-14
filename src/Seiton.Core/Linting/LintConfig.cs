using Seiton.Core.Linting.Fixing;
using Seiton.Core.Linting.Lockfile;
using Seiton.Core.Linting.PinRemediation;
using Seiton.Core.Linting.Rules;
using Seiton.Core.Parsing;
using System.Runtime.CompilerServices;

namespace Seiton.Core.Linting;

/// <summary>
/// The fully normalized configuration model for the lint engine, including rule overrides, exclusions,
/// fix settings, and network options. Produced by <see cref="LintConfigLibrary.Validate"/>.
/// </summary>
public sealed class LintConfig
{
    /// <summary>Gets an empty configuration instance with default values.</summary>
    public static LintConfig Empty { get; } = new();

    /// <summary>Gets the raw UTF-8 YAML bytes being linted (used for expression caching and fix generation).</summary>
    public byte[]? Utf8Yaml { get; set; }

    /// <summary>Gets the AST arena from the parse result (used for per-run shared data).</summary>
    internal AstArena? Arena { get; set; }

    /// <summary>Gets the file path of the document being linted.</summary>
    public string? FilePath { get; set; }

    /// <summary>Whether to read the repository's workflow lockfile. Disable for in-memory input with a diagnostic path.</summary>
    public bool ReadWorkflowLockfile { get; set; } = true;

    /// <summary>
    /// The workflow lockfile as content, for input without a repository (Playground). When set, the lockfile is not
    /// read from disk, and <see cref="FilePath"/> is a repository-relative path such as <c>.github/workflows/ci.yml</c>.
    /// </summary>
    internal ActionsLockfileParseResult? WorkflowLockfile { get; set; }

    /// <summary>
    /// Data that online rules read during the lint. Without it, online rules only collect their targets.
    /// Fill it with <see cref="OnlineAudit.OnlineAuditEngine.ResolveAsync"/> before the lint.
    /// </summary>
    public OnlineAudit.OnlineAuditResults? OnlineAudit { get; set; }

    /// <summary>Gets the path to the seiton configuration file when loaded from disk.</summary>
    public string? ConfigFilePath { get; init; }

    /// <summary>Pre-parsed expression artifacts from the parser. When set, <see cref="ParseExpression"/> consults this before re-parsing.</summary>
    internal ExpressionArtifactStore? ExpressionArtifacts { get; set; }

    /// <summary>
    /// Shared expression semantic model for context/function availability checks.
    /// Custom rules can use this to query workflow-position availability without duplicating logic.
    /// </summary>
    public ExpressionSemanticModel SemanticModel { get; } = new();

    private Dictionary<long, ExpressionCacheEntry>? _expressionCache;
    private int[]? _lineStarts;
    private string? _dominantLineEnding;
    private string? _indentationUnit;
    private int[]? _noExpandHereDocBounds;
    private string? _repositoryRoot;
    private bool _repositoryRootResolved;
    private RepositoryRootCache? _repositoryRootCache;
    private ActionsLockfileStore? _lockfileStore;
    private WorkflowLock _workflowLock;
    private bool _workflowLockResolved;
    private long _sourceContentHash;

    /// <summary>
    /// Maximum number of cached expression parse results. When exceeded the cache is
    /// cleared to bound memory in long-lived processes (e.g. WASM playground).
    /// </summary>
    private const int MaxExpressionCacheEntries = 512;

    /// <summary>
    /// Parses an expression with content-based deduplication. Expressions with identical
    /// byte content share the same parse result, even across different source documents.
    /// When parser expression artifacts are available, consults them first to avoid re-parsing.
    /// </summary>
    public ExpressionParseResult ParseExpression(ReadOnlySpan<byte> expression)
    {
        if (expression.IsEmpty)
        {
            return ExpressionParser.Parse(expression);
        }

        var key = ComputeContentHash(expression);

        // Check parser artifact store first (zero re-parse when available)
        if (ExpressionArtifacts is not null && Utf8Yaml is not null
            && ExpressionArtifacts.TryGet(key, expression, Utf8Yaml, out var artifactResult))
        {
            return artifactResult;
        }

        _expressionCache ??= new();
        if (_expressionCache.TryGetValue(key, out var entry))
        {
            // Collision guard: full byte comparison to guarantee correctness
            if (expression.SequenceEqual(entry.ExpressionBytes))
            {
                return entry.Result;
            }

            // Hash collision with different content — parse without caching (extremely rare)
            return ExpressionParser.Parse(expression);
        }

        var result = ExpressionParser.Parse(expression);

        // Evict all entries when the cache exceeds the cap to bound memory
        if (_expressionCache.Count >= MaxExpressionCacheEntries)
        {
            _expressionCache.Clear();
        }

        _expressionCache[key] = new ExpressionCacheEntry(expression.ToArray(), result);
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long ComputeContentHash(ReadOnlySpan<byte> span)
    {
        return (long)XxHash64.Hash(span);
    }

    private readonly record struct ExpressionCacheEntry(byte[] ExpressionBytes, ExpressionParseResult Result);

    /// <summary>
    /// Returns the line-start offset array for Utf8Yaml, lazily built on first access.
    /// Shared across all rules in a single lint run.
    /// </summary>
    public int[] GetLineStarts()
    {
        if (_lineStarts is not null)
        {
            return _lineStarts;
        }

        _lineStarts = Utf8Yaml is null ? [] : ExpressionScanHelpers.BuildLineStarts(Utf8Yaml);
        return _lineStarts;
    }

    /// <summary>Returns the line ending that a fix inserts into Utf8Yaml, detected on first access.</summary>
    internal string GetDominantLineEnding() => _dominantLineEnding ??= FixFormatting.DetectDominantLineEnding(Utf8Yaml ?? []);

    /// <summary>Returns the indentation of one level in Utf8Yaml, inferred on first access.</summary>
    internal string GetIndentationUnit() => _indentationUnit ??= FixFormatting.InferIndentationUnit(Utf8Yaml ?? []);

    /// <summary>Returns the bodies of the no-expand heredocs in Utf8Yaml, found on first access.</summary>
    internal int[] GetNoExpandHereDocBounds() => _noExpandHereDocBounds ??= RunContextDirectUseAnalyzer.FindNoExpandHereDocBounds(Utf8Yaml ?? []);

    /// <summary>Gets the rule configurations keyed by rule ID string.</summary>
    public IReadOnlyDictionary<string, RuleConfig>? Rules { get => _rules; init => _rules = value; }
    private IReadOnlyDictionary<string, RuleConfig>? _rules;

    /// <summary>Gets the list of exclusion entries from the config.</summary>
    public IReadOnlyList<LintExclusion>? Exclusions { get; init; }

    /// <summary>Gets the fix configuration section.</summary>
    public FixConfig Fix { get => _fix; init => _fix = value; }
    private FixConfig _fix = new();

    /// <summary>Gets the network configuration section.</summary>
    public NetworkConfig Network { get => _network; init => _network = value; }
    private NetworkConfig _network = new();

    /// <summary>Gets the output configuration section.</summary>
    public OutputConfig Output { get => _output; init => _output = value; }
    private OutputConfig _output = new();

    /// <summary>Gets the discovery configuration section.</summary>
    public DiscoveryConfig Discovery { get => _discovery; init => _discovery = value; }
    private DiscoveryConfig _discovery = new();

    /// <summary>
    /// When <c>true</c>, the <see cref="LintResult.SuppressionSummary"/> is set to
    /// <see cref="SuppressionSummary.Empty"/> even when diagnostics are suppressed.
    /// Suppression filtering still occurs (suppressed diagnostics are removed), but
    /// the per-rule breakdown and record array are not materialized.
    /// Use this in memory-constrained environments (e.g. WASM Playground) where the
    /// suppression summary is never consumed.
    /// </summary>
    public bool SkipSuppressionSummary { get; init; }

    /// <summary>
    /// When <c>true</c>, rules may emit additional informational diagnostics (e.g. ignored actions).
    /// Corresponds to the CLI <c>--verbose</c> flag.
    /// </summary>
    public bool Verbose { get; set; }

    private static readonly FixConfig DefaultFix = new();
    private static readonly NetworkConfig DefaultNetwork = new();
    private static readonly OutputConfig DefaultOutput = new();

    /// <summary>
    /// Resets per-call state and updates properties for a new lint run.
    /// Preserves expression cache across source changes (cache keys are content-hash-based,
    /// collision guard uses full byte comparison, and entry count is capped at
    /// <see cref="MaxExpressionCacheEntries"/> to bound memory).
    /// Line starts and the other values that depend only on the source are recomputed when the source content changes.
    /// Safe even when the same byte[] is reused with different content.
    /// </summary>
    internal void PrepareForRun(
        byte[] utf8Yaml,
        AstArena? arena,
        string filePath,
        IReadOnlyDictionary<string, RuleConfig>? rules,
        FixConfig? fix,
        NetworkConfig? network,
        OutputConfig? output,
        bool verbose = false,
        ExpressionArtifactStore? expressionArtifacts = null)
    {
        var contentHash = ComputeContentHash(utf8Yaml);
        var sameContent = contentHash == _sourceContentHash
            && Utf8Yaml is not null
            && Utf8Yaml.Length == utf8Yaml.Length
            && Utf8Yaml.AsSpan().SequenceEqual(utf8Yaml);
        _sourceContentHash = contentHash;
        Utf8Yaml = utf8Yaml;
        Arena = arena;
        FilePath = filePath;
        _repositoryRoot = null;
        _repositoryRootResolved = false;
        _workflowLock = default;
        _workflowLockResolved = false;
        ExpressionArtifacts = expressionArtifacts;
        _rules = rules;
        _fix = fix ?? DefaultFix;
        _network = network ?? DefaultNetwork;
        _output = output ?? DefaultOutput;
        Verbose = verbose;
        if (!sameContent)
        {
            _lineStarts = null;
            _dominantLineEnding = null;
            _indentationUnit = null;
            _noExpandHereDocBounds = null;
        }
    }

    internal string? GetRepositoryRoot()
    {
        if (!_repositoryRootResolved)
        {
            _repositoryRootResolved = true;
            _repositoryRoot = !string.IsNullOrEmpty(FilePath)
                && ActionRefHelpers.TryGetRepositoryRoot(FilePath, RepositoryRoots, out var repositoryRoot)
                    ? repositoryRoot
                    : null;
        }

        return _repositoryRoot;
    }

    /// <summary>What the disk said about the directories of the files that this engine linted.</summary>
    private RepositoryRootCache RepositoryRoots => _repositoryRootCache ??= new RepositoryRootCache();

    /// <summary>
    /// Gets what the workflow dependency lockfile says about the linted file.
    /// Resolved on first use, so a file without a reference that needs it does not touch the disk.
    /// </summary>
    internal WorkflowLock GetWorkflowLock(bool isWorkflow)
    {
        if (!_workflowLockResolved)
        {
            _workflowLockResolved = true;

            // GitHub Enterprise Server does not support lockfiles.
            if (FilePath is not null && string.IsNullOrEmpty(Network.GitHub.GhesApiUrl))
            {
                if (WorkflowLockfile is { } lockfile)
                {
                    _workflowLock = WorkflowLock.ResolveGiven(FilePath, isWorkflow, lockfile);
                }
                else if (ReadWorkflowLockfile && Path.IsPathFullyQualified(FilePath))
                {
                    _lockfileStore ??= new ActionsLockfileStore(RepositoryRoots);
                    if (isWorkflow)
                    {
                        _workflowLock = WorkflowLock.ResolveWorkflow(FilePath, _lockfileStore);
                    }
                    else if (GetRepositoryRoot() is { } repositoryRoot)
                    {
                        _workflowLock = WorkflowLock.ResolveActionMetadata(repositoryRoot, _lockfileStore);
                    }
                }
            }
        }

        return _workflowLock;
    }

    /// <summary>Looks up the rule configuration for the specified <paramref name="ruleId"/>.</summary>
    public RuleConfig? GetRuleConfig(string ruleId)
    {
        if (Rules is null || !Rules.TryGetValue(ruleId, out var config))
            return null;
        return config;
    }

    /// <summary>Looks up the rule configuration for the specified <paramref name="ruleId"/> enum value.</summary>
    public RuleConfig? GetRuleConfig(RuleId ruleId) => GetRuleConfig(ruleId.ToId());
}

/// <summary>Per-rule configuration: enabled state, severity override, and rule-specific options.</summary>
public sealed record RuleConfig
{
    /// <summary>Gets whether the rule is enabled. Defaults to <c>true</c>.</summary>
    public bool Enabled { get; init; } = true;
    /// <summary>Gets the user-specified severity override, if any.</summary>
    public DiagnosticSeverity? Severity { get; init; }

    /// <summary>Gets the additional event list for <c>dangerous-triggers</c> (appended to built-in set).</summary>
    public IReadOnlyList<string>? Events { get; init; }
    /// <summary>Gets the additional label list for <c>runner-label</c> (appended to built-in set).</summary>
    public IReadOnlyList<string>? KnownHostedLabels { get; init; }
    /// <summary>Gets the additional registry list for <c>credentials</c> (appended to built-in set).</summary>
    public IReadOnlyList<string>? PublicRegistries { get; init; }
    /// <summary>Gets the additional trigger list for <c>cache-poisoning-trigger</c> and <c>self-hosted-runner-trigger</c> (appended to each rule's built-in set).</summary>
    public IReadOnlyList<string>? UntrustedTriggers { get; init; }
    /// <summary>Gets the additional output command list for <c>unredacted-secrets</c> (appended to built-in set).</summary>
    public IReadOnlyList<string>? OutputCommands { get; init; }

    /// <summary>Gets the assume-events list for <c>expr-undefined-var</c>.</summary>
    public IReadOnlyList<string>? AssumeEvents { get; init; }
    /// <summary>Gets the allow patterns for <c>forbidden-uses</c>.</summary>
    public IReadOnlyList<string>? Allow { get; init; }
    /// <summary>Gets the deny patterns for <c>forbidden-uses</c>.</summary>
    public IReadOnlyList<string>? Deny { get; init; }

    /// <summary>Gets the max step env secrets threshold for <c>overprovisioned-secrets</c>.</summary>
    public int? MaxStepEnvSecrets { get; init; }
    /// <summary>Gets the max job secrets threshold for <c>overprovisioned-secrets</c>.</summary>
    public int? MaxJobSecrets { get; init; }

    /// <summary>Gets the ignore-actions patterns for <c>unpinned-uses</c>.</summary>
    public IReadOnlyList<IgnoreActionRule>? IgnoreActions { get; init; }

    /// <summary>Gets the fix-mapping dictionary for <c>runner-no-latest</c> (label → pinned version).</summary>
    public IReadOnlyDictionary<string, string>? FixMapping { get; init; }

    /// <summary>
    /// Gets whether <c>bot-conditions</c> reports exclusion checks (<c>!=</c>) on PR-only workflows.
    /// Defaults to <c>false</c>.
    /// </summary>
    public bool StrictDetection { get; init; }

    /// <summary>
    /// Gets whether strict mode is enabled for rules that support no-expand-context diagnostics.
    /// Defaults to <c>false</c>.
    /// </summary>
    public bool Strict { get; init; }
}

/// <summary>
/// An ignore-actions entry for the <c>unpinned-uses</c> rule.
/// When <see cref="Refs"/> is null, all refs are ignored.
/// When non-null, only the listed refs trigger the ignore (ref-conditional).
/// </summary>
/// <param name="Pattern">Glob pattern matched against <c>owner/repo</c> (case-insensitive).</param>
/// <param name="Refs">When null, all refs are ignored. When non-null, only these exact refs are ignored (case-sensitive).</param>
public sealed record IgnoreActionRule(string Pattern, IReadOnlyList<string>? Refs = null);



/// <summary>An exclusion entry that suppresses rules for matching files/jobs.</summary>
/// <remarks>
/// <para><c>Rules</c> = <c>null</c>: all rules are suppressed (file/job-level exclusion).</para>
/// <para><c>Rules</c> = non-null list: only those rules are suppressed.</para>
/// </remarks>
public sealed record LintExclusion(
    string File,
    IReadOnlyList<string>? Rules,
    IReadOnlyList<string>? Jobs = null,
    int SourceLine = 0);

/// <summary>Configuration for the <c>fix:</c> section controlling auto-fix behavior.</summary>
public sealed record FixConfig
{
    /// <summary>
    /// When true, rules will build DiagnosticFix objects during Check().
    /// Defaults to false so lint-only runs skip fix construction overhead.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>Gets the defaults sub-section of the fix configuration.</summary>
    public FixDefaultsConfig Defaults { get; init; } = new();
    /// <summary>Gets the pinning sub-section of the fix configuration.</summary>
    public FixPinningConfig Pinning { get; init; } = new();
    /// <summary>Gets the images sub-section of the fix configuration.</summary>
    public FixImagesConfig Images { get; init; } = new();
}

/// <summary>Default values applied by the fix engine (e.g. <c>job-timeout-minutes</c>).</summary>
public sealed record FixDefaultsConfig
{
    /// <summary>Gets the default job timeout in minutes to apply during fix, if any.</summary>
    public int? JobTimeoutMinutes { get; init; }
}

/// <summary>Configuration for action/workflow pinning remediation.</summary>
public sealed record FixPinningConfig
{
    /// <summary>Gets whether network access is enabled for SHA resolution.</summary>
    public bool EnableNetwork { get; init; }
    /// <summary>Gets whether <c>enable-network</c> was explicitly present in config.</summary>
    public bool HasEnableNetwork { get; init; }
    /// <summary>Gets the minimum age in days for an action reference to be eligible for pinning.</summary>
    public int MinAgeDays { get; init; } = 14;
    /// <summary>Gets the branches excluded from pinning fix application.</summary>
    public IReadOnlyList<string> ExcludeBranches { get; init; } = ["main", "master"];
    /// <summary>Gets the action patterns to ignore during pinning.</summary>
    public IReadOnlyList<IgnoreActionEntry> IgnoreActions { get; init; } = [];
}

/// <summary>Configuration for container image pinning remediation.</summary>
public sealed record FixImagesConfig
{
    private static readonly IReadOnlyList<string> DefaultExcludeImages = ["scratch"];
    private static readonly IReadOnlyList<string> DefaultExcludeTags = ["latest"];

    /// <summary>Gets whether network access is enabled for OCI image digest resolution.</summary>
    public bool EnableNetwork { get; init; }
    /// <summary>Gets whether <c>enable-network</c> was explicitly present in config.</summary>
    public bool HasEnableNetwork { get; init; }

    private IReadOnlyList<string> _excludeImages = DefaultExcludeImages;

    /// <summary>Gets the image names to exclude from digest pinning. Always includes <c>scratch</c>.</summary>
    public IReadOnlyList<string> ExcludeImages
    {
        get => _excludeImages;
        init => _excludeImages = EnforceScratch(value);
    }

    /// <summary>Gets the tags to exclude from digest pinning.</summary>
    public IReadOnlyList<string> ExcludeTags { get; init; } = DefaultExcludeTags;
    /// <summary>Gets the image glob patterns to ignore entirely.</summary>
    public IReadOnlyList<string> IgnoreImages { get; init; } = [];

    private static IReadOnlyList<string> EnforceScratch(IReadOnlyList<string> values)
    {
        if (values.Contains("scratch"))
            return values;
        var list = new List<string>(values) { "scratch" };
        return list.AsReadOnly();
    }
}

/// <summary>Network behavior configuration (timeouts, concurrency, error handling).</summary>
public sealed record NetworkConfig
{
    /// <summary>Gets the error handling mode for network failures.</summary>
    public NetworkErrorMode OnError { get; init; } = NetworkErrorMode.Skip;
    /// <summary>Gets the timeout in seconds for network requests.</summary>
    public int TimeoutSeconds { get; init; } = 30;
    /// <summary>Gets the maximum number of concurrent network requests.</summary>
    public int MaxConcurrency { get; init; } = LintConfigResourceLimits.DefaultNetworkMaxConcurrency;
    /// <summary>Gets the GitHub-specific network configuration.</summary>
    public GitHubNetworkConfig GitHub { get; init; } = new();
}

public enum NetworkErrorMode { Skip, Fail }

/// <summary>GitHub-specific network settings (GHES API URL, fallback behavior).</summary>
public sealed record GitHubNetworkConfig
{
    /// <summary>Gets the GitHub Enterprise Server API URL, if using GHES.</summary>
    public string? GhesApiUrl { get; init; }
    /// <summary>Gets whether a repository that GHES answers 404 for is read from the public GitHub API. The host is decided once per repository.</summary>
    public bool GhesFallback { get; init; }
}

/// <summary>Configuration for the <c>discovery:</c> section controlling file discovery behavior.</summary>
public sealed record DiscoveryConfig
{
    /// <summary>
    /// When <c>true</c>, workflow files whose first lines contain <c># gh-aw-metadata:</c>
    /// are excluded from lint discovery.
    /// </summary>
    public bool SkipAgenticWorkflows { get; init; }
}

/// <summary>Configuration for the <c>output:</c> section controlling diagnostic output behavior.</summary>
public sealed record OutputConfig
{
    /// <summary>Gets the diagnostic sort order. Defaults to <see cref="DiagnosticSortOrder.Location"/>.</summary>
    public DiagnosticSortOrder SortOrder { get; init; } = DiagnosticSortOrder.Location;
}

/// <summary>Specifies how diagnostics are sorted in the final output.</summary>
public enum DiagnosticSortOrder
{
    /// <summary>Sort by source location (line, column) with rule ID as tiebreaker. This is the default.</summary>
    Location,
    /// <summary>Sort by rule priority first, then severity, then location.</summary>
    Rule,
}
