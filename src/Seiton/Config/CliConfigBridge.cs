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
    /// The GHES API URL that Seiton may send requests to: <c>GITHUB_API_URL</c>, which the Actions runner sets.
    /// A config file can come from the linted repository, such as a pull request from a fork, even when it is named with
    /// <c>--config</c> or <c>SEITON_CONFIG</c>, so its <c>ghes-api-url</c> never decides alone which host is trusted.
    /// </summary>
    internal static string? ResolveTrustedGhesApiUrl()
        => Environment.GetEnvironmentVariable("GITHUB_API_URL");

    /// <summary>
    /// Returns an error when <c>ghes-api-url</c> names a host that <c>GITHUB_API_URL</c> does not name, else null. The command
    /// stops before it sends any request: the answers of that host cannot be trusted, with or without the token.
    /// </summary>
    internal static string? GetUntrustedGhesHostError(LintConfig? config, string? trustedGhesApiUrl)
    {
        var ghesApiUrl = config?.Network.GitHub.GhesApiUrl;
        if (string.IsNullOrWhiteSpace(ghesApiUrl)
            || !Uri.TryCreate(ghesApiUrl.Trim(), UriKind.Absolute, out var ghesUri)
            || GitHubApiOriginPolicy.IsTrustedOrigin(ghesUri, trustedGhesApiUrl))
        {
            return null;
        }

        return $"error: Seiton does not send requests to network.github.ghes-api-url '{ghesUri.GetLeftPart(UriPartial.Authority)}' because GITHUB_API_URL does not name that host. Set GITHUB_API_URL to the same URL";
    }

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
