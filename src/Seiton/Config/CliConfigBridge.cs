using Seiton.Core.Linting;
using Seiton.Output;

namespace Seiton.Config;

public static class CliConfigBridge
{
    /// <summary>
    /// Resolve the config file path using precedence: explicit flag > env var > discovery.
    /// Returns a resolution with a null path when no config file exists (valid: use defaults).
    /// Throws if an explicit path was given but the file does not exist.
    /// </summary>
    public static ConfigPathResolution ResolveConfigPath(string? explicitConfigPath)
    {
        if (!string.IsNullOrEmpty(explicitConfigPath))
        {
            if (!File.Exists(explicitConfigPath))
                throw new FileNotFoundException($"config file not found: {explicitConfigPath}", explicitConfigPath);
            return new ConfigPathResolution(explicitConfigPath, ConfigPathSource.ExplicitFlag);
        }

        var envConfigPath = Environment.GetEnvironmentVariable("SEITON_CONFIG");
        if (!string.IsNullOrEmpty(envConfigPath))
        {
            if (!File.Exists(envConfigPath))
                throw new FileNotFoundException($"config file not found: {envConfigPath}", envConfigPath);
            return new ConfigPathResolution(envConfigPath, ConfigPathSource.EnvironmentVariable);
        }

        return DiscoverConfigPath(Environment.CurrentDirectory);
    }

    internal static ConfigPathResolution DiscoverConfigPath(string discoveryStartDirectory)
    {
        var discoveryStart = Path.GetFullPath(discoveryStartDirectory);
        var discovered = LintConfigLibrary.FindRecommendedConfigPath(discoveryStart);
        if (discovered is not null)
        {
            return new ConfigPathResolution(
                discovered,
                ConfigPathSource.Discovery,
                discoveryStart,
                DiscoveryLevelsWalked: 0);
        }

        return new ConfigPathResolution(null, ConfigPathSource.None, discoveryStart, DiscoveryLevelsWalked: 0);
    }

    /// <summary>
    /// Load and validate config from file, then apply CLI flag overrides.
    /// Returns null config (use defaults) if no config file found.
    /// </summary>
    public static (LintConfig? Config, Core.Parsing.Diagnostic[] Diagnostics) LoadConfig(
        string? configPath,
        bool enablePinNetwork,
        bool enableImageNetwork)
    {
        if (configPath is null)
        {
            // No config file: apply only CLI overrides to defaults
            if (enablePinNetwork || enableImageNetwork)
            {
                var config = new LintConfig
                {
                    Fix = new FixConfig
                    {
                        Pinning = new FixPinningConfig { EnableNetwork = enablePinNetwork },
                        Images = new FixImagesConfig { EnableNetwork = enableImageNetwork },
                    },
                };
                return (config, []);
            }

            return (null, []);
        }

        var result = LintConfigLibrary.ValidateFile(configPath);
        if (!result.IsValid || result.Config is null)
        {
            return (null, result.Diagnostics);
        }

        var loaded = result.Config;

        // Apply CLI overrides (flag > config file > default)
        if (enablePinNetwork || enableImageNetwork)
        {
            loaded = new LintConfig
            {
                Utf8Yaml = loaded.Utf8Yaml,
                FilePath = loaded.FilePath,
                ConfigFilePath = loaded.ConfigFilePath,
                Rules = loaded.Rules,
                Exclusions = loaded.Exclusions,
                Fix = new FixConfig
                {
                    Defaults = loaded.Fix.Defaults,
                    Pinning = enablePinNetwork
                        ? loaded.Fix.Pinning with { EnableNetwork = true }
                        : loaded.Fix.Pinning,
                    Images = enableImageNetwork
                        ? loaded.Fix.Images with { EnableNetwork = true }
                        : loaded.Fix.Images,
                },
                Network = loaded.Network,
                Output = loaded.Output,
                Discovery = loaded.Discovery,
            };
        }

        return (loaded, result.Diagnostics);
    }

    /// <summary>
    /// The GHES API URL that may receive the GitHub token: the config's when the user named the config file
    /// (<c>--config</c> or <c>SEITON_CONFIG</c>), else <c>GITHUB_API_URL</c>. A discovered config file can come from the
    /// linted repository, such as a pull request from a fork, so its <c>ghes-api-url</c> is not trusted.
    /// </summary>
    internal static string? ResolveTrustedGhesApiUrl(ConfigPathSource source, LintConfig? config, string? environmentApiUrl)
        => source is ConfigPathSource.ExplicitFlag or ConfigPathSource.EnvironmentVariable
            ? config?.Network.GitHub.GhesApiUrl
            : environmentApiUrl;

    /// <summary>Returns a warning when requests go to a GHES host that does not receive the token, else null.</summary>
    internal static string? GetUntrustedGhesTokenWarning(LintConfig? config, string? trustedGhesApiUrl, bool hasToken)
    {
        var ghesApiUrl = config?.Network.GitHub.GhesApiUrl;
        if (!hasToken
            || string.IsNullOrWhiteSpace(ghesApiUrl)
            || !Uri.TryCreate(ghesApiUrl, UriKind.Absolute, out var ghesUri)
            || GitHubTokenPolicy.MayReceiveToken(ghesUri, trustedGhesApiUrl))
        {
            return null;
        }

        return $"warning: the GitHub token is not sent to network.github.ghes-api-url '{ghesUri.GetLeftPart(UriPartial.Authority)}' because the config file was discovered, not named. Pass it with --config or SEITON_CONFIG, or set GITHUB_API_URL to that URL";
    }

    /// <summary>Whether <c>SEITON_GITHUB_TOKEN</c> or <c>GITHUB_TOKEN</c> holds a token.</summary>
    internal static bool HasGitHubToken()
        => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SEITON_GITHUB_TOKEN"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GITHUB_TOKEN"));

    /// <summary>
    /// Resolve color mode considering flags, env vars, and CI detection.
    /// </summary>
    public static bool ResolveColorEnabled(ColorMode colorFlag, bool noColorFlag)
    {
        // --no-color flag or SEITON_NO_COLOR env var
        if (noColorFlag)
            return false;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SEITON_NO_COLOR")))
            return false;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")))
            return false;

        return colorFlag switch
        {
            ColorMode.Always => true,
            ColorMode.Never => false,
            // Auto: disable in CI or when not a TTY
            _ => !IsCi() && Console.IsOutputRedirected is false,
        };
    }

    /// <summary>
    /// Resolve output format from flag, <c>SEITON_FORMAT</c>, and <c>GITHUB_ACTIONS</c> auto-default.
    /// When <paramref name="formatExplicitlySet"/> is true and the flag is <see cref="OutputFormat.Text"/>,
    /// the CLI default is not upgraded on GitHub Actions (per §3.1.1).
    /// </summary>
    public static OutputFormat ResolveOutputFormat(
        OutputFormat flagFormat,
        bool formatExplicitlySet = false,
        bool allowGitHubActionsAutoDefault = true)
    {
        if (flagFormat != OutputFormat.Text)
            return flagFormat;

        if (formatExplicitlySet)
            return OutputFormat.Text;

        var envFormat = Environment.GetEnvironmentVariable("SEITON_FORMAT");
        if (!string.IsNullOrEmpty(envFormat))
        {
            return OutputFormatParser.TryParse(envFormat, out var fromEnv)
                ? fromEnv
                : OutputFormat.Text;
        }

        if (allowGitHubActionsAutoDefault && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")))
            return OutputFormat.GitHubActions;

        return OutputFormat.Text;
    }

    private static bool IsCi() => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"));
}
