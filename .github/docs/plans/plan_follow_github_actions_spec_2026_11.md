# Plan: Follow the GitHub Actions spec (data refresh 2026-08-07 → 2026-11-28)

## Goal

Bring Seiton back in line with the current GitHub Actions specification. The generated data was last fetched on 2026-08-07. This document records what changed upstream since then, what the refreshed data breaks, and the work needed before the refresh can ship.

The refresh is **not** shippable as a data-only change. Two things block it: the `step-schema` pipeline no longer parses the upstream schema, and the regenerated `ExpectedKeys.g.cs` makes the job parser lose its position on `cache-mode` (§3.2).

## Status

| Step (§6) | State |
|---|---|
| 1. Update tooling | **Done** (uncommitted). `update` completes end to end; `Seiton.Update.Tests` passes 231 of 231. |
| 2. `cache-mode` parser support | Not started. Still blocks the data refresh. |
| 3. Data refresh commit | Not started. 17 `Seiton.Core.Tests` failures remain (§4). |
| 4. Liquid-gated activity types | Waiting on D2. |
| 5. `cache-poisoning` and `cache-mode` | Waiting on D4. |

## 1. How the diff was produced

Baseline is `main` at `b149c49`. Commands run on 2026-11-28:

```shell
dotnet run --project src/Seiton.Update -- update            # aborted at step-schema (§3.1)
dotnet run --project src/Seiton.Update -- fetch-expected-keys
dotnet run --project src/Seiton.Update -- fetch-event-payload-types
dotnet run --project src/Seiton.Update -- fetch-unpinned-tools
dotnet run --project src/Seiton.Update -- sync --dataset all
dotnet run --project src/Seiton.Update -- verify --dataset all   # passes
dotnet build                                                     # passes
dotnet test                                                      # 32 of 2965 fail (§4)
```

State of the working tree after these commands, before step 1 (nothing is committed):

- 37 files under `data/sources/` and 7 files under `src/Seiton.Core/Generated/` are modified.
- `step-schema` is half-updated: `raw/` holds the new schema, but `parsed/step-schema.json`, `step-schema.json`, `StepSchema.g.cs` and the `step-schema` manifest entry are still the 2026-08-07 versions.
- `verify --dataset all` passes because it only compares `.g.cs` against the canonical snapshot. It does not notice the stale `step-schema` snapshot.

Step 1 resolved the half-updated `step-schema` state: `update` was re-run after the tooling fixes and every dataset, including the manifest, is now at the 2026-11-28 revision.

New syntax was also linted with the rebuilt CLI and with the released 1.7.4 CLI to compare behavior. Those results are quoted in §3.

## 2. Upstream differences by dataset

| Dataset | Upstream change | Generated file changed | Work needed |
|---|---|---|---|
| step-schema | schemastore restructured `definitions.step` (`type: [..]` arrays became `anyOf`) | no (pipeline fails) | **Yes, blocker** (§3.1) |
| expected-keys | `cache-mode` at workflow and job level; `on.merge_group` filters; `workflow_dispatch` input field headings | `ExpectedKeys.g.cs` | **Yes, blocker** (§3.2) |
| webhooks | `pull_request_target` gains 4 activity types; `issues` gains `status_changed` (Liquid-gated); schema adds `image_version` | `WebhookTypes.g.cs` | Yes (§3.3, §3.7) |
| runner-labels | `macos-14*` removed; 3 labels leave preview; `xcode-27*` now documented | `RunnerLabels.g.cs` | Yes (§3.4) |
| permissions | new scope `copilot-requests: write\|none` | `PermissionScopes.g.cs` | Tests and docs only (§3.5) |
| context-types | `github.artifacts`, `github.artifacts_list` | `ContextTypes.g.cs` | Tests only (§3.5) |
| availability | table keys renamed `<secrets_id>`→`<secret_id>`, `<with_id>`→`<input_id>` | no | One test (§4) |
| event-payload-types | new webhook payload `issue_relates_to` | `EventPayloadTypes.g.cs` | None |
| iana-timezones | tzdb `2026c` → `2026f`; 4 IDs moved from links to zones, ID set unchanged (598) | `IanaTimeZones.g.cs` (version comment only) | None |
| function-specs | JSON example fixes in prose; 13 functions unchanged | no | None |
| popular-actions | `reviewdog/action-actionlint` image tag bump only | no | None |
| unpinned-tools | `setup-trivy` adds `persist-credentials: false` to an inner step | no | None |
| shells | unchanged | no | None |

### 2.1 New syntax introduced upstream

