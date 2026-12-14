# Plan: Follow the GitHub Actions spec (open items after 2026-12)

## Goal

Finish the work that the two earlier "follow the GitHub Actions spec" plans left open. Those plans were removed on 2026-12-08, after their work was merged:

- `plan_follow_github_actions_spec_2026_11.md`: data refresh from 2026-08-07 to 2026-11-28, and `cache-mode` support. Merged in #217, with follow-ups in #218 and #219. [Last version](https://github.com/guitarrapc/seiton/blob/91bebc083935ae50df4bba6b88993fcc0b2b0c96/.github/docs/plans/plan_follow_github_actions_spec_2026_11.md)
- `plan_follow_github_actions_spec_2026_12.md`: gap audit of 2026-12-01, findings F1 to F15. Merged through #244. [Last version](https://github.com/guitarrapc/seiton/blob/91bebc083935ae50df4bba6b88993fcc0b2b0c96/.github/docs/plans/plan_follow_github_actions_spec_2026_12.md)

The behavior contracts, decisions, and lessons of that work are in the specs under `.github/docs/specs/`. The last versions above keep the measurements, the benchmark tables, and the record of the run on GitHub of 2026-12-07.

## Status

Checked on 2026-12-08 against `3b2204b3` (`main`). O6, O8, and O11 are done. O2 was done on 2026-12-14, and O3 on 2026-12-15. O10 was verified on GitHub on 2026-12-14 (§1.10). O12 was found during O8. O13 was carried over on 2026-12-14 from the finished `job-permissions-required` plan and done on 2026-12-15 with a narrower scope (§1.13). The other items are not started.

| ID | Priority | Item | Origin | Owner decision needed |
|---|---|---|---|---|
| O1 | Medium | Advisory source for `known-vulnerable-actions` | 2026-12 F16 | No |
| O2 | Medium | Pin remediation does not follow the network contracts of the online rules | 2026-12 F1 review | No. **Done** |
| O3 | Medium | `disable-next-line` does not suppress `if-cond` on some block scalars | 2026-12 F15 | No. **Done** |
| O4 | — | `cache-poisoning-trigger` and an effective `cache-mode` of `read` or `none` | 2026-11 §3.6 (D4) | **Yes** (relaxes a rule) |
| O5 | — | `on.image_version.types` | 2026-12 F5 | **Yes** (relaxes `syntax-check`) |
| O6 | Low | Remove the hand-written `workflow-dispatch-input-field` section | 2026-11 §3.7 | No. **Done** |
| O7 | Low | Trailing line of spaces indented deeper than the block scalar | 2026-12 F15 review | No |
| O8 | Low | Stale examples in user-facing documents | 2026-12 F9, F14 | No. **Done** |
| O9 | Low | Known limits of `outdated-action-runner` | 2026-12 F2 | No |
| O10 | Medium | Verify the weekly update workflow's push and pull request steps | 2026-12 F7 | No. **Done** |
| O11 | Low | Migrate the update workflow from `app-id` to `client-id` | 2026-12 F14 | No. **Done** |
| O12 | Low | README walkthrough step 3 passes a config file that step 4 creates | Found during O8 | **Yes** (how to restructure the walkthrough) |
| O13 | Medium | Permissions of OIDC actions for the `job-permissions-required` fix | `job-permissions-required` plan, follow-up | No. **Done** |

Other open limits are recorded only in the specs and are not repeated here: escaped scalars in `Seiton_Parser_spec.md` §2.6 ("Still open"). Confirm the scope with the owner before work on them starts.

## 1. Work items

### 1.1 O1: Advisory source for `known-vulnerable-actions`

