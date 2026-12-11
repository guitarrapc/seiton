# Plan: Open items from the review of the skill references (2026-12)

## Goal

Fix the problems that the review of the `seiton` skill references found outside its scope. The review checked `src/Seiton/Skills/references/` against the code. #249 fixed what the review found in the references and in the code that they describe. The items below are the rest. Each item says what Seiton does today, how to change it, and how to test the change.

## Status

Checked on 2026-12-09 against `3d29dbf9` (`main`) with the changes of `worktree-skill-review-fixes`, which #249 merged into `main` (`32e9f5c6`). "This branch" in the text below is that branch. R1 is done: #250 merged `claude/fix-spec-cleanup-findings` into `main` on 2026-12-09 (`9f8ceee4`). R6 is done: #252 merged it into `main` on 2026-12-10 (`2215cb2f`). R2 is done: #253 merged the branch `with` into `main` on 2026-12-10 (`fa67b061`). The R2 change also resolves R7. R3 is done: #254 merged the branch `claude/disable-step-item-line` into `main` on 2026-12-11 (`528d4812`). The docs part of R4, R5, and R8 are done: #255 merged the branch `claude/r4-r5-r8` into `main` on 2026-12-11 (`6d6564da`). The rest of R4 is done on 2026-12-11: the owner chose that `--ignore` also matches a whole rule ID. It is not merged yet.

