using System.Text;
using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Tests;

public sealed partial class ParserTests
{
    [Test]
    public async Task Parse_ParallelSteps_ok_background_run_same_step()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - id: build
                    run: npm run build
                    background: true
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics).IsEmpty();
        var step = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0];
        await Assert.That(step.Background.HasValue).IsTrue();
        await Assert.That(step.Background.Value).IsTrue();
        await Assert.That(step.Exec.Kind).IsEqualTo(StepExecKind.Run);
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_background_wait_sequence()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - id: build-frontend
                    run: npm run build
                    background: true
                  - id: build-backend
                    run: npm run build
                    background: true
                  - wait: [build-frontend, build-backend]
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out _);
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_wait_array()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - id: a
                    run: echo a
                    background: true
                  - id: b
                    run: echo b
                    background: true
                  - wait: [a, b]
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics).IsEmpty();
        var waitStep = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[2];
        await Assert.That(waitStep.Exec.Kind).IsEqualTo(StepExecKind.Wait);
        var targets = waitStep.Exec.AsWait().Targets;
        await Assert.That(targets.Count).IsEqualTo(2);
        await Assert.That(targets[0].Decode()).IsEqualTo("a");
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_wait_all_null()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - run: echo hi
                    background: true
                  - wait-all: null
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics).IsEmpty();
        var waitAllStep = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[1];
        await Assert.That(waitAllStep.Exec.Kind).IsEqualTo(StepExecKind.WaitAll);
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_cancel()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - id: monitor
                    run: ./monitor.sh
                    background: true
                  - cancel: monitor
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics).IsEmpty();
        var cancelStep = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[1];
        await Assert.That(cancelStep.Exec.Kind).IsEqualTo(StepExecKind.Cancel);
        await Assert.That(cancelStep.Exec.AsCancel().Target.Decode()).IsEqualTo("monitor");
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_parallel_nested()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel:
                    - run: npm run build-app1
                    - run: npm run build-app2
                    - run: npm run build-app3
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics).IsEmpty();
        var parallel = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0].Exec.AsParallel();
        await Assert.That(parallel.Steps.Count).IsEqualTo(3);
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_background_uses()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - uses: actions/checkout@v4
                    background: true
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics).IsEmpty();
        var step = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0];
        await Assert.That(step.Background.HasValue).IsTrue();
        await Assert.That(step.Background.Value).IsTrue();
        await Assert.That(step.Exec.Kind).IsEqualTo(StepExecKind.Action);
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_action_metadata_background()
    {
        var yaml = """
            name: My action
            description: test
            runs:
              using: composite
              steps:
                - run: echo hi
                  background: true
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "action.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"background\"", StringComparison.Ordinal)
            && d.Message.Contains("composite action", StringComparison.Ordinal))).IsTrue();
        var step = new StepRefList(arena, arena!.GetActionMetadataRuns(result.ActionMetadata!.Runs).Steps)[0];
        await Assert.That(step.Background.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_parallel_child_nested_parallel()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel:
                    - run: echo a
                    - parallel:
                      - run: echo b
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out _);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"parallel\"", StringComparison.Ordinal)
            && d.Message.Contains("parallel group", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_parallel_child_wait_all()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel:
                    - wait-all: null
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"wait-all\"", StringComparison.Ordinal)
            && d.Message.Contains("parallel group", StringComparison.Ordinal))).IsTrue();
        var child = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0].Exec.AsParallel().Steps[0];
        await Assert.That(child.Exec.Kind).IsNotEqualTo(StepExecKind.WaitAll);
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_parallel_child_wait()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel:
                    - wait: other
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"wait\"", StringComparison.Ordinal)
            && d.Message.Contains("parallel group", StringComparison.Ordinal))).IsTrue();
        var child = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0].Exec.AsParallel().Steps[0];
        await Assert.That(child.Exec.Kind).IsNotEqualTo(StepExecKind.Wait);
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_parallel_child_cancel()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel:
                    - cancel: other
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"cancel\"", StringComparison.Ordinal)
            && d.Message.Contains("parallel group", StringComparison.Ordinal))).IsTrue();
        var child = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0].Exec.AsParallel().Steps[0];
        await Assert.That(child.Exec.Kind).IsNotEqualTo(StepExecKind.Cancel);
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_parallel_child_background()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel:
                    - run: echo hi
                      background: true
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"background\"", StringComparison.Ordinal)
            && d.Message.Contains("parallel group", StringComparison.Ordinal)
            && d.Message.Contains("\"shell\", \"timeout-minutes\", \"uses\"", StringComparison.Ordinal))).IsTrue();
        var child = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0].Exec.AsParallel().Steps[0];
        await Assert.That(child.Background.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_action_metadata_parallel()
    {
        var yaml = """
            name: My action
            description: test
            runs:
              using: composite
              steps:
                - parallel:
                  - run: echo hi
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "action.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"parallel\"", StringComparison.Ordinal)
            && d.Message.Contains("composite action", StringComparison.Ordinal))).IsTrue();
        await Assert.That(new StepRefList(arena, arena!.GetActionMetadataRuns(result.ActionMetadata!.Runs).Steps)[0].Exec.Kind).IsNotEqualTo(StepExecKind.Parallel);
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_action_metadata_wait_all()
    {
        var yaml = """
            name: My action
            description: test
            runs:
              using: composite
              steps:
                - wait-all: null
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "action.yml", out _);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"wait-all\"", StringComparison.Ordinal)
            && d.Message.Contains("composite action", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_action_metadata_timeout_minutes()
    {
        var yaml = """
            name: My action
            description: test
            runs:
              using: composite
              steps:
                - run: echo hi
                  shell: bash
                  timeout-minutes: 5
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "action.yml", out var arena);
        var diagnostics = result.Diagnostics.Where(d =>
            d.Message.Contains("unexpected key \"timeout-minutes\"", StringComparison.Ordinal)).ToArray();
        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0].Message).Contains("for step in composite action");
        await Assert.That(diagnostics[0].Message).Contains("\"shell\", \"uses\"");
        var step = new StepRefList(arena, arena!.GetActionMetadataRuns(result.ActionMetadata!.Runs).Steps)[0];
        await Assert.That(step.TimeoutMinutes.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_action_metadata_uses_timeout_minutes_expression()
    {
        var yaml = """
            name: My action
            description: test
            inputs:
              timeout:
                description: minutes
            runs:
              using: composite
              steps:
                - uses: actions/checkout@v7
                  timeout-minutes: ${{ inputs.timeout }}
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "action.yml", out var arena);
        var diagnostics = result.Diagnostics.Where(d =>
            d.Message.Contains("unexpected key \"timeout-minutes\"", StringComparison.Ordinal)
            && d.Message.Contains("composite action", StringComparison.Ordinal)).ToArray();
        await Assert.That(diagnostics).Count().IsEqualTo(1);
        var step = new StepRefList(arena, arena!.GetActionMetadataRuns(result.ActionMetadata!.Runs).Steps)[0];
        await Assert.That(step.TimeoutMinutes.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_parallel_child_timeout_minutes()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel:
                    - run: echo hi
                      timeout-minutes: 5
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics).IsEmpty();
        var child = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0].Exec.AsParallel().Steps[0];
        await Assert.That(child.TimeoutMinutes.HasValue).IsTrue();
        await Assert.That(child.TimeoutMinutes.Value).IsEqualTo(5d);
    }

    [Test]
    [Arguments("run: echo hi\n      shell: bash", "with: {}", "with", "shell")]
    [Arguments("uses: actions/checkout@v7", "shell: bash", "shell", "with")]
    public async Task Parse_CompositeStep_DisallowedFormKey_OffersOnlyCompositeKeys(string primary, string invalid, string key, string allowedKey)
    {
        var yaml = $"name: A\ndescription: test\nruns:\n  using: composite\n  steps:\n    - {primary}\n      {invalid}\n";
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "action.yml", out _);
        var diagnostic = result.Diagnostics.Single(d =>
            d.Message.Contains($"unexpected key \"{key}\"", StringComparison.Ordinal));

        await Assert.That(diagnostic.Message).Contains($"\", \"{allowedKey}\"");
        await Assert.That(diagnostic.Message.Contains("\"background\"", StringComparison.Ordinal)).IsFalse();
        await Assert.That(diagnostic.Message.Contains("\"timeout-minutes\"", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_wait_scalar()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - id: a
                    run: echo a
                    background: true
                  - wait: a
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics).IsEmpty();
        var waitStep = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[1];
        await Assert.That(waitStep.Exec.Kind).IsEqualTo(StepExecKind.Wait);
        var targets = waitStep.Exec.AsWait().Targets;
        await Assert.That(targets.Count).IsEqualTo(1);
        await Assert.That(targets[0].Decode()).IsEqualTo("a");
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_wait_all_true()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - run: echo hi
                    background: true
                  - wait-all: true
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[1].Exec.Kind).IsEqualTo(StepExecKind.WaitAll);
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_background_expression()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - run: echo hi
                    background: ${{ true }}
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out _);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("background must be bool", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_action_metadata_cancel()
    {
        var yaml = """
            name: My action
            description: test
            runs:
              using: composite
              steps:
                - cancel: other
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "action.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"cancel\"", StringComparison.Ordinal)
            && d.Message.Contains("composite action", StringComparison.Ordinal))).IsTrue();
        var step = new StepRefList(arena, arena!.GetActionMetadataRuns(result.ActionMetadata!.Runs).Steps)[0];
        await Assert.That(step.Exec.Kind).IsNotEqualTo(StepExecKind.Cancel);
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_parallel_child_uses()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel:
                    - uses: actions/checkout@v4
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics).IsEmpty();
        var child = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0].Exec.AsParallel().Steps[0];
        await Assert.That(child.Exec.Kind).IsEqualTo(StepExecKind.Action);
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_action_metadata_wait_scalar()
    {
        var yaml = """
            name: My action
            description: test
            runs:
              using: composite
              steps:
                - wait: other
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "action.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"wait\"", StringComparison.Ordinal)
            && d.Message.Contains("composite action", StringComparison.Ordinal))).IsTrue();
        await Assert.That(new StepRefList(arena, arena!.GetActionMetadataRuns(result.ActionMetadata!.Runs).Steps)[0].Exec.Kind).IsNotEqualTo(StepExecKind.Wait);
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_parallel_child_missing_primary_message()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel:
                    - name: empty child
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out _);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("must run script with \"run\" section or run action with \"uses\" section", StringComparison.Ordinal)
            && d.Message.Contains("parallel[1]", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_no_primary()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - name: empty
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out _);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("must have step execution key", StringComparison.Ordinal)
            || d.Message.Contains("must run script", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_run_and_wait_same_step()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - run: echo hi
                    wait: other
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out _);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"run\"", StringComparison.Ordinal)
            && d.Message.Contains("step to wait for background steps", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_background_on_wait_step()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - wait: other
                    background: true
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"background\"", StringComparison.Ordinal)
            && d.Message.Contains("step to wait for background steps", StringComparison.Ordinal))).IsTrue();
        var step = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0];
        await Assert.That(step.Background.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_parallel_empty()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel: []
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out _);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("parallel must be non-empty", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_wait_empty_array()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - wait: []
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out _);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("wait must be string or non-empty sequence", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_parallel_step_if()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel:
                    - run: echo a
                    if: ${{ true }}
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"if\"", StringComparison.Ordinal)
            && d.Message.Contains("not supported on parallel, wait, wait-all, or cancel steps", StringComparison.Ordinal))).IsTrue();
        var step = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0];
        await Assert.That(step.If.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_wait_step_if()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - id: svc
                    run: echo hi
                    background: true
                  - wait: [svc]
                    if: ${{ true }}
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        var ifDiagnostics = result.Diagnostics.Where(d =>
            d.Message.Contains("unexpected key \"if\"", StringComparison.Ordinal)
            && d.Message.Contains("not supported on parallel, wait, wait-all, or cancel steps", StringComparison.Ordinal)).ToArray();
        await Assert.That(ifDiagnostics.Length).IsEqualTo(1);
        var waitStep = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[1];
        await Assert.That(waitStep.If.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_wait_all_step_if()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - run: echo hi
                    background: true
                  - wait-all:
                    if: ${{ true }}
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"if\"", StringComparison.Ordinal)
            && d.Message.Contains("not supported on parallel, wait, wait-all, or cancel steps", StringComparison.Ordinal))).IsTrue();
        var waitAllStep = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[1];
        await Assert.That(waitAllStep.If.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_cancel_step_if()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - id: svc
                    run: echo hi
                    background: true
                  - cancel: svc
                    if: ${{ true }}
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"if\"", StringComparison.Ordinal)
            && d.Message.Contains("not supported on parallel, wait, wait-all, or cancel steps", StringComparison.Ordinal))).IsTrue();
        var cancelStep = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[1];
        await Assert.That(cancelStep.If.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ParallelSteps_ng_wait_step_if_before_primary()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - id: svc
                    run: echo hi
                    background: true
                  - if: ${{ true }}
                    wait: [svc]
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("unexpected key \"if\"", StringComparison.Ordinal)
            && d.Message.Contains("not supported on parallel, wait, wait-all, or cancel steps", StringComparison.Ordinal))).IsTrue();
        var waitStep = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[1];
        await Assert.That(waitStep.If.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ok_bare_jobs_at_eof_without_trailing_newline_does_not_hang()
    {
        var bytes = Encoding.UTF8.GetBytes("on: push\njobs:");
        await Assert.That(bytes[^1]).IsNotEqualTo((byte)'\n');

        using var parseCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var (result, arena) = await Task.Run(() =>
        {
            var r = WorkflowParser.ParseDirect(bytes, "wf.yml", out var a);
            return (r, a);
        }).WaitAsync(parseCts.Token);

        try
        {
            await Assert.That(result.HasFatalError).IsFalse();
            await Assert.That(result.Diagnostics.Any(d =>
                d.Message.Contains("jobs must be object", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_bare_wait_all_at_eof_without_trailing_newline()
    {
        const string yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - run: echo hi
                    background: true
                  - wait-all:
            """;
        var bytes = Encoding.UTF8.GetBytes(yaml.TrimEnd('\n', '\r'));
        await Assert.That(bytes[^1]).IsNotEqualTo((byte)'\n');

        using var parseCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var (result, arena) = await Task.Run(() =>
        {
            var r = WorkflowParser.ParseDirect(bytes, "wf.yml", out var a);
            return (r, a);
        }).WaitAsync(parseCts.Token);

        try
        {
            await Assert.That(result.HasFatalError).IsFalse();
            var steps = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps);
            await Assert.That(steps.Count).IsEqualTo(2);
            await Assert.That(steps[1].Exec.Kind).IsEqualTo(StepExecKind.WaitAll);
            await Assert.That(bytes[^1]).IsNotEqualTo((byte)'\n');
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_ParallelSteps_ok_parallel_child_if()
    {
        var yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - parallel:
                    - if: ${{ github.ref == 'refs/heads/main' }}
                      run: echo hi
            """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wf.yml", out var arena);
        await Assert.That(result.Diagnostics).IsEmpty();
        var child = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0].Exec.AsParallel().Steps[0];
        await Assert.That(child.If.HasValue).IsTrue();
    }
}
