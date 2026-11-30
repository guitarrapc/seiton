# Plan: Follow the GitHub Actions spec (data refresh 2026-08-07 → 2026-11-28)

## Goal

Bring Seiton back in line with the current GitHub Actions specification. The generated data was last fetched on 2026-08-07. This document records what changed upstream since then, what the refreshed data broke, and what was done about it.

The refresh was not shippable as a data-only change. Two things blocked it: the `step-schema` pipeline no longer parsed the upstream schema, and the regenerated `ExpectedKeys.g.cs` made the job parser lose its position on `cache-mode` (§3.2).

## Status

All five steps and one review follow-up are done on branch `update`. `dotnet test` passes 3040 of 3041 (one pre-existing skip in `Seiton.Playground.Tests`), and `verify --dataset all` passes.

| Step | State | Commit |
|---|---|---|
| Data refresh | Done | `c756a22` |
| 1. Update tooling | Done | `2e91de5` |
| 2. Tests and fixtures for the refreshed data | Done | `72a9c58` |
| 3. `cache-mode` parser support | Done | `7a7f881` |
| 4. Liquid-gated activity types | Done | `4758597` |
| 5. `cache-poisoning-trigger` and `cache-mode` | Done | `347f51d` |
| Review follow-up: escaped `cache-mode` values (§3.2) | Done | `f95ddf1` |

`c756a22` and `2e91de5` on their own still contain the `cache-mode` parser regression described in §3.2. It is fixed by `7a7f881`. Merge the branch as a whole, or squash it; do not cherry-pick the data refresh without the parser commit.

Three items remained open when this branch merged: locating escaped scalars in the reader (§3.2), the relaxation in §3.6, and the cleanup in §3.7. The first was done afterwards on branch `fix/escaped-scalar-location` (§3.2).

## 1. How the diff was produced

The data baseline is the 2026-08-07 fetch. Commands run on 2026-11-28:

```shell
dotnet run --project src/Seiton.Update -- update            # aborted at step-schema (§3.1)
dotnet run --project src/Seiton.Update -- fetch-expected-keys
dotnet run --project src/Seiton.Update -- fetch-event-payload-types
dotnet run --project src/Seiton.Update -- fetch-unpinned-tools
dotnet run --project src/Seiton.Update -- sync --dataset all
dotnet run --project src/Seiton.Update -- verify --dataset all   # passed
dotnet build                                                     # passed
dotnet test                                                      # 32 of 2965 failed (§4)
```

That first refresh left `step-schema` half-updated: `raw/` held the new schema while the parsed snapshot, `StepSchema.g.cs`, and the manifest entry were still the 2026-08-07 versions. `verify --dataset all` did not notice, because it only compares `.g.cs` against the canonical snapshot. After the tooling fixes in step 1, `update` was re-run end to end and every dataset, including the manifest, is at the 2026-11-28 revision.

New syntax was linted with the rebuilt CLI and with the released 1.7.4 CLI to compare behavior. Those results are quoted in §3.

## 2. Upstream differences by dataset

| Dataset | Upstream change | Generated file changed | Work needed |
|---|---|---|---|
| step-schema | schemastore restructured `definitions.step` (`type: [..]` arrays became `anyOf`) | no | Parser fix (§3.1) |
| expected-keys | `cache-mode` at workflow and job level; `on.merge_group` filters; `workflow_dispatch` input field headings | `ExpectedKeys.g.cs` | Parser support (§3.2) |
| webhooks | `pull_request_target` gains 4 activity types; `issues` gains `status_changed` (Liquid-gated); schema adds `image_version` | `WebhookTypes.g.cs` | Parser policy change (§3.3), generator fix (§3.7) |
| runner-labels | `macos-14*` removed; 3 labels leave preview; `xcode-27*` now documented | `RunnerLabels.g.cs` | Parser fix, tests (§3.4) |
| permissions | new scope `copilot-requests: write\|none` | `PermissionScopes.g.cs` | Fixtures only (§3.5) |
| context-types | `github.artifacts`, `github.artifacts_list` | `ContextTypes.g.cs` | Fixtures only (§3.5) |
| availability | table keys renamed `<secrets_id>`→`<secret_id>`, `<with_id>`→`<input_id>` | no | One test (§4) |
| event-payload-types | new webhook payload `issue_relates_to` | `EventPayloadTypes.g.cs` | None |
| iana-timezones | tzdb `2026c` → `2026f`; 4 IDs moved from links to zones, ID set unchanged (598) | `IanaTimeZones.g.cs` (version comment only) | None |
| function-specs | JSON example fixes in prose; 13 functions unchanged | no | None |
| popular-actions | `reviewdog/action-actionlint` image tag bump only | no | None |
| unpinned-tools | `setup-trivy` adds `persist-credentials: false` to an inner step | no | None |
| shells | unchanged | no | None |

