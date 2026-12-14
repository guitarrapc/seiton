using Seiton.Core.Linting;

namespace Seiton.Core.Tests;

public sealed class LocalReusableWorkflowOutputResolverUnitTests
{
    [Test]
    public async Task ResolveOutputNames_SelfRepositoryReference_ResolvesFromRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var workflowDirectory = Path.Combine(repositoryRoot, ".github", "workflows");
            Directory.CreateDirectory(workflowDirectory);
            File.WriteAllText(Path.Combine(workflowDirectory, "reusable.yml"), BuildReusableWorkflowYaml("self_output"));

            var callerPath = Path.Combine(workflowDirectory, "caller.yml");
            var resolver = new LocalReusableWorkflowOutputResolver(callerPath);

            var resolved = resolver.ResolveOutputNames("$/.github/workflows/reusable.yml"u8);

            await Assert.That(resolved).IsNotNull();
            await Assert.That(resolved![0]).IsEqualTo("self_output");
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
        }
    }

    // A './' path is lexically inside the repository, but the workflow file is a link to a file outside.
    [Test]
    public async Task ResolveOutputNames_DotSlashLinkOutsideRepository_ReturnsNull()
    {
        var testRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var repositoryRoot = Path.Combine(testRoot, "repository");
        try
        {
            Directory.CreateDirectory(Path.Combine(repositoryRoot, ".git"));
            Directory.CreateDirectory(Path.Combine(testRoot, "outside"));
            var outsideWorkflow = Path.Combine(testRoot, "outside", "w.yml");
            File.WriteAllText(outsideWorkflow, BuildReusableWorkflowYaml("outside_output"));
            var workflowDirectory = Path.Combine(repositoryRoot, ".github", "workflows");
            Directory.CreateDirectory(workflowDirectory);
            try
            {
                File.CreateSymbolicLink(Path.Combine(workflowDirectory, "linked.yml"), outsideWorkflow);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }

            var resolver = new LocalReusableWorkflowOutputResolver(Path.Combine(workflowDirectory, "caller.yml"));

            await Assert.That(resolver.ResolveOutputNames("./.github/workflows/linked.yml"u8)).IsNull();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    [Test]
    public async Task ResolveOutputNames_EquivalentWorkflowPaths_UsesCachedResolvedOutputs()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var workflowDirectory = Path.Combine(repositoryRoot, ".github", "workflows");
            Directory.CreateDirectory(workflowDirectory);
            var reusableWorkflowPath = Path.Combine(workflowDirectory, "reusable.yml");
            File.WriteAllText(reusableWorkflowPath, BuildReusableWorkflowYaml("published_value"));

            var callerPath = Path.Combine(workflowDirectory, "caller.yml");
            var resolver = new LocalReusableWorkflowOutputResolver(callerPath);

            var first = resolver.ResolveOutputNames("./.github/workflows/reusable.yml"u8);
            await Assert.That(first).IsNotNull();
            await Assert.That(first!).Count().IsEqualTo(1);
            await Assert.That(first[0]).IsEqualTo("published_value");

            File.Delete(reusableWorkflowPath);

            var second = resolver.ResolveOutputNames("././.github/workflows/reusable.yml"u8);
            await Assert.That(second).IsNotNull();
            await Assert.That(second!).Count().IsEqualTo(1);
            await Assert.That(second[0]).IsEqualTo("published_value");
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
        }
    }

    // The caller is outside .github/, so only the given repository root can give the base.
    [Test]
    public async Task ResolveOutputNames_CallerOutsideGithubDirectory_ResolvesFromGivenRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var workflowDirectory = Path.Combine(repositoryRoot, ".github", "workflows");
            Directory.CreateDirectory(workflowDirectory);
            File.WriteAllText(Path.Combine(workflowDirectory, "reusable.yml"), BuildReusableWorkflowYaml("root_output"));

            var callerPath = Path.Combine(repositoryRoot, "ci", "caller.yml");
            var resolver = new LocalReusableWorkflowOutputResolver(callerPath, ActionRefHelpers.NormalizePath(repositoryRoot));

            var resolved = resolver.ResolveOutputNames("./.github/workflows/reusable.yml"u8);

            await Assert.That(resolved).IsNotNull();
            await Assert.That(resolved![0]).IsEqualTo("root_output");
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
        }
    }

    [Test]
    public async Task ResolveOutputNames_NestedGithubFixture_DistinguishesWorkspaceAndSelfRepositoryRoots()
    {
        var gitRepositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(gitRepositoryRoot, ".git"));
            var gitWorkflowDirectory = Path.Combine(gitRepositoryRoot, ".github", "workflows");
            var fixtureWorkflowDirectory = Path.Combine(gitRepositoryRoot, "fixtures", "sample", ".github", "workflows");
            Directory.CreateDirectory(gitWorkflowDirectory);
            Directory.CreateDirectory(fixtureWorkflowDirectory);
            File.WriteAllText(Path.Combine(gitWorkflowDirectory, "reusable.yml"), BuildReusableWorkflowYaml("self_repository_output"));
            File.WriteAllText(Path.Combine(fixtureWorkflowDirectory, "reusable.yml"), BuildReusableWorkflowYaml("workspace_output"));

            var callerPath = Path.Combine(fixtureWorkflowDirectory, "caller.yml");
            var resolver = new LocalReusableWorkflowOutputResolver(callerPath);

            var workspaceResolved = resolver.ResolveOutputNames("./.github/workflows/reusable.yml"u8);
            var selfRepositoryResolved = resolver.ResolveOutputNames("$/.github/workflows/reusable.yml"u8);

            await Assert.That(workspaceResolved).IsNotNull();
            await Assert.That(workspaceResolved![0]).IsEqualTo("workspace_output");
            await Assert.That(selfRepositoryResolved).IsNotNull();
            await Assert.That(selfRepositoryResolved![0]).IsEqualTo("self_repository_output");
        }
        finally
        {
            TryDeleteDirectory(gitRepositoryRoot);
        }
    }

    // ./../../.github/workflows/reusable.yml and $/.github/workflows/reusable.yml give the same full path, but only $/ is in its bound.
    // The cache must not give the result of one prefix to the other, in either order.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ResolveOutputNames_NestedGithubFixture_SamePathOutsideCopyKeepsBoundOfEachPrefix(bool dotSlashFirst)
    {
        var gitRepositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(gitRepositoryRoot, ".git"));
            var gitWorkflowDirectory = Path.Combine(gitRepositoryRoot, ".github", "workflows");
            Directory.CreateDirectory(gitWorkflowDirectory);
            File.WriteAllText(Path.Combine(gitWorkflowDirectory, "reusable.yml"), BuildReusableWorkflowYaml("self_repository_output"));

            var callerPath = Path.Combine(gitRepositoryRoot, "fixtures", "sample", ".github", "workflows", "caller.yml");
            var resolver = new LocalReusableWorkflowOutputResolver(callerPath);

            string[]? dotSlashResolved;
            string[]? selfRepositoryResolved;
            if (dotSlashFirst)
            {
                dotSlashResolved = resolver.ResolveOutputNames("./../../.github/workflows/reusable.yml"u8);
                selfRepositoryResolved = resolver.ResolveOutputNames("$/.github/workflows/reusable.yml"u8);
            }
            else
            {
                selfRepositoryResolved = resolver.ResolveOutputNames("$/.github/workflows/reusable.yml"u8);
                dotSlashResolved = resolver.ResolveOutputNames("./../../.github/workflows/reusable.yml"u8);
            }

            await Assert.That(dotSlashResolved).IsNull();
            await Assert.That(selfRepositoryResolved).IsNotNull();
            await Assert.That(selfRepositoryResolved![0]).IsEqualTo("self_repository_output");
        }
        finally
        {
            TryDeleteDirectory(gitRepositoryRoot);
        }
    }

    [Test]
    public async Task ResolveOutputNames_NonAsciiWorkflowPath_ResolvesUtf8Path()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var workflowDirectory = Path.Combine(repositoryRoot, ".github", "workflows");
            Directory.CreateDirectory(workflowDirectory);
            File.WriteAllText(Path.Combine(workflowDirectory, "再利用.yml"), BuildReusableWorkflowYaml("unicode_value"));

            var callerPath = Path.Combine(workflowDirectory, "caller.yml");
            var resolver = new LocalReusableWorkflowOutputResolver(callerPath);

            var resolved = resolver.ResolveOutputNames("./.github/workflows/再利用.yml"u8);

            await Assert.That(resolved).IsNotNull();
            await Assert.That(resolved!).Count().IsEqualTo(1);
            await Assert.That(resolved[0]).IsEqualTo("unicode_value");
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
        }
    }

    [Test]
    public async Task ResolveOutputNames_InvalidPath_ReturnsNull()
    {
        var resolver = new LocalReusableWorkflowOutputResolver("/tmp/repo/.github/workflows/caller.yml");
        var resolved = resolver.ResolveOutputNames("./\0.yml"u8);

        await Assert.That(resolved).IsNull();
    }

    private static string BuildReusableWorkflowYaml(string outputName)
    {
        // NOTE: $$$""" uses {{{...}}} for interpolation; ${{ }} in YAML stays literal.
        // Do NOT let formatters re-indent lines containing {{{...}}}.
        return $$$"""
            on:
              workflow_call:
                outputs:
                  {{{outputName}}}:
                    value: ${{ jobs.example.outputs.value }}
            jobs:
              example:
                runs-on: ubuntu-latest
                outputs:
                  value: done
                steps:
                  - run: echo ok
            """;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"Failed to delete test directory '{path}': {ex}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Console.Error.WriteLine($"Failed to delete test directory '{path}': {ex}");
        }
    }
}
