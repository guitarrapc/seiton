using System.Text.Json;
using System.Text.RegularExpressions;
using Seiton.Commands;
using Seiton.Output;

namespace Seiton.Tests;

[NotInParallel("ProcessState")]
public sealed class RulesCommandTests
{
    [Test]
    public async Task Run_JsonFormat_UsesExpectedCamelCasePropertyNames()
    {
        var originalConfig = Environment.GetEnvironmentVariable("SEITON_CONFIG");
        var originalCurrentDirectory = Environment.CurrentDirectory;
        var tempDirectory = Path.Combine(Path.GetTempPath(), "Seiton.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
            Environment.SetEnvironmentVariable("SEITON_CONFIG", null);
            Environment.CurrentDirectory = tempDirectory;

            var exitCode = RulesCommand.Run(
                config: null,
                format: OutputFormat.Json,
                output: stdout,
                error: stderr);

            await Assert.That(exitCode).IsEqualTo(ExitCode.Success);
            await Assert.That(stderr.ToString()).IsEqualTo(string.Empty);

            using var document = JsonDocument.Parse(stdout.ToString());
            var root = document.RootElement;
            await Assert.That(root.ValueKind).IsEqualTo(JsonValueKind.Array);
            await Assert.That(root.GetArrayLength()).IsGreaterThan(0);

            var jobStructure = FindRule(root, "job-structure");
            await Assert.That(jobStructure.ValueKind).IsEqualTo(JsonValueKind.Object);
            await Assert.That(jobStructure.TryGetProperty("id", out _)).IsTrue();
            await Assert.That(jobStructure.TryGetProperty("name", out _)).IsTrue();
            await Assert.That(jobStructure.TryGetProperty("enabled", out _)).IsTrue();
            await Assert.That(jobStructure.TryGetProperty("type", out _)).IsTrue();
            await Assert.That(jobStructure.TryGetProperty("defaultSeverity", out _)).IsTrue();
            await Assert.That(jobStructure.TryGetProperty("supportsAutoFix", out _)).IsTrue();
            await Assert.That(jobStructure.TryGetProperty("supportsWorkflow", out _)).IsTrue();
            await Assert.That(jobStructure.TryGetProperty("supportsAction", out _)).IsTrue();
            await Assert.That(jobStructure.TryGetProperty("reason", out _)).IsTrue();

            await Assert.That(jobStructure.TryGetProperty("DefaultSeverity", out _)).IsFalse();
            await Assert.That(jobStructure.TryGetProperty("SupportsAutoFix", out _)).IsFalse();
            await Assert.That(jobStructure.GetProperty("id").GetString()).IsEqualTo("job-structure");
        }
        finally
        {
            Environment.SetEnvironmentVariable("SEITON_CONFIG", originalConfig);
            Environment.CurrentDirectory = originalCurrentDirectory;

            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Test]
    public async Task Run_SarifFormat_WritesErrorToInjectedWriter()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = RulesCommand.Run(
            config: null,
            format: OutputFormat.Sarif,
            output: stdout,
            error: stderr);

        await Assert.That(exitCode).IsEqualTo(ExitCode.InvalidOptions);
        await Assert.That(stderr.ToString()).Contains("SARIF");
        await Assert.That(stdout.ToString()).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Run_GitHubActionsFormat_WritesErrorToInjectedWriter()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = RulesCommand.Run(
            config: null,
            format: OutputFormat.GitHubActions,
            output: stdout,
            error: stderr);

        await Assert.That(exitCode).IsEqualTo(ExitCode.InvalidOptions);
        await Assert.That(stderr.ToString()).Contains("github-actions");
        await Assert.That(stdout.ToString()).IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments(OutputFormat.FlowJson, "flow-json")]
    [Arguments(OutputFormat.FlowMermaid, "flow-mermaid")]
    public async Task Run_FlowFormat_WritesErrorToInjectedWriter(OutputFormat format, string formatName)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = RulesCommand.Run(
            config: null,
            format: format,
            output: stdout,
            error: stderr);

        await Assert.That(exitCode).IsEqualTo(ExitCode.InvalidOptions);
        await Assert.That(stderr.ToString()).Contains(formatName);
        await Assert.That(stdout.ToString()).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Run_TextFormat_OnGitHubActionsRunner_RemainsTextAndSucceeds()
    {
        var originalGha = Environment.GetEnvironmentVariable("GITHUB_ACTIONS");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        try
        {
            Environment.SetEnvironmentVariable("GITHUB_ACTIONS", "true");

            var exitCode = RulesCommand.Run(
                config: null,
                format: OutputFormat.Text,
                output: stdout,
                error: stderr);

            await Assert.That(exitCode).IsEqualTo(ExitCode.Success);
            await Assert.That(stdout.ToString()).Contains("rules total");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUB_ACTIONS", originalGha);
        }
    }