### 2.1 New syntax introduced upstream

- **`cache-mode`** (docs gated by `ifversion actions-cache-mode`; also in schemastore as `definitions.cacheMode`). Valid at workflow top level, on normal jobs, and on jobs that call a reusable workflow. Values: `read`, `write`, `write-only`, `none`. A job value overrides the workflow value. When omitted, the default is `write` on trusted triggers and `read` on low-trust triggers. The docs warn that `write` / `write-only` on low-trust triggers bypasses the read-only default and reintroduces cache-poisoning risk.
- **`on.merge_group.<branches|branches-ignore>`** filter.
- **`issues` activity type `status_changed`** (gated by `ifversion issue-status-webhooks`, public preview), with `github.event.status` and `github.event.changes.status.from`.
- **`pull_request_target` activity types** `enqueued`, `dequeued`, `milestoned`, `demilestoned`.
- **`permissions.copilot-requests`** with `write` or `none`.
- **`github.artifacts`** and **`github.artifacts_list`** (gated by `ifversion actions-artifacts-file`), both `string` file paths.
- **`on.workflow_dispatch.inputs.<input_id>.options`** is now documented as valid only for `type: choice`, and `default` must be one of `options` for a choice input.
- **Matrix keys are case-insensitive** (new reusable note in the docs).

## 3. Work done

### 3.1 `step-schema` parser rejected the new schema

`fetch-step-schema` threw and aborted `update`:

```
System.IO.InvalidDataException: Unsupported anyOf branch for step property.
   at GitHubWorkflowStepSchemaParser.InferFromAnyOf(...)
```

Cause: `definitions.step.properties.wait-all` changed from `"type": ["boolean", "null"]` to `"anyOf": [{"type": "boolean"}, {"type": "null"}]`. `InferFromType` mapped the old form to `nullary`; `InferFromAnyOf` accepted only string branches. The other restructured step properties do not reach `InferFromAnyOf`: `if` returns `stepIf` first, and `with` still carries `$ref: #/definitions/env`.

Fix: `InferFromAnyOf` maps an `anyOf` of exactly `boolean` and `null` to `nullary`. Any other mix still throws, so an unrecognized upstream shape keeps failing loudly. Tests cover both spellings, the string-only case, and five unsupported mixes.

After re-fetching, `parsed/step-schema.json` and `step-schema.json` differ only in their raw hashes, and `StepSchema.g.cs` is unchanged. The upstream restructuring carried no semantic change for steps.

### 3.2 `cache-mode` broke the job parser after regeneration

`ExpectedKeys.g.cs` lists `cache-mode` in `WorkflowKeys`, `JobKeys`, and `JobMappingKey` (as ordinal 0). The parser had no handling for it.

Observed with the CLI rebuilt from the refreshed data alone:

| Position | Result |
|---|---|
| Job level, `cache-mode: write` | `JobMappingKeyTable` matched the key, but the `switch` in `WorkflowParser.Jobs.cs` had no case and no `default`, so the value was never consumed and was read as the next key. One line produced `unexpected key "write"`, `unexpected key "10"`, `key must be string`, and `"steps" section is missing`. |
| Top level, `cache-mode: read` | Rejected, with a self-contradicting message: `unexpected key "cache-mode" ... did you mean "cache-mode"? expected one of "cache-mode", ...` |

The released 1.7.4 CLI reports one clean `unexpected key "cache-mode"` error per occurrence, which is a false positive for a valid workflow.

Fix (`Seiton_Parser_spec.md` §2.17):