- **`cache-mode`** (docs gated by `ifversion actions-cache-mode`; also in schemastore as `definitions.cacheMode`). Valid at workflow top level, on normal jobs, and on jobs that call a reusable workflow. Values: `read`, `write`, `write-only`, `none`. A job value overrides the workflow value. When omitted, a trigger-dependent default applies. The docs warn that `write` / `write-only` on low-trust triggers bypasses the read-only cache default and reintroduces cache-poisoning risk.
- **`on.merge_group.<branches|branches-ignore>`** filter.
- **`issues` activity type `status_changed`** (gated by `ifversion issue-status-webhooks`, public preview), with `github.event.status` and `github.event.changes.status.from`.
- **`pull_request_target` activity types** `enqueued`, `dequeued`, `milestoned`, `demilestoned`.
- **`permissions.copilot-requests`** with `write` or `none`.
- **`github.artifacts`** and **`github.artifacts_list`** (gated by `ifversion actions-artifacts-file`), both `string` file paths.
- **`on.workflow_dispatch.inputs.<input_id>.options`** is now documented as valid only for `type: choice`, and `default` must be one of `options` for a choice input.
- **Matrix keys are case-insensitive** (new reusable note in the docs).

## 3. Required work

### 3.1 Blocker: `step-schema` parser rejects the new schema

`fetch-step-schema` throws and aborts `update`:

```
System.IO.InvalidDataException: Unsupported anyOf branch for step property.
   at GitHubWorkflowStepSchemaParser.InferFromAnyOf(...) GitHubWorkflowStepSchemaParser.cs:line 328
```

Cause: `definitions.step.properties.wait-all` changed from `"type": ["boolean", "null"]` to `"anyOf": [{"type": "boolean"}, {"type": "null"}]`. `InferFromType` maps the old form to `nullary`; `InferFromAnyOf` accepts only string branches.

The other restructured step properties do not reach `InferFromAnyOf`: `if` returns `stepIf` first, and `with` still carries `$ref: #/definitions/env`. `ParseForms` already succeeds on the new `oneOf` branches (they gained `properties` and `type` but kept `required`).

**Done.** `InferFromAnyOf` now maps an `anyOf` of exactly `boolean` and `null` to `nullary`, the same result `InferFromType` gives for `"type": ["boolean", "null"]`. Any other mix still throws, so an unrecognized upstream shape keeps failing loudly. Tests cover both spellings, the string-only case, and five unsupported mixes.

After re-fetching, `parsed/step-schema.json` and `step-schema.json` differ only in their raw hashes, and `StepSchema.g.cs` is unchanged. The upstream restructuring carried no semantic change for steps.

### 3.2 Blocker: `cache-mode` breaks the job parser after regeneration

`ExpectedKeys.g.cs` now lists `cache-mode` in `WorkflowKeys`, `JobKeys`, and `JobMappingKey` (as ordinal 0). The parser has no handling for it.

Observed with the rebuilt CLI:

| Position | Result |
|---|---|
| Job level, `cache-mode: write` | `JobMappingKeyTable` matches the key, but the `switch` in `WorkflowParser.Jobs.cs` has no case and no `default`, so the value is never consumed. The value is then read as the next key. One line produces `unexpected key "write"`, `unexpected key "10"`, `key must be string`, and `"steps" section is missing`. |
| Top level, `cache-mode: read` | Still rejected, with a self-contradicting message: `unexpected key "cache-mode" ... did you mean "cache-mode"? expected one of "cache-mode", ...` |

The released 1.7.4 CLI reports one clean `unexpected key "cache-mode"` error per occurrence. That is a false positive for a valid workflow, but the regenerated build is worse. `ExpectedKeys.g.cs` must not be committed without the parser change.

Work:

1. Update `Seiton_Parser_spec.md` (and the language spec) for `cache-mode` at both levels before production code.
2. Red tests: valid value at workflow level, on a normal job, and on a reusable-workflow call job; an invalid value; a duplicated key; a non-scalar value.
3. Parser: handle `cache-mode` in the top-level key dispatch and add the `JobMappingKey.CacheMode` case. Store the value and its location on the workflow and job AST nodes.
4. Validation: reject values outside `read`, `write`, `write-only`, `none`. See open decision D1 for expressions.
5. Hardening: add a `default` branch to the job-key `switch` that skips the value node, plus a test that every `JobMappingKey` member is handled. A future generated key then degrades to "ignored" instead of desynchronizing the parser.
6. Update `feature_matrix.md` and `docs/`.

### 3.3 `issues` activity types behind Liquid conditions are rejected

