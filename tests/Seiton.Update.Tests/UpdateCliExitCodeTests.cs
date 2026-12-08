using System.Diagnostics;

namespace Seiton.Update.Tests;

public sealed class UpdateCliExitCodeTests
{
    [Test]
    public async Task Verify_StaleGeneratedFile_ExitsWithParityCode()
    {
        // A repository root with the unpinned-tools source and no generated file. verify finds the generated data stale.
        var tempRepo = CreateTempRepo();
        try
        {
            var sourceDir = Path.Combine(tempRepo, "data", "sources", "unpinned-tools", "github");
            Directory.CreateDirectory(sourceDir);
            File.Copy(
                Path.Combine(FindRepoRoot(), "data", "sources", "unpinned-tools", "github", "unpinned_tools.json"),
                Path.Combine(sourceDir, "unpinned_tools.json"));

            var (exitCode, output) = await RunUpdateAsync(tempRepo, "verify", "--dataset", "unpinned-tools");

            await Assert.That(exitCode).IsEqualTo(4).Because(output);
            await Assert.That(output).Contains("[verify:unpinned-tools] generated file is stale");
            await Assert.That(output).DoesNotContain("InvalidOperationException");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task Verify_UnsupportedDataset_ExitsWithGeneralFailureCode()
    {
        var tempRepo = CreateTempRepo();
        try
        {
            var (exitCode, output) = await RunUpdateAsync(tempRepo, "verify", "--dataset", "no-such-dataset");

            await Assert.That(exitCode).IsEqualTo(1).Because(output);
            await Assert.That(output).Contains("Unsupported verify dataset: no-such-dataset");
            await Assert.That(output).DoesNotContain("InvalidOperationException");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    private static string CreateTempRepo()
    {
        var tempRepo = Path.Combine(Path.GetTempPath(), "seiton-update-exit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRepo);
        File.WriteAllText(Path.Combine(tempRepo, "seiton.slnx"), "<Solution />");
        return tempRepo;
    }

    private static async Task<(int ExitCode, string Output)> RunUpdateAsync(string workingDirectory, params string[] args)
    {
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Seiton.Update.dll"));
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout + await stderr);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "seiton.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repository root not found from test base directory.");
    }
}
