using Seiton.Core.Linting;

namespace Seiton.Core.Tests;

public sealed class LocalActionOutputResolverUnitTests
{
    // GitHub resolves a ./ path from the repository root, and not from the directory of the workflow file.
    [Test]
    [Arguments("./", "root_output")]
    [Arguments("./sub", "sub_output")]
    public async Task ResolveOutputNames_DotSlashPathOutsideGithubDirectory_ResolvesFromRepositoryRoot(string uses, string expected)
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(repositoryRoot, "sub"));
            Directory.CreateDirectory(Path.Combine(repositoryRoot, ".github", "workflows", "sub"));
            File.WriteAllText(Path.Combine(repositoryRoot, "action.yml"), BuildActionYaml("root_output"));
            File.WriteAllText(Path.Combine(repositoryRoot, "sub", "action.yml"), BuildActionYaml("sub_output"));
            File.WriteAllText(Path.Combine(repositoryRoot, ".github", "workflows", "sub", "action.yml"), BuildActionYaml("beside_workflow_output"));

            var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");
            var resolver = new LocalActionOutputResolver(workflowPath);

            var resolved = resolver.ResolveOutputNames(System.Text.Encoding.UTF8.GetBytes(uses));

            await Assert.That(resolved).IsNotNull();
            await Assert.That(resolved!).IsEquivalentTo([expected]);
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
        }
    }

    // The action is outside .github/, so only the given repository root can give the base.
    [Test]
    public async Task ResolveOutputNames_DotSlashPathInActionOutsideGithubDirectory_ResolvesFromGivenRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(repositoryRoot, "sub"));
            Directory.CreateDirectory(Path.Combine(repositoryRoot, "actions", "outer", "sub"));
            File.WriteAllText(Path.Combine(repositoryRoot, "sub", "action.yml"), BuildActionYaml("sub_output"));
            File.WriteAllText(Path.Combine(repositoryRoot, "actions", "outer", "sub", "action.yml"), BuildActionYaml("beside_action_output"));

            var actionPath = Path.Combine(repositoryRoot, "actions", "outer", "action.yml");
            var resolver = new LocalActionOutputResolver(actionPath, ActionRefHelpers.NormalizePath(repositoryRoot));

            var resolved = resolver.ResolveOutputNames("./sub"u8);

            await Assert.That(resolved).IsNotNull();
            await Assert.That(resolved!).IsEquivalentTo(["sub_output"]);
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
        }
    }

    // The checkout directory of an organization's .github repository is named .github.
    // The parent of the checkout has a sub/action.yml too, so a wrong base gives a wrong output.
    [Test]
    public async Task ResolveOutputNames_CheckoutDirectoryNamedGithub_ResolvesFromRepositoryRoot()
    {
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var repositoryRoot = Path.Combine(parent, ".github");
        try
        {
            Directory.CreateDirectory(Path.Combine(parent, "sub"));
            Directory.CreateDirectory(Path.Combine(repositoryRoot, "sub"));
            File.WriteAllText(Path.Combine(parent, "sub", "action.yml"), BuildActionYaml("parent_output"));
            File.WriteAllText(Path.Combine(repositoryRoot, "sub", "action.yml"), BuildActionYaml("sub_output"));

            var actionPath = Path.Combine(repositoryRoot, "actions", "a", "action.yml");
            var resolver = new LocalActionOutputResolver(actionPath, ActionRefHelpers.NormalizePath(repositoryRoot));

            var resolved = resolver.ResolveOutputNames("./sub"u8);

            await Assert.That(resolved).IsNotNull();
            await Assert.That(resolved!).IsEquivalentTo(["sub_output"]);
        }
        finally
        {
            TryDeleteDirectory(parent);
        }
    }

    // The action is in a repository checked out under .github/, which has its own .git.
    // GitHub reads ./ from the outer workspace, so the nested root would double the path.
    [Test]
    public async Task ResolveOutputNames_RepositoryInsideGithubDirectory_ResolvesFromOuterRoot()
    {
        var outerRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var nestedRoot = Path.Combine(outerRoot, ".github", "actions", "private");
        try
        {
            Directory.CreateDirectory(Path.Combine(nestedRoot, "common"));
            File.WriteAllText(Path.Combine(nestedRoot, "common", "action.yml"), BuildActionYaml("common_output"));

            var actionPath = Path.Combine(nestedRoot, "setup", "action.yml");
            var resolver = new LocalActionOutputResolver(actionPath, ActionRefHelpers.NormalizePath(nestedRoot));

            var resolved = resolver.ResolveOutputNames("./.github/actions/private/common"u8);

            await Assert.That(resolved).IsNotNull();
            await Assert.That(resolved!).IsEquivalentTo(["common_output"]);
        }
        finally
        {
            TryDeleteDirectory(outerRoot);
        }
    }

    // The parent of a checkout named .github is not in the repository.
    // The guard must stop ./.. at the root that ./ starts from, not at that parent.
    [Test]
    public async Task ResolveOutputNames_CheckoutDirectoryNamedGithub_RejectsPathAboveRepositoryRoot()
    {
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var repositoryRoot = Path.Combine(parent, ".github");
        try
        {
            Directory.CreateDirectory(Path.Combine(parent, "outside"));
            File.WriteAllText(Path.Combine(parent, "outside", "action.yml"), BuildActionYaml("outside_output"));

            var actionPath = Path.Combine(repositoryRoot, "actions", "a", "action.yml");
            var resolver = new LocalActionOutputResolver(actionPath, ActionRefHelpers.NormalizePath(repositoryRoot));

            var resolved = resolver.ResolveOutputNames("./../outside"u8);

            await Assert.That(resolved).IsNull();
        }
        finally
        {
            TryDeleteDirectory(parent);
        }
    }

    [Test]
    public async Task ResolveOutputNames_SelfRepositoryReference_ResolvesFromRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var actionDirectory = Path.Combine(repositoryRoot, ".github", "actions", "sample");
            Directory.CreateDirectory(actionDirectory);
            File.WriteAllText(Path.Combine(actionDirectory, "action.yml"), BuildActionYaml("self_output"));

            var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");
            var resolver = new LocalActionOutputResolver(workflowPath);

            var resolved = resolver.ResolveOutputNames("$/.github/actions/sample"u8);

            await Assert.That(resolved).IsNotNull();
            await Assert.That(resolved![0]).IsEqualTo("self_output");
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
        }
    }

    // A copy of a repository, such as a test fixture, is nested in a Git repository.
    // GitHub reads $/ from the root of the Git repository, so the action outside the copy is read.
    // ./ still starts at the copy.
    [Test]
    public async Task ResolveOutputNames_NestedGithubFixture_DistinguishesWorkspaceAndSelfRepositoryRoots()
    {
        var gitRepositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(gitRepositoryRoot, ".git"));
            var fixtureRoot = Path.Combine(gitRepositoryRoot, "fixtures", "sample");
            var gitActionDirectory = Path.Combine(gitRepositoryRoot, ".github", "actions", "sample");
            var fixtureActionDirectory = Path.Combine(fixtureRoot, ".github", "actions", "sample");
            Directory.CreateDirectory(gitActionDirectory);
            Directory.CreateDirectory(fixtureActionDirectory);
            File.WriteAllText(Path.Combine(gitActionDirectory, "action.yml"), BuildActionYaml("self_repository_output"));
            File.WriteAllText(Path.Combine(fixtureActionDirectory, "action.yml"), BuildActionYaml("workspace_output"));

            var workflowPath = Path.Combine(fixtureRoot, ".github", "workflows", "caller.yml");
            var resolver = new LocalActionOutputResolver(workflowPath);

            var workspaceResolved = resolver.ResolveOutputNames("./.github/actions/sample"u8);
            var selfRepositoryResolved = resolver.ResolveOutputNames("$/.github/actions/sample"u8);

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

    // ./../../.github/actions/sample and $/.github/actions/sample give the same full path, but only $/ is in its bound.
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
            var gitActionDirectory = Path.Combine(gitRepositoryRoot, ".github", "actions", "sample");
            Directory.CreateDirectory(gitActionDirectory);
            File.WriteAllText(Path.Combine(gitActionDirectory, "action.yml"), BuildActionYaml("self_repository_output"));

            var workflowPath = Path.Combine(gitRepositoryRoot, "fixtures", "sample", ".github", "workflows", "caller.yml");
            var resolver = new LocalActionOutputResolver(workflowPath);

            string[]? dotSlashResolved;
            string[]? selfRepositoryResolved;
            if (dotSlashFirst)
            {
                dotSlashResolved = resolver.ResolveOutputNames("./../../.github/actions/sample"u8);
                selfRepositoryResolved = resolver.ResolveOutputNames("$/.github/actions/sample"u8);
            }
            else
            {
                selfRepositoryResolved = resolver.ResolveOutputNames("$/.github/actions/sample"u8);
                dotSlashResolved = resolver.ResolveOutputNames("./../../.github/actions/sample"u8);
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

    // The directory is in the repository, but the action.yml in it is a symbolic link to a file outside.
    // $/ must not read that file, also when ./ read the same directory first and cached its outputs.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ResolveOutputNames_SelfRepositoryMetadataFileIsSymbolicLink_ReturnsNull(bool dotSlashFirst)
    {
        var testRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var repositoryRoot = Path.Combine(testRoot, "repository");
        try
        {
            Directory.CreateDirectory(Path.Combine(repositoryRoot, ".git"));
            Directory.CreateDirectory(Path.Combine(testRoot, "outside"));
            var outsideMetadata = Path.Combine(testRoot, "outside", "action.yml");
            File.WriteAllText(outsideMetadata, BuildActionYaml("outside_output"));
            var actionDirectory = Path.Combine(repositoryRoot, ".github", "actions", "sample");
            Directory.CreateDirectory(actionDirectory);
            if (!TryCreateFileSymbolicLink(Path.Combine(actionDirectory, "action.yml"), outsideMetadata))
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }

            var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");
            var resolver = new LocalActionOutputResolver(workflowPath);
            if (dotSlashFirst)
            {
                resolver.ResolveOutputNames("./.github/actions/sample"u8);
            }

            var resolved = resolver.ResolveOutputNames("$/.github/actions/sample"u8);

            await Assert.That(resolved).IsNull();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    // The bound of $/ is the root of the Git repository, so a path above it is still rejected.
    // The bound of ./ stays at the copy.
    [Test]
    [Arguments("$/../outside")]
    [Arguments("./../../.github/actions/sample")]
    public async Task ResolveOutputNames_NestedGithubFixture_RejectsPathAboveItsRoot(string uses)
    {
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var gitRepositoryRoot = Path.Combine(parent, "repository");
        try
        {
            Directory.CreateDirectory(Path.Combine(gitRepositoryRoot, ".git"));
            Directory.CreateDirectory(Path.Combine(parent, "outside"));
            File.WriteAllText(Path.Combine(parent, "outside", "action.yml"), BuildActionYaml("outside_output"));
            var gitActionDirectory = Path.Combine(gitRepositoryRoot, ".github", "actions", "sample");
            Directory.CreateDirectory(gitActionDirectory);
            File.WriteAllText(Path.Combine(gitActionDirectory, "action.yml"), BuildActionYaml("self_repository_output"));

            var workflowPath = Path.Combine(gitRepositoryRoot, "fixtures", "sample", ".github", "workflows", "caller.yml");
            var resolver = new LocalActionOutputResolver(workflowPath);

            var resolved = resolver.ResolveOutputNames(System.Text.Encoding.UTF8.GetBytes(uses));

            await Assert.That(resolved).IsNull();
        }
        finally
        {
            TryDeleteDirectory(parent);
        }
    }

    [Test]
    public async Task ResolveOutputNames_EquivalentGithubActionPaths_UsesCachedResolvedOutputs()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var actionDirectory = Path.Combine(repositoryRoot, ".github", "actions", "sample");
            Directory.CreateDirectory(actionDirectory);
            File.WriteAllText(Path.Combine(actionDirectory, "action.yml"), BuildActionYaml("cached_output"));

            var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");
            var resolver = new LocalActionOutputResolver(workflowPath);

            var first = resolver.ResolveOutputNames("./.github/actions/sample"u8);
            await Assert.That(first).IsNotNull();
            await Assert.That(first!).Count().IsEqualTo(1);
            await Assert.That(first[0]).IsEqualTo("cached_output");

            File.Delete(Path.Combine(actionDirectory, "action.yml"));

            var second = resolver.ResolveOutputNames("././.github/actions/sample"u8);
            await Assert.That(second).IsNotNull();
            await Assert.That(second!).Count().IsEqualTo(1);
            await Assert.That(second[0]).IsEqualTo("cached_output");
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
        }
    }

    [Test]
    public async Task ResolveOutputNames_NonAsciiGithubActionPath_ResolvesUtf8Path()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var actionDirectory = Path.Combine(repositoryRoot, ".github", "actions", "日本語");
            Directory.CreateDirectory(actionDirectory);
            File.WriteAllText(Path.Combine(actionDirectory, "action.yml"), BuildActionYaml("unicode_output"));

            var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");
            var resolver = new LocalActionOutputResolver(workflowPath);

            var resolved = resolver.ResolveOutputNames("./.github/actions/日本語"u8);

            await Assert.That(resolved).IsNotNull();
            await Assert.That(resolved!).Count().IsEqualTo(1);
            await Assert.That(resolved[0]).IsEqualTo("unicode_output");
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
        }
    }

    [Test]
    public async Task ResolveOutputNames_PathTraversal_ReturnsNull()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var externalRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            // Create the workflow directory so the resolver can compute paths
            var workflowDirectory = Path.Combine(repositoryRoot, ".github", "workflows");
            Directory.CreateDirectory(workflowDirectory);
            var workflowPath = Path.Combine(workflowDirectory, "caller.yml");

            // Create an action.yml OUTSIDE the repository root
            var externalActionDirectory = Path.Combine(externalRoot, "escaped-action");
            Directory.CreateDirectory(externalActionDirectory);
            File.WriteAllText(Path.Combine(externalActionDirectory, "action.yml"), BuildActionYaml("escaped_output"));

            // Compute a relative path from the workflow directory to the external action
            var escapedRelativePath = Path.GetRelativePath(workflowDirectory, externalActionDirectory)
                .Replace(Path.DirectorySeparatorChar, '/');

            var resolver = new LocalActionOutputResolver(workflowPath);

            // The file exists, but traversal guard must block it
            var result = resolver.ResolveOutputNames(System.Text.Encoding.UTF8.GetBytes(escapedRelativePath));

            await Assert.That(result).IsNull();
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
            TryDeleteDirectory(externalRoot);
        }
    }

    // A './' path is lexically inside the repository, but its action.yml is a link to a file outside.
    [Test]
    public async Task ResolveOutputNames_DotSlashMetadataLinkOutsideRepository_ReturnsNull()
    {
        var testRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var repositoryRoot = Path.Combine(testRoot, "repository");
        try
        {
            Directory.CreateDirectory(Path.Combine(repositoryRoot, ".git"));
            Directory.CreateDirectory(Path.Combine(testRoot, "outside"));
            var outsideMetadata = Path.Combine(testRoot, "outside", "action.yml");
            File.WriteAllText(outsideMetadata, BuildActionYaml("outside_output"));
            var actionDirectory = Path.Combine(repositoryRoot, ".github", "actions", "linked");
            Directory.CreateDirectory(actionDirectory);
            Directory.CreateDirectory(Path.Combine(repositoryRoot, ".github", "workflows"));
            if (!TryCreateFileSymbolicLink(Path.Combine(actionDirectory, "action.yml"), outsideMetadata))
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }

            var resolver = new LocalActionOutputResolver(Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml"));

            await Assert.That(resolver.ResolveOutputNames("./.github/actions/linked"u8)).IsNull();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    [Test]
    public async Task ResolveOutputNames_RelativeParentWithinRepo_NotBlockedByTraversalCheck()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var actionDirectory = Path.Combine(repositoryRoot, ".github", "actions", "foo");
            Directory.CreateDirectory(actionDirectory);
            File.WriteAllText(Path.Combine(actionDirectory, "action.yml"), BuildActionYaml("parent_output"));

            var nestedWorkflowDirectory = Path.Combine(repositoryRoot, ".github", "workflows", "nested");
            Directory.CreateDirectory(nestedWorkflowDirectory);
            var workflowPath = Path.Combine(nestedWorkflowDirectory, "caller.yml");
            var resolver = new LocalActionOutputResolver(workflowPath);

            var result = resolver.ResolveOutputNames("../../actions/foo"u8);

            await Assert.That(result).IsNotNull();
            await Assert.That(result!).Count().IsEqualTo(1);
            await Assert.That(result[0]).IsEqualTo("parent_output");
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
        }
    }

    private static string BuildActionYaml(string outputName)
    {
        return $$"""
            name: Sample Action
            description: Sample description
            outputs:
              {{outputName}}:
                description: Example output
            runs:
              using: composite
              steps:
                - run: echo ok
                  shell: bash
            """;
    }

    private static bool TryCreateFileSymbolicLink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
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
            Console.Error.WriteLine($"Failed to delete temporary directory '{path}': {ex}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Console.Error.WriteLine($"Failed to delete temporary directory '{path}': {ex}");
        }
    }
}
