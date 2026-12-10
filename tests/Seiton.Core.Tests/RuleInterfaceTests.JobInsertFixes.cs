namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    // The job fixes put their line on the line after the ':' of the job key. In the first cases runs-on goes on over more
    // lines, or a deeper key is also named runs-on, so a line put next to runs-on would split a value. The other cases
    // have a key before runs-on, or a comment, a tag or an explicit key around the job key.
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
                permissions: {}
                runs-on:
                  - self-hosted
                  - linux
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
                permissions: {}
                runs-on:
                - self-hosted
                - linux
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
                permissions: {}
                runs-on:
                  group: x
                  labels: y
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
                permissions: {}
                runs-on: [self-hosted,
                  linux]
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: a matrix variable is named runs-on", "job-permissions-required", """
            on: push
            jobs:
              build:
                strategy:
                  matrix:
                    runs-on: [ubuntu-24.04]
                    node: [20]
                runs-on: ${{ matrix.runs-on }}
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                permissions: {}
                strategy:
                  matrix:
                    runs-on: [ubuntu-24.04]
                    node: [20]
                runs-on: ${{ matrix.runs-on }}
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: name comes before runs-on", "job-permissions-required", """
            on: push
            jobs:
              build:
                name: Build
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                permissions: {}
                name: Build
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: the job key has a comment", "job-permissions-required", """
            on: push
            jobs:
              build: # the build job
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build: # the build job
                permissions: {}
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: the job key has a tag", "job-permissions-required", """
            on: push
            jobs:
              build: !!map
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build: !!map
                permissions: {}
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: the job key is an explicit key", "job-permissions-required", """
            on: push
            jobs:
              ? build
              :
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              ? build
              :
                permissions: {}
                runs-on: ubuntu-24.04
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
                timeout-minutes: 15
                runs-on:
                - self-hosted
                - linux
                steps:
                  - run: echo hi
            """),
        new("job-timeout-minutes-required: a matrix variable is named runs-on", "job-timeout-minutes-required", """
            on: push
            jobs:
              build:
                strategy:
                  matrix:
                    runs-on: [ubuntu-24.04]
                    node: [20]
                runs-on: ${{ matrix.runs-on }}
                steps:
                  - run: echo hi
            """, """
            on: push
            jobs:
              build:
                timeout-minutes: 15
                strategy:
                  matrix:
                    runs-on: [ubuntu-24.04]
                    node: [20]
                runs-on: ${{ matrix.runs-on }}
                steps:
                  - run: echo hi
            """),
    ];

    // The value of the job starts on the line of its ':', or a tag of the job is on a line of its own. A line put after
    // the line of the ':' could split the first value of the job, or come between the tag and the mapping.
    private static readonly InsertNoFixCase[] JobInsertNoFixCases =
    [
        new("job-permissions-required: the job mapping starts on the line of an explicit key's colon", "job-permissions-required", """
            on: push
            jobs:
              ? build
              : runs-on:
                  - self-hosted
                steps:
                  - run: echo hi
            """),
        new("job-permissions-required: the tag of the job is on a line of its own", "job-permissions-required", """
            on: push
            jobs:
              build:
                !!map
                runs-on: ubuntu-24.04
                steps:
                  - run: echo hi
            """),
    ];

    [Test]
    public async Task Fix_JobInsertAfterJobKey_GivesExpectedText()
    {
        await Assert.That(CollectInsertFixFailures(JobInsertFixCases)).IsEmpty();
    }

    [Test]
    public async Task Fix_JobValueNotOnLaterLines_KeepsDiagnosticWithoutFix()
    {
        await Assert.That(CollectInsertNoFixFailures(JobInsertNoFixCases)).IsEmpty();
    }
}
