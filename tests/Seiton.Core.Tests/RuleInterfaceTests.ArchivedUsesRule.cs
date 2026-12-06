using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{

    [Test]
    public async Task RuleRegression_ArchivedUsesRule_TableDriven()
    {
        var cases = new[]
        {
            new RuleCase(
            "ok-active-action",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v4
            """,
            []),
            new RuleCase(
            "ng-archived-action-repo",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions-rs/toolchain@v1
            """,
            ["is archived", "actions-rs/toolchain"]),
            new RuleCase(
            "ng-archived-reusable-workflow-repo",
            """
            on: push
            jobs:
                reuse:
                    uses: actions-rs/cargo/.github/workflows/reuse.yml@v1
            """,
            ["is archived", "actions-rs/cargo"]),
        };

        await AssertRuleCases(new ArchivedUsesRule(), "archived-uses", cases);
    }

    // Each built-in entry must be reported by its exact owner/repo, so a typo in the list cannot hide.
    [Test]
    public async Task RuleRegression_ArchivedUsesRule_BuiltInRepositories_AreReported()
    {
        string[] archived =
        [
            "actions/create-release",
            "actions/upload-release-asset",
            "actions/setup-ruby",
            "actions/setup-elixir",
            "actions/setup-haskell",
        ];

        var cases = archived.Select(static ownerRepo => new RuleCase(
            $"ng-{ownerRepo}",
            $"""
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: {ownerRepo}@v1
            """,
            [$"'{ownerRepo}' is archived"])).ToArray();

        await AssertRuleCases(new ArchivedUsesRule(), "archived-uses", cases);
    }

    [Test]
    public async Task RuleRegression_ArchivedUsesRule_BuiltInRepositories_Boundaries()
    {
        var cases = new[]
        {
            // GitHub owner and repository names are case-insensitive
            new RuleCase(
            "ng-owner-case-differs",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: Actions/Create-Release@v1
            """,
            ["'actions/create-release' is archived"]),
            // the built-in list covers only the actions org; this repository is archived but not official
            new RuleCase(
            "ok-archived-outside-actions-org",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: 8398a7/action-slack@v3
            """,
            []),
            // the maintained successor of actions/setup-ruby keeps the repository name under another owner
            new RuleCase(
            "ok-successor-under-other-owner",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: ruby/setup-ruby@v1
            """,
            []),
            // an archived name as a prefix of another repository name is a different repository
            new RuleCase(
            "ok-archived-name-as-prefix",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/create-release-notes@v1
            """,
            []),
            // a container image with the same path is not a repository reference
            new RuleCase(
            "ok-docker-image-same-path",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: docker://actions/create-release:latest
            """,
            []),
        };

        await AssertRuleCases(new ArchivedUsesRule(), "archived-uses", cases);
    }
}