**Seiton today.** `known-vulnerable-actions` is an online rule, but Seiton has no advisory source. `OnlineAuditEngine` accepts an advisory provider, and the CLI passes none, so the rule never reports. No class in `src/` implements the provider (checked 2026-12-08). `docs/rules.md` says that the rule is not active yet. When the rule is the only enabled online rule, Seiton sends no request (fixed in the review of #242).

**Candidate source.** The GitHub Advisory Database has an `actions` ecosystem. The REST endpoint `GET /advisories?ecosystem=actions&affects=<owner>/<repo>@<version>` lists the reviewed advisories for one action version. Not checked yet: how this endpoint matches versions, its rate limit without a token, and whether GitHub Enterprise Server has it.

**Questions before the design:**

- Which version is queried for a SHA pin or a locked commit? The resolver already reads the tags of a repository, so the tag of the commit is a candidate.
- Does the rule report when no tag matches the commit?
- What are the severity and the message? Do they depend on the advisory severity?

**Change.** Not designed. Activating the rule adds reports only for users who enabled it, so it is not a relaxation.

**Documents.** `Seiton_Linter_spec.md` §4.4, §4.5.7; `docs/rules.md`.

### 1.2 O2: Pin remediation and the network contracts

**Seiton before O2.** `Seiton_Linter_spec.md` §5.13 recorded this as "Still open". Pin remediation (`fix --enable-pin-network`) differed from the online rules (§4.5.7) in two ways:

- `timeout-seconds` limited one whole remediation, which can make several requests. The online rules apply it to each request.
- `ghes-fallback` retried each request or ref resolution on github.com after a 404. A repository on GHES that lacked the ref could then be pinned to a commit of the repository with the same name on github.com. The online rules choose the host once per repository.

The second one could write a commit from another repository into a workflow, so it was fixed first.

**Change.** Make pin remediation follow the §4.5.7 contracts: a timeout per request, and one host per repository. Remove the "Still open" paragraph from §5.13.

**Tests.** A GHES repository that lacks the ref is not pinned to a github.com commit. A repository that GHES does not have is resolved on github.com for every ref. The timeout applies to each request: a remediation whose requests are each shorter than the timeout succeeds even when their sum is longer.

**Implemented** (2026-12-14). `GitHubActionShaResolver` decides the host once per repository with `GET repos/{owner}/{repo}` on GHES, as `ActionRefResolver` does. A 404 sends every request of the repository to github.com, and another failure throws. The ref, the release and tag lists, and the commit dates come from that one host. `GitHubActionShaResolver` and `OciImageDigestResolver` apply `timeout-seconds` to each request and throw `TimeoutException`. `PinRemediationEngine` no longer cancels a whole remediation. Image remediation changed too, because it shares the engine and the setting. With `on-error: fail`, a timeout used to surface as `OperationCanceledException`, which the per-file catches of `fix` exclude. It is now a `TimeoutException`. The per-file catches cover every remediation before the final lint, and `fix` then ends the run with a fatal error. The final remediation (`AddFinalDiagnosticsAsync`) has no per-file catch for any exception, which is older than O2. Three tests that depended on the old fallback for each request now assert the new contract: two were renamed, and `ResolveAsync_Ghes_SendsOnlyToTrustedOrigin` now checks the repository lookup. Host tests in `GitHubActionShaResolverTests`: 5 positive and 8 negative (one negative runs with 3 status codes, and one in both orders of two repositories). Both counts include one renamed test.

### 1.3 O3: `disable-next-line` and `if-cond` on a block scalar

**Seiton today.** `if-cond` moves its location to the block indicator only when the value ends with a line break. A block scalar without one (`|-`, or a scalar at the end of the file) is reported at the content line. A header comment can also leave the diagnostic on the content line. In both cases a `# seiton: disable-next-line if-cond` comment above `if:` does not suppress it. This was found during F15 and is older than F15.

Reproduced on 2026-12-08:

```yaml
    steps:
      - run: echo hi
        # seiton: disable-next-line if-cond
        if: |-
          x ${{ github.event_name == 'push' }}
```

`if-cond` is reported at the content line, not at the `if:` line, and is not suppressed. With `if: |` the same input is suppressed. `if-expr-wrapper` is reported at the same content line.

**Change.** Report a block scalar condition at the same position whatever its chomping indicator and header comment, so that the documented `disable-next-line` placement (`docs/configuration.md`) works. Check `if-expr-wrapper` and the other rules that report a condition, because they use the same position.

**Implemented** (2026-12-15). `if-cond` and `unsound-condition` share one search that reads forward from the `if:` key past blanks, line breaks, comment lines, a tag, and an anchor to the indicator (`Seiton_Linter_spec.md` §4.5.6, "Lessons learned (block scalar position)"). Every header form is reported on the `if:` line and is suppressed by a comment above it. `unsound-condition` now also finds the indicator after a tag or an anchor. `if-expr-wrapper`, `bot-conditions`, `fake-ternary`, `unsound-contains`, and `secrets-outside-env` still report the whole condition at the content line, as `docs/configuration.md` documents: use `disable-step` or `disable-job` for them. Moving them to the `if:` line is a separate decision.

**Tests.** `|`, `|-`, `|+`, `>`, `>-`, a header comment, and a scalar at the end of the file. Each must be suppressed by a comment above `if:`. A comment above the parent node must not suppress it.

### 1.4 O4: `cache-poisoning-trigger` with `cache-mode: read` or `none` (decision)

**Seiton today.** In a workflow with a low-trust trigger, a write-capable cache step is reported even when the effective `cache-mode` is `read` or `none`. In that case the step cannot save, so suppressing the report would be defensible. `Seiton_Linter_spec.md` §5.8.4 records this, and a test pins the current behavior.

**Decision needed.** Suppressing relaxes an existing check, so the owner decides. If the step report is suppressed, suppress it only when the effective value is a literal `read` or `none`: the job value, or the workflow value that the job inherits. An absent `cache-mode` keeps the report.

### 1.5 O5: `on.image_version.types` (decision)

**Upstream.** The `actions/languageservices` schema lists the activity types `created`, `ready`, and `deleted` for `image_version`. The events reference says that activity types do not apply to this event.

**Seiton today** (2026-12-08): `on.image_version.types: [created]` gives `error [syntax-check] on.image_version has unexpected key "types" for "image_version" section. expected one of "names", "versions"`. The `webhooks` drift report lists this difference.

**Decision needed.** Accepting `types` relaxes `syntax-check`. Recommendation: keep the error until the events reference lists the types, or until a run on GitHub shows that `types` takes effect. A workflow that GitHub accepts but whose filter it ignores is worse than an error.

### 1.6 O6: Hand-written `workflow-dispatch-input-field` section

`WorkflowSyntaxExpectedKeysParser` keeps a hand-written section `workflow-dispatch-input-field` (`src/Seiton.Update/Parsers/WorkflowSyntaxExpectedKeysParser.cs`). Since the 2026-11-28 refresh, the generated `ExpectedKeys.WorkflowDispatchInputKeys` has the same keys. The parser reads `WorkflowDispatchInputFieldKeys` in `WorkflowParser.On.WorkflowDispatch.cs`.

**Change.** Use `WorkflowDispatchInputKeys` in the parser and remove the hand-written section and its generated constant. Messages do not change. Run `verify --dataset all`.

**Implemented** (2026-12-08). The section was removed, and `parse`, `merge`, and `sync` for `expected-keys` ran from the committed raw file, so no upstream fetch was needed. The parser reads `WorkflowDispatchInputKeys`. `Parse_CommittedRawMarkdown_ExtractsComprehensiveSections` now asserts that the heading-derived `workflow-dispatch-input` section has exactly the five keys and that the hand-written section is gone. It failed before the change. If the docs lose one of these headings, this test fails, which replaces the protection that the hand-written section gave.

### 1.7 O7: Trailing line of spaces in a block scalar

`Seiton_Linter_spec.md` §4.5.6 records this as "Still open". In a workflow file, a trailing line that holds only spaces is removed with the trailing line breaks, even when it is indented deeper than the block scalar. YAML keeps such a line as text, so GitHub reads `${{ x }}\n   ` or the label `ubuntu-24.04\n   `. `if-cond` and the label rules report nothing. Nothing was run on GitHub for this case. The input is rare.

**Change.** Remove only line breaks and lines that YAML reads as empty. Run the case on GitHub first if the result is not clear from the trim rule of `actions/languageservices#295`.

### 1.8 O8: Stale examples in user-facing documents

Checked on 2026-12-08:

| Place | Problem |
|---|---|
| `docs/index.md` (example output) | The `setup-node` input list in `popular-action-inputs` has no `allow-alpha` |
| `docs/configuration.md` | An example uses `actions/checkout@v4` (Node 20 generation) |
| `docs/usage.md` (flow JSON and Mermaid examples) | `actions/checkout@v4` |
| `README.md` | The link to `samples/readme/.github/seiton.yaml` points to a file that the walkthrough creates with `seiton init` and that is not committed |

`README.md` keeps `actions/setup-node@v4` in the walkthrough, because the Node 20 warning is the subject there. Regenerate example output with the current CLI. Do not edit it by hand.

**Implemented** (2026-12-08). What differs from the table above:

- `docs/usage.md`: the `flow-json` example was older than the version: it had no `line`, `endLine`, or `reducedNeeds`, and it showed only the `build` job while the Mermaid example also had `deploy`. Both examples are now the output of the current CLI for one workflow with both jobs. The JSON keeps its compact layout and equals the CLI output by value. The Mermaid text equals the CLI output. The CLI writes a job's step chain after the job subgraph's `end`, so `j0n0 --> j0g1` moved there.
- `docs/configuration.md` uses `actions/checkout@v7`. `docs/index.md` lists `allow-alpha`.
- `README.md`: the link became a code span. Step 3 also fails, which is O12.

### 1.9 O9: Known limits of `outdated-action-runner`

`docs/rules.md` records two limits that existed before F2:

- A SHA-pinned reference with a version comment is not evaluated. `actions/checkout@<sha> # v3.6.0` is silent.
- `runs.using` in an `action.yml` that is linted directly is not checked. A `node16` manifest gives 0 issues.

**Change.** Not designed. The first needs a decision on whether a comment may decide a diagnostic. The second adds reports, so it is not a relaxation.

### 1.10 O10: Weekly update workflow

The scheduled run of 2026-12-07 (run 47823599699) ran "Update generated data from upstream" and "Check popular-actions versions" and found no changes. The steps "Commit and push update branch" and "Create or update pull request via gh" were skipped. They have not run on GitHub since F7 changed them.

**Found on 2026-12-08.** Reading the two steps found two defects that would fail the first run with changes, or a later one:

| Defect | Evidence | State |
|---|---|---|
| `gh pr create --label automated --label generated-data`: neither label existed in the repository. `gh` fails when a label does not exist. | `gh label list` | Fixed. The owner created `generated-data` on 2026-12-08 and decided that `automated` is not needed. Both `gh` calls now pass only `generated-data` |
| `git push --force-with-lease` without an expected value: the checkout has no tracking ref for `automation/generated-data-update`, so git expects the branch to be absent. When an earlier run left the branch (a pull request still open, or merged without deleting the branch), the push is rejected with "stale info", and `gh pr edit` is never reached. | Reproduced with a local bare repository: the first push succeeds, the second is rejected | Fixed. The step reads the branch's commit with `git ls-remote` and passes it as the lease (`--force-with-lease=refs/heads/<branch>:<commit>`, empty when absent). Tested: first run, repeated run, a single-branch clone and a `git remote add` clone, and a commit pushed between the lookup and the push (still rejected) |

The empty `gh pr list --jq '.[0].number'` result was also checked: it prints nothing when no pull request exists, so the `-z` test works.

Only runs from `main` can publish to the update branch. The update job runs one instance at a time and fetches the current `main` tip at checkout. This keeps overlapping runs from publishing results out of order or updating a pull request with another run's report.

**Verified** (2026-12-14). Both checks ran on GitHub with real generated-data changes and no open update pull request:

- Manual run 49360809489 pushed `automation/generated-data-update` and opened #266. Every step succeeded.
- Rerun 49368131676, with #266 still open and the branch still present, pushed with the `ls-remote` lease and updated #266 (head `58626508` to `2588905f`). It opened no second pull request.

The first manual dispatch failed with HTTP 403 because the owner's token could not run workflows. The owner added the permission. The workflow itself did not change.

### 1.11 O11: `app-id` in this repository's workflow

`.github/workflows/generated-data-update.yaml` previously passed `app-id` to `actions/create-github-app-token`. The pinned v3.3.0 marks `app-id` as deprecated in `action.yml`. `docs/rules.md` shows `client-id` in the `github-app-token-inputs` example.

**Implemented** (2026-12-08). No new secret was needed, which corrects the 2026-12 audit. The pinned v3.3.0 already has `client-id`. `homebrew-formula.yaml` and `benchmark.yaml` pass the same secret `SYNCED_ACTIONS_BOT_APPID` to `client-id` since 2026-07-14, and the v1.8.0 release job checked out with that token. GitHub accepts the App ID or the client ID as the JWT issuer. The workflow now does the same. Seiton reports 0 issues for it.

### 1.12 O12: README walkthrough step 3

Step 3 runs `seiton --fix --enable-pin-network -c samples/readme/.github/seiton.yaml ...`, but `samples/readme/.github/seiton.yaml` is created by `seiton init` in step 4 and is not committed. The CLI stops with `config file not found: samples/readme/.github/seiton.yaml`. Removing `-c` does not help from the repository root, because the CLI then reads this repository's `.github/seiton.yaml`.

**Decision needed.** Possible changes: run steps 3 and 4 from `samples/readme` so that `.github/seiton.yaml` is discovered there, or move `seiton init` before step 3 and show the diagnostics with the starter config.

### 1.13 O13: Permissions of OIDC actions for the `job-permissions-required` fix

The `job-permissions-required` fix now keeps every workflow-level scope (`Seiton_Linter_spec.md` §8.4). A job that needs a scope and declares it nowhere still gets `{}`: no workflow-level block, and an action that `PopularActions` does not know. `RequiredPermissions` lists only `actions/checkout`, `actions/stale`, `pypa/gh-action-pypi-publish`, and `reviewdog/action-actionlint`. An OIDC login, such as `aws-actions/configure-aws-credentials`, then fails when the workflow runs.

**Decision** (2026-12-15, owner). An action lists only the scopes it needs with its default inputs. A scope that only some inputs need is not listed. A missing scope fails the run where the user can see it. An extra scope widens the token without a sign, and the fix is on by default (DP-SAFE-FIX). The table stays independent of inputs.

**Implemented** (2026-12-15). `actions/deploy-pages` (`pages: write`, `id-token: write`), `actions/attest`, and `actions/attest-build-provenance` (`attestations: write`, `id-token: write`) were added to `targets.json` and `supplemental-required-permissions.json`, and their `action.yml` was fetched through the pipeline. The `deploy-pages` README gives its two scopes as the minimum. The `attest` README lists three scopes: `id-token` and `attestations` for the attestation, and `artifact-metadata` for the storage record. `attest-build-provenance` v4 is a wrapper of `attest`. The runtime thresholds were read from `runs.using` of every major tag: `deploy-pages` v1–v2 node16 and v3–v4 node20; `attest` v1–v2 node20; `attest-build-provenance` is composite in every major. Adding them to the catalog also turns on `popular-action-inputs` and `outdated-action-runner` for these actions.

What stays out, with the reason:

- `aws-actions/configure-aws-credentials`, `azure/login`, and `google-github-actions/auth`: OIDC is one of several ways they log in. With access keys or a credentials file they need no `id-token`. The fix inserts no scope for them, and `docs/rules.md` tells the user to add `id-token: write`.
- `artifact-metadata: write` for `actions/attest`: needed only to create a storage record. The action creates one with `push-to-registry: true` unless `create-storage-record` is `false`, and only for a repository that an organization owns. When it cannot create one, the action logs a warning and the attestation still succeeds. A push to GHCR also needs `packages: write`.
- `actions/github-script`, the `run-id` form of `actions/download-artifact`, and the PR comment of `actions/dependency-review-action`: the scope depends on the script or the inputs.

`pypa/gh-action-pypi-publish` keeps `id-token: write`. Trusted publishing is its default, and a password is the optional input. This matches the rule above.

The plan that this item comes from was removed on 2026-12-14, after its work was done. [Last version](https://github.com/guitarrapc/seiton/blob/81089f7db854809e4e7598b743aa17aed64055d6/.github/docs/plans/plan_job_permissions_preserve_workflow_level.md)

## 2. Order

| Step | Content | Why here |
|---|---|---|
| 1 | O10 | Confirms that the weekly update can deliver data |
| 2 | O2 | With `ghes-fallback`, can write a commit from another repository |
| 3 | O3 | Documented suppression does not work |
| 4 | O1, O13 | O1 needs the design questions answered. O13 is done |
| 5 | O4, O5, O12 | After the owner decides |
| 6 | O7, O9 | Rare inputs or new findings |

## 3. Not planned

Carried over from the 2026-12 audit, so that the next audit does not raise them again.

| Item | Reason |
|---|---|
| `permissions: drives` | In the `actions/languageservices` schema but hidden until general availability, and not in the docs |
| `jobs.<job_id>.cancel-timeout-minutes`, top-level `description` | In the `actions/languageservices` schema but not documented |
| A rule that recommends `$/` over `./` | GitHub recommends `$/`, but this is a new rule, not a gap |
| Red Hat Enterprise Linux images | Larger-runner labels are chosen by the organization, so there is no fixed label to add |
| ARM32 retirement (2026-12-08) | The self-hosted preset label `arm` does not indicate a hosted runner |
| `github.event.pull_request.stack` | Accepted, because payload properties below `pull_request` are not typed |
| A warning for block scalars that keep a trailing newline in `env`, `with`, job outputs, `matrix`, or `concurrency` | GitHub's editor warns behind a feature flag (`actions/languageservices#295`), but this is a new rule, not a gap |
| Projects (classic) events `project`, `project_card`, `project_column` | The `actions/languageservices` schema still accepts them, and GitHub Enterprise Server was not checked. The `repository-projects` scope is already reported by `deprecated-permissions` |
| Listing deprecated labels in the unknown-label message | They still run, so they stay in the list of available hosted labels |

## 4. Verification

- Follow `.claude/skills/test-first-development/SKILL.md` for each item: a failing test first, then the change, then the full `dotnet test`. Run `verify --dataset all` when generated data changes (O6).
- Security rules (O2, O4): negative cases must not be fewer than positive cases.
- Performance gate: allocated bytes are the criterion, with no increase on the clean path. The mean must stay within +10%. `ShortRun` varied by up to 40% between identical runs, so compare the mean only between two worktrees, back to back, with the default job.

## 5. Sources

- Advisories: <https://docs.github.com/en/rest/security-advisories/global-advisories>
- Cache access: <https://docs.github.com/en/actions/reference/workflows-and-actions/dependency-caching>, <https://github.blog/changelog/2026-09-10-control-github-actions-cache-access-with-cache-mode>
- Trailing newlines: <https://github.com/actions/languageservices/pull/295>
- Events reference: <https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows>
