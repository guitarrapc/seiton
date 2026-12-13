using Seiton.Cli;
using Seiton.Core.Linting;
using Seiton.Core.Linting.OnlineAudit;

namespace Seiton.Commands;

/// <summary>
/// The online audit of one check or fix run. It collects the targets of the online rules, resolves them through the
/// GitHub API, and holds the results that the lint reads (<see cref="LintConfig.OnlineAudit"/>).
/// </summary>
internal sealed class OnlineAuditSession : IDisposable
{
    private static readonly string[] TokenEnvVars = ["SEITON_GITHUB_TOKEN", "GITHUB_TOKEN"];

    // known-vulnerable-actions has no advisory source yet, so only these rules have data to read.
    private static readonly RuleId[] RefResolutionRules = [RuleId.ImpostorCommit, RuleId.RefConfusion, RuleId.StaleActionRefs];

    private readonly OnlineAuditEngine _engine;
    private readonly HttpClient? _httpClient;

    private OnlineAuditSession(OnlineAuditEngine engine, HttpClient? httpClient)
    {
        _engine = engine;
        _httpClient = httpClient;
    }

    internal OnlineAuditResults Results => _engine.Results;

    /// <summary>Creates a session when <paramref name="config"/> enables an online rule that has data to read; otherwise returns null.</summary>
    /// <param name="refResolver">A resolver to use instead of the GitHub API, for tests.</param>
    /// <param name="trustedGhesApiUrl">The GHES API URL that may receive the GitHub token (<see cref="Config.CliConfigBridge.ResolveTrustedGhesApiUrl"/>).</param>
    internal static OnlineAuditSession? Create(LintConfig? config, IActionRefResolver? refResolver = null, string? trustedGhesApiUrl = null)
    {
        if (config is null || !HasRefResolutionRule(config))
        {
            return null;
        }

        HttpClient? httpClient = null;
        if (refResolver is null)
        {
            httpClient = GitHubApiHttpClientFactory.CreateForGitHubApi();
            var requestTimeout = config.Network.TimeoutSeconds > 0 ? TimeSpan.FromSeconds(config.Network.TimeoutSeconds) : (TimeSpan?)null;
            refResolver = new ActionRefResolver(httpClient, config.Network.GitHub, requestTimeout, trustedGhesApiUrl);
        }

        var engine = new OnlineAuditEngine(null, refResolver, config.Network, config.Fix.Pinning.IgnoreActions);
        return new OnlineAuditSession(engine, httpClient);
    }

    /// <summary>
    /// Lints each file once to collect the targets of the online rules, then resolves them together. Returns the
    /// content of each file as it was read (null for stdin): a lint of that content reports on every target, while
    /// a later read of the file can hold a ref that no lookup resolved.
    /// </summary>
    /// <exception cref="OnlineAuditFailedException">A lookup failed with <c>network.on-error: fail</c>.</exception>
    internal async Task<byte[]?[]> PrepareAsync(IReadOnlyList<string> files, LintConfig config, VerboseLogger verboseLogger)
    {
        var engine = new LintEngine();
        var targets = new List<ActionAuditTarget>();
        var sources = new byte[]?[files.Count];
        for (var fileIndex = 0; fileIndex < files.Count; fileIndex++)
        {
            var file = files[fileIndex];
            if (file == "-")
            {
                continue;
            }

            var source = File.ReadAllBytes(file);
            sources[fileIndex] = source;
            using (engine.Check(source, file, config))
            {
                var rules = engine.ActiveOnlineRules;
                for (var i = 0; i < rules.Count; i++)
                {
                    targets.AddRange(rules[i].CollectedTargets);
                }
            }
        }

        var start = verboseLogger.GetTimestamp();
        var lookups = await ResolveAsync(targets);
        if (verboseLogger.IsEnabled)
        {
            verboseLogger.Log("online", $"resolved {lookups} action reference(s) in {verboseLogger.GetElapsedTime(start).TotalMilliseconds:F0}ms");
        }

        return sources;
    }

    /// <summary>
    /// Resolves the targets of the latest lint that the session has not seen, such as stdin or a fixed file.
    /// Returns <c>true</c> when the lint has to run again to report on them.
    /// </summary>
    /// <exception cref="OnlineAuditFailedException">A lookup failed with <c>network.on-error: fail</c>.</exception>
    internal async Task<bool> ResolvePendingAsync(IReadOnlyList<IOnlineRule> onlineRules)
    {
        var targets = new List<ActionAuditTarget>();
        for (var i = 0; i < onlineRules.Count; i++)
        {
            targets.AddRange(onlineRules[i].CollectedTargets);
        }

        return await ResolveAsync(targets) > 0;
    }

    /// <summary>Writes a warning when lookups failed, so that missing reports do not pass for a clean result.</summary>
    internal void WriteWarnings(TextWriter writer, VerboseLogger verboseLogger)
    {
        var failed = Results.FailedCount;
        if (failed > 0)
        {
            var hint = HasToken()
                ? "network.on-error: skip"
                : "network.on-error: skip; set SEITON_GITHUB_TOKEN or GITHUB_TOKEN to raise the GitHub API rate limit";
            writer.WriteLine($"warning: online audit could not resolve {failed} action reference(s); online rules did not check them ({hint})");
        }

        if (verboseLogger.IsEnabled && Results.SkippedCount > 0)
        {
            verboseLogger.Log("online", $"skipped {Results.SkippedCount} action reference(s) that fix.pinning.ignore-actions matches");
        }
    }

    public void Dispose() => _httpClient?.Dispose();

    private async Task<int> ResolveAsync(List<ActionAuditTarget> targets)
    {
        try
        {
            return await _engine.ResolveAsync(targets);
        }
        catch (Exception ex)
        {
            throw new OnlineAuditFailedException(ex.Message, ex);
        }
    }

    /// <summary>Whether <paramref name="config"/> enables an online rule that has data to read.</summary>
    internal static bool HasRefResolutionRule(LintConfig config)
        => Array.Exists(RefResolutionRules, id => LintEngine.IsRuleEnabled(id, config));

    private static bool HasToken()
    {
        foreach (var name in TokenEnvVars)
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>An online lookup failed with <c>network.on-error: fail</c>. The run stops with a fatal error.</summary>
internal sealed class OnlineAuditFailedException(string message, Exception innerException) : Exception(message, innerException);