- `cache-mode` is parsed at the workflow top level and on every job, and stored on the workflow and job nodes (`WorkflowRef.CacheMode`, `JobRef.CacheMode`).
- Values outside `read`, `write`, `write-only`, `none` are reported with `... cache-mode '{value}' is invalid; must be one of read, write, write-only, none`. A sequence or mapping is reported with `... cache-mode must be string`.
- In action metadata the key stays an unexpected root key.
- The job-key `switch` has a `default` branch that skips the value. A test walks every generated job key and asserts its value is consumed, so a key the generated table learns before the parser does can no longer desynchronize the parse.

**Review follow-up, escaped values.** The first version compared the string node's source slice with the four values. A review showed that `cache-mode: "\x77rite"` (the value `write`) was rejected with `workflow cache-mode '\n  bu' is invalid` on a later line, and that `cache-poisoning-trigger` then stayed silent. The cause is general: the reader locates a scalar by searching the source for its decoded bytes, and an escaped spelling is not there. `permissions`, `runs-on`, and `shell` values show the same symptom and are unchanged here. For `cache-mode` the value is now classified from the decoded scalar and stored as `CacheModeKind`; the rule decides from the kind, and an escaped value is located at the key (`Seiton_Parser_spec.md` §2.17).

**Follow-up after the merge, reader location.** The symptom was wider than `\x` escapes. Any quoted scalar whose source text differs from its decoded value was mislocated, including `run: "echo \"hi\""` and `run: 'echo ''hi'''`, and it also moved the scalars after it. `template-injection` missed an untrusted expression in such a `run:`. The reader now finds these scalars by decoding the quoted source text and comparing it with the YAML reader's value (`Seiton_Parser_spec.md` §2.6). A string node stays a slice of the source: the part that equals the decoded value when the source text holds it (`"feature\\"`), otherwise the source text with its escapes. The `cache-mode` fallback to the key location was removed. Allocations are unchanged. Parse time is +2% to +5% in about two process runs of three and +14% to +17% in the others, and the cause of the slower runs was not found (`Seiton_Parser_csharp_spec.md` §0.4.5). **Still open:** a decoded value for rules that interpret content. `if: 'github.ref == ''refs/heads/main'''` is valid and `if-cond` still reports a syntax error for it.

**D1, expressions: not accepted.** The context availability table in the GitHub Docs lists no contexts for `cache-mode` or `jobs.<job_id>.cache-mode`, the same as for `permissions`. A `${{ }}` value is reported as an invalid value like any other string outside the set.

`feature_matrix.md` needed no change: it compares tools, not syntax coverage.

### 3.3 `issues` activity types behind Liquid conditions were rejected

`on.issues.types: [status_changed]`, `field_added`, and `field_removed` all produced `on.issues.types contains unsupported activity type`. The docs list them inside `{% ifversion issue-fields %}` and `{% ifversion issue-status-webhooks %}` blocks, and the webhook docs parser dropped everything inside a Liquid version-condition block. `field_added` and `field_removed` were already rejected before this refresh; `status_changed` is new. schemastore lists all three.

The other docs parsers already kept Liquid-gated entries: `copilot-requests` (inside `ifversion copilot`) and `github.artifacts*` (inside `ifversion actions-artifacts-file`) both came through.

**D2: accepted.** The webhook docs parser now removes Liquid tags and keeps the values they wrap, so the result is the union across GitHub versions. A cell that holds only a Liquid include (`{% data reusables... %}`), and a table whose rows are selected per version, stay unparseable and keep falling back to the schema; `pull_request_target` is such a table and is unaffected. `Seiton_Update_spec.md` §4.3.1 records the policy and the reason.

This makes `syntax-check` accept more input. It is isolated in its own commit (`4758597`) so it can be reverted alone. The only data change it causes is `issues` gaining the three types.

### 3.4 Runner labels

| Change | Effect | Resolution |
|---|---|---|
| `macos-14`, `macos-14-large`, `macos-14-xlarge` removed from both docs pages | `runs-on: macos-14` warns `label "macos-14" is unknown`, the same treatment `macos-12` gets | **D3: retired.** `actions/runner-images#13518` announces the macOS 14 retirement on GitHub Actions for 2026-11-02, so the refreshed data stands. Tests and the `docs/rules.md` examples now use `macos-15`, and a retired-label case was added. |
| `ubuntu-26.04`, `ubuntu-26.04-arm`, `windows-11-vs2026-arm` left public preview | Moved from `previewLabels` to `stableLabels`. `IsPreviewHostedLabel` has no consumer outside generated code, so lint output does not change. | Tests assert stable. |
| `xcode-27` and `xcode-27-xlarge` are in the docs without a preview marker | Were not picked up: the runner docs parser only accepted `ubuntu-`, `windows-`, and `macos-` prefixes, so both came from `supplemental-labels.json` as `previewLabels`. | The parser accepts `xcode-` in both sections, and both entries were removed from `supplemental-labels.json`. They are stable (`actions/runner-images#15397` announces Xcode 27 as generally available), which leaves `previewLabels` empty. |
| `macos-latest` now maps to the macOS 26 image; `windows-latest` and `windows-2025` map to the VS2026 image | No label change | Nothing to do: `runner-no-latest` has no built-in mapping from `-latest` to a version, only the user-supplied `fix-mapping`. |

### 3.5 Changes that worked after regeneration

Verified with the rebuilt CLI; only fixtures needed updating.

- `permissions.copilot-requests: write` is accepted; `read` is rejected with `available values are "write", "none"`. No hard-coded scope list exists outside generated code.
- `github.artifacts` and `github.artifacts_list` resolve in expressions.
- `pull_request_target` types `enqueued`, `dequeued`, `milestoned`, `demilestoned` are accepted (1.7.4 rejects them).
- `on.merge_group.branches` / `branches-ignore` were already accepted.
- `on.image_version` with `names` / `versions` was already accepted, and unknown keys are reported.
- `workflow_dispatch` `options` on a non-choice input and a `default` outside `options` are already reported by `dispatch-inputs`.
- Matrix keys are already treated as case-insensitive (duplicate detection and `matrix.OS` lookup).
- `services: ${{ ... }}` (newly allowed by schemastore) was already accepted.

### 3.6 `cache-poisoning-trigger` and `cache-mode`

`cache-poisoning-trigger` warns when a write-capable cache action runs in a workflow with a low-trust trigger (`pull_request_target`, `workflow_run`, `issue_comment`, plus configured extras). GitHub gives such runs read-only cache access by default, and an explicit `cache-mode: write` or `write-only` opts out of that default.

**D4: the stricter check was added; the relaxation was not.**

Added (`Seiton_Linter_spec.md` §5.8.4): in a workflow with a low-trust trigger, the rule reports

- a job-level `cache-mode` of `write` or `write-only`, including on a job that calls a reusable workflow;
- a workflow-level `cache-mode` of `write` or `write-only` when at least one job has no `cache-mode` of its own. A workflow-level value that every job overrides grants nothing and is not reported.

`read`, `none`, an absent key, an invalid value, and any workflow without a low-trust trigger are not reported.

**Still open:** an effective `cache-mode` of `read` or `none` makes a cache step unable to save, so the existing write-capable cache step warning could be suppressed in that case. That would relax an existing rule and needs an explicit decision. Today the warning is still emitted, and a test pins that behavior.

### 3.7 Minor findings

- **`WebhookTypesCSharpGenerator` formatting.** `pull_request` and `pull_request_target` now share one type list, so the generator emits a shared helper `IsPullRequestType` for the first time. Its closing brace was emitted as `}    }` on one line. Fixed: the helper now ends with a newline.
- **`ExpectedKeys.OnKeys` and `WorkflowDispatchInputKeys`.** Both changed (`merge_group` added; `default`, `description`, `options` added) and neither is referenced outside generated code. `WorkflowDispatchInputKeys` now equals the hand-written `workflow-dispatch-input-field` section in `WorkflowSyntaxExpectedKeysParser`. **Still open:** that hand-written section can be dropped.
- **schemastore-only differences**, recorded for reference: `permissions.copilot-requests` allows only `write` (the docs also allow `none`); `workflowDispatchInput` is now a `oneOf` per `type`.

## 4. Test fallout

The first refresh left 32 failures: 16 in `Seiton.Update.Tests` and 16 in `Seiton.Core.Tests`. Moving `xcode-27*` to stable in step 1 added one more Core failure. All are resolved.

| Tests | Count | Cause | Resolution |
|---|---:|---|---|
| `GitHubWorkflowStepSchemaParserTests`, step-schema merge and fetcher tests | 14 | Parser exception (§3.1) | Fixed by the parser change |
| `RunnerLabelsDocs_ExtractsHostedRunnerLabels` | 1 | Asserted `ubuntu-26.04` is preview | Asserts stable, plus `xcode-27` |
| `MergeParsedSources_CanonicalEntries_MatchExpectedContexts` | 1 | Asserted key `jobs.<job_id>.secrets.<secrets_id>` | Uses `<secret_id>` |
| `RuleRegression_RunnerLabelRule_TableDriven` | 1 | `ok-macos-14` case | Uses `macos-15`; `macos-14` added as a retired-label case |
| `RunnerLabelRule_LargerRunnerLabels_NotReportedAsUnknown` | 1 | Listed `macos-14-large`, `macos-14-xlarge` | Removed |
| `IsKnownHostedLabel_Preview*Labels_AreRecognized` | 2 | Asserted preview status for `ubuntu-26.04` and `xcode-27` | Renamed; assert stable |
| `.seiton.out` snapshot fixtures under `fixtures/schema/actionlint/testdata/{err,examples}` | 13 | Message text lists changed: job and workflow keys (`cache-mode`), permission scopes (`copilot-requests`), hosted labels (`macos-14`), `github` properties (`artifacts*`) | Regenerated with `SEITON_UPDATE_OUT=1`; the diff contains only those list changes |

Tests added for new behavior: 28 for `cache-mode` parsing, 1 that every generated job key consumes its value, 5 for Liquid-gated activity types, 14 for the step-schema and runner-label parsers and the generator, and 17 rule cases (7 reported, 10 not reported) plus 4 dedicated tests for `cache-poisoning-trigger`. The review follow-up added 21 parser cases for escaped and quoted `cache-mode` values, and 6 rule cases (2 reported, 4 not reported) plus 1 location test.

## 5. Decisions

| ID | Question | Outcome |
|---|---|---|
| D1 | Should `cache-mode` accept a `${{ }}` expression? | No. Literals only (§3.2). |
| D2 | Should Liquid-gated `issues` activity types be accepted? | Yes (§3.3). Relaxes `syntax-check`; isolated in `4758597`. |
| D3 | Is `macos-14` already retired? | Yes, on 2026-11-02 (§3.4). The refreshed data stands. |
| D4 | How should `cache-poisoning-trigger` use `cache-mode`? | Stricter check added. Suppression on `read` / `none` is still open (§3.6). |

## 6. Performance

The `cache-mode` change touches the workflow and job parse paths, and the rule change adds a per-job check.

Allocated bytes, `CoreParsingBenchmark` (`WorkflowParser.Parse`), before → after:

| Size | Before | After |
|---|---:|---:|
| Small | 240 B | 248 B |
| Medium | 840 B | 848 B |
| Large | 2600 B | 2608 B |

The flat +8 B is the one field added to the `Workflow` root object. `CoreLintBenchmark` allocations moved by the same 8 B (3.73 → 3.74 KB for Small). Both are inside the +10% budget.

The review follow-up (`f95ddf1`) added the one-byte `CacheModeKind` to the workflow and job nodes. Allocations did not move: 248 B, 848 B, and 2608 B for `WorkflowParser.Parse`, and 3.74 KB for `LintEngine.Check` Small.

Mean time was compared between `72a9c58` (before) and `347f51d` (after), run back to back on one machine with the default BenchmarkDotNet job. The local `ShortRun` job was too noisy to judge: the same code varied by 40% between runs.

| Benchmark | Case | Before | After |
|---|---|---:|---:|
| `LintEngine.Check` | Small, fix off | 58.52 μs | 57.61 μs |
| `LintEngine.Check` | Small, fix on | 65.76 μs | 64.06 μs |
| `LintEngine.Check` | Medium, fix off | 1,174.01 μs | 1,175.64 μs |
| `LintEngine.Check` | Large, fix on | 28,152.88 μs | 28,701.82 μs |
| `WorkflowParser.Parse` | Small | 46.08 μs | 41.73 μs |
| `WorkflowParser.Parse` | Medium | 1,585.83 μs | 1,038.46 μs |
| `WorkflowParser.Parse` | Large | 23,254.19 μs | 17,622.39 μs |

The four `LintEngine.Check` rows are the ones where both runs were stable (standard deviation under 4% of the mean); the largest change is +1.9%. The "before" `WorkflowParser.Parse` runs and the two omitted `LintEngine.Check` cases had a standard deviation of 16% to 24%, so their lower "after" values show no regression but are not evidence of a speed-up.
