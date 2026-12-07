# Plan: Follow the GitHub Actions spec (gap audit 2026-12-01)

## Goal

Close the gaps between Seiton and the current GitHub Actions behavior that the data pipeline does not cover. The previous plan (`.github/docs/plans/plan_follow_github_actions_spec_2026_11.md`) refreshed the generated data. This plan covers what that refresh could not see: hand-written rules, curated data files, the weekly update workflow, and user-facing examples.

## Status

F1 (offline rules) is merged in #233. F8 is on `main` (`ea400f48`). F5 and F7 are merged in #238. F3, F6, and F9 are on `main` (`2be67653`). F2 is merged in #239. F4 and F10 are merged in #240. F11 and F14 are on `main` (`76a70119`). F12, F13, and F15 are merged in #241. F1 (online rules) is implemented on `follow-spec/f1-online` (2026-12-07), not merged. F16 is not started.

| Item | Value |
|---|---|
| Audit date | 2026-12-01 |
| Base commit | `24f5984` (`main`) |
| Latest release | 1.8.0 |
| Findings | 16 (6 high, 7 medium, 3 low). F15 was added on 2026-12-03 (§1). F16 was added on 2026-12-07 during F1 (§3.16). |
| Decisions open | 8 (§5). None needs the owner's decision. D1, D2, D3, D5, D11, and D12 are decided. |

## 1. How the gaps were found

- **Generated data is current.** `dotnet run --project src/Seiton.Update -- update` ran end to end in a separate clone on 2026-11-30 (UTC). No `.g.cs` file changed, and `verify` passed. The gaps below are therefore outside the pipeline.
- **Upstream sources read:** the GitHub Changelog `actions` feed (2026-02 to 2026-11), `actions/runner-images` announcements, `github/docs` at `63ea6df`, the workflow schema in `actions/languageservices`, the action manifest schema and `HandlerFactory.cs` in `actions/runner`, schemastore, `github/gh-actions-lock` at `51e2254`, and `action.yml` files per major version.
- **Reproduction:** each finding marked *reproduced* was run with a CLI built from `24f5984`.
- **Not done:** nothing was executed on GitHub. Statements about GitHub's runtime behavior come from the documents and source code above. Later, one run on GitHub on 2026-12-07 checked D10, D11, and two F13 limits (§6, "GitHub run").
- **Follow-up sweep (2026-12-03):** every post in the Changelog `actions` feed from 2026-01-01 to 2026-12-03 was read again. The syntax that each post adds was linted with a CLI built from branch `lock`. The sweep found F15 and six more copies of the F9 example (§3.9). The other posts are already supported, are listed in this plan, or have nothing that a linter can check.

Findings keep the numbers F1 to F14 that were reported in the audit. F8 was reported as medium and is now high, because a later check found that it produces false-positive errors (§3.8). F15 comes from the follow-up sweep.

## 2. Findings

