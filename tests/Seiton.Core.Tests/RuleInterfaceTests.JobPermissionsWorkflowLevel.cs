namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    // A job-level permissions block replaces the workflow-level one; scopes it does not name are none. So the inserted block
    // carries every workflow-level scope, and a scope that a known action needs at a wider access takes the wider access.
    private static readonly InsertFixCase[] JobPermissionsWorkflowLevelFixCases =
    [
        new("job-permissions-required: a workflow-level scope that no action needs is carried down", "job-permissions-required", """
            on: push
            permissions:
              contents: read
              id-token: write
            jobs:
              deploy:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/checkout@v5
                    with:
                      persist-credentials: false
                  - uses: aws-actions/configure-aws-credentials@v5
            """, """
            on: push
            permissions:
              contents: read
              id-token: write
            jobs:
              deploy:
                permissions:
                  contents: read
                  id-token: write
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/checkout@v5
                    with:
                      persist-credentials: false
                  - uses: aws-actions/configure-aws-credentials@v5
            """),
        new("job-permissions-required: a workflow-level scope wider than the inferred one wins", "job-permissions-required", """
            on: push
            permissions:
              contents: write
            jobs:
              release:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/checkout@v5
                    with:
                      persist-credentials: false
                  - run: git push
            """, """
            on: push
            permissions:
              contents: write
            jobs:
              release:
                permissions:
                  contents: write
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/checkout@v5
                    with:
                      persist-credentials: false
                  - run: git push
            """),
        new("job-permissions-required: an inferred scope wider than the workflow-level one wins", "job-permissions-required", """
            on: push
            permissions:
              issues: read
            jobs:
              stale:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/stale@v9
            """, """
            on: push
            permissions:
              issues: read
            jobs:
              stale:
                permissions:
                  issues: write
                  pull-requests: write
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/stale@v9
            """),
        new("job-permissions-required: workflow-level scopes with no known action are carried down as written", "job-permissions-required", """
            on: push
            permissions:
              id-token: write
              contents: none
            jobs:
              oidc:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """, """
            on: push
            permissions:
              id-token: write
              contents: none
            jobs:
              oidc:
                permissions:
                  contents: none
                  id-token: write
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: a flow mapping at workflow level is carried down", "job-permissions-required", """
            on: push
            permissions: { id-token: write }
            jobs:
              oidc:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """, """
            on: push
            permissions: { id-token: write }
            jobs:
              oidc:
                permissions:
                  id-token: write
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: quoted workflow-level scopes are carried down unquoted", "job-permissions-required", """
            on: push
            permissions:
              'id-token': "write"
            jobs:
              oidc:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """, """
            on: push
            permissions:
              'id-token': "write"
            jobs:
              oidc:
                permissions:
                  id-token: write
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: an empty workflow-level block gives the inferred scopes", "job-permissions-required", """
            on: push
            permissions: {}
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/checkout@v5
                    with:
                      persist-credentials: false
            """, """
            on: push
            permissions: {}
            jobs:
              build:
                permissions:
                  contents: read
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/checkout@v5
                    with:
                      persist-credentials: false
            """),
        new("job-permissions-required: an empty workflow-level block and no known action gives an empty block", "job-permissions-required", """
            on: push
            permissions: {}
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """, """
            on: push
            permissions: {}
            jobs:
              build:
                permissions: {}
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: no workflow-level block gives the inferred scopes", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/checkout@v5
                    with:
                      persist-credentials: false
            """, """
            on: push
            jobs:
              build:
                permissions:
                  contents: read
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/checkout@v5
                    with:
                      persist-credentials: false
            """),
        new("job-permissions-required: a reusable-workflow call job takes the workflow-level scopes", "job-permissions-required", """
            on: push
            permissions:
              contents: read
              packages: write
            jobs:
              reuse:
                uses: owner/repo/.github/workflows/reuse.yml@0123456789abcdef0123456789abcdef01234567
            """, """
            on: push
            permissions:
              contents: read
              packages: write
            jobs:
              reuse:
                permissions:
                  contents: read
                  packages: write
                uses: owner/repo/.github/workflows/reuse.yml@0123456789abcdef0123456789abcdef01234567
            """),
        new("job-permissions-required: only the job without permissions changes", "job-permissions-required", """
            on: push
            permissions:
              id-token: write
            jobs:
              declared:
                permissions:
                  contents: read
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
              missing:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """, """
            on: push
            permissions:
              id-token: write
            jobs:
              declared:
                permissions:
                  contents: read
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
              missing:
                permissions:
                  id-token: write
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """),
    ];

    // The fix cannot write a job-level block that keeps what the workflow-level block grants. read-all and write-all are
    // reported by deny-read-all and deny-write-all, whose fixes replace them; copying them to the job would contradict those
    // fixes. A scope or access that GitHub does not accept has no known meaning.
    private static readonly InsertNoFixCase[] JobPermissionsWorkflowLevelNoFixCases =
    [
        new("job-permissions-required: workflow-level read-all", "job-permissions-required", """
            on: push
            permissions: read-all
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: workflow-level write-all", "job-permissions-required", """
            on: push
            permissions: write-all
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: workflow-level scope with an unknown access", "job-permissions-required", """
            on: push
            permissions:
              contents: admin
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: workflow-level access that the scope does not accept", "job-permissions-required", """
            on: push
            permissions:
              id-token: read
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: workflow-level unknown scope", "job-permissions-required", """
            on: push
            permissions:
              unknown-scope: read
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: workflow-level scope with an expression", "job-permissions-required", """
            on: push
            permissions:
              contents: ${{ github.event_name == 'push' && 'write' || 'read' }}
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: echo hi
            """),
    ];

    [Test]
    public async Task Fix_JobPermissionsWithWorkflowLevelPermissions_KeepsWorkflowLevelScopes()
    {
        await Assert.That(CollectInsertFixFailures(JobPermissionsWorkflowLevelFixCases)).IsEmpty();
    }

    [Test]
    public async Task Fix_JobPermissionsWithWorkflowLevelPermissions_RelintHasNoJobPermissionsDiagnostic()
    {
        var failures = new List<string>();
        foreach (var testCase in JobPermissionsWorkflowLevelFixCases)
        {
            var relint = LintForFlowFix(testCase.Expected + "\n").Where(d => d.RuleId == "job-permissions-required").ToArray();
            if (relint.Length != 0)
            {
                failures.Add($"{testCase.Name}: {relint[0].Message}");
            }
        }

        await Assert.That(failures).IsEmpty();
    }

    [Test]
    public async Task Fix_JobPermissionsWithWorkflowLevelAllOrUnknownAccess_KeepsDiagnosticWithoutFix()
    {
        await Assert.That(CollectInsertNoFixFailures(JobPermissionsWorkflowLevelNoFixCases)).IsEmpty();
    }
}
