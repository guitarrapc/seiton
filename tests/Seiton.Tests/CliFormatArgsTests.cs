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
    public async Task Check_FormatPrecedence_UsesParsedOption(string ignore, bool explicitText)
    {
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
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
}
