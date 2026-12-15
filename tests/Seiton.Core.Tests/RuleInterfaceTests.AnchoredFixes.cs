using System.Text;
using Seiton.Core.Linting;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    private readonly record struct AnchorFixCase(string Name, string RuleId, string Yaml);

    // Most cases reach the rule through a step or job that is read through an alias, is inside an anchored node, or holds
    // an anchor or an alias. A fix there can edit the anchor's text, insert under the anchor's parent, or change every alias
    // of the anchor. The workflow-level permissions case has no step or job, so the document's anchor drops its fix. In the
    // id-naming needs case, the renamed job is plain, but the rename would also edit another job that holds an alias.
    // The cases with an anchor that nothing reads, or an anchored step under one shell, would have a safe fix. They show
    // that the check is made on the step or job that owns the diagnostic.
    private static readonly AnchorFixCase[] AnchorFixCasesWithoutFix =
    [
        new("checkout: with input is an alias of a runs-on value", "checkout-persist-credentials", """
            on: push
            jobs:
              test2:
                runs-on: &runner windows-latest
                steps:
                  - uses: actions/checkout@v6
                    with:
                      ref: *runner
            """),
        new("checkout: uses is an alias and the step has no with", "checkout-persist-credentials", """
            on: push
            env:
              CO: &co actions/checkout@v6
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: *co
            """),
        new("checkout: with is an alias of another step's inputs", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/setup-node@v4
                    with: &inputs
                      node-version: 20
                  - uses: actions/checkout@v6
                    with: *inputs
            """),
        new("checkout: with is an anchor that another action reads", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: &w
                      ref: main
                  - uses: actions/setup-node@v4
                    with: *w
            """),
        new("checkout: persist-credentials is an alias", "checkout-persist-credentials", """
            on: push
            env:
              KEEP: &keep true
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: *keep
            """),
        new("checkout: persist-credentials is an empty anchored value", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: &k ""
                  - run: echo "$K"
                    env:
                      K: *k
            """),
        new("run-secrets: a step env value is an alias", "run-secrets-context-direct-use", """
            on: push
            env:
              X: &x hello
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ secrets.TOKEN }}
                    env:
                      A: *x
            """),
        new("run-secrets: a step if is an alias of the document root", "run-secrets-context-direct-use", """
            --- &root
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ secrets.TOKEN }}
                    if: *root
            """),
        new("run-secrets: the step env is an alias of the workflow env", "run-secrets-context-direct-use", """
            on: push
            env: &e
              A: b
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ secrets.TOKEN }}
                    env: *e
            """),
        new("run-secrets: run is an alias", "run-secrets-context-direct-use", """
            on: push
            env:
              TOKEN: &tok ${{ secrets.GITHUB_TOKEN }}
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: *tok
            """),
        new("run-inputs: run is an anchor that another step reads", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: &r echo ${{ inputs.name }}
                  - run: *r
            """),
        new("if-expr-wrapper: if is an alias", "if-expr-wrapper", """
            on: push
            env:
              COND: &cond github.event_name == 'push'
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
                    if: *cond
            """),
        new("run-env: an anchored step reused under two shells", "run-env-context-direct-use", """
            on: push
            jobs:
              test1:
                runs-on: ubuntu-24.04
                steps:
                  - &step
                    run: echo ${{ env.R }}
                    env:
                      R: x
              test2:
                runs-on: windows-2025
                defaults:
                  run:
                    shell: pwsh
                steps:
                  - *step
            """),
        new("run-env: an anchored step reused under one shell", "run-env-context-direct-use", """
            on: push
            jobs:
              test1:
                runs-on: ubuntu-24.04
                steps:
                  - &step
                    run: echo ${{ env.R }}
                    env:
                      R: x
                  - *step
            """),
        new("job-permissions-required: an anchored job and its alias", "job-permissions-required", """
            on: push
            jobs:
              a: &job
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
              b: *job
            """),
        new("id-naming: another job reads the job id through an alias in needs", "id-naming", """
            on: push
            env:
              N: &n bad.id
            jobs:
              bad.id:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
              b:
                runs-on: ubuntu-24.04
                needs: *n
                steps:
                  - run: echo hi
            """),
        new("id-naming: the job key is an alias", "id-naming", """
            on: push
            env:
              NAME: &k build.job
            jobs:
              *k :
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
        new("id-naming: the job key is an anchor that another job reads", "id-naming", """
            on: push
            jobs:
              &k build.job:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
              other:
                runs-on: ubuntu-24.04
                env:
                  TARGET: *k
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: a job inside an anchored jobs mapping", "job-permissions-required", """
            on: push
            jobs: &j
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
        new("checkout: a step inside an anchored steps sequence", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps: &s
                  - uses: actions/checkout@v6
            """),
        // Job a holds the anchored sequence under an unknown key, so the step is read only through the alias in job b. No
        // anchor is open while the alias is replayed, and the alias is read before the step starts. So only the replay can
        // mark the step.
        new("checkout: a step that is read only through an alias of a steps sequence", "checkout-persist-credentials", """
            on: push
            jobs:
              a:
                runs-on: ubuntu-24.04
                x-steps: &s
                  - uses: actions/checkout@v6
              b:
                runs-on: ubuntu-24.04
                steps: *s
            """),
        new("deny-write-all: job permissions is an alias", "deny-write-all", """
            on: push
            env:
              PERM: &perm write-all
            jobs:
              build:
                runs-on: ubuntu-24.04
                permissions: *perm
                steps:
                  - run: echo hi
            """),
        new("deny-write-all: workflow permissions is an alias", "deny-write-all", """
            on: push
            env:
              PERM: &perm write-all
            permissions: *perm
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
    ];

    // The step, job, or workflow that owns each diagnostic is not read through an alias, is not inside an anchored node, and
    // holds no anchor or alias. The same holds for any other job that the fix edits. An anchor on the document root does
    // not count, because no alias can read it.
    private static readonly AnchorFixCase[] AnchorFixCasesWithFix =
    [
        new("checkout: a plain step next to a step with an anchor", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo "$A"
                    env:
                      A: &a x
                  - uses: actions/checkout@v6
            """),
        new("job-permissions-required: a plain job next to an anchored job", "job-permissions-required", """
            on: push
            jobs:
              a:
                runs-on: &r ubuntu-24.04
                permissions: {}
                steps:
                  - run: echo hi
              b:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
        new("deny-write-all: job permissions in a plain job next to an anchored job", "deny-write-all", """
            on: push
            jobs:
              a:
                runs-on: &r ubuntu-24.04
                steps:
                  - run: echo hi
              b:
                runs-on: ubuntu-24.04
                permissions: write-all
                steps:
                  - run: echo hi
            """),
        new("id-naming: needs in plain jobs next to an anchored job", "id-naming", """
            on: push
            jobs:
              bad.id:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
              b:
                runs-on: ubuntu-24.04
                needs: bad.id
                steps:
                  - run: echo hi
              c:
                runs-on: &r ubuntu-24.04
                steps:
                  - run: echo hi
            """),
        new("run-secrets: a plain step in a job that has an anchor in another step", "run-secrets-context-direct-use", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo "$A"
                    env:
                      A: &a x
                  - run: echo ${{ secrets.TOKEN }}
            """),
        new("run-secrets: a plain step with an env entry right before an anchored step", "run-secrets-context-direct-use", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ secrets.TOKEN }}
                    env:
                      A: x
                  - &s2
                    run: echo hi
            """),
        new("run-env: a plain step next to a step with an anchor", "run-env-context-direct-use", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo "$A"
                    env:
                      A: &a x
                  - run: echo ${{ env.R }}
                    env:
                      R: x
            """),
        new("checkout: persist-credentials true next to a step with an anchor", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo "$A"
                    env:
                      A: &a x
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: true
            """),
        new("checkout: persist-credentials empty next to a step with an anchor", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo "$A"
                    env:
                      A: &a x
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: ""
            """),
        new("checkout: the anchor is on the document root", "checkout-persist-credentials", """
            --- &root
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
            """),
        new("deny-write-all: workflow permissions with the anchor on the document root", "deny-write-all", """
            --- &root
            on: push
            permissions: write-all
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
        new("checkout: a plain step right after an anchored step", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - &s
                    run: echo hi
                  - uses: actions/checkout@v6
                  - *s
            """),
        new("checkout: a plain step right after an alias of a step", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - &s
                    run: echo hi
                  - *s
                  - uses: actions/checkout@v6
            """),
        new("checkout: a plain step in a job whose runs-on is an anchor", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: &r ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
            """),
        new("job-permissions-required: a plain job right after an alias of a job", "job-permissions-required", """
            on: push
            jobs:
              a: &job
                runs-on: ubuntu-24.04
                permissions: {}
                steps:
                  - run: echo hi
              b: *job
              c:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
        new("id-naming: a plain job right before a job whose key is an anchor", "id-naming", """
            on: push
            jobs:
              bad.id:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
              &c c:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
    ];

    [Test]
    public async Task Fix_StepOrJobWithAnchorOrAlias_KeepsDiagnosticWithoutFix()
    {
        var failures = new List<string>();
        foreach (var testCase in AnchorFixCasesWithoutFix)
        {
            var diagnostics = LintForFix(testCase.Yaml).Where(d => d.RuleId == testCase.RuleId).ToArray();
            if (diagnostics.Length == 0)
            {
                failures.Add($"{testCase.Name}: no {testCase.RuleId} diagnostic");
            }
            else if (diagnostics.Any(d => d.Fix is not null))
            {
                failures.Add($"{testCase.Name}: a {testCase.RuleId} diagnostic has a fix");
            }
        }

        await Assert.That(failures).IsEmpty();
    }

    [Test]
    public async Task Fix_StepOrJobWithoutAnchorInDocumentWithAnchors_HasFix()
    {
        var failures = new List<string>();
        foreach (var testCase in AnchorFixCasesWithFix)
        {
            if (!LintForFix(testCase.Yaml).Any(d => d.RuleId == testCase.RuleId && d.Fix is not null))
            {
                failures.Add($"{testCase.Name}: no {testCase.RuleId} diagnostic with a fix");
            }
        }

        await Assert.That(failures).IsEmpty();
    }

    [Test]
    [Arguments("deny-write-all")]
    [Arguments("if-expr-wrapper")]
    [Arguments("run-secrets-context-direct-use")]
    [Arguments("run-inputs-context-direct-use")]
    [Arguments("checkout-persist-credentials")]
    public async Task Fix_SameValuesWithoutAnchors_HasFix(string ruleId)
    {
        const string yaml = """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            permissions: write-all
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      ref: main
                  - run: ${{ secrets.GITHUB_TOKEN }}
                  - run: echo ${{ inputs.name }}
                  - run: echo hi
                    if: github.event_name == 'push'
            """;

        await Assert.That(LintForFix(yaml).Any(d => d.RuleId == ruleId && d.Fix is not null)).IsTrue();
    }

    [Test]
    public async Task Fix_ParserKeyTypo_NoFixWhenDocumentDefinesAnchor()
    {
        // The second step is an alias of the first step's inputs, so its unknown key 'nam' is the setup-node input.
        // Replacing it with 'name' would change that input.
        const string anchored = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/setup-node@v4
                    with: &w
                      nam: x
                      run: echo hi
                  - *w
            """;
        const string plain = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - nam: x
                    run: echo hi
            """;

        var anchoredTypo = LintForFix(anchored).Where(d => d.Message.Contains("unexpected key \"nam\"", StringComparison.Ordinal)).ToArray();
        var plainTypo = LintForFix(plain).Where(d => d.Message.Contains("unexpected key \"nam\"", StringComparison.Ordinal)).ToArray();

        await Assert.That(anchoredTypo.Length).IsGreaterThan(0);
        await Assert.That(anchoredTypo.All(d => d.Fix is null)).IsTrue();
        await Assert.That(plainTypo.Any(d => d.Fix is not null)).IsTrue();
    }

    [Test]
    public async Task Fix_ParserKeyTypo_NoFixWhenDocumentWithAnchorHasFatalError()
    {
        // The typo is read before the unclosed flow sequence at the end, so the parser made its fix before the error.
        const string yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - &s
                    nam: x
                    run: echo hi
                  - *s
            z: [
            """;
        const string plain = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - nam: x
                    run: echo hi
            z: [
            """;

        var typo = LintForFix(yaml).Where(d => d.Message.Contains("unexpected key \"nam\"", StringComparison.Ordinal)).ToArray();
        var plainTypo = LintForFix(plain).Where(d => d.Message.Contains("unexpected key \"nam\"", StringComparison.Ordinal)).ToArray();

        await Assert.That(typo.Length).IsGreaterThan(0);
        await Assert.That(typo.All(d => d.Fix is null)).IsTrue();
        await Assert.That(plainTypo.Any(d => d.Fix is not null)).IsTrue();
    }

    [Test]
    public async Task Fix_ParserKeyTypo_HasFixWhenOnlyTheDocumentRootHasAnAnchor()
    {
        // An alias of the root is recursive and is not resolved, so no alias reads the key that the fix renames.
        const string yaml = """
            --- &root
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - nam: x
                    run: echo hi
            """;

        var typo = LintForFix(yaml).Where(d => d.Message.Contains("unexpected key \"nam\"", StringComparison.Ordinal)).ToArray();

        await Assert.That(typo.Any(d => d.Fix is not null)).IsTrue();
    }

    [Test]
    public async Task Fix_ParserKeyTypo_NoFixWhenDocumentHasAnAliasOfTheRoot()
    {
        // The document has no anchor below the root, so only the alias of the root can drop the fix of the typo.
        const string yaml = """
            --- &root
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - nam: x
                    run: echo hi
                  - run: echo hi
                    env:
                      R: *root
            """;

        var typo = LintForFix(yaml).Where(d => d.Message.Contains("unexpected key \"nam\"", StringComparison.Ordinal)).ToArray();

        await Assert.That(typo.Length).IsGreaterThan(0);
        await Assert.That(typo.All(d => d.Fix is null)).IsTrue();
    }

    [Test]
    public async Task Fix_ActionMetadataKeyTypo_NoFixWhenDocumentDefinesAnchor()
    {
        // Input 'y' is an alias of input 'x', so renaming the key in the anchored mapping also changes 'y'.
        const string anchored = """
            name: a
            description: a
            inputs:
              x: &i
                descripton: foo
              y: *i
            runs:
              using: node20
              main: index.js
            """;
        const string plain = """
            name: a
            description: a
            inputs:
              x:
                descripton: foo
            runs:
              using: node20
              main: index.js
            """;

        var anchoredTypo = LintForFix(anchored, "action.yml").Where(d => d.Message.Contains("option: descripton.", StringComparison.Ordinal)).ToArray();
        var plainTypo = LintForFix(plain, "action.yml").Where(d => d.Message.Contains("option: descripton.", StringComparison.Ordinal)).ToArray();

        await Assert.That(anchoredTypo.Length).IsGreaterThan(0);
        await Assert.That(anchoredTypo.All(d => d.Fix is null)).IsTrue();
        await Assert.That(plainTypo.Any(d => d.Fix is not null)).IsTrue();
    }

    private static Parsing.Diagnostic[] LintForFix(string yaml, string path = "test.yaml")
    {
        using var result = new LintEngine(RuleCatalog.CreateDefaultRules())
            .Check(Encoding.UTF8.GetBytes(yaml), path, new LintConfig { Fix = new FixConfig { Enabled = true } });
        return [.. result.Diagnostics];
    }
}
