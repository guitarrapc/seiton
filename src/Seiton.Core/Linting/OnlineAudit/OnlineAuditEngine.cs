using System.Collections.Concurrent;
using Seiton.Core.Linting.PinRemediation;
using Seiton.Core.Parsing;

using static Seiton.Core.Linting.ActionRefHelpers;

namespace Seiton.Core.Linting.OnlineAudit;

/// <summary>
/// Resolves the targets that <see cref="IOnlineRule"/> instances collected during a lint into
/// <see cref="Results"/>. A lint with <see cref="LintConfig.OnlineAudit"/> set to the results then evaluates the
/// online rules during traversal, so their diagnostics take severity overrides and suppression like any other rule.
/// </summary>
/// <param name="ignorePinningActions">
/// Optional <c>fix.pinning.ignore-actions</c> list (same semantics as pin remediation). Patterns use
/// wildcard matching (<c>*</c> / <c>?</c>); no regex or backtracking risk.
/// </param>
public sealed class OnlineAuditEngine(
    IActionAdvisoryProvider? actionAdvisoryProvider,
    IActionRefResolver? actionRefResolver,
    NetworkConfig networkConfig,
    IReadOnlyList<IgnoreActionEntry>? ignorePinningActions = null)
{
    private readonly IActionAdvisoryProvider? advisoryProvider = actionAdvisoryProvider;
    private readonly IActionRefResolver? refResolver = actionRefResolver;
    private readonly NetworkConfig networkConfig = networkConfig ?? new NetworkConfig();
    private readonly CompiledIgnoreActionEntry[] compiledIgnoreActions =
        CompileIgnoreActions(ignorePinningActions ?? Array.Empty<IgnoreActionEntry>());

    /// <summary>The resolved data of every target that this engine has seen.</summary>
    public OnlineAuditResults Results { get; } = new();

    /// <summary>
    /// Resolves the targets that <paramref name="onlineRules"/> collected and <see cref="Results"/> does not hold yet.
    /// With <c>network.on-error: fail</c> the first lookup error is thrown.
    /// </summary>
    /// <returns>The number of new lookups, including the skipped and failed ones. Zero means a new lint reports nothing new.</returns>
    public Task<int> ResolveAsync(IReadOnlyList<IOnlineRule> onlineRules, CancellationToken cancellationToken = default)
    {
        var targets = new List<ActionAuditTarget>();
        for (var i = 0; i < onlineRules.Count; i++)
        {
            targets.AddRange(onlineRules[i].CollectedTargets);
        }

        return ResolveAsync(targets, cancellationToken);
    }

    /// <summary>Resolves the <paramref name="targets"/> that <see cref="Results"/> does not hold yet.</summary>
    /// <inheritdoc cref="ResolveAsync(IReadOnlyList{IOnlineRule}, CancellationToken)"/>
    public async Task<int> ResolveAsync(IReadOnlyList<ActionAuditTarget> targets, CancellationToken cancellationToken = default)
    {
        if (advisoryProvider is null && refResolver is null)
        {
            return 0;
        }

        var lookups = CollectNewLookups(targets);
        if (lookups.Count == 0)
        {
            return 0;
        }

        var maxConcurrency = Math.Max(1, networkConfig.MaxConcurrency);
        using var semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = new Task[lookups.Count];
        for (var i = 0; i < lookups.Count; i++)
        {
            var lookup = lookups[i];
            tasks[i] = Task.Run(async () =>
            {
                await semaphore.WaitAsync(cancellationToken);
                try
                {
                    Results.Add(lookup.Key, await ResolveLookupAsync(lookup, cancellationToken));
                }
                finally
                {
                    semaphore.Release();
                }
            }, cancellationToken);
        }

        await Task.WhenAll(tasks);
        return lookups.Count;
    }

    /// <summary>
    /// One lookup per reference: the ref as written, and the locked commit of a step that the lockfile covers.
    /// Targets that <c>ignore-actions</c> matches are recorded as skipped and not looked up.
    /// </summary>
    private List<Lookup> CollectNewLookups(IReadOnlyList<ActionAuditTarget> targets)
    {
        var lookups = new List<Lookup>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var key = OnlineAuditResults.Key(target.Owner, target.Repo, target.Reference);
            if (seen.Add(key) && !Results.Contains(key))
            {
                if (ShouldIgnore(target))
                {
                    Results.AddSkipped(key);
                    continue;
                }

                lookups.Add(new Lookup(key, target.Owner, target.Repo, target.Reference, WithAdvisory: true));
            }

            // The same ref can be locked to another commit in another workflow's lockfile.
            if (target.LockedCommit is { } commit && !Results.IsSkipped(key))
            {
                var commitKey = OnlineAuditResults.Key(target.Owner, target.Repo, commit);
                if (seen.Add(commitKey) && !Results.Contains(commitKey))
                {
                    lookups.Add(new Lookup(commitKey, target.Owner, target.Repo, commit, WithAdvisory: false));
                }
            }
        }

        return lookups;
    }

    private async Task<OnlineAuditEntry> ResolveLookupAsync(Lookup lookup, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (networkConfig.TimeoutSeconds > 0)
        {
            cts.CancelAfter(TimeSpan.FromSeconds(networkConfig.TimeoutSeconds));
        }

        try
        {
            ActionAdvisory? advisory = null;
            if (lookup.WithAdvisory && advisoryProvider is not null)
            {
                advisory = await advisoryProvider.GetAdvisoryAsync(lookup.Owner, lookup.Repo, lookup.Reference, cts.Token);
            }

            ActionRefResolution? resolution = null;
            if (refResolver is not null)
            {
                resolution = await refResolver.ResolveAsync(lookup.Owner, lookup.Repo, lookup.Reference, cts.Token);
            }

            return new OnlineAuditEntry(OnlineAuditState.Resolved, advisory, resolution);
        }
        catch when (networkConfig.OnError == NetworkErrorMode.Skip && !cancellationToken.IsCancellationRequested)
        {
            return new OnlineAuditEntry(OnlineAuditState.Failed, null, null);
        }
    }

    private bool ShouldIgnore(ActionAuditTarget target)
    {
        var name = target.Owner + "/" + target.Repo;
        for (var i = 0; i < compiledIgnoreActions.Length; i++)
        {
            var entry = compiledIgnoreActions[i];
            if (ActionRefHelpers.WildcardMatch(name, entry.NamePattern) && ActionRefHelpers.WildcardMatch(target.Reference, entry.RefPattern))
            {
                return true;
            }
        }

        return false;
    }

    private static CompiledIgnoreActionEntry[] CompileIgnoreActions(IReadOnlyList<IgnoreActionEntry> entries)
    {
        if (entries.Count == 0)
        {
            return [];
        }

        var compiled = new CompiledIgnoreActionEntry[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            compiled[i] = new CompiledIgnoreActionEntry(entry.NamePattern, entry.RefPattern);
        }

        return compiled;
    }

    private readonly record struct Lookup(string Key, string Owner, string Repo, string Reference, bool WithAdvisory);
    private readonly record struct CompiledIgnoreActionEntry(string NamePattern, string RefPattern);
}

