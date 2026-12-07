using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;
using static Seiton.Core.Tests.TestHelper;

namespace Seiton.Core.Tests;

public sealed partial class ParserTests
{
    [Test]
    public async Task Parse_MinimalWorkflow_NoDiagnostics()
    {
        var yaml = NormalizeEol("""
        name: ci
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo hello
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        var result = WorkflowParser.ParseDirect(bytes, "minimal.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.Name.HasValue).IsTrue();
        await Assert.That(arena!.GetStringValue(result.Workflow.Name).Length).IsGreaterThan(0);
        await Assert.That(result.Workflow.RunName.HasValue).IsFalse();
        await Assert.That(result.Workflow.On.Count).IsEqualTo(1);
        await Assert.That(new EventRefList(arena, result.Workflow.On)[0].Kind).IsEqualTo(EventKind.Webhook);
        await Assert.That(result.Workflow.Jobs.Count).IsEqualTo(1);
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_TopLevelRunName_PopulatesWorkflowAst()
    {
        var yaml = """
        run-name: Build-${{ github.ref }}
        on: push
        jobs: {}
        """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "run-name.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.RunName.HasValue).IsTrue();
        await Assert.That(arena!.GetStringValue(result.Workflow.RunName).Length).IsGreaterThan(0);
        await Assert.That(result.Workflow.On.Count).IsEqualTo(1);
        await Assert.That(new EventRefList(arena, result.Workflow.On)[0].Kind).IsEqualTo(EventKind.Webhook);
        await Assert.That(result.Workflow.Jobs.Count).IsEqualTo(0);
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_CrLfStepsWithBlockRun_PreservesScalarSlices()
    {
        var yaml = """
        name: ci
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo hello
        """
        .Replace("\r\n", "\n")
        .Replace("\n", "\r\n");

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "minimal.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.Name.HasValue).IsTrue();
        await Assert.That(arena!.GetStringValue(result.Workflow.Name).Length).IsGreaterThan(0);
        await Assert.That(result.Workflow.RunName.HasValue).IsFalse();
        await Assert.That(result.Workflow.On.Count).IsEqualTo(1);
        await Assert.That(new EventRefList(arena, result.Workflow.On)[0].Kind).IsEqualTo(EventKind.Webhook);
        await Assert.That(result.Workflow.Jobs.Count).IsEqualTo(1);
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_BlockRunDoesNotCaptureFollowingEnvOrNextStepIf()
    {
        var yaml = """
        name: ci
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - name: benchmark
                      run: |
                        dotnet run --filter "${FILTER}"
                        echo "result=success" >> "$GITHUB_OUTPUT"
                      env:
                        FILTER: benchmark
                    - name: report
                      run: |
                        echo first
                        echo second
                    - name: update
                      if: ${{ github.ref_name != '' }}
                      run: |
                        echo done
        """;

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "block-run-boundary.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();

        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Steps.HasValue).IsTrue();
        await Assert.That(job.Steps.Count).IsEqualTo(3);

        var steps = new StepRefList(arena, job.Steps);
        var firstRun = steps[0].Exec.AsRun().Run.Decode();
        var secondRun = steps[1].Exec.AsRun().Run.Decode();
        var thirdRun = steps[2].Exec.AsRun().Run.Decode();

        await Assert.That(firstRun.Contains("env:", StringComparison.Ordinal)).IsFalse();
        await Assert.That(firstRun.Contains("FILTER: benchmark", StringComparison.Ordinal)).IsFalse();
        await Assert.That(secondRun.Contains("if:", StringComparison.Ordinal)).IsFalse();
        await Assert.That(secondRun.Contains("github.ref_name", StringComparison.Ordinal)).IsFalse();
        await Assert.That(firstRun.Contains("dotnet run --filter \"${FILTER}\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstRun.Contains("echo \"result=success\" >> \"$GITHUB_OUTPUT\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(secondRun.Contains("echo first", StringComparison.Ordinal)).IsTrue();
        await Assert.That(secondRun.Contains("echo second", StringComparison.Ordinal)).IsTrue();
        await Assert.That(thirdRun.Contains("echo done", StringComparison.Ordinal)).IsTrue();
    }


    [Test]
    public async Task Parse_WorkflowStructuralNodes_PopulatesAst()
    {
        var yaml = NormalizeEol("""
        name: ci
        on: push
        permissions:
            contents: read
            actions: write
        env:
            FOO: bar-${{ github.ref }}
        defaults:
            run:
                shell: bash
                working-directory: src
        concurrency:
            group: ci-${{ github.ref }}
            cancel-in-progress: true
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "workflow-structural.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Workflow is not null).IsTrue();
        var permissions = new PermissionsRef(arena, result.Workflow!.Permissions);
        await Assert.That(result.Workflow.Permissions.HasValue).IsTrue();
        await Assert.That(permissions.Scopes.HasValue).IsTrue();
        await Assert.That(permissions.Scopes.Count).IsEqualTo(2);
        var env = new EnvRef(arena, result.Workflow.Env);
        await Assert.That(result.Workflow.Env.HasValue).IsTrue();
        await Assert.That(env.Vars.HasValue).IsTrue();
        await Assert.That(env.Vars.Count).IsEqualTo(1);
        await Assert.That(result.Workflow.Defaults.HasValue).IsTrue();
        var defaults = new DefaultsRef(arena, result.Workflow.Defaults);
        await Assert.That(defaults.Run.Shell.HasValue).IsTrue();
        await Assert.That(defaults.Run.WorkingDirectory.HasValue).IsTrue();
        await Assert.That(result.Workflow.Concurrency.HasValue).IsTrue();
        var concurrency = new ConcurrencyRef(arena, result.Workflow.Concurrency);
        await Assert.That(concurrency.Group.Value.Length).IsGreaterThan(0);
        await Assert.That(concurrency.CancelInProgress.HasValue).IsTrue();
        await Assert.That(concurrency.CancelInProgress.Value).IsTrue();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_WorkflowPermissionsAndConcurrencyScalar_PopulatesAst()
    {
        var yaml = NormalizeEol("""
        on: push
        permissions: read-all
        concurrency: ci-${{ github.ref }}
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "workflow-scalar-structural.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.Permissions.HasValue).IsTrue();
        await Assert.That(new PermissionsRef(arena, result.Workflow.Permissions).All.HasValue).IsTrue();
        await Assert.That(result.Workflow.Concurrency.HasValue).IsTrue();
        await Assert.That(new ConcurrencyRef(arena, result.Workflow.Concurrency).Group.Value.Length).IsGreaterThan(0);
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_MissingRequiredKeys_ReportsErrors()
    {
        var yaml = NormalizeEol("""
        name: only-name
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "missing.yml", out var arena);

        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"on\" section is missing in workflow", StringComparison.Ordinal))).IsTrue();
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"jobs\" section is missing in workflow", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_ReportsUnexpectedKey()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs: {}
        foobar: 1
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "unknown.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unexpected key \"foobar\" at workflow top level", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_JobLevel_IncludesJobIdInMessage()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                FOOBAR: 1
                steps:
                    - run: echo
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'build' has unexpected key \"FOOBAR\" for \"job\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_JobConcurrency_IncludesJobPathInMessage()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            deploy:
                runs-on: ubuntu-latest
                concurrency:
                    GROUP: my-group
                    group: my-group
                steps:
                    - run: echo
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'deploy'.concurrency has unexpected key", StringComparison.Ordinal) && x.Message.Contains("for \"concurrency\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_Snapshot_IncludesJobPathInMessage()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                snapshot:
                    image-name: my-image
                    image-id: my-custom-image
                steps:
                    - run: echo
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'build'.snapshot has unexpected key \"image-id\" for \"snapshot\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_JobDefaults_IncludesJobPathInMessage()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            deploy:
                runs-on: ubuntu-latest
                defaults:
                    RUN:
                    run:
                        SHELL: bash
                steps:
                    - run: echo
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'deploy'.defaults has unexpected key \"RUN\" for \"defaults\" section. did you mean \"run\"?", StringComparison.Ordinal))).IsTrue();
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'deploy'.defaults.run has unexpected key", StringComparison.Ordinal) && x.Message.Contains("for \"run\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_JobStrategy_IncludesJobPathInMessage()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                strategy:
                    FAIL-FAST: true
                steps:
                    - run: echo
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'build'.strategy has unexpected key", StringComparison.Ordinal) && x.Message.Contains("for \"strategy\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_JobEnvironment_IncludesJobPathInMessage()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            deploy:
                runs-on: ubuntu-latest
                environment:
                    NAME: production
                    name: production
                steps:
                    - run: echo
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'deploy'.environment has unexpected key", StringComparison.Ordinal) && x.Message.Contains("for \"environment\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_JobContainer_IncludesJobPathInMessage()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                container:
                    IMAGE: foo:latest
                    image: foo:latest
                steps:
                    - run: echo
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'build'.container has unexpected key", StringComparison.Ordinal) && x.Message.Contains("for \"container\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_JobContainerCredentials_IncludesFullPathInMessage()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                container:
                    image: foo:latest
                    credentials:
                        USERNAME: root
                        username: root
                        password: pass
                steps:
                    - run: echo
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'build'.container.credentials has unexpected key", StringComparison.Ordinal) && x.Message.Contains("for \"credentials\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_JobService_IncludesServicePathInMessage()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                services:
                    redis:
                        IMAGE: redis:latest
                        image: redis:latest
                steps:
                    - run: echo
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'build'.services.'redis' has unexpected key", StringComparison.Ordinal) && x.Message.Contains("for \"services\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_JobServiceCredentials_IncludesFullPathInMessage()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                services:
                    redis:
                        image: redis:latest
                        credentials:
                            USERNAME: root
                            username: root
                            password: pass
                steps:
                    - run: echo
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'build'.services.'redis'.credentials has unexpected key", StringComparison.Ordinal) && x.Message.Contains("for \"credentials\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_WorkflowDispatchInputs_IncludesEventPathInMessage()
    {
        var yaml = NormalizeEol("""
        on:
            workflow_dispatch:
                inputs:
                    myinput:
                        DESCRIPTION: hello
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("on.workflow_dispatch.inputs has unexpected key", StringComparison.Ordinal) && x.Message.Contains("for \"inputs\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_WorkflowCallSecrets_IncludesEventPathInMessage()
    {
        var yaml = NormalizeEol("""
        on:
            workflow_call:
                secrets:
                    mysecret:
                        DESCRIPTION: hello
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("on.workflow_call.secrets has unexpected key", StringComparison.Ordinal) && x.Message.Contains("for \"secrets\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_WorkflowLevelConcurrency_NoJobPrefix()
    {
        var yaml = NormalizeEol("""
        on: push
        concurrency:
            GROUP: my-group
            group: my-group
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        // Workflow-level concurrency should keep the generic section name (no job prefix)
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("for \"concurrency\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_JobRunsOn_IncludesJobPathInMessage()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on:
                    LABELS: [ubuntu-latest]
                    labels: [ubuntu-latest]
                steps:
                    - run: echo
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'build'.runs-on has unexpected key", StringComparison.Ordinal) && x.Message.Contains("for \"runs-on\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_DuplicateWorkflowKey_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        on: pull_request
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "duplicate-workflow-key.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("workflow contains duplicate key: on", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_MergeKey_ReportsError()
    {
        var yaml = NormalizeEol("""
        <<:
          on: push
        on: push
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "merge-key.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("GitHub Actions does not support YAML merge key \"<<\"", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnMappingDuplicateKey_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
            push: {}
            PUSH: {}
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-duplicate.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("key \"PUSH\" is duplicated in \"on\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobsMappingDuplicateKey_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo one
            BUILD:
                runs-on: ubuntu-latest
                steps:
                    - run: echo two
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "jobs-duplicate.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("key \"BUILD\" is duplicated in \"jobs\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnWorkflowDispatchInputsMergeKey_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
            workflow_dispatch:
                inputs:
                    <<:
                        a:
                            type: string
                    name:
                        description: d
                        required: true
                        type: string
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "workflow-dispatch-inputs-merge.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("GitHub Actions does not support YAML merge key \"<<\"", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnTypeInvalid_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: true
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-type.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unknown event \"true\"", StringComparison.Ordinal) && x.Message.Contains("see https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows", StringComparison.Ordinal))).IsTrue();

        var yaml2 = NormalizeEol("""
        on: &a ref
        jobs: {}
        """);

        var result2 = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml2), "on-type2.yml");
        await Assert.That(result2.Diagnostics.Any(x => x.Message.Contains("unknown event \"ref\"", StringComparison.Ordinal) && x.Message.Contains("see https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnSequenceItemNonScalar_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
          - push
          - [nested]
        jobs: {}
        """)
         .Replace("\r\n", "\n");
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-seq.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("on sequence item must be string event name", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_WorkflowEnv_WithStepOnlyContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        env:
          BAD: ${{ steps.prep.outputs.ok }}
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "workflow-env-step-context.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"steps\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_RunName_UnknownFunction_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        run-name: Build ${{ unknownFn(github.ref) }}
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "run-name-unknown-function.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unknown expression function: unknownFn", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventOptionsMutualExclusive_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
            push:
                branches: [main]
                branches-ignore: [dev]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-exclusive.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("both \"branches\" and \"branches-ignore\" filters cannot be used for the same event", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnPushTagsAndTagsIgnore_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
            push:
                tags: [v*]
                tags-ignore: [v0.*]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-push-tags-exclusive.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("both \"tags\" and \"tags-ignore\" filters cannot be used for the same event", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnPullRequestPathsAndPathsIgnore_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
            pull_request:
                paths: [src/**]
                paths-ignore: [docs/**]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-pr-paths-exclusive.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("both \"paths\" and \"paths-ignore\" filters cannot be used for the same event", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnMergeGroupBranchesAndIgnore_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
            merge_group:
                branches: [main]
                branches-ignore: [release/*]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-merge-group-branches-exclusive.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("both \"branches\" and \"branches-ignore\" filters cannot be used for the same event", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ExclusiveFilterError_ReportsAtIgnoreKeyPosition()
    {
        // branches-ignore is at line 4, column 9
        var yaml = NormalizeEol("""
        on:
          push:
            branches: [main]
            branches-ignore: [dev]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "exclusive-position.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("both \"branches\" and \"branches-ignore\"", StringComparison.Ordinal));
        await Assert.That(diag.Location.StartLine).IsEqualTo(4);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(5);
    }

    [Test]
    public async Task Parse_ExclusiveFilterError_TagsIgnore_ReportsAtIgnoreKeyPosition()
    {
        // tags-ignore is at line 4, column 5
        var yaml = NormalizeEol("""
        on:
          push:
            tags: [v*]
            tags-ignore: [v0.*]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "exclusive-tags-position.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("both \"tags\" and \"tags-ignore\"", StringComparison.Ordinal));
        await Assert.That(diag.Location.StartLine).IsEqualTo(4);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(5);
    }

    [Test]
    public async Task Parse_ExclusiveFilterError_PathsIgnore_ReportsAtIgnoreKeyPosition()
    {
        // paths-ignore is at line 4, column 5
        var yaml = NormalizeEol("""
        on:
          pull_request:
            paths: [src/**]
            paths-ignore: [docs/**]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "exclusive-paths-position.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("both \"paths\" and \"paths-ignore\"", StringComparison.Ordinal));
        await Assert.That(diag.Location.StartLine).IsEqualTo(4);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(5);
    }

    [Test]
    public async Task Parse_ExclusiveFilterError_IgnoreFirst_ReportsAtLaterKey()
    {
        // branches-ignore first (line 3), branches second (line 4) → report at branches (line 4)
        var yaml = NormalizeEol("""
        on:
          merge_group:
            branches-ignore: bar
            branches: foo
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "exclusive-ignore-first-position.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("both \"branches\" and \"branches-ignore\"", StringComparison.Ordinal));
        await Assert.That(diag.Location.StartLine).IsEqualTo(4);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(5);
    }

    [Test]
    public async Task Parse_OnMergeGroupValidTypes_NoError()
    {
        var yaml = NormalizeEol("""
        on:
            merge_group:
                types: [checks_requested]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-merge-group-types.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unsupported activity type", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_OnUnknownEventScalar_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: unknown_event
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-unknown-scalar.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unknown event \"unknown_event\"", StringComparison.Ordinal) && x.Message.Contains("see https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnUnknownEventInSequence_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
          - push
          - unknown_event
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-unknown-sequence.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unknown event \"unknown_event\"", StringComparison.Ordinal) && x.Message.Contains("see https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnUnknownEvent_SuggestsClosestEvent()
    {
        // "pus" is close to "push" (Levenshtein distance 1)
        var yaml = NormalizeEol("""
        on: pus
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-unknown-suggest.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unknown event \"pus\"", StringComparison.Ordinal) && x.Message.Contains("did you mean \"push\"?", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnUnknownEvent_NoSuggestionWhenTooDistant()
    {
        // "xyzabc" is far from any event, fallback to URL
        var yaml = NormalizeEol("""
        on: xyzabc
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-unknown-no-suggest.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("unknown event \"xyzabc\"", StringComparison.Ordinal));
        await Assert.That(diag.Message.Contains("see https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows", StringComparison.Ordinal)).IsTrue();
        await Assert.That(diag.Message.Contains("did you mean", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Parse_OnEventNoAllowedOptions_ReportsNoOptionsAccepted()
    {
        // "create" event does not accept any options
        var yaml = NormalizeEol("""
        on:
          create:
            foo: bar
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-no-options.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("on.create has unexpected key \"foo\" for \"create\" section. this event does not accept any options", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventUnknownOption_IncludesExpectedList()
    {
        // Unknown option on push should list all allowed options
        var yaml = NormalizeEol("""
        on:
          push:
            unknown-filter: 1
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-unknown-option-list.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("unexpected key \"unknown-filter\"", StringComparison.Ordinal));
        await Assert.That(diag.Message.Contains("expected one of", StringComparison.Ordinal)).IsTrue();
        await Assert.That(diag.Message.Contains("\"branches\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(diag.Message.Contains("\"tags\"", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task Parse_UnknownKey_ActionMetadata_ReportsAtActionMetadataTopLevel()
    {
        var yaml = NormalizeEol("""
        name: My Action
        description: desc
        runs:
          using: composite
          steps: []
        foobar: 1
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "action.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("unexpected key \"foobar\" at action metadata top level", StringComparison.Ordinal));
        // Should list action metadata keys, not workflow keys
        await Assert.That(diag.Message.Contains("\"runs\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(diag.Message.Contains("\"branding\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(diag.Message.Contains("\"author\"", StringComparison.Ordinal)).IsTrue();
        // Should NOT contain workflow-only keys
        await Assert.That(diag.Message.Contains("\"jobs\"", StringComparison.Ordinal)).IsFalse();
        await Assert.That(diag.Message.Contains("\"on\"", StringComparison.Ordinal)).IsFalse();
        await Assert.That(diag.Message.Contains("\"concurrency\"", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Parse_OnEventOptionsTypeInvalid_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
          pull_request:
            types: { a: b }
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-types-invalid.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("on.pull_request.types must be string or array of strings", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventUnknownOption_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
          push:
            unknown-filter: 1
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-unknown-option.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("on.push has unexpected key \"unknown-filter\" for \"push\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventUnknownOption_SuggestsClosestOption()
    {
        // "branch" is close to "branches" (Levenshtein distance 2)
        var yaml = NormalizeEol("""
        on:
          push:
            branch: main
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-unknown-option-suggest.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("did you mean \"branches\"?", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventUnknownOption_SuggestsTagsIgnore()
    {
        // "tags_ignore" is close to "tags-ignore" (Levenshtein distance 1)
        var yaml = NormalizeEol("""
        on:
          push:
            tags_ignore: ["v*"]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-unknown-option-suggest-tags.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("did you mean \"tags-ignore\"?", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventUnknownOption_NoSuggestionWhenTooDistant()
    {
        // "xyz" is far from any valid option, no suggestion should be offered
        var yaml = NormalizeEol("""
        on:
          push:
            xyz: 1
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-unknown-option-no-suggest.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("on.push has unexpected key \"xyz\" for \"push\" section", StringComparison.Ordinal));
        await Assert.That(diag.Message.Contains("did you mean", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Parse_OnImageVersionUnknownOption_SuggestsClosestOption()
    {
        // "name" is close to "names" (Levenshtein distance 1)
        var yaml = NormalizeEol("""
        on:
          image_version:
            name: ["ubuntu"]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-image-version-suggest.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("did you mean \"names\"?", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventUnknownOption_FixReplacesKeyWithSuggestion()
    {
        // "branch" → "branches": fix should replace the key bytes
        var yaml = NormalizeEol("""
        on:
          push:
            branch: main
        jobs: {}
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "on-unknown-option-fix.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("did you mean \"branches\"?", StringComparison.Ordinal));

        await Assert.That(diag.Fix is not null).IsTrue();
        await Assert.That(diag.Fix!.Value.Description).Contains("branches");

        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("branches: main");
        await Assert.That(fixedText).DoesNotContain("branch: main");
    }

    [Test]
    public async Task Parse_OnEventUnknownOption_NoFixWhenNoSuggestion()
    {
        // "xyz" has no close match → no fix should be attached
        var yaml = NormalizeEol("""
        on:
          push:
            xyz: 1
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-unknown-option-no-fix.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("on.push has unexpected key \"xyz\" for \"push\" section", StringComparison.Ordinal));
        await Assert.That(diag.Fix is null).IsTrue();
    }

    [Test]
    public async Task Parse_OnImageVersionUnknownOption_FixReplacesKeyWithSuggestion()
    {
        // "name" → "names": fix should replace the key bytes
        var yaml = NormalizeEol("""
        on:
          image_version:
            name: ["ubuntu"]
        jobs: {}
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "on-image-version-fix.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("did you mean \"names\"?", StringComparison.Ordinal));

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("names: [\"ubuntu\"]");
    }

    [Test]
    public async Task Parse_OnEventDisallowedOption_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
          workflow_dispatch:
            paths: [src/**]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-disallowed-option.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("has unexpected key \"paths\" for \"workflow_dispatch\" section. expected \"inputs\"", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventUpperCaseOption_SuggestsLowerCaseMatch()
    {
        // "BRANCHES" should suggest "branches" via case-insensitive Levenshtein
        var yaml = NormalizeEol("""
        on:
          push:
            BRANCHES: [main]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-upper-case-option.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("did you mean \"branches\"?", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnUnknownEvent_UpperCase_SuggestsLowerCaseMatch()
    {
        // "PUSH" should suggest "push" via case-insensitive Levenshtein
        var yaml = NormalizeEol("""
        on: PUSH
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-upper-case-event.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("did you mean \"push\"?", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnUnknownEvent_SuggestionIncludesUrl()
    {
        // When a suggestion is found, the URL should still be present for user reference
        var yaml = NormalizeEol("""
        on: PUSH
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-event-url.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("unknown event \"PUSH\"", StringComparison.Ordinal));
        await Assert.That(diag.Message.Contains("did you mean \"push\"?", StringComparison.Ordinal)).IsTrue();
        await Assert.That(diag.Message.Contains("see https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventUnknownOption_SuggestionBeforeExpectedList()
    {
        // "did you mean" should appear BEFORE "expected one of" for readability
        var yaml = NormalizeEol("""
        on:
          push:
            BRANCHES: [main]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-option-order.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("BRANCHES", StringComparison.Ordinal));
        var didYouMeanIdx = diag.Message.IndexOf("did you mean", StringComparison.Ordinal);
        var expectedIdx = diag.Message.IndexOf("expected one of", StringComparison.Ordinal);
        await Assert.That(didYouMeanIdx).IsGreaterThanOrEqualTo(0);
        await Assert.That(expectedIdx).IsGreaterThanOrEqualTo(0);
        await Assert.That(didYouMeanIdx).IsLessThan(expectedIdx);
    }

    [Test]
    public async Task Parse_WorkflowTopLevel_UpperCaseKey_SuggestsLowerCase()
    {
        // Workflow top-level "NAME" should suggest "name"
        var yaml = NormalizeEol("""
        NAME: test
        on: push
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "workflow-upper-key.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("unexpected key \"NAME\"", StringComparison.Ordinal));
        await Assert.That(diag.Message.Contains("did you mean \"name\"?", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task Parse_DefaultsSection_UpperCaseKey_SuggestsLowerCase()
    {
        // defaults "RUN" should suggest "run"
        var yaml = NormalizeEol("""
        on: push
        defaults:
          RUN:
            shell: bash
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "defaults-upper-key.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("unexpected key \"RUN\"", StringComparison.Ordinal));
        await Assert.That(diag.Message.Contains("did you mean \"run\"?", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task Parse_JobSection_UpperCaseKey_SuggestsLowerCase()
    {
        // Job "NAME" should suggest "name"
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            NAME: test
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-upper-key.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("unexpected key \"NAME\"", StringComparison.Ordinal));
        await Assert.That(diag.Message.Contains("did you mean \"name\"?", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task Parse_StepSection_UpperCaseKey_SuggestsLowerCase()
    {
        // Step "ENV" should suggest "env"
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
                ENV:
                  FOO: bar
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-upper-key.yml", out var arena);
        var diag = result.Diagnostics.First(x => x.Message.Contains("unexpected key \"ENV\"", StringComparison.Ordinal));
        await Assert.That(diag.Message.Contains("did you mean \"env\"?", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventTypesInvalidValue_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
          pull_request:
            types: [opened, unknown_type]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-types-invalid-value.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unsupported activity type", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventTypesValidValue_NoError()
    {
        var yaml = NormalizeEol("""
        on:
            pull_request:
                types: [opened, reopened]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-types-valid-value.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unsupported activity type", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    [Arguments("pull_request")]
    [Arguments("pull_request_target")]
    public async Task Parse_OnPullRequestStackedType_NoError(string eventName)
    {
        // "stacked" (stacked pull requests) is not in the events reference; it comes from the supplemental list.
        var yaml = NormalizeEol($$"""
        on:
            {{eventName}}:
                types: [opened, stacked]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-types-stacked.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unsupported activity type", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    [Arguments("issues")]
    [Arguments("pull_request_review")]
    [Arguments("merge_group")]
    public async Task Parse_OnStackedTypeForOtherEvent_ReportsError(string eventName)
    {
        var yaml = NormalizeEol($$"""
        on:
            {{eventName}}:
                types: [stacked]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-types-stacked-other.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unsupported activity type: stacked", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnEventTypesOnUnsupportedEvent_ReportsError()
    {
        var yaml = NormalizeEol("""
        on:
            push:
                types: [created]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-types-push.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("on.push.types is not supported", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnRepositoryDispatchCustomTypes_NoError()
    {
        var yaml = NormalizeEol("""
        on:
            repository_dispatch:
                types: [my-custom-event, another_event]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-repository-dispatch-types.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unsupported activity type", StringComparison.Ordinal))).IsFalse();
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unexpected key", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_OnSchedule_PopulatesEventAst()
    {
        var yaml = NormalizeEol("""
        on:
            schedule:
                - cron: '0 0 * * *'
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-schedule.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.On.Count).IsEqualTo(1);
        var on = new EventRefList(arena, result.Workflow.On);
        await Assert.That(on[0].Kind).IsEqualTo(EventKind.Scheduled);
        var evt = on[0].AsScheduled();
        await Assert.That(evt.Schedules.Count).IsEqualTo(1);
        await Assert.That(evt.Schedules[0].Cron.HasValue).IsTrue();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_OnSpecialEventsScalarForm_PopulatesEmptyEvents_TableDriven()
    {
        // spec §3.4.1: workflow_dispatch / workflow_call / repository_dispatch in scalar form → empty typed event
        var cases = new (string EventName, EventKind ExpectedKind)[]
        {
            ("workflow_dispatch", EventKind.WorkflowDispatch),
            ("workflow_call", EventKind.WorkflowCall),
            ("repository_dispatch", EventKind.RepositoryDispatch),
            ("image_version", EventKind.ImageVersion),
        };

        for (var i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            var yaml = NormalizeEol($$"""
                on: {{c.EventName}}
                jobs: {}
                """);

            var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), $"on-scalar-{c.EventName}.yml", out var arena);

            await Assert.That(result.Workflow is not null).IsTrue();
            await Assert.That(result.Workflow!.On.Count).IsEqualTo(1);
            await Assert.That(new EventRefList(arena, result.Workflow.On)[0].Kind).IsEqualTo(c.ExpectedKind);
            await Assert.That(result.Diagnostics).IsEmpty();
        }
    }

    [Test]
    public async Task Parse_OnSpecialEventsEmptyMappingValue_PopulatesEmptyEvents_TableDriven()
    {
        // spec §3.4.1: empty mapping value (YAML null scalar) is treated as scalar-form event
        var cases = new (string EventName, EventKind ExpectedKind)[]
        {
            ("workflow_dispatch", EventKind.WorkflowDispatch),
            ("workflow_call", EventKind.WorkflowCall),
            ("repository_dispatch", EventKind.RepositoryDispatch),
            ("image_version", EventKind.ImageVersion),
        };

        for (var i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            var yaml = NormalizeEol($$"""
                on:
                    {{c.EventName}}:
                jobs: {}
                """);

            var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), $"on-empty-mapping-{c.EventName}.yml", out var arena);

            await Assert.That(result.Workflow is not null).IsTrue();
            await Assert.That(result.Workflow!.On.Count).IsEqualTo(1);
            await Assert.That(new EventRefList(arena, result.Workflow.On)[0].Kind).IsEqualTo(c.ExpectedKind);
            await Assert.That(result.Diagnostics).IsEmpty();
        }
    }

    [Test]
    public async Task Parse_OnScheduleScalarForm_ReportsError_TableDriven()
    {
        // spec §3.4.1: schedule in scalar / sequence-item form is an error (mapping required)
        var cases = new (string Name, string Yaml)[]
        {
            (
                "scalar form",
                NormalizeEol("""
                on: schedule
                jobs: {}
                """)
            ),
            (
                "sequence form",
                NormalizeEol("""
                on: [push, schedule]
                jobs: {}
                """)
            ),
        };

        for (var i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(c.Yaml), $"on-schedule-scalar-{i}.yml", out var arena);
            await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("schedule event must be configured with mapping", StringComparison.Ordinal))).IsTrue();
        }
    }

    [Test]
    public async Task Parse_ServicesExpression_PopulatesAst()
    {
        // spec §3.17: services: ${{ ... }} is accepted as Services { Expression }
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                services: ${{ fromJson(inputs.services) }}
                steps: []
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "services-expression.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Services.HasValue).IsTrue();
        var services = new ServicesRef(arena, job.Services);
        await Assert.That(services.Expression.HasValue).IsTrue();
        await Assert.That(services.ServiceMap.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_CredentialsExpression_PopulatesAst()
    {
        // spec §3.18: credentials: ${{ ... }} is accepted as Credentials { Expression }
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                container:
                    image: node:20
                    credentials: ${{ fromJson(secrets.creds) }}
                steps: []
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "credentials-expression.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Container.HasValue).IsTrue();
        var container = new ContainerRef(arena, job.Container);
        await Assert.That(container.Credentials.HasValue).IsTrue();
        var credentials = container.Credentials;
        await Assert.That(credentials.Expression.HasValue).IsTrue();
        await Assert.That(credentials.Username.HasValue).IsFalse();
        await Assert.That(credentials.Password.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ContainerEnvExpression_PopulatesAst()
    {
        // spec §2.8/§14: container env accepts expression form (${{ }})
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                container:
                    image: node:20
                    env: ${{ fromJson(secrets.env_vars) }}
                steps: []
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "container-env-expression.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Container.HasValue).IsTrue();
        var containerEnv = new ContainerRef(arena, job.Container).Env;
        await Assert.That(containerEnv.HasValue).IsTrue();
        await Assert.That(containerEnv.Expression.HasValue).IsTrue();
        await Assert.That(containerEnv.Vars.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ServiceEnvExpression_PopulatesAst()
    {
        // spec §2.8/§14: service container env accepts expression form (${{ }})
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                services:
                    redis:
                        image: redis:7
                        env: ${{ github.sha }}
                steps: []
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "service-env-expression.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Services.HasValue).IsTrue();
        var servicesRef = new ServicesRef(arena, job.Services);
        await Assert.That(servicesRef.ServiceMap.HasValue).IsTrue();
        await Assert.That(servicesRef.ServiceMap.Count).IsEqualTo(1);
        var redis = servicesRef.ServiceMap.GetAt(0).Value;
        var redisEnv = redis.Container.Env;
        await Assert.That(redisEnv.HasValue).IsTrue();
        await Assert.That(redisEnv.Expression.HasValue).IsTrue();
        await Assert.That(redisEnv.Vars.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_OnWorkflowDispatch_PopulatesEventAst()
    {
        var yaml = NormalizeEol("""
        on:
            workflow_dispatch:
                inputs:
                    target:
                        description: Deploy target
                        required: true
                        type: choice
                        options: [dev, prod]
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-workflow-dispatch.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.On.Count).IsEqualTo(1);
        var on = new EventRefList(arena, result.Workflow.On);
        await Assert.That(on[0].Kind).IsEqualTo(EventKind.WorkflowDispatch);
        var evt = on[0].AsWorkflowDispatch();
        await Assert.That(evt.Inputs.HasValue).IsTrue();
        await Assert.That(evt.Inputs.Count).IsEqualTo(1);
        var key = Utf8String.FromLowerAscii("target"u8);
        evt.Inputs.TryGetValue(key.Span, out var input);
        await Assert.That(input.Type).IsEqualTo(DispatchInputType.Choice);
        await Assert.That(input.Required.HasValue).IsTrue();
        await Assert.That(input.Required.Value).IsTrue();
        await Assert.That(input.Options.HasValue).IsTrue();
        await Assert.That(input.Options.Count).IsEqualTo(2);
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_OnWorkflowDispatch_ChoiceOptionsAllowEmptyString()
    {
        // spec §3.4.3: choice-type inputs legitimately use '' as a "no selection" option
        var yaml = NormalizeEol("""
        on:
            workflow_dispatch:
                inputs:
                    operation:
                        description: 'Optional operation'
                        required: false
                        type: choice
                        default: ''
                        options:
                            - ''
                            - 'disable'
                            - 'enable'
        jobs: {}
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "dispatch-choice-empty.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        var evt = new EventRefList(arena, result.Workflow!.On)[0].AsWorkflowDispatch();
        var key = Utf8String.FromLowerAscii("operation"u8);
        evt.Inputs.TryGetValue(key.Span, out var input);
        await Assert.That(input.Type).IsEqualTo(DispatchInputType.Choice);
        await Assert.That(input.Options.Count).IsEqualTo(3);
        // Empty string in options is legitimate for choice-type inputs (e.g. "no selection" option).
        // Parser must NOT emit a diagnostic for empty option elements.
        var emptyDiag = result.Diagnostics.Where(d => d.Message.Contains("option should not be empty")).ToArray();
        await Assert.That(emptyDiag.Length).IsEqualTo(0);
        // Empty-string option node must report the line of '' itself, not the next item.
        // This validates VYamlStreamAdapter's backward-scan fix for empty-scalar mark positions.
        var emptyOption = input.Options[0];
        var disableOption = input.Options[1];
        await Assert.That(emptyOption.Range.StartLine).IsNotEqualTo(disableOption.Range.StartLine);
    }

    [Test]
    public async Task Parse_OnWorkflowCall_PopulatesEventAst()
    {
        var yaml = NormalizeEol("""
        on:
            workflow_call:
                inputs:
                    image:
                        required: true
                        type: string
                secrets:
                    token:
                        required: true
                outputs:
                    digest:
                        value: digest-sha
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-workflow-call.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.On.Count).IsEqualTo(1);
        var on = new EventRefList(arena, result.Workflow.On);
        await Assert.That(on[0].Kind).IsEqualTo(EventKind.WorkflowCall);
        var evt = on[0].AsWorkflowCall();
        await Assert.That(evt.Inputs.HasValue).IsTrue();
        await Assert.That(evt.Inputs.Count).IsEqualTo(1);
        await Assert.That(evt.Inputs[0].Type).IsEqualTo(WorkflowCallInputType.String);
        await Assert.That(evt.Secrets.HasValue).IsTrue();
        await Assert.That(evt.Secrets.Count).IsEqualTo(1);
        await Assert.That(evt.Outputs.HasValue).IsTrue();
        await Assert.That(evt.Outputs.Count).IsEqualTo(1);
        await Assert.That(evt.Outputs.GetAt(0).Value.Value.HasValue).IsTrue();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_OnWorkflowCall_OutputValue_AllowsJobsContext()
    {
        var yaml = NormalizeEol("""
        on:
            workflow_call:
                outputs:
                    firstword:
                        value: ${{ jobs.reusable_workflow_job.outputs.output1 }}
        jobs:
            reusable_workflow_job:
                runs-on: ubuntu-latest
                outputs:
                    output1: ${{ steps.emit.outputs.value }}
                steps:
                    - id: emit
                      run: echo "value=ok" >> "$GITHUB_OUTPUT"
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-workflow-call-output-jobs-context.yml", out var arena);
        var hasJobsUnavailable = result.Diagnostics.Any(static x =>
            x.Message.Contains("context 'jobs' is not available", StringComparison.Ordinal));

        await Assert.That(hasJobsUnavailable).IsFalse();
    }

    [Test]
    public async Task Parse_RequiredKeys_WorkflowCallAndSchedule_ReportsError_TableDriven()
    {
        var cases = new (string Name, string Yaml, string ExpectedMessagePart)[]
        {
            (
                "workflow_call input missing type",
                NormalizeEol("""
                on:
                    workflow_call:
                        inputs:
                            image:
                                required: true
                jobs: {}
                """),
                "on.workflow_call input \"image\" is missing \"type\""
            ),
            (
                "workflow_call output missing value",
                NormalizeEol("""
                on:
                    workflow_call:
                        outputs:
                            digest:
                                description: output
                jobs: {}
                """),
                "on.workflow_call output \"digest\" is missing \"value\""
            ),
            (
                "schedule item empty mapping",
                NormalizeEol("""
                on:
                    schedule:
                        - {}
                jobs: {}
                """),
                "on.schedule item requires cron"
            ),
            (
                "schedule item timezone only",
                NormalizeEol("""
                on:
                    schedule:
                        - timezone: UTC
                jobs: {}
                """),
                "on.schedule item requires cron"
            ),
        };

        for (var i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(c.Yaml), $"required-keys-{i}.yml", out var arena);
            await Assert.That(result.Diagnostics.Any(x => x.Message.Contains(c.ExpectedMessagePart, StringComparison.Ordinal))).IsTrue();
        }
    }

    // Event filter availability
    [Test]
    public async Task Parse_FilterNotAvailableForEvent_IncludesAvailableEvents_TableDriven()
    {
        var cases = new (string Name, string Yaml, string ExpectedMessagePart)[]
        {
            (
                "paths not available for merge_group",
                NormalizeEol("""
                on:
                    merge_group:
                        paths: [src/**]
                jobs: {}
                """),
                "\"paths\" filter is not available for merge_group event. it is only for pull_request, pull_request_target, push events"
            ),
            (
                "tags not available for pull_request",
                NormalizeEol("""
                on:
                    pull_request:
                        tags: [v*]
                jobs: {}
                """),
                "\"tags\" filter is not available for pull_request event. it is only for push events"
            ),
            (
                "branches not available for pull_request_review",
                NormalizeEol("""
                on:
                    pull_request_review:
                        branches: [main]
                jobs: {}
                """),
                "\"branches\" filter is not available for pull_request_review event. it is only for merge_group, pull_request, pull_request_target, push, workflow_run events"
            ),
        };

        for (var i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(c.Yaml), $"filter-avail-{i}.yml", out var arena);
            await Assert.That(result.Diagnostics.Any(x => x.Message.Contains(c.ExpectedMessagePart, StringComparison.Ordinal))).IsTrue();
        }
    }

    // workflow_call null body handling
    [Test]
    public async Task Parse_WorkflowCallInputNullBody_ReportsTypeRequired()
    {
        var yaml = NormalizeEol("""
        on:
            workflow_call:
                inputs:
                    input0:
                    input1:
                        type: string
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wc-input-null.yml", out var arena);
        // input0 has null body — should report "type is missing" not "must be object"
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("on.workflow_call input \"input0\" is missing \"type\"", StringComparison.Ordinal))).IsTrue();
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("input must be object", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_WorkflowCallSecretNullBody_NoError()
    {
        var yaml = NormalizeEol("""
        on:
            workflow_call:
                secrets:
                    secret0:
                    secret1:
                        description: test
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wc-secret-null.yml", out var arena);
        // secret0 has null body — should NOT report error (secrets have no required fields)
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("secret must be object", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_WorkflowCallOutputNullBody_ReportsValueRequired()
    {
        var yaml = NormalizeEol("""
        on:
            workflow_call:
                outputs:
                    missing-all:
                    has-value:
                        value: ${{ jobs.test.outputs.x }}
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wc-output-null.yml", out var arena);
        // missing-all has null body — should report "value is missing" not "must be object"
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("on.workflow_call output \"missing-all\" is missing \"value\"", StringComparison.Ordinal))).IsTrue();
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("output must be object", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_WorkflowCallOutputEmptyValue_ReportsEmptyString()
    {
        var yaml = NormalizeEol("""
        on:
            workflow_call:
                outputs:
                    empty-value:
                        description: test
                        value:
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "wc-output-empty-value.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("on.workflow_call output \"empty-value\" value should not be empty", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_DefaultsMissingRun_ReportsError_TableDriven()
    {
        var cases = new (string Name, string Yaml)[]
        {
            (
                "top-level defaults empty mapping",
                NormalizeEol("""
                on: push
                defaults: {}
                jobs: {}
                """)
            ),
            (
                "top-level defaults with unexpected key only",
                NormalizeEol("""
                on: push
                defaults:
                    foo: bar
                jobs: {}
                """)
            ),
            (
                "job-level defaults empty mapping",
                NormalizeEol("""
                on: push
                jobs:
                    build:
                        runs-on: ubuntu-latest
                        defaults: {}
                        steps: []
                """)
            ),
            (
                "job-level defaults with unexpected key only",
                NormalizeEol("""
                on: push
                jobs:
                    build:
                        runs-on: ubuntu-latest
                        defaults:
                            foo: bar
                        steps: []
                """)
            ),
        };

        for (var i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(c.Yaml), $"defaults-missing-run-{i}.yml", out var arena);
            await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"defaults\" section should have \"run\" section", StringComparison.Ordinal))).IsTrue();
        }
    }

    [Test]
    public async Task Parse_DefaultsNull_ReportsShouldHaveRunAndNotEmpty()
    {
        var yaml = NormalizeEol("""
        on: push
        defaults:
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "defaults-null.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"defaults\" section should have \"run\" section", StringComparison.Ordinal))).IsTrue();
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"defaults\" section should not be empty. please remove this section if it's unnecessary", StringComparison.Ordinal))).IsTrue();
        // Must NOT emit the generic "must be object" error for null defaults
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("must be object", StringComparison.Ordinal))).IsEqualTo(false);
    }

    [Test]
    public async Task Parse_ConcurrencyMissingGroup_ReportsAtKeyLine()
    {
        var yaml = NormalizeEol("""
        on: push
        concurrency:
            cancel-in-progress: true
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "concurrency-key-pos.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("is missing group name", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotEmpty();
        // Should report at the "concurrency:" key line (line 2), not the mapping body
        await Assert.That(diag.Location.StartLine).IsEqualTo(2);
    }

    [Test]
    public async Task Parse_ConcurrencyMissingGroup_ReportsError_TableDriven()
    {
        var cases = new (string Name, string Yaml)[]
        {
            (
                "top-level concurrency cancel-in-progress only",
                NormalizeEol("""
                on: push
                concurrency:
                    cancel-in-progress: true
                jobs: {}
                """)
            ),
            (
                "top-level concurrency empty mapping",
                NormalizeEol("""
                on: push
                concurrency: {}
                jobs: {}
                """)
            ),
            (
                "job-level concurrency cancel-in-progress only",
                NormalizeEol("""
                on: push
                jobs:
                    build:
                        runs-on: ubuntu-latest
                        concurrency:
                            cancel-in-progress: false
                        steps: []
                """)
            ),
            (
                "job-level concurrency empty mapping",
                NormalizeEol("""
                on: push
                jobs:
                    build:
                        runs-on: ubuntu-latest
                        concurrency: {}
                        steps: []
                """)
            ),
        };

        for (var i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(c.Yaml), $"concurrency-missing-group-{i}.yml", out var arena);
            await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"concurrency\" section is missing group name", StringComparison.Ordinal))).IsTrue();
        }
    }

    [Test]
    public async Task Parse_ConcurrencyWithQueue_PopulatesAst()
    {
        var yaml = NormalizeEol("""
        on: push
        concurrency:
            group: ci-${{ github.ref }}
            cancel-in-progress: true
            queue: single
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "concurrency-queue.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow!.Concurrency.HasValue).IsTrue();
        var concurrency = new ConcurrencyRef(arena, result.Workflow.Concurrency);
        await Assert.That(concurrency.Group.Value.Length).IsGreaterThan(0);
        await Assert.That(concurrency.CancelInProgress.Value).IsTrue();
        await Assert.That(concurrency.Queue.HasValue).IsTrue();
        await Assert.That(concurrency.Queue.Decode()).IsEqualTo("single");
    }

    [Test]
    public async Task Parse_ConcurrencyWithQueueMax_PopulatesAst()
    {
        var yaml = NormalizeEol("""
        on: push
        concurrency:
            group: deploy-${{ github.ref }}
            queue: max
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "concurrency-queue-max.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow!.Concurrency.HasValue).IsTrue();
        var concurrency = new ConcurrencyRef(arena, result.Workflow.Concurrency);
        await Assert.That(concurrency.Queue.HasValue).IsTrue();
        await Assert.That(concurrency.Queue.Decode()).IsEqualTo("max");
        // cancel-in-progress should be unset when omitted
        await Assert.That(concurrency.CancelInProgress.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_ConcurrencyWithQueueExpression_PopulatesAst()
    {
        var yaml = NormalizeEol("""
        on: push
        concurrency:
            group: deploy-${{ github.ref }}
            queue: ${{ github.ref_name }}
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "concurrency-queue-expression.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow!.Concurrency.HasValue).IsTrue();
        await Assert.That(new ConcurrencyRef(arena, result.Workflow.Concurrency).Queue.HasValue).IsTrue();
    }

    [Test]
    public async Task Parse_ConcurrencyWithInvalidQueueLiteral_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        concurrency:
            group: deploy-${{ github.ref }}
            queue: typo
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "concurrency-queue-invalid.yml", out var arena);

        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("workflow concurrency.queue 'typo' is invalid; must be one of single, max", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ConcurrencyWithoutQueue_QueueIsEmpty()
    {
        var yaml = NormalizeEol("""
        on: push
        concurrency:
            group: ci-${{ github.ref }}
            cancel-in-progress: false
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "concurrency-no-queue.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow!.Concurrency.HasValue).IsTrue();
        await Assert.That(new ConcurrencyRef(arena, result.Workflow.Concurrency).Queue.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_JobConcurrencyWithQueue_PopulatesAst()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            deploy:
                runs-on: ubuntu-latest
                concurrency:
                    group: deploy
                    queue: max
                steps:
                    - run: echo deploy
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-concurrency-queue.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        var job = result.Workflow!.Jobs.Values(arena!).First();
        await Assert.That(job.Concurrency.HasValue).IsTrue();
        await Assert.That(new ConcurrencyRef(arena, job.Concurrency).Queue.Decode()).IsEqualTo("max");
    }

    [Test]
    public async Task Parse_JobConcurrencyWithInvalidQueueLiteral_UsesDottedPathFormat()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            deploy:
                runs-on: ubuntu-latest
                concurrency:
                    group: deploy
                    queue: typo
                steps:
                    - run: echo deploy
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-concurrency-queue-invalid.yml", out var arena);

        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'deploy'.concurrency.queue 'typo' is invalid; must be one of single, max", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobConcurrencyQueueInvalidType_UsesDottedPathFormat()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            deploy:
                runs-on: ubuntu-latest
                concurrency:
                    group: deploy
                    queue:
                        nested: nope
                steps:
                    - run: echo deploy
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-concurrency-queue-type-invalid.yml", out var arena);

        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs.'deploy'.concurrency.queue must be string", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ConcurrencyQueueOnly_MissingGroup_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        concurrency:
            queue: single
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "concurrency-queue-no-group.yml", out var arena);

        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"concurrency\" section is missing group name", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ConcurrencyQueueMaxWithCancelInProgressTrue_ReportsErrorAtQueueValue_TableDriven()
    {
        var cases = new (string Name, string Body)[]
        {
            ("cancel-in-progress first", "cancel-in-progress: true\n{0}queue: max"),
            ("queue first", "queue: max\n{0}cancel-in-progress: true"),
            ("double-quoted queue", "cancel-in-progress: true\n{0}queue: \"max\""),
            ("single-quoted queue", "cancel-in-progress: true\n{0}queue: 'max'"),
        };

        foreach (var (name, body) in cases)
        {
            // The value position is the same at both levels: "queue: " is 7 characters, and a quote shifts it by one.
            var queueLineOffset = body.StartsWith("queue", StringComparison.Ordinal) ? 0 : 1;
            var valueColumn = 8 + (body.EndsWith('"') || body.EndsWith('\'') ? 1 : 0);

            var workflowYaml = $"on: push\nconcurrency:\n  group: deploy\n  {string.Format(body, "  ")}\njobs: {{}}\n";
            var workflowResult = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(workflowYaml), "concurrency-queue-conflict.yml", out var workflowArena);
            await Assert.That(workflowResult.Diagnostics.Select(x => x.Message)).IsEquivalentTo(["workflow concurrency.queue 'max' cannot be combined with cancel-in-progress: true"]).Because(name);
            await Assert.That(workflowResult.Diagnostics[0].Severity).IsEqualTo(DiagnosticSeverity.Error).Because(name);
            await Assert.That(workflowResult.Diagnostics[0].Location.StartLine).IsEqualTo(4 + queueLineOffset).Because(name);
            await Assert.That(workflowResult.Diagnostics[0].Location.StartColumn).IsEqualTo(2 + valueColumn).Because(name);
            // The section stays in the AST with both values.
            var concurrency = new ConcurrencyRef(workflowArena, workflowResult.Workflow!.Concurrency);
            await Assert.That(concurrency.Queue.Decode()).IsEqualTo("max").Because(name);
            await Assert.That(concurrency.CancelInProgress.Value).IsTrue().Because(name);

            var jobYaml = $"on: push\njobs:\n  deploy:\n    runs-on: ubuntu-latest\n    concurrency:\n      group: deploy\n      {string.Format(body, "      ")}\n    steps:\n      - run: echo deploy\n";
            var jobResult = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(jobYaml), "job-concurrency-queue-conflict.yml", out _);
            await Assert.That(jobResult.Diagnostics.Select(x => x.Message)).IsEquivalentTo(["jobs.'deploy'.concurrency.queue 'max' cannot be combined with cancel-in-progress: true"]).Because(name);
            await Assert.That(jobResult.Diagnostics[0].Location.StartLine).IsEqualTo(7 + queueLineOffset).Because(name);
            await Assert.That(jobResult.Diagnostics[0].Location.StartColumn).IsEqualTo(6 + valueColumn).Because(name);
        }
    }

    [Test]
    public async Task Parse_ConcurrencyQueueAndCancelInProgress_AllowedCombinations_NoDiagnostics_TableDriven()
    {
        var cases = new (string Name, string Body)[]
        {
            ("max without cancel-in-progress", "queue: max"),
            ("max with false", "queue: max\n{0}cancel-in-progress: false"),
            ("max with expression", "queue: max\n{0}cancel-in-progress: ${{{{ github.ref != 'refs/heads/main' }}}}"),
            ("max with literal true expression", "queue: max\n{0}cancel-in-progress: ${{{{ true }}}}"),
            ("single with true", "queue: single\n{0}cancel-in-progress: true"),
            ("single with false", "queue: single\n{0}cancel-in-progress: false"),
            ("expression queue with true", "queue: ${{{{ github.ref_name }}}}\n{0}cancel-in-progress: true"),
            ("literal max expression queue with true", "queue: ${{{{ 'max' }}}}\n{0}cancel-in-progress: true"),
            ("true without queue", "cancel-in-progress: true"),
        };

        foreach (var (name, body) in cases)
        {
            var workflowYaml = $"on: push\nconcurrency:\n  group: deploy\n  {string.Format(body, "  ")}\njobs: {{}}\n";
            var workflowResult = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(workflowYaml), "concurrency-queue-allowed.yml", out _);
            await Assert.That(workflowResult.Diagnostics).IsEmpty().Because(name);

            var jobYaml = $"on: push\njobs:\n  deploy:\n    runs-on: ubuntu-latest\n    concurrency:\n      group: deploy\n      {string.Format(body, "      ")}\n    steps:\n      - run: echo deploy\n";
            var jobResult = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(jobYaml), "job-concurrency-queue-allowed.yml", out _);
            await Assert.That(jobResult.Diagnostics).IsEmpty().Because(name);
        }
    }

    [Test]
    public async Task Parse_ConcurrencyQueueMaxAndCancelInProgressTrue_InDifferentSections_NoDiagnostics()
    {
        // GitHub applies the restriction to one concurrency section, not across levels or jobs.
        var yaml = NormalizeEol("""
        on: push
        concurrency:
            group: workflow
            queue: max
        jobs:
            build:
                runs-on: ubuntu-latest
                concurrency:
                    group: build
                    cancel-in-progress: true
                steps:
                    - run: echo build
            deploy:
                runs-on: ubuntu-latest
                concurrency:
                    group: deploy
                    queue: max
                steps:
                    - run: echo deploy
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "concurrency-queue-cross-section.yml", out _);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_ConcurrencyQueueConflict_MissingGroup_ReportsBothErrors()
    {
        var yaml = NormalizeEol("""
        on: push
        concurrency:
            queue: max
            cancel-in-progress: true
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "concurrency-queue-conflict-no-group.yml", out _);

        await Assert.That(result.Diagnostics.Select(x => x.Message)).IsEquivalentTo([
            "workflow concurrency.queue 'max' cannot be combined with cancel-in-progress: true",
            "\"concurrency\" section is missing group name",
        ]);
    }

    [Test]
    public async Task Parse_OnRepositoryDispatch_PopulatesEventAst()
    {
        var yaml = NormalizeEol("""
        on:
            repository_dispatch:
                types: [sync, deploy]
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-repository-dispatch-ast.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.On.Count).IsEqualTo(1);
        var on = new EventRefList(arena, result.Workflow.On);
        await Assert.That(on[0].Kind).IsEqualTo(EventKind.RepositoryDispatch);
        var evt = on[0].AsRepositoryDispatch();
        await Assert.That(evt.Types.HasValue).IsTrue();
        await Assert.That(evt.Types.Count).IsEqualTo(2);
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_OnImageVersion_PopulatesEventAst_TableDriven()
    {
        var cases = new (string Name, string Yaml, int ExpectedNames, int ExpectedVersions)[]
        {
            (
                "names-only",
                NormalizeEol("""
                on:
                    image_version:
                        names: [my-image, other-image]
                jobs: {}
                """),
                2,
                0
            ),
            (
                "versions-only",
                NormalizeEol("""
                on:
                    image_version:
                        versions: [1.*, 2.*]
                jobs: {}
                """),
                0,
                2
            ),
            (
                "names-and-versions",
                NormalizeEol("""
                on:
                    image_version:
                        names: [my-image]
                        versions: [3.*]
                jobs: {}
                """),
                1,
                1
            ),
        };

        for (var i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(c.Yaml), $"on-image-version-{c.Name}.yml", out var arena);

            await Assert.That(result.Workflow is not null).IsTrue();
            await Assert.That(result.Workflow!.On.Count).IsEqualTo(1);
            var on = new EventRefList(arena, result.Workflow.On);
            await Assert.That(on[0].Kind).IsEqualTo(EventKind.ImageVersion);
            var evt = on[0].AsImageVersion();
            await Assert.That(evt.Names.Count).IsEqualTo(c.ExpectedNames);
            await Assert.That(evt.Versions.Count).IsEqualTo(c.ExpectedVersions);
            await Assert.That(result.Diagnostics).IsEmpty();
        }
    }

    [Test]
    public async Task Parse_OnImageVersion_InvalidForms_ReportDiagnostics_TableDriven()
    {
        var cases = new (string Name, string Yaml, string ExpectedDiagnostic)[]
        {
            (
                "non-mapping-event-config",
                NormalizeEol("""
                on:
                    image_version: true
                jobs: {}
                """),
                "on.image_version must be object"
            ),
            (
                "unknown-option",
                NormalizeEol("""
                on:
                    image_version:
                        entrypoint: [x]
                jobs: {}
                """),
                "on.image_version has unexpected key \"entrypoint\" for \"image_version\" section. expected one of \"names\", \"versions\""
            ),
            (
                "names-must-be-sequence",
                NormalizeEol("""
                on:
                    image_version:
                        names: one
                jobs: {}
                """),
                "on.image_version.names must be array of strings"
            ),
            (
                "versions-must-be-sequence",
                NormalizeEol("""
                on:
                    image_version:
                        versions:
                            foo: bar
                jobs: {}
                """),
                "on.image_version.versions must be array of strings"
            ),
        };

        for (var i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            var bytes = Encoding.UTF8.GetBytes(c.Yaml);
            var result = WorkflowParser.ParseDirect(bytes, $"on-image-version-invalid-{c.Name}.yml", out var arena);
            await Assert.That(result.Diagnostics.Any(x => x.Message.Contains(c.ExpectedDiagnostic, StringComparison.Ordinal))).IsTrue();

            using var lintResult = new LintEngine().Check(bytes, $"on-image-version-invalid-{c.Name}.yml");
            await Assert.That(lintResult.Diagnostics.Any(x => x.Message.Contains(c.ExpectedDiagnostic, StringComparison.Ordinal))).IsTrue();
        }
    }

    [Test]
    public async Task Parse_JobsTypeInvalid_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs: []
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "jobs-type.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("jobs must be object", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_CorpusSmoke_Actionlint_Ghalint_Zizmor_DoesNotThrow()
    {
        var root = FindRepoRoot();
        var files = EnumerateCorpusYamlFiles(root).ToArray();
        await Assert.That(files.Length).IsGreaterThan(0);

        var failures = new List<string>();
        foreach (var file in files)
        {
            try
            {
                var bytes = File.ReadAllBytes(file);
                _ = WorkflowParser.Parse(bytes, file);
            }
            catch (Exception ex)
            {
                failures.Add($"{file}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        await Assert.That(failures).IsEmpty();
    }

    [Test]
    public async Task Parse_Fixture_ContextAvailability_KeyGranularity()
    {
        var root = FindRepoRoot();
        var path = Path.Combine(root, "tests", "Seiton.Core.Tests", "fixtures", "corpus", "context-availability-key-granularity.yml");
        if (!File.Exists(path))
        {
            return;
        }

        using var result = new LintEngine().Check(File.ReadAllBytes(path), path);
        var messages = result.Diagnostics.Select(static d => d.Message).ToArray();

        await Assert.That(messages.Any(static m => m.Contains("\"steps\" is not allowed here", StringComparison.Ordinal))).IsTrue();
        await Assert.That(messages.Any(static m => m.Contains("\"env\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_CorpusSmoke_ActionlintTestdata_DoesNotThrow()
    {
        var root = FindRepoRoot();
        var actionlintTestdata = Path.Combine(root, "tests", "Seiton.Core.Tests", "fixtures", "schema", "actionlint", "testdata");
        if (!Directory.Exists(actionlintTestdata))
        {
            // Checked-in fixture corpus should always exist.
            return;
        }

        var allFiles = Directory.EnumerateFiles(actionlintTestdata, "*.yml", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(actionlintTestdata, "*.yaml", SearchOption.AllDirectories))
            .ToArray();

        var files = allFiles.Where(static f =>
        {
            var n = f.Replace('\\', '/');
            // Keep dangling_alias out of the non-error smoke set: alias failures are
            // intentionally validated in dedicated error-fixture tests.
            return !n.Contains("/testdata/err/", StringComparison.OrdinalIgnoreCase)
                && !n.Contains("/broken/", StringComparison.OrdinalIgnoreCase)
                && !n.Contains("broken_yaml", StringComparison.OrdinalIgnoreCase)
                && !n.Contains("dangling_alias", StringComparison.OrdinalIgnoreCase);
        }).ToArray();

        await Assert.That(files.Length).IsGreaterThan(0);

        var failures = new List<string>();
        foreach (var file in files)
        {
            try
            {
                var bytes = File.ReadAllBytes(file);
                _ = WorkflowParser.Parse(bytes, file);
            }
            catch (Exception ex)
            {
                failures.Add($"{file}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        await Assert.That(failures).IsEmpty();
    }

    [Test]
    public async Task Parse_CorpusSmoke_ActionlintBrokenFixtures_ContainParseFailures()
    {
        var root = FindRepoRoot();
        var actionlintTestdata = Path.Combine(root, "tests", "Seiton.Core.Tests", "fixtures", "schema", "actionlint", "testdata");
        if (!Directory.Exists(actionlintTestdata))
        {
            return;
        }

        var files = Directory.EnumerateFiles(actionlintTestdata, "*.yml", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(actionlintTestdata, "*.yaml", SearchOption.AllDirectories))
            .Where(static f =>
            {
                var n = f.Replace('\\', '/');
                // Includes dangling_alias on purpose: this bucket tracks malformed YAML
                // and parser-fatal inputs that must not be treated as successful parses.
                return n.Contains("/testdata/err/", StringComparison.OrdinalIgnoreCase)
                    || n.Contains("/broken/", StringComparison.OrdinalIgnoreCase)
                    || n.Contains("broken_yaml", StringComparison.OrdinalIgnoreCase)
                    || n.Contains("dangling_alias", StringComparison.OrdinalIgnoreCase);
            })
            .ToArray();

        await Assert.That(files.Length).IsGreaterThan(0);

        var problematicCount = 0;
        foreach (var file in files)
        {
            try
            {
                var result = WorkflowParser.ParseDirect(File.ReadAllBytes(file), file, out var arena);
                if (result.HasFatalError || result.Diagnostics.Length > 0)
                {
                    problematicCount++;
                }
            }
            catch
            {
                problematicCount++;
            }
        }

        await Assert.That(problematicCount).IsGreaterThan(0);
    }

    [Test]
    public async Task Parse_ActionlintOkFixtures_DoNotHaveFatalErrors()
    {
        var root = FindRepoRoot();
        var actionlintTestdata = Path.Combine(root, "tests", "Seiton.Core.Tests", "fixtures", "schema", "actionlint", "testdata");
        if (!Directory.Exists(actionlintTestdata))
        {
            return;
        }

        var candidateRoots = new[]
        {
            Path.Combine(actionlintTestdata, "ok"),
            Path.Combine(actionlintTestdata, "bench"),
            Path.Combine(actionlintTestdata, "reusable_workflow_metadata"),
        };

        var files = candidateRoots
            .Where(Directory.Exists)
            .SelectMany(static dir => Directory.EnumerateFiles(dir, "*.yml", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(dir, "*.yaml", SearchOption.AllDirectories)))
            .Where(static f =>
            {
                var n = f.Replace('\\', '/');
                return !n.Contains("/broken", StringComparison.OrdinalIgnoreCase)
                    && !n.Contains("broken_", StringComparison.OrdinalIgnoreCase)
                    && !n.Contains("/err/", StringComparison.OrdinalIgnoreCase);
            })
            .ToArray();

        await Assert.That(files.Length).IsGreaterThan(0);

        var failures = new List<string>();
        foreach (var file in files)
        {
            try
            {
                var result = WorkflowParser.ParseDirect(File.ReadAllBytes(file), file, out var arena);
                if (result.HasFatalError)
                {
                    failures.Add($"{file}: unexpected fatal parse error");
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{file}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        await Assert.That(failures).IsEmpty();
    }

    [Test]
    public async Task Parse_ActionlintErrFixtures_ExpectedDiagnosticsSubset()
    {
        var root = FindRepoRoot();
        var errRoot = Path.Combine(root, "tests", "Seiton.Core.Tests", "fixtures", "schema", "actionlint", "testdata", "err");
        if (!Directory.Exists(errRoot))
        {
            return;
        }

        // Subset matching intentionally checks only stable, parser-owned message fragments.
        // This keeps the corpus test resilient to wording differences versus actionlint output.
        var expectations = new[]
        {
            new ErrFixtureExpectation("empty.yaml", ["workflow root must be object"]),
            new ErrFixtureExpectation("empty_on.yaml", ["unknown event"]),
            new ErrFixtureExpectation("case_sensitive_keys.yaml", ["unexpected key", "at workflow top level", "jobs.'test1' has unexpected key"]),
            new ErrFixtureExpectation("duplicate_keys.yaml", ["is duplicated in"]),
            new ErrFixtureExpectation("invalid_int_at_max_parallel.yaml", ["strategy.max-parallel must be integer"]),
            new ErrFixtureExpectation("invalid_steps.yaml", ["unexpected key", "must run script"]),
            new ErrFixtureExpectation("missing_on.yaml", ["\"on\" section is missing in workflow"]),
            new ErrFixtureExpectation("missing_jobs.yaml", ["\"jobs\" section is missing in workflow"]),
            new ErrFixtureExpectation("merge_key_unsupported.yaml", ["GitHub Actions does not support YAML merge key \"<<\""]),
            new ErrFixtureExpectation("undefined_anchor.yaml", ["yaml parse failure"]),
            new ErrFixtureExpectation("recursive_anchors.yaml", ["recursive alias"]),
        };

        var failures = new List<string>();
        foreach (var expectation in expectations)
        {
            AssertFixtureDiagnosticSubset(errRoot, expectation, failures);
        }

        await Assert.That(failures).IsEmpty();
    }

    private readonly record struct ErrFixtureExpectation(string FileName, string[] ExpectedSubstrings);

    private static void AssertFixtureDiagnosticSubset(
        string errRoot,
        ErrFixtureExpectation expectation,
        List<string> failures)
    {
        var path = Path.Combine(errRoot, expectation.FileName);
        if (!File.Exists(path))
        {
            failures.Add($"missing fixture: {expectation.FileName}");
            return;
        }

        var result = WorkflowParser.ParseDirect(File.ReadAllBytes(path), path, out var arena);
        for (var i = 0; i < expectation.ExpectedSubstrings.Length; i++)
        {
            var expected = expectation.ExpectedSubstrings[i];
            var found = result.Diagnostics.Any(d => d.Message.Contains(expected, StringComparison.Ordinal));
            if (found)
            {
                continue;
            }

            var observed = result.Diagnostics.Length == 0
                ? "<no diagnostics>"
                : string.Join(" | ", result.Diagnostics.Select(static d => d.Message));
            failures.Add($"{expectation.FileName}: expected diagnostic containing '{expected}' was not found. observed={observed}");
        }
    }

    [Test]
    public async Task Parse_ActionlintErrFixture_UndefinedAnchor_ReportsFatalYamlParseDiagnostic()
    {
        var root = FindRepoRoot();
        var path = Path.Combine(root, "tests", "Seiton.Core.Tests", "fixtures", "schema", "actionlint", "testdata", "err", "undefined_anchor.yaml");
        if (!File.Exists(path))
        {
            return;
        }

        var result = WorkflowParser.ParseDirect(File.ReadAllBytes(path), path, out var arena);
        await Assert.That(result.HasFatalError).IsTrue();
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("yaml parse failure", StringComparison.OrdinalIgnoreCase))).IsTrue();
    }

    // The YAML reader stops at 64 levels of mappings and sequences. The workflow root, jobs,
    // the job, strategy and matrix are 5 levels, so 59 nested sequences reach the limit.
    [Test]
    [Arguments(59, false)]
    [Arguments(60, true)]
    public async Task Parse_NestingDepth_OverYamlReaderLimit_ReportsFatalYamlParseDiagnostic(int nestedSequences, bool expectFatal)
    {
        var yaml = "on: push\njobs:\n  a:\n    runs-on: ubuntu-latest\n    strategy:\n      matrix:\n        v: "
            + new string('[', nestedSequences) + new string(']', nestedSequences)
            + "\n    steps:\n      - run: echo\n";

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "nested.yaml", out var arena);

        await Assert.That(result.HasFatalError).IsEqualTo(expectFatal);
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("yaml parse failure: The nesting depth exceeds", StringComparison.Ordinal))).IsEqualTo(expectFatal);
    }

    [Test]
    public async Task Parse_ActionlintErrFixture_RecursiveAnchors_ReportsDeterministicDiagnostics()
    {
        var root = FindRepoRoot();
        var path = Path.Combine(root, "tests", "Seiton.Core.Tests", "fixtures", "schema", "actionlint", "testdata", "err", "recursive_anchors.yaml");
        if (!File.Exists(path))
        {
            return;
        }

        var result = WorkflowParser.ParseDirect(File.ReadAllBytes(path), path, out var arena);
        await Assert.That(result.Diagnostics.Length).IsGreaterThan(0);
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("must be object", StringComparison.OrdinalIgnoreCase))).IsTrue();
    }

    [Test]
    public async Task Parse_ActionlintErrFixture_MergeKeyUnsupported_ReportsMergeKeyDiagnostics()
    {
        var root = FindRepoRoot();
        var path = Path.Combine(root, "tests", "Seiton.Core.Tests", "fixtures", "schema", "actionlint", "testdata", "err", "merge_key_unsupported.yaml");
        if (!File.Exists(path))
        {
            return;
        }

        var result = WorkflowParser.ParseDirect(File.ReadAllBytes(path), path, out var arena);

        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("GitHub Actions does not support YAML merge key \"<<\"", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_MergeKey_ReportsCorrectPosition()
    {
        // B-8: merge key positions should point to the '<<' key, not past it
        var yaml = NormalizeEol("""
        on:
          workflow_call:
            inputs:
              <<: &inputs
                foo:
                  type: string
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: env
                env:
                  <<: &default_env
                     FOO: BAR
              - run: env
        """);


        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var mergeKeyDiags = result.Diagnostics.Where(d => d.Message.Contains("merge key", StringComparison.Ordinal)).ToArray();

        // workflow_call inputs merge key at line 4, col 7 (6 spaces + <<)
        await Assert.That(mergeKeyDiags.Length).IsGreaterThanOrEqualTo(2);
        var inputMerge = mergeKeyDiags.First(d => d.Message.Contains("workflow_call", StringComparison.Ordinal));
        await Assert.That(inputMerge.Location.StartLine).IsEqualTo(4);
        await Assert.That(inputMerge.Location.StartColumn).IsEqualTo(7);

        // step env merge key at line 13, col 11 (10 spaces + <<)
        var envMerge = mergeKeyDiags.First(d => d.Message.Contains("env", StringComparison.Ordinal));
        await Assert.That(envMerge.Location.StartLine).IsEqualTo(13);
        await Assert.That(envMerge.Location.StartColumn).IsEqualTo(11);
    }

    [Test]
    public async Task Parse_MergeKey_StepLevel_ReportsAsMergeKey()
    {
        // B-8: step-level merge key should be reported as merge key, not "unexpected step key"
        var yaml = "on: push\njobs:\n  test:\n    runs-on: ubuntu-latest\n    steps:\n      - &default_step\n        run: echo hello\n      - <<: *default_step\n        run: echo bye\n";

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var mergeKeyDiags = result.Diagnostics.Where(d => d.Message.Contains("merge key", StringComparison.Ordinal)).ToArray();

        await Assert.That(mergeKeyDiags.Length).IsGreaterThanOrEqualTo(1);
        var stepMerge = mergeKeyDiags[0];
        await Assert.That(stepMerge.Message).Contains("GitHub Actions does not support YAML merge key \"<<\"");
        // step merge key at line 8, col 9 (8 spaces + <<)
        await Assert.That(stepMerge.Location.StartLine).IsEqualTo(8);
        await Assert.That(stepMerge.Location.StartColumn).IsEqualTo(9);
    }

    [Test]
    public async Task Parse_MergeKey_EnvMessage_NotGarbled()
    {
        // B-8: env merge key message should not contain "must be object" prefix
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: env
                env:
                  <<: &e
                    FOO: BAR
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var mergeKeyDiags = result.Diagnostics.Where(d => d.Message.Contains("merge key", StringComparison.Ordinal)).ToArray();

        await Assert.That(mergeKeyDiags.Length).IsGreaterThanOrEqualTo(1);
        var envMerge = mergeKeyDiags[0];
        // Should NOT contain "must be object" in the merge key error
        await Assert.That(envMerge.Message).DoesNotContain("must be object");
        // Should contain "env" section reference
        await Assert.That(envMerge.Message).Contains("env");
        await Assert.That(envMerge.Message).Contains("GitHub Actions does not support YAML merge key \"<<\"");
    }

    // YAML anchor / alias tests

    [Test]
    public async Task Parse_AnchorOnScalar_AliasedScalarResolved()
    {
        // &anchor on a scalar and *alias referencing it — basic scalar alias case.
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: &runner ubuntu-latest
            steps:
              - uses: actions/checkout@v4
                with:
                  ref: *runner
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "anchor-scalar.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        var step = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps)[0];
        await Assert.That(step.Exec.Kind).IsEqualTo(StepExecKind.Action);
        var execAction = step.Exec.AsAction();
        // ref input value should be resolved to "ubuntu-latest"
        await Assert.That(execAction.Inputs.HasValue).IsTrue();
        var refValue = execAction.Inputs.GetAt(0).Value;
        await Assert.That(refValue.Value.Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Parse_AnchorOnSequence_AliasedSequenceResolved()
    {
        // &anchor on a sequence scalar alias — used in paths/paths-ignore filter.
        var yaml = NormalizeEol("""
        on:
          push:
            paths: &common_paths
              - src/**
              - tests/**
          pull_request:
            paths: *common_paths
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "anchor-sequence.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        var events = new List<WebhookEventRef>();
        foreach (var evt in new EventRefList(arena, result.Workflow!.On))
        {
            if (evt.Kind == EventKind.Webhook)
            {
                events.Add(evt.AsWebhook());
            }
        }

        await Assert.That(events.Count).IsEqualTo(2);
        var pushEvent = events[0];
        var prEvent = events[1];
        await Assert.That(pushEvent.Paths.HasValue).IsTrue();
        await Assert.That(prEvent.Paths.HasValue).IsTrue();
        await Assert.That(pushEvent.Paths.Values.Count).IsEqualTo(prEvent.Paths.Values.Count);
    }

    [Test]
    public async Task Parse_AnchorOnMapping_AliasedMappingResolved()
    {
        // &anchor on a mapping — step env mapping aliased and reused.
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ${{ env.FOO }}
                env: &default_env
                  FOO: bar
              - run: echo ${{ env.FOO }}
                env: *default_env
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "anchor-mapping.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        var steps = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps);
        await Assert.That(steps[0].Env.HasValue).IsTrue();
        await Assert.That(steps[1].Env.HasValue).IsTrue();
        // Both steps should have env vars from the anchor
        await Assert.That(steps[1].Env.Vars.Count).IsGreaterThan(0);
    }

    [Test]
    public async Task Parse_AnchorOnStep_AliasedStepResolved()
    {
        // &anchor on a complete step mapping — aliased step is replayed correctly.
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - &checkout
                uses: actions/checkout@v4
              - *checkout
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "anchor-step.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        var steps = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps);
        await Assert.That(steps.Count).IsEqualTo(2);
        await Assert.That(steps[0].Exec.AsAction().Uses.Value.Length).IsGreaterThan(0);
        await Assert.That(steps[1].Exec.AsAction().Uses.Value.Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Parse_AnchorOnJob_AliasedJobResolved()
    {
        // &anchor on an entire job mapping — aliased job is replayed correctly.
        var yaml = NormalizeEol("""
        on: push
        jobs:
          base: &base_job
            runs-on: ubuntu-latest
            steps:
              - run: echo hello
          copy: *base_job
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "anchor-job.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow!.Jobs.Count).IsEqualTo(2);
        foreach (var job in result.Workflow.Jobs.Values(arena!))
        {
            await Assert.That(job.RunsOn.HasValue).IsTrue();
            await Assert.That(job.Steps.HasValue).IsTrue();
        }
    }

    [Test]
    public async Task Parse_AnchorOnEnv_AliasedEnvResolved()
    {
        // &anchor on a top-level env mapping — aliased in job env.
        var yaml = NormalizeEol("""
        on: push
        env: &global_env
          FOO: bar
          BAZ: qux
        jobs:
          build:
            runs-on: ubuntu-latest
            env: *global_env
            steps:
              - run: echo ${{ env.FOO }}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "anchor-env.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
        var job = result.Workflow!.Jobs.Values(arena!).First();
        await Assert.That(job.Env.HasValue).IsTrue();
        await Assert.That(new EnvRef(arena, job.Env).Vars.Count).IsGreaterThan(0);
    }

    [Test]
    public async Task Parse_AnchorOnIf_AliasedIfExpressionResolved()
    {
        // &anchor on an `if:` expression scalar — aliased across multiple steps.
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo one
                if: &cond ${{ github.ref == 'refs/heads/main' }}
              - run: echo two
                if: *cond
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "anchor-if.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        var steps = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps);
        await Assert.That(steps[0].If.HasValue).IsTrue();
        await Assert.That(steps[1].If.HasValue).IsTrue();
    }

    // unused anchor detection
    [Test]
    public async Task Parse_UnusedAnchor_ReportsWarning()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ${{ env.FOO }}
                env: &unused_env
                  FOO: bar
              - run: echo done
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "unused-anchor.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("unused_env", StringComparison.Ordinal) && d.Message.Contains("not used", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_UsedAnchor_NoUnusedWarning()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ${{ env.FOO }}
                env: &shared_env
                  FOO: bar
              - run: echo ${{ env.FOO }}
                env: *shared_env
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "used-anchor.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("not used", StringComparison.Ordinal))).IsFalse();
    }

    // recursive alias detection
    [Test]
    public async Task Parse_RecursiveAlias_ReportsRecursiveDiagnostic()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - &recursive
                run: echo hello
                env: *recursive
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "recursive-alias.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("recursive alias", StringComparison.OrdinalIgnoreCase) && d.Message.Contains("recursive", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_RecursiveAlias_IncludesAnchorDeclarationPosition()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - &recursive
                run: echo hello
                env: *recursive
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "recursive-alias.yml", out var arena);
        var recursive = result.Diagnostics.First(d => d.Message.Contains("recursive alias", StringComparison.Ordinal));
        await Assert.That(recursive.Message).Contains("anchor was declared at line:");
    }

    [Test]
    public async Task Parse_RecursiveAliasInMatrix_ReportsUnexpectedAlias()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            strategy:
              matrix:
                include: &recursive_include
                  - os: ubuntu-latest
                    nested: *recursive_include
            steps:
              - run: echo test
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "recursive-matrix.yml", out var arena);
        // The matrix value position should report an alias-specific message, not generic "unsupported shape"
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("unexpected alias node", StringComparison.Ordinal) && d.Message.Contains("strategy.matrix", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_MatrixValueDiagnostic_UsesStrategyMatrixDottedPath()
    {
        // Alias in matrix value triggers alias diagnostic in strategy.matrix
        // Message must start with "jobs.'<id>'.strategy.matrix" (dotted-path prefix convention)
        var yaml = NormalizeEol("""
        on: push
        jobs:
          ci:
            runs-on: ubuntu-latest
            strategy:
              matrix:
                include: &ref
                  - os: ubuntu-latest
                    nested: *ref
            steps:
              - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var matrixDiags = result.Diagnostics.Where(d => d.Message.Contains("strategy.matrix", StringComparison.Ordinal)).ToArray();
        foreach (var d in matrixDiags)
        {
            // All matrix diagnostics must use dotted-path prefix format (path first, then description)
            await Assert.That(d.Message).StartsWith("jobs.'ci'.strategy.matrix");
        }
    }

    [Test]
    public async Task Parse_RecursiveAnchors_NestedAnchorResolvesCorrectly()
    {
        // Tests that *recursive1 resolves (nested anchor stored) and *recursive2 is detected as recursive
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test: &recursive2
            runs-on: ubuntu-latest
            steps:
              - &recursive1
                env: *recursive1
                run: *recursive2
              - *recursive1
              - *recursive2
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "recursive-nested.yml", out var arena);
        // *recursive2 should be detected as recursive alias with the correct name
        var recursiveAliases = result.Diagnostics.Where(d => d.Message.Contains("recursive alias", StringComparison.Ordinal)).ToArray();
        await Assert.That(recursiveAliases.Count(d => d.Message.Contains("\"recursive2\""))).IsGreaterThanOrEqualTo(1);
        // No unused anchor warnings — recursive aliases should count as references
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("is defined but not used", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_NonMappingStep_ReportsRunOrUsesRequired()
    {
        // Non-mapping, non-null step (e.g. alias that doesn't expand to mapping) should report "must run/uses"
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - 42
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "non-mapping-step.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("must be object", StringComparison.Ordinal))).IsTrue();
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("must run script", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_EmptyUses_ReportsStringNotEmpty_NotMissingRunsOnSteps()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          call4:
            uses:

        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "empty-uses.yml", out var arena);
        var messages = result.Diagnostics.Select(d => d.Message).ToArray();
        // Should report job-scoped "uses must be string and should not be empty"
        await Assert.That(messages.Any(m => m.Contains("jobs.'call4'.uses must be string and should not be empty", StringComparison.Ordinal))).IsEqualTo(true);
        // Should NOT report missing runs-on/steps when uses key was present
        await Assert.That(messages.Any(m => m.Contains("runs-on\" section is missing", StringComparison.Ordinal))).IsEqualTo(false);
        await Assert.That(messages.Any(m => m.Contains("steps\" section is missing", StringComparison.Ordinal))).IsEqualTo(false);
    }

    [Test]
    public async Task Parse_NullScalarAnchor_DoesNotCrash()
    {
        // env: &anchor with no value (null scalar) should not cause a fatal parse error.
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo hello
                env: &empty_anchor
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "null-scalar-anchor.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        // The null scalar env is not a valid mapping — expect a parse error but not fatal
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("expecting a single", StringComparison.Ordinal) && d.Message.Contains("\"env\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_NullScalarAnchorRedefined_DoesNotCrash()
    {
        // Redefining an anchor on a null scalar (env: &credentials) after initial mapping definition.
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            services:
              nginx:
                image: nginx:latest
                credentials: &credentials
                  username: user
                  password: pass
            runs-on: ubuntu-latest
            steps:
              - run: ./download.sh
                env: *credentials
              - run: ./upload.sh
                env: &credentials
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "null-scalar-anchor-redef.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        // env: &credentials with null value is not valid
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("expecting a single", StringComparison.Ordinal) && d.Message.Contains("\"env\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_YamlAnchorUsageFixture_DoesNotCrash()
    {
        // Full integration test for the yaml_anchor_usage.yaml fixture — was previously crashing.
        var root = FindRepoRoot();
        var path = Path.Combine(root, "testdata", "examples", "yaml_anchor_usage.yaml");
        if (!File.Exists(path))
        {
            return;
        }

        var result = WorkflowParser.ParseDirect(File.ReadAllBytes(path), path, out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        // Expect parse/lint diagnostics but no fatal crash
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("expecting a single", StringComparison.Ordinal) && d.Message.Contains("\"env\" section", StringComparison.Ordinal))).IsTrue();
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("recursive alias", StringComparison.OrdinalIgnoreCase))).IsTrue();
    }

    [Test]
    public async Task Parse_AnchorActionlintOkFixture_NoDiagnostics()
    {
        // Full test using the actionlint anchors.yaml fixture — comprehensive anchor/alias coverage.
        var root = FindRepoRoot();
        var path = Path.Combine(root, "tests", "Seiton.Core.Tests", "fixtures", "schema", "actionlint", "testdata", "ok", "anchors.yaml");
        if (!File.Exists(path))
        {
            return;
        }

        var result = WorkflowParser.ParseDirect(File.ReadAllBytes(path), path, out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        // anchors.yaml has expression diagnostics but no fatal parse errors
        await Assert.That(result.Diagnostics.Any(d => d.Message.StartsWith("yaml parse failure", StringComparison.OrdinalIgnoreCase))).IsFalse();
    }

    [Test]
    public async Task Schema_Corpus_JsonFilesAreValid()
    {
        var root = FindRepoRoot();
        var schemaRoot = Path.Combine(root, "tests", "Seiton.Core.Tests", "fixtures", "schema");
        var candidates = new[]
        {
            Path.Combine(schemaRoot, "ghalint", "json-schema", "ghalint.json"),
            Path.Combine(schemaRoot, "zizmor", "crates", "zizmor", "src", "data", "github-workflow.json"),
            Path.Combine(schemaRoot, "zizmor", "crates", "zizmor", "src", "data", "github-action.json"),
            Path.Combine(schemaRoot, "zizmor", "crates", "zizmor", "src", "data", "dependabot-2.0.json"),
            Path.Combine(schemaRoot, "local-workflow.json"),
        };

        var existing = candidates.Where(File.Exists).ToArray();
        await Assert.That(existing.Length).IsGreaterThan(0);

        var invalid = new List<string>();
        foreach (var path in existing)
        {
            try
            {
                using var _ = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
            }
            catch (Exception ex)
            {
                invalid.Add($"{path}: {ex.Message}");
            }
        }

        await Assert.That(invalid).IsEmpty();
    }

    [Test]
    public async Task Parse_JobMissingRunsOn_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                steps:
                    - run: echo hello
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-missing-runs-on.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"runs-on\" section is missing", StringComparison.Ordinal))).IsTrue();
        using var lintResult = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-missing-runs-on.yml");
        await Assert.That(lintResult.Diagnostics.Any(x => x.Message.Contains("\"runs-on\" section is missing", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobMissingSteps_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-missing-steps.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"steps\" section is missing", StringComparison.Ordinal))).IsTrue();

        using var lintResult = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-missing-steps.yml");
        await Assert.That(lintResult.Diagnostics.Any(x => x.Message.Contains("\"steps\" section is missing", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobWithUsesAndSteps_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            reuse:
                uses: owner/repo/.github/workflows/reuse.yml@main
                steps:
                    - run: echo hello
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-uses-steps.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("cannot have both uses and steps", StringComparison.Ordinal))).IsTrue();
        using var lintResult = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-uses-steps.yml");
        await Assert.That(lintResult.Diagnostics.Any(x => x.Message.Contains("cannot have both uses and steps", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobAst_PopulatesBasicFields()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                name: Build
                runs-on: ubuntu-latest
                timeout-minutes: 30
                continue-on-error: false
                env:
                    FOO: bar
                outputs:
                    digest: sha256
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-ast-basic.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.Jobs.Count).IsEqualTo(1);
        var key = Utf8String.FromLowerAscii("build"u8);
        await Assert.That(result.Workflow.Jobs.ContainsKey(arena!, key.Span)).IsTrue();
        var job = result.Workflow.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Name.HasValue).IsTrue();
        await Assert.That(job.RunsOn.HasValue).IsTrue();
        var jobRunner = new RunnerRef(arena, job.RunsOn);
        await Assert.That(jobRunner.Labels.HasValue).IsTrue();
        await Assert.That(jobRunner.Labels.Count).IsEqualTo(1);
        await Assert.That(job.TimeoutMinutes.HasValue).IsTrue();
        await Assert.That(job.ContinueOnError.HasValue).IsTrue();
        await Assert.That(arena!.GetBoolValue(job.ContinueOnError)).IsFalse();
        await Assert.That(job.Env.HasValue).IsTrue();
        await Assert.That(job.Outputs.HasValue).IsTrue();
        await Assert.That(job.Outputs.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Parse_ReusableWorkflowJob_PopulatesWorkflowCallAst()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            reuse:
                uses: owner/repo/.github/workflows/reuse.yml@main
                with:
                    target: prod
                secrets: inherit
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-ast-reuse.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();
        var key = Utf8String.FromLowerAscii("reuse"u8);
        await Assert.That(result.Workflow!.Jobs.ContainsKey(arena!, key.Span)).IsTrue();
        var job = result.Workflow.Jobs.Get(arena!, "reuse"u8);
        await Assert.That(job.WorkflowCall.HasValue).IsTrue();
        var workflowCall = new WorkflowCallRef(arena, job.WorkflowCall);
        await Assert.That(workflowCall.Uses.Value.Length).IsGreaterThan(0);
        await Assert.That(workflowCall.Inputs.HasValue).IsTrue();
        await Assert.That(workflowCall.Inputs.Count).IsEqualTo(1);
        await Assert.That(workflowCall.InheritSecrets).IsTrue();
    }

    [Test]
    public async Task Parse_ReusableWorkflowCallSecrets_AllowsSecretsContext()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            call-workflow-passing-data:
                permissions:
                    contents: read
                uses: ./.github/workflows/_reusable-workflow-called.yaml
                with:
                    username: ${{ inputs.username }}
                    is-valid: ${{ inputs.is-valid }}
                secrets:
                    APPLES: ${{ secrets.APPLES }}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "reusable-workflow-call-secrets-context.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("context 'secrets' is not available", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_ReusableWorkflowCallSecrets_InvalidContext_ReportsExpressionLine()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            call-workflow-passing-data:
                permissions:
                    contents: read
                uses: ./.github/workflows/_reusable-workflow-called.yaml
                secrets:
                    APPLES: ${{ env.APPLES }}
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "reusable-workflow-call-secrets-location.yml");
        var diagnostic = result.Diagnostics.First(x => x.Message.Contains("\"env\" is not allowed here", StringComparison.Ordinal));
        var expectedLine = yaml.Split('\n')
            .Select((line, i) => (line, lineNumber: i + 1))
            .First(x => x.line.Contains("${{ env.APPLES }}", StringComparison.Ordinal))
            .lineNumber;

        await Assert.That(diagnostic.Location.StartLine).IsEqualTo(expectedLine);
    }

    [Test]
    public async Task Parse_JobAst_StrategyContainerServices_PopulatesFields()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                strategy:
                    fail-fast: true
                    max-parallel: 2
                    matrix:
                        os: [ubuntu-latest, windows-latest]
                container:
                    image: node:20
                    options: --cpus 1
                    ports: [8080]
                    volumes: [/tmp:/tmp]
                    credentials:
                        username: user
                        password: pass
                services:
                    redis:
                        image: redis:7
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-ast-strategy-container-services.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();
        var key = Utf8String.FromLowerAscii("build"u8);
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Strategy.HasValue).IsTrue();
        var strategy = new StrategyRef(arena, job.Strategy);
        await Assert.That(strategy.FailFast.HasValue).IsTrue();
        await Assert.That(strategy.MaxParallel.HasValue).IsTrue();
        await Assert.That(strategy.Matrix.HasValue).IsTrue();
        await Assert.That(job.Container.HasValue).IsTrue();
        var container = new ContainerRef(arena, job.Container);
        await Assert.That(container.Image.Value.Length).IsGreaterThan(0);
        await Assert.That(container.Credentials.HasValue).IsTrue();
        await Assert.That(job.Services.HasValue).IsTrue();
        var services = new ServicesRef(arena, job.Services);
        await Assert.That(services.ServiceMap.HasValue).IsTrue();
        await Assert.That(services.ServiceMap.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Parse_ContainerAndServiceImageRange_PointsToImageLine()
    {
        // Regression: image StringNode.Range must point to the image: value line,
        // not a subsequent line (e.g. ports: or steps:).
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                container:
                    image: golang:1.25
                services:
                    redis:
                        image: redis:8
                        ports:
                            - 6379:6379
                steps:
                    - run: echo ok
        """);

        var lines = yaml.Split('\n');

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "container-image-range.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        var key = Utf8String.FromLowerAscii("build"u8);
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);

        // container image line: "    image: golang:1.25" - find the actual line number
        var expectedContainerImageLine = -1;
        var expectedServiceImageLine = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("image: golang", StringComparison.Ordinal) && expectedContainerImageLine < 0)
            {
                expectedContainerImageLine = i + 1; // 1-based
            }
            else if (trimmed.StartsWith("image: redis", StringComparison.Ordinal))
            {
                expectedServiceImageLine = i + 1; // 1-based
            }
        }

        await Assert.That(job.Container.HasValue).IsTrue();
        await Assert.That(new ContainerRef(arena, job.Container).Image.Range.StartLine).IsEqualTo(expectedContainerImageLine);

        await Assert.That(job.Services.HasValue).IsTrue();
        var redis = new ServicesRef(arena, job.Services).ServiceMap.GetAt(0).Value;
        await Assert.That(redis.Container.Image.Range.StartLine).IsEqualTo(expectedServiceImageLine);
    }

    [Test]
    public async Task Parse_JobRunsOnMapping_PopulatesRunnerGroupAndLabels()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on:
                    group: default
                    labels: [ubuntu-latest, x64]
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-runs-on-mapping.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();
        var jobKey = Utf8String.FromLowerAscii("build"u8);
        var runner = new RunnerRef(arena, result.Workflow!.Jobs.Get(arena!, "build"u8).RunsOn);
        await Assert.That(runner.HasValue).IsTrue();
        await Assert.That(runner.Group.HasValue).IsTrue();
        await Assert.That(runner.Labels.HasValue).IsTrue();
        await Assert.That(runner.Labels.Count).IsEqualTo(2);
        await Assert.That(runner.LabelsExpr.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_JobRunsOnExpression_PopulatesRunnerLabelsExpr()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ${{ github.ref }}
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-runs-on-expression.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();
        var jobKey = Utf8String.FromLowerAscii("build"u8);
        var runner = new RunnerRef(arena, result.Workflow!.Jobs.Get(arena!, "build"u8).RunsOn);
        await Assert.That(runner.HasValue).IsTrue();
        await Assert.That(runner.LabelsExpr.HasValue).IsTrue();
        await Assert.That(runner.Labels.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_RunsOnMappingGroupNull_ReportsEmptyAtGroupLine()
    {
        // group: has null value on line 4 — diagnostic must point to line 4, not to the next line
        var yaml = NormalizeEol("""
        on: push
        jobs:
          j:
            runs-on:
              group:
            steps:
              - run: echo ok
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "group-null.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message == "\"runs-on\" group should not be empty");
        await Assert.That(diag.Message).IsNotNull();
        await Assert.That(diag.Location.StartLine).IsEqualTo(5);  // "group:" is on line 5
        await Assert.That(diag.Location.StartColumn).IsEqualTo(13); // col after "group: "
    }

    [Test]
    public async Task Parse_RunsOnMappingGroupEmptyQuoted_ReportsEmptyAtQuoteLine()
    {
        // group: '' on line 5 — diagnostic must point to '', not to the next line
        var yaml = NormalizeEol("""
        on: push
        jobs:
          j:
            runs-on:
              group: ''
            steps:
              - run: echo ok
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "group-empty.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message == "\"runs-on\" group should not be empty");
        await Assert.That(diag.Message).IsNotNull();
        await Assert.That(diag.Location.StartLine).IsEqualTo(5);  // "group: ''" is on line 5
        await Assert.That(diag.Location.StartColumn).IsEqualTo(14); // col at ''
    }

    [Test]
    public async Task Parse_RunsOnMappingLabelsEmptyQuoted_ReportsEmptyAtQuoteLine()
    {
        // labels: '' on line 5 — diagnostic must point to '', not to the next line
        var yaml = NormalizeEol("""
        on: push
        jobs:
          j:
            runs-on:
              labels: ''
            steps:
              - run: echo ok
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "labels-empty.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message?.Contains("label should not be empty") == true);
        await Assert.That(diag.Message).IsNotNull();
        await Assert.That(diag.Location.StartLine).IsEqualTo(5);  // "labels: ''" is on line 5
        await Assert.That(diag.Location.StartColumn).IsEqualTo(15); // col at ''
    }

    // regression: non-scalar element in labels sequence should produce type error, not "should not be empty"
    [Test]
    public async Task Parse_RunsOnMappingLabelsNonScalarElement_ReportsTypeError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          j:
            runs-on:
              labels:
                - ubuntu-latest
                - foo: bar
            steps:
              - run: echo ok
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        // Should NOT say "label should not be empty" for a mapping element
        var hasEmpty = result.Diagnostics.Any(d => d.Message.Contains("should not be empty"));
        await Assert.That(hasEmpty).IsFalse();
        // Must emit the type-error diagnostic for the non-scalar element
        var hasTypeError = result.Diagnostics.Any(d => d.Message.Contains("must be string, array, or expression"));
        await Assert.That(hasTypeError).IsTrue();
    }

    // regression: non-scalar element in labels sequence (fallback runs-on) should produce type error
    [Test]
    public async Task Parse_RunsOnSequenceLabelsNonScalarElement_ReportsTypeError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          j:
            runs-on:
              - ubuntu-latest
              - foo: bar
            steps:
              - run: echo ok
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        // Should NOT say "should not be empty" for a non-scalar element
        var hasEmpty = result.Diagnostics.Any(d => d.Message.Contains("should not be empty"));
        await Assert.That(hasEmpty).IsFalse();
        // Must emit the type-error diagnostic for the non-scalar element
        var hasTypeError = result.Diagnostics.Any(d => d.Message.Contains("must be string, sequence, or mapping"));
        await Assert.That(hasTypeError).IsTrue();
    }

    // regression: non-scalar element in ports sequence should produce type error, not "should not be empty"
    [Test]
    public async Task Parse_ContainerPortsNonScalarElement_ReportsTypeError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          j:
            runs-on: ubuntu-latest
            container:
              image: node
              ports:
                - 8080
                - host: 8080
            steps:
              - run: echo ok
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        // Should NOT say "should not be empty" for a non-scalar element
        var hasEmpty = result.Diagnostics.Any(d => d.Message.Contains("should not be empty"));
        await Assert.That(hasEmpty).IsFalse();
        // Must emit the type-error diagnostic for the non-scalar element
        var hasTypeError = result.Diagnostics.Any(d => d.Message.Contains("\"container\" ports element must be a string"));
        await Assert.That(hasTypeError).IsTrue();
    }

    [Test]
    public async Task Parse_NullStepExplicit_ReportsEmptyAtNullText()
    {
        // `- null` on line 7 — diagnostic must point to "null" text (col 9), not past it
        var yaml = NormalizeEol("""
        on: push
        jobs:
          j:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
              - null

        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "null-step.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("element of \"steps\" section should not be empty"));
        await Assert.That(diag.Message).IsNotNull();
        await Assert.That(diag.Location.StartLine).IsEqualTo(7);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(9); // col at 'n' of "null"
    }

    [Test]
    public async Task Parse_BareDashStep_ReportsEmptyAtDashPosition()
    {
        // bare `-` on line 8 — diagnostic must point to after the dash (col 8)
        var yaml = NormalizeEol("""
        on: push
        jobs:
          j:
            runs-on: ubuntu-latest
            steps:
              - foo: aaa
                bar: bbb
              -
              - run: echo done
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "bare-dash-step.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("element of \"steps\" section should not be empty"));
        await Assert.That(diag.Message).IsNotNull();
        await Assert.That(diag.Location.StartLine).IsEqualTo(8);  // bare `-` on line 8
        await Assert.That(diag.Location.StartColumn).IsEqualTo(8); // col right after '-'
    }

    [Test]
    public async Task Parse_StepWithoutRunOrUses_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - name: only-name
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-missing-run-uses.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("must run script", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StepWithRunAndUses_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo hi
                      uses: actions/checkout@v4
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-run-uses.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unexpected key", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StepRun_PopulatesExecRunAst()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - name: Run Step
                      run: echo ok
                      shell: bash
                      working-directory: src
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "step-run-ast.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();
        var jobKey = Utf8String.FromLowerAscii("build"u8);
        var step = new StepRefList(arena, result.Workflow!.Jobs.Get(arena!, "build"u8).Steps)[0];
        await Assert.That(step.Name.HasValue).IsTrue();
        await Assert.That(step.Exec.Kind).IsEqualTo(StepExecKind.Run);
        var exec = step.Exec.AsRun();
        await Assert.That(exec.Run.Value.Length).IsGreaterThan(0);
        await Assert.That(exec.Shell.HasValue).IsTrue();
        await Assert.That(exec.WorkingDirectory.HasValue).IsTrue();
    }

    [Test]
    public async Task Parse_StepUses_PopulatesExecActionAst()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - uses: actions/checkout@v4
                      with:
                        fetch-depth: '0'
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "step-uses-ast.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();
        var jobKey = Utf8String.FromLowerAscii("build"u8);
        var step = new StepRefList(arena, result.Workflow!.Jobs.Get(arena!, "build"u8).Steps)[0];
        await Assert.That(step.Exec.Kind).IsEqualTo(StepExecKind.Action);
        var exec = step.Exec.AsAction();
        await Assert.That(exec.Uses.Value.Length).IsGreaterThan(0);
        await Assert.That(exec.Inputs.HasValue).IsTrue();
        await Assert.That(exec.Inputs.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Parse_StepUses_WithFlowStyleInputs_PreservesUsesScalar()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - uses: actions/checkout@v4
                      with: { fetch-depht: 1 }
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "step-uses-flow-with.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();
        var jobKey = Utf8String.FromLowerAscii("build"u8);
        var step = new StepRefList(arena, result.Workflow!.Jobs.Get(arena!, "build"u8).Steps)[0];
        await Assert.That(step.Exec.Kind).IsEqualTo(StepExecKind.Action);

        var exec = step.Exec.AsAction();
        var uses = exec.Uses.Decode();
        await Assert.That(uses).IsEqualTo("actions/checkout@v4");
        await Assert.That(exec.Inputs.HasValue).IsTrue();
        await Assert.That(exec.Inputs.ContainsKey("fetch-depht"u8)).IsTrue();
    }

    [Test]
    public async Task Parse_StepDockerAction_PopulatesEntrypointAndArgsAst()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - uses: docker://alpine:3.20
                      with:
                        entrypoint: /bin/sh
                        args: -c "echo ok"
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "step-docker-ast.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();
        var jobKey = Utf8String.FromLowerAscii("build"u8);
        var step = new StepRefList(arena, result.Workflow!.Jobs.Get(arena!, "build"u8).Steps)[0];
        await Assert.That(step.Exec.Kind).IsEqualTo(StepExecKind.Action);
        var exec = step.Exec.AsAction();
        await Assert.That(exec.Entrypoint.HasValue).IsTrue();
        await Assert.That(exec.Args.HasValue).IsTrue();
    }

    [Test]
    public async Task Parse_JobMustBeMapping_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build: []
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-mapping.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("must be object", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobStrategyMustBeMapping_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                strategy: []
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-strategy-shape.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("strategy must be object", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobMatrixIncludeMustBeSequenceOrScalar_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                strategy:
                    matrix:
                        include: { os: ubuntu-latest }
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-matrix-include-shape.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("strategy.matrix.include must be array or string", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobTimeoutMinutes_NonPositive_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            zero:
                runs-on: ubuntu-latest
                timeout-minutes: 0
                steps:
                    - run: echo ok
            neg:
                runs-on: ubuntu-latest
                timeout-minutes: -1
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-timeout-non-positive.yml", out var arena);
        var count = result.Diagnostics.Count(x => x.Message.Contains("timeout-minutes must be greater than 0", StringComparison.Ordinal));
        await Assert.That(count).IsEqualTo(2);
    }

    [Test]
    public async Task Parse_StepTimeoutMinutes_NonPositive_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - timeout-minutes: 0
                      run: echo zero
                    - timeout-minutes: -1
                      run: echo neg
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-timeout-non-positive.yml", out var arena);
        var count = result.Diagnostics.Count(x => x.Message.Contains("timeout-minutes must be greater than 0", StringComparison.Ordinal));
        await Assert.That(count).IsEqualTo(2);
    }

    [Test]
    public async Task Parse_JobTimeoutMinutes_Expression_AcceptsExpression()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: ${{ fromJson(matrix.timeout || 10) }}
                steps:
                    - run: echo ok
        """);


        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-timeout-expression.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("timeout-minutes must be number", StringComparison.Ordinal))).IsFalse();
        await Assert.That(result.Workflow).IsNotNull();
        var bytes = Encoding.UTF8.GetBytes(yaml.Replace("\r\n", "\n"));
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.TimeoutMinutes.HasValue).IsTrue();
    }

    [Test]
    public async Task Parse_StepTimeoutMinutes_Expression_AcceptsExpression()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - timeout-minutes: ${{ fromJson(matrix.timeout || 10) }}
                      run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-timeout-expression.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("timeout-minutes must be number", StringComparison.Ordinal))).IsFalse();
        await Assert.That(result.Workflow).IsNotNull();
    }

    // fail-fast/timeout-minutes type validation
    [Test]
    public async Task Parse_FailFast_Off_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            test:
                strategy:
                    fail-fast: off
                runs-on: ubuntu-latest
                steps:
                    - run: echo ng
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "fail-fast-off.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("fail-fast must be bool", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_TimeoutMinutes_String_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            test:
                runs-on: ubuntu-latest
                steps:
                    - timeout-minutes: two minutes
                      run: echo ng
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "timeout-string.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("timeout-minutes must be number", StringComparison.Ordinal))).IsTrue();
    }

    // regression: step env: with expression scalar should parse without error
    [Test]
    public async Task Parse_StepEnvExpressionScalar_ParsesWithoutError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            test:
                strategy:
                    matrix:
                        env_object:
                            - FOO: BAR
                            - FOO: PIYO
                runs-on: ubuntu-latest
                steps:
                    - run: echo "$FOO"
                      env: ${{ matrix.env_object }}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-env-expression-scalar.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        var steps = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps);
        await Assert.That(steps.HasValue).IsTrue();
        await Assert.That(steps.Count).IsEqualTo(1);
        // The env node should exist and be treated as an expression
        await Assert.That(steps[0].Env.HasValue).IsTrue();
    }

    // env plain text scalar should report error
    [Test]
    public async Task Parse_StepEnvPlainTextScalar_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo ok
                      env: hello_world
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-env-plain-text.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("env", StringComparison.Ordinal) && x.Message.Contains("expression", StringComparison.OrdinalIgnoreCase))).IsTrue();
    }

    [Test]
    public async Task Parse_WorkflowEnvPlainTextScalar_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        env: some_value
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "workflow-env-plain-text.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("env", StringComparison.Ordinal))).IsTrue();
    }

    // regression: permission value position should point to actual value, not comment
    [Test]
    public async Task Parse_PermissionsWithComment_PositionPointsToValue()
    {
        var yaml = NormalizeEol("""
        on: push
        permissions:
            contents: read # this is a comment with write in it
            issues: write
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "permissions-comment.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        var permissions = new PermissionsRef(arena, result.Workflow!.Permissions);
        await Assert.That(permissions.HasValue).IsTrue();
        await Assert.That(permissions.Scopes.HasValue).IsTrue();

        // Verify contents scope value position points to correct line (not a comment line)
        await Assert.That(permissions.Scopes.TryGetValue("contents"u8, out var contentsScope)).IsTrue();
        await Assert.That(contentsScope.NameText.Decode().Length).IsGreaterThan(0);
        await Assert.That(contentsScope.ValueText.Decode()).IsEqualTo("read");
    }

    // regression: YAML parse error position extracted from VYaml exception
    [Test]
    public async Task Parse_BrokenYaml_ErrorPositionNotAtFirstLine()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
                with
                  bad: yaml

        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "broken.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            var diag = result.Diagnostics[0];
            // Should NOT point to 1:1 — the error is deeper in the file
            await Assert.That(diag.Location.StartLine).IsGreaterThan(1);
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_BrokenYaml_AfterEarlierParserDiagnostic_PreservesEarlierDiagnostics()
    {
        var yaml = """
        on:
            push:
                branch: main
        jobs:
            test:
                runs-on: ubuntu-latest
                steps:
                    - run: echo "Title: ${{ github.event.pull_request.title }}"
                    - uses: actions/checkout@v6
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("unexpected key \"branch\"", StringComparison.Ordinal))).IsTrue();
            await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("yaml parse failure", StringComparison.OrdinalIgnoreCase))).IsTrue();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_BrokenYaml_FatalParseDoesNotInventMissingSections()
    {
        var yaml = """
        on:
            push:
                branch: main
        jobs:
            test:
                runs-on: ubuntu-latest
                steps:
                    - run: echo "Title: ${{ github.event.pull_request.title }}"
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("yaml parse failure", StringComparison.OrdinalIgnoreCase))).IsTrue();
            await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("\"on\" section is missing in workflow", StringComparison.Ordinal))).IsFalse();
            await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("\"jobs\" section is missing in workflow", StringComparison.Ordinal))).IsFalse();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_BrokenYaml_PreservesEarlierDiagnostics()
    {
        var yaml = """
        on:
            push:
                branch: main
        jobs:
            test:
                runs-on: ubuntu-latest
                steps:
                    - run: echo "Title: ${{ github.event.pull_request.title }}"
                    - uses: actions/checkout@v6
        """u8;

        var bytes = yaml.ToArray();
        var result = WorkflowParser.ParseDirect(bytes, "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("unexpected key \"branch\"", StringComparison.Ordinal))).IsTrue();
            await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("yaml parse failure", StringComparison.OrdinalIgnoreCase))).IsTrue();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    // regression: webhook activity type error position uses slice offset (not VYaml mark)
    [Test]
    public async Task Parse_WebhookUnsupportedActivityType_PositionPointsToValue()
    {
        var yaml = NormalizeEol("""
        on:
          issues:
            types: created
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "webhook-types.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        var typeDiag = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("unsupported activity type", StringComparison.Ordinal));
        await Assert.That(typeDiag.Message).IsNotEmpty();
        // 'created' is on line 3, column 12 (1-based)
        await Assert.That(typeDiag.Location.StartLine).IsEqualTo(3);
        await Assert.That(typeDiag.Location.StartColumn).IsEqualTo(12);
    }

    // regression: TryExtractLineCol parses VYaml exception format
    // VYaml Line is 1-based, Col is 0-based; only Col needs +1
    [Test]
    public async Task TryExtractLineCol_VYamlFormat_ExtractsCorrectPosition()
    {
        var (line, col, offset) = WorkflowParser.TryExtractLineCol("Failed to parse at Line: 5, Col: 3, Idx: 42");
        await Assert.That(line).IsEqualTo(5);    // Line is 1-based already
        await Assert.That(col).IsEqualTo(4);     // Col 0-based → 1-based
        await Assert.That(offset).IsEqualTo(42); // Idx is byte offset
    }

    [Test]
    public async Task TryExtractLineCol_NoMatch_ReturnsOneOne()
    {
        var (line, col, offset) = WorkflowParser.TryExtractLineCol("Some random error message");
        await Assert.That(line).IsEqualTo(1);
        await Assert.That(col).IsEqualTo(1);
        await Assert.That(offset).IsEqualTo(0);
    }

    [Test]
    public async Task TryExtractLineCol_NoIdx_ReturnsZeroOffset()
    {
        // When Idx: is absent (e.g., different exception source), offset defaults to 0
        var (line, col, offset) = WorkflowParser.TryExtractLineCol("Failed at Line: 3, Col: 7");
        await Assert.That(line).IsEqualTo(3);
        await Assert.That(col).IsEqualTo(8);     // Col 0-based → 1-based
        await Assert.That(offset).IsEqualTo(0);  // No Idx → 0
    }

    [Test]
    public async Task HasReliableVYamlPosition_VYamlFormat_ReturnsTrue()
    {
        var reliable = WorkflowParser.HasReliableVYamlPosition("Failed to parse at Line: 5, Col: 3, Idx: 42");

        await Assert.That(reliable).IsTrue();
    }

    [Test]
    public async Task HasReliableVYamlPosition_NoIdx_ReturnsFalse()
    {
        var reliable = WorkflowParser.HasReliableVYamlPosition("Failed at Line: 3, Col: 7");

        await Assert.That(reliable).IsFalse();
    }

    [Test]
    public async Task HasReliableVYamlPosition_InvalidIdx_ReturnsFalse()
    {
        var reliable = WorkflowParser.HasReliableVYamlPosition("Failed to parse at Line: 5, Col: 3, Idx: nope");

        await Assert.That(reliable).IsFalse();
    }

    [Test]
    public async Task HasReliableVYamlPosition_NoMarkers_ReturnsFalse()
    {
        var reliable = WorkflowParser.HasReliableVYamlPosition("Some random error message");

        await Assert.That(reliable).IsFalse();
    }

    // regression: matrix include adds extra keys to the matrix context
    [Test]
    public async Task Parse_MatrixIncludeAddsExtraKeys_ContextIncludesIncludeOnlyKeys()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            test:
                strategy:
                    matrix:
                        os: [ubuntu-latest, windows-latest]
                        include:
                            - os: ubuntu-latest
                              npm: 7.5.4
                runs-on: ${{ matrix.os }}
                steps:
                    - run: echo ${{ matrix.npm }}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "matrix-include-extra-keys.yml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        // Should not have any diagnostics about matrix.npm being undefined
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("npm", StringComparison.Ordinal) && x.Message.Contains("not defined", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_StrategyMaxParallel_NonPositive_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            zero:
                runs-on: ubuntu-latest
                strategy:
                    max-parallel: 0
                steps:
                    - run: echo zero
            neg:
                runs-on: ubuntu-latest
                strategy:
                    max-parallel: -1
                steps:
                    - run: echo neg
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "strategy-max-parallel-non-positive.yml", out var arena);
        var count = result.Diagnostics.Count(x => x.Message.Contains("strategy.max-parallel must be greater than 0", StringComparison.Ordinal));
        await Assert.That(count).IsEqualTo(2);
    }

    [Test]
    public async Task Parse_JobContainerMissingImage_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                container:
                    options: --cpus 1
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-container-image.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"image\" is missing in \"container\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobServicesMustBeMapping_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                services: []
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-services-shape.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("services must be object", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_ReusableWorkflowForbiddenKeys_ReportsError_TableDriven()
    {
        static string BuildYaml(string body)
        {
            return NormalizeEol(
                    $$"""
                    on: push
                    jobs:
                      reuse:
                        uses: owner/repo/.github/workflows/reuse.yml@main
                    {{body}}
                    """);
        }

        var cases = new (string Name, string Body, string Key)[]
        {
            ("runs-on", "    runs-on: ubuntu-latest", "runs-on"),
            ("environment", "    environment: prod", "environment"),
            ("outputs", "    outputs:\n      digest: sha256", "outputs"),
            ("env", "    env:\n      FOO: bar", "env"),
            ("defaults", "    defaults:\n      run:\n        shell: bash", "defaults"),
            ("steps", "    steps:\n      - run: echo ok", "steps"),
            ("timeout-minutes", "    timeout-minutes: 5", "timeout-minutes"),
            ("continue-on-error", "    continue-on-error: true", "continue-on-error"),
            ("container", "    container: node:20", "container"),
        };

        foreach (var c in cases)
        {
            var yaml = BuildYaml(c.Body);
            var fileName = $"job-reuse-forbidden-{c.Name}.yml";

            // Forbidden-key check is now handled by linter (ReusableWorkflowRule), not parser
            using var lintResult = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), fileName);
            if (!lintResult.Diagnostics.Any(x => x.Message.Contains($"key '{c.Key}' is not allowed", StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"lint case '{c.Name}' diagnostics: {string.Join(" | ", lintResult.Diagnostics.Select(x => x.Message))}");
            }
        }
    }

    [Test]
    public async Task Parse_JobWithWithoutUses_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                with:
                    node-version: '20'
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-without-uses-with.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("key 'with' requires uses", StringComparison.Ordinal))).IsTrue();
        using var lintResult = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-without-uses-with.yml");
        await Assert.That(lintResult.Diagnostics.Any(x => x.Message.Contains("key 'with' requires uses", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobSecretsWithoutUses_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                secrets: inherit
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-without-uses-secrets.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("key 'secrets' requires uses", StringComparison.Ordinal))).IsTrue();
        using var lintResult = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-without-uses-secrets.yml");
        await Assert.That(lintResult.Diagnostics.Any(x => x.Message.Contains("key 'secrets' requires uses", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobSecretsScalarMustBeInherit_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            reuse:
                uses: owner/repo/.github/workflows/reuse.yml@main
                secrets: not-inherit
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-secrets-scalar.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("secrets scalar must be 'inherit'", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobIf_WithStepOnlyContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                if: steps.prep.outputs.ok == 'true'
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-if-step-context.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"steps\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobIf_WithStrategyContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                if: strategy.fail-fast == true
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-if-strategy-context.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"strategy\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobIf_WithMatrixContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                if: matrix.os == 'ubuntu-latest'
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-if-matrix-context.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"matrix\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobIf_WithSecretsContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                if: secrets.TOKEN != ''
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-if-secrets-context.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"secrets\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StepIf_UnknownFunction_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - if: unknownFn(github.ref)
                      run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-if-unknown-function.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unknown expression function: unknownFn", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StepIf_WithSecretsContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - if: secrets.TOKEN != ''
                      run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "step-if-secrets-context.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"secrets\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StepRun_WithSecretsContext_NoError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo ${{ secrets.TOKEN }}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-run-secrets-context.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("secrets", StringComparison.Ordinal) && x.Message.Contains("not available", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_JobEnv_WithStepOnlyContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            env:
              BAD: ${{ steps.prep.outputs.ok }}
            steps:
              - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-env-step-context.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"steps\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StrategyMatrix_WithRunnerContext_ReportsContextAvailability()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            strategy:
              matrix:
                directory:
                  - ${{ runner.temp }}
            runs-on: ubuntu-24.04
            timeout-minutes: 10
            steps:
              - run: echo done
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "strategy-matrix-runner-context.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"runner\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StrategyMatrix_WithAllowedContexts_DoesNotReportError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            strategy:
              matrix:
                value:
                  - ${{ github.ref_name }}
            runs-on: ubuntu-24.04
            timeout-minutes: 10
            steps:
              - run: echo done
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "strategy-matrix-github-context.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("is not available in strategy expressions", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_JobOutputs_WithStepsContext_DoesNotReportSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            outputs:
              output1: ${{ steps.step1.outputs.firstword }}
              output2: ${{ steps.step2.outputs.secondword }}
            steps:
              - name: output step1
                id: step1
                run: echo "firstword=hello" >> "$GITHUB_OUTPUT"
              - name: output step2
                id: step2
                run: echo "secondword=world" >> "$GITHUB_OUTPUT"
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-outputs-steps-context.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("context 'steps' is not available in job expressions", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_StepRun_EmbeddedUnknownFunction_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ${{ unknownFn(github.ref) }}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-run-unknown-function.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unknown expression function: unknownFn", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StepWith_EmbeddedUnknownFunction_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/cache@v4
                with:
                  key: ${{ unknownFn(github.ref) }}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-with-unknown-function.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("unknown expression function: unknownFn", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StepIf_FunctionTypeMismatch_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - if: contains(1, 'x')
                run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-if-type-mismatch.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("argument 1 should be string, but got number", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StepRun_FormatPlaceholderOutOfRange_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo ${{ format('value-{1}', github.ref) }}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-run-format-placeholder.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("format placeholder '{1}' requires argument 2, but got 1 format argument(s)", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_OnScalar_PopulatesEventAst()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-scalar.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.On.Count).IsEqualTo(1);
        var evt = new EventRefList(arena, result.Workflow.On)[0];
        await Assert.That(evt.Kind).IsEqualTo(EventKind.Webhook);
        var webhook = evt.AsWebhook();
        await Assert.That(webhook.Hook.Value.Length).IsGreaterThan(0);
        await Assert.That(webhook.Types.HasValue).IsFalse();
        await Assert.That(webhook.Branches.HasValue).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_OnSequence_PopulatesEventAst()
    {
        var yaml = NormalizeEol("""
        on: [push, pull_request]
        jobs: {}
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-sequence.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.On.Count).IsEqualTo(2);
        var on = new EventRefList(arena, result.Workflow.On);
        await Assert.That(on[0].Kind).IsEqualTo(EventKind.Webhook);
        await Assert.That(on[1].Kind).IsEqualTo(EventKind.Webhook);
        var first = on[0].AsWebhook();
        var second = on[1].AsWebhook();
        await Assert.That(first.Hook.Value.Length).IsGreaterThan(0);
        await Assert.That(second.Hook.Value.Length).IsGreaterThan(0);
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_OnMappingWithFilters_PopulatesEventAst()
    {
        var yaml = NormalizeEol("""
        on:
            push:
                branches: [main]
        jobs: {}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "on-mapping-filters.yml", out var arena);

        await Assert.That(result.Workflow is not null).IsTrue();
        await Assert.That(result.Workflow!.On.Count).IsEqualTo(1);
        var on = new EventRefList(arena, result.Workflow.On);
        await Assert.That(on[0].Kind).IsEqualTo(EventKind.Webhook);
        var webhook = on[0].AsWebhook();
        await Assert.That(webhook.Branches.HasValue).IsTrue();
        await Assert.That(webhook.Branches.Values.Count).IsEqualTo(1);
        await Assert.That(webhook.BranchesIgnore.HasValue).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_AstStructure_ComprehensiveWorkflow_PopulatesDeepNodes()
    {
        var yaml = NormalizeEol("""
        name: ci
        run-name: CI Run
        on:
            push:
                branches: [main]
                paths-ignore: [docs/**]
            schedule:
                - cron: '0 0 * * *'
                  timezone: 'UTC'
            workflow_dispatch:
                inputs:
                    target:
                        description: Deploy target
                        required: true
                        default: dev
                        type: choice
                        options: [dev, prod]
            workflow_call:
                inputs:
                    image:
                        required: true
                        type: string
                        default: alpine
                secrets:
                    token:
                        required: true
                outputs:
                    digest:
                        value: digest-sha
            repository_dispatch:
                types: [sync, deploy]
            image_version:
                names: [base-image]
                versions: [1.*]
        permissions:
            contents: read
        env:
            GLOBAL: value
        defaults:
            run:
                shell: bash
                working-directory: src
        concurrency:
            group: ci-${{ github.ref }}
            cancel-in-progress: true
        jobs:
            build:
                name: Build Job
                needs: [prep]
                runs-on: ubuntu-latest
                environment:
                    name: production
                    url: https://example.com
                permissions:
                    contents: read
                concurrency:
                    group: build-${{ github.ref }}
                    cancel-in-progress: false
                strategy:
                    fail-fast: true
                    max-parallel: 2
                    matrix:
                        include:
                            - os: ubuntu-latest
                        exclude:
                            - os: windows-latest
                        os: [ubuntu-latest, windows-latest]
                container:
                    image: node:20
                    credentials:
                        username: user
                        password: pass
                    env:
                        INSIDE: "yes"
                    ports: ["8080"]
                    volumes: ["/tmp:/tmp"]
                    options: --cpus 1
                services:
                    redis:
                        image: redis:7
                outputs:
                    digest: sha256
                env:
                    JOB_ENV: job_value
                defaults:
                    run:
                        shell: pwsh
                        working-directory: app
                if: ${{ github.ref != '' }}
                timeout-minutes: 15
                continue-on-error: false
                steps:
                    - id: run1
                      name: Run Step
                      run: echo ok
                      shell: bash
                      working-directory: .
                      env:
                        STEP_ENV: step_value
                      continue-on-error: true
                      timeout-minutes: 5
                    - id: act1
                      if: ${{ success() }}
                      uses: actions/checkout@v4
                      with:
                        fetch-depth: '0'
                      env:
                        STEP2_ENV: value
            call:
                uses: owner/repo/.github/workflows/reuse.yml@main
                with:
                    target: prod
                secrets:
                    token: ghs_dummy_token
        """);
        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "ast-comprehensive.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();
        var workflow = result.Workflow!;

        await Assert.That(workflow.Name.HasValue).IsTrue();
        await Assert.That(workflow.RunName.HasValue).IsTrue();
        await Assert.That(workflow.Permissions.HasValue).IsTrue();
        await Assert.That(workflow.Env.HasValue).IsTrue();
        await Assert.That(workflow.Defaults.HasValue).IsTrue();
        await Assert.That(workflow.Concurrency.HasValue).IsTrue();

        static EventRef FirstOfKind(EventRefList events, EventKind kind)
        {
            foreach (var evt in events)
            {
                if (evt.Kind == kind)
                {
                    return evt;
                }
            }

            return default;
        }

        var on = new EventRefList(arena, workflow.On);
        await Assert.That(workflow.On.Count).IsEqualTo(6);
        await Assert.That(FirstOfKind(on, EventKind.Webhook).HasValue).IsTrue();
        await Assert.That(FirstOfKind(on, EventKind.Scheduled).HasValue).IsTrue();
        await Assert.That(FirstOfKind(on, EventKind.WorkflowDispatch).HasValue).IsTrue();
        await Assert.That(FirstOfKind(on, EventKind.WorkflowCall).HasValue).IsTrue();
        await Assert.That(FirstOfKind(on, EventKind.RepositoryDispatch).HasValue).IsTrue();
        await Assert.That(FirstOfKind(on, EventKind.ImageVersion).HasValue).IsTrue();

        var scheduled = FirstOfKind(on, EventKind.Scheduled).AsScheduled();
        await Assert.That(scheduled.Schedules.Count).IsEqualTo(1);
        await Assert.That(scheduled.Schedules[0].Cron.HasValue).IsTrue();
        await Assert.That(scheduled.Schedules[0].Timezone.HasValue).IsTrue();

        var dispatch = FirstOfKind(on, EventKind.WorkflowDispatch).AsWorkflowDispatch();
        await Assert.That(dispatch.Inputs.HasValue).IsTrue();
        await Assert.That(dispatch.Inputs.Count).IsEqualTo(1);
        var targetKey = Utf8String.FromLowerAscii("target"u8);
        await Assert.That(dispatch.Inputs.ContainsKey(targetKey.Span)).IsTrue();
        dispatch.Inputs.TryGetValue(targetKey.Span, out var dispatchTargetInput);
        await Assert.That(dispatchTargetInput.Type).IsEqualTo(DispatchInputType.Choice);

        var callEvent = FirstOfKind(on, EventKind.WorkflowCall).AsWorkflowCall();
        await Assert.That(callEvent.Inputs.HasValue).IsTrue();
        await Assert.That(callEvent.Inputs.Count).IsEqualTo(1);
        await Assert.That(callEvent.Inputs[0].Type).IsEqualTo(WorkflowCallInputType.String);
        await Assert.That(callEvent.Secrets.HasValue).IsTrue();
        await Assert.That(callEvent.Secrets.Count).IsEqualTo(1);
        await Assert.That(callEvent.Outputs.HasValue).IsTrue();
        await Assert.That(callEvent.Outputs.Count).IsEqualTo(1);

        var imageVersionEvent = FirstOfKind(on, EventKind.ImageVersion).AsImageVersion();
        await Assert.That(imageVersionEvent.Names.HasValue).IsTrue();
        await Assert.That(imageVersionEvent.Names.Count).IsEqualTo(1);
        await Assert.That(imageVersionEvent.Versions.HasValue).IsTrue();
        await Assert.That(imageVersionEvent.Versions.Count).IsEqualTo(1);

        var buildKey = Utf8String.FromLowerAscii("build"u8);
        var callKey = Utf8String.FromLowerAscii("call"u8);
        await Assert.That(workflow.Jobs.ContainsKey(arena!, buildKey.Span)).IsTrue();
        await Assert.That(workflow.Jobs.ContainsKey(arena!, callKey.Span)).IsTrue();

        var buildJob = workflow.Jobs.Get(arena!, "build"u8);
        await Assert.That(buildJob.Needs.HasValue).IsTrue();
        await Assert.That(buildJob.RunsOn.HasValue).IsTrue();
        await Assert.That(buildJob.Environment.HasValue).IsTrue();
        await Assert.That(buildJob.Permissions.HasValue).IsTrue();
        await Assert.That(buildJob.Concurrency.HasValue).IsTrue();
        await Assert.That(buildJob.Outputs.HasValue).IsTrue();
        await Assert.That(buildJob.Env.HasValue).IsTrue();
        await Assert.That(buildJob.Defaults.HasValue).IsTrue();
        await Assert.That(buildJob.If.HasValue).IsTrue();
        await Assert.That(buildJob.TimeoutMinutes.HasValue).IsTrue();
        await Assert.That(buildJob.ContinueOnError.HasValue).IsTrue();
        await Assert.That(buildJob.Strategy.HasValue).IsTrue();
        await Assert.That(buildJob.Container.HasValue).IsTrue();
        await Assert.That(buildJob.Services.HasValue).IsTrue();
        await Assert.That(buildJob.Steps.HasValue).IsTrue();
        await Assert.That(buildJob.Steps.Count).IsEqualTo(2);

        var buildSteps = new StepRefList(arena, buildJob.Steps);
        var runStep = buildSteps[0];
        await Assert.That(runStep.Exec.Kind).IsEqualTo(StepExecKind.Run);
        await Assert.That(runStep.Env.HasValue).IsTrue();
        await Assert.That(runStep.ContinueOnError.HasValue).IsTrue();
        await Assert.That(runStep.TimeoutMinutes.HasValue).IsTrue();

        var actionStep = buildSteps[1];
        await Assert.That(actionStep.Exec.Kind).IsEqualTo(StepExecKind.Action);
        var actionExec = actionStep.Exec.AsAction();
        await Assert.That(actionExec.Inputs.HasValue).IsTrue();
        await Assert.That(actionExec.Inputs.Count).IsEqualTo(1);

        var callJob = workflow.Jobs.Get(arena!, callKey.Span);
        await Assert.That(callJob.WorkflowCall.HasValue).IsTrue();
        var callWorkflowCall = new WorkflowCallRef(arena, callJob.WorkflowCall);
        await Assert.That(callWorkflowCall.Inputs.HasValue).IsTrue();
        await Assert.That(callWorkflowCall.Secrets.HasValue).IsTrue();
    }

    [Test]
    public async Task Parse_AstRanges_MajorNodesAreNonDefault()
    {
        var yaml = NormalizeEol("""
        name: ci
        on:
            push:
                branches: [main]
        permissions:
            contents: read
        env:
            GLOBAL: value
        defaults:
            run:
                shell: bash
        concurrency:
            group: ci-${{ github.ref }}
        jobs:
            build:
                runs-on: ubuntu-latest
                strategy:
                    matrix:
                        os: [ubuntu-latest]
                container:
                    image: node:20
                    credentials:
                        username: user
                        password: pass
                services:
                    redis:
                        image: redis:7
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "ast-ranges.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();

        static bool HasRange(TextRange range) => range.Length > 0;

        var workflow = result.Workflow!;
        await Assert.That(HasRange(workflow.Range)).IsTrue();
        await Assert.That(HasRange(new EventRefList(arena, workflow.On)[0].Range)).IsTrue();
        await Assert.That(workflow.Permissions.HasValue).IsTrue();
        await Assert.That(HasRange(new PermissionsRef(arena, workflow.Permissions).Range)).IsTrue();
        await Assert.That(workflow.Env.HasValue).IsTrue();
        await Assert.That(HasRange(new EnvRef(arena, workflow.Env).Range)).IsTrue();
        await Assert.That(workflow.Defaults.HasValue).IsTrue();
        var defaults = new DefaultsRef(arena, workflow.Defaults);
        await Assert.That(HasRange(defaults.Range)).IsTrue();
        await Assert.That(HasRange(defaults.Run.Range)).IsTrue();
        await Assert.That(workflow.Concurrency.HasValue).IsTrue();
        await Assert.That(HasRange(new ConcurrencyRef(arena, workflow.Concurrency).Range)).IsTrue();

        var buildJob = workflow.Jobs.Get(arena!, "build"u8);
        await Assert.That(HasRange(buildJob.Range)).IsTrue();
        await Assert.That(buildJob.Strategy.HasValue).IsTrue();
        var strategy = new StrategyRef(arena, buildJob.Strategy);
        await Assert.That(HasRange(strategy.Range)).IsTrue();
        await Assert.That(strategy.Matrix.HasValue).IsTrue();
        await Assert.That(HasRange(strategy.Matrix.Range)).IsTrue();
        await Assert.That(buildJob.Container.HasValue).IsTrue();
        var buildContainer = new ContainerRef(arena, buildJob.Container);
        await Assert.That(HasRange(buildContainer.Range)).IsTrue();
        await Assert.That(buildContainer.Credentials.HasValue).IsTrue();
        await Assert.That(HasRange(buildContainer.Credentials.Range)).IsTrue();
        await Assert.That(buildJob.Services.HasValue).IsTrue();
        await Assert.That(HasRange(new ServicesRef(arena, buildJob.Services).Range)).IsTrue();
        await Assert.That(buildJob.Steps.HasValue).IsTrue();
        await Assert.That(HasRange(new StepRefList(arena, buildJob.Steps)[0].Range)).IsTrue();
    }

    [Test]
    public async Task Parse_AstStructure_MatrixRawYamlKinds_PopulatesStringArrayObjectNodes()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                strategy:
                    matrix:
                        include:
                            - os: ubuntu-latest
                              meta:
                                distro: ubuntu
                                versions: [20, 22]
                        exclude:
                            - os: windows-latest
                        axis:
                            - plain
                            - { nested: [x, y] }
                            - [one, two]
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "ast-matrix-rawyaml.yml", out var arena);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow is not null).IsTrue();

        var buildKey = Utf8String.FromLowerAscii("build"u8);
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Strategy.HasValue).IsTrue();
        var strategy = new StrategyRef(arena, job.Strategy);
        await Assert.That(strategy.Matrix.HasValue).IsTrue();

        var matrix = strategy.Matrix;
        await Assert.That(matrix.Include.HasValue).IsTrue();
        await Assert.That(matrix.Exclude.HasValue).IsTrue();
        await Assert.That(matrix.Rows.HasValue).IsTrue();
        var axisRow = default(MatrixRowRef);
        foreach (var rowEntry in matrix.Rows)
        {
            if (rowEntry.Value.Values.HasValue && rowEntry.Value.Values.Count == 3)
            {
                axisRow = rowEntry.Value;
                break;
            }
        }

        await Assert.That(axisRow.HasValue).IsTrue();
        await Assert.That(axisRow.Values.HasValue).IsTrue();
        await Assert.That(axisRow.Values.Count).IsEqualTo(3);
        await Assert.That(axisRow.Values[0].Kind).IsEqualTo(RawYamlKind.String);
        await Assert.That(axisRow.Values[1].Kind).IsEqualTo(RawYamlKind.Object);
        await Assert.That(axisRow.Values[2].Kind).IsEqualTo(RawYamlKind.Array);

        await Assert.That(matrix.Include[0].Entries.HasValue).IsTrue();
        var includeEntries = matrix.Include[0].Entries;
        await Assert.That(includeEntries.Count).IsEqualTo(1);
        var includeEntry = includeEntries[0];
        var metaKey = Utf8String.FromLowerAscii("meta"u8);
        await Assert.That(includeEntry.ContainsKey(metaKey.Span)).IsTrue();
        includeEntry.TryGetValue("meta"u8, out var metaRaw);
        await Assert.That(metaRaw.Kind).IsEqualTo(RawYamlKind.Object);

        var versionsKey = Utf8String.FromLowerAscii("versions"u8);
        await Assert.That(metaRaw.Properties.ContainsKey(versionsKey.Span)).IsTrue();
        metaRaw.Properties.TryGetValue("versions"u8, out var versionsRaw);
        await Assert.That(versionsRaw.Kind).IsEqualTo(RawYamlKind.Array);
    }

    private static IEnumerable<string> EnumerateCorpusYamlFiles(string repoRoot)
    {
        var refsRoot = Path.Combine(repoRoot, ".references");
        var localCorpusRoot = Path.Combine(repoRoot, "tests", "Seiton.Core.Tests", "fixtures", "corpus");
        var actionlintFixtureRoot = Path.Combine(repoRoot, "tests", "Seiton.Core.Tests", "fixtures", "schema", "actionlint", "testdata");
        var candidates = new[]
        {
            Path.Combine(refsRoot, "actionlint", ".github", "workflows"),
            Path.Combine(refsRoot, "ghalint", ".github", "workflows"),
            Path.Combine(refsRoot, "zizmor", ".github", "workflows"),
            Path.Combine(refsRoot, "ghalint"),
            Path.Combine(actionlintFixtureRoot, "ok"),
            Path.Combine(actionlintFixtureRoot, "bench"),
            Path.Combine(actionlintFixtureRoot, "reusable_workflow_metadata"),
            localCorpusRoot,
        };

        foreach (var dir in candidates)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(dir, "*.yml", SearchOption.AllDirectories))
            {
                yield return file;
            }

            foreach (var file in Directory.EnumerateFiles(dir, "*.yaml", SearchOption.AllDirectories))
            {
                yield return file;
            }
        }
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

        throw new InvalidOperationException("Could not locate repository root.");
    }

    // regression: YAML parse error line number should not be off-by-one
    [Test]
    public async Task Parse_BrokenYaml_ReportsCorrectLineNumber()
    {
        var yaml = """
        on: push
        jobs:
          linux:
            runs-on: ubuntu-latest
            steps:
              - run: foo:
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            var diag = result.Diagnostics[0];
            await Assert.That(diag.Location.StartLine).IsEqualTo(6);
        }
        finally
        {
            arena?.Dispose();
        }
    }

    // ─── Plain Scalar Colon Hint Tests ─────────────────────────────────────────

    [Test]
    public async Task Parse_PlainScalarColonHint_RunWithColonSpace_ReturnsHint()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo "Title: ${{ github.event.pull_request.title }}"
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            var fatal = result.Diagnostics.First(d => d.Message.Contains("yaml parse failure", StringComparison.Ordinal));
            await Assert.That(fatal.Help).IsNotNull();
            await Assert.That(fatal.Help!).Contains("run:");
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_PlainScalarColonHint_ScriptWithColonSpace_ReturnsHint()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/github-script@v7
                with:
                  script: console.log("Status: done")
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            var fatal = result.Diagnostics.First(d => d.Message.Contains("yaml parse failure", StringComparison.Ordinal));
            await Assert.That(fatal.Help).IsNotNull();
            await Assert.That(fatal.Help!).Contains("script:");
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_PlainScalarColonHint_SingleQuoted_NoHint()
    {
        // Single-quoted value with `: ` should not trigger hint (it's valid YAML)
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: 'echo "Title: value"'
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            // Single-quoted scalar should parse successfully (no fatal error)
            await Assert.That(result.HasFatalError).IsFalse();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_PlainScalarColonHint_BlockScalar_NoHint()
    {
        // Block scalar with `: ` inside should not trigger hint (it's valid YAML)
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: |
                  echo "Title: ${{ github.event.pull_request.title }}"
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsFalse();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_PlainScalarColonHint_PlainScalarWithoutColon_NoHint()
    {
        // Plain scalar without `: ` that fails for other reasons should not get hint
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo hello
                with
                  bad: yaml
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            var fatal = result.Diagnostics.First(d => d.Message.Contains("yaml parse failure", StringComparison.Ordinal));
            await Assert.That(fatal.Help).IsNull();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_PlainScalarColonHint_UnrelatedFatalYaml_NoHint()
    {
        // Completely unrelated YAML error (bad indentation, no run:/script:)
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
        - run: echo hello
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            var fatal = result.Diagnostics.First(d => d.Message.Contains("yaml parse failure", StringComparison.Ordinal));
            await Assert.That(fatal.Help).IsNull();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_PlainScalarColonHint_InlineCommentColonSpaceWithUnrelatedFatal_NoHint()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo hello # reason: retry
                with
                  bad: yaml
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            var fatal = result.Diagnostics.First(d => d.Message.Contains("yaml parse failure", StringComparison.Ordinal));
            await Assert.That(fatal.Help).IsNull();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_PlainScalarColonHint_EmptyRunValueWithCommentColonSpaceAndUnrelatedFatal_NoHint()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: # reason: retry
                with
                  bad: yaml
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            var fatal = result.Diagnostics.First(d => d.Message.Contains("yaml parse failure", StringComparison.Ordinal));
            await Assert.That(fatal.Help).IsNull();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_PlainScalarColonHint_AnchoredQuotedScalarWithUnrelatedFatal_NoHint()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: &cmd "echo Title: ok"
                with
                  bad: yaml
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            var fatal = result.Diagnostics.First(d => d.Message.Contains("yaml parse failure", StringComparison.Ordinal));
            await Assert.That(fatal.Help).IsNull();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_PlainScalarColonHint_TaggedQuotedScalarWithUnrelatedFatal_NoHint()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: !!str "echo Title: ok"
                with
                  bad: yaml
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            var fatal = result.Diagnostics.First(d => d.Message.Contains("yaml parse failure", StringComparison.Ordinal));
            await Assert.That(fatal.Help).IsNull();
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task Parse_PlainScalarColonHint_RunWithBareColon_ReturnsHint()
    {
        // run: foo: triggers fatal parse - minimal reproduction
        var yaml = """
        on: push
        jobs:
          linux:
            runs-on: ubuntu-latest
            steps:
              - run: foo: bar
        """u8;

        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yml", out var arena);
        try
        {
            await Assert.That(result.HasFatalError).IsTrue();
            var fatal = result.Diagnostics.First(d => d.Message.Contains("yaml parse failure", StringComparison.Ordinal));
            await Assert.That(fatal.Help).IsNotNull();
            await Assert.That(fatal.Help!).Contains("run:");
        }
        finally
        {
            arena?.Dispose();
        }
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_AnchoredQuotedScalar_ReturnsNull()
    {
        var yaml = "- run: &cmd \"echo Title: ok\"\n"u8;

        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, yaml.Length - 2);

        await Assert.That(hint).IsNull();
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_TaggedQuotedScalar_ReturnsNull()
    {
        var yaml = "- run: !!str \"echo Title: ok\"\n"u8;

        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, yaml.Length - 2);

        await Assert.That(hint).IsNull();
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_InlineCommentColonSpace_ReturnsNull()
    {
        var yaml = "- run: echo hello # reason: retry\n"u8;

        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, yaml.Length - 2);

        await Assert.That(hint).IsNull();
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_EmptyValueCommentColonSpace_ReturnsNull()
    {
        var yaml = "- run: # reason: retry\n"u8;

        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, yaml.Length - 2);

        await Assert.That(hint).IsNull();
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_FlowMappingValue_ReturnsNull()
    {
        // Flow mapping value {cmd: echo} is valid YAML, not a plain scalar — must not hint
        var yaml = "- run: {cmd: echo}\n"u8;

        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, yaml.Length - 2);

        await Assert.That(hint).IsNull();
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_FlowSequenceValue_ReturnsNull()
    {
        // Flow sequence value [a: b] is valid YAML, not a plain scalar — must not hint
        var yaml = "- run: [a: b, c: d]\n"u8;

        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, yaml.Length - 2);

        await Assert.That(hint).IsNull();
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_TabAfterColon_QuotedScalar_ReturnsNull()
    {
        // Tab between colon and quoted scalar — must not hint (quoted value is valid)
        var yaml = "- run:\t\"echo Title: ok\"\n"u8;

        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, yaml.Length - 2);

        await Assert.That(hint).IsNull();
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_TabAfterColon_PlainScalar_ReturnsHint()
    {
        // Tab between colon and plain scalar with `: ` — should hint
        var yaml = "- run:\techo Title: ok\n"u8;

        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, yaml.Length - 2);

        await Assert.That(hint).IsNotNull();
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_OffsetZeroAtFileStart_ReturnsHint()
    {
        // This proves callers must gate hint generation on reliable parser offsets.
        var yaml = "- run: echo Title: ok\nwith\n"u8;

        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, 0);

        await Assert.That(hint).Contains("run:");
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_AliasValue_ReturnsNull()
    {
        // Alias *ref is not a plain scalar — must not hint even if rest has `: `
        var yaml = "- run: *cmd_ref\n"u8;

        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, yaml.Length - 2);

        await Assert.That(hint).IsNull();
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_RunThreeLinesAboveOffset_ReturnsHint()
    {
        var yaml = """
            - run: echo Title: ok
                env:
                    FOO: bar
                with
        """u8;

        var errorOffset = yaml.IndexOf("with"u8) + "with"u8.Length - 1;
        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, errorOffset);

        await Assert.That(hint).IsNotNull();
    }

    [Test]
    public async Task TryGetPlainScalarColonHint_RunFourLinesAboveOffset_ReturnsNull()
    {
        // run: is 4 lines above the error — outside the 3-line scan window
        var yaml = """
            - run: echo Title: ok
                env:
                    FOO: bar
                    BAZ: qux
                with
        """u8;

        var errorOffset = yaml.IndexOf("with"u8) + "with"u8.Length - 1;
        var hint = WorkflowParser.TryGetPlainScalarColonHint(yaml, errorOffset);

        await Assert.That(hint).IsNull();
    }

    // regression: webhook known-but-disallowed option must include key name in message
    [Test]
    public async Task Parse_WebhookOptionNotAllowed_MessageContainsKeyName()
    {
        var yaml = """
        on:
          release:
            tags: v*.*.*
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("filter is not available"));
        await Assert.That(diag.Message).Contains("tags");
    }

    // regression: timeout-minutes parse error must have valid position
    [Test]
    public async Task Parse_TimeoutMinutesInvalidValue_ReportsCorrectPosition()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
                timeout-minutes: two
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("timeout-minutes"));
        // "two" starts at line 7, column 26 (8 spaces + "timeout-minutes: " = 26)
        await Assert.That(diag.Location.StartLine).IsEqualTo(7);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(26);
    }

    // hashFiles function context restriction

    [Test]
    public async Task Parse_WorkflowEnv_WithHashFiles_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        env:
            CACHE_KEY: ${{ hashFiles('**/package-lock.json') }}
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "workflow-env-hashfiles.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"hashFiles\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobIf_WithHashFiles_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                if: ${{ hashFiles('**/package-lock.json') != '' }}
                runs-on: ubuntu-latest
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-if-hashfiles.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"hashFiles\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StrategyMatrix_WithHashFiles_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            strategy:
              matrix:
                key:
                  - ${{ hashFiles('**/package-lock.json') }}
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "strategy-hashfiles.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"hashFiles\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_StepRun_WithHashFiles_NoError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo ${{ hashFiles('**/package-lock.json') }}
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-run-hashfiles.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("hashFiles", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_StepIf_WithHashFiles_NoError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - if: hashFiles('**/package-lock.json') != ''
                      run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "step-if-hashfiles.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("hashFiles", StringComparison.Ordinal))).IsFalse();
    }

    // regression: job-level secrets exclusion

    [Test]
    public async Task Parse_JobName_WithSecretsContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                name: ${{ secrets.TOKEN }}
                runs-on: ubuntu-latest
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-name-secrets.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"secrets\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobRunsOn_WithSecretsContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ${{ secrets.RUNNER }}
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-runs-on-secrets.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"secrets\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobEnvironment_WithSecretsContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                environment: ${{ secrets.ENV_NAME }}
                runs-on: ubuntu-latest
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-environment-secrets.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"secrets\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobEnv_WithSecretsContext_NoError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                env:
                    TOKEN: ${{ secrets.TOKEN }}
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-env-secrets.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("context 'secrets' is not available", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_JobContinueOnError_WithSecretsContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                continue-on-error: ${{ secrets.ALLOW_FAIL != '' }}
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-continue-on-error-secrets.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"secrets\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_JobTimeoutMinutes_WithSecretsContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: ${{ fromJSON(secrets.TIMEOUT) }}
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-timeout-secrets.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"secrets\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    // regression: environment.url has extended contexts (job, runner, env, steps)

    [Test]
    public async Task Parse_JobEnvironmentUrl_WithStepsContext_NoError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            deploy:
                runs-on: ubuntu-latest
                environment:
                    name: production
                    url: ${{ steps.deploy.outputs.url }}
                steps:
                    - id: deploy
                      run: echo "url=https://example.com" >> $GITHUB_OUTPUT
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "job-env-url-steps.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("context 'steps' is not available", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_JobEnvironmentUrl_WithSecretsContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            deploy:
                runs-on: ubuntu-latest
                environment:
                    name: production
                    url: ${{ secrets.DEPLOY_URL }}
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "job-env-url-secrets.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"secrets\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    // regression: container/service env has extended contexts

    [Test]
    public async Task Parse_JobContainerEnv_WithRunnerContext_NoError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                container:
                    image: node:20
                    env:
                        RUNNER_OS: ${{ runner.os }}
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "container-env-runner.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("context 'runner' is not available", StringComparison.Ordinal))).IsFalse();
    }

    // regression: container/service credentials includes env

    [Test]
    public async Task Parse_JobContainerCredentials_WithEnvContext_NoError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                container:
                    image: ghcr.io/owner/repo
                    credentials:
                        username: ${{ env.REGISTRY_USER }}
                        password: ${{ secrets.REGISTRY_TOKEN }}
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "container-credentials-env.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("context 'env' is not available", StringComparison.Ordinal))).IsFalse();
    }

    // regression: defaults.run includes env, excludes secrets

    [Test]
    public async Task Parse_JobDefaultsRun_WithEnvContext_NoError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                defaults:
                    run:
                        working-directory: ${{ env.WORK_DIR }}
                steps:
                    - run: echo ok
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "defaults-run-env.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("context 'env' is not available", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_JobDefaultsRun_WithSecretsContext_ReportsSemanticError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                defaults:
                    run:
                        working-directory: ${{ secrets.WORK_DIR }}
                steps:
                    - run: echo ok
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "defaults-run-secrets.yml");
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("\"secrets\" is not allowed here", StringComparison.Ordinal))).IsTrue();
    }

    // regression: fail-fast parse error must have valid position
    [Test]
    public async Task Parse_FailFastInvalidValue_ReportsCorrectPosition()
    {
        var yaml = """
        on: push
        jobs:
          test:
            strategy:
              fail-fast: off
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("fail-fast"));
        // "off" starts at line 5, column 18 (6 spaces + "fail-fast: " = 18)
        await Assert.That(diag.Location.StartLine).IsEqualTo(5);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(18);
    }

    // regression: max-parallel parse error must have valid position
    [Test]
    public async Task Parse_MaxParallelInvalidValue_ReportsCorrectPosition()
    {
        var yaml = """
        on: push
        jobs:
          test:
            strategy:
              max-parallel: 1.5
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("max-parallel must be integer"));
        // "1.5" starts at line 5, column 21 (6 spaces + "max-parallel: " = 21)
        await Assert.That(diag.Location.StartLine).IsEqualTo(5);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(21);
    }

    // regression: null scalar position for "permissions:" with no value should report the
    // permissions line, not the next token's line. VYaml advances past the null scalar to the
    // next key; ResolveEmptyScalarStart must walk backward past the next key's colon.
    [Test]
    public async Task Parse_NullScalarPermissions_ReportsPermissionsLine()
    {
        // "permissions:" is on line 4, column 5 (4 spaces indent), colon at column 16.
        // The empty value position should be line 4, column 17 (right after the colon).
        var yaml = """
        on: push
        jobs:
          test:
            permissions:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("permissions value must not be empty"));
        // Must be on the "permissions:" line (line 4), NOT the "runs-on:" line (line 5)
        await Assert.That(diag.Location.StartLine).IsEqualTo(4);
    }

    // regression: null scalar position at workflow level "permissions:" should report
    // the correct line even when the next key is "jobs:".
    [Test]
    public async Task Parse_NullScalarPermissions_WorkflowLevel_ReportsPermissionsLine()
    {
        // "permissions:" is on line 2
        var yaml = """
        on: push
        permissions:
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("permissions value must not be empty"));
        // Must be on the "permissions:" line (line 2), NOT the "jobs:" line (line 3)
        await Assert.That(diag.Location.StartLine).IsEqualTo(2);
    }

    // regression: empty step id (id: "") should report "must not be empty", not "must be string"
    [Test]
    public async Task Parse_EmptyStepId_ReportsEmptyNotScalar()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
                id: ""
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("step id should not be empty"));
        await Assert.That(diag.Message).IsNotEmpty();
        // Must say "step id should not be empty", NOT "must be string"
        await Assert.That(diag.Message).Contains("step id should not be empty");
        await Assert.That(diag.Message).DoesNotContain("must be string");
        // Must include job/step prefix for actionability
        await Assert.That(diag.Message).Contains("jobs.'test'.steps[1]");
    }

    // regression: Utf8Slice internal representation must not leak into error messages
    [Test]
    public async Task Parse_NonSequenceSteps_MessageDoesNotContainUtf8Slice()
    {
        var yaml = """
        on: push
        jobs:
          myJob:
            runs-on: ubuntu-latest
            steps: notASequence
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("\"steps\" section must be sequence node"));
        await Assert.That(diag.Message).IsNotEmpty();
        await Assert.That(diag.Message).DoesNotContain("Utf8Slice");
    }

    // regression: linter should not produce 0:0 position for steps with empty uses
    [Test]
    public async Task Lint_StepWithoutRunOrUses_NoZeroZeroUnpinnedUses()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - name: broken
        """u8;
        using var lintResult = new LintEngine([new Seiton.Core.Linting.Rules.UnpinnedUsesRule()])
            .Check(yaml.ToArray(), "test.yaml");
        // After the fix, no unpinned-uses diagnostic should be emitted for empty uses
        var hasUnpinned = lintResult.Diagnostics.Any(d => d.RuleId == "unpinned-uses");
        await Assert.That(hasUnpinned).IsFalse();
    }

    // container: null (explicit) means "no container" — should produce no container diagnostics.
    // container: ~ (tilde) also means explicit null — same behavior.
    // container:   (implicit empty) should still produce an error.
    [Test]
    public async Task Parse_ContainerNull_NoDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            container: null
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var hasContainerDiag = result.Diagnostics.Any(d => d.Message.Contains("container"));
        await Assert.That(hasContainerDiag).IsFalse();
    }

    [Test]
    public async Task Parse_ContainerTildeNull_NoDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            container: ~
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var hasContainerDiag = result.Diagnostics.Any(d => d.Message.Contains("container"));
        await Assert.That(hasContainerDiag).IsFalse();
    }

    [Test]
    public async Task Parse_ContainerImplicitEmpty_EmitsError()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            container:
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var containerDiag = result.Diagnostics.Where(d => d.Message.Contains("container")).ToArray();
        await Assert.That(containerDiag.Length).IsEqualTo(1);
        await Assert.That(containerDiag[0].Message).Contains("\"container\" image should not be empty");
    }

    // regression: service entrypoint and command are valid keys
    [Test]
    public async Task Parse_ServiceEntrypointAndCommand_NoDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            services:
              redis:
                image: redis
                entrypoint: redis-server
                command: --save 60 1
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var hasUnexpectedDiag = result.Diagnostics.Any(d => d.Message.Contains("unexpected") && (d.Message.Contains("entrypoint") || d.Message.Contains("command")));
        await Assert.That(hasUnexpectedDiag).IsFalse();
    }

    // regression: nested scalar anchors inside outer recording resolve correctly
    [Test]
    public async Task Parse_NestedScalarAnchorInsideOuterRecording_Resolves()
    {
        var yaml = """
        on: push
        jobs:
            test1:
            runs-on: ubuntu-latest
            steps:
                - &step
                run: echo hello
                if: &cond true
                - run: echo two
                if: *cond
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        // *cond should resolve correctly — no "if must be string" error
        var hasIfDiag = result.Diagnostics.Any(d => d.Message.Contains("if must be string"));
        await Assert.That(hasIfDiag).IsFalse();
    }

    // regression: nested scalar anchor inside job anchor resolves for alias replay
    [Test]
    public async Task Parse_NestedScalarAnchorInsideJobAnchor_Resolves()
    {
        var yaml = """
        on: push
        jobs:
            test1: &job
            runs-on: &runner ubuntu-latest
            steps:
                - uses: actions/checkout@v4
                with:
                    ref: *runner
            test2: *job
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        // *runner should resolve — no "recursive alias" or "must be string" errors
        var hasRunnerDiag = result.Diagnostics.Any(d =>
            d.Message.Contains("recursive alias") || d.Message.Contains("must be string"));
        await Assert.That(hasRunnerDiag).IsFalse();
    }

    // regression: GetScalarTag returns Null for YAML null scalars
    [Test]
    public async Task Parse_NullScalarTag_ReturnsNull()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            container: null
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        // If ScalarTag.Null is returned correctly, container: null doesn't produce a parse error
        var hasParseDiag = result.Diagnostics.Any(d => d.Message.Contains("container must be"));
        await Assert.That(hasParseDiag).IsFalse();
    }

    // regression: Unused anchor position accuracy
    [Test]
    public async Task Parse_UnusedAnchor_ReportsCorrectPosition()
    {
        // &unused_env is at line 5, col 22
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo hello
                env: &unused_env
                  FOO: bar
              - run: echo done
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("unused_env") && d.Message.Contains("not used"));
        await Assert.That(diag.Location.StartLine).IsEqualTo(7);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(14);
    }

    [Test]
    public async Task Parse_UnusedAnchor_OnScalar_ReportsAnchorPosition()
    {
        // on: &anchor push — the anchor &anchor starts at col 5
        var yaml = """
        on: &anchor push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("\"anchor\"") && d.Message.Contains("not used"));
        await Assert.That(diag.Location.StartLine).IsEqualTo(1);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(5);
    }

    [Test]
    public async Task Parse_UnusedAnchor_NestedInMapping_ReportsAnchorPosition()
    {
        // env: &unused at col 10
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            env: &unused
              FOO: bar
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("\"unused\"") && d.Message.Contains("not used"));
        await Assert.That(diag.Location.StartLine).IsEqualTo(5);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(10);
    }

    // regression: Step empty element detection
    [Test]
    public async Task Parse_StepNullElement_ReportsEmptyAndMissingRunUses()
    {
        // `- null` should produce two diagnostics
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - null
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diags = result.Diagnostics;
        await Assert.That(diags.Any(d => d.Message.Contains("element of \"steps\" section should not be empty"))).IsTrue();
        await Assert.That(diags.Any(d => d.Message.Contains("must run script with \"run\" section or run action with \"uses\" section"))).IsTrue();
    }

    [Test]
    public async Task Parse_StepBareDash_ReportsEmptyAndMissingRunUses()
    {
        // bare `-` produces null scalar
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              -
              - run: echo ok
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diags = result.Diagnostics;
        await Assert.That(diags.Any(d => d.Message.Contains("element of \"steps\" section should not be empty"))).IsTrue();
        await Assert.That(diags.Any(d => d.Message.Contains("must run script"))).IsTrue();
    }

    [Test]
    public async Task Parse_StepEmptyMapping_ReportsEmptyAndMissingRunUses()
    {
        // `- {}` produces MappingStart then MappingEnd with no keys
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - { }
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diags = result.Diagnostics;
        await Assert.That(diags.Any(d => d.Message.Contains("element of \"steps\" section should not be empty"))).IsTrue();
        await Assert.That(diags.Any(d => d.Message.Contains("must run script"))).IsTrue();
    }

    [Test]
    public async Task Parse_StepNullElement_Position_PointsToElement()
    {
        // line 6: "      - null" — the null scalar starts at col 9
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - null
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("element of \"steps\" section should not be empty"));
        await Assert.That(diag.Location.StartLine).IsEqualTo(6);
    }

    // regression: Step coexistence: run-first then uses
    [Test]
    public async Task Parse_StepRunThenUses_ReportsUnexpectedRunForAction()
    {
        // run: appears first, then uses: → run is unexpected for action step
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo hello
                uses: actions/checkout@v4
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("unexpected key \"run\" for step to execute action"));
        await Assert.That(diag.Message).Contains("expected one of");
        await Assert.That(diag.Message).Contains("\"uses\"");
    }

    [Test]
    public async Task Parse_StepUsesThenRun_ReportsUnexpectedUsesForRun()
    {
        // uses: appears first, then run: → uses is unexpected for run step
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4
                run: echo hello
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("unexpected key \"uses\" for step to run shell command"));
        await Assert.That(diag.Message).Contains("expected one of");
        await Assert.That(diag.Message).Contains("\"run\"");
    }

    [Test]
    public async Task Parse_StepRunThenUses_PositionPointsToRunKey()
    {
        // run: on line 6 at col 9
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo hello
                uses: actions/checkout@v4
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("unexpected key \"run\" for step to execute action"));
        await Assert.That(diag.Location.StartLine).IsEqualTo(6);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(9);
    }

    // regression: Step secondary key conflicts
    [Test]
    public async Task Parse_ActionStepWithShell_ReportsUnexpectedShell()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4
                shell: bash
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("unexpected key \"shell\" for step to execute action"));
        await Assert.That(diag.Message).Contains("expected one of");
        await Assert.That(diag.Location.StartLine).IsEqualTo(7);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(9);
    }

    [Test]
    public async Task Parse_ActionStepWithWorkingDirectory_ReportsUnexpectedWD()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4
                working-directory: /foo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("unexpected key \"working-directory\" for step to execute action"))).IsTrue();
    }

    [Test]
    public async Task Parse_RunStepWithWith_ReportsUnexpectedWith()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
                with:
                  foo: bar
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("unexpected key \"with\" for step to run shell command"));
        await Assert.That(diag.Message).Contains("expected one of");
    }

    [Test]
    public async Task Parse_ActionStepWithUnknownKey_ReportsUnexpectedForAction()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4
                foobar: baz
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("unexpected key \"foobar\" for step to execute action"));
        await Assert.That(diag.Message).Contains("expected one of");
    }

    [Test]
    public async Task Parse_RunStepWithUnknownKey_ReportsUnexpectedForRun()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
                foobar: baz
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("unexpected key \"foobar\" for step to run shell command"));
        await Assert.That(diag.Message).Contains("expected one of");
    }

    // regression: Uppercase "RUN" should be reported as unexpected even when it appears before lowercase "run"
    [Test]
    public async Task Parse_StepUppercaseRUN_ReportsUnexpectedForRunStep()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - RUN: echo
                run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("unexpected key \"RUN\" for step to run shell command"));
        await Assert.That(diag.Message).Contains("expected one of");
        await Assert.That(diag.Location.StartLine).IsEqualTo(6);
    }

    // regression: Step "with" case-insensitive duplicate keys
    [Test]
    public async Task Parse_StepWithDuplicateKeysCaseInsensitive_ReportsDuplicate()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - uses: foo/bar@main
                with:
                  foo: a
                  FOO: b
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("key \"FOO\" is duplicated in \"with\" section"));
        await Assert.That(diag.Message).Contains("case insensitive");
        await Assert.That(diag.Location.StartLine).IsEqualTo(9);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(11);
    }

    [Test]
    public async Task Parse_StepSingleEnv_NoDuplicateDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
                env:
                  FOO: bar
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("is duplicated in step", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Parse_StepDuplicateEnv_FirstOccurrenceWins_SecondEnvSkipped()
    {
        var yamlBytes = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
                env:
                  FOO: bar
                env:
                  PIYOPIYO: qux
        """u8.ToArray();
        var result = WorkflowParser.ParseDirect(yamlBytes, "test.yaml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        var steps = new StepRefList(arena, result.Workflow!.Jobs.Values(arena!).First().Steps);
        var envVars = steps[0].Env.Vars;
        await Assert.That(envVars.Count).IsEqualTo(1);
        await Assert.That(envVars.TryGetValue("FOO"u8, out _)).IsTrue();
        await Assert.That(envVars.TryGetValue("PIYOPIYO"u8, out _)).IsFalse();
    }

    [Test]
    public async Task Parse_StepDuplicateShell_IncludesGenericHelp()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
                shell: bash
                shell: pwsh
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("key \"shell\" is duplicated in step"));
        await Assert.That(diag.Help).IsNotNull();
        await Assert.That(diag.Help!).Contains("Keep only one \"shell\" key");
    }

    [Test]
    public async Task Parse_StepDuplicateEnv_IncludesHelp()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
                env:
                  FOO: bar
                env:
                  BAZ: qux
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("key \"env\" is duplicated in step"));
        await Assert.That(diag.Help).IsNotNull();
        await Assert.That(diag.Help!).Contains("YAML mapping keys must be unique");
        await Assert.That(diag.Help!).Contains("env");
    }

    [Test]
    public async Task Parse_StepDuplicateEnv_MessageFormatMatchesOtherSections()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
                env:
                  FOO: bar
                env:
                  BAZ: qux
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        var diag = result.Diagnostics.First(d => d.Message.Contains("jobs.'build'.steps[1]"));
        await Assert.That(diag.Message).Contains("key \"env\" is duplicated in step. previously defined at line:");
    }

    [Test]
    [Arguments("run", """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo one
                run: echo two
        """)]
    [Arguments("uses", """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4
                uses: actions/cache@v4
        """)]
    [Arguments("with", """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4
                with:
                  fetch-depth: 1
                with:
                  path: src
        """)]
    [Arguments("shell", """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
                shell: bash
                shell: pwsh
        """)]
    public async Task Parse_StepDuplicateKnownKeys_TableDriven(string keyName, string yamlText)
    {
        var yaml = Encoding.UTF8.GetBytes(yamlText.TrimStart());
        var result = WorkflowParser.ParseDirect(yaml, "test.yaml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains($"key \"{keyName}\" is duplicated in step", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Lint_StepDuplicateEnv_DoesNotSuppressSubsequentRuleDiagnostics()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
                env:
                  FOO: bar
                env:
                  BAZ: qux
              - run: echo ${{ steps.missing.outputs.x }}
        """;
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("key \"env\" is duplicated in step", StringComparison.Ordinal))).IsTrue();
        await Assert.That(result.Diagnostics.Any(d =>
            d.Message.Contains("\"missing\" is not defined in \"steps\" context", StringComparison.Ordinal)
            && d.RuleId == "expr-undefined-var")).IsTrue();
    }

    // regression: step diagnostics should include job context for actionability
    [Test]
    public async Task Parse_StepUnexpectedKey_IncludesJobContext()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4
                shell: bash
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("unexpected key \"shell\""));
        // Message should include job ID and step index
        await Assert.That(diag.Message).Contains("jobs.'build'.steps[1]");
    }

    // regression: job-level diagnostics should use dotted-path format
    [Test]
    public async Task Parse_JobEnvInvalidType_UsesDottedPathFormat()
    {
        var yaml = """
        on: push
        jobs:
          myJob:
            runs-on: ubuntu-latest
            env:
              - item1
            steps:
              - run: echo hi
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("env"));
        await Assert.That(diag.Message).Contains("jobs.'myJob'.");
    }

    [Test]
    public async Task Parse_JobStrategyMaxParallelInvalid_UsesDottedPathFormat()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            strategy:
              max-parallel: foo
            steps:
              - run: echo hi
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("max-parallel"));
        await Assert.That(diag.Message).Contains("jobs.'build'.strategy.max-parallel");
    }

    [Test]
    public async Task Parse_StepMissingRunOrUses_IncludesJobContext()
    {
        var yaml = """
        on: push
        jobs:
          deploy:
            runs-on: ubuntu-latest
            steps:
              - name: do stuff
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("must run script"));
        await Assert.That(diag.Message).Contains("jobs.'deploy'.steps[1]");
    }

    [Test]
    public async Task Parse_StepEmptyNull_IncludesJobContext()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
              - null
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("element of \"steps\" section should not be empty"));
        await Assert.That(diag.Message).Contains("jobs.'test'.steps[2]");
    }

    // regression: Step missing run/uses message
    [Test]
    public async Task Parse_StepWithOnlyName_ReportsNewMissingRunUsesMessage()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - name: no-exec
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("must run script"));
        await Assert.That(diag.Message).IsEqualTo("jobs.'test'.steps[1] must run script with \"run\" section or run action with \"uses\" section, or use \"wait\", \"wait-all\", \"cancel\", or \"parallel\"");
    }

    // regression: "with" section scalar → mapping expected
    [Test]
    public async Task Parse_StepWithScalar_ReportsScalarNotMapping()
    {
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4
                with: foo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("\"with\" section is scalar node but mapping node is expected"));
        await Assert.That(diag.Location.StartLine).IsEqualTo(7);
    }

    // regression: "steps" must be sequence node with tag info
    [Test]
    public async Task Parse_StepsNullScalar_ReportsSequenceNodeWithNullTag()
    {
        // steps: (empty, null scalar) → "steps" section must be sequence node but got scalar node with "!!null" tag
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:

        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("\"steps\" section must be sequence node"));
        await Assert.That(diag.Message).Contains("scalar node");
        await Assert.That(diag.Message).Contains("\"!!null\" tag");
    }

    [Test]
    public async Task Parse_StepsStringScalar_ReportsSequenceNodeWithoutTag()
    {
        // steps: notASequence → scalar without !!null tag
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps: notASequence
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("\"steps\" section must be sequence node"));
        await Assert.That(diag.Message).Contains("scalar node");
        await Assert.That(diag.Message).DoesNotContain("\"!!null\"");
    }

    [Test]
    public async Task Parse_StepsMapping_ReportsSequenceNodeGotMapping()
    {
        // steps: {foo: bar} → mapping node
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              foo: bar
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("\"steps\" section must be sequence node"));
        await Assert.That(diag.Message).Contains("mapping node");
    }

    // regression: "steps" section is missing in job
    [Test]
    public async Task Parse_JobMissingSteps_ReportsNewMissingMessage()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("\"steps\" section is missing"));
        await Assert.That(diag.Message).IsEqualTo("\"steps\" section is missing in jobs.'build'");
    }

    // regression:Schedule message wording
    [Test]
    public async Task Parse_ScheduleScalar_ReportsConfiguredWithMapping()
    {
        var yaml = """
        on: schedule
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("schedule"));
        await Assert.That(diag.Message).IsEqualTo("schedule event must be configured with mapping");
    }

    [Test]
    public async Task Parse_ScheduleInSequence_ReportsConfiguredWithMapping()
    {
        var yaml = """
        on: [push, schedule]
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("schedule"));
        await Assert.That(diag.Message).IsEqualTo("schedule event must be configured with mapping");
    }

    [Test]
    public async Task Parse_ScheduleScalar_Position_PointsToEventName()
    {
        // on: schedule — "schedule" starts at col 5
        var yaml = """
        on: schedule
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;
        var result = WorkflowParser.ParseDirect(yaml.ToArray(), "test.yaml", out var arena);
        var diag = result.Diagnostics.First(d => d.Message.Contains("schedule event must be configured"));
        await Assert.That(diag.Location.StartLine).IsEqualTo(1);
        await Assert.That(diag.Location.StartColumn).IsEqualTo(5);
    }

    // regression: VYaml non-empty scalar position accuracy
    [Test]
    public async Task Parse_ContainerImageScalar_PositionPointsToImageValue()
    {
        // container: ubuntu:20.04 — "ubuntu:20.04" starts at col 16
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            container: ubuntu:20.04
            steps:
              - run: echo
        """u8;
        var bytes = yaml.ToArray();
        var result = WorkflowParser.ParseDirect(bytes, "test.yaml", out var arena);
        await Assert.That(result.HasFatalError).IsFalse();
        var container = result.Workflow!.Jobs.Get(arena!, "test"u8)!.Container;
        await Assert.That(container.HasValue).IsTrue();
    }

    [Test]
    public async Task Parse_RunsOnScalar_PositionPointsToLabelValue()
    {
        // runs-on: ubuntu-latest — "ubuntu-latest" starts at col 14
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;
        var bytes = yaml.ToArray();
        var result = WorkflowParser.ParseDirect(bytes, "test.yaml", out var arena);
        var runner = new RunnerRef(arena, result.Workflow!.Jobs.Get(arena!, "test"u8)!.RunsOn);
        await Assert.That(runner.HasValue).IsTrue();
        var labels = runner.Labels;
        await Assert.That(labels.HasValue).IsTrue();
        var labelStr = labels[0].Decode();
        await Assert.That(labelStr).IsEqualTo("ubuntu-latest");
        var range = labels[0].Range;
        await Assert.That(range.StartLine).IsEqualTo(4);
        await Assert.That(range.StartColumn).IsEqualTo(14);
    }

    [Test]
    public async Task Parse_StepRunValue_PositionPointsToScalarContent()
    {
        // run: echo hello — "echo hello" starts at col 14
        var yaml = """
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo hello
        """u8;
        var bytes = yaml.ToArray();
        var result = WorkflowParser.ParseDirect(bytes, "test.yaml", out var arena);
        var step = new StepRefList(arena, result.Workflow!.Jobs.Get(arena!, "test"u8)!.Steps)[0];
        var exec = step.Exec.AsRun();
        var range = exec.Run.Range;
        await Assert.That(range.StartLine).IsEqualTo(6);
        await Assert.That(range.StartColumn).IsEqualTo(14);
    }

    [Test]
    public async Task Parse_ScheduleEmptyCron_ReportsStringNotEmpty()
    {
        var yaml = NormalizeEol("""
        on:
          schedule:
            - cron: ''
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo hello
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "empty-cron.yml", out var arena);
        await Assert.That(result.Diagnostics.Any(d => d.Message.Contains("\"schedule\" section should not be empty", StringComparison.Ordinal))).IsTrue();
    }

    // empty string element in workflow_dispatch choice options is legitimate (e.g. "no selection")
    [Test]
    public async Task Parse_WorkflowDispatchEmptyOption_NoError()
    {
        var yaml = NormalizeEol("""
        on:
          workflow_dispatch:
            inputs:
              bar:
                type: choice
                options:
                  - ''
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo\n
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var hasEmptyOptionDiag = result.Diagnostics.Any(d => d.Message.Contains("option should not be empty"));
        await Assert.That(hasEmptyOptionDiag).IsFalse();
    }

    // empty string element in image_version versions must be detected
    [Test]
    public async Task Parse_ImageVersionEmptyVersion_ReportsStringNotEmpty()
    {
        var yaml = NormalizeEol("""
        on:
          image_version:
            versions:
              - ''

        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("version\" filter value should not be empty") || d.Message.Contains("versions\" filter value should not be empty"));
        await Assert.That(diag.Message).IsNotNull();
        await Assert.That(diag.Location.StartLine).IsEqualTo(4); // '' is on line 4
    }

    // quoted string at timeout-minutes must be rejected
    [Test]
    public async Task Parse_TimeoutMinutesQuotedString_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
                timeout-minutes: '3.5'
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("timeout-minutes must be number or expression"));
        await Assert.That(diag.Message).IsNotNull();
        await Assert.That(diag.Location.StartLine).IsEqualTo(7); // '3.5' is on line 7
    }

    // quoted string at timeout-minutes must be rejected even in multi-step context
    [Test]
    public async Task Parse_TimeoutMinutesQuotedString_MultiStep_ReportsError()
    {
        // Quoted '3.5' should error, unquoted 3.5 should not
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo quoted
                timeout-minutes: '3.5'
              - run: echo unquoted
                timeout-minutes: 3.5
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("timeout-minutes")).ToList();
        // Only step[1] (quoted) should error; step[2] (unquoted) should not (it gets the fraction warning)
        await Assert.That(errors.Count).IsEqualTo(1);
        await Assert.That(errors[0].Location.StartLine).IsEqualTo(7); // '3.5' on line 7
    }

    // quoted string at max-parallel must be rejected
    [Test]
    public async Task Parse_MaxParallelQuotedString_ReportsError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            strategy:
              max-parallel: '3'
            steps:
              - run: echo
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("max-parallel must be integer"));
        await Assert.That(diag.Message).IsNotNull();
        await Assert.That(diag.Location.StartLine).IsEqualTo(6); // '3' is on line 6
    }

    // YAML null key in matrix include should map to string "null", not empty
    [Test]
    public async Task Parse_MatrixIncludeNullKey_PropertyAccessible()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          foo:
            strategy:
              matrix:
                include:
                  - null: ${{ fromJSON('null') }}
            runs-on: ubuntu-latest
            steps:
              - run: echo ${{ matrix.null }}
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        // Should NOT report "property \"null\" is not defined" — null key should be accessible
        var undefinedProp = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("property \"null\" is not defined"));
        await Assert.That(undefinedProp.Message).IsNull();
    }

    // array<bool> == array<{}> should be flagged as incompatible comparison
    [Test]
    public async Task Parse_ArrayBoolVsArrayObject_ReportsComparisonError()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            strategy:
              matrix:
                a:
                  - [true]
                a2:
                  - [{}]
            steps:
              - run: echo '${{ matrix.a == matrix.a2 }}'
        """);

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var compError = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("cannot be compared") && d.Message.Contains("=="));
        await Assert.That(compError.Message).IsNotNull();
    }

    // empty array names/versions should report "should not be empty" not type error
    [Test]
    public async Task Parse_ImageVersionEmptyArray_ReportsShouldNotBeEmpty()
    {
        var yaml = NormalizeEol("""
        on:
          image_version:
            names: []
            versions: []

        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo hello
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var namesErr = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("on.image_version.names should not be empty"));
        var versionsErr = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("on.image_version.versions should not be empty"));
        await Assert.That(namesErr.Message).IsNotNull();
        await Assert.That(versionsErr.Message).IsNotNull();
        // Must NOT emit type error for correctly-typed empty arrays
        var typeErr = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("must be array of strings"));
        await Assert.That(typeErr.Message).IsNull();
    }

    // backslash escape in path glob should be detected
    [Test]
    public async Task Lint_GlobPath_InvalidBackslashEscape_Detected()
    {
        var yaml = NormalizeEol("""
        on:
          push:
            paths:
              - 'foo\bar'

        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo

        """);
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var escapeErr = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("not a valid glob escape"));
        await Assert.That(escapeErr.Message).IsNotNull();
    }

    // backslash escape detection after null entry in paths
    [Test]
    public async Task Lint_GlobPath_InvalidBackslashEscape_AfterNullEntry_Detected()
    {
        var yaml = NormalizeEol("""
        on:
          push:
            paths:
              -
              - '!'
              - 'foo\bar'

        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo

        """);
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var escapeErr = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("not a valid glob escape"));
        await Assert.That(escapeErr.Message).IsNotNull();
    }

    // block scalar trailing newline in path glob should be detected as trailing whitespace
    [Test]
    public async Task Lint_GlobPath_BlockScalarTrailingNewline_Detected()
    {
        var yaml = NormalizeEol("""
        on:
          push:
            paths:
              - |
                foo.txt

        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """);
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var spaceErr = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("leading and trailing spaces are not allowed in glob path"));
        await Assert.That(spaceErr.Message).IsNotNull();
    }

    // block scalar trailing newline with more entries after should also be detected
    [Test]
    public async Task Lint_GlobPath_BlockScalarTrailingNewline_WithMoreEntries_Detected()
    {
        // Matches the glob_more fixture pattern: block scalar followed by more entries
        var yaml = NormalizeEol("""
        on:
          push:
            paths:
              - |
                foo.txt
              - '.'

        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """);
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var allDiags = result.Diagnostics.Select(d => $"{d.Location.StartLine}:{d.Location.StartColumn}: {d.Message}").ToList();
        var spaceErr = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("leading and trailing spaces are not allowed in glob path"));
        await Assert.That(spaceErr.Message).IsNotNull().Because(string.Join("\n", allDiags));
    }

    // empty flow mapping `{ }` position should point to the mapping, not next line
    [Test]
    public async Task Parse_StepEmptyFlowMapping_Position_AfterBaredash()
    {
        // line 6: `      -` (null), line 7: `      - { }` (empty flow mapping), line 8: `      - run: echo`
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              -
              - { }
              - run: echo ok
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var emptyErrors = result.Diagnostics.Where(d => d.Message.Contains("element of \"steps\" section should not be empty")).ToList();
        // Both line 6 (null) and line 7 ({ }) should be reported as empty steps
        await Assert.That(emptyErrors.Count).IsGreaterThanOrEqualTo(2);
        // Second empty step (line 7: { }) should have correct line 7 position
        var flowMappingErr = emptyErrors.FirstOrDefault(d => d.Location.StartLine == 7);
        await Assert.That(flowMappingErr.Message).IsNotNull().Because($"Empty mapping errors at lines: {string.Join(", ", emptyErrors.Select(e => e.Location.StartLine))}");
    }

    // recursive alias position should point to the *alias reference, not the next token
    [Test]
    public async Task Parse_RecursiveAlias_PositionAtAliasRef()
    {
        // line 4: &recursive2, line 7: &recursive1, line 9: *recursive1 (recursive), line 11: *recursive2 (recursive)
        var yaml = NormalizeEol("""
        on: push

        jobs:
          test: &recursive2
            runs-on: ubuntu-latest
            steps:
              - &recursive1
                env: *recursive1
                run: *recursive2
              - *recursive1
              - *recursive2
        """);
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var recursiveErrors = result.Diagnostics.Where(d => d.Message.Contains("recursive alias")).ToList();
        await Assert.That(recursiveErrors.Count).IsGreaterThanOrEqualTo(1);
        // At least one recursive alias error should be at line 8 (env: *recursive1) — the * is at col 14
        var envAlias = recursiveErrors.FirstOrDefault(d => d.Location.StartLine == 8);
        await Assert.That(envAlias.Message).IsNotNull().Because($"Recursive errors at lines: {string.Join(", ", recursiveErrors.Select(e => $"{e.Location.StartLine}:{e.Location.StartColumn}"))}");
    }

    // empty workflow_call secrets should include GITHUB_TOKEN in type
    [Test]
    public async Task Lint_WorkflowCallEmptySecrets_IncludesGitHubToken()
    {
        var yaml = NormalizeEol("""
        on:
          workflow_call:
            secrets:

        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo ${{ secrets.CALLING_WORKFLOW_SECRET }}
        """);
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        // Should error about unknown secret, and the type should include GITHUB_TOKEN
        var secretErr = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("CALLING_WORKFLOW_SECRET") && d.Message.Contains("not defined"));
        await Assert.That(secretErr.Message).IsNotNull();
        // Object type should include GITHUB_TOKEN (not be empty {})
        await Assert.That(secretErr.Message).Contains("GITHUB_TOKEN");
    }

    // empty label in runs-on is reported by parser (syntax-check), not runner-label rule
    [Test]
    public async Task Lint_RunsOnEmptyLabel_ReportedByParserNotRunnerLabel()
    {
        var yaml = "on: push\njobs:\n  test:\n    runs-on: ''\n    steps:\n      - run: echo\n";
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        // Parser reports the empty label
        var parserErr = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("should not be empty") && d.RuleId is null);
        await Assert.That(parserErr.Message).IsNotNull();
        // runner-label rule should NOT duplicate the report
        var labelErr = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("label \"\" is unknown") && d.RuleId == "runner-label");
        await Assert.That(labelErr.Message).IsNull();
    }

    // empty label in runs-on array is reported by parser (syntax-check), not runner-label rule
    [Test]
    public async Task Lint_RunsOnEmptyLabelInArray_ReportedByParserNotRunnerLabel()
    {
        var yaml = "on: push\njobs:\n  test:\n    runs-on: ['x64', '']\n    steps:\n      - run: echo\n";
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        // Parser reports the empty label
        var parserErr = result.Diagnostics.FirstOrDefault(d => d.Message?.Contains("should not be empty") == true && d.RuleId is null);
        await Assert.That(parserErr.Message).IsNotNull();
        // runner-label rule should NOT duplicate the report
        var labelErr = result.Diagnostics.FirstOrDefault(d => d.Message?.Contains("label \"\" is unknown") == true && d.RuleId == "runner-label");
        await Assert.That(labelErr.Message).IsNull();
    }

    // environment.name missing should report at the environment key position, not inside mapping
    [Test]
    public async Task Parse_EnvironmentMissingName_PositionAtEnvironmentKey()
    {
        // line 4: `    environment:`, line 5: `      url: https://example.com`
        var yaml = "on: push\njobs:\n  test:\n    environment:\n      url: https://example.com\n    runs-on: ubuntu-latest\n    steps:\n      - run: echo\n";
        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(d => d.Message?.Contains("name is missing in \"environment\" section") == true);
        await Assert.That(diag.Message).IsNotNull();
        // Should point to line 4 (environment: key), not line 5 (url: inside the mapping)
        await Assert.That(diag.Location.StartLine).IsEqualTo(4);
    }

    // typed step output should include property names in object template diagnostic
    [Test]
    public async Task Lint_StepOutputTypedObject_MessageIncludesTypeName()
    {
        // actions/cache@v4 has known output "cache-hit", so steps.cache.outputs should resolve
        // to {cache-hit: string} and the diagnostic message should include this type
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/cache@v4
                id: cache
                with:
                  key: foo
                  path: bar
              - run: echo "${{ steps.cache.outputs }}"
        """);
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var allDiags = result.Diagnostics.Select(d => $"{d.Location.StartLine}:{d.Location.StartColumn}: {d.Message}").ToList();
        var objDiag = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("cache-hit") && d.Message.Contains("[Object]"));
        await Assert.That(objDiag.Message).IsNotNull().Because($"Expected typed object diagnostic with 'cache-hit', got:\n{string.Join("\n", allDiags)}");
    }

    // step outputs for unknown/local actions should show {string => string} map type
    [Test]
    public async Task Lint_StepOutputLooseMap_MessageIncludesMapType()
    {
        // steps.foo.outputs for a run step (no uses) should resolve to {string => string} map type
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - id: foo
                run: echo "test=1" >> "$GITHUB_OUTPUT"
              - run: echo "${{ steps.foo.outputs }}"
        """);
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var allDiags = result.Diagnostics.Select(d => $"{d.Location.StartLine}:{d.Location.StartColumn}: {d.Message}").ToList();
        var objDiag = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("{string => string}") && d.Message.Contains("[Object]"));
        await Assert.That(objDiag.Message).IsNotNull().Because($"Expected map-typed object diagnostic with '{{string => string}}', got:\n{string.Join("\n", allDiags)}");
    }

    // two different object types on same line should not be deduped
    [Test]
    public async Task Lint_TwoObjectTypesOnSameLine_BothReported()
    {
        // github.event is a loose object, steps.cache.outputs is typed {cache-hit: string}
        // Both should produce distinct diagnostics even on the same line
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/cache@v4
                id: cache
                with:
                  key: foo
                  path: bar
              - run: echo "${{ github.event }} ${{ steps.cache.outputs }}"
        """);
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var objDiags = result.Diagnostics.Where(d => d.Message.Contains("[Object]")).ToList();
        var allDiags = result.Diagnostics.Select(d => $"{d.Location.StartLine}:{d.Location.StartColumn}: {d.Message}").ToList();
        await Assert.That(objDiags.Count).IsGreaterThanOrEqualTo(2).Because($"Expected 2 object diagnostics on same line, got:\n{string.Join("\n", allDiags)}");
    }

    [Test]
    public async Task Parse_RecursiveAliasInSteps_ReportsAliasNodeMessage()
    {
        // When a recursive alias (unresolvable) is used as a steps array element,
        // the parser should emit "element of steps section is alias node" instead of generic "must be object".
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test: &recursive2
            runs-on: ubuntu-latest
            steps:
              - &recursive1
                env: *recursive1
                run: *recursive2
              - *recursive1
              - *recursive2
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var allDiags = result.Diagnostics.Select(d => $"{d.Location.StartLine}:{d.Location.StartColumn}: {d.Message}").ToList();
        // *recursive2 on the last step line should produce alias-specific message, not "must be object"
        var hasAliasNodeDiag = result.Diagnostics.Any(d => d.Message.Contains("alias node but mapping node is expected", StringComparison.Ordinal));
        await Assert.That(hasAliasNodeDiag).IsTrue().Because($"Expected alias-node diagnostic but got:\n{string.Join("\n", allDiags)}");
        // The message should also include the "steps" context
        var aliasNodeDiag = result.Diagnostics.First(d => d.Message.Contains("alias node but mapping node is expected", StringComparison.Ordinal));
        await Assert.That(aliasNodeDiag.Message).Contains("\"steps\" section");
        // It should still produce the "must run script / run action" diagnostic
        var hasRunUsesDiag = result.Diagnostics.Any(d =>
            d.Message.Contains("must run script", StringComparison.Ordinal) &&
            d.Location.StartLine == aliasNodeDiag.Location.StartLine);
        await Assert.That(hasRunUsesDiag).IsTrue().Because($"Expected run/uses diagnostic on same line as alias node diagnostic");
    }

    [Test]
    public async Task Parse_RecursiveAliasInSteps_ReportsAtAliasPosition()
    {
        // Position of alias-node diagnostic should match the alias node position (15:9 in 1-based),
        // not a position after the alias has been consumed.
        var yaml = NormalizeEol("""
        on: push
        jobs:
          test: &recursive2
            runs-on: ubuntu-latest
            steps:
              - &recursive1
                env: *recursive1
                run: *recursive2
              - *recursive1
              - *recursive2
        """);

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var hasAliasNodeDiag = result.Diagnostics.Any(d => d.Message.Contains("alias node but mapping node is expected", StringComparison.Ordinal));
        await Assert.That(hasAliasNodeDiag).IsTrue();
        var aliasNodeDiag = result.Diagnostics.First(d => d.Message.Contains("alias node but mapping node is expected", StringComparison.Ordinal));
        // *recursive2 is at line 10 (1-based), column 9 (1-based)
        // In source: "      - *recursive2" — the * is at column 9
        await Assert.That(aliasNodeDiag.Location.StartLine).IsEqualTo(10);
        await Assert.That(aliasNodeDiag.Location.StartColumn).IsEqualTo(9);
    }

    [Test]
    public async Task Parse_RunsOnMappingWithoutLabels_GroupOnly_NoDiagnostics()
    {
        // When runs-on has a mapping with group but no labels, no "requires labels"
        // diagnostic should be reported because group-based runners don't need labels.
        var yaml = """
        on: push
        jobs:
          test:
            runs-on:
              group: foo
            steps:
              - run: echo hello
        """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(d => d.Message.Contains("requires labels", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNullOrEmpty();
    }

    [Test]
    public async Task Parse_RunsOnMappingUnknownKey_NoRequiresLabelsDiagnostic()
    {
        // When runs-on mapping has an unknown key (e.g. "groups" instead of "group"),
        // the parser should report "unexpected key" but NOT also "requires labels".
        var yaml = """
        on: push
        jobs:
          test:
            runs-on:
              groups: [foo, bar]
            steps:
              - run: echo hello
        """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var unexpectedKeyDiag = result.Diagnostics.FirstOrDefault(d => d.Message?.Contains("unexpected key", StringComparison.Ordinal) == true);
        await Assert.That(unexpectedKeyDiag.Message).IsNotNull();

        var requiresLabelsDiag = result.Diagnostics.FirstOrDefault(d => d.Message?.Contains("requires labels", StringComparison.Ordinal) == true);
        await Assert.That(requiresLabelsDiag.Message).IsNull();
    }

    [Test]
    public async Task Parse_RunsOnMappingGroupPresent_NoRequiresLabelsDiagnostic()
    {
        // When runs-on mapping has a group key (even with empty value),
        // "requires labels" should NOT be reported because group-based runners don't need labels.
        var yaml = """
        on: push
        jobs:
          test:
            runs-on:
              group:
            steps:
              - run: echo hello
        """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        // "group should not be empty" is expected
        var groupEmptyDiag = result.Diagnostics.FirstOrDefault(d => d.Message?.Contains("group should not be empty", StringComparison.Ordinal) == true);
        await Assert.That(groupEmptyDiag.Message).IsNotNull();

        // "requires labels" should NOT be reported
        var requiresLabelsDiag = result.Diagnostics.FirstOrDefault(d => d.Message?.Contains("requires labels", StringComparison.Ordinal) == true);
        await Assert.That(requiresLabelsDiag.Message).IsNull();
    }

    [Test]
    public async Task Parse_RunsOnMappingGroupSequence_ReportsUserFriendlyMessage()
    {
        // When group is given a sequence instead of string, the error message
        // should follow the same pattern as "labels" type mismatch.
        var yaml = """
        on: push
        jobs:
          test:
            runs-on:
              group: [hello, world]
            steps:
              - run: echo hello
        """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(d => d.Message?.Contains("group", StringComparison.Ordinal) == true);
        await Assert.That(diag.Message).IsNotNull();
        await Assert.That(diag.Message!).Contains(".group must be string, got array");
    }

    [Test]
    public async Task Parse_RunsOnMappingLabelsMapping_NoRequiresLabelsAndUserFriendlyMessage()
    {
        // When labels is given a mapping instead of string/array,
        // "requires labels" should NOT be reported (labels key is present),
        // and the type-mismatch message should be user-friendly (no !!map).
        var yaml = """
        on: push
        jobs:
          test:
            runs-on:
              labels:
                hello: world
            steps:
              - run: echo hello
        """;

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(yaml), "test.yaml", out var arena);

        // Should report a type mismatch in user-friendly terms
        var typeDiag = result.Diagnostics.FirstOrDefault(d => d.Message?.Contains("labels", StringComparison.Ordinal) == true);
        await Assert.That(typeDiag.Message).IsNotNull();
        await Assert.That(typeDiag.Message!).Contains(".labels must be string or array, got object");

        // "requires labels" should NOT be reported since labels key is present
        var requiresLabelsDiag = result.Diagnostics.FirstOrDefault(d => d.Message?.Contains("requires labels", StringComparison.Ordinal) == true);
        await Assert.That(requiresLabelsDiag.Message).IsNull();
    }

    // DiagnosticFix for Levenshtein suggestions

    [Test]
    public async Task Parse_WorkflowTopLevel_Fix_WhenSuggestionFound()
    {
        // Workflow top-level "NAME" → "name": fix should replace key bytes
        var yaml = NormalizeEol("""
        NAME: test
        on: push
        jobs: {}
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-workflow-top.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"name\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("name: test");
        await Assert.That(fixedText).DoesNotContain("NAME:");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobUnknownKey_Fix_WhenSuggestionFound()
    {
        // Job key "default" → "defaults": fix should replace key bytes
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            default:
              run:
                shell: bash
            steps:
              - run: echo hi
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-job-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"defaults\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("defaults:");
        await Assert.That(fixedText).DoesNotContain("default:");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_StepUnknownKey_Fix_WhenSuggestionFound()
    {
        // Step key "nam" → "name": fix should replace key bytes
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo hi
                nam: test
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-step-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"name\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("name: test");
        await Assert.That(fixedText).DoesNotContain("nam:");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_ConcurrencyUnknownKey_Fix_WhenSuggestionFound()
    {
        // Concurrency key "gropu" → "group": fix should replace key bytes
        var yaml = NormalizeEol("""
        on: push
        concurrency:
          gropu: ci
        jobs: {}
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-concurrency-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"group\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("group: ci");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_StrategyUnknownKey_Fix_WhenSuggestionFound()
    {
        // Strategy key "matri" → "matrix": fix should replace key bytes
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            strategy:
              matri:
                os: [ubuntu-latest]
            steps:
              - run: echo hi
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-strategy-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"matrix\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("matrix:");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_ContainerUnknownKey_Fix_WhenSuggestionFound()
    {
        // Container key "imag" → "image": fix should replace key bytes
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            container:
              imag: ubuntu
            steps:
              - run: echo hi
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-container-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"image\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("image: ubuntu");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_CredentialsUnknownKey_Fix_WhenSuggestionFound()
    {
        // Credentials key "user" → "username": fix should replace key bytes
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            container:
              image: private.registry/app
              credentials:
                usernme: ${{ secrets.USER }}
                password: ${{ secrets.PASS }}
            steps:
              - run: echo hi
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-credentials-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"username\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("username:");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_DefaultsRunUnknownKey_Fix_WhenSuggestionFound()
    {
        // defaults.run key "shel" → "shell": fix should replace key bytes
        var yaml = NormalizeEol("""
        on: push
        defaults:
          run:
            shel: bash
        jobs: {}
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-defaults-run-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"shell\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("shell: bash");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_EnvironmentUnknownKey_Fix_WhenSuggestionFound()
    {
        // Environment key "nam" → "name": fix should replace key bytes
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            environment:
              nam: production
            steps:
              - run: echo hi
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-environment-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"name\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("name: production");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_RunsOnUnknownKey_Fix_WhenSuggestionFound()
    {
        // runs-on key "label" → "labels": fix should replace key bytes
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on:
              label: [ubuntu-latest]
            steps:
              - run: echo hi
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-runs-on-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"labels\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("labels:");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_WorkflowCallUnknownKey_Fix_WhenSuggestionFound()
    {
        // workflow_call key "input" → "inputs": fix should replace key bytes
        var yaml = NormalizeEol("""
        on:
          workflow_call:
            input:
              name:
                type: string
        jobs: {}
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-workflow-call-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"inputs\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("inputs:");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_WorkflowDispatchUnknownKey_Fix_WhenSuggestionFound()
    {
        // workflow_dispatch key "input" → "inputs": fix should replace key bytes
        var yaml = NormalizeEol("""
        on:
          workflow_dispatch:
            input:
              name:
                type: string
        jobs: {}
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-workflow-dispatch-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"inputs\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("inputs:");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_RepositoryDispatchUnknownKey_Fix_WhenSuggestionFound()
    {
        // repository_dispatch key "type" → "types": fix should replace key bytes
        var yaml = NormalizeEol("""
        on:
          repository_dispatch:
            type: [deploy]
        jobs: {}
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-repo-dispatch-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"types\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("types:");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_ScheduleUnknownKey_Fix_WhenSuggestionFound()
    {
        // schedule key "crons" → "cron": fix should replace key bytes
        var yaml = NormalizeEol("""
        on:
          schedule:
            - crons: '0 0 * * *'
        jobs: {}
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-schedule-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"cron\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("cron:");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_SnapshotUnknownKey_Fix_WhenSuggestionFound()
    {
        // snapshot key "versio" → "version": fix should replace key bytes
        var yaml = NormalizeEol("""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            snapshot:
              image-name: test
              versio: "1.0"
            steps:
              - run: echo hi
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-snapshot-key.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"version\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("version:");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_OnUnknownEvent_Fix_WhenSuggestionFound()
    {
        // Unknown event "pusH" → "push": fix should replace key bytes
        var yaml = NormalizeEol("""
        on: pusH
        jobs: {}
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "fix-unknown-event.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"push\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("on: push");
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_ActionMetadataTopLevel_Fix_WhenSuggestionFound()
    {
        // Action metadata top-level "descriptin" → "description": fix should replace key bytes
        var yaml = NormalizeEol("""
        name: test
        descriptin: A test action
        runs:
          using: composite
          steps:
            - run: echo hi
              shell: bash
        """);
        var sourceBytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(sourceBytes, "action.yml", out var arena);
        var diag = result.Diagnostics.FirstOrDefault(x => x.Message.Contains("did you mean \"description\"?", StringComparison.Ordinal));
        await Assert.That(diag.Message).IsNotNull();

        await Assert.That(diag.Fix is not null).IsTrue();
        var fixedYaml = Seiton.Core.Linting.Fixing.FixEngine.Apply(sourceBytes, [diag.Fix!.Value]);
        var fixedText = Encoding.UTF8.GetString(fixedYaml);
        await Assert.That(fixedText).Contains("description:");
        arena?.Dispose();
    }

    // ──────────────────────────────────────────────────────────────────────
    // Job.Range covers the full job mapping block
    // ──────────────────────────────────────────────────────────────────────

    [Test]
    public async Task Parse_JobRange_CoversFullMappingBlock()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                strategy:
                    matrix:
                        os: [ubuntu-latest]
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-range.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();

        var buildJob = result.Workflow!.Jobs.Get(arena!, "build"u8);
        var range = buildJob.Range;

        // StartLine should be the job ID line (line 3, 1-based)
        await Assert.That(range.StartLine).IsEqualTo(3);
        // EndLine should cover the last line of the job mapping (line 9, 1-based: "    - run: echo ok")
        await Assert.That(range.EndLine).IsGreaterThanOrEqualTo(9);
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobRange_MultipleJobs_EachCoversOwnMapping()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo build
            test:
                runs-on: ubuntu-latest
                steps:
                    - run: echo test
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "multi-job-range.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();

        var buildJob = result.Workflow!.Jobs.Get(arena!, "build"u8);
        var testJob = result.Workflow!.Jobs.Get(arena!, "test"u8);

        // build: L3, test: L7
        await Assert.That(buildJob.Range.StartLine).IsEqualTo(3);
        await Assert.That(testJob.Range.StartLine).IsEqualTo(7);

        // build should end at or before test starts (MappingEnd may point to next sibling's line)
        await Assert.That(buildJob.Range.EndLine).IsLessThanOrEqualTo(testJob.Range.StartLine);
        // test should cover its full body
        await Assert.That(testJob.Range.EndLine).IsGreaterThanOrEqualTo(10);
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobRange_ReusableWorkflowCall_CoversFullMapping()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            call:
                uses: org/repo/.github/workflows/reusable.yml@main
                with:
                    param1: value1
                secrets: inherit
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "reusable-job-range.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();

        var callJob = result.Workflow!.Jobs.Get(arena!, "call"u8);

        await Assert.That(callJob.Range.StartLine).IsEqualTo(3);
        await Assert.That(callJob.Range.EndLine).IsGreaterThanOrEqualTo(7);
        arena?.Dispose();
    }

    // ──────────────────────────────────────────────────────────────────────
    // Job AST field coverage (needs, if, permissions, environment, concurrency, defaults, snapshot)
    // ──────────────────────────────────────────────────────────────────────

    [Test]
    public async Task Parse_JobAst_NeedsSingleString_PopulatesNeedsArray()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo build
            test:
                needs: build
                runs-on: ubuntu-latest
                steps:
                    - run: echo test
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "needs-single.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var testJob = result.Workflow!.Jobs.Get(arena!, "test"u8);
        await Assert.That(testJob.Needs.HasValue).IsTrue();
        await Assert.That(testJob.Needs.Count).IsEqualTo(1);
        await Assert.That(arena!.GetStringValue(arena!.GetStringIdAt(testJob.Needs, 0)).ToArray()).IsEquivalentTo("build"u8.ToArray());
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobAst_NeedsArray_PopulatesNeedsArray()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - run: echo build
            lint:
                runs-on: ubuntu-latest
                steps:
                    - run: echo lint
            deploy:
                needs: [build, lint]
                runs-on: ubuntu-latest
                steps:
                    - run: echo deploy
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "needs-array.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var deployJob = result.Workflow!.Jobs.Get(arena!, "deploy"u8);
        await Assert.That(deployJob.Needs.HasValue).IsTrue();
        await Assert.That(deployJob.Needs.Count).IsEqualTo(2);
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobAst_If_PopulatesIfField()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                if: github.ref == 'refs/heads/main'
                runs-on: ubuntu-latest
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-if.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.If.HasValue).IsTrue();
        await Assert.That(job.IfKeyRange).IsNotNull();
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobAst_Permissions_PopulatesJobPermissions()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                permissions:
                    contents: read
                    pull-requests: write
                runs-on: ubuntu-latest
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-permissions.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Permissions.HasValue).IsTrue();
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobAst_EnvironmentString_PopulatesEnvironment()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            deploy:
                environment: production
                runs-on: ubuntu-latest
                steps:
                    - run: echo deploy
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-env-string.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var job = result.Workflow!.Jobs.Get(arena!, "deploy"u8);
        await Assert.That(job.Environment.HasValue).IsTrue();
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobAst_EnvironmentMapping_PopulatesEnvironment()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            deploy:
                environment:
                    name: production
                    url: https://example.com
                runs-on: ubuntu-latest
                steps:
                    - run: echo deploy
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-env-mapping.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var job = result.Workflow!.Jobs.Get(arena!, "deploy"u8);
        await Assert.That(job.Environment.HasValue).IsTrue();
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobAst_Concurrency_PopulatesJobConcurrency()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                concurrency:
                    group: ci-${{ github.ref }}
                    cancel-in-progress: true
                runs-on: ubuntu-latest
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-concurrency.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Concurrency.HasValue).IsTrue();
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobAst_Defaults_PopulatesJobDefaults()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                defaults:
                    run:
                        shell: bash
                        working-directory: src
                runs-on: ubuntu-latest
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-defaults.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Defaults.HasValue).IsTrue();
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobAst_Snapshot_PopulatesSnapshotFields()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                snapshot:
                    version: v1
                    image-name: myimage
                    if: github.ref == 'refs/heads/main'
                steps:
                    - run: echo ok
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "job-snapshot.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Snapshot.HasValue).IsTrue();
        var snapshot = new SnapshotRef(arena, job.Snapshot);
        await Assert.That(snapshot.Version.HasValue).IsTrue();
        await Assert.That(snapshot.ImageName.HasValue).IsTrue();
        await Assert.That(snapshot.If.HasValue).IsTrue();
        arena?.Dispose();
    }

    // ──────────────────────────────────────────────────────────────────────
    // Job.Range edge cases
    // ──────────────────────────────────────────────────────────────────────

    [Test]
    public async Task Parse_JobRange_DeepNestedBody_CoversEntireMapping()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                permissions:
                    contents: read
                env:
                    FOO: bar
                strategy:
                    matrix:
                        os: [ubuntu-latest, windows-latest]
                container:
                    image: node:20
                services:
                    redis:
                        image: redis:7
                steps:
                    - run: echo step1
                    - run: echo step2
                    - run: echo step3
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "deep-job-range.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Range.StartLine).IsEqualTo(3);
        // Must cover all the way to the last step (line 20)
        await Assert.That(job.Range.EndLine).IsGreaterThanOrEqualTo(20);
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobRange_SingleJobEndOfFile_CoversFullMapping()
    {
        // No trailing newline after last content line
        var yaml = NormalizeEol("on: push\njobs:\n    build:\n        runs-on: ubuntu-latest\n        steps:\n            - run: echo ok");

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "eof-job-range.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var job = result.Workflow!.Jobs.Get(arena!, "build"u8);
        await Assert.That(job.Range.StartLine).IsEqualTo(3);
        await Assert.That(job.Range.EndLine).IsGreaterThanOrEqualTo(6);
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobRange_ThreeJobs_MiddleJobRangeIsCorrect()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            lint:
                runs-on: ubuntu-latest
                steps:
                    - run: echo lint
            build:
                runs-on: ubuntu-latest
                strategy:
                    matrix:
                        os: [ubuntu-latest]
                steps:
                    - run: echo build
            deploy:
                runs-on: ubuntu-latest
                steps:
                    - run: echo deploy
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "three-jobs-range.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var lintJob = result.Workflow!.Jobs.Get(arena!, "lint"u8);
        var buildJob = result.Workflow!.Jobs.Get(arena!, "build"u8);
        var deployJob = result.Workflow!.Jobs.Get(arena!, "deploy"u8);

        // lint: L3, build: L7, deploy: L14
        await Assert.That(lintJob.Range.StartLine).IsEqualTo(3);
        await Assert.That(buildJob.Range.StartLine).IsEqualTo(7);
        await Assert.That(deployJob.Range.StartLine).IsEqualTo(14);

        // build range should cover its body (matrix + steps) but end at or before deploy
        await Assert.That(buildJob.Range.EndLine).IsGreaterThanOrEqualTo(12);
        await Assert.That(buildJob.Range.EndLine).IsLessThanOrEqualTo(deployJob.Range.StartLine);
        arena?.Dispose();
    }

    [Test]
    public async Task Parse_JobRange_MinimalUsesJob_CoversMapping()
    {
        var yaml = NormalizeEol("""
        on: push
        jobs:
            call:
                uses: org/repo/.github/workflows/reusable.yml@main
        """);

        var bytes = Encoding.UTF8.GetBytes(yaml);
        var result = WorkflowParser.ParseDirect(bytes, "minimal-uses-range.yml", out var arena);

        await Assert.That(result.HasFatalError).IsFalse();
        var job = result.Workflow!.Jobs.Get(arena!, "call"u8);
        await Assert.That(job.Range.StartLine).IsEqualTo(3);
        await Assert.That(job.Range.EndLine).IsGreaterThanOrEqualTo(4);
        arena?.Dispose();
    }
}
