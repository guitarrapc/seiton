using System.Diagnostics;
using System.Text.RegularExpressions;
using Seiton.Commands;

namespace Seiton.Tests;

public sealed partial class CliHelpTextTests
{
    // The help text comes from XML doc comments. An escape such as &lt; in a comment is printed as it is written.
    [Test]
    [Arguments("")]
    [Arguments("check")]
    [Arguments("init")]
    [Arguments("install")]
    [Arguments("rules")]
    [Arguments("validate-config")]
    [Arguments("version")]
    [NotInParallel("ProcessState")]
    public async Task Help_HasNoXmlEscapes(string command)
    {
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            ArgumentList = { typeof(CheckCommand).Assembly.Location },
        };
        if (command.Length > 0)
        {
            startInfo.ArgumentList.Add(command);
        }

        startInfo.ArgumentList.Add("--help");
        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        var output = await stdout + await stderr;
        await Assert.That(process.ExitCode).IsEqualTo(0).Because(output);
        await Assert.That(output).Contains("Usage:");
        await Assert.That(XmlEscape().Match(output).Value).IsEqualTo(string.Empty).Because(output);
    }

    [GeneratedRegex("&(?:lt|gt|amp|quot|apos|#[0-9]+|#x[0-9a-fA-F]+);")]
    private static partial Regex XmlEscape();
}
