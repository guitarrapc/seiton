using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{

    [Test]
    public async Task RuleRegression_CheckoutPersistCredentialsRule_TableDriven()
    {
        var cases = new[]
        {
            new RuleCase(
            "ok-checkout-persist-credentials-false",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v4
                          with:
                              persist-credentials: false
            """,
            []),
            new RuleCase(
            "ok-non-checkout-action",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/setup-node@v4
                          with:
                              persist-credentials: false
            """,
            []),
            new RuleCase(
            "ng-checkout-persist-credentials-missing",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v4
            """,
            ["should set with.persist-credentials to false"]),
            new RuleCase(
            "ng-checkout-persist-credentials-true",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v4
                          with:
                              persist-credentials: true
            """,
            ["should set with.persist-credentials to false"]),
            new RuleCase(
            "ng-checkout-persist-credentials-expression",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v4
                          with:
                              persist-credentials: ${{ inputs.persist_credentials }}
            """,
            ["should set with.persist-credentials to false"]),
            new RuleCase(
            "ok-checkout-persist-credentials-capitalized-False",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v4
                          with:
                              persist-credentials: False
            """,
            []),
            new RuleCase(
            "ok-checkout-persist-credentials-uppercase-FALSE",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v4
                          with:
                              persist-credentials: FALSE
            """,
            []),
        };

        await AssertRuleCases(new CheckoutPersistCredentialsRule(), "checkout-persist-credentials", cases);
    }

    [Test]
    public async Task RuleRegression_CheckoutPersistCredentials_Message_UsesConcreteAuthRecoveryExamples()
    {
        const string yaml = """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v4
            """;

        using var result = new LintEngine([new CheckoutPersistCredentialsRule()])
            .Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");

        var diag = result.Diagnostics.First(d => d.RuleId == "checkout-persist-credentials");
        await Assert.That(diag.Message.Contains("git remote set-url origin <url>", StringComparison.Ordinal)).IsTrue();
        await Assert.That(diag.Message.Contains("gh auth setup-git", StringComparison.Ordinal)).IsTrue();
        await Assert.That(diag.Message.Contains("...", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    [Arguments(".github/workflows/test.yml")]
    [Arguments("action.yml")]
    public async Task RuleRegression_CheckoutPersistCredentialsRule_NextFileDoesNotReuseMessage(string path)
    {
        var (first, second) = MessagesOfTwoCheckoutFiles(new CheckoutPersistCredentialsRule(), "checkout-persist-credentials", path, with: "");

        await Assert.That(first).Contains("'actions/checkout@v4'");
        await Assert.That(second).Contains("'actions/checkout@v5'");
    }

    /// <summary>
    /// Lints two files of one kind with one engine. The first file calls actions/checkout@v4 and the second
    /// actions/checkout@v5: the two refs have the same length and sit at the same offset, so a message that a rule
    /// keeps from the first file matches the second file's bytes.
    /// </summary>
    private static (string First, string Second) MessagesOfTwoCheckoutFiles(IRule rule, string ruleId, string path, string with)
    {
        static string Document(string path, string uses, string with)
        {
            var isAction = path.EndsWith("action.yml", StringComparison.Ordinal);
            var indent = isAction ? "    " : "      ";
            var head = isAction
                ? "name: x\ndescription: x\nruns:\n  using: composite\n  steps:\n"
                : "on: push\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n";
            var withLines = with.Length == 0 ? "" : $"{indent}  with:\n{indent}    {with}\n";
            return $"{head}{indent}- uses: {uses}\n{withLines}";
        }

        var engine = new LintEngine([rule]);
        using var first = engine.Check(Encoding.UTF8.GetBytes(Document(path, "actions/checkout@v4", with)), path);
        using var second = engine.Check(Encoding.UTF8.GetBytes(Document(path, "actions/checkout@v5", with)), path);
        return (
            first.Diagnostics.Single(x => x.RuleId == ruleId).Message,
            second.Diagnostics.Single(x => x.RuleId == ruleId).Message);
    }
}
