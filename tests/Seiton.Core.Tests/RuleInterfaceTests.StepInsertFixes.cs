using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Fixing;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    private readonly record struct InsertFixCase(string Name, string RuleId, string Yaml, string Expected);

    private readonly record struct InsertNoFixCase(string Name, string RuleId, string Yaml);

    // Each value here does not start on the line of its key, or is null. A null value has an empty slice at the end of
    // its key, and the value of a block scalar starts on the next line. The other cases have a with or env mapping in a
    // step before or around the checkout or run step, which the fix must not take for the mapping of the step.
    private static readonly InsertFixCase[] StepInsertFixCases =
    [
        new("checkout: the first input is a block scalar", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      sparse-checkout: |
                        .github
                        src
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: false
                      sparse-checkout: |
                        .github
                        src
            """),
        new("checkout: the value of the first input is on the next line", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      ref:
                        main
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: false
                      ref:
                        main
            """),
        new("checkout: persist-credentials is a null word", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: ~
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: false
            """),
        new("checkout: persist-credentials is a capitalized null word with a comment", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: NULL # keep
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: false # keep
            """),
        new("checkout: persist-credentials is empty before another input", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials:
                      ref: main
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: false
                      ref: main
            """),
        new("checkout: persist-credentials is empty before a comment", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: # keep
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: false # keep
            """),
        new("checkout: the null word of persist-credentials is on the next line", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials:
                        null
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials:
                        false
            """),
        new("checkout: persist-credentials is a null word in a flow with mapping", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {persist-credentials: ~, ref: main}
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {persist-credentials: false, ref: main}
            """),
        new("checkout: persist-credentials is empty in a flow with mapping", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {persist-credentials: }
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {persist-credentials: false }
            """),
        new("checkout: the step before has a with mapping", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/setup-node@v4
                    with:
                      node-version: 20
                  - uses: actions/checkout@v6
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/setup-node@v4
                    with:
                      node-version: 20
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: false
            """),
        new("checkout: the step after has a with mapping", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - name: checkout
                    uses: actions/checkout@v6
                  - uses: actions/setup-node@v4
                    with:
                      node-version: 20
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - name: checkout
                    uses: actions/checkout@v6
                    with:
                      persist-credentials: false
                  - uses: actions/setup-node@v4
                    with:
                      node-version: 20
            """),
        new("checkout: the env mapping of the step has a variable named with", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    env:
                      with: x
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: false
                    env:
                      with: x
            """),
        new("run-secrets: the step before has an env mapping", "run-secrets-context-direct-use", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
                    env:
                      A: x
                  - run: echo ${{ secrets.TOKEN }}
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
                    env:
                      A: x
                  - run: echo ${TOKEN}
                    env:
                      TOKEN: ${{ secrets.TOKEN }}
            """),
        new("run-secrets: the script has a line that looks like an env key", "run-secrets-context-direct-use", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: |
                      echo ${{ secrets.TOKEN }}
                      env:
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: |
                      echo ${TOKEN}
                      env:
                    env:
                      TOKEN: ${{ secrets.TOKEN }}
            """),
    ];

    // Each step has a with or env key whose value is null or is not a mapping. The parser keeps no value for such a key,
    // so a fix that adds the key would repeat it.
    private static readonly InsertNoFixCase[] StepInsertNoFixCases =
    [
        new("checkout: with is empty after uses", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                  - run: echo hi
            """),
        new("checkout: with is a null word before uses", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - with: ~
                    uses: actions/checkout@v6
            """),
        new("checkout: with is a plain word", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: none
            """),
        new("checkout: with has a quoted key and is empty", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    "with":
            """),
        new("checkout: persist-credentials is a tagged null", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      persist-credentials: !!null
            """),
        new("run-secrets: env is empty after run", "run-secrets-context-direct-use", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ secrets.TOKEN }}
                    env:
            """),
        new("run-secrets: env is empty after a block scalar run", "run-secrets-context-direct-use", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: |
                      echo ${{ secrets.TOKEN }}
                    env:
            """),
        new("run-inputs: env is a null word before run", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - env: ~
                    run: echo ${{ inputs.name }}
            """),
        new("template-injection: env is empty after run", "template-injection", """
            on: issues
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo "${{ github.event.issue.title }}"
                    env:
            """),
    ];

    [Test]
    public async Task Fix_StepInsertNextToMultiLineOrNullValue_GivesExpectedText()
    {
        await Assert.That(CollectInsertFixFailures(StepInsertFixCases)).IsEmpty();
    }

    private static List<string> CollectInsertFixFailures(InsertFixCase[] cases)
    {
        var failures = new List<string>();
        foreach (var testCase in cases)
        {
            // The document ends with a line break, as a workflow file does, so that a block added after the last line is compared
            // as it is written.
            var yaml = testCase.Yaml + "\n";
            var source = Encoding.UTF8.GetBytes(yaml);
            var withFix = LintForFlowFix(yaml).Where(d => d.RuleId == testCase.RuleId && d.Fix is not null).ToArray();
            if (withFix.Length == 0)
            {
                failures.Add($"{testCase.Name}: no {testCase.RuleId} diagnostic with a fix");
                continue;
            }

            var fixedText = Encoding.UTF8.GetString(FixEngine.Apply(source, withFix)).ReplaceLineEndings("\n");
            var expected = (testCase.Expected + "\n").ReplaceLineEndings("\n");
            if (fixedText != expected)
            {
                failures.Add($"{testCase.Name}: the fix gives{Environment.NewLine}{fixedText}");
            }
        }

        return failures;
    }

    [Test]
    public async Task Fix_StepKeyWithNullValue_KeepsDiagnosticWithoutFix()
    {
        await Assert.That(CollectInsertNoFixFailures(StepInsertNoFixCases)).IsEmpty();
    }

    private static List<string> CollectInsertNoFixFailures(InsertNoFixCase[] cases)
    {
        var failures = new List<string>();
        foreach (var testCase in cases)
        {
            var diagnostics = LintForFlowFix(testCase.Yaml).Where(d => d.RuleId == testCase.RuleId).ToArray();
            if (diagnostics.Length == 0)
            {
                failures.Add($"{testCase.Name}: no {testCase.RuleId} diagnostic");
            }
            else if (diagnostics.Any(d => d.Fix is not null))
            {
                failures.Add($"{testCase.Name}: a {testCase.RuleId} diagnostic has a fix");
            }
        }

        return failures;
    }
}