/// <summary>
/// The resolved data per action reference (<c>owner/repo@ref</c>) that online rules read during a lint.
/// Safe for concurrent use.
/// </summary>
public sealed class OnlineAuditResults
{
    private readonly ConcurrentDictionary<string, OnlineAuditEntry> _entries = new(StringComparer.Ordinal);
    private int _skippedCount;
    private int _failedCount;

    /// <summary>The number of references that <c>fix.pinning.ignore-actions</c> excluded from the lookup.</summary>
    public int SkippedCount => Volatile.Read(ref _skippedCount);

    /// <summary>The number of references that could not be looked up with <c>network.on-error: skip</c>.</summary>
    public int FailedCount => Volatile.Read(ref _failedCount);

    /// <summary>Gets the resolution of a ref or commit. Returns <c>false</c> when it was not resolved.</summary>
    public bool TryGetRefResolution(string owner, string repo, string reference, out ActionRefResolution resolution)
    {
        if (_entries.TryGetValue(Key(owner, repo, reference), out var entry) && entry.Resolution is { } found)
        {
            resolution = found;
            return true;
        }

        resolution = default;
        return false;
    }

    /// <summary>Gets the advisory of a ref, or null when it has none or was not resolved.</summary>
    public ActionAdvisory? GetAdvisory(string owner, string repo, string reference)
        => _entries.TryGetValue(Key(owner, repo, reference), out var entry) ? entry.Advisory : null;

    internal static string Key(string owner, string repo, string reference) => string.Concat(owner, "/", repo, "@", reference);

    internal bool Contains(string key) => _entries.ContainsKey(key);

    internal bool IsSkipped(string key) => _entries.TryGetValue(key, out var entry) && entry.State == OnlineAuditState.Skipped;

    internal void Add(string key, OnlineAuditEntry entry)
    {
        if (_entries.TryAdd(key, entry) && entry.State == OnlineAuditState.Failed)
        {
            Interlocked.Increment(ref _failedCount);
        }
    }

    internal void AddSkipped(string key)
    {
        if (_entries.TryAdd(key, new OnlineAuditEntry(OnlineAuditState.Skipped, null, null)))
        {
            Interlocked.Increment(ref _skippedCount);
        }
    }
}

internal enum OnlineAuditState : byte
{
    Resolved,
    Skipped,
    Failed,
}

internal readonly record struct OnlineAuditEntry(OnlineAuditState State, ActionAdvisory? Advisory, ActionRefResolution? Resolution);

/// <summary>An action reference identified for online audit during AST traversal.</summary>
/// <param name="LockedCommit">
/// The SHA-1 commit that <c>.github/workflows/actions.lock</c> records for a step of an onboarded workflow, when it
/// differs from <paramref name="Reference"/>. GitHub runs this commit instead of resolving the ref.
/// </param>
public readonly record struct ActionAuditTarget(
    string UsesText,
    string Owner,
    string Repo,
    string Reference,
    TextRange Location,
    string FilePath,
    string? LockedCommit = null)
{
    /// <summary>Gets whether the reference is a full 40-character commit SHA.</summary>
    public bool IsCommitSha => IsFullCommitSha(Reference);

    /// <summary>The commit that GitHub runs, when the file or the lockfile fixes it: the locked commit, or a SHA as written.</summary>
    public string? Commit => LockedCommit ?? (IsCommitSha ? Reference : null);
}
