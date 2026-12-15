using System.Diagnostics;
using System.Text.Json;
using Seiton.Commands;

namespace Seiton.Tests;

public sealed class CliFormatArgsTests
{
    [Test]
    [Arguments("-f", false)]
    [Arguments("--format", false)]
    [Arguments("--format=json", false)]
    [Arguments("--format", true)]
    [NotInParallel("ProcessState")]
    public async Task Check_FormatPrecedence_UsesParsedOption(string ignore, bool explicitText)
    {
        // The child process must not find a config file in the working directory or read the SEITON_* settings of this process.
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "seiton-format-" + Guid.NewGuid().ToString("N")));
        try
        {
            var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = root.FullName,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                ArgumentList = { typeof(CheckCommand).Assembly.Location, "check", "--ignore", ignore },
            };
            if (explicitText)
            {
                startInfo.ArgumentList.Add("--format");
                startInfo.ArgumentList.Add("text");
            }

            startInfo.ArgumentList.Add("-");
            foreach (var name in startInfo.Environment.Keys.Where(static key => key.StartsWith("SEITON_", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                startInfo.Environment.Remove(name);
            }

            startInfo.Environment["SEITON_FORMAT"] = "json";
            using var process = Process.Start(startInfo)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync("jobs: [\n");
            process.StandardInput.Close();
            await process.WaitForExitAsync();
            await Assert.That(process.ExitCode).IsEqualTo(ExitCode.LintIssuesFound).Because(await stderr);
            var output = await stdout;
            if (explicitText)
            {
                await Assert.That(output).Contains("error[syntax-check]");
            }
            else
            {
                using var json = JsonDocument.Parse(output);
                await Assert.That(json.RootElement[0].GetProperty("ruleId").GetString()).IsEqualTo("syntax-check");
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