`on.issues.types: [status_changed]`, `field_added`, and `field_removed` all produce `on.issues.types contains unsupported activity type`. The docs list them inside `{% ifversion issue-fields %}` and `{% ifversion issue-status-webhooks %}` blocks. The webhook docs parser strips Liquid blocks, as `Seiton_Update_spec.md` §4.3.1 specifies. schemastore lists all three.

`field_added` and `field_removed` were already rejected before this refresh. `status_changed` is new.

The other docs parsers behave differently: the permissions parser kept `copilot-requests` (inside `ifversion copilot`) and the context-types parser kept `github.artifacts*` (inside `ifversion actions-artifacts-file`). The webhook parser is the only one that drops Liquid-gated entries.

This needs a decision (D2) because it changes §4.3.1 and makes `syntax-check` accept more input.

### 3.4 Runner labels

| Change | Effect | Work |
|---|---|---|
| `macos-14`, `macos-14-large`, `macos-14-xlarge` removed from both docs pages | `runs-on: macos-14` now warns `label "macos-14" is unknown`, the same treatment `macos-12` gets | Confirm the retirement date in the `actions/runner-images` announcement (D3). Update tests and the `docs/rules.md` examples at lines 814–834 that use `macos-14`. |
| `ubuntu-26.04`, `ubuntu-26.04-arm`, `windows-11-vs2026-arm` left public preview | Moved from `previewLabels` to `stableLabels`. `IsPreviewHostedLabel` has no consumer outside generated code, so lint output does not change. | Update two tests that assert the preview flag. |
| `xcode-27` and `xcode-27-xlarge` are now in the docs without a preview marker | Was not picked up: `GitHubDocsRunnerLabelsMarkdownParser` only accepted `ubuntu-`, `windows-`, and `macos-` prefixes, so both labels came from `supplemental-labels.json` as `previewLabels`. | **Done.** The parser accepts `xcode-` in both the supported-runners and larger-runners sections, and both entries were removed from `supplemental-labels.json`. They are now stable, which leaves `previewLabels` empty and breaks one Core test (§4). |
| `macos-latest` now maps to the macOS 26 image; `windows-latest` and `windows-2025` map to the VS2026 image | No label change | Check `docs/` text for statements about what `-latest` resolves to. |

### 3.5 Changes that work after regeneration

Verified with the rebuilt CLI; only fixtures and docs need updating.

- `permissions.copilot-requests: write` is accepted; `read` is rejected with `available values are "write", "none"`. No hard-coded scope list exists outside generated code.
- `github.artifacts` and `github.artifacts_list` resolve in expressions.
- `pull_request_target` types `enqueued`, `dequeued`, `milestoned`, `demilestoned` are accepted (1.7.4 rejects them).
- `on.merge_group.branches` / `branches-ignore` were already accepted.
- `on.image_version` with `names` / `versions` was already accepted, and unknown keys are reported.
- `workflow_dispatch` `options` on a non-choice input and a `default` outside `options` are already reported by `dispatch-inputs`.
- Matrix keys are already treated as case-insensitive (duplicate detection and `matrix.OS` lookup).
- `services: ${{ ... }}` (newly allowed by schemastore) was already accepted.

### 3.6 `cache-poisoning` rule and `cache-mode`

`CachePoisoningRule` warns when a write-capable cache action runs in a workflow with a low-trust trigger (`pull_request_target`, `workflow_run`, `issue_comment`, plus configured extras). `cache-mode` changes what that rule should conclude:

- Explicit `cache-mode: write` or `write-only` on a low-trust trigger is exactly the bypass the docs warn about. Reporting it would be a new, stricter check.
- An effective `cache-mode: read` or `none` makes the cache step unable to save. Suppressing the existing warning in that case would be a relaxation.

Both depend on the trigger-based defaults, which are documented on the dependency-caching reference page. That page is not part of any dataset today and must be read before designing this. Tracked as decision D4; it depends on §3.2 exposing `cache-mode` on the AST.

### 3.7 Minor findings

- **`WebhookTypesCSharpGenerator` formatting.** `pull_request` and `pull_request_target` now share one type list, so the generator emits a shared helper `IsPullRequestType` for the first time. The helper's closing brace was emitted as `}    }` on one line. **Done:** the generator now ends the helper with a newline, and `WebhookTypes.g.cs` was re-synced.
- **`ExpectedKeys.OnKeys` and `WorkflowDispatchInputKeys`.** Both changed (`merge_group` added; `default`, `description`, `options` added) and neither is referenced outside generated code. `WorkflowDispatchInputKeys` now equals the hand-written `workflow-dispatch-input-field` section in `WorkflowSyntaxExpectedKeysParser`. That hand-written section can be dropped in a follow-up.
- **schemastore-only differences**, recorded for reference: `issues` also lists `field_added` / `field_removed` / `status_changed`; `permissions.copilot-requests` allows only `write`; `workflowDispatchInput` is now a `oneOf` per `type`.

