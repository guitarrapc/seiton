using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{

    [Test]
    public async Task RuleRegression_ScheduleEventRule_TableDriven()
    {
        var cases = new[]
        {
            new RuleCase(
            "ok-valid-cron",
            """
            on:
                schedule:
                    - cron: "*/5 * * * *"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ng-invalid-cron-syntax",
            """
            on:
                schedule:
                    - cron: "* * * *"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["cron", "invalid", "exactly 5 fields"]),
            new RuleCase(
            "ng-cron-too-frequent",
            """
            on:
                schedule:
                    - cron: "* * * * *"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["runs too frequently", "once per", "once every 5 minutes"]),
            new RuleCase(
            "ng-invalid-timezone",
            """
            on:
                schedule:
                    - cron: "0 0 * * *"
                      timezone: "Mars/Phobos"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["timezone", "invalid"]),
            new RuleCase(
            "ng-iana-like-invalid-timezone",
            """
            on:
                schedule:
                    - cron: "0 0 * * *"
                      timezone: "Asia/Somewhere"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["timezone", "invalid"]),
            new RuleCase(
            "ng-typo-timezone-did-you-mean",
            """
            on:
                schedule:
                    - cron: "0 0 * * *"
                      timezone: "Asia/Toky"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["timezone", "invalid", "did you mean", "Asia/Tokyo"]),
            new RuleCase(
            "ng-empty-timezone",
            """
            on:
                schedule:
                    - cron: "0 0 * * *"
                      timezone: ""
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["timezone", "must not be empty"]),
            new RuleCase(
            "ng-empty-cron",
            """
            on:
                schedule:
                    - cron: ""
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["cron", "must not be empty"]),
            new RuleCase(
            "ng-extremely-long-timezone",
            """
            on:
                schedule:
                    - cron: "0 0 * * *"
                      timezone: "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["timezone", "invalid"]),
        };

        await AssertRuleCases(new ScheduleEventRule(), "schedule-event", cases);
    }

    // The shortest interval between runs, for crons whose runs are far apart, cross an hour or a day,
    // or happen on only a few days of the year.
    [Test]
    public async Task RuleRegression_ScheduleEventRule_MinimumInterval()
    {
        static RuleCase Case(string name, string cron, string[] expected) => new(
            name,
            $"""
            on:
                schedule:
                    - cron: "{cron}"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ok
            """,
            expected);

        var cases = new[]
        {
            Case("ok-every-5-minutes", "*/5 * * * *", []),
            Case("ok-weekly", "0 3 * * 1", []),
            Case("ok-monthly", "0 0 1 * *", []),
            Case("ok-yearly", "0 0 1 1 *", []),
            Case("ok-never-matches", "0 0 30 2 *", []),
            Case("ng-across-hour", "58,1 * * * *", ["once per 180 seconds"]),
            Case("ng-across-midnight", "1,58 0,23 * * *", ["once per 180 seconds"]),
            Case("ng-day-of-month-or-day-of-week", "0,2 0 31 * 1", ["once per 120 seconds"]),
            Case("ng-leap-day-only", "0,4 0 29 2 *", ["once per 240 seconds"]),
            Case("ng-december-only", "0,4 0 * 12 *", ["once per 240 seconds"]),
            // The short interval comes after many longer ones.
            Case("ng-late-in-hour", "0,10,20,30,40,50,53 * * * *", ["once per 180 seconds"]),
            Case("ng-late-across-hour", "1,10,20,30,40,50,58 3,4 * * *", ["once per 180 seconds"]),
            Case("ng-late-across-midnight", "1,30,58 0,2,4,6,23 * * *", ["once per 180 seconds"]),
            Case("ng-late-in-year", "1,58 0,23 1,10,20,28,29 2,3 *", ["once per 180 seconds"]),
            // The shortest interval is reported, not the first one under the limit.
            Case("ng-shortest-of-several", "0,4,6 * * * *", ["once per 120 seconds"]),
            // The last and first minutes are close, but no two matching hours or days are adjacent.
            Case("ok-hours-not-adjacent", "1,58 0,2,4 * * *", []),
            Case("ok-days-not-adjacent", "1,58 0,23 1,3 * *", []),
            Case("ok-midnight-hour-missing", "1,58 23 * * *", []),
            Case("ok-short-interval-never-matches", "0,3 0 30 2 *", []),
        };

        await AssertRuleCases(new ScheduleEventRule(), "schedule-event", cases);
    }
}
