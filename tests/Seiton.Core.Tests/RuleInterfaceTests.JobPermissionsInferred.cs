namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    // The fix infers a scope only from an action that needs it with its default inputs. An action that needs a scope only
    // for some inputs, or that offers OIDC as one of several ways to log in, adds nothing: a missing scope fails the run,
    // and an extra scope widens the token without a sign.
    private static readonly InsertFixCase[] JobPermissionsInferredFixCases =
    [
        new("job-permissions-required: deploy-pages needs pages and id-token", "job-permissions-required", """
            on: push
            jobs:
              deploy:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/deploy-pages@v5
            """, """
            on: push
            jobs:
              deploy:
                permissions:
                  id-token: write
                  pages: write
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/deploy-pages@v5
            """),
        new("job-permissions-required: attest needs attestations and id-token", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: make app
                  - uses: actions/attest@v4
                    with:
                      subject-path: app
            """, """
            on: push
            jobs:
              build:
                permissions:
                  attestations: write
                  id-token: write
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - run: make app
                  - uses: actions/attest@v4
                    with:
                      subject-path: app
            """),
        new("job-permissions-required: attest-build-provenance needs attestations and id-token", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/checkout@v5
                    with:
                      persist-credentials: false
                  - run: make app
                  - uses: actions/attest-build-provenance@v3
                    with:
                      subject-path: app
            """, """
            on: push
            jobs:
              build:
                permissions:
                  attestations: write
                  contents: read
                  id-token: write
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/checkout@v5
                    with:
                      persist-credentials: false
                  - run: make app
                  - uses: actions/attest-build-provenance@v3
                    with:
                      subject-path: app
            """),
        // Known limit: with push-to-registry the action also creates a storage record, which needs artifact-metadata:
        // write, and a push to GHCR needs packages: write. Those depend on inputs, so the fix leaves them to the user.
        new("job-permissions-required: attest with push-to-registry adds only the default scopes", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/attest@v4
                    with:
                      subject-name: ghcr.io/owner/app
                      subject-digest: sha256:0000000000000000000000000000000000000000000000000000000000000000
                      push-to-registry: true
            """, """
            on: push
            jobs:
              build:
                permissions:
                  attestations: write
                  id-token: write
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: actions/attest@v4
                    with:
                      subject-name: ghcr.io/owner/app
                      subject-digest: sha256:0000000000000000000000000000000000000000000000000000000000000000
                      push-to-registry: true
            """),
        // OIDC is one of several ways these actions log in. With access keys or a credentials file they need no scope.
        new("job-permissions-required: aws-actions/configure-aws-credentials adds no scope", "job-permissions-required", """
            on: push
            jobs:
              deploy:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: aws-actions/configure-aws-credentials@v5
                    with:
                      role-to-assume: arn:aws:iam::123456789012:role/deploy
                      aws-region: us-east-1
            """, """
            on: push
            jobs:
              deploy:
                permissions: {}
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: aws-actions/configure-aws-credentials@v5
                    with:
                      role-to-assume: arn:aws:iam::123456789012:role/deploy
                      aws-region: us-east-1
            """),
        new("job-permissions-required: azure/login adds no scope", "job-permissions-required", """
            on: push
            jobs:
              deploy:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: azure/login@v2
            """, """
            on: push
            jobs:
              deploy:
                permissions: {}
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: azure/login@v2
            """),
        new("job-permissions-required: google-github-actions/auth adds no scope", "job-permissions-required", """
            on: push
            jobs:
              deploy:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: google-github-actions/auth@v2
            """, """
            on: push
            jobs:
              deploy:
                permissions: {}
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                  - uses: google-github-actions/auth@v2
            """),
    ];

    [Test]
    public async Task Fix_JobPermissionsFromKnownActions_InsertsDefaultInputScopes()
    {
        await Assert.That(CollectInsertFixFailures(JobPermissionsInferredFixCases)).IsEmpty();
    }

    [Test]
    public async Task Fix_JobPermissionsFromKnownActions_RelintHasNoJobPermissionsDiagnostic()
    {
        var failures = new List<string>();
        foreach (var testCase in JobPermissionsInferredFixCases)
        {
            var relint = LintForFlowFix(testCase.Expected + "\n").Where(d => d.RuleId == "job-permissions-required").ToArray();
            if (relint.Length != 0)
            {
                failures.Add($"{testCase.Name}: {relint[0].Message}");
            }
        }

        await Assert.That(failures).IsEmpty();
    }
}