## 4. Test fallout

The first refresh left 32 failures: 16 in `Seiton.Update.Tests`, 16 in `Seiton.Core.Tests`. `Seiton.Tests` (443) and `Seiton.Playground.Tests` (190) passed. After step 1, `Seiton.Update.Tests` is green and 17 failures remain, all in `Seiton.Core.Tests`.

| Tests | Count | Cause | Resolution |
|---|---:|---|---|
| `GitHubWorkflowStepSchemaParserTests`, step-schema merge and fetcher tests | 14 | Parser exception (§3.1) | **Fixed** in step 1 |
| `RunnerLabelsDocs_ExtractsHostedRunnerLabels` | 1 | Asserted `ubuntu-26.04` is preview | **Fixed** in step 1: asserts stable, plus `xcode-27` |
| `MergeParsedSources_CanonicalEntries_MatchExpectedContexts` | 1 | Asserted key `jobs.<job_id>.secrets.<secrets_id>` | **Fixed** in step 1: uses `<secret_id>` |
| `RuleRegression_RunnerLabelRule_TableDriven` | 1 | `ok-macos-14` case | Replace with a supported label; add `macos-14` as an unknown-label case |
| `RunnerLabelRule_LargerRunnerLabels_NotReportedAsUnknown` | 1 | Lists `macos-14-large`, `macos-14-xlarge` | Remove both |
| `IsKnownHostedLabel_PreviewUbuntu2604Labels_AreRecognized` | 1 | Asserts preview status | Assert stable |
| `IsKnownHostedLabel_PreviewXcode27Labels_AreRecognized` | 1 | Asserts preview status; new failure caused by step 1 moving `xcode-27*` to stable | Assert stable |
| `.seiton.out` snapshot fixtures under `fixtures/schema/actionlint/testdata/{err,examples}` | 13 | Message text lists changed: job and workflow keys (`cache-mode`), permission scopes (`copilot-requests`), hosted labels (`macos-14`), `github` properties (`artifacts*`) | Regenerate after §3.2 and §3.4 land, then review the diff |

Regenerate the snapshot fixtures last. The key-list messages will change again when §3.2 lands.

## 5. Open decisions

| ID | Question | Recommendation |
|---|---|---|
| D1 | Should `cache-mode` accept a `${{ }}` expression? The docs and schema show literal values only. | Accept literals only, and report an expression as invalid until GitHub documents otherwise. |
| D2 | Should Liquid-gated `issues` activity types be accepted? | Yes: keep Liquid-gated values in the webhook docs parser so it matches the permissions and context-types parsers, and amend `Seiton_Update_spec.md` §4.3.1. This relaxes `syntax-check`, so it needs explicit approval. |
| D3 | Is `macos-14` already retired, or still in a brownout window? | If retired, keep the refreshed data as is. If still runnable, add the three labels to `supplemental-labels.json` and `deprecated-labels.json` so users get a deprecation warning instead of "unknown". |
| D4 | How should `cache-poisoning` use `cache-mode`? | Add the stricter check for explicit `write` / `write-only` on low-trust triggers. Treat suppression on `read` / `none` as a separate, explicitly approved change. |

## 6. Suggested order

1. **Update tooling** (done) — §3.1 step-schema parser, `xcode-` prefix in the runner docs parser, generator newline fix. `update` re-run end to end and confirmed to complete.
2. **`cache-mode` parser support** — §3.2, spec first. Lands together with the regenerated `ExpectedKeys.g.cs`.
3. **Data refresh commit** — all `data/sources/` and `Generated/` changes, the test updates in §4, snapshot fixtures, `docs/rules.md` examples.
4. **Liquid-gated activity types** — §3.3, after D2.
5. **`cache-poisoning` and `cache-mode`** — §3.6, after D4.

Steps 1–3 can be one PR or three, but step 3 must not merge before step 2.

## 7. Performance

Step 2 touches the workflow and job parse paths. Take a `CoreLintBenchmark` baseline for mean time and allocated bytes on `main` before starting, and compare after. One extra key in `JobMappingKeyTable` (20 → 21 entries) and one stored scalar per workflow and job should not move either number; `jobKeyFirstMark` is sized from `KeyCount` and the duplicate bitmask is a `ulong`, so neither needs resizing.

The other steps change generated lookup data or `Seiton.Update` only and do not affect the lint hot path.
