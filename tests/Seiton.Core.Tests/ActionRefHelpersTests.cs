using Seiton.Core.Linting;

namespace Seiton.Core.Tests;

public sealed class ActionRefHelpersTests
{
    [Test]
    public async Task SelfRepositoryReference_ResolvesFromRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(workflowPath, "$/.github/actions/sample", ActionRefHelpers.NormalizePath(repositoryRoot));
        var resolved = ActionRefHelpers.NormalizeFullPath(baseDirectory, "$/.github/actions/sample");
        var expected = ActionRefHelpers.NormalizePath(Path.Combine(repositoryRoot, ".github", "actions", "sample"));

        await Assert.That(baseDirectory).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
        await Assert.That(resolved).IsEqualTo(expected);
    }

    [Test]
    public async Task SelfRepositoryReference_PathTraversal_ReturnsNull()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        var resolved = ActionRefHelpers.NormalizeFullPath(repositoryRoot, "$/../outside");

        await Assert.That(resolved).IsNull();
    }

    // On Windows these become UNC paths. The check is lexical, so it never opens them.
    [Test]
    [Arguments(".///attacker.example/share/x")]
    [Arguments("./\\\\attacker.example\\share\\x")]
    [Arguments("./../outside")]
    [Arguments("../../../outside")]
    [Arguments(".//etc/ssh")]
    [Arguments("./../../../../../../../../etc/ssh")]
    public async Task IsWithinLocalReferenceRoot_PathOutsideRepository_ReturnsFalse(string uses)
    {
        var repositoryRoot = ActionRefHelpers.NormalizePath(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(workflowPath, uses, repositoryRoot);
        var resolved = ActionRefHelpers.NormalizeFullPath(baseDirectory, uses);

        await Assert.That(resolved).IsNotNull();
        await Assert.That(ActionRefHelpers.IsWithinLocalReferenceRoot(workflowPath, repositoryRoot, baseDirectory, resolved!)).IsFalse();
    }

    [Test]
    [Arguments("./.github/actions/sample")]
    [Arguments("../actions/sample")]
    [Arguments("./")]
    public async Task IsWithinLocalReferenceRoot_PathInsideRepository_ReturnsTrue(string uses)
    {
        var repositoryRoot = ActionRefHelpers.NormalizePath(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(workflowPath, uses, repositoryRoot);
        var resolved = ActionRefHelpers.NormalizeFullPath(baseDirectory, uses);

        await Assert.That(ActionRefHelpers.IsWithinLocalReferenceRoot(workflowPath, repositoryRoot, baseDirectory, resolved!)).IsTrue();
    }

    [Test]
    public async Task TryParseRemoteUses_SelfRepositoryReference_ReturnsFalse()
    {
        var parsed = ActionRefHelpers.TryParseRemoteUses("$/.github/actions/sample@v1"u8, out _);

        await Assert.That(parsed).IsFalse();
    }

    [Test]
    public async Task ResolveLocalReferenceBaseDirectory_SlashNormalizedGithubPath_UsesRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(workflowPath, "./.github/actions/sample", null);

        await Assert.That(baseDirectory).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
        await Assert.That(baseDirectory).DoesNotContain("\\");
    }

    // Every ./ path resolves from the repository root, also in a composite action.
    // No root is given, so the directory above .github/ alone must give it.
    [Test]
    [Arguments("./")]
    [Arguments("./sub")]
    [Arguments("./.github/actions/sample")]
    public async Task ResolveLocalReferenceBaseDirectory_DotSlashPath_UsesRepositoryRoot(string localPath)
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");
        var actionPath = Path.Combine(repositoryRoot, ".github", "actions", "outer", "action.yml");

        await Assert.That(ActionRefHelpers.ResolveLocalReferenceBaseDirectory(workflowPath, localPath, null)).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
        await Assert.That(ActionRefHelpers.ResolveLocalReferenceBaseDirectory(actionPath, localPath, null)).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
    }

    // Outside .github/, the root comes from the caller. Without one, the directory of the file is the base.
    [Test]
    public async Task ResolveLocalReferenceBaseDirectory_DotSlashPathOutsideGithubDirectory_UsesGivenRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var actionPath = Path.Combine(repositoryRoot, "actions", "outer", "action.yml");
        var fileDirectory = ActionRefHelpers.NormalizePath(Path.Combine(repositoryRoot, "actions", "outer"));

        var withRoot = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(actionPath, "./sub", ActionRefHelpers.NormalizePath(repositoryRoot));
        var emptyRoot = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(actionPath, "./sub", string.Empty);
        var nullRoot = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(actionPath, "./sub", null);

        await Assert.That(withRoot).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
        await Assert.That(emptyRoot).IsEqualTo(fileDirectory);
        await Assert.That(nullRoot).IsEqualTo(fileDirectory);
    }

    // The checkout directory of an organization's .github repository is named .github.
    // For a file outside the inner .github/ folder, the directory above the last .github/ is the parent of the checkout.
    // The workflow in the inner folder is the control: the directory above its last .github/ is the checkout.
    [Test]
    [Arguments("action.yml")]
    [Arguments("actions/a/action.yml")]
    [Arguments(".github/workflows/ci.yml")]
    public async Task ResolveLocalReferenceBaseDirectory_CheckoutDirectoryNamedGithub_UsesRepositoryRoot(string relativeFilePath)
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), ".github");
        var filePath = Path.Combine(repositoryRoot, relativeFilePath);

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(filePath, "./sub", ActionRefHelpers.NormalizePath(repositoryRoot));

        await Assert.That(baseDirectory).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
    }

    // A copy of another repository inside this one has its own .github/ folder, which is nearer to the file than the .git root.
    [Test]
    public async Task ResolveLocalReferenceBaseDirectory_NestedGithubDirectory_UsesDirectoryAboveGithub()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var copyRoot = Path.Combine(repositoryRoot, "fixtures", "copy");
        var workflowPath = Path.Combine(copyRoot, ".github", "workflows", "ci.yml");

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(workflowPath, "./.github/actions/sample", ActionRefHelpers.NormalizePath(repositoryRoot));

        await Assert.That(baseDirectory).IsEqualTo(ActionRefHelpers.NormalizePath(copyRoot));
    }

    // A repository checked out under .github/, or a submodule there, has a .git nearer to the file than the .github/ folder.
    // GitHub reads ./ from the outer workspace.
    [Test]
    public async Task ResolveLocalReferenceBaseDirectory_RepositoryInsideGithubDirectory_UsesDirectoryAboveGithub()
    {
        var outerRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var nestedRoot = Path.Combine(outerRoot, ".github", "actions", "private");
        var actionPath = Path.Combine(nestedRoot, "setup", "action.yml");

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(actionPath, "./.github/actions/private/common", ActionRefHelpers.NormalizePath(nestedRoot));

        await Assert.That(baseDirectory).IsEqualTo(ActionRefHelpers.NormalizePath(outerRoot));
    }

    // The file path keeps a .. segment, and the repository root does not.
    // The checkout's parent and the directory above the last .github/ are equal only after the .. is removed.
    [Test]
    public async Task ResolveLocalReferenceBaseDirectory_CheckoutDirectoryNamedGithubWithDotDotSegment_UsesRepositoryRoot()
    {
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var repositoryRoot = ActionRefHelpers.NormalizePath(Path.GetFullPath(Path.Combine(parent, ".github")));
        var actionPath = Path.Combine(parent, "a-long-directory-name-to-remove", "..", ".github", "action.yml");

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(actionPath, "./sub", repositoryRoot);

        await Assert.That(baseDirectory).IsEqualTo(repositoryRoot);
    }

    // The file path repeats the separator before .github/, so the directory above it ends in a separator.
    // The checkout's parent has no ending separator, and the two are equal only without it.
    [Test]
    public async Task ResolveLocalReferenceBaseDirectory_CheckoutDirectoryNamedGithubWithRepeatedSeparator_UsesRepositoryRoot()
    {
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var repositoryRoot = ActionRefHelpers.NormalizePath(Path.GetFullPath(Path.Combine(parent, ".github")));
        var actionPath = parent + "//.github/action.yml";

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(actionPath, "./sub", repositoryRoot);

        await Assert.That(baseDirectory).IsEqualTo(repositoryRoot);
    }

    // The checkout is named .github, and a fixture inside it has its own .github/ folder.
    // The repository root ends in .github, but its parent is not the directory above the fixture's .github/.
    [Test]
    public async Task ResolveLocalReferenceBaseDirectory_NestedGithubDirectoryInCheckoutNamedGithub_UsesDirectoryAboveGithub()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), ".github");
        var fixtureRoot = Path.Combine(repositoryRoot, "fx");
        var workflowPath = Path.Combine(fixtureRoot, ".github", "workflows", "ci.yml");

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(workflowPath, "./sub", ActionRefHelpers.NormalizePath(repositoryRoot));

        await Assert.That(baseDirectory).IsEqualTo(ActionRefHelpers.NormalizePath(fixtureRoot));
    }

    [Test]
    public async Task SelectLocalReferenceRoot_NeitherRoot_ReturnsNull()
    {
        await Assert.That(ActionRefHelpers.SelectLocalReferenceRoot(string.Empty, null)).IsNull();
        await Assert.That(ActionRefHelpers.SelectLocalReferenceRoot(null, string.Empty)).IsNull();
    }

    [Test]
    public async Task ResolveLocalReferenceBaseDirectory_DotDotPath_UsesFileDirectory()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(workflowPath, "../shared", ActionRefHelpers.NormalizePath(repositoryRoot));

        await Assert.That(baseDirectory).IsEqualTo(ActionRefHelpers.NormalizePath(Path.Combine(repositoryRoot, ".github", "workflows")));
    }

    [Test]
    public async Task ResolveLocalReferenceBaseDirectory_SelfRepositoryReferenceWithoutRoot_ReturnsEmpty()
    {
        var workflowPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), ".github", "workflows", "caller.yml");

        await Assert.That(ActionRefHelpers.ResolveLocalReferenceBaseDirectory(workflowPath, "$/.github/actions/sample", null)).IsEmpty();
        await Assert.That(ActionRefHelpers.ResolveLocalReferenceBaseDirectory(workflowPath, "$/.github/actions/sample", string.Empty)).IsEmpty();
    }

    [Test]
    public async Task NormalizeFullPath_ReturnsSlashNormalizedAbsolutePath()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        var normalized = ActionRefHelpers.NormalizeFullPath(ActionRefHelpers.NormalizePath(repositoryRoot), "./.github/workflows/reusable.yml");
        var expected = ActionRefHelpers.NormalizePath(Path.GetFullPath(Path.Combine(repositoryRoot, ".github", "workflows", "reusable.yml")));

        await Assert.That(normalized).IsEqualTo(expected);
        await Assert.That(normalized).IsNotNull();
        await Assert.That(normalized!).DoesNotContain("\\");
    }

    [Test]
    public async Task TryGetRepositoryRoot_FromWorkflowPath_ReturnsRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "caller.yml");

        var found = ActionRefHelpers.TryGetRepositoryRoot(workflowPath, out var resolvedRoot);

        await Assert.That(found).IsTrue();
        await Assert.That(resolvedRoot).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
    }

    [Test]
    public async Task TryGetRepositoryRoot_FromCompositeActionPath_ReturnsRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var actionPath = Path.Combine(repositoryRoot, ".github", "actions", "git-push", "action.yaml");

        var found = ActionRefHelpers.TryGetRepositoryRoot(actionPath, out var resolvedRoot);

        await Assert.That(found).IsTrue();
        await Assert.That(resolvedRoot).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
    }

    [Test]
    public async Task TryGetRepositoryRoot_FromCompositeActionOutsideGithub_ReturnsGitRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(repositoryRoot, ".git"));
            var actionPath = Path.Combine(repositoryRoot, "actions", "git-push", "action.yaml");

            var found = ActionRefHelpers.TryGetRepositoryRoot(actionPath, out var resolvedRoot);

            await Assert.That(found).IsTrue();
            await Assert.That(resolvedRoot).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
        }
        finally
        {
            Directory.Delete(repositoryRoot, recursive: true);
        }
    }

    [Test]
    public async Task TryGetRepositoryRoot_FromNestedGithubDirectory_PrefersGitRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(repositoryRoot, ".git"));
            var actionPath = Path.Combine(repositoryRoot, "actions", "parent", ".github", "actions", "child", "action.yml");

            var found = ActionRefHelpers.TryGetRepositoryRoot(actionPath, out var resolvedRoot);

            await Assert.That(found).IsTrue();
            await Assert.That(resolvedRoot).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
        }
        finally
        {
            Directory.Delete(repositoryRoot, recursive: true);
        }
    }

    [Test]
    public async Task TryGetRepositoryRoot_FromWorktreeGitFile_ReturnsRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(repositoryRoot);
            File.WriteAllText(Path.Combine(repositoryRoot, ".git"), "gitdir: ../worktrees/sample");
            var actionPath = Path.Combine(repositoryRoot, "actions", "sample", "action.yml");

            var found = ActionRefHelpers.TryGetRepositoryRoot(actionPath, out var resolvedRoot);

            await Assert.That(found).IsTrue();
            await Assert.That(resolvedRoot).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
        }
        finally
        {
            Directory.Delete(repositoryRoot, recursive: true);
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
    }

    private static bool TryCreateDirectoryLink(string linkPath, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, target);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    // The check must read the link and not open its target: on Windows, opening a link to a UNC path sends the user's
    // NTLM credentials to that host. 192.0.2.1 is a documentation address, so a connection to it can only time out.
    [Test]
    [Arguments("action.yml")]
    [Arguments("")]
    public async Task HasLinkOutside_LinkToUncHost_ReturnsTrueWithoutOpeningTarget(string leaf)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("UNC paths exist on Windows only.");
        }

        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(repositoryRoot);
            var linkPath = Path.Combine(repositoryRoot, "evil");
            if (!TryCreateDirectoryLink(linkPath, @"\\192.0.2.1\share\a"))
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var outside = ActionRefHelpers.HasLinkOutside(repositoryRoot, leaf.Length == 0 ? linkPath : Path.Combine(linkPath, leaf));
            stopwatch.Stop();

            await Assert.That(outside).IsTrue();
            await Assert.That(stopwatch.Elapsed).IsLessThan(TimeSpan.FromSeconds(2));
        }
        finally
        {
            TryDeleteDirectory(repositoryRoot);
        }
    }

    // A link to another link is followed one link at a time, so the last target decides.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task HasLinkOutside_ChainOfLinks_LastTargetDecides(bool lastTargetOutside)
    {
        var testRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var repositoryRoot = Path.Combine(testRoot, "repo");
        try
        {
            Directory.CreateDirectory(Path.Combine(repositoryRoot, "real"));
            Directory.CreateDirectory(Path.Combine(testRoot, "outside"));
            var second = Path.Combine(repositoryRoot, "second");
            var first = Path.Combine(repositoryRoot, "first");
            if (!TryCreateDirectoryLink(second, lastTargetOutside ? Path.Combine("..", "outside") : "real")
                || !TryCreateDirectoryLink(first, "second"))
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }

            var outside = ActionRefHelpers.HasLinkOutside(repositoryRoot, Path.Combine(first, "action.yml"));

            await Assert.That(outside).IsEqualTo(lastTargetOutside);
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    [Test]
    public async Task NormalizeFullPath_SelfRepositoryReferenceThroughSymlink_ReturnsNull()
    {
        var testRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var repositoryRoot = Path.Combine(testRoot, "repo");
        var outsideRoot = Path.Combine(testRoot, "outside");
        try
        {
            Directory.CreateDirectory(repositoryRoot);
            Directory.CreateDirectory(outsideRoot);
            var linkPath = Path.Combine(repositoryRoot, "linked");
            try
            {
                Directory.CreateSymbolicLink(linkPath, outsideRoot);
            }
            catch (UnauthorizedAccessException)
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }
            catch (PlatformNotSupportedException)
            {
                Skip.Test("Symbolic links are not supported on this platform.");
            }

            var resolved = ActionRefHelpers.NormalizeFullPath(repositoryRoot, "$/linked/action");

            await Assert.That(resolved).IsNull();
        }
        finally
        {
            var linkPath = Path.Combine(repositoryRoot, "linked");
            if (Directory.Exists(linkPath))
            {
                Directory.Delete(linkPath);
            }

            Directory.Delete(testRoot, recursive: true);
        }
    }

    [Test]
    public async Task FileSystemPathComparer_MatchesOperatingSystemCaseSensitivity()
    {
        var equals = ActionRefHelpers.FileSystemPathComparer.Equals("Action.yml", "action.yml");

        await Assert.That(equals).IsEqualTo(OperatingSystem.IsWindows());
    }

    [Test]
    public async Task ResolveLocalReferenceBaseDirectory_FromCompositeActionPath_UsesRepositoryRoot()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var actionPath = Path.Combine(repositoryRoot, ".github", "actions", "git-push", "action.yaml");

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(actionPath, "./.github/actions/signed-commit", null);

        await Assert.That(baseDirectory).IsEqualTo(ActionRefHelpers.NormalizePath(repositoryRoot));
    }

    [Test]
    public async Task NormalizeFullPath_FromCompositeActionPath_ResolvesSiblingLocalAction()
    {
        var repositoryRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var actionPath = Path.Combine(repositoryRoot, ".github", "actions", "git-push", "action.yaml");
        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(actionPath, "./.github/actions/signed-commit", null);

        var resolved = ActionRefHelpers.NormalizeFullPath(baseDirectory, "./.github/actions/signed-commit");
        var expected = ActionRefHelpers.NormalizePath(Path.GetFullPath(Path.Combine(repositoryRoot, ".github", "actions", "signed-commit")));

        await Assert.That(resolved).IsEqualTo(expected);
    }

    [Test]
    public async Task ResolveLocalReferenceBaseDirectory_GithubRelativePathWithoutGithubSegment_UsesFileDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var sourceFilePath = Path.Combine(root, "scripts", "lint-target.yaml");
        var fileDirectory = ActionRefHelpers.NormalizePath(Path.GetDirectoryName(sourceFilePath)!);

        var baseDirectory = ActionRefHelpers.ResolveLocalReferenceBaseDirectory(sourceFilePath, "./.github/actions/signed-commit", null);

        await Assert.That(baseDirectory).IsEqualTo(fileDirectory);
    }

    [Test]
    [Arguments("actions", "checkout")]
    [Arguments("Octo-Org", "my_repo.js")]
    [Arguments("user_shortcode", ".github")]
    public async Task IsGitHubOwnerAndRepo_AcceptsNamesGitHubAllows(string owner, string repo)
    {
        await Assert.That(ActionRefHelpers.IsGitHubOwnerAndRepo(owner, repo)).IsTrue();
    }

    // Each of these changes the request path, or names no repository GitHub can have.
    [Test]
    [Arguments("evil", @"x\..\..\victim\repo")]
    [Arguments("evil", "..")]
    [Arguments("evil", ".")]
    [Arguments("..", "repo")]
    [Arguments("owner.name", "repo")]
    [Arguments("evil", "x%2F..%2Fvictim")]
    [Arguments("evil", "repo?per_page=1")]
    [Arguments("evil", "repo#x")]
    [Arguments("evil", "repo x")]
    [Arguments("evil", "répo")]
    [Arguments("", "repo")]
    [Arguments("evil", "")]
    public async Task IsGitHubOwnerAndRepo_RejectsNamesGitHubDoesNotAllow(string owner, string repo)
    {
        await Assert.That(ActionRefHelpers.IsGitHubOwnerAndRepo(owner, repo)).IsFalse();
    }
}
