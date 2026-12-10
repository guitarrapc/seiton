using System.Text;
using Seiton.Core.Linting;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    private readonly record struct FlowFixCase(string Name, string RuleId, string Yaml);

    // Each case writes a step, a job, or its with or env mapping in flow style. A fix that adds block lines there would
    // leave a document that does not parse or has a repeated key, or it would add the same lines again on every fix pass.
    private static readonly FlowFixCase[] FlowFixCasesWithoutFix =
    [
        new("checkout: a flow mapping step in a block sequence", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - {uses: actions/checkout@v6}
            """),
        new("checkout: a step in a flow sequence", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps: [{uses: actions/checkout@v6}]
            """),
        new("checkout: a single-pair step in a flow sequence", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps: [uses: actions/checkout@v6]
            """),
        new("checkout: a multi-line flow step whose uses key starts a line", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - {
                      name: x,
                      uses: actions/checkout@v6
                    }
            """),
        new("checkout: a multi-line flow step with a comment after the uses value", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - {
                      uses: actions/checkout@v6 # pinned later
                    }
            """),
        new("checkout: with is a flow mapping that starts on the next line", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      {
                        ref: main
                      }
            """),
        new("checkout: with is an empty flow mapping", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {}
            """),
        new("checkout: a flow with value that ends with an escaped backslash", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {ref: "feature\\"}
            """),
        new("checkout: a flow with value with an escaped line break before the closing quote", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {ref: "main\
                      "}
            """),
        new("checkout: a flow with value that ends with an escaped single quote", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {ref: 'a'''}
            """),
        // The slice of the value starts on the second quote of the escaped quote, so the quote right before it is not the
        // opening quote.
        new("checkout: a flow with value that starts with an escaped single quote", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {ref: '''a'}
            """),
        // The slice of the value starts on the second line, so the opening quote is not right before it.
        new("checkout: a flow with value that starts with an escaped line break", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {ref: "\
                      main"}
            """),
        new("checkout: a flow with mapping whose only value is empty", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {ref: }
            """),
        new("checkout: a flow with mapping whose only value is a null word", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {ref: ~}
            """),
        new("checkout: a flow with mapping whose only value is a capitalized null word after a space before the colon", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {ref : Null}
            """),
        new("checkout: a flow with mapping whose only value is a tagged null", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with: {"ref": !!null}
            """),
        new("checkout: a flow step whose uses value has an escaped line break before the closing quote", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - {uses: "actions/checkout@v6\
                      "}
            """),
        new("run-inputs: a multi-line flow step whose run key starts a line", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - {
                      run: "echo ${{ inputs.name }}"
                    }
            """),
        new("run-inputs: env is a multi-line flow mapping", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ inputs.name }}
                    env: {
                      A: b
                    }
            """),
        new("run-inputs: env is a flow mapping that starts on the next line", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ inputs.name }}
                    env:
                      {
                        A: b
                      }
            """),
        new("run-inputs: env is a flow mapping with a comment after the opening brace", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ inputs.name }}
                    env: { # a comment
                      A: b
                    }
            """),
        new("run-inputs: a flow env whose only value is empty", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ inputs.name }}
                    env: {A: }
            """),
        new("run-inputs: a flow env whose only value is a null word", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ inputs.name }}
                    env: {A: null}
            """),
        new("run-inputs: a multi-line flow step whose run value has an escaped line break before the closing quote", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - {
                      run: "echo ${{ inputs.name }}\
                        "
                    }
            """),
        new("template-injection: a multi-line flow step whose run key starts a line", "template-injection", """
            on: issues
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - {
                      name: x,
                      run: "echo ${{ github.event.issue.title }}"
                    }
            """),
        new("job-permissions-required: a multi-line flow job", "job-permissions-required", """
            on: push
            permissions: {}
            jobs:
              build: {
                runs-on: ubuntu-24.04,
                steps: [{run: echo hi}]
              }
            """),
        new("job-permissions-required: a flow job after a comment on the job key", "job-permissions-required", """
            on: push
            permissions: {}
            jobs:
              build: # build
                {
                  runs-on: ubuntu-24.04,
                  steps: [{run: echo hi}]
                }
            """),
        new("job-permissions-required: a multi-line flow job with a quoted key", "job-permissions-required", """
            on: push
            permissions: {}
            jobs:
              "build": {
                runs-on: ubuntu-24.04,
                steps: [{run: echo hi}]
              }
            """),
        new("job-permissions-required: a tagged multi-line flow job", "job-permissions-required", """
            on: push
            permissions: {}
            jobs:
              build: !!map {
                runs-on: ubuntu-24.04,
                steps: [{run: echo hi}]
              }
            """),
        new("job-permissions-required: a multi-line flow job with a verbatim tag that holds a comma", "job-permissions-required", """
            on: push
            permissions: {}
            jobs:
              build: !<tag:yaml.org,2002:map> {
                runs-on: ubuntu-24.04,
                steps: [{run: echo hi}]
              }
            """),
        new("job-permissions-required: a flow job with an explicit key", "job-permissions-required", """
            on: push
            permissions: {}
            jobs:
              ? build
              : {
                runs-on: ubuntu-24.04,
                steps: [{run: echo hi}]
              }
            """),
        new("job-timeout-minutes-required: a multi-line flow job", "job-timeout-minutes-required", """
            on: push
            permissions: {}
            jobs:
              build: {
                runs-on: ubuntu-24.04,
                permissions: {},
                steps: [{run: echo hi}]
              }
            """),
        new("job-timeout-minutes-required: a flow job with an explicit key", "job-timeout-minutes-required", """
            on: push
            permissions: {}
            jobs:
              ? build
              : {
                runs-on: ubuntu-24.04,
                permissions: {},
                steps: [{run: echo hi}]
              }
            """),
    ];

    // Each mapping that the fix adds lines to is a block mapping. Some cases put a flow collection, or a comment with a flow
    // indicator, next to it or inside it, so the check has to look at the mapping itself. The others have a quoted or null
    // value whose text does not end at the end of its slice.
    private static readonly FlowFixCase[] FlowFixCasesWithFix =
    [
        new("checkout: a block step whose uses value has a comment with a closing brace", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6 # }
            """),
        new("checkout: a block step right before a flow mapping step", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                  - {run: echo hi}
            """),
        new("checkout: a block with mapping right before a flow mapping step", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      ref: main
                  - {run: echo hi}
            """),
        new("checkout: a block with mapping whose value ends with an escaped backslash", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      ref: "feature\\"
            """),
        new("checkout: a block with mapping whose value starts with an escaped backslash", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      path: "\\work"
            """),
        new("checkout: a block with mapping whose value starts with an escaped single quote", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      ref: '''a'
            """),
        new("checkout: a block with mapping whose only value is null with a verbatim tag that holds a comma", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      ref: !<tag:yaml.org,2002:null>
            """),
        new("checkout: a block with mapping whose only value is a null word", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      ref: ~
            """),
        new("checkout: a block with mapping whose value has an escaped double quote", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      ref: "a\"b"
            """),
        new("checkout: a block with mapping whose value has an escaped single quote", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      ref: 'it''s'
            """),
        new("checkout: a block with mapping whose value has an escaped line break before the closing quote", "checkout-persist-credentials", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v6
                    with:
                      ref: "main\
                        "
            """),
        new("run-inputs: a block step with block env right before a flow mapping step", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ inputs.name }}
                    env:
                      A: b
                  - {run: echo hi}
            """),
        new("run-inputs: block env whose value starts with an escaped backslash", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ inputs.name }}
                    env:
                      P: "\\d+"
            """),
        new("run-inputs: block env whose value starts with an escaped single quote", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ inputs.name }}
                    env:
                      MSG: '''quoted'''
            """),
        new("run-inputs: block env whose key has a comment with an opening brace", "run-inputs-context-direct-use", """
            on:
              workflow_dispatch:
                inputs:
                  name:
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ${{ inputs.name }}
                    env: # {
                      A: b
            """),
        new("job-permissions-required: a block job whose runs-on is a flow sequence", "job-permissions-required", """
            on: push
            permissions: {}
            jobs:
              build:
                runs-on: [self-hosted, linux]
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: a block job whose key has a comment with an opening brace", "job-permissions-required", """
            on: push
            permissions: {}
            jobs:
              build: # {
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
        new("job-timeout-minutes-required: a block job whose runs-on is a flow sequence", "job-timeout-minutes-required", """
            on: push
            permissions: {}
            jobs:
              build:
                runs-on: [self-hosted, linux]
                permissions: {}
                steps:
                  - run: echo hi
            """),
    ];

    [Test]
    public async Task Fix_InsertIntoFlowCollection_KeepsDiagnosticWithoutFix()
    {
        var failures = new List<string>();
        foreach (var testCase in FlowFixCasesWithoutFix)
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

        await Assert.That(failures).IsEmpty();
    }

    [Test]
    public async Task Fix_InsertIntoBlockMappingNextToFlowCollection_HasFix()
    {
        var failures = new List<string>();
        foreach (var testCase in FlowFixCasesWithFix)
        {
            if (!LintForFlowFix(testCase.Yaml).Any(d => d.RuleId == testCase.RuleId && d.Fix is not null))
            {
                failures.Add($"{testCase.Name}: no {testCase.RuleId} diagnostic with a fix");
            }
        }

        await Assert.That(failures).IsEmpty();
    }

    private static Parsing.Diagnostic[] LintForFlowFix(string yaml)
    {
        var config = new LintConfig { Fix = new FixConfig { Enabled = true, Defaults = new FixDefaultsConfig { JobTimeoutMinutes = 15 } } };
        using var result = new LintEngine(RuleCatalog.CreateDefaultRules()).Check(Encoding.UTF8.GetBytes(yaml), "test.yaml", config);
        return [.. result.Diagnostics];
    }
}
