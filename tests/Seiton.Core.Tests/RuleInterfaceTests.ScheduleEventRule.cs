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
            ["on.schedule cron is more frequent than GitHub Actions supports", "shortest interval between two times in the cron expression is 1 minute.", "minimum interval is 5 minutes"]),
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

    // Cron syntax, the days that a cron matches, and the shortest interval between two of its times.
    [Test]
    public async Task RuleRegression_ScheduleEventRule_CronExpressions()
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
            Case("ng-across-hour", "58,1 * * * *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-across-hour-4-minutes", "0,56 * * * *", ["shortest interval between two times in the cron expression is 4 minutes"]),
            // 03:58 to 04:01 is on one day, so the day only has to exist. It does not need a matching neighbor.
            Case("ng-across-hour-on-one-day", "1,58 3,4 1 * *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ok-across-hour-never-matches", "1,58 3,4 30 2 *", []),
            Case("ng-across-midnight", "1,58 0,23 * * *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            // Sunday the 15th and Monday the 16th are adjacent only when a day matches either field.
            Case("ng-day-of-month-or-day-of-week", "1,58 0,23 15 * 1", ["shortest interval between two times in the cron expression is 3 minutes"]),
            // Each case has one order only: January 31 and May 1 do not match.
            Case("ng-day-of-month-before-day-of-week", "1,58 0,23 1 2 6", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-day-of-week-before-day-of-month", "1,58 0,23 30 4 6", ["shortest interval between two times in the cron expression is 3 minutes"]),
            // Only an item written as * (or */1) makes a day field give way to the other one. A range that has every value is
            // still a restriction, so a day that matches either field matches.
            Case("ng-every-day-of-month-by-step", "1,58 0,23 1/1 * 2", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-every-day-of-month-by-range", "1,58 0,23 1-31 * 2", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-every-day-of-week-by-step", "1,58 0,23 1 * 0/1", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-every-day-of-week-by-range", "1,58 0,23 1 * 0-6", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ok-any-day-of-month", "1,58 0,23 * * 2", []),
            Case("ok-any-day-of-month-step-1", "1,58 0,23 */1 * 2", []),
            Case("ok-any-day-of-week", "1,58 0,23 1 * *", []),
            Case("ok-any-day-of-week-step-1", "1,58 0,23 1 * */1", []),
            // */2 is not written as * or */1, so it is a restriction too. POSIX has no steps and GitHub does not describe this case.
            Case("ng-day-of-month-step-or-day-of-week", "1,58 0,23 */2 * 2", ["shortest interval between two times in the cron expression is 3 minutes"]),
            // Two restricted items that cover every day together are still restricted.
            Case("ng-day-of-month-covered-by-steps", "1,58 0,23 2-30/2,*/2 * 2", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-day-of-week-covered-by-steps", "1,58 0,23 1 * 1-5/2,*/2", ["shortest interval between two times in the cron expression is 3 minutes"]),
            // One unrestricted item is enough, wherever it is in the list.
            Case("ok-any-day-of-month-in-list", "1,58 0,23 2,* * 2", []),
            Case("ok-any-day-of-week-in-list", "1,58 0,23 1 * */1,2", []),
            // Each item of a list must have a value, the last one too.
            Case("ng-list-ends-with-comma", "0 0 1, * *", ["cron '0 0 1, * *' is invalid: cron field segment is empty"]),
            Case("ng-list-ends-with-comma-after-any", "0 0 * * *,", ["is invalid: cron field segment is empty"]),
            Case("ng-list-starts-with-comma", "0 ,1 * * *", ["is invalid: cron field segment is empty"]),
            Case("ng-list-has-empty-item", "0,,30 0 * * *", ["is invalid: cron field segment is empty"]),
            Case("ng-leap-day-only", "0,4 0 29 2 *", ["shortest interval between two times in the cron expression is 4 minutes"]),
            Case("ng-december-only", "0,4 0 * 12 *", ["shortest interval between two times in the cron expression is 4 minutes"]),
            // Many longer intervals come first, so a search that stops after the first few times misses the short one.
            Case("ng-late-in-hour", "0,10,20,30,40,50,53 * * * *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-late-across-hour", "1,10,20,30,40,50,58 3,4 * * *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-late-across-midnight", "1,30,58 0,2,4,6,23 * * *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-late-in-year", "1,58 0,23 1,10,20,28,29 2,3 *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            // Adjacent days that one calendar year does not show: the turn of the year, and the end of February in
            // common years and in leap years.
            Case("ng-across-year", "1,58 0,23 1,31 1,12 *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-february-28-to-march-1", "1,58 0,23 1,28 2,3 *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-february-28-to-29", "1,58 0,23 28,29 2 *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-february-29-to-march-1", "1,58 0,23 1,29 2,3 *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-saturday-to-sunday", "1,58 0,23 * * 0,6", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ok-february-27-and-march-1", "1,58 0,23 1,27 2,3 *", []),
            Case("ok-december-31-only", "1,58 0,23 31 12 *", []),
            Case("ok-one-day-of-week", "1,58 0,23 * 1,12 2", []),
            // The shortest interval is reported, not the first one under the limit.
            Case("ng-shortest-of-several", "0,4,6 * * * *", ["shortest interval between two times in the cron expression is 2 minutes"]),
            Case("ng-in-hour-shorter-than-across-hour", "0,1,58 * * * *", ["shortest interval between two times in the cron expression is 1 minute."]),
            // 1 to 5 is 4 minutes, and 23:58 to 00:01 is 3 minutes when two matching days are adjacent.
            Case("ng-across-midnight-shorter-than-in-hour", "1,5,58 0,23 * * *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-in-hour-when-days-not-adjacent", "1,5,58 0,23 1,3 * *", ["shortest interval between two times in the cron expression is 4 minutes"]),
            // 58 and 1 are close, but the hour or the day after 58 does not match.
            Case("ok-hours-not-adjacent", "1,58 0,2,4 * * *", []),
            Case("ok-days-not-adjacent", "1,58 0,23 1,3 * *", []),
            Case("ok-midnight-hour-missing", "1,58 23 * * *", []),
            // 0 and 3 are close, but February 30 does not exist.
            Case("ok-short-interval-never-matches", "0,3 0 30 2 *", []),
            // A step after one value runs to the end of the field: 20/15 is 20, 35, and 50.
            Case("ng-step-from-minute", "0,10,20/15,30,40,49,52 * * * *", ["shortest interval between two times in the cron expression is 1 minute."]),
            Case("ng-step-from-hour", "1,58 22/1 * * *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-step-from-day-of-month", "1,58 0,23 30/1 * *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-step-from-month", "1,58 0,23 1,31 7/1 *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-step-from-day-of-week", "1,58 0,23 * * 5/1", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ok-step-from-minute", "20/15 * * * *", []),
            // Saturday is the last day of the field.
            Case("ok-step-from-saturday", "1,58 0,23 * * 6/1", []),
            // Day of week is 0 to 6. Some cron tools read 7 as Sunday, but GitHub documents 0 to 6 only.
            Case("ng-day-of-week-7", "0 0 * * 7", ["cron '0 0 * * 7' is invalid: day of week must be 0 to 6. Sunday is 0"]),
            Case("ng-day-of-week-7-in-list", "0 0 * * 1,7", ["is invalid: day of week must be 0 to 6. Sunday is 0"]),
            Case("ng-day-of-week-7-in-range", "0 0 * * 5-7", ["is invalid: day of week must be 0 to 6. Sunday is 0"]),
            Case("ng-day-of-week-7-with-step", "0 0 * * 7/2", ["is invalid: day of week must be 0 to 6. Sunday is 0"]),
            Case("ng-day-of-week-8", "0 0 * * 8", ["is invalid: day of week must be 0 to 6. Sunday is 0"]),
            Case("ok-day-of-week-0", "0 0 * * 0", []),
            Case("ok-step-7-in-day-of-week", "0 0 * * */7", []),
            // A step past the end of the field leaves the first value only.
            Case("ok-step-larger-than-field", "1/2147483647 * * * *", []),
            Case("ok-range-step-larger-than-field", "1-5/2147483647 * * * *", []),
            // Without the check, a step of 0 never reaches the end of the field and the lint does not return.
            Case("ng-step-0", "*/0 * * * *", ["is invalid: step in cron segment is invalid"]),
            // 4294967296 is 0 when it is cut to 32 bits.
            Case("ng-number-over-32-bits", "4294967296 * * * *", ["is invalid: invalid cron value"]),
            Case("ng-six-fields", "0 0 * * * *", ["is invalid: cron must have exactly 5 fields"]),
            // The first and last value of each field, and the values next to them.
            Case("ok-field-minimums", "0 0 1 1 0", []),
            Case("ok-field-maximums", "59 23 31 12 6", []),
            Case("ng-minute-60", "60 * * * *", ["is invalid: invalid cron value"]),
            Case("ng-hour-24", "0 24 * * *", ["is invalid: invalid cron value"]),
            Case("ng-day-of-month-0", "0 0 0 * *", ["is invalid: invalid cron value"]),
            Case("ng-day-of-month-32", "0 0 32 * *", ["is invalid: invalid cron value"]),
            Case("ng-month-0", "0 0 * 0 *", ["is invalid: invalid cron value"]),
            Case("ng-month-13", "0 0 * 13 *", ["is invalid: invalid cron value"]),
            Case("ng-range-backwards", "0 5-1 * * *", ["is invalid: range in cron segment is invalid"]),
            // Names are valid only in the month and day of week fields, each with its own names.
            Case("ng-name-in-minute", "MON/1 * * * *", ["cron 'MON/1 * * * *' is invalid: invalid cron value"]),
            Case("ng-name-in-hour", "1,58 MON/1 * * *", ["is invalid: invalid cron value"]),
            Case("ng-name-in-day-of-month", "0 0 MON * *", ["is invalid: invalid cron value"]),
            Case("ng-day-name-in-month", "0 0 * MON *", ["is invalid: invalid cron value"]),
            Case("ng-month-name-in-day-of-week", "0 0 * * JAN", ["is invalid: invalid cron value"]),
            Case("ok-names", "0 0 * JAN-MAR MON-FRI", []),
            // Saturday and Sunday are adjacent, and so are December 31 and January 1.
            Case("ng-name-saturday-and-sunday", "1,58 0,23 * * SAT,SUN", ["shortest interval between two times in the cron expression is 3 minutes"]),
            Case("ng-name-december-and-january", "1,58 0,23 1,31 DEC,JAN *", ["shortest interval between two times in the cron expression is 3 minutes"]),
            // In spring, 02:01 moves to 03:00 in this time zone. Only the times in the cron expression are compared.
            new RuleCase(
            "ok-daylight-saving-time-not-applied",
            """
            on:
                schedule:
                    - cron: "1 2,3 * * *"
                      timezone: "America/New_York"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ok
            """,
            []),
            // The check itself still runs for a cron with a time zone.
            new RuleCase(
            "ng-too-frequent-with-timezone",
            """
            on:
                schedule:
                    - cron: "1,5 2,3 * * *"
                      timezone: "America/New_York"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["shortest interval between two times in the cron expression is 4 minutes"]),
        };

        await AssertRuleCases(new ScheduleEventRule(), "schedule-event", cases);
    }
}
