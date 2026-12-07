using System.Collections.Concurrent;
using Seiton.Core.Linting.PinRemediation;
using Seiton.Core.Parsing;

using static Seiton.Core.Linting.ActionRefHelpers;

namespace Seiton.Core.Linting.OnlineAudit;

/// <summary>
/// Resolves the targets that <see cref="IOnlineRule"/> instances collected during a lint into
/// <see cref="Results"/>. A lint with <see cref="LintConfig.OnlineAudit"/> set to the results then evaluates the
/// online rules during traversal, so their diagnostics take severity overrides and suppression like any other rule.
/// The providers apply <c>network.timeout-seconds</c> to each of their requests.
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

    /// <summary>The resolved data of every target that this engine has seen.</summary>
    public OnlineAuditResults Results { get; } = new(ignorePinningActions ?? Array.Empty<IgnoreActionEntry>());

    /// <summary>
    /// Resolves the targets that <paramref name="onlineRules"/> collected and <see cref="Results"/> does not hold yet.
    /// With <c>network.on-error: fail</c> the first lookup error is thrown: it cancels the lookups in flight, and no
    /// other lookup starts.
    /// </summary>
    /// <returns>The number of new lookups, failed ones included. Zero means a new lint reports nothing new.</returns>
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

        // A lookup that throws cancels the token of the others, and the loop throws the first exception.
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, networkConfig.MaxConcurrency),
            CancellationToken = cancellationToken,
        };
        await Parallel.ForEachAsync(lookups, options, async (lookup, token) => Results.Add(lookup.Key, await ResolveLookupAsync(lookup, token)));
        return lookups.Count;
    }

    /// <summary>
    /// One lookup per reference: the ref as written, and the locked commit of a step that the lockfile covers.
    /// <c>ignore-actions</c> matches the ref as written: such a target is recorded as ignored and adds no lookup, and
    /// another target that needs the same reference still looks it up.
    /// </summary>
    private List<Lookup> CollectNewLookups(IReadOnlyList<ActionAuditTarget> targets)
    {
        var lookups = new List<Lookup>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (Results.IsIgnored(target))
            {
                Results.CountIgnored(target);
                continue;
            }

            AddLookup(lookups, seen, target.Owner, target.Repo, target.Reference);

            // The same ref can be locked to another commit in another workflow's lockfile.
            if (target.LockedCommit is { } commit)
            {
                AddLookup(lookups, seen, target.Owner, target.Repo, commit);
            }
        }

        return lookups;
    }

    private void AddLookup(List<Lookup> lookups, HashSet<string> seen, string owner, string repo, string reference)
    {
        var key = OnlineAuditResults.Key(owner, repo, reference);
        if (seen.Add(key) && !Results.Contains(key))
        {
            lookups.Add(new Lookup(key, owner, repo, reference));
        }
    }

    private async Task<OnlineAuditEntry> ResolveLookupAsync(Lookup lookup, CancellationToken cancellationToken)
    {
        try
        {
            // A locked commit gets an advisory lookup too, so that the result of a key does not depend on which target came first.
            ActionAdvisory? advisory = null;
            if (advisoryProvider is not null)
            {
                advisory = await advisoryProvider.GetAdvisoryAsync(lookup.Owner, lookup.Repo, lookup.Reference, cancellationToken);
            }

            ActionRefResolution? resolution = null;
            if (refResolver is not null)
            {
                resolution = await refResolver.ResolveAsync(lookup.Owner, lookup.Repo, lookup.Reference, cancellationToken);
            }

            return new OnlineAuditEntry(OnlineAuditState.Resolved, advisory, resolution);
        }
        catch when (networkConfig.OnError == NetworkErrorMode.Skip && !cancellationToken.IsCancellationRequested)
        {
            return new OnlineAuditEntry(OnlineAuditState.Failed, null, null);
        }
    }

    private readonly record struct Lookup(string Key, string Owner, string Repo, string Reference);
}

/// <summary>
/// The resolved data per action reference (<c>owner/repo@ref</c>) that online rules read during a lint.
/// Safe for concurrent use.
/// </summary>
public sealed class OnlineAuditResults
{
    private readonly ConcurrentDictionary<string, OnlineAuditEntry> _entries = new(StringComparer.Ordinal);
    private readonly CompiledIgnoreActionEntry[] _ignoreActions;

    // Only counts. A ref as written that is ignored can be the locked commit of a step that is not, so the
    // lookup entries do not record it.
    private readonly ConcurrentDictionary<string, byte> _ignored = new(StringComparer.Ordinal);
    private int _failedCount;

    internal OnlineAuditResults(IReadOnlyList<IgnoreActionEntry> ignoreActions)
    {
        _ignoreActions = new CompiledIgnoreActionEntry[ignoreActions.Count];
        for (var i = 0; i < ignoreActions.Count; i++)
        {
            _ignoreActions[i] = new CompiledIgnoreActionEntry(ignoreActions[i].NamePattern, ignoreActions[i].RefPattern);
        }
    }

    /// <summary>The number of references as written that <c>fix.pinning.ignore-actions</c> excluded from the online rules.</summary>
    public int SkippedCount => _ignored.Count;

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

    /// <summary>
    /// Whether <c>fix.pinning.ignore-actions</c> matches the ref as written of <paramref name="target"/>. The online
    /// rules do not report on it. It matches the patterns, so the answer does not depend on which targets were resolved.
    /// </summary>
    internal bool IsIgnored(in ActionAuditTarget target)
    {
        if (_ignoreActions.Length == 0)
        {
            return false;
        }

        var name = target.Owner + "/" + target.Repo;
        for (var i = 0; i < _ignoreActions.Length; i++)
        {
            var entry = _ignoreActions[i];
            if (ActionRefHelpers.WildcardMatch(name, entry.NamePattern) && ActionRefHelpers.WildcardMatch(target.Reference, entry.RefPattern))
            {
                return true;
            }
        }

        return false;
    }

    internal static string Key(string owner, string repo, string reference) => string.Concat(owner, "/", repo, "@", reference);

    internal bool Contains(string key) => _entries.ContainsKey(key);

    internal void Add(string key, OnlineAuditEntry entry)
    {
        if (_entries.TryAdd(key, entry) && entry.State == OnlineAuditState.Failed)
        {
            Interlocked.Increment(ref _failedCount);
        }
    }

    internal void CountIgnored(in ActionAuditTarget target) => _ignored.TryAdd(Key(target.Owner, target.Repo, target.Reference), 0);

    private readonly record struct CompiledIgnoreActionEntry(string NamePattern, string RefPattern);
}

internal enum OnlineAuditState : byte
{
    Resolved,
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