    [Test]
    public async Task Run_NonExistentConfig_WritesErrorToInjectedWriter()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = RulesCommand.Run(
            config: "/nonexistent/path/seiton.yaml",
            format: OutputFormat.Text,
            output: stdout,
            error: stderr);

        await Assert.That(exitCode).IsEqualTo(ExitCode.FatalError);
        await Assert.That(stderr.ToString()).IsNotEqualTo(string.Empty);
        await Assert.That(stdout.ToString()).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task SkillRulesReference_TableMatchesRulesCommandOutput()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "Seiton.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
            var installCode = InstallCommand.Run(skills: true, target: "claude", output: null, force: false, ci: false, baseDirectory: tempDirectory, new StringWriter(), new StringWriter());
            await Assert.That(installCode).IsEqualTo(ExitCode.Success);

            // An explicit empty config gives the default rule states. Without it the config comes from the current directory,
            // which tests under another lock key change while this test runs.
            var configPath = Path.Combine(tempDirectory, "seiton.yaml");
            File.WriteAllText(configPath, string.Empty);
            var exitCode = RulesCommand.Run(config: configPath, format: OutputFormat.Json, output: stdout, error: stderr);
            await Assert.That(exitCode).IsEqualTo(ExitCode.Success);

            // Each catalog rule as the skill table writes it: | id | severity | fix | scope | default |
            var expected = new SortedDictionary<string, string>(StringComparer.Ordinal);
            using var document = JsonDocument.Parse(stdout.ToString());
            foreach (var rule in document.RootElement.EnumerateArray())
            {
                var supportsWorkflow = rule.GetProperty("supportsWorkflow").GetBoolean();
                var supportsAction = rule.GetProperty("supportsAction").GetBoolean();
                var scope = supportsWorkflow && supportsAction ? "both" : supportsWorkflow ? "workflow" : "action";
                var fix = rule.GetProperty("supportsAutoFix").GetBoolean() ? "yes" : "no";
                var state = rule.GetProperty("enabled").GetBoolean() ? "on" : "opt-in";
                expected[rule.GetProperty("id").GetString()!] = $"{rule.GetProperty("defaultSeverity").GetString()} | {fix} | {scope} | {state}";
            }

            var rulesPath = Path.Combine(tempDirectory, ".claude", "skills", "seiton", "references", "rules.md");
            var documented = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var mismatches = new List<string>();
            foreach (var line in File.ReadAllLines(rulesPath))
            {
                if (!line.StartsWith('|') || line.StartsWith("|---", StringComparison.Ordinal) || line.StartsWith("| Rule ID |", StringComparison.Ordinal))
                    continue;

                // A row that this pattern does not read, or a second row of a rule, would hide a wrong row from the checks below.
                var match = Regex.Match(line, @"^\| ([a-z0-9-]+) \| (\w+) \| (\w+) \| ([\w-]+) \| ([\w-]+) \|\s*$");
                if (!match.Success)
                    mismatches.Add($"unparsed: {line}");
                else if (!documented.TryAdd(match.Groups[1].Value, $"{match.Groups[2].Value} | {match.Groups[3].Value} | {match.Groups[4].Value} | {match.Groups[5].Value}"))
                    mismatches.Add($"duplicate: {match.Groups[1].Value}");
            }

            foreach (var (id, value) in expected)
            {
                if (!documented.TryGetValue(id, out var row))
                    mismatches.Add($"missing: {id} | {value}");
                else if (row != value)
                    mismatches.Add($"stale: {id} | {row} (expected {value})");
            }

            foreach (var id in documented.Keys)
            {
                if (!expected.ContainsKey(id))
                    mismatches.Add($"unknown: {id}");
            }

            await Assert.That(string.Join("\n", mismatches)).IsEqualTo(string.Empty);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    private static JsonElement FindRule(JsonElement root, string ruleId)
    {
        foreach (var entry in root.EnumerateArray())
        {
            if (entry.TryGetProperty("id", out var id)
                && string.Equals(id.GetString(), ruleId, StringComparison.Ordinal))
            {
                return entry;
            }
        }

        throw new InvalidOperationException($"Rule '{ruleId}' not found in JSON output.");
    }
}