| ID | Priority | Item | Origin | Owner decision needed |
|---|---|---|---|---|
| R1 | High | **Done** (#250). Merge `claude/fix-spec-cleanup-findings` | Found during the review | No (merged) |
| R2 | Medium | **Done** (#253). The `checkout-persist-credentials` fix breaks a workflow when a `with:` value is an alias | CLI run on 2026-12-09 | No |
| R3 | Medium | **Done** (#254). `disable-step` fails when the range of the step starts on a line with `-` | Linter spec §5.5 "Still open", CLI run on 2026-12-09 | No |
| R4 | Medium | **Done** (docs: #255; rule IDs: not merged yet). `docs/usage.md` shows `--ignore` with rule IDs, which hides nothing | Review | No (the owner chose an exact match on the rule ID) |
| R5 | Medium | **Done** (#255). Arguments after `--` are ignored without a message | Review | No (the owner chose to read them as files) |
| R6 | Low | **Done** (#252). `forbidden-uses` examples and wording that R1 does not fix | Review | No |
| R7 | Low | **Done** by R2. An anchored step reused under different shells gets the fix for one shell | Linter spec §5.8.13 "Still open" | No |
| R8 | Low | **Done** (#255). CLI tests that change the working directory use different parallel keys | Review | No |

A related item is in another plan: O3 in `plan_follow_github_actions_spec_open_items.md` (`disable-next-line` and `if-cond` on a `|-` block scalar).

## 1. Work items

### 1.1 R1: Merge `claude/fix-spec-cleanup-findings`

**Done.** #250 merged the branch into `main` on 2026-12-09 (`9f8ceee4`), after `main` was merged into it. The §5.8.6 conflict was resolved as "Overlap with this branch" says, and the result also keeps "there are no built-in allow patterns" from this branch. `docs/configuration.md` and `src/Seiton/Program.cs` merged without a conflict, and their merged text agrees. Before the merge, the pull request also added the fixes of its own review: `exclude-images` and `ignore-images` match every Docker Hub spelling of an image, and the `--config` help text no longer shows `&lt;cwd&gt;`. The text below describes the branch before the merge.

**Seiton today.** The local branch `claude/fix-spec-cleanup-findings` has 4 commits that are not on `main`, and it has no pull request (checked 2026-12-09). It starts from `44b7c8fb`, two commits behind `main`. Its last commit (`9cd491a2`) fixes the findings of its own adversarial review. It contains:

- VYaml 1.6.2. The parser takes the position of a scalar from the event range and no longer searches the source.
- `fix.images.exclude-images` and `ignore-images` match a Docker Hub official image by its short name (`ubuntu` for `library/ubuntu`).
- `Seiton.Update` commands exit with the code that they return.
- `--format` has no `-f` alias, so a `-f` value no longer counts as an explicit `--format`.
- `forbidden-uses`: the allow-list branch is removed. It never ran, because `deny` falls back to `bad-org/*`. The docs say that `allow` lists exceptions to `deny`.

**Overlap with this branch.**

- `Seiton_Linter_spec.md` §5.8.6: both branches rewrite the same bullets with the same meaning, so the merge conflicts. Keep the four bullets of the other branch, and add to its first bullet that a non-empty `deny` replaces the default. `Seiton_Configuration_spec.md` on this branch refers to §5.8.6 for that rule.
- `docs/configuration.md`: the changes do not overlap. This branch changes the `forbidden-uses` row of the rule table. The other branch adds bullets to the `forbidden-uses` section. After the merge, read both and make sure that they agree.
- `src/Seiton/Program.cs`: the changes do not overlap. This branch changes the top-level statements. The other branch changes the `--format` parameters.

**Change.** Open a pull request for the branch and merge it, before R6. Merge `main` into it first. Then run the full `dotnet test`.

### 1.2 R2: `checkout-persist-credentials` fix and an alias in `with:`

**Done** on the branch `with` (2026-12-10), merged by #253. The check of the other fixes found the same problem in `deny-write-all`, `if-expr-wrapper`, `run-secrets-context-direct-use`, and `run-inputs-context-direct-use`, and the review found inserts placed after the line of an aliased value and inserts into anchored mappings. With the owner's agreement, the parser marks each step and job that is read through an alias, is inside an anchored node, or holds an anchor or an alias, and `RuleBase` drops the fix of a diagnostic that such a step or job owns. The diagnostic stays (Linter spec §8.5). The "Change" below, to find the insert line from the input key, is not needed. Parser fixes are dropped when the document has an anchor or an alias below the root. Network pin fixes are not covered (§8.5 "Still open"). The text below describes Seiton before the change.

**Seiton today.** When an input value under `with:` is an alias, the fix inserts `persist-credentials: false` at the anchor, not under `with:`. Reproduced on 2026-12-09 with `tests/Seiton.Core.Tests/fixtures/schema/actionlint/testdata/ok/anchors.yaml`:

```yaml
  test2: &job
    runs-on: &runner windows-latest
    # ...
    steps:
      - uses: actions/checkout@v6
        with:
          ref: *runner
```

`seiton --fix` inserted `persist-credentials: false` 8 times under `test2:`, in front of `runs-on:`. The file was valid before the fix and had 16 `syntax-check` errors after it.

The fix inserts the line in front of the first input, and it finds that input by the offset of its value. The value of an alias is the anchored value, which is on the `runs-on:` line here. The diagnostic stays after each pass, so each of the 8 fix passes inserts the line again.

The fix writes an invalid workflow, which DP-SAFE-FIX does not allow.

**Change.** Find the insert line from the input key, not from its value. Offer no fix when that line is not inside the `with:` block of the step. `runner-no-latest` already leaves anchored and aliased labels unchanged (Linter spec §4.5.6). Check the other fixes that take a position from the range of a value, because the range of an alias value is the range of the anchored value.

**Tests.** Fix mode on the anchors fixture adds no `syntax-check` error. A step whose first input under `with:` is an alias gets the line under `with:`, or no fix. A step without aliases gets the same fix as today.

### 1.3 R3: `disable-step` and a step range that starts with `-`

**Done** on the branch `claude/disable-step-item-line` (2026-12-11), merged by #254. VYaml gives no start position for a mapping, so the parser keeps the source position of the first key of each step (`StepData.FirstKeyStart`; for a key that is an alias, the position of the alias). `disable-step` finds the dash in front of that key, with only blanks, comments, properties, and `?` between them. When there is no such dash, it searches from the range as before. Linter spec §5.5 has a "Lessons learned" paragraph in place of "Still open". The text below describes Seiton before the change.

**Seiton today.** `disable-step` finds the step item by walking up from the first line of the range of the step. That range covers one key or value of the step (Linter spec §5.5). When its first line starts with `-`, that line is taken for the step item. Two forms do this:

- A `wait:` step with a block sequence of targets. The range of a `wait` step is its first target. Reproduced on 2026-12-09:

  ```yaml
        # seiton: disable-step if-cond
        - wait:
            - svc
  ```

  `syntax-check` reports "disable-step requires a following step item in the same steps sequence" at the directive, and nothing is suppressed. `wait: [svc]` works.

- A block scalar `run:` whose first content line starts with `-`. Linter spec §5.5 records this as "Still open" and calls the input rare.

A block sequence under `wait:` is an ordinary YAML form, so the "rare" reason in §5.5 does not hold for it.

**Change.** Bind the directive to the start of the step item, not to the start of the range of the step. Keep the line of the step item with the step when the parser reads it. Do not change the range of the step, because the rules report at it. Remove the "Still open (disable-step)" paragraph from §5.5.

Another option is to set the range of a `wait` step to its key, as for `wait-all` and `parallel`. That fixes only the first form and moves the diagnostics of `wait` steps, so it is not recommended.

**Tests.** Both forms above are suppressed. A directive before a list under `with:` still binds to the step that owns the list (`DisableStep_NestedSequenceBeforeRun_BindsStepItemNotNestedItem`). The parser change adds data to each step. Check the allocated bytes of `CoreParsingBenchmark` and `CoreLintBenchmark`.

### 1.4 R4: `--ignore` examples with rule IDs

**Docs done** on the branch `claude/r4-r5-r8` (2026-12-11). The examples in `docs/usage.md` use message text. The section says that a rule ID suppresses nothing, and points to `rules.<rule-id>.enabled: false` and the inline directives. Checked with the CLI: `--ignore 'label "my-runner" is unknown'` and `--ignore 'is not pinned to a full-length commit SHA'` suppress their warnings, and `--ignore runner-label` and `--ignore unpinned-uses` suppress nothing. #255 merged this.

**Rule IDs done** (2026-12-11). The owner chose that a pattern also suppresses a diagnostic when it is equal to the whole rule ID (case-insensitive). Part of a rule ID matches only the message, as before. `DiagnosticsIgnoreFilter.IsIgnored` takes the rule ID. `CliIgnoreRuleIdTests` runs `--ignore job-timeout-minutes-required` in check and fix mode, and checks that `--ignore job-timeout` suppresses nothing. CLI spec §2.2 has a "Lessons learned" paragraph, and `docs/usage.md`, the Configuration spec, and the skill reference `inline-suppression.md` say so. The text below describes Seiton before the docs change.

**Seiton today.** `--ignore` hides a diagnostic when its message contains the text (`DiagnosticsIgnoreFilter.IsMessageIgnored`, called from `CheckCommand.cs` and `FixCommand.cs`). A message does not contain the rule ID. `docs/usage.md` shows `seiton --ignore 'runner-label'` and `seiton --ignore 'runner-label' --ignore 'unpinned-uses'`. These hide nothing. Checked on 2026-12-09: with `--ignore unpinned-uses`, the `unpinned-uses` warning is still reported.

**Change.** Replace the two examples with message text. Show how to turn a rule off: `rules.<id>.enabled: false` in the config file, or an inline directive. The skill reference `inline-suppression.md` already describes `--ignore` correctly.

If `--ignore` should also match the rule ID, that is a behavior change that hides more than today. It needs the owner's decision.

**Tests.** None for the docs. If `--ignore` changes, add a process test for a rule ID.

### 1.5 R5: Arguments after `--`

**Done** on the branch `claude/r4-r5-r8` (2026-12-11). The owner chose to read the arguments after `--` as files. The root command and `check` add `ConsoleAppContext.EscapedArguments` after `FILES`, in check and fix mode. CLI spec §1.1 and §5 and `docs/usage.md` say so. `CliEndOfOptionsTests` runs `seiton -- -ci.yml`, `seiton check -- -ci.yml`, `seiton --fix --dry-run -- -ci.yml`, and `seiton a.yml -- -b.yml` in a directory without workflows. The text below describes Seiton before the change.

**Seiton today.** The CLI framework keeps the arguments after `--` apart, and Seiton never reads them. `seiton -- ci.yml` ignores `ci.yml` and looks for workflows from the current directory. Checked on 2026-12-09 in a directory without workflows: the CLI printed "no workflow files found" and exited with 0. A CI script that puts `--` before a file name that starts with `-` lints nothing and passes.

**Change.** The owner chooses one:

- Read the arguments after `--` as files. This is the usual meaning of `--`.
- Reject them with exit code 2 (`ExitCode.InvalidOptions`) and a message.

`CliIgnoreArgs.MergeRepeated` already leaves the arguments after `--` unchanged.

**Tests.** A process test: `seiton -- <file>` lints the file, or exits with 2.

### 1.6 R6: `forbidden-uses` docs that R1 does not fix

**Done** (#252). The examples use an `allow` pattern inside a `deny` pattern, `docs/rules.md` says "warning", and the docs say that a non-empty `deny` replaces the default. The text below describes the docs before the change.

**Seiton today.** `allow` lists exceptions to `deny` (Linter spec §5.8.6). These places still show `allow` as an allow-list, or the rule as an error:

- The example in `Seiton_Configuration_spec.md` has `deny: "deprecated-org/*"` and `allow: "approved-org/*"`. The `allow` pattern matches nothing that `deny` matches, so it does nothing.
- The `seiton init` template (`LintConfigLibrary.cs`) has `allow: actions/*` with `deny: some-untrusted-org/*`. It has the same problem.
- The `forbidden-uses` section of `docs/rules.md` says "Errors or warns (per policy)", "violate configured allow/deny patterns", and "explicitly allowed", and the example has the comment `# ERROR: denied by policy`. The rule reports only warnings.

**Change.** Use an `allow` pattern that is an exception inside a `deny` pattern, as R1 does in `docs/configuration.md` (`deprecated-org/still-supported-action`). Say "warning" in `docs/rules.md`. The template is under `src/`, so follow test-first.

**Tests.** The template still validates (`LintConfigLibraryTests`).

### 1.7 R7: Anchored step under different shells

**Done** by R2. An anchored step and each alias of it are marked, so the rules report it without a fix, for every shell. This is stricter than the change below: a step reused under one shell only also gets no fix. The text below describes Seiton before the change.

**Seiton today.** Linter spec §5.8.13 records this as "Still open". Reproduced on 2026-12-09 with the anchors fixture and the default sort order: the anchored step `run: echo ${{ env.R }}` is in the job `test1`, which uses bash, and is reused in `test2`, which uses pwsh. The fix wrote `echo $env:R`, the pwsh form, into the bash job. The diagnostics of the two jobs are equal, and only one of them is kept with its fix. `output.sort-order` changes which one.

**Change.** When equal diagnostics carry different fixes, keep the diagnostic and drop the fix (DP-SAFE-FIX). The output then does not depend on the sort order (DP-ACTIONABLE). Remove the "Still open" paragraph from §5.8.13.

**Tests.** In the anchors fixture, the anchored step gets no fix, and its diagnostic is still reported. Equal diagnostics with equal fixes keep the fix.

### 1.8 R8: Parallel keys of CLI tests

**Done** on the branch `claude/r4-r5-r8` (2026-12-11). Every test that changes the working directory or the environment uses the key `ProcessState`. The four `CheckCommandTests` tests that change the working directory and `FeedbackMigrationCliTests` also redirect the console, so they use `[NotInParallel(["Console", "ProcessState"])]`. TUnit 1.12.111 has no constructor that takes two strings, so the keys are passed as an array. A probe test checked that a test with both keys does not run at the same time as a test with either key, and that tests without a key do run at the same time. The full `dotnet test` passed 3 times in a row.

Still open: many tests without a key read the working directory or the environment, for example `FixCommand.RunAsync` with `config: null`, which finds the config file from the working directory. They can run while a `ProcessState` test changes that state. No failure was seen. The text below describes the tests before the change.

**Seiton today.** TUnit runs tests with different `NotInParallel` keys at the same time. These tests change process state under different keys:

- `CheckCommandTests` sets `Environment.CurrentDirectory` under the key `Console`.
- `FixCommandTests` changes the working directory, and `CliConfigBridgeTests` sets `SEITON_FORMAT` and `GITHUB_ACTIONS`, under the key `ProcessState`.
- `FeedbackMigrationCliTests` changes the working directory under the key `FeedbackMigrationFixture`.

Two of them can run at the same time, and a test can then find the config file of another test's directory. No failure was seen.

**Change.** Put every test that changes the working directory or the environment under one key. A test that also redirects the console needs both keys. Check how the TUnit version in use accepts more than one key.

**Tests.** The full `dotnet test` passes several times in a row.

## 2. Order

| Step | Content | Why here |
|---|---|---|
| 1 | R1 (done, #250) | Removes the conflicts before other work changes the same files |
| 2 | R2 (done, #253) | The fix writes an invalid workflow |
| 3 | R3 (done, #254) | A documented directive fails on an ordinary form |
| 4 | R4 (done; rule IDs not merged yet) | The docs show commands that do nothing |
| 5 | R6 (done, #252) | After R1 |
| 6 | R5 (done, #255) | After the owner decides |
| 7 | R7 (done by R2), R8 (done, #255) | Rare input, or no failure seen |

## 3. Not planned

| Item | Reason |
|---|---|
| `--ignore` after a file name | With no other `--ignore`, the CLI reads it as a file and stops with "file not found: --ignore". With an `--ignore` before the file, this branch joins both values, so the command works. Finding the first file needs a list of the options that take a value. The failure is not silent |
| A double-quoted scalar in a step, continued on a line that is not indented more than the dash of the step | The line ends the `disable-step` scope early. YAML 1.2 does not allow a continuation line at that indent (DP-REALISTIC) |

## 4. Verification

- Follow `.claude/skills/test-first-development/SKILL.md` for each change under `src/` (R2, R3, R5, R6, R7): a failing test first, then the change, then the full `dotnet test`.
- Performance gate for R3 and R7: allocated bytes are the criterion, with no increase on the clean path. Compare the mean only between two worktrees, back to back.
- When a change touches the skill references, keep `src/Seiton/Skills`, `.claude/skills/seiton`, and `.agents/skills/seiton` identical.
