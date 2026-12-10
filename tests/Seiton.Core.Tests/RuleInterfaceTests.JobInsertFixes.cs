namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    // The job fixes put their line after the runs-on entry. In each case the value of runs-on goes on after the line of
    // its key, so a line put right after the key would split the value. The last cases have only blank lines, comments
    // or a one-line value after the key, which the fix must not take for the value.
    private static readonly InsertFixCase[] JobInsertFixCases =
    [
        new("job-permissions-required: runs-on is a block sequence", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on:
                  - self-hosted
                  - linux
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                runs-on:
                  - self-hosted
                  - linux
                permissions: {}
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: runs-on is a block sequence at the column of the key", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on:
                - self-hosted
                - linux
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                runs-on:
                - self-hosted
                - linux
                permissions: {}
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: a blank line and a commented-out label come between the runs-on entries", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on:
                - self-hosted

                # - windows
                - linux
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                runs-on:
                - self-hosted

                # - windows
                - linux
                permissions: {}
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: runs-on is a block mapping", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on:
                  group: x
                  labels: y
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                runs-on:
                  group: x
                  labels: y
                permissions: {}
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: runs-on is a flow sequence over two lines", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on: [self-hosted,
                  linux]
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                runs-on: [self-hosted,
                  linux]
                permissions: {}
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: the closing bracket of runs-on is on its own line", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on: [
                  self-hosted,
                  linux
                  ]
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                runs-on: [
                  self-hosted,
                  linux
                  ]
                permissions: {}
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: a blank line and a comment come after the runs-on sequence", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on:
                  - self-hosted
                  - linux

                # the steps
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                runs-on:
                  - self-hosted
                  - linux
                permissions: {}

                # the steps
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: a comment comes after a one-line runs-on", "job-permissions-required", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                # the steps
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                permissions: {}
                # the steps
                steps:
                  - run: echo hi
            """),
        new("job-timeout-minutes-required: runs-on is a block sequence at the column of the key", "job-timeout-minutes-required", """
            on: push
            jobs:
              build:
                runs-on:
                - self-hosted
                - linux
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                runs-on:
                - self-hosted
                - linux
                timeout-minutes: 15
                steps:
                  - run: echo hi
            """),
        new("job-timeout-minutes-required: runs-on is a block mapping", "job-timeout-minutes-required", """
            on: push
            jobs:
              build:
                runs-on:
                  group: x
                  labels: y
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                runs-on:
                  group: x
                  labels: y
                timeout-minutes: 15
                steps:
                  - run: echo hi
            """),
    ];

    [Test]
    public async Task Fix_JobInsertAfterMultiLineRunsOn_GivesExpectedText()
    {
        await Assert.That(CollectInsertFixFailures(JobInsertFixCases)).IsEmpty();
    }
}