| ID | Priority | Upstream fact | Seiton today | Effect | Evidence | Status |
|---|---|---|---|---|---|---|
| F1 | High | Workflow dependency lockfiles are generally available (2026-10-28) | Offline rules: implemented. Online rules: check the locked commit. Before: `actions.lock` was ignored, and the CLI never ran online rules | Before: false positive, and `--fix` made the workflow disagree with its lockfile | Reproduced (dry run), upstream guide | Offline rules: done (#233). Online rules: implemented (2026-12-07), not merged (§3.1) |
| F2 | High | Node 20 removed (2026-09-23) | Only node12 and node16 are known as deprecated | Missed finding | Reproduced | Done (#239) |
| F3 | High | `ubuntu-22.04*` deprecated (2026-09-17), VS2026 labels deprecated (2026-12-01) | `deprecated-labels.json` is empty and no rule reads it | Missed finding | Reproduced | Done (`2be67653`) |
| F4 | High | Only seven triggers may write the default-branch cache | Three low-trust triggers are built in | Missed finding | Reproduced | Done (#240) |
| F5 | High | `stacked` activity type (stacked pull requests GA 2026-10-06) | `unsupported activity type: stacked` | False-positive error | Reproduced | Done (#238) |
| F8 | High | New majors of five popular actions | Catalog holds the previous majors | False-positive errors and warnings | Reproduced | Done (`ea400f48`) |
| F6 | Medium | `xcode-27*` labels run macOS 27 | OS family is not recognized | Missed finding | Reproduced | Done (`2be67653`) |
| F7 | Medium | — | The weekly workflow never fetches upstream | Drift is not detected | Source, run history | Done (#238) |
| F9 | Medium | `ubuntu-latest` is 26.04, `macos-latest` is 26 | `fix-mapping` examples use 24.04 and 15 | Copying the example downgrades the image | Source | Done (`2be67653`) |
| F10 | Medium | A called workflow may not request more cache access than its caller allows | Not checked | Missed finding | Reproduced | Done (#240) |
| F11 | Medium | `pull_request_target` is blocked by default in public repositories from 2026-12-02 | `dangerous-triggers` documentation does not say so | Outdated guidance | Documentation | Done (`76a70119`) |
| F15 | Medium | The server trims trailing newlines in `if:` and `runs-on:` | A block scalar with a trailing newline is reported in both fields | False-positive warnings | Reproduced, upstream pull request, run on GitHub | Done (#241) |
| F16 | Medium | — | `known-vulnerable-actions` has no advisory source and reports nothing | Missed findings for users who enable it | Source | Not started (§3.16) |
| F12 | Low | Composite steps do not support `timeout-minutes` | Accepted | Missed finding | Reproduced, run on GitHub | Done (#241) |
| F13 | Low | Documented limits: 500 KB per workflow file, 21,000 characters per `run`, step `timeout-minutes` integer up to 360 | Not checked | Missed finding | Reproduced, run on GitHub | Done (#241) |
| F14 | Low | Archived actions, removed events, deprecated inputs | Short lists and old examples | Missed findings, outdated examples | Partly reproduced | Done (`76a70119`) |

## 3. Work items

### 3.1 F1: Workflow dependency lockfile

**Upstream.** `.github/workflows/actions.lock` records the commit for each action an onboarded workflow uses. GitHub runs the recorded commit and states that SHA pinning in the workflow file is no longer necessary for such workflows. GitHub code search returned about 4,780 files on 2026-12-01, among them `python/cpython` and `home-assistant/core`.

**Seiton before F1.** With a lockfile that covers `actions/checkout@v7.0.1`, `unpinned-uses` warned, and `--fix --enable-pin-network --dry-run` rewrote the reference to a SHA. The `gh actions-lock` troubleshooting guide says that a SHA-pinned `uses:` needs an entry keyed by that SHA and that an entry for the matching tag does not cover it. Applying the fix therefore made the workflow disagree with its lockfile.

**Implemented** (`Seiton_Linter_spec.md` §4.5.4). What differs from the plan below:

- The format comes from the JSON schemas in `github/actions-lockfile`. Seiton validates the lockfile fields locally. See the linter spec §4.5.4 for checks delegated to `gh actions-lock --verify` and GitHub. Of 150 lockfiles found by code search, 149 are accepted. The other one is v0.0.1.
- The lockfile is read on the first unpinned step that needs it, and not for each repository root in advance (Change, item 1).
- Pin remediation is also withheld when the lockfile cannot be used, because it is then unknown whether the workflow is onboarded.
- Each affected step warning gives the reason for an unusable lockfile so it stays visible after suppression. It also suggests `gh actions-lock --verify`, an update of Seiton when the version is newer, or an upgrade of the lockfile when it is v0.0.1.
- A ref in `action.yml` that the lockfile records is still reported, but not rewritten (Change, item 4). A workflow in the lockfile that calls the action needs an entry for the ref as written, and `gh actions-lock` adds no entries for `./` calls.
- The ref is compared as written, also for a full SHA (Matching). This is how `github/actions-lockfile` compares it. `gh actions-lock` compares full SHAs in lower case and writes them in lower case to the lockfile.
- The rejection conditions are stricter than the test list below, because the parsers of GitHub and Seiton must not read one file in two ways. See §4.5.4.
- Owner's decisions: migration is suggested as a hint only (no new rule), `--fix` names the `gh actions-lock` command and does not run it, and refs in `action.yml` stay reported but are not rewritten.
- With a lockfile present, the suggested command names the workflow. The command without arguments onboards every workflow, which is wrong for a repository that adopts lockfiles gradually.

`unpinned-uses` reports before and after on repositories with a lockfile: `python/cpython` 72 → 0, `home-assistant/core` 136 → 0, `icsharpcode/ILSpy` 48 → 0, `coollabsio/coolify` 34 → 0, `nats-io/nats-server` 65 → 1, `github/gh-actions-lock` 11 → 0, `github/actions-lockfile` 5 → 0. The remaining one is a reusable workflow call, which the lockfile does not cover.

**Lockfile contract** (read from `gh-actions-lock` and five public lockfiles, all `version: 'v0.0.3'`):

| Part | Rule |
|---|---|
| `workflows` | Key is the repository-relative path (`.github/workflows/ci.yml`). A workflow is onboarded only when it is listed. |
| `workflows.<path>[]` | `owner/repo@ref`. The sub-action path is dropped: `github/codeql-action/init@v4.39.4` is recorded as `github/codeql-action@v4.39.4`. |
| `dependencies` | Same key form. Each entry has `ref`, `commit` (`sha1-<40 hex>`), `owner_id`, `repo_id`, and optionally `uses` for transitive entries. |
| Matching | `owner/repo` is case-insensitive. The ref is case-sensitive, except that a full SHA is case-insensitive. |
| Not covered | Reusable workflow calls, `action.yml` on its own, container images, local `./` actions |

**Change.**

1. Read the lockfile once per repository root at the boundary that already does file access, and pass it to rules as immutable data. Rules do no file access for it. Playground and stdin input have no lockfile and keep today's behavior.
   - Changed on 2026-12-07: the Playground has a Lockfile tab beside Config. Its content is parsed once at the Playground boundary and given to the engine as `LintConfig.WorkflowLockfile`, so the states are those of a lockfile on disk (`Seiton_Linter_spec.md` §4.5.4). An empty tab keeps the behavior without a lockfile. Stdin still has no lockfile.
2. `unpinned-uses` does not report a step when the workflow is onboarded, the workflow lists the key, and `dependencies` has that key with a full commit. In verbose mode it emits the same kind of info diagnostic as `ignore-actions`.
3. In an onboarded workflow, a step that is not covered is still reported, but without pin metadata, so `--fix` does not rewrite it. The help text names `gh actions-lock`.
4. Reusable workflow calls, `action.yml`, and container images keep today's behavior.
5. A lockfile that is malformed, oversized, reached through a reparse point, or of a newer version grants no relaxation. The CLI prints one notice per lockfile.

**Second part, separate pull request.** `known-vulnerable-actions`, `impostor-commit`, `ref-confusion`, and `stale-action-refs` should evaluate the locked commit instead of the symbolic ref.

Implemented on `follow-spec/f1-online` (2026-12-07). The contract is `Seiton_Linter_spec.md` §4.5.7.

- **Found first:** the CLI never ran the online rules. `OnlineAuditEngine` existed, but no command called it, and its diagnostics bypassed severity overrides and suppression. The owner chose to wire `check` and `fix` in the same change. Users who had enabled an online rule now get API calls and reports.
- **Wiring:** a first lint collects the targets of all files, one lookup per `owner/repo@ref` resolves them, and the lint that reports reads the results from `LintConfig.OnlineAudit`. A ref that a fix writes is resolved before the final lint of that file.
- **Locked commit:** `impostor-commit` and `stale-action-refs` check the locked SHA-1 commit of a covered step. `ref-confusion` checks the ref as written (D13).
- **Correction to the audit:** zizmor 1.33 does not evaluate the locked commit. It skips `impostor-commit` and `ref-confusion` for a locked step (zizmor #2534, #2536). Seiton checks instead, so nothing is relaxed.
- **Resolver bugs that would have caused false positives** (D14):
  - A SHA that the repository does not have answers 422, which failed the lookup.
  - Only the first 100 tags were read.
  - Reachability meant "head of a branch", so every older commit on `main` without a tag was an impostor.
- **`known-vulnerable-actions`** stays inactive, because there is no advisory source. The docs say so, and F16 tracks the source.

Verification on 2026-12-07:
- `Seiton.Core.Tests`: 3212 passed, 1 skipped.
- `Seiton.Tests`: 468 passed.
- `Seiton.Update.Tests`: 286 passed.
- `Seiton.Playground.Tests`: 192 passed, 1 skipped.

Benchmarks and a run against the GitHub API are in §6.

**Review follow-up (2026-12-07).** A review of #242 found eight defects in the online audit. All were reproduced with a failing test and fixed. The contract is `Seiton_Linter_spec.md` §4.5.7.

- `ignore-actions` and the lockfile shared one result per key. When a SHA as written was ignored and another step was locked to the same commit, the order of the steps decided whether the locked step was checked or the ignored step was reported. The rules now match `ignore-actions` against the ref as written of each target, apart from the lookup results.
- `ghes-fallback` chose the host per request. A branch on GHES and a tag on github.com made a false `ref-confusion`. The host is now chosen once per repository, as §5.13 already said. A repository read from github.com now also gets the web reachability lookup.
- `check` read each file twice: once to collect the targets and once to lint. A file changed in between passed without its online check. `check` now lints the content that it collected from.
- `stale-action-refs` never reported a missing or unreachable commit, even with `impostor-commit` disabled. It now leaves those commits to `impostor-commit` only when that rule is enabled. Stricter, so no owner decision.
- `known-vulnerable-actions` alone started the lookup, which could only fail the run. It now sends no request.
- `timeout-seconds` limited a whole lookup instead of each request, and a waiter that timed out left the shared tag read running beside the next lookup. The timeout is now per request, inside the resolver.
- With `on-error: fail`, the lookups after the first failure still ran. The first failure now cancels the others.
- `fix` rejected stdin only after the lookup, so a network failure hid the input error. It now rejects stdin first. `fix a.yml -` no longer edits `a.yml` before it fails.
- Not fixed: pin remediation has the same two network defects (per-operation timeout, per-request GHES fallback). Recorded as Still open in `Seiton_Linter_spec.md` §5.13.
- Verification: `dotnet test`, 4174 tests, 0 failed, 2 skipped. Against the GitHub API with no token: this repository's workflows resolved 13 references in about 2.5 seconds and reported nothing. With only `stale-action-refs` enabled, a SHA that `actions/checkout` does not have was reported and a tagged commit was not. With only `known-vulnerable-actions` enabled, no request was sent. Benchmarks were not run: the change is on the online path only, and the benchmarks keep the online rules off.

**Tests.** Equivalence classes for the step check, one case each at minimum:

- Not reported: tag key, branch key, SHA key, sub-action path, owner or repo in another case, transitive-only entries present beside the key.
- Reported: no lockfile, workflow not listed, key missing from the workflow list, key missing from `dependencies`, commit missing or not a full SHA, ref differing only by case, reusable workflow call, `action.yml` step, malformed file, newer version, file over the size limit.
- Fix: covered step produces no edit, uncovered step in an onboarded workflow produces no edit, step in a workflow that is not onboarded produces today's edit.

### 3.2 F2: Node 20 removal

**Upstream.** Node 20 is no longer available on runners, and the opt-out variable no longer works. `HandlerFactory.cs` in `actions/runner` now keeps accepting legacy manifests but runs every JavaScript action on Node 24.

**Seiton today.** `OutdatedActionRunnerRule.DeprecatedRunners` holds node12 and node16. `maxDeprecatedMajorVersion` in `targets.json` still marks the last node16 major. `actions/checkout@v4`, `actions/cache@v4`, `actions/setup-node@v4`, and `actions/upload-artifact@v4` are silent. `local-action-inputs` accepts `node20` and recommends it. The message "too old to run on GitHub Actions" is also no longer accurate for node12 and node16, because the runner runs them on Node 24.

Measured `runs.using` per major:

| Action | Last node16 | Last node20 | First node24 | `targets.json` now |
|---|---:|---:|---:|---:|
| `actions/cache` | 3 | 4 | 5 | 3 |
| `actions/checkout` | 3 | 4 | 5 | 3 |
| `actions/download-artifact` | 3 | 6 | 7 | 3 |
| `actions/setup-dotnet` | 3 | 4 | 5 | 3 |
| `actions/setup-go` | 4 | 5 | 6 | 3 |
| `actions/setup-node` | 3 | 4 | 5 | 3 |
| `actions/stale` | 8 | 9 | 10 | 8 |
| `actions/upload-artifact` | 3 | 5 | 6 | 3 |
| `docker/login-action` | 2 | 3 | 4 | 2 |
| `octokit/request-action` | inside 2 | inside 2 | 3 | 0 |

`actions/setup-go` is wrong today: `v4` is node16 and is not reported. `rhysd/action-setup-vim` changed runtime inside major 1 (`v1.0.0` node12, `v1.5.0` node24), and `octokit/request-action` inside major 2 (`v2.0.0` node12, `v2.4.0` node20). A major-version threshold cannot express the first. For the second, major 2 as a whole can be treated as the node20 generation.

**Change.** Keep one threshold per runtime generation in `targets.json`: the existing one for node12 and node16, and a new one for node20. Reword the message so that it names the runtime and says GitHub runs the action on Node 24. In `local-action-inputs`, report `node20` and recommend only `node24`, `composite`, or `docker`. Severity follows D2 and D3.

**Known limits, not changed here.** A SHA-pinned reference with a version comment is not evaluated (`actions/checkout@<sha> # v3.6.0` is silent today), and `runs.using` in an `action.yml` that is linted directly is not checked (a `node16` manifest gives 0 issues). Both existed before. Record them in the rule documentation.

**Fallout.** 499 references of the node20 generation in 78 tracked test files, 11 of them `.out` snapshots.

**Implemented** (2026-12-06, branch `feature/node20-removal`). What differs from the plan above:

- The new threshold is `maxNode20MajorVersion` in `targets.json`, beside `maxDeprecatedMajorVersion`. Both thresholds must be nonnegative. A positive Node 20 threshold must exceed the older-runtime threshold (`Seiton_Update_spec.md` §4.3.4).
- `runs.using` of each major tag was measured again on 2026-12-06. It matches the table above. `octokit/request-action` `v1.x` is node12, so its `maxDeprecatedMajorVersion` is now 1 (was 0), and major 2 is the node20 generation. `actions/setup-go` `v4` is now an error.
- `outdated-action-runner` has mixed severity. Diagnostics name the retired runtime and describe the Node 24 fallback on GitHub Cloud. Refs without a recognized major use the catalog's `runs.using`.
- The message no longer matches actionlint's "too old to run" text. In the actionlint compatibility fixtures, the 4 exact matches in `outdated_actions` and `outdated_popular_action` became line matches. The compatibility check is informational, so no test fails.
- `local-action-inputs` compares the decoded YAML runtime case-insensitively. Both rules accept `node20` when `network.github.ghes-api-url` is configured. Diagnostics for an older runtime on GHES ask the user to check support for their server version.
- The known limits are recorded in `docs/rules.md`.
- The fallout was smaller than counted: 16 `.seiton.out` snapshots and 1 CLI test (`DryRun_EmitsBlankLineBetweenDiffAndDiagnostics`, now on `checkout@v5`). Most rule tests run one rule, so a node20 reference in them reports nothing.
- Tests: the runtime boundary of every catalog action (each side, plus minor versions, a branch, a SHA, and actions whose runtime changed inside a major), `GetRuntimeSeverity`, the generated thresholds, the merged snapshot, the updater validation, and every `runs.using` class of a local action.
- The README walkthrough (step 2) now shows the warning for `actions/setup-node@v4`. After `--fix --enable-pin-network` pins it to a SHA, the warning is gone, because a SHA pin is not checked (known limit above).
- In the allocation probe in §6, repeated `actions/checkout@v4` warnings added 456 B per lint call. The `actions/checkout@v5` probe showed no allocation change.

### 3.3 F3: Deprecated runner labels

**Upstream.**

| Label | Deprecated from | Ends | Replacement |
|---|---|---|---|
| `ubuntu-22.04` | 2026-09-17 | 2027-04-17 | `ubuntu-24.04`, `ubuntu-26.04` |
| `ubuntu-22.04-arm` | 2026-09-17 | 2027-04-17 | `ubuntu-24.04-arm`, `ubuntu-26.04-arm` |
| `windows-2025-vs2026` | 2026-12-01 | not announced | `windows-2025` |
| `windows-11-vs2026-arm` | 2026-12-01 | not announced | `windows-11-arm` |

**Seiton today.** The scaffolding exists: `deprecated-labels.json`, the merge, and `RunnerLabels.IsDeprecatedHostedLabel`. `Seiton_Update_spec.md` §3.1.3 says it can drive deprecation lint. The list is empty and no rule calls the method, so adding data alone changes nothing.

**Change.** Fill the list, with the replacement and reference URL for each label. `runner-label` reports a warning for a deprecated label at every position where it reports unknown labels, including labels expanded from a matrix. The check compares labels only. It does not read the clock, so results stay deterministic. `known-hosted-labels` does not silence it, which matches `Seiton_Linter_spec.md` §5.8.2.

**Fallout.** 14 tracked test files name these labels, 7 of them `.out` snapshots. `RunnerLabelsGeneratedTests.IsDeprecatedHostedLabel_CurrentSnapshot_DoesNotFlagKnownLabels` asserts the opposite for `ubuntu-22.04` and must be replaced. The `known-hosted-labels` example in `docs/configuration.md` lists `windows-2025-vs2026` and needs another label.

**Implemented** (2026-12-05, `Seiton_Linter_spec.md` §4.4 and §5.8.2, `Seiton_Update_spec.md` §3.1.3). What differs from the plan above:

- The message is `label "ubuntu-22.04" is deprecated. use "ubuntu-24.04" or "ubuntu-26.04" instead. see <URL>`. The URL is the `actions/runner-images` issue (#14254 for Ubuntu 22.04, #15373 for the VS2026 labels). The 2026-09-17 changelog post does not mention the Ubuntu 22.04 deprecation, so it is not the reference.
- An entry of `deprecated-labels.json` changed from a string to an object with `label`, `replacements`, and `referenceUrl`. All three are required and Stage 3 fails without them. `deprecatedFrom` and `retiresOn` stay in the curated file only (D6). The canonical snapshot and `RunnerLabels.TryGetDeprecatedHostedLabel` carry the three required values.
- The check runs only on a label that passed the known-label check. So a label that GitHub retired and the docs dropped is reported once, as unknown, and a stale entry in the curated list has no effect. `known-hosted-labels` cannot silence the warning, because the list is consulted only for unknown labels.
- With `self-hosted` among the labels the rule still returns early, so `[self-hosted, ubuntu-22.04]` is not reported. There the name is a custom label.
- In `runs-on: [ubuntu-latest, '${{ matrix.os }}']` the matrix values are checked only for OS conflicts, as before. The rule does not report unknown labels at that position, so it does not report deprecated labels there.
- The unknown-label message still lists the four deprecated labels among the available hosted labels. They do run, and the plan did not ask for a change.
- No `.out` snapshot changed. The seven snapshots name these labels only inside that available-labels list. No fixture workflow runs on a deprecated label.
- The `known-hosted-labels` examples in `docs/configuration.md` and `Seiton_Linter_spec.md` §5.8 now use `my-org-runner-v2`.
- Tests: 14 rule cases (9 reported, 5 not reported), one test for severity and count, one for `known-hosted-labels`, four for the generated lookup, and 14 for the merge (one accepted shape, one round trip, 11 rejected entries, the committed file). The three rule tests failed before the rule change.
- With F6 and F9 in the same change: `Seiton.Core.Tests` 3087 passed and 1 skipped, `Seiton.Tests` 462, `Seiton.Update.Tests` 276. `verify --dataset all` passes. `Seiton.Playground.Tests` ran only the three classes that need no browser (71 passed). `CoreLintBenchmark` allocated bytes are unchanged in all six cases (§6).

### 3.4 F4: Low-trust triggers

**Upstream.** By default, only `push`, `workflow_dispatch`, `repository_dispatch`, `delete`, `registry_package`, `page_build`, and `schedule` can write caches in the default branch's scope. Other events that resolve to the default branch get read-only access unless an explicit write-capable `cache-mode` overrides it. The dependency caching reference gives `pull_request_target`, `issue_comment`, and `workflow_run` as examples.

**Seiton today.** Only those three examples are built in. A workflow on `issues`, `discussion`, `fork`, `gollum`, and `watch` with `cache-mode: write` and `actions/cache` gives 0 issues.

**Change.** Extend the built-in set to the events whose `GITHUB_REF` is the default branch in the events reference, minus the seven:

`branch_protection_rule`, `check_run`, `check_suite`, `discussion`, `discussion_comment`, `fork`, `gollum`, `image_version`, `issue_comment`, `issues`, `label`, `milestone`, `public`, `pull_request_target`, `status`, `watch`, `workflow_run`.

Not included: `pull_request`, `pull_request_review`, `pull_request_review_comment` (PR cache scope), `create`, `deployment`, `deployment_status`, `merge_group`, `release` (own ref), and `workflow_call` (the caller's ref). `self-hosted-runner-trigger` has its own set and does not change.

**Tests.** One reported case per added event, and one not-reported case for each of the seven and each excluded event. Negative cases must not be fewer than positive cases.

**Implemented** (2026-12-06, `Seiton_Linter_spec.md` §4.4 and §5.8.4, `Seiton_Configuration_spec.md`). What differs from the plan above:

- The built-in set adds six default-branch event families that can result from outside user activity: `discussion`, `discussion_comment`, `fork`, `gollum`, `issues`, and `watch`. With the original three, the set has nine events. The rule matches event names regardless of activity filters. A broader default would also flag events reserved for apps and maintainers, and `untrusted-triggers` only adds events.
- Left out, and documented as events to add through `untrusted-triggers`: `check_run`, `check_suite`, `status` (started by apps and CI integrations) and `branch_protection_rule`, `label`, `milestone`, `public` (started by users with triage, write, or admin permission). `image_version` is also left out; it has its own event kind, so `untrusted-triggers`, which matches webhook events only, cannot add it.
- Two existing tests used `discussion` and `discussion_comment` as triggers that only the configuration adds. They now use `release` and `create`, which stay outside the built-in set. The examples in `docs/configuration.md`, the `seiton init` template, and the skill reference (`src/Seiton/Skills`, and the installed copies under `.claude/` and `.agents/`) changed from `discussion` to `check_suite`, a default-branch event that the built-in set leaves out.
- The built-in list is written in full only in `Seiton_Linter_spec.md` §5.8.4 and `docs/rules.md`. The other documents refer to them.
- Tests: one table of 30 cases (6 reported, 24 not reported). Each version of the table failed before the rule change it tests.

### 3.5 F5: `stacked` activity type

**Upstream.** `actions/languageservices` added `stacked` to `pull_request` and `pull_request_target` on 2026-08-04. The stacked pull requests GA post (2026-10-06) says the `pull_request` webhook includes a `stacked` action. The events reference does not list it.

**Seiton today.** `on.pull_request.types contains unsupported activity type: stacked`, an error. The `webhooks` dataset reads only the events reference and schemastore, and neither lists it.

**Change (D5).** Add a hand-written supplemental file to the `webhooks` dataset, following the supplemental merge pattern in `Seiton_Update_spec.md` §3.1.3, with `stacked` for both events. Add a drift report that compares the canonical snapshot with the `actions/languageservices` schema, so the next addition shows up in the weekly pull request.

**Why not merge the languageservices schema directly.** It is not a clean superset. It also has `image_version` types (`created`, `ready`, `deleted`) while the events reference says activity types do not apply, and it carries the `drives` permission, which is hidden until general availability. A report shows such differences without accepting them.

**Implemented** (2026-12-05, `Seiton_Update_spec.md` §4.3.1). What differs from the plan above:

- The languageservices schema became the third `webhooks` source URL in `manifest.json`, with its own raw and parsed files. The drift report needs the schema in the repository, and the manifest is where every fetched URL is guarded.
- The supplemental merge fails for an event that the official sources do not know and for an event that accepts any type. It extends an event that has no types today.
- The first drift report has three differences, all known: `image_version` types only in languageservices, `project` `updated` only in the snapshot, and the `pull_request_comment` event only in languageservices. `on.image_version.types: [created]` is therefore still an error in Seiton. That is a separate decision and is not part of F5.
- `pull_request` and `pull_request_target` take their types from the SchemaStore fallback, because the Docs table for them is not parseable.
- The refetch also picked up one markup change in the events reference (a `{% raw %}` wrapper). No event or activity type changed.
- Tests: `Seiton.Core.Tests` 3081 passed and 1 skipped, `Seiton.Tests` 462, `Seiton.Update.Tests` 263.
- Benchmarks: allocated bytes equal the §6 baseline in all 12 cases (`ShortRun`). A first run that shared the machine with other commands showed about 140 B more in three `LintEngine.Check` cases. The base commit in a second worktree and a rerun of the branch with no other load both gave the baseline values, so that difference was measurement noise.

### 3.6 F6: `xcode-27` OS family

**Upstream.** `xcode-27` and `xcode-27-xlarge` run macOS 27 on arm64.

**Seiton today.** `[xcode-27, ubuntu-24.04]` gives no conflict, and `shell: cmd` on `xcode-27` gives no warning. With `macos-26` in place of `xcode-27`, both are reported. `RunnerLabelRule.GetOsFamily` and `ShellNameRule.GetOsFamilyFromLabel` know only `ubuntu-`, `windows-`, and `macos-`.

**Change.** Treat the `xcode-` prefix as macOS in both methods.

**Implemented** (2026-12-05, `Seiton_Linter_spec.md` §4.4). No difference from the plan. Tests: four `runner-label` cases (three conflicts, one same-family pair that is not reported) and four `shell-name` cases (`cmd` and `powershell` reported, `bash` not reported, and `cmd` on `macos-26` as the control). All three test tables failed before the change, each at its first `xcode-` case that expects a report.

### 3.7 F7: The weekly workflow does not fetch

**Seiton today.** `.github/workflows/generated-data-update.yaml` runs `sync` and `verify`. `sync` regenerates `.g.cs` from the committed snapshots and never contacts upstream, so the job succeeded every week while the data stayed at 2026-08-07 until 2026-11-28. `validate-popular-actions-targets` passes on a catalog whose majors are old. `validate-popular-actions-versions`, which reports all of F8, is not called.

**Change.** Run `update` in place of `sync` and `verify`, and run `validate-popular-actions-versions` as a step whose result is written to the pull request body and does not block it.

**Change detection must change with it.** A rerun of `update` with no upstream change still modified five files: `manifest.json` (timestamps), the webhook diff report (timestamp), the webhook HTML page, and the hash of that page in two JSON files. `git diff --quiet` would open a pull request every week. Decide "has changes" from `src/Seiton.Core/Generated` and the drift report of §3.5.

**Implemented** (2026-12-05, `Seiton_Update_spec.md` §9.2). What differs from the plan above:

- The result of `validate-popular-actions-versions` also goes to the job summary and a warning annotation. In a week with no pull request, those two are the only places that show it.
- The step passes `github.token` as `GITHUB_TOKEN`. The validator calls the GitHub tags API once per target, and the limit without a token is 60 calls per hour for each runner address.
- Checked locally: a full `update` with no upstream change left `src/Seiton.Core/Generated` and the drift report unchanged, and modified the same five files as above. The step scripts ran under `bash -e -o pipefail` for the up-to-date case and for a simulated stale target (exit code 4). Seiton reports 0 issues for the workflow file.
- Not checked: a run on GitHub. The app token, the push, and `gh pr create --body-file` run only there. Start the workflow once with `workflow_dispatch` after the merge.

### 3.8 F8: Popular actions catalog

**Upstream.** `actions/cache` v6, `actions/setup-dotnet` v6, `actions/setup-go` v7, `actions/setup-node` v7, `actions/stale` v11.

**Seiton today.** The catalog holds the previous majors.

| Reference | Result |
|---|---|
| `steps.<id>.outputs.cache-primary-key` from `actions/setup-node@v7` | Error `expr-undefined-var` (false positive) |
| `steps.<id>.outputs.go-bin-path` from `actions/setup-go@v7` | Error `expr-undefined-var` (false positive) |
| `check-latest`, `skip-lts-prepass` on `actions/setup-dotnet@v6` | Warning `popular-action-inputs` (false positive) |

Differences from the snapshot: `setup-node` adds outputs `cache-primary-key` and `cache-matched-key`; `setup-go` adds outputs `GOARCH`, `GOBIN`, `GOCACHE`, `GOMODCACHE`, `GOOS`, `GOPATH`, `GOROOT`, `GOTOOLDIR`, and `go-bin-path`; `setup-dotnet` adds the two inputs. `cache` and `stale` have no difference in inputs or outputs.

**Change.** Move the five targets to the new majors and refetch. The catalog is per action, not per version, so an output that exists only in the new major is then accepted for older majors too. That is the direction the catalog already takes.

**Implemented** (2026-12-05). What differs from the plan above:

- `manifest.json` had to change with `targets.json`. The fetcher takes each URL from the manifest and rejects a URL whose ref differs from `actionRef` (`Seiton_Update_spec.md` §4.3.4).
- `setup-node` v7 also adds the input `allow-alpha`, which the audit did not list.
- `cache` v6 and `stale` v11 have the same `action.yml` as the previous majors, so only their refs changed.
- The refetch also picked up a new image tag (v1.84.1 to v1.85.0) in `reviewdog/action-actionlint@v1`, a floating ref. Its inputs, outputs, and `runs.using` did not change.
- `maxDeprecatedMajorVersion` did not change. It belongs to F2.
- `validate-popular-actions-versions` reported the same five targets as stale before the change and none after it.
- Tests: two new rule tests failed before the change and pass after it. They accept the new `setup-node`, `setup-go`, and `setup-dotnet` names and still report a misspelled one. One snapshot changed: `examples/main.seiton.out` now lists `allow-alpha` among the `setup-node` inputs. `Seiton.Core.Tests` 3076 passed and 1 skipped, `Seiton.Tests` 462, `Seiton.Update.Tests` 236. `verify --dataset all` passes.
- `CoreLintBenchmark` allocated bytes are unchanged in all six cases (§6).

### 3.9 F9: `fix-mapping` examples

**Upstream.** `actions/runner-images` maps `ubuntu-latest` to Ubuntu 26.04 and `macos-latest` to macOS 26. `windows-latest` stays on Windows Server 2025.

**Change.** Update `ubuntu-latest: "ubuntu-24.04"` to `ubuntu-26.04` and `macos-latest: "macos-15"` to `macos-26` in the mapping examples:

- `src/Seiton.Core/Linting/LintConfigLibrary.cs` (the `init` template)
- `docs/configuration.md` (two places)
- `src/Seiton/Skills/references/configuration.md` (two places)
- `src/Seiton.Playground/wwwroot/main.js` (two places)
- `.github/docs/Seiton_Configuration_spec.md`
- `.github/seiton.yaml` (this repository's own configuration, as a comment)
- `samples/docs-init/.github/seiton.yaml` and `samples/docs-init-output/seiton.yaml` (`init` output samples)
- `.claude/skills/seiton/references/configuration.md` and `.agents/skills/seiton/references/configuration.md` (installed copies of the skill file above; refresh them from the source)

The follow-up sweep found the last four entries. Tests that use `macos-15` as a mapping value test the mapping, not the current image, and do not change.

Other examples keep `ubuntu-24.04`, which is supported and is the convention in `docs_authoring_guidelines.md` §2.3.

**Implemented** (2026-12-05). What differs from the plan above:

- `README.md` had the same `ubuntu-latest: "ubuntu-24.04"` example and was not in the list. It changed too, so 11 files changed.
- The two installed skill copies were edited in place with the same replacement as the source file. They were not refreshed with `seiton install`.
- `README.md` links `samples/readme/.github/seiton.yaml` for that example. The file does not exist. The link was left as it is.

### 3.10 F10: `cache-mode` across reusable workflows

**Upstream.** An explicit `cache-mode` on the calling job, or inherited from the caller workflow, limits what the called workflow may request. A request beyond it is a validation error and the run does not start.

| Caller allows | Called workflow may declare |
|---|---|
| no explicit value | any |
| `write` | any |
| `read` | `read`, `none` |
| `write-only` | `write-only`, `none` |
| `none` | `none` |

**Change.** `reusable-workflow` reports an error at the caller's `uses` when a local called workflow (`./` or `$/`) declares a workflow-level or job-level value outside the allowed set. The documents do not say whether a workflow-level value that every job overrides still counts as a request. Report only values that take effect, in the same way as `cache-poisoning-trigger`.

**Tests.** The full 5 × 5 table (caller value including absent × called value including absent), workflow-level inheritance on the caller side, job override on the called side, and a called workflow that cannot be resolved (not reported).

**Implemented** (2026-12-06, `Seiton_Linter_spec.md` §4.4, `docs/rules.md`). What differs from the plan above:

- One error per call. When several values in the called workflow are outside the cap, the message names the first: the workflow-level value, then jobs in file order.
- The message names the caller's value, the allowed values, and where the called workflow asks for more, for example `jobs.'call' calls local reusable workflow './.github/workflows/reusable.yml' with cache-mode 'read', which allows only 'read' or 'none', but jobs.'build' in the called workflow requests 'write'; the run will not start`.
- A job-level value in the called workflow counts even when that job itself calls another reusable workflow. The documents do not separate a job's own request from a cap it passes on.
- Invalid values on either side are not reported here, because they have no allowed set. Remote calls are not checked, because the called file is not read.
- Tests: the 5 × 5 table (7 reported, 18 not reported), caller inheritance (3 cases), called job override (4 cases), one test for the location and the count, one for `$/`, and one for the cases that must not be reported (an unresolvable file, a remote call, an invalid caller value, an invalid called value). Five of the six tests failed before the rule change. The sixth, the not-reported cases, passed before and after.

### 3.11 F11: `pull_request_target` default policy

**Change.** In `docs/rules.md`, `dangerous-triggers` states that GitHub blocks `pull_request_target` by default in public repositories from 2026-12-02 unless an Actions event policy allows it, that private and internal repositories and GitHub Enterprise Server are not affected, and links the announcement. The diagnostic does not change, because Seiton cannot see repository visibility or policy.

**Implemented** (2026-12-07, `docs/rules.md` only). What differs from the plan above:

- The section also links the "Securely using `pull_request_target`" reference, which describes the default policy.
- The remediation list has one more item: a public repository that must keep `pull_request_target` allows it with an Actions event policy that targets the workflow file.

### 3.12 F12: `timeout-minutes` in composite steps

**Upstream.** The action manifest schema in `actions/runner` and schemastore's `github-action.json` both omit it. The metadata syntax reference does not list it.

**Change.** Remove it from the composite key set (`StepParseContext.cs`), so it is reported as an unexpected key like `background` and `parallel`. No tracked composite fixture uses it. Verify once on GitHub before merging (D10).

**Verified on GitHub** (2026-12-07, §6). The runner fails the step that uses the action when it loads `action.yml`: `(Line: 7, Col: 7): Unexpected value 'timeout-minutes'`, then `Failed to load .../action.yml`. The composite step never starts. D10 holds, so the change above can start. The runner reports it at run time, so the error appears only in a job that uses the action.

**Implemented** (2026-12-07, `StepParseContext.cs`, `WorkflowParser.Steps.cs`). What differs from the plan above:

- The key set was one list shared by composite steps and `parallel` children. It is now two lists. `parallel` children keep `timeout-minutes`, because they are background steps of a workflow job, and nothing says that those reject the key.
- A composite step with `timeout-minutes` gets `has unexpected key "timeout-minutes" for step in composite action`. The expected keys in both context and form diagnostics exclude `timeout-minutes`. The parser skips the timeout value, and the step has no timeout in the AST.
- At `2f07dc38`, tests covered two rejected cases (a `run` step with a number and a `uses` step with an expression) and one accepted case (a parallel child). An existing test checked that the parallel child key list still offers `timeout-minutes`. `Seiton.Core.Tests` reported 3116 passed and 1 skipped, `Seiton.Tests` 462 passed, and `Seiton.Update.Tests` 286 passed.
- `Seiton_Parser_spec.md` §3.12 and `Seiton_Parser_csharp_spec.md` describe the context rule.

### 3.13 F13: Documented limits

| Limit | Source | Plan |
|---|---|---|
| Workflow file 500 KB | Actions limits | Report above 512,000 bytes. A 526,634-byte file gives 0 issues today. The exact byte value is not documented, so use the larger reading. |
| `run` 21,000 characters | Workflow syntax | Report an error when a `run` expression exceeds 21,000 UTF-16 code units. On GitHub (§6) a 22,466-byte script without an expression ran. The same script with one `${{ github.sha }}` made the whole workflow file invalid: `(Line: 11, Col: 14): Exceeded max expression length 21000`, and no job started. So the limit is GitHub's expression length: a value with `${{` becomes one expression. The exact boundary is the length of the expression that GitHub builds from the value, which was not measured. Only `run` was tested. Other keys whose values can contain an expression are not in this item. |
| Step `timeout-minutes` integer, at most 360 | Workflow syntax | Warn for a fraction and for a value above 360. The docs say "Fractional values are not supported. `timeout-minutes` must be a positive integer." and "Maximum: 360". On GitHub (§6) both ran without an error or an annotation. `1.5` was truncated: the step stopped with "has timed out after 1 minutes" 72 seconds after it started, which is 60 seconds plus the time to stop the process. For `400` the cap at run time was not measured. |

**Implemented** (2026-12-07, `WorkflowParser.cs`, `WorkflowParser.Steps.cs`, `Seiton_Parser_spec.md` §3.2 and §3.12). All three are parser diagnostics (`syntax-check`). Behavior and verification:

- File size: an error at line 1, column 1, for workflow files only. The limits page says the limit is for files in `.github/workflows` ("A workflow file larger than 500 KB will not start runs."), so `action.yml` is not checked.
- `run`: an error at the key when the parsed expression exceeds 21,000 UTF-16 code units. A single expression is measured after trimming its body. An interpolated script is measured as the generated `format()` expression, including escaped quotes and braces. The YAML reader gives no position for the block indicator.
- Composite steps use the same check. By default the runner at v2.338.2 [reads the action manifest with its legacy reader](https://github.com/actions/runner/blob/v2.338.2/src/Runner.Worker/ActionManifestManagerWrapper.cs#L375-L386), which [builds the `format()` expression](https://github.com/actions/runner/blob/v2.338.2/src/Sdk/DTObjectTemplating/ObjectTemplating/TemplateReader.cs#L595-L619) without checking its length. The [expression parser rejects it](https://github.com/actions/runner/blob/v2.338.2/src/Sdk/DTExpressions2/Expressions2/ExpressionParser.cs#L443-L445) when the step is evaluated, so the action loads and that step fails. The [newer reader](https://github.com/actions/runner/blob/v2.338.2/src/Sdk/WorkflowParser/ObjectTemplating/TemplateReader.cs#L597-L627) checks the length while it loads, but it runs only when the runner compares the two readers, and the runner then still uses the legacy result. The GitHub run in §6 used a workflow step.
- Step `timeout-minutes`: a warning for a literal with a fraction and for a literal above 360, at the key. An expression gets no warning. A value of 0 or less keeps its error and gets no warning. `parallel` children are checked too. Job `timeout-minutes` is not checked: the docs give no maximum for it, and the job limit is 6 hours on GitHub-hosted runners and 5 days on self-hosted runners.
- actionlint accepts `timeout-minutes: 3.5` (its `invalid_float_at_timeout_minutes` fixture marks it "ok 1"). Seiton now warns there, which is an intentional divergence, and that snapshot gained one line. Regenerating the snapshots also refreshed `mapping_summary.csv` for the `if-cond` message changed in `1bc06583`.
- Tests in `ParserTests.DocumentedLimits.cs` cover workflow file size, generated expression length, and step timeouts. The expression cases include both sides of the exact limit, composite steps, and physical CRLF versus quoted escapes. `Parse_TimeoutMinutesQuotedString_MultiStep_ReportsError` counts errors only because its unquoted `3.5` gets a warning.
- At `043a3f76`: `Seiton.Core.Tests` 3179 passed and 1 skipped, `Seiton.Tests` 462, `Seiton.Update.Tests` 286, `Seiton.Playground.Tests` 192 passed and 1 skipped. With the composite follow-up: `Seiton.Core.Tests` 3180 passed and 1 skipped, `Seiton.Tests` 462.

### 3.14 F14: Short lists and old examples

| Part | Change |
|---|---|
| a. `archived-uses` | The built-in list has four `actions-rs/*` entries. Add repositories verified as archived: `actions/create-release`, `actions/upload-release-asset`, `actions/setup-ruby`, `actions/setup-elixir`, `actions/setup-haskell`, `azure/container-scan`, `azure/webapps-container-deploy`, `google-github-actions/release-please-action`, `8398a7/action-slack`, `technote-space/get-diff-action`, `repo-sync/pull-request`. D12 later limited the additions to the five `actions/*` repositories. |
| b. Examples | Replace node20-generation references in `docs/rules.md` (`actions/cache@v4` and others), except where the version is the subject. |
| c. `create-github-app-token` | `app-id` is deprecated in favor of `client-id`. Update the `github-app-token-inputs` example. The repository's own `generated-data-update.yaml` also uses `app-id`; changing it needs a new secret, so it is left to the owner. |
| d. Projects (classic) | The docs list neither the `project`, `project_card`, `project_column` events nor the `repository-projects` scope. Both are accepted silently. See D9. |

**Implemented** (2026-12-07, `docs/rules.md`). What differs from the plan above:

- a. Only the five `actions/*` repositories were added (D12). The other six are not in the GitHub-owned `actions` organization, so they were dropped. All 11 were checked again through the GitHub API on 2026-12-07, and all are archived. Of the 16 archived public repositories in the `actions` organization, only these five have an `action.yml` at the root. `docs/rules.md` now lists the built-in repositories and the criterion, because the rule reports nothing else. It points to `forbidden-uses` `deny` for other archived repositories.
- b. Replaced: `actions/checkout@v4` with `@v7` in `env-var` (3 places), and `actions/cache@v4` with `@v6` in `cache-poisoning-trigger` (3) and `escaped-uses` (2). Kept, because the version is the subject: `upload-artifact@v4.4+` in `artipacked` and `checkout@v4` in `outdated-action-runner`. `README.md`, `docs/configuration.md`, `docs/index.md`, and `docs/usage.md` also name node20-generation majors (8 places). The plan names only `docs/rules.md`, so they are unchanged.
- c. The remediation example uses `client-id: ${{ vars.APP_CLIENT_ID }}` and `@v3`. In v3.4.0 (the latest release, 2026-11-18) `action.yml` marks `app-id` with "Use 'client-id' instead." The trigger examples moved from `@v2` to `@v3` too. The repository's own workflows still use `app-id`.
- d. `repository-projects` is now a retired scope with a deprecation note in `GitHubPermissionsFetcher.DeprecatedScopes`, so `deprecated-permissions` reports it. The note says that the scope covers only Projects (classic), as the `actions/languageservices` schema describes it ("Classic projects within a repository."), and links the 2024-05-23 sunset notice. `permissions` still accepts the scope with `read`, `write`, and `none`. The events are left as D9 says. No `.out` snapshot changed: no fixture workflow declares the scope, and the snapshots name it only in the list of known scopes.
- Tests: 5 reported cases for the built-in list and 5 boundary cases (1 reported, 4 not reported, one of them an archived repository outside the `actions` organization) for `archived-uses`, 3 cases (2 reported, 1 not reported) for `deprecated-permissions`, and one merge test for the note. All four test methods failed before the change.
- With F11: `Seiton.Core.Tests` 3113 passed and 1 skipped, `Seiton.Tests` 462, `Seiton.Update.Tests` 286. `verify --dataset all` passes. `Seiton.Playground.Tests` was not run.

### 3.15 F15: Trailing newlines in `if:` and `runs-on:`

**Upstream.** The Changelog post of 2026-01-29 says under "Better `if:` condition handling" that trailing newlines are trimmed automatically. `actions/languageservices#295` (merged 2026-01-12) names the fields that the server trims: `if:`, `name:`, `runs-on:`, and others. The rollout was in progress at that time. The same pull request adds an editor warning only for fields that are not trimmed: `env`, `with`, reusable workflow inputs and secrets, job outputs, `matrix`, and `concurrency`. The documentation does not describe the trim, and nothing was run on GitHub.

**Seiton today** (reproduced with a CLI built from branch `lock`):

| Input | Result |
|---|---|
| `if: \|` or `if: >`, and `${{ github.event_name == 'push' }}` on the next line | `if-cond`: "is always evaluated to true because extra characters are around ${{ }}". `unsound-condition`: "trailing newline makes it always truthy" |
| `if: \|+` with the same expression | The same two warnings |
| `if: \|-` with the same expression | Not reported |
| `runs-on: \|`, and `ubuntu-24.04` on the next line | `runner-label`: `label "ubuntu-24.04 " is unknown` |
| `name: \|` or `name: >` | Not reported |

**Effect.** If the trim is live, the warnings in rows 1, 2, and 4 are false positives. The fix that `unsound-condition` offers is then unnecessary, but it does no harm.

**Verified on GitHub** (2026-12-07, §6). Both conditions below hold. With `${{ false }}` and a trailing newline, jobs whose `if:` is `|`, `>`, or `|+` were skipped, and so were steps with the same three styles. Jobs with `runs-on: |` and `runs-on: >` and `ubuntu-24.04` started on the `ubuntu-24.04` image. GitHub added no annotation. In `action.yml`, composite steps with `if: |` and `if: >` and `${{ false }}` ran, so the runner does not trim, and the warnings there are correct.

**Change (D11).** First run one workflow on GitHub. A job with `if: |` and `${{ false }}` must be skipped, and a job with `runs-on: |` and `ubuntu-24.04` must start. If both hold, then in workflow files:

- `if-cond` and `unsound-condition` do not report a value whose only extra characters are trailing newlines.
- Every rule that reads `runs-on` labels compares a label without its trailing newlines.

These stay reported: text before `${{`, text after `}}` that is not a newline, and two `${{ }}` blocks. The Changelog post says GitHub annotates such conditions at run time. Action metadata keeps today's behavior. The sources describe how the server handles workflow files, the runner evaluates composite steps, and no source says that the runner trims. The run on GitHub confirmed that the runner does not trim.

**Tests.** Cases for `|`, `>`, `|+`, `|-`, and a plain scalar, each in a job `if:`, a step `if:`, `runs-on`, and the `if:` of a composite step in `action.yml`. Not reported after the change: trailing newlines only, in workflow files. Still reported: leading text, trailing text that is not a newline, two `${{ }}` blocks, and every `action.yml` case that is reported today. `unsound-condition` produces no fix where it no longer reports.

**Implemented** (2026-12-07, `TrailingLineBreaks.cs`, `Seiton_Linter_spec.md` §4.4 and §4.5.6, `docs/rules.md`). What differs from the plan above:

- `unsound-condition` applies to action metadata only. In a workflow file, the only extra characters that it reported are trailing line breaks, which GitHub removes. `seiton rules` shows its scope as `action`.
- `if-cond` removes trailing line breaks before checking a workflow condition. A workflow `if: |` with `${{ false }}` is reported as always false.
- The indentation of the empty lines of `|+` is removed with the line breaks. A space or tab after the last text stays, because GitHub keeps it.
- Labels: `runner-label`, `runner-no-latest`, and `self-hosted-runner-trigger` remove the line breaks of each static label, in the scalar form and in each sequence item. GitHub was run with the scalar form only. Labels from a matrix are not changed: the upstream pull request warns on `matrix` values and does not trim them. `shell-name` matches labels by prefix, so it needed no change.
- The `runner-no-latest` fix replaces only the label, so the line break before the next key stays.
- At `8203fed4`, 16 cases in `RuleInterfaceTests.TrailingLineBreaks.cs` and one fix test in `RunnerNoLatestFixMappingTests` failed before the change. The step `disable-next-line` test needed a key after `if:` because the original scalar ended the file without a line break and its expression produced no diagnostic.
- At `8203fed4`, the `if_cond_always_true` snapshot stopped reporting line 19, an intentional divergence from actionlint. The `if_cond_edge_cases_trailing_leading_chars` snapshot began reporting line 8 as a constant expression.
- Not changed, found on the way: `if-cond` moves the location to the block indicator only when the value ends with a line break. A block scalar without one (`|-`, or a scalar at the end of the file) is reported at the content line. A header comment can also leave the diagnostic on the content line. In either case, a `disable-next-line` comment above `if:` does not suppress it. This was the same before the change.
- Found in the review of `5a33fe0b`, not fixed: a trailing line of spaces that is indented deeper than the block scalar is removed in workflow files, although YAML keeps it as text. `if-cond` and the label rules miss it. The review fixed only the `unsound-condition` fix in action metadata. The input is rare, so it is recorded as Still open in `Seiton_Linter_spec.md` §4.5.6.
- At `8203fed4`, `Seiton.Core.Tests` reported 3144 passed and 1 skipped, `Seiton.Tests` 462 passed, `Seiton.Update.Tests` 286 passed, and `Seiton.Playground.Tests` 192 passed and 1 skipped.

### 3.16 F16: Advisory source for `known-vulnerable-actions`

**Seiton today.** `known-vulnerable-actions` is an online rule, but Seiton has no advisory source. `OnlineAuditEngine` accepts an `IAdvisoryProvider`, and the CLI passes none, so the rule never reports. F1 did not change this. `docs/rules.md` says that the rule is not active yet.

**Candidate source.** The GitHub Advisory Database has an `actions` ecosystem. The REST endpoint `GET /advisories?ecosystem=actions&affects=<owner>/<repo>@<version>` lists the reviewed advisories for one action version. Not checked yet: how this endpoint matches versions, its rate limit without a token, and whether GitHub Enterprise Server has it.

**Questions before the design:**

- Which version is queried for a SHA pin or a locked commit? The resolver already reads the tags of a repository, so the tag of the commit is a candidate.
- Does the rule report when no tag matches the commit?
- What are the severity and the message? Do they depend on the advisory severity?

**Change.** Not designed. The rule stays inactive until a source exists. Activating it adds reports for users who enabled it, so this is not a relaxation.

## 4. Order

Each row is one pull request. Every step is independent of the others except where noted.

| Step | Content | Why here |
|---|---|---|
| 0 | Baselines (§6) | Needed before any code change |
| 1 | F8 | Data only, removes false-positive errors |
| 2 | F5, F7 | Removes a false-positive error and makes later drift visible |
| 3 | F1, offline rules (done) | Stops the fix from breaking locked workflows |
| 4 | F2 | After step 1, which changes the same `targets.json` entries |
| 5 | F3, F6, F9 | All runner labels |
| 6 | F4, F10 | All cache access |
| 7 | F11, F12, F13, F14 | Documentation and low priority. The run on GitHub (§6) settled the F13 parts that needed it. |
| 8 | F1, online rules (implemented, not merged) | Needs step 3 |
| 9 | F15 | D11 is decided and the run on GitHub is done (§3.15). Changes `runner-label`, which step 5 also changes |
| 10 | F16 | Needs step 8, which wires the online rules into the CLI |

## 5. Decisions

| ID | Question | Recommendation | Owner decision needed |
|---|---|---|---|
| D1 | May `unpinned-uses` accept a step covered by the lockfile? This relaxes a rule. | Yes, only for steps of onboarded workflows, under the conditions in §3.1. | **Decided 2026-12-01: yes** |
| D2 | Severity for node20 actions? | Warning. GitHub runs them on Node 24, so an error would overstate it and would newly fail every workflow on `checkout@v4`. Keep node12 and node16 as errors with a corrected message. | **Decided 2026-12-06: warning** |
| D3 | Severity for a local action with `runs.using: node20`? | Warning, the same as D2. | **Decided 2026-12-06: warning** |
| D4 | Follow GitHub's read-only defaults in full, or limit the built-in triggers to events an outsider can cause? | The built-in set covers nine event families that can result from outside activity. The rule matches event names regardless of activity filters. See §3.4. | No |
| D5 | How to accept `stacked`: curated supplemental entry plus drift report, or merge the languageservices schema? | Curated entry plus drift report (§3.5). This replaces the audit's first proposal to add the schema as a third merged source. | **Decided 2026-12-05: curated entry plus drift report** |
| D6 | Does the deprecated-label record carry dates? | Carry the replacement and URL for the message. Keep dates as data for maintainers, not for logic. | No |
| D7 | Should a stale popular-actions major fail the weekly job? | No. Report it in the pull request body. | No |
| D8 | Byte threshold for the file size check? | 512,000 (§3.13). | No |
| D9 | Report Projects (classic) events and `repository-projects`? | Report the scope through `deprecated-permissions`. Leave the events, because the languageservices schema still accepts them and GitHub Enterprise Server was not checked. | No |
| D10 | Reject `timeout-minutes` in composite steps? | Yes. The run on GitHub (§6) confirmed the error. | No |
| D11 | May `if-cond`, `unsound-condition`, and `runner-label` stop reporting trailing newlines in workflow files? This relaxes three rules. | Yes. The run on GitHub (§6) confirmed the trim in workflow files, and that the runner does not trim in `action.yml` (§3.15). Keep the `action.yml` behavior. | **Decided 2026-12-07: yes** |
| D12 | Which repositories go into the `archived-uses` built-in list? | Archived repositories in the GitHub-owned `actions` organization that have an `action.yml` at the root. Keep the four `actions-rs/*` entries, because removing them relaxes released behavior. Other archived repositories go to `forbidden-uses` `deny`. | **Decided 2026-12-07: `actions` organization only, keep `actions-rs`** |
| D13 | Which online rules read the locked commit of a covered step? | `impostor-commit` and `stale-action-refs` read it, because GitHub runs it. `ref-confusion` keeps the ref as written, because the ref decides what the next lock records. Nothing is relaxed, so this needs no owner decision. A locked branch ref such as `@main` now gets a `stale-action-refs` warning. | No |
| D14 | When may `impostor-commit` report? | Only when a lookup shows that no branch or tag contains the commit: GitHub's web endpoint `branch_commits` (github.com only, no token), as zizmor and clank use it. The head of a branch, a tag, or the default-branch history proves the commit reachable. Anything else is unknown and not reported. The tag list stops at 10 pages of 100, and `stale-action-refs` does not report past an incomplete list. | No |

## 6. Verification

**Step 0 baseline.** Record on `24f5984` before the first change:

- `dotnet test` result: `Seiton.Core.Tests` 2307, `Seiton.Tests` 443, `Seiton.Update.Tests` 236, all passed (Debug, `--no-build`, in a separate clone). `Seiton.Playground.Tests` did not finish during the audit, so its baseline is not recorded.
- `CoreParsingBenchmark` and `CoreLintBenchmark`: allocated bytes and mean. Not recorded on `24f5984`.

**Baseline on `da46698`** (`main`, 2026-12-05, recorded before F8):

- `dotnet test`: `Seiton.Core.Tests` 3074 passed and 1 skipped, `Seiton.Tests` 462 passed, `Seiton.Update.Tests` 236 passed. `Seiton.Playground.Tests` was not run.
- Benchmarks: see the table below.

**Benchmark baseline on `ea400f48`** (`main` with F8, 2026-12-05). Both commits were measured back to back with the default BenchmarkDotNet job (`CI=1`) and no other load: `da46698` (before F8) in a second worktree, then `ea400f48`. Compare later steps with the `ea400f48` columns.

| Benchmark | Case | Allocated (both commits) | Mean `da46698` | Mean `ea400f48` |
|---|---|---:|---:|---:|
| `LintEngine.Check` | Small, fix off | 3.74 KB | 48.47 μs | 52.23 μs † |
| `LintEngine.Check` | Small, fix on | 5.13 KB | 51.36 μs | 47.25 μs |
| `LintEngine.Check` | Medium, fix off | 10.81 KB | 457.10 μs † | 555.74 μs † |
| `LintEngine.Check` | Medium, fix on | 23.05 KB | 417.26 μs † | 472.41 μs † |
| `LintEngine.Check` | Large, fix off | 34.02 KB | 1,737.63 μs | 1,715.03 μs |
| `LintEngine.Check` | Large, fix on | 83.55 KB | 1,869.59 μs | 1,690.40 μs |
| `WorkflowParser.Parse` | Small | 248 B | 29.03 μs | 30.58 μs † |
| `WorkflowParser.Parse` | Medium | 848 B | 242.01 μs † | 231.10 μs † |
| `WorkflowParser.Parse` | Large | 2608 B | 1,051.20 μs | 1,176.05 μs † |
| `ExpressionExtractor.ExtractParseAndValidate` | Small | 2992 B | 3.92 μs | 5.51 μs † |
| `ExpressionExtractor.ExtractParseAndValidate` | Medium | 31376 B | 45.52 μs | 43.94 μs |
| `ExpressionExtractor.ExtractParseAndValidate` | Large | 146472 B | 251.24 μs † | 222.25 μs |

† The standard deviation of that run is more than 5% of the mean, so the value is not a reliable mean baseline. `LintEngine.Check` Medium had about 20% in both runs. Measure the base commit again, back to back, before a mean in such a row is compared.

Allocated bytes are equal in both commits in all 12 cases. In the four rows where both runs are stable, the mean with F8 is 1.3% to 9.6% lower, so F8 shows no regression.

**Step 5 (F3, F6, F9) against `a3f1acf2`** (2026-12-05). `a3f1acf2` is `ea400f48` plus F5 and F7 (#238). The measured checkout was the commit before the squash merge, which has the same tree. It was measured in a second worktree, back to back with the branch, with the default job: two runs of the base and three of the branch.

| `LintEngine.Check` case | Allocated (base and branch) | Mean base | Mean branch | Difference |
|---|---:|---:|---:|---:|
| Small, fix off | 3.74 KB | 45.59, 45.85 μs | 46.42, 44.90 μs | −2.1% to +1.8% |
| Small, fix on | 5.13 KB | 46.92, 46.82 μs | 46.55 μs | −0.8% to −0.6% |
| Medium, fix off | 10.81 KB | 362.49, 350.99 μs | 366.76 μs | +1.2% to +4.5% |
| Medium, fix on | 23.05 KB | 378.65, 371.83 μs | no stable run | not determined |
| Large, fix off | 34.02 KB | 1,672.55, 1,722.13 μs | 1,671.69, 1,661.50 μs | −3.5% to −0.1% |
| Large, fix on | 83.55 KB | 1,748.39, 1,703.38 μs | 1,703.74, 1,711.60 μs | −2.6% to +0.5% |

Only runs with a standard deviation of 5% or less are listed. Allocated bytes are equal in all six cases, which is the criterion. The mean is within +10% in five cases. `Medium, fix on` gave no stable run on the branch in three tries (standard deviation 22% to 25%, medians 471.53, 416.61, and 376.17 μs), so its mean is not verified. This row was unstable on `da46698` and `ea400f48` too. A `ShortRun` of the branch gave 380.01 μs for it with 0.6% deviation. The benchmark workflows contain no deprecated label and no `xcode-` label, so the added work on this path is one failed lookup per known label, and it is the same with fix on and off.

**Step 4 (F2) against `2be67653`** (2026-12-06). `2be67653` is `a3f1acf2` plus F3, F6, and F9. It was measured in a second worktree, back to back with the branch, with the default job. The workflows of `CoreLintBenchmark` use `actions/checkout@v4`, so the branch measurements include 1 (Small), 24 (Medium), and 120 (Large) new Node 20 warnings.

| `LintEngine.Check` case | Allocated base | Allocated branch | Mean base | Mean branch | Difference |
|---|---:|---:|---:|---:|---:|
| Small, fix off | 3.74 KB | 4.19 KB | 43.19 μs | 44.35 μs | +2.7% |
| Small, fix on | 5.13 KB | 5.57 KB | 45.30 μs | 45.53 μs | +0.5% |
| Medium, fix off | 10.81 KB | 21.5 KB | 355.16 μs | 359.60 μs | +1.3% |
| Medium, fix on | 23.05 KB | 33.73 KB | 360.07 μs | 371.39 μs | +3.1% |
| Large, fix off | 34.02 KB | 87.45 KB | 1,615.60 μs | 1,673.70 μs | +3.6% |
| Large, fix on | 83.55 KB | 136.98 KB | 1,680.16 μs | 1,728.00 μs | +2.8% |

The standard deviation is 1% or less in all 12 runs. An earlier base run had about 11% and is not listed. The allocated bytes of the base are equal to the `ea400f48` baseline. The added bytes are 456 B per new warning in every case, so all of the increase comes from the new diagnostics. The clean path was checked with a separate measurement (`GC.GetAllocatedBytesForCurrentThread`, 500 calls of `LintEngine.Check` after 200 warm-up calls) of the same workflows with `actions/checkout@v5`, which is node24: base and branch allocate the same bytes in all six cases, and the diagnostic count is the same. The mean is within +10% in all six cases, including the work for the new warnings.

**Step 4 (F2), message reuse** (2026-12-06). The first implementation (`189e45c7`) built a message for every warning. The rule now reuses the last message when the next diagnostic refers to the same action ref. The benchmarks repeat `actions/checkout@v4` and measured an additional 456 B per lint call. The default job ran the branch first and `2be67653` second, in separate worktrees.

| `LintEngine.Check` case | Allocated base | Allocated branch | Mean branch | Mean base | Difference |
|---|---:|---:|---:|---:|---:|
| Small, fix off | 3.74 KB | 4.19 KB | 86.66 μs | 87.37 μs | -0.8% |
| Small, fix on | 5.13 KB | 5.57 KB | 88.78 μs | 85.36 μs | +4.0% |
| Medium, fix off | 10.81 KB | 11.26 KB | 587.19 μs | 557.38 μs | +5.3% |
| Medium, fix on | 23.05 KB | 23.49 KB | 601.63 μs | 572.41 μs | +5.1% |
| Large, fix off | 34.02 KB | 34.46 KB | 2,492.69 μs | 2,672.78 μs | -6.7% |
| Large, fix on | 83.55 KB | 83.99 KB | 2,614.70 μs | 2,570.16 μs | +1.7% |

CPU usage from other applications was reported at about 37%. The standard deviations were 7% to 15%. The six means in this pair are within +10%, while an earlier pair with the base first measured +75% and +85% for Small. The cause of that difference is undetermined. The separate allocation probe found equal bytes for `actions/checkout@v5` and 456 B more per call on the branch for `actions/checkout@v4` in all six cases.

**Step 6 (F4, F10) against `850c4909`** (2026-12-06). `850c4909` is `2be67653` plus F2 (#239). It was measured in a second worktree with the default job, in two pairs: base first, then branch first.

| `LintEngine.Check` case | Allocated (base and branch) | Base, branch (pair 1) | Branch, base (pair 2) | Difference (pair 1, pair 2) |
|---|---:|---:|---:|---:|
| Small, fix off | 4.19 KB | 84.71, 87.59 μs | 77.60, 83.90 μs | +3.4%, −7.5% |
| Small, fix on | 5.57 KB | 92.18, 90.55 μs | 87.96, 85.20 μs | −1.8%, +3.2% |
| Medium, fix off | 11.26 KB | 619.93, 619.13 μs | 591.19, 604.28 μs | −0.1%, −2.2% |
| Medium, fix on | 23.49 KB | 669.76, 660.55 μs | 649.40, 642.87 μs | −1.4%, +1.0% |
| Large, fix off | 34.46 KB | 2,991.66, 3,228.97 μs | 2,932.75, 3,046.53 μs | +7.9%, −3.7% |
| Large, fix on | 83.99 KB | 2,830.73, 3,331.80 μs | 2,812.36, 3,079.45 μs | +17.7%, −8.7% |

Allocated bytes are equal in all 24 runs, which is the criterion. The means are about 1.7 times the stable runs of step 5, so the machine was loaded, and standard deviations were up to 10%. `Large, fix on` was +17.7% in the first pair, but the base run of that pair had a 9.3% standard deviation, and the branch was 8.7% faster in the second pair. All six means of the second pair are within +3.2%. The changed paths do little in this benchmark: the workflows are triggered by `push` and `workflow_dispatch` and have no reusable workflow call, so the added work is one comparison per event and one field store per workflow.

The pairs above were measured with the first, 17-event F4 set. The narrowed nine-event set only removes event comparisons. One branch-only run after narrowing gave the same allocated bytes in all six cases. Its means were not compared, because they were not measured back to back with the base.

With F4 (nine events) and F10: `Seiton.Core.Tests` 3106 passed and 1 skipped, `Seiton.Tests` 462, `Seiton.Update.Tests` 285, `Seiton.Playground.Tests` 192 passed and 1 skipped. No data changed, so `verify --dataset all` was not run.

**Step 7 (F11, F14) against `8a2ae4bb`** (2026-12-07). `8a2ae4bb` is `main` with F4 and F10 (#240). It was measured in a second worktree with the default job, in two pairs: base first, then branch first.

| `LintEngine.Check` case | Allocated (base and branch) | Base, branch (pair 1) | Branch, base (pair 2) | Difference of stable runs |
|---|---:|---:|---:|---:|
| Small, fix off | 4.19 KB | 44.76, 44.62 μs | 44.29, 44.75 μs | −0.3%, −1.0% |
| Small, fix on | 5.57 KB | 76.32 †, 46.44 μs | 82.13 †, 46.82 μs | −0.8% (branch of pair 1, base of pair 2) |
| Medium, fix off | 11.26 KB | 482.00 †, 595.16 † μs | 563.98 †, 365.52 μs | not determined |
| Medium, fix on | 23.49 KB | 367.74, 472.35 † μs | 537.18 †, 383.10 μs | not determined |
| Large, fix off | 34.46 KB | 1,794.98 †, 2,622.26 † μs | 1,643.72, 1,730.43 μs | −5.0% |
| Large, fix on | 83.99 KB | 2,303.31 †, 2,676.27 † μs | 1,703.00, 1,769.47 μs | −3.8% |

† The standard deviation of that run is more than 5% of the mean.

Allocated bytes are equal in all 24 runs, which is the criterion. In the four cases that have a stable branch run and a stable base run, the branch is 0.3% to 5.0% faster. The two Medium cases have no stable branch run in either pair (standard deviation 9% to 25%), so their means are not determined. `Medium, fix on` was also unstable in step 5. The added work: `archived-uses` checks the length of 15 entries instead of 4 for each action step, and `deprecated-permissions` does one more span comparison for each declared scope. The benchmark workflows name no archived repository and no retired scope, so no diagnostic is added. After this measurement, D12 cut the list to 9 entries. The step was not measured again: fewer entries make the loop shorter and do not change allocation.

**Step 7 (F12) against `5cf4cd0f`** (2026-12-07). `CoreParsingBenchmark`, default job. The table reports two base/branch pairs with the base worktree on drive C, followed by base, branch, and base with the base worktree on drive D.

| `WorkflowParser.Parse` case | Allocated (base and branch) | Base runs (μs) | Branch runs (μs) |
|---|---:|---|---|
| Small | 248 B | 44.13 †, 41.62 †, 45.26, 32.07 † | 27.79, 27.77, 45.84 |
| Medium | 848 B | 317.25 †, 348.42 †, 322.77 †, 336.50 † | 220.20, 226.39, 357.41 |
| Large | 2,608 B | 1,564.12 †, 1,625.14 †, 1,382.68 †, 1,569.19 † | 990.68, 1,018.48, 1,538.58 † |

† The standard deviation of that run is more than 5% of the mean.

Allocated bytes were equal across the reported cases. Timing was inconclusive. The unchanged Large `ExpressionExtractor` case ranged from 211 to 380 μs. In the same-drive runs, the branch mean was within the two base means for Large and above both base means for Small and Medium. The benchmark workflows set `timeout-minutes` on jobs, so they never reach the changed step parser branch.

**Step 9 (F15) against `2f07dc38`** (2026-12-07). `CoreLintBenchmark`, default job, one pair: base first, in a worktree next to the repository on drive D, then branch.

| `LintEngine.Check` case | Allocated (base and branch) | Base (μs) | Branch (μs) |
|---|---:|---:|---:|
| Small, fix off | 4.19 KB | 78.41 † | 78.07 |
| Small, fix on | 5.57 KB | 89.45 † | 66.06 † |
| Medium, fix off | 11.26 KB | 613.40 † | 530.81 † |
| Medium, fix on | 23.49 KB | 617.09 † | 465.03 † |
| Large, fix off | 34.46 KB | 2,715.55 † | 2,171.64 † |
| Large, fix on | 83.99 KB | 2,860.27 | 2,712.75 † |

† The standard deviation of that run is more than 5% of the mean.

Allocated bytes are equal in all six cases, which is the criterion. The branch mean is at or below the base mean in every case. No case has a stable run on both sides, so the size of the difference is not determined. The affected rules scan the trailing bytes of workflow conditions and static runner labels. A label can be scanned more than once. `unsound-condition` no longer runs on workflow files.

**Step 7 (F13) against `1bc06583`** (2026-12-07). `CoreParsingBenchmark`, default job, base, branch, base. Both worktrees were next to the repository on drive D. The branch worktree held only the F13 changes to `WorkflowParser.cs` and `WorkflowParser.Steps.cs`, because the main checkout had other uncommitted work.

| `WorkflowParser.Parse` case | Allocated (base and branch) | Base runs (μs) | Branch run (μs) |
|---|---:|---|---:|
| Small | 248 B | 47.88, 45.25 † | 46.23 † |
| Medium | 848 B | 338.05 †, 321.35 † | 348.05 † |
| Large | 2,608 B | 1,560.63 †, 1,583.02 † | 1,252.78 † |

† The standard deviation of that run is more than 5% of the mean.

Allocated bytes are equal in all nine runs, which is the criterion. The branch mean is inside the base range for Small, 3.0% and 8.3% above the two base runs for Medium (whose second base run has a 20% standard deviation), and below both for Large. The change adds, for each `run` key, one length comparison of the YAML value; for each literal step `timeout-minutes`, two comparisons; and for each workflow file, one length comparison.

**GitHub run** (2026-12-07). One push ran every check that needed GitHub. The branch `verify/github-behavior-2026-12` (`64b6bb7a`) had no shared history and held only seven workflows and two composite actions, so the repository's own workflows did not run. Each check that could make a whole workflow file invalid was in a file of its own. Runner 2.338.2, image `ubuntu-24.04` 20261129.29.1. The branch was deleted after this record. The runs stay in the repository's Actions history.

| Check | Input | Result | Run |
|---|---|---|---|
| D11, job `if:` | `\|`, `>`, `\|+` with `${{ false }}` | All three jobs skipped | 47706678936 |
| D11, step `if:` | The same three styles, and `\|-` as a control | All four steps skipped | 47706678936 |
| D11, composite step `if:` | `\|` and `>` with `${{ false }}` in `action.yml` | Both steps ran. The runner does not trim | 47706678936 |
| D11, `runs-on` | `\|` and `>` with `ubuntu-24.04` | Both jobs started on `ubuntu-24.04` | 47706678883 |
| D10, composite `timeout-minutes` | `timeout-minutes: 1` on a composite step | `Unexpected value 'timeout-minutes'`, and the action failed to load | 47706679010 |
| F13, `run` without an expression | 22,466-byte script | Ran | 47706678975 |
| F13, `run` with an expression | The same script with `${{ github.sha }}` | Invalid workflow file: `Exceeded max expression length 21000`. No job started | 47706677703 |
| F13, step `timeout-minutes: 1.5` | `sleep 100` | Timed out "after 1 minutes", 72 seconds after the start | 47706678889 |
| F13, step `timeout-minutes: 400` | `echo` | Ran, with no error or annotation | 47706678992 |

The current Seiton (`76a70119`) reports on these files what §3.15 describes for the D11 inputs. It reports nothing for the D10 and F13 inputs.

**Step 8 (F1, online rules) against `1407810c`** (2026-12-07). `CoreLintBenchmark` and `WorkflowLockfileBenchmark`, `ShortRun`. `1407810c` ran in a second worktree, and then the branch state ran in a third worktree. The online rules are off in both benchmarks, so the run measures the offline path that the change touches: `LintConfig.OnlineAudit`, the loop in `FinalizeRuleDiagnostics`, and the lockfile pin that now stores its commit.

| Case | Allocated (base and branch) | Mean base | Mean branch |
|---|---:|---:|---:|
| `LintEngine.Check`, Small, fix off | 4.19 KB | 84.36 μs | 79.30 μs |
| `LintEngine.Check`, Small, fix on | 5.57 KB | 88.79 μs † | 85.05 μs |
| `LintEngine.Check`, Medium, fix off | 11.26 KB | 620.24 μs | 612.01 μs |
| `LintEngine.Check`, Medium, fix on | 23.49 KB | 637.11 μs | 628.57 μs |
| `LintEngine.Check`, Large, fix off | 34.46 KB | 2,867.62 μs | 2,834.77 μs † |
| `LintEngine.Check`, Large, fix on | 83.99 KB | 2,839.44 μs | 2,901.90 μs |
| Workflow files of one repository, relative path | 4.37 KB | 158.6 μs † | 167.0 μs † |
| Workflow files of one repository, full path | 9.63 KB | 250.9 μs † | 164.4 μs † |
| Workflow files of one repository, full path with lockfile | 8.98 KB | 294.1 μs † | 222.1 μs |

† The standard deviation of that run is more than 5% of the mean.

Allocated bytes are equal in all nine cases, which is the criterion. The largest increase in mean is +5.3% (relative path), and both runs of that case are unstable.

**Step 8 against the GitHub API** (2026-12-07, no token, CLI built from the branch state). `impostor-commit`, `ref-confusion`, and `stale-action-refs` were enabled in a copy of `.github/seiton.yaml`.

- On this repository's eight workflows, 13 action references resolved in about 2 seconds with 26 API requests. Nothing was reported, and the exit code was 0.
- On a test workflow with three `actions/checkout` steps:
  - A tagged commit got no report.
  - A commit from the `main` history with no tag got only `stale-action-refs`.
  - A SHA that the repository does not have got `impostor-commit`.

**Per step.** Follow `.claude/skills/test-first-development/SKILL.md`: failing test, implementation, full `dotnet test`, `verify --dataset all` when data changed.

**Performance gate.** Allocated bytes are the criterion: no increase on the clean path. Mean must stay within +10%. The local `ShortRun` varied by up to 40% between identical runs in earlier work, so compare mean only between two worktrees, back to back, with the default job. The paths touched are `unpinned-uses` (only references that are not SHA pins), `runner-label` (one more lookup per label), `cache-poisoning-trigger` (per event), `reusable-workflow` (per local call), and, for F15, `if-cond` and `unsound-condition` (per condition).

**Security rules.** For F1, F4, and F10, negative cases must not be fewer than positive cases.

**Documents to update with each step:**

| Step | Documents |
|---|---|
| F1 | `Seiton_Linter_spec.md` §4.4, §4.5, §5.8.8, §8.4; `Seiton_Linter_csharp_spec.md`; `docs/rules.md`; `docs/usage.md`; `feature_matrix.md`. Online rules: `Seiton_Linter_spec.md` §4.4, §4.5.4, §4.5.7, §5.13; `Seiton_Linter_csharp_spec.md`; `src/Seiton.Core/Linting/Rules/AGENTS.md`; `docs/rules.md`; `docs/configuration.md`; `README.md` |
| F16 | `Seiton_Linter_spec.md` §4.4, §4.5.7; `docs/rules.md` |
| F2 | `Seiton_Linter_spec.md` §4.4 and the severity table; `Seiton_Update_spec.md` §4.3.4, §4.3.5; `docs/rules.md` |
| F3 | `Seiton_Linter_spec.md` §4.4, §5.8.2; `Seiton_Update_spec.md` §3.1.3; `docs/rules.md`; `docs/configuration.md` |
| F4 | `Seiton_Linter_spec.md` §4.4, §5.8.4; `Seiton_Configuration_spec.md`; `docs/rules.md`; `docs/configuration.md` |
| F5, F7 | `Seiton_Update_spec.md` §3.1.3, §4.0, §4.3.1, §6, §9.2 |
| F10 | `Seiton_Linter_spec.md` §4.4; `docs/rules.md` |
| F12, F13 | `Seiton_Parser_spec.md` §3.12 (F13 also §3.2) |
| F6, F8, F9, F11, F14 | The files named in §3 |
| F15 | `Seiton_Linter_spec.md` §4.4, §4.5.6; `docs/rules.md` (`if-cond`, `unsound-condition`, `runner-label`, rule table) |

Update `Seiton_Linter_go_spec.md` and `Seiton_Parser_go_spec.md` where the shared contract changes.

## 7. Not planned

| Item | Reason |
|---|---|
| `permissions: drives` | In the languageservices schema but hidden until general availability, and not in the docs |
| `jobs.<job_id>.cancel-timeout-minutes`, top-level `description` | In the languageservices schema but not documented |
| A rule that recommends `$/` over `./` | GitHub recommends `$/`, but this is a new rule, not a gap |
| Red Hat Enterprise Linux images | Larger-runner labels are chosen by the organization, so there is no fixed label to add |
| ARM32 retirement (2026-12-08) | The self-hosted preset label `arm` is not an indication of a hosted runner |
| `github.event.pull_request.stack` | Accepted today, because payload properties below `pull_request` are not typed |
| A warning for block scalars that keep a trailing newline in `env`, `with`, job outputs, `matrix`, or `concurrency` | GitHub's editor warns behind a feature flag (`actions/languageservices#295`), but this is a new rule, not a gap |

## 8. Sources

- Lockfiles: <https://github.blog/changelog/2026-10-28-github-actions-workflow-lockfiles-are-generally-available>, <https://docs.github.com/en/actions/concepts/security/workflow-dependency-lockfiles>, <https://github.com/github/gh-actions-lock/blob/main/docs/troubleshooting.md>, <https://github.com/github/actions-lockfile>
- Online rules and lockfiles in zizmor: <https://github.com/zizmorcore/zizmor/pull/2534>, <https://github.com/zizmorcore/zizmor/pull/2536>
- Advisories: <https://docs.github.com/en/rest/security-advisories/global-advisories>
- Node 20: <https://github.blog/changelog/2026-09-23-node-20-is-no-longer-available-in-github-actions>
- Runner labels: <https://github.com/actions/runner-images/issues/14254>, <https://github.com/actions/runner-images/issues/15373>, <https://github.com/actions/runner-images/issues/14748>, <https://github.blog/changelog/2026-09-17-ubuntu-26-generally-available-and-latest-migration>
- Cache: <https://docs.github.com/en/actions/reference/workflows-and-actions/dependency-caching>, <https://github.blog/changelog/2026-06-26-read-only-actions-cache-for-untrusted-triggers>, <https://github.blog/changelog/2026-09-10-control-github-actions-cache-access-with-cache-mode>
- Stacked pull requests: <https://github.blog/changelog/2026-10-06-stacked-pull-requests-generally-available>, <https://github.com/actions/languageservices/pull/384>
- `pull_request_target`: <https://github.blog/changelog/2026-11-02-pull_request_target-blocked-by-default-december-2>
- Limits: <https://docs.github.com/en/actions/reference/limits>
- Trailing newlines: <https://github.blog/changelog/2026-01-29-github-actions-smarter-editing-clearer-debugging-and-a-new-case-function>, <https://github.com/actions/languageservices/pull/295>
