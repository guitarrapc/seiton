# Seiton Linter Specification

> This document is language-neutral — it specifies WHAT the Linter does, not HOW a specific implementation achieves it. Defines the linter contract for rule execution, lint configuration, and diagnostic processing. For C#-specific implementation details, see `Seiton_Linter_csharp_spec.md`, For Go-specific implementation details, see `Seiton_Linter_go_spec.md`. Parser and linter behavior are specified in `Seiton_Parser_spec.md` and `Seiton_Linter_spec.md`.

> **Cross-document rule**: This spec is the source of truth. When revised, also review and update `Seiton_Linter_csharp_spec.md`, `Seiton_Linter_go_spec.md` for consistency.


---

## 1. Scope

This specification defines linter responsibilities after parser output is available.

In scope:

- Rule execution model over workflow AST
- Rule traversal hooks and ordering
- Lint configuration surface
- Rule diagnostics aggregation and final output processing

### 1.1 Rule Inclusion Policy

The linter rule catalog must stay within Seiton's linting scope. Rule selection uses the following criteria.

- **Keep** rules that detect mistakes, security risks, incompatibilities, spec traps that are easy to misunderstand, or strongly deprecated APIs/features with concrete operational downside.
- **Allow as opt-in informational** rules only when the downside is still concrete and explainable, even if the rule is advisory rather than correctness-critical.
- **Exclude** rules whose value primarily depends on naming taste, readability preferences, UI presentation, alternative tool preference, or team/culture-specific style.

Implications:

- Default-on rules should normally satisfy the first category.
- Opt-in local/online rules may satisfy either the first category or the second category, but not the third.
- If a rule drifts into the third category, it should be removed rather than kept as a default or opt-in rule.

Out of scope:

- YAML structural parsing algorithms
- AST data model definitions
- Parser-level data extraction for suppression comments (linter consumes parsed suppression directives)

---

## 2. Entry Point Contract

```
Check(utf8Yaml, filePath) -> owned lint result
```

High-level behavior:

1. Classify input document kind (workflow or action-metadata) using parser classification contract (`Seiton_Parser_spec.md` §1.1.2).
2. Call parser entrypoint `Parse(utf8Yaml, filePath)` for the finalized kind.
3. If parser has fatal error or no AST for finalized kind, return parser diagnostics as lint result.
4. Build active rule set for finalized kind.
5. Traverse AST and invoke rule callbacks.
6. Collect rule diagnostics.
7. Sort, deduplicate, and filter diagnostics.
8. Return final `LintResult`.

Document-kind routing:

- If finalized kind is `action-metadata`, the linter traverses the action-metadata AST (`VisitActionMetadataPre` → `runs.steps` via `VisitStep` → `VisitActionMetadataPost`). Rules opt in via document-kind declaration; workflow-only rules are skipped for this input kind.
- Workflow inputs use the workflow traversal sequence in §4.2; action-metadata inputs do not receive `VisitWorkflowPre`/`VisitEvent`/`VisitJobPre`/`VisitJobPost`.

### 2.1. Multi-File Execution Model

`Check` processes a single file and is **safe for per-file parallel execution** under these constraints:

- Each concurrent invocation must use its own engine instance (no shared mutable state between workers).
- Diagnostics returned from each invocation must be owned by the caller (copies, not references into engine-internal storage).
- Final output order must be **deterministic**: diagnostics are aggregated in input-file order regardless of worker completion order.
- When a single file is provided, or when input is read from stdin, parallel dispatch is unnecessary; the implementation may use a sequential fast path.
- `Fix` (§8) remains **sequential-only**; it mutates files and must not be parallelized.

---

## 3. Parser/Linter Boundary

- Parser owns AST construction, expression syntax parsing, and expression-language intrinsic validation (function existence, arity, operator-local type checks).
- Linter owns rule execution, rule-originated diagnostics, and GitHub Actions context-dependent expression semantic validation.
- Linter must consume parser output and must not re-implement YAML structural parsing or expression syntax parsing.
- Rule suppression/exclusion is a linter concern and is specified in this document.

### 3.1 Expression Semantic Validation Ownership

The linter owns the following expression semantic checks via dedicated rules (primarily `expr-undefined-var`):

- Context availability validation by workflow position (which root contexts are valid at each YAML key)
- Function availability validation by workflow position (e.g., `hashFiles` at step-level only, status functions in `if:` only)
- Dynamic property existence and strictness (matrix, steps, needs, inputs)
- Workflow-site-aware type suitability (override-aware type inference)

The parser/linter integration surface includes an optional expression-artifact hook (AST, occurrence metadata, site information). When artifacts are attached to parser output, the linter consumes them without re-parsing; otherwise it falls back to its existing expression parse cache. The parser also provides expression-language intrinsic diagnostics (syntax errors, unknown functions, arity mismatches, operator-local type errors) that are independent of workflow context.

> **Implementation note**: Context-dependent expression validation (context availability, function availability, dynamic property, type suitability) is performed exclusively by the linter. The parser emits only expression-language intrinsic diagnostics. Deduplication handles any overlap in operator-local checks that both layers may emit.

---

## 4. Rule Execution Model

Canonical pass traversal sequences:

- **Workflow document:** `WorkflowPre -> Event -> JobPre -> Step -> JobPost -> WorkflowPost`
- **Action-metadata document:** `ActionMetadataPre -> Step (runs.steps) -> ActionMetadataPost`

### 4.1 Pass Hooks

A pass exposes the following callbacks:

- `VisitWorkflowPre(workflow)`
- `VisitWorkflowPost(workflow)`
- `VisitActionMetadataPre(actionMetadata)`
- `VisitActionMetadataPost(actionMetadata)`
- `VisitEvent(event)`
- `VisitJobPre(job)`
- `VisitJobPost(job)`
- `VisitStep(step)`

### 4.2 Traversal Order

**Workflow**

```
VisitWorkflowPre(workflow)
  for each event in workflow.On:
    VisitEvent(event)
  for each job in workflow.Jobs:
    VisitJobPre(job)
    for each step in job.Steps:
      VisitStep(step)
    VisitJobPost(job)
VisitWorkflowPost(workflow)
```

**Action metadata** (`action.yml` / `action.yaml`)

```
VisitActionMetadataPre(metadata)
  if metadata.Runs.Steps is present:
    for each step in metadata.Runs.Steps:
      VisitStep(step)
VisitActionMetadataPost(metadata)
```

### 4.3 Rule Contract

Rule extends pass callbacks and provides:

- `Id`
- `Name`
- `SetConfig(config)`
- `GetDiagnostics()`

Rules collect diagnostics internally during traversal and return them after traversal completes.

### 4.4 Normative Rule Catalog

All conforming implementations must include the following rule IDs in their default profile.

Column definitions:

- **Default**: `✓` = active with no config (local-AST); `✗` = opt-in only, requires `rules.<id>.enabled: true`.
- **Network**: `—` = local-AST rule, no network access required; `online` = requires network access, activated by `rules.<id>.enabled: true`.

> **Detail policy:** This table provides implementer-level behavior summaries only. For complete user-facing documentation (examples, remediation, edge cases), see [`docs/rules.md`](../../docs/rules.md).

| Rule ID | Default | Network | Required Behavior Summary |
|---|---|---|---|
| `job-structure` | ✓ | — | Validate core job shape constraints: `uses` is mutually exclusive with `steps`/`runs-on`, and each job requires either reusable-call form or executable form. |
| `reusable-workflow` | ✓ | — | Validate reusable workflow call semantics: `with`/`secrets` require `uses`, reusable-call jobs reject incompatible execution keys, and `./` or `$/` same-repository calls validate contracts when statically resolvable. The `$/` form must be `$/.github/workflows/{filename}` and is rejected for GHES targets. Only this rule reports an `@ref` suffix on a local call: an error at the suffix that says to remove it. For those calls, an explicit caller `cache-mode` (job-level, or inherited from the workflow level) caps what the called workflow may request: `read` allows `read`/`none`, `write-only` allows `write-only`/`none`, `none` allows `none`, and no value or `write` allows any. A called workflow's `cache-mode` that takes effect outside the cap is an error at the caller's `uses`, because GitHub rejects the run. A workflow-level value counts only when a job inherits it. One error is reported per call. |
| `local-action-inputs` | ✓ | — | Validate `./`, `../`, or `$/` local action `with:` inputs against parsed `action.yml`/`action.yaml`: unknown/missing/deprecated inputs, decoded `runs.using` values, description presence, env constraints, JS entry-point existence, and branding forwarding. `node12` and `node16` are errors. `node20` is a warning on GitHub Cloud and is accepted when `network.github.ghes-api-url` is configured. `node24`, `composite`, and `docker` are accepted. |
| `permissions` | ✓ | — | Validate `permissions` value domain (scalar: `read-all`/`write-all`; scopes: `read`/`write`/`none`). Warn on scalar values recommending explicit per-scope mapping. |
| `deprecated-permissions` | ✓ | — | Warn when `permissions` declares a scope GitHub has retired. Retired scopes stay valid for `permissions` because GitHub Actions still accepts them; this rule prompts their removal. |
| `popular-action-inputs` | ✓ | — | Validate known action input names against popular-action metadata. Suggest near-matches via edit distance. |
| `outdated-action-runner` | ✓ | — | Report retired Node.js runtimes for exact action names in the popular-actions catalog, including a subdirectory only when it has its own catalog entry. A major on `node16` or older is an error. A major on `node20` is a warning on GitHub Cloud, which runs these actions on Node 24. When `network.github.ghes-api-url` is configured, `node20` is accepted and older-runtime diagnostics do not assume a Node 24 fallback. The runtime of each major comes from `maxDeprecatedMajorVersion` and `maxNode20MajorVersion` (`Seiton_Update_spec.md` §4.3.4). When the runtime changed inside one major, the latest release of that major decides. Refs without a recognized major use the catalog's `runs.using`. The catalog does not resolve commit SHAs or use version comments. The rule does not check `runs.using` in standalone action metadata. |
| `unpinned-uses` | ✓ | — | Warn when remote `uses:` is not pinned to a full commit SHA; on GitHub.com accept `$/` self-repository references as implicitly bound to the running commit and validate local action resolvability. Only this rule reports an `@ref` suffix on a local action step, at the suffix: an error for `$/`, which GitHub rejects, and a warning for `./` and `../`, which GitHub reads as a workspace path that an earlier step can create (§4.5.2). Reject `$/` for GHES targets and diagnose invalid repository-escaping paths. Accept a step that the workflow dependency lockfile covers (§4.5.4). |
| `escaped-uses` | ✓ | — | Error when the decoded YAML value of a quoted step or job `uses:` differs from its source slice. The message previews the decoded value. See §4.5.5. |
| `unpinned-image` | ✓ | — | Warn when docker image references are not pinned by digest (`@sha256:<64-hex>`). |
| `dangerous-triggers` | ✓ | — | Warn when dangerous trigger events are used (built-in set plus additive config). |
| `job-permissions-required` | ✓ | — | Warn when a job omits explicit `permissions`. Auto-fix infers minimum scopes from known popular actions and keeps every workflow-level scope (§8.4). Deliberately applies to reusable-workflow call jobs too: the caller-side `permissions` caps the callee's token, so callers declare scopes matched to the callee (strict `{}` default when unknown). |
| `needs-graph` | ✓ | — | Error on invalid `needs` graph: unknown targets and circular dependencies. Reports full cycle path (see §4.5). |
| `shell-name` | ✓ | — | Error when shell names are outside the supported set for workflow/job defaults and `run` steps. Warn when the shell is not available on the OS of the `runs-on` label (`ubuntu-*` is Linux, `windows-*` is Windows, `macos-*` and `xcode-*` are macOS). |
| `runner-label` | ✓ | — | Warn on unknown runner labels and on hosted labels that GitHub has deprecated; error on conflicting OS families (including matrix-expanded labels). Recognizes bare self-hosted preset labels. `xcode-*` labels belong to the macOS family. The deprecation warning names the replacement labels and the announcement URL. It compares labels only and does not read the clock, so the same file gives the same result on any day. Trailing line breaks of a label are removed before the check (§4.5.6). |
| `runner-no-latest` | ✓ | — | Warn when moving `-latest` runner labels are used; prefer version-pinned labels. Built-in hosted labels are always detected, and `rules.runner-no-latest.fix-mapping` may add custom labels and attach replacement fixes. |
| `id-naming` | ✓ | — | Error when `job.id` or `step.id` contains invalid identifier characters. |
| `glob-pattern` | ✓ | — | Error on invalid event filter configuration: glob syntax errors, ref-name forbidden chars, path segment issues, unsupported options, and incompatible filter combinations. |
| `dispatch-inputs` | ✓ | — | Validate `on.workflow_dispatch.inputs` schema: types, required flags, choice options/defaults, boolean/number literals, duplicates, and max count. |
| `schedule-event` | ✓ | — | Validate `schedule` entries: five-field cron syntax, a minimum interval of 5 minutes, and timezone strings against IANA TZ database. See §4.5.8. |
| `workflow-call-input-default` | ✓ | — | Validate `on.workflow_call.inputs` defaults: required inputs reject defaults, type-match enforcement for boolean/number. |
| `deny-write-all` | ✓ | — | Error when workflow/job permissions use `write-all`. |
| `credentials` | ✓ | — | Warn on missing credentials for private registry images; error when `credentials.password` is a hardcoded literal. |
| `template-injection` | ✓ | — | Error when untrusted `github.event`-origin data is interpolated into `run`/`script` sinks. `env:` indirection is not flagged. |
| `unsound-contains` | ✓ | — | Detect bypassable `contains()` conditions (space-separated string lists). Error for user-controllable values; info for other contexts. Dot/bracket styles treated equivalently. |
| `bot-conditions` | ✓ | — | Warn when bot privilege checks (`==`) rely on spoofable actor contexts (name or ID). Exclusion checks (`!=`) are opt-in via `strict-detection: true` (info severity when enabled). Suppressed when a non-spoofable trigger-author context (`github.event.pull_request.user.login`/`.id`) comparison with the same literal and operator (`==` with `==`, `!=` with `!=`) is AND-conjoined. Also suppressed entirely when workflow triggers are not PR-only (e.g. push-only, schedule-only, or mixed triggers such as `push` + `pull_request` where `github.actor` is the only cross-trigger bot check). Uses generated `BotActors` dataset. |
| `expr-undefined-var` | ✓ | — | Error when expressions reference unavailable context roots. Builds strict per-job types for `matrix`, `steps`, `needs`, popular-action outputs, local action outputs, and local reusable workflow outputs. Remote reusable workflows treated as loose. |
| `run-env-context-direct-use` | ✓ | — | Error when `run:` directly references `${{ env.* }}`; shell variable expansion required (except no-expand contexts such as single-quoted shell strings and single-quoted heredocs unless strict mode is enabled). |
| `run-secrets-context-direct-use` | ✓ | — | Error when `run:` directly references `${{ secrets.* }}`; must map via `env`. Shell single-quoted no-expand contexts still emit diagnostics with manual-refactor guidance. |
| `run-inputs-context-direct-use` | ✓ | — | Error when `run:` directly references `${{ inputs.* }}` or `${{ github.event.inputs.* }}`; must map via `env` (except no-expand contexts such as single-quoted shell strings and single-quoted heredocs unless strict mode is enabled). |
| `secrets-whole-context-access` | ✓ | — | Error when an expression references the entire `secrets` context as an object rather than a specific key. |
| `checkout-persist-credentials` | ✓ | — | Warn when `actions/checkout` does not set `persist-credentials: false`. Legacy stores credentials in `.git/config`; v6+ in `$RUNNER_TEMP`. |
| `checkout-unsafe-pr` | ✓ | — | Warn when `actions/checkout` sets `allow-unsafe-pr-checkout` to `true` or to an expression in workflow steps or action-metadata composite steps. Missing, literal `false`, and other static non-`true` values are not reported. Literal `true` values are auto-fixable to `false`. |
| `artipacked` | ✓ | — | Detect credential leakage when checkout (without `persist-credentials: false`) is followed by upload-artifact with a dangerous path that can expose credentials. Covers root-like, parent-directory, workspace-expression, and `_temp` glob paths. Error for non-v6+ checkout; warning for v6+ parent-directory uploads reaching `$RUNNER_TEMP`. Legacy `.git` exclusions must exclude every reachable `.git/config`; v6+ suppression requires a recursive runner-temp subtree exclusion rather than a bare or shallow `_temp` exclusion. Independent of `checkout-persist-credentials`. |
| `background-steps` | ✓ | — | Validate `wait` / `cancel` references to background step ids (existence, forward-reference order, and background eligibility). Warn when more than 10 background steps may run concurrently in a job. Workflow jobs only. Case-insensitive id matching. Peak counting uses constant `if:` folding; non-constant conditions are excluded from the concurrent count. |
| `known-vulnerable-actions` | ✗ | `online` | Error when `uses:` resolves to known vulnerable action versions. Not active yet: Seiton has no advisory source, so the rule reports nothing (§4.5.7). |
| `impostor-commit` | ✗ | `online` | Error when the commit that a `uses:` runs (a SHA as written, or the locked commit of a step that `actions.lock` covers) is missing from the repository, or is in the history of no branch or tag (fork-origin impostor detection). A lookup that cannot decide reports nothing (§4.5.7). |
| `ref-confusion` | ✗ | `online` | Error when a symbolic ref in `uses:` is ambiguous (same name in tag and branch namespaces). Checks the ref as written, also for a locked step. |
| `stale-action-refs` | ✗ | `online` | Warn when the commit that a `uses:` runs (a SHA as written, or the locked commit) is not the commit of any current tag. Not reported when the tag list is incomplete, or when `impostor-commit` is enabled and reports the commit. |
| `deny-read-all` | ✓ | — | Error when workflow/job permissions use `read-all`. |
| `deny-inherit-secrets` | ✓ | — | Error when reusable-workflow call jobs use `secrets: inherit`. |
| `job-timeout-minutes-required` | ✓ | — | Error when executable jobs omit `timeout-minutes`. |
| `github-app-token-inputs` | ✓ | — | Error when `actions/create-github-app-token` is missing permission-limiting or repository-limiting inputs. |
| `workflow-secrets` | ✓ | — | Error when workflow-level `env` assigns `secrets.*`/`github.token` in multi-job workflows. |
| `job-secrets` | ✓ | — | Error when job-level `env` assigns `secrets.*`/`github.token` in multi-step jobs. |
| `action-shell-is-required` | ✓ | — | Error when a composite action `run` step omits explicit `shell`. |
| `cache-poisoning-trigger` | ✓ | — | Warn when write-capable `actions/cache` steps, or an explicit `cache-mode: write` / `write-only`, appear in workflows with low-trust triggers that can run on the default-branch cache scope (built-in set in §5.8.4). |
| `self-hosted-runner-trigger` | ✓ | — | Warn when self-hosted runners are used with untrusted triggers. |
| `unredacted-secrets` | ✓ | — | Warn when secret-derived env vars are printed without redaction-safe handling. |
| `secrets-outside-env` | ✓ | — | Warn when `secrets.*` is referenced in non-`env` sinks (`if`, `uses`, reusable call inputs). |
| `matrix` | ✓ | — | Warn on malformed or suspicious matrix strategy configuration. |
| `env-var` | ✓ | — | Warn on risky or ambiguous environment variable naming/usage patterns. |
| `deprecated-commands` | ✓ | — | Warn on deprecated workflow commands (prefer environment-file mechanisms). |
| `if-cond` | ✓ | — | Warn on malformed, constant, or unsound `if` conditions. In a workflow file, trailing line breaks are removed before the check (§4.5.6). |
| `fake-ternary` | ✓ | — | Warn when fake ternary idioms (`cond && a || b`) are used in expressions. |
| `archived-uses` | ✓ | — | Warn when `uses:` references archived repositories. |
| `insecure-commands` | ✓ | — | Warn on unsafe command construction patterns in `run` scripts. |
| `overprovisioned-secrets` | ✓ | — | Warn when secret distribution scope is broader than required. |
| `forbidden-uses` | ✓ | — | Warn when a `uses:` reference matches a `deny` pattern and no `allow` pattern (§5.8.6). |
| `ref-version-mismatch` | ✓ | — | Warn when symbolic ref/version intent mismatches resolved commit lineage. |
| `use-trusted-publishing` | ✓ | — | Warn when publishing flows do not use trusted publishing/OIDC-based provenance. |
| `if-expr-wrapper` | ✓ | — | Warn when `if:` is missing `${{ }}` wrapper; auto-fix for single-line scalars. |
| `unsound-condition` | ✓ | — | Warn when the `if:` of a composite step in action metadata is a block scalar with a fenced expression and keeps its trailing newline (clip or keep chomping); auto-fix to `|-`/`>-`. Action metadata only (§4.5.6). |
| `unpinned-tools` | ✓ | — | Warn when known tool-setup actions use an unpinned tool version. Data-driven via `unpinned_tools.json`. |
| `concurrency-limits` | ✗ | — | Warn when workflows/jobs lack `concurrency` with `cancel-in-progress`. Skips reusable-only workflows. |

Rule set compatibility policy:

- Existing rule IDs are stable once published.
- Adding a new default rule requires this catalog to be updated in the same specification change.
- Removing or renaming a published rule ID is a breaking change and requires explicit migration guidance.
- `online` rules may be emitted by an opt-in post-lint audit entrypoint instead of the default local AST pass, but they still participate in shared rule-id, priority, suppression, and fixability catalogs.

### 4.5 Cross-Runtime Design Decisions

#### 4.5.1 Diagnostic Position Policy — `needs-graph` Cycle Detection

**Design decision**: Seiton reports cycle diagnostics at the **`needs` value position** (the specific dependency entry that closes the cycle), not at the job key position.

This is an intentional divergence from actionlint, which reports at the job key position. The rationale:

1. **Actionability**: The `needs` value is the exact YAML token the user must edit to break the cycle. Pointing at the job key requires the user to scroll down and find the relevant `needs` entry themselves, especially in large job definitions.
2. **Cycle path in message**: Seiton includes the full cycle path in the diagnostic message (e.g., `from -> to -> from`), compensating for the positional specificity by also giving the user the full picture. actionlint's message describes the cycle relationship but without a linear path representation.
3. **No natural "start"**: A dependency cycle has no inherent starting point. Reporting at the back-edge `needs` value is a deterministic choice tied to DFS traversal order, and it points to a directly editable location.

This policy applies only to cycle diagnostics. Other `needs-graph` diagnostics (unknown targets, duplicates) already report at the `needs` value position.

#### 4.5.2 Local Reference Path Resolution

**Design decision**: A local `uses:` reference that begins with `./` resolves from the repository root (DP-GITHUB-TRUTH). GitHub reads a step's `./` from the workspace, which is the checked-out repository, also in a composite action. It reads the `./` of a job's reusable workflow call from the caller's repository at the caller's commit. This applies wherever the analyzed file lives: `.github/workflows/`, `.github/actions/`, or an action directory outside `.github/`. A step's `./` in a composite action or a reusable workflow that another repository uses reads what that caller checked out. Seiton does not know the caller, so the base directory below applies to every file.

The base directory is the directory immediately above the last `/.github/` in the analyzed file path. A nested copy of a repository, for example a test fixture, keeps its own root. A file whose path has no `/.github/` uses the repository root that `$/` uses (below). A standalone file with neither uses its own directory.

The directory above `/.github/` wins over a nearer `.git`. A repository checked out or added as a submodule under `.github/` has its own `.git`, but GitHub reads `./` from the outer workspace. The exception is a checkout directory named `.github`, such as an organization's `.github` repository. There the last `/.github/` of the path is the checkout itself, so the repository root is the base.

The cost is that `./` and `$/` differ for a file under a nested `.github` directory: `./` resolves from the directory above that `.github`, and `$/` from the repository root.

A reference that begins with `../` resolves relative to the analyzed file's directory.

Lesson learned: earlier versions resolved only `./.github/` from the repository root, and every other `./` path from the analyzed file's directory. They reported `uses: ./` and `uses: ./sub` in a workflow although GitHub runs them.

A `uses:` reference beginning with `$/` resolves from the repository root on GitHub.com. The prefix is removed before filesystem lookup. Repository root discovery prefers the nearest Git worktree marker (`.git` directory or file), then falls back to the directory above `/.github/` for standalone workflow inputs. This supports composite actions stored outside `.github/` and avoids treating an unrelated nested `.github` directory as the repository boundary.

Repository-escaping paths are diagnosed rather than silently ignored. Filesystem-backed resolution also rejects a `$/` path that traverses a symbolic link, junction, or other reparse point, because lexical path normalization alone cannot prove containment. Filesystem path caches use the host filesystem's case semantics. Because GitHub.com binds valid `$/` syntax to the exact running commit, it is not subject to remote SHA-pinning diagnostics. When `network.github.ghes-api-url` targets GitHub Enterprise Server, rules report `$/` as unsupported instead.

Rules that perform filesystem-backed local resolution (`unpinned-uses`, `reusable-workflow`, `local-action-inputs`, and resolvers that depend on the same helper) share this base-directory policy.

**Still open**: `./` resolves from the directory above the last `/.github/` even when no repository contains that directory. A file reaches this when it is in a repository nested inside that `.github` directory, for example a submodule at `vendor/lib` in an organization's `.github` checkout, or a clone at `.github/repo` under a directory that is not a repository. Seiton can then report an existing path as missing. The layouts are rare, so this is not fixed.

The start of a path and the bound of the traversal guard are different:

| Prefix | Start | Bound |
|---|---|---|
| `$/` | The repository root | The repository root |
| `./` | The base of `./` (above) | The base of `./` |
| `../` | The analyzed file's directory | The base of `./` |

The bound of `$/` is the repository root because GitHub reads `$/path` from a repository at a commit, not from the workspace. The GitHub runner (`ActionManager`) chooses that repository by how the file with the reference was loaded:

| Where the `$/` step reference is | Repository and commit that `$/` reads |
|---|---|
| A step of a workflow, also a reusable workflow | The workflow file that defines the job: `job.workflow_repository` at `job.workflow_sha`. In a reusable workflow these are the called workflow's, and `github.workflow_sha` is the caller's |
| A composite action loaded as `{owner}/{repo}@{ref}` | That action's repository at the ref that loaded it |
| A composite action loaded with `$/` | The same repository and commit as the `$/` that loaded it |
| A composite action loaded with `./` | The workflow file that defines the job, as in the first row. It is not the repository that the workspace holds |

A `$/` reusable workflow call (`jobs.<job_id>.uses`) reads the calling workflow's repository at the same commit.

Seiton lints a file in its own repository, so every row reads from the repository root of the linted file. The first and last rows can differ from that when a reusable workflow or a `./` action comes from another repository; Seiton does not know the caller, as for `./`. A nested copy of a repository does not narrow `$/`.

Every rule checks the bound before it touches the disk. `unpinned-uses` reports a `./` or `../` action path outside the bound as a warning, and `reusable-workflow` reports such a workflow path as a format error. `local-action-inputs` does not read the metadata there. A JavaScript entry point (`runs.main`, `pre`, `post`) that is rooted or leaves the bound of `./` and the repository root is an error of `local-action-inputs`. The check of the bound is lexical, so a path outside is never opened.

A `./` or `../` path that is lexically inside its bound can still pass a symbolic link or junction. Such a link is accepted when its final target stays inside the bound, because a shared action linked into `.github/actions` is a normal layout. A link that leads outside is treated like a path outside: `unpinned-uses` warns that the path is a link to a path outside the repository, `reusable-workflow` reports an error, and `local-action-inputs`, the output resolvers and the JavaScript entry point check do not read through it. `$/` keeps its stricter rule and rejects every reparse point.

The link check runs before any other disk access on the path, and it never opens a link target. It walks from the bound down one entry at a time, reads the attributes of each entry and the text of each link, and checks the target text before it goes on.

Lesson learned: the first version of the link check walked up from the path and resolved each link to its final target. Both open the target, and some rules checked whether the path existed before the link check. On Windows, a link in the checkout to a UNC path still sent the user's NTLM credentials to that host, before Seiton reported the link.

Lesson learned: until 2026-12-14 only the output resolvers checked the bound of `./` and `../`. `unpinned-uses`, `reusable-workflow` and `local-action-inputs` checked whether the path existed and read the file there. `uses: .///host/share/x` resolves to the UNC path `\\host\share\x` on Windows, and a check of its existence sends the user's NTLM credentials to that host. A JavaScript entry point was used as written, so a rooted value did the same.

The guard checks each entry on the way to the file that Seiton reads, the metadata file that it selects in an action directory included. The resolvers cache results by full path, which `$/` and `./` can share, so each prefix checks its bound before the cache is read.

Lesson learned: the output resolver for local actions once checked a resolved `$/` path against the base of `./`. In a nested copy of a repository, such as a test fixture, that base is the copy. It did not read the outputs of a `$/` action outside the copy, so `expr-undefined-var` did not report a read of an output that the action does not define, while `local-action-inputs` read the same action. After that fix, the cache by full path still gave the result of a `./../..` path outside the copy to a `$/` path to the same directory, and the reverse. The reparse point check of `$/` also stopped at the action directory, so `local-action-inputs` and the output resolver read an `action.yml` that was a symbolic link to a file outside the repository.

#### 4.5.3 Expressions in Quoted Scalars

**Design decision**: a rule that parses an expression reads the decoded YAML value of the scalar, and reports the position where the text is written in the document (parser spec §2.6).

A quoted scalar can write its value with escapes: `if: 'github.ref == ''refs/heads/main'''` is the condition `github.ref == 'refs/heads/main'`. The escaped spelling and the plain spelling of one value give the same diagnostics: the same rule, the same message, and the position of the same text. This applies to `if-cond`, `if-expr-wrapper`, `expr-undefined-var`, `template-injection`, `unsound-contains`, `bot-conditions`, `fake-ternary`, `secrets-outside-env`, `secrets-whole-context-access`, `job-secrets`, `workflow-secrets`, `unredacted-secrets` (the `env` values), `background-steps` (the constant `if:` check), and the three rules for direct `env`, `inputs` and `secrets` references in `run:`.

Auto-fix:

- `if-expr-wrapper` has two forms for a quoted condition, and it picks the one that gives a valid document:
  - **Remove the quotes** and write a plain `${{ }}` scalar with the decoded value. The source text would put the YAML escapes inside the expression. This form is used only when the decoded value is valid as a plain scalar: it has no `: `, no ` #`, and no control character, and the scalar is the last token on its line.
  - **Keep the quotes** and the source text, and write `${{ ` and ` }}` inside the quotes. This form is used in every other case, and in a flow collection, where `{` and `}` are indicators.
  - A plain condition in a flow collection gets no fix, because it has no quotes that could keep the wrapper.
- **Lesson learned**: the fix removed the quotes for every quoted condition. `if: "github.ref == 'a: b'"` became `if: ${{ github.ref == 'a: b' }}`, which YAML reads as a mapping, and the file stayed broken after the run. The decoded value made more inputs reach this (`'a\x3a b'`), but the plain spelling `'a: b'` and a condition in a flow mapping had the same result before. A fix that changes the quoting of a scalar must check that the new spelling is valid where it is written.
- A fix that writes shell text into `run:` (`template-injection` and the three direct-reference rules) is not offered when the `run:` scalar has escapes. The new text would need YAML escapes of its own. The diagnostic is reported without a fix.

Limits that remain are listed in parser spec §2.6 ("Still open"). The shell context that the direct-reference rules read is also taken from the decoded value (§5.8.13).

---

#### 4.5.4 Workflow Dependency Lockfile

**Design decision**: `unpinned-uses` accepts a step that GitHub runs at a commit recorded in `.github/workflows/actions.lock`. GitHub states that SHA pinning in the workflow file is no longer necessary for such workflows, and the lockfile also covers transitive actions, which a SHA in the workflow does not.

A step is **covered** when all of these hold:

- The file is directly in `.github/workflows/` of its repository, and the lockfile is at `.github/workflows/actions.lock` of the same repository. Repository root discovery is that of `$/` (§4.5.2).
- The lockfile lists the workflow under its repository-relative path (case-sensitive). Such a workflow is **onboarded**. The path has the names on disk, also when the file was given in another case on a file system that ignores case.
- The workflow's entry lists `owner/repo@ref` for the step, and `dependencies` has an entry for that key. The lookup uses the source slice and skips references whose decoded value differs from that slice (§4.5.5). For example, `github/codeql-action/init@v4` is looked up as `github/codeql-action@v4`. Owner and repository ignore ASCII case. The ref is case-sensitive.
- The value is exactly `owner/repo[/path]@ref`. A second `@`, `${`, surrounding white space, an empty, `.`, or `..` segment, a segment with a character outside ASCII letters, digits, `.`, `_`, and `-`, and the path of a workflow file are never covered. Without this condition, some of these values would match the entry of another action, because the lookup ignores the path.

Not covered: reusable workflow calls, local actions, and container images. GitHub does not lock them.

Action metadata is also not covered. An onboarded workflow that calls the action needs a lockfile entry for each ref in it, but workflows that are not onboarded run the ref as written. The rule therefore reports the step. It does not rewrite a ref that the lockfile records for any workflow, because an onboarded caller would need an entry for the SHA. `gh actions-lock` adds no entries for an action that the workflow calls as `./`.

| State of the file | `unpinned-uses` for a step that is not SHA-pinned | SHA pin remediation (§12) |
|---|---|---|
| Onboarded workflow, step covered | Not reported (info in verbose mode) | — |
| Onboarded workflow, step not covered | Reported. The message says that the step is not covered for the workflow, and the help names the command that locks it | Not offered |
| Action metadata, ref recorded for any onboarded workflow | Reported. The message says that the lockfile records the ref, and the help says how to pin it together with the lockfile | Not offered |
| Workflow or action metadata, lockfile cannot be used | Reported. The message says so, and the help gives the reason | Not offered |
| Workflow that is not onboarded, or no lockfile | Reported. The help also names the command that locks the workflow | Offered |
| Action metadata, other ref | Reported | Offered |
| Workflow that is not directly in `.github/workflows/` | Reported | Offered |
| GitHub Enterprise Server, stdin, Playground without lockfile content, or other input without repository context | Reported | Offered |

**Lockfile given as content.** Input without a repository, such as the Playground, can give the lockfile content in place of the file. Seiton then reads no lockfile from disk, and the states, reports, and remediation are those of the table above. The file path is repository-relative. A workflow is directly in `.github/workflows/` when its path is `.github/workflows/<name>` (case-sensitive, `\` read as `/`), and other workflow paths are as without repository context. Action metadata uses the content at any path. The content is checked as in "Accepted lockfiles", except for the conditions of a file on disk (its name, reading it, and links). GitHub Enterprise Server ignores the content, as it ignores the file.

A remote reference that no lockfile entry can cover, such as one of the forms above or a ref that a pin cannot have (see "Accepted lockfiles"), gets no command that locks it. This is about values that the remote-reference check accepts. Other values get its error. In an onboarded workflow the help says that Seiton does not match the form with the lockfile. When the lockfile cannot be used, the help has the advice for the lockfile instead.

Pin remediation for step action refs is withheld because GitHub looks an action up by its ref. Replacing a locked tag with its SHA requires an entry keyed by that SHA. An unusable lockfile leaves the recorded refs unknown, so Seiton withholds pin remediation for step action refs in that case as well.

**Accepted lockfiles.** Seiton checks the lockfile structure against the v0.0.2 and v0.0.3 schemas in `github/actions-lockfile`. The version is checked before the fields, so a lockfile of another version is reported by its version and not by a field that the version does not share. A character condition, or a problem that Seiton meets while it looks for the version, is reported instead. For symbolic keys, `ref` must match the key's ref. For full-SHA keys, `ref` must be nonempty and `commit` must match the SHA. A dependency with a `hostname` other than `github.com`, or with a full-SHA key whose `ref` is the same SHA, does not cover a step. Each of these makes the whole lockfile unusable:

- Invalid YAML or nesting deeper than 8 levels, an unknown or duplicate key, a missing required field, an invalid commit digest, ID, or hostname, or an unsafe workflow path.
- A pin that is not `owner/repo@ref`, or a ref that GitHub does not accept in a lockfile: not a valid Git ref name, starting with `-` or `refs/`, or in the form of `git describe` output. The ref of a pin can also be a full SHA, and it must not contain `@`. The `ref` of a full-SHA key must not be another full SHA.
- A quoted ID, or a `version`, `ref`, `commit`, `owner_id`, `repo_id`, or `hostname` value that is not on the line of its key.
- A YAML tag, anchor, alias, merge key, or directive, a flow mapping that starts a line, or more than one document.
- Invalid UTF-8, a control character, U+2028, U+2029, or a byte order mark after the start. The only control characters allowed are LF and CRLF line breaks, so a tab, a lone CR, and NEL are not. Some of these characters are not valid YAML, and YAML parsers read the others in different ways, so another parser could see other content.
- A size above 1 MiB, a file that cannot be read, or a path through a symbolic link or another reparse point.

A file that is not named exactly `.github/workflows/actions.lock` on disk is not a lockfile.

Not verified: that the commit exists, that it is reachable from its ref, the recorded owner and repository IDs, and that the dependency graph has no cycle. `gh actions-lock --verify` or GitHub checks each of these.

**Suggested command.** Seiton never writes the lockfile and never runs `gh actions-lock`. The lockfile is defined as generated by that tool only, and the format is still before v1.0.0.

- No lockfile: `gh actions-lock`, on the first step that is not SHA-pinned and that an entry can cover, in each workflow directly in `.github/workflows/`.
- Workflow not onboarded: the command with the workflow path, on the same step. The command without arguments onboards every workflow, and a repository may adopt lockfiles gradually.
- Onboarded workflow, step not covered: the command with the workflow path, on every report. Suppression can remove any of the reports.
- Lockfile cannot be used, on every report: `gh actions-lock --verify`. A newer version gets the advice to update Seiton instead. Version v0.0.1 gets the command with the workflow path, or with `WORKFLOW_PATH` for action metadata, because `gh actions-lock` accepts that version and upgrades it only when it writes the file.
- Action metadata, ref recorded: the command with `WORKFLOW_PATH`, on every report. Seiton does not know which workflows call the action.

A workflow path with a character outside ASCII letters, digits, `.`, `_`, `-`, and `/` is also replaced by `WORKFLOW_PATH` in the command, because the command is meant to be copied into a shell.

**Online rules.** For a step that the lockfile covers in an onboarded workflow, `impostor-commit` and `stale-action-refs` check the locked commit, because GitHub runs it. `ref-confusion` checks the ref as written (§4.5.7).

**Known limits.** Any configured `network.github.ghes-api-url` is treated as GitHub Enterprise Server, so GitHub Enterprise Cloud with data residency gets no relaxation. The online rules do not check a SHA-256 locked commit.

#### 4.5.5 Escapes in `uses:`

**Design decision**: rules compare the source slice of `uses:`. `escaped-uses` reports a quoted step or job `uses:` when the decoded YAML value differs from that slice. When the parser can represent the decoded value as a source subslice, the slice already equals the value and this rule does not report it (parser spec §2.6).

- A `uses:` has no reason to have an escape. Every valid reference can be written without one. An escape only hides the reference that GitHub runs: `"\x65vil-org/a@<sha>"` runs `evil-org/a`. A reviewer, `grep`, and the other rules see `\x65vil-org`, so `forbidden-uses` with `deny: evil-org/*` does not match it.
- A position found in the decoded value needs to be mapped back to the source before a rule can highlight or edit it (parser spec §2.6). The dedicated diagnostic highlights the source slice and previews its decoded value.
- The message shows a preview of the YAML value. It uses `\xHH`, `\uHHHH`, or `\UHHHHHHHH` for control, format, line separator, and paragraph separator characters. It also escapes literal backslashes and apostrophes to preserve the meaning of the quoted preview. If only a prefix fits, the message ends with `(truncated)`.
- No fix. A fix would write the YAML value in place of the source text, and the user must confirm that the value is the reference they intend to run.
- Not reported: a plain scalar on several lines, because its line break is a space, which a valid reference does not have. An escape that the YAML parser rejects, such as `\/`, makes the file fail to parse.

**Pinning and lockfiles.** When the source slice differs from the decoded value, `unpinned-uses` requires the reference to be rewritten before it offers network pinning or lockfile remediation. A source slice with escapes can name a different ref from the YAML value, so it cannot establish lockfile coverage.

#### 4.5.6 Trailing Line Breaks of `if:` and `runs-on:`

**Design decision**: in a workflow file, rules remove the trailing line breaks of an `if:` value and of a static `runs-on:` label before they check it. In action metadata, the `if:` of a composite step is checked with its line breaks.

GitHub behaves this way (verified on GitHub 2026-12-07):

- Workflow file: GitHub removes the trailing line breaks of `if:` and `runs-on:`. A job or step with `if: |` and `${{ false }}` on the next line is skipped. `runs-on: |` with `ubuntu-24.04` on the next line starts the job.
- Action metadata: the runner keeps the trailing line break of a composite step `if:`. `if: |` with `${{ false }}` makes the condition the string `"${{ false }}\n"`, which is not empty, so the step runs.

Consequences:

- `if-cond` checks a workflow `if: |` value as if it were written `if: |-`. A constant falsy expression is reported as always false. For any block scalar, the diagnostic is on the `if:` line, whatever the chomping indicator, header comment, tag or anchor, so that `disable-next-line` above `if:` suppresses it. It points to the block indicator when the indicator is on that line, and to the `if` key when the indicator is on a line below. `unsound-condition` uses the same position, and its fix edits the indicator wherever it is. Other values are reported at the scalar content.

**Lessons learned (block scalar position):** `if-cond` first scanned backward from the content for `|` or `>`, and only when the value ended in LF. A strip-chomped value (`|-`), a value at the end of the file, and a header comment (`| # note`) were then reported at the content line, and the documented `disable-next-line` above `if:` did not suppress them. Both rules now find the `:` that YAML reads as the value separator, past the key text (plain or quoted), blanks, line breaks, and comments: an explicit key (`? if`) has it on a later line, and a comment after the key can hold `: |`. From there they read forward past blanks, line breaks, comment lines, and any tag or anchor, to the indicator. Reading forward stops before a header comment, which can also hold `|` or `>`. A first version of the forward search stopped at the end of the key line, so an indicator on the line below `if:` was missed. Reading backward had found it.
- `unsound-condition` applies to action metadata only.
- Only line breaks are removed, together with the indentation of the empty lines between them. A space or tab after the last text stays, because GitHub keeps it: `if: "${{ x }} "` and the label `"ubuntu-24.04 "` are still reported.
- `runner-label`, `runner-no-latest`, and `self-hosted-runner-trigger` remove the line breaks of each static label, in the scalar form and in each sequence item. GitHub was run with the scalar form only. Labels that come from a matrix are not changed.
- The `runner-no-latest` fix preserves trailing line breaks in the source. The rule warns without editing labels in a job that uses an anchor or an alias (§8.5).
- This is an intentional divergence from actionlint, which reports a workflow `if: |` with a fenced expression as always true.

**Still open**: in a workflow file, a trailing line that holds only spaces is removed with the line breaks, even when it is indented deeper than the block scalar. YAML keeps such a line as text, so GitHub reads `${{ x }}\n   ` or the label `ubuntu-24.04\n   `. `if-cond` and the label rules report nothing for it. `unsound-condition` in action metadata already treats such a line as text and offers no fix. The input is rare, so it is not fixed. Nothing was run on GitHub for this case.

#### 4.5.7 Online Rules

**Design decision**: when the config enables `impostor-commit`, `ref-confusion`, or `stale-action-refs`, `check` and `fix` read every remote `uses:` reference through the GitHub API before the lint that reports on them. The rules then report during the lint, so their diagnostics take severity overrides, inline suppression, exclusions, and sorting like any other rule. Without the resolved data, an online rule reports nothing. `known-vulnerable-actions` alone sends no request, because it has no data to read (Advisories, below).

- One lookup per `owner/repo@ref`, shared by all files of the run. A fix can write a new ref, such as a pinned SHA. Its lookup runs before the final lint of that file.
- `check` lints the content that the lookup step read. A file that changes during the run cannot bring in a ref that no lookup resolved, because a missing report must not look like a clean result.
- `fix.pinning.ignore-actions` matches the ref as written. A matched reference is not looked up, and no online rule reports on it. Another step that needs the same reference still gets it: a step locked to a commit is checked even when the same commit written as a SHA elsewhere is ignored. The result does not depend on the order of the steps.
- `network.on-error: skip` leaves a reference that failed unchecked and prints a warning with the count. A missing report must not look like a clean result. `fail` stops the run with a fatal error at the first failure: the lookups in flight are canceled, and no other lookup starts.
- `network.timeout-seconds` limits each request. A lookup of several requests can take longer in all.
- With `network.github.ghes-fallback`, the host is decided once per repository: GHES, or github.com when GHES answers 404 for the repository. One result never combines the answers of the two hosts, so a branch on GHES and a tag of the same name on github.com are not reported as `ref-confusion`.

**Which commit.** `impostor-commit` and `stale-action-refs` check the commit that GitHub runs:

- A SHA as written.
- For a step that the lockfile covers in an onboarded workflow (§4.5.4), the locked SHA-1 commit. The message names `.github/workflows/actions.lock`.

`ref-confusion` checks the ref as written, also for a locked step, because the ref decides which commit the next lock records.

This is an intentional divergence from zizmor 1.33, which skips `impostor-commit` and `ref-confusion` for a locked step. The lockfile is a file in the repository, and a change can lock any commit. A symbolic ref is not a commit, so a step that is not locked gets no commit check.

**Reachability.** `impostor-commit` reports a commit that the repository's object storage has but that no branch or tag contains. GitHub serves such a commit when a fork pushed it. Seiton asks, cheapest first:

1. Is the commit the commit of a tag, or the head of a branch?
2. GitHub's web lookup of the branches and tags that contain the commit. This lookup is for a repository on github.com only (also one that `ghes-fallback` reads from github.com), sends no token, and is not part of the REST API. Any failure, a timeout included, leaves it undecided.
3. Does the default branch contain the commit? (compare API)

Only step 2 can show that no branch or tag contains the commit. When no step decides, the rule does not report. A commit that is not the head of a branch, in a private or GitHub Enterprise Server repository, and not on its default branch, stays undecided.

**Tags.** Seiton reads at most 1,000 tags of a repository. When the repository has more, `stale-action-refs` does not report a commit that it did not find among them, unless no branch or tag contains the commit.

**`stale-action-refs` and `impostor-commit`.** A commit that the repository does not have, or that no branch or tag contains, is no tag's commit. `impostor-commit` reports it as an error. When `impostor-commit` is enabled, `stale-action-refs` does not report it again. When it is disabled, `stale-action-refs` reports it, so that enabling only `stale-action-refs` does not hide the commits that are furthest from a tag.

**Advisories.** `known-vulnerable-actions` has no advisory source yet. It is accepted in the config, reports nothing, and sends no request.

#### 4.5.8 Cron Expressions of `schedule`

**Design decision**: `schedule-event` reads a cron expression as GitHub documents it: POSIX cron with five fields, steps, and the names JAN-DEC and SUN-SAT. It compares the times in the expression and reports an interval under 5 minutes, the shortest that GitHub supports.

**Syntax**

- A step after one value runs to the end of the field: `20/15` in minutes is 20, 35, and 50.
- Names are valid only in the month and day of week fields.
- Day of week is 0 to 6, and 7 is invalid. Other cron tools read 7 as Sunday, so the message says that Sunday is 0.
- Each item of a list must have a value, so `1,` is invalid.

GitHub does not describe the last two cases as errors. They follow from its documented range and from the POSIX grammar, and GitHub's editor tooling (`actions/languageservices`) rejects both.

**Days.** The month must always match. When day of month and day of week are both restricted, a day that matches either one matches. When one of them is unrestricted, only the other one counts. A field is unrestricted when an item of its list is `*` or `*/1`. `1-31`, `*/2`, and `2-30/2,*/2` are restricted, whatever days they cover. GitHub does not describe how the fields combine. The rule takes the either-one behavior and the test on the written `*` from POSIX. The rest is a choice: POSIX has no steps and no `*` in a list, and its text read literally makes `* 2 1` match every day of February and every Monday of the year, where this rule reads Mondays in February.

**Interval**

- The interval is the shortest one between any two times, also across an hour, midnight, the end of February in common and leap years, and the turn of the year. The message gives the interval and the minimum.
- An expression that never matches a date, such as `0,3 0 30 2 *`, has no interval and is not reported.
- `timezone` is not applied. GitHub moves a time that a daylight saving change skips to the next valid time. When this makes an interval shorter than in the expression, the shorter interval is not counted.

**Still open**: a step larger than the field, such as `*/60` in minutes or `*/24` in hours, is accepted and matches only the first value. GitHub's documentation gives no limit for a step, but its editor tooling rejects a step outside the range of the field. Nothing was run on GitHub for this case.

## 5. Lint Configuration Contract

Current baseline contract:

- Input YAML bytes and file path are available to rules through lint configuration.
- Rule-level option model (enable/disable/severity override) is supported by contract and may be partially implemented per runtime.

Exclusion/suppression contract:

- Rule exclusion is supported by:
  - configuration file rules
  - inline comment directives
- CLI-based exclusion is not part of Seiton's linter contract.

Default behavior and simplicity requirements:

- Full config is never required. All top-level config sections are optional.
- A minimal config containing only keys users want to change must be accepted.
- Omitted keys use built-in defaults.
- Unknown top-level keys/unknown rule IDs are configuration errors.
- Empty config file is valid and equivalent to default behavior.

Default values:

| Setting | Default |
|---|---|
| `rules.<rule-id>.enabled` | `true` (local-AST rules); `false` (online rules) |
| `rules.<rule-id>.severity` | rule-defined default |
| `rules.<rule-id>.<rule-specific-key>` | empty / no additions (see §5.8) |
| `exclusions` | empty |
| `fix.defaults.job-timeout-minutes` | not set (no timeout auto-fix attachment) |
| `fix.pinning.enable-network` | `false` |
| `fix.pinning.min-age-days` | `14` |
| `fix.pinning.exclude-branches` | `main`, `master` |
| `fix.images.enable-network` | `false` |
| `fix.images.exclude-images` | includes `scratch` |
| `fix.images.exclude-tags` | `latest` |
| `network.on-error` | `skip` |
| `network.timeout-seconds` | `30` |
| `network.max-concurrency` | `min(4, logical processor count)` (at least **`1`**) |
| `network.github.ghes-api-url` | empty (github.com only) |
| `network.github.ghes-fallback` | `false` |
| `output.sort-order` | `location` |

Token resolution order (`SEITON_GITHUB_TOKEN` → `GITHUB_TOKEN`) is hardcoded and not configurable. This prevents malicious config files from redirecting token resolution to unintended environment variables.

### 5.1 Rule Identifier Contract

- Rule identifiers must use semantic IDs (kebab-case, e.g. `job-permissions-required`) as the sole accepted format in configuration and inline directives.
- Any non-semantic or unknown rule ID in config or inline directives is a configuration error.

### 5.2 Priority and Precedence

When both config and inline directives apply, precedence is fixed as follows:

1. Inline comment directive (highest)
2. Configuration file exclusion rule
3. Default rule behavior (lowest)

No CLI precedence level exists for exclusion.

### 5.3 File-Level Exclusion (Configuration)

Configuration file may define file-targeted exclusion entries with path globs.

- Path separator is normalized to `/` before matching.
- Glob matching is case-sensitive.
- Glob base is repository root (workspace root containing the analyzed file).
- Exclusion entries may include optional `jobs` condition (see §5.4).
- An exclusion entry with `file` only (both `rules` and `jobs` omitted, or `rules: ["*"]` with no `jobs`) suppresses the entire file's workflow diagnostics, including parser diagnostics.
- Exclusion entries that specify `rules` and/or `jobs` suppress only matching rule diagnostics; parser diagnostics remain visible.
- Configuration diagnostics raised while normalizing `rules` or `exclusions` are never suppressed, even when a file-level exclusion matches.

### 5.4 Job-Level Exclusion (Configuration)

- Job scoping uses `job.id` only via the `jobs` list field.
- Job `name` is not a matching key for exclusion.
- For reusable workflow call jobs (`uses:` at job level), matching is evaluated only against the caller workflow job in the current file.
- Seiton does not traverse into the referenced reusable workflow file for caller-file exclusion matching.
- When validating `jobs` entries in configuration, unknown `job.id` checks apply **only while linting a workflow file whose path matches the exclusion `file` glob**. Exclusions targeting other files must not produce configuration errors on unrelated workflows.
- Configuration diagnostics for invalid exclusion `jobs` entries report against the configuration file path when available.

### 5.5 Inline Exclusion Directive

Inline suppression supports file/job/step/next-line scopes.

- `disable-next-line` applies only to the immediately following YAML line.
- `disable-step` applies to diagnostics inside the next step item in the same `steps` sequence. Blank lines, non-`seiton` comments, and other inline suppression directives between the directive and the step item are ignored. Any intervening YAML content makes the directive invalid. The scope ends before the next line that is not blank, is not a comment, and is not indented more than the `-` of the step item, but not before the last line of the range of the step. A comment line at or left of the `-` does not end it. A continuation line of a double-quoted scalar at the indent of the `-` can end the scope early. YAML 1.2 does not allow such a line, so this case is not handled (DP-REALISTIC).
- `disable-job` applies to diagnostics inside the specified `job.id` scope.
- `disable-file` applies to all diagnostics in the current workflow file.

Inline suppression has the following constraints.

- A directive can target one or multiple rule IDs.
- Multiple rule IDs may be separated by commas and/or ASCII whitespace (spaces or tabs); semantic IDs (kebab-case) are required per §5.1.
- `disable-step` requires at least one rule ID. If no following step item exists in the same `steps` sequence, implementations must report a configuration diagnostic against the directive.
- `disable-step` is available for workflow steps and composite action steps. It is inline-only; configuration exclusions do not define step-level scope.

Inline directive format:

```
# seiton: disable-next-line job-permissions-required
# seiton: disable-step unredacted-secrets
# seiton: disable-job build job-permissions-required,credentials
# seiton: disable-file dangerous-triggers,job-permissions-required
```

Use `disable-step` when a diagnostic belongs to a step as a whole or may be reported inside a multi-line `run:` block. Use `disable-next-line` only when the rule reports on a specific YAML key line.

**Lessons learned (disable-step scope):** The scope first ended where the range of the step ended. That range covers one key or value of the step, such as the `run:` value, and the range of a block scalar ends on its first line. So a diagnostic on a later line of a block scalar `run:`, or on a key after the value such as `if:`, was not suppressed. The scope now ends where the step item ends: before the next line that is not indented more than the `-` of the item.

**Lessons learned (disable-step target):** The step item was first found by walking up from the first line of the range of the step. When that line started with `-`, it was taken for the step item. This happened for a `wait:` step with a block sequence of targets, whose range is its first target, and for a block scalar `run:` whose first line starts with `-`. The directive was then reported as having no following step item, and nothing was suppressed. The step item is now found from the first key of the step: only blanks, comments, properties (`&`, `!`), and the explicit key indicator `?` may stand between the dash and the key. A line that only starts with a property, such as `&anchor steps: [`, also has a key, so it ends the search. A `{` also ends it, because a step in a flow sequence has no dash, and the lines above it can be lines of quoted scalars that start with `-`. A search that walks up with an indent limit took other dashes for the step item, such as a label of `runs-on` above steps in a flow sequence, and it missed a dash that is one space less indented than the key, or at the indent of the key in a flow mapping. For a key that is an alias, the position of the alias is used, because its own position is where its anchor is. When no dash is found this way, as for a step in a flow sequence or a step read through an alias, the search from the range is used as before. The range of the step does not change, because the rules report at it.

Non-normative note: parsers may allow optional spaces after commas and repeated separators (comma plus whitespace), but normalized output must preserve rule-id matching behavior.

### 5.6 Audit Metadata Policy

- Suppression reason text is optional and not required by contract.
- Expiration (`expires`) is not required by contract.
- Implementations may support optional metadata fields, but must not require them for valid exclusion entries.

### 5.7 Rule Configurability Policy

All rules are fully configurable by the user.

- All rules are disableable by user configuration.
- All rules allow user-specified severity override via config.
- Severity order is `Error > Warning > Info`.

### 5.7.1 Default Severity Criteria

Each rule's default diagnostic severity is determined by the following criteria. When a user config provides `rules.<rule-id>.severity`, that override applies to **all** diagnostics from the rule regardless of these criteria.

| Severity | Criteria | Examples |
|---|---|---|
| **Error** | The workflow will **fail at runtime** or violates a hard correctness constraint, has **no limit on its cost**, has an **exploitable vulnerability** (injection, credential misuse), or has content that **weakens security by itself** (`write-all`, `secrets: inherit`, a plaintext password). The user must fix this to have a working/safe workflow. | Invalid job structure, unknown needs target, undefined variable, deprecated runtime that will fail, missing `timeout-minutes`, template injection, `permissions: write-all`. |
| **Warning** | The workflow runs. The construct becomes a **risk only together with other conditions**, or it lowers reliability or maintainability. | Unpinned action refs, missing explicit permissions, dangerous triggers, deprecated commands. |
| **Info** | **Informational notice** with no correctness or security impact. Emitted only in verbose/observability contexts. | Suppression acknowledgements, ignored-action notifications. |

**Design decision**: a security rule can have either severity. It is Warning when the construct becomes a risk only together with other conditions. For example, an unpinned action is a risk when its upstream is compromised.

- `job-timeout-minutes-required` is Error. Without `timeout-minutes`, the GitHub default of 360 minutes applies. A job that hangs keeps a runner for that time, and that time can be billed.
- `concurrency-limits` is Warning, and opt-in. Whether a run can be cancelled or must wait depends on what the workflow does. Seiton cannot decide this from the document, so it cannot state that a missing `concurrency` is a problem.
- `insecure-commands` and `overprovisioned-secrets` are Warning. A user can write these constructs on purpose, and the construct alone does not weaken security.

**Mixed-severity rules**: Some rules emit diagnostics at different severities depending on the specific condition detected within a single rule. For example, `permissions` emits Error for invalid values but Warning for overly-broad valid scalars. When a user overrides severity via config, the override applies uniformly to all diagnostics from that rule. An info diagnostic that only `--verbose` emits does not make a rule mixed. For this reason, `forbidden-uses` is Warning.

### 5.7.2 Per-Rule Default Severity

The following table defines the normative default severity for each rule. Implementations must emit diagnostics at these levels when no user override is configured.

| Rule ID | Default Severity | Notes |
|---|---|---|
| `job-structure` | error | |
| `reusable-workflow` | error | |
| `local-action-inputs` | mixed | error (invalid/missing inputs, invalid metadata, `runs.using: node12` or `node16`), warning (deprecated inputs, `runs.using: node20` on GitHub Cloud) |
| `permissions` | mixed | error (invalid values), warning (overly-broad valid scalars) |
| `deprecated-permissions` | warning | |
| `popular-action-inputs` | warning | |
| `outdated-action-runner` | mixed | error (runtime is `node16` or older), warning (runtime is `node20` on GitHub Cloud) |
| `unpinned-uses` | mixed | error (invalid Docker ref format), warning (unpinned SHA), info (ignored-action and locked-action verbose) |
| `escaped-uses` | error | |
| `unpinned-image` | warning | |
| `dangerous-triggers` | warning | |
| `job-permissions-required` | warning | |
| `needs-graph` | error | |
| `shell-name` | mixed | error (invalid shell name), warning (shell-OS incompatibility) |
| `runner-label` | mixed | warning (unknown labels, deprecated labels), error (conflicting OS families), info (additional-known-label verbose) |
| `runner-no-latest` | warning | |
| `id-naming` | error | |
| `glob-pattern` | error | |
| `dispatch-inputs` | error | |
| `schedule-event` | error | |
| `workflow-call-input-default` | error | |
| `deny-write-all` | error | |
| `credentials` | mixed | warning (missing credentials), error (plaintext password) |
| `template-injection` | error | |
| `unsound-contains` | mixed | error (user-controllable values), info (other contexts) |
| `bot-conditions` | mixed | warning (equality checks). info (inequality/exclusion checks) only when `strict-detection: true`. Suppressed entirely when AND-conjoined with non-spoofable trigger-author context, when no workflow trigger provides PR context, or when any non-PR trigger is present (mixed-trigger workflows). |
| `expr-undefined-var` | error | |
| `run-env-context-direct-use` | error | |
| `run-secrets-context-direct-use` | error | |
| `run-inputs-context-direct-use` | error | |
| `secrets-whole-context-access` | error | |
| `checkout-persist-credentials` | warning | |
| `checkout-unsafe-pr` | warning | |
| `artipacked` | mixed | error (legacy checkout credentials exposed via hidden files), warning (v6+ $RUNNER_TEMP risk only). Unknown checkout refs (for example SHA pins, branch refs, or arbitrary non-semver tags) conservatively assume both risks; unknown upload-artifact refs conservatively assume hidden-file behavior is not statically known. |
| `background-steps` | mixed | error (unknown/forward/non-background `wait`/`cancel` references); warning (more than 10 concurrent backgrounds in a job). |
| `known-vulnerable-actions` | error | online |
| `impostor-commit` | error | online |
| `ref-confusion` | error | online |
| `stale-action-refs` | warning | online |
| `deny-read-all` | error | |
| `deny-inherit-secrets` | error | |
| `job-timeout-minutes-required` | error | |
| `github-app-token-inputs` | error | |
| `workflow-secrets` | error | |
| `job-secrets` | error | |
| `action-shell-is-required` | error | |
| `cache-poisoning-trigger` | warning | |
| `self-hosted-runner-trigger` | warning | |
| `unredacted-secrets` | warning | |
| `secrets-outside-env` | warning | |
| `matrix` | warning | |
| `env-var` | warning | |
| `deprecated-commands` | warning | |
| `if-cond` | warning | |
| `fake-ternary` | warning | |
| `archived-uses` | warning | |
| `insecure-commands` | warning | |
| `overprovisioned-secrets` | warning | |
| `forbidden-uses` | warning | |
| `ref-version-mismatch` | warning | |
| `use-trusted-publishing` | warning | |
| `if-expr-wrapper` | warning | |
| `unsound-condition` | warning | |
| `unpinned-tools` | warning | |
| `concurrency-limits` | warning | opt-in |

### 5.8 Rule-Specific Configuration

Selected rules accept rule-specific configuration keys within the `rules.<rule-id>` section, in addition to the shared `enabled` / `severity` keys.

- Rule-specific keys are defined per rule ID. Unknown keys for a given rule ID are configuration errors.
- Where a rule accepts an additive list, merge behavior is set union (`effective = built-in U user-provided`) with deterministic deduplication.
- Duplicate entries after normalization are ignored.
- Invalid entries must produce configuration error with enough location/context for users to fix input.
- Extension never removes built-in defaults. The exception is `forbidden-uses` `deny`: a non-empty list replaces the built-in list (§5.8.6).

Non-normative example configuration shape:

```yaml
rules:
  dangerous-triggers:
    events:
      - issue_comment
      - pull_request_review_comment

  runner-label:
    known-hosted-labels:
      - ubuntu-24.04-arm
      - my-org-runner-v2

  credentials:
    public-registries:
      - registry.example.com
      - mirror.example.net:5000

  cache-poisoning-trigger:
    untrusted-triggers:
      - discussion

  unredacted-secrets:
    output-commands:
      - tee

  unpinned-uses:
    ignore-actions:
      - owner: "my-org/*"
      - owner: "my-org/*"
        refs: [main, master]

  forbidden-uses:
    deny:
      - some-org/*
    allow:
      - some-org/approved-action

  expr-undefined-var:
    assume-events:
      - workflow_dispatch
      - repository_dispatch

  overprovisioned-secrets:
    max-step-env-secrets: 5
    max-job-secrets: 5

  bot-conditions:
    strict-detection: false
```

#### 5.8.1 `dangerous-triggers` — `events`

- Allows users to add event names treated as dangerous by the `dangerous-triggers` rule.
- Matching uses normalized event names (ASCII lower-case); configuration values should use canonical GitHub event naming.
- If a configured event is present in workflow `on`, rule emits the same diagnostic/severity behavior as built-in dangerous events.

#### 5.8.2 `runner-label` — `known-hosted-labels`

- Allows users to add runner labels treated as known GitHub-hosted labels for `runner-label` rule evaluation.
- Matching uses normalized label values (ASCII lower-case).
- Labels added here suppress only `runner-label` unknown-label diagnostics; they do not alter parsing or execution semantics.
- The deprecated-label warning is not suppressed. A deprecated label is still a known label, so this list is never consulted for it. After GitHub retires the label and the docs stop listing it, the label is unknown and this list applies again.

#### 5.8.3 `credentials` — `public-registries`

- Allows users to add registry hosts treated as public/credential-optional by the `credentials` rule.
- Entry unit is registry host (`host` or `host:port`), without scheme and path.
- Matching uses normalized host values (ASCII lower-case).
- When image registry host matches this merged public-registry set, missing credentials does not produce `credentials` diagnostics.

#### 5.8.4 `cache-poisoning-trigger` / `self-hosted-runner-trigger` — `untrusted-triggers`

- Allows users to add trigger event names treated as low-trust for `cache-poisoning-trigger` and/or `self-hosted-runner-trigger` evaluation.
- Each rule has its own independent `untrusted-triggers` list; users set them separately to control which rule is affected.
- Matching uses normalized event names (ASCII lower-case).
- Extended trigger names never replace the built-in low-trust trigger set.

Built-in low-trust triggers for `cache-poisoning-trigger` (aligned with [GitHub Actions dependency caching — cache access for low-trust workflow triggers](https://docs.github.com/en/actions/reference/workflows-and-actions/dependency-caching#cache-access-for-low-trust-workflow-triggers)):

By default, only `push`, `workflow_dispatch`, `repository_dispatch`, `delete`, `registry_package`, `page_build`, and `schedule` can write caches in the default branch's scope. Other events that resolve to the default branch get read-only access unless an explicit write-capable `cache-mode` overrides it. The built-in set covers default-branch events that can result from outside user activity in a public repository. The rule matches event names regardless of activity filters. See the [events reference](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows).

`discussion`, `discussion_comment`, `fork`, `gollum`, `issue_comment`, `issues`, `pull_request_target`, `watch`, `workflow_run`.

`gollum` is included because a public repository's wiki can be open to every user. `workflow_run` is included because a fork pull request can start the triggering workflow.

Excluded although they run on the default branch with read-only cache access:

- `check_run`, `check_suite`, `status`: apps and CI integrations start them, not an outside user directly.
- `branch_protection_rule`, `image_version`, `label`, `milestone`, `public`: only users with triage, write, or admin permission start them.

A user who wants these reported adds them to `untrusted-triggers` (all except `image_version`, see below). An explicit `cache-mode: write` on these events is the maintainer's own choice, so it is not reported by default.

Other exclusions:

- `pull_request`, `pull_request_review`, `pull_request_review_comment`: pull request caches are scoped to the merge ref. A merged `pull_request` run can have a branch as its `GITHUB_REF`.
- `create`, `deployment`, `deployment_status`, `merge_group`, `release`: they run on their own ref.
- `workflow_call`: it runs on the caller's ref.

Configured `untrusted-triggers` match webhook events only. Events that the parser gives their own kind (`schedule`, `workflow_dispatch`, `workflow_call`, `repository_dispatch`, `image_version`) are not matched.

Evaluation scope:

- Workflow-level: if any built-in or configured low-trust trigger appears in `on:`, write-capable cache steps are reported.
- Write-capable cache actions: `actions/cache`, `actions/cache/save`.
- Not reported: `actions/cache/restore` (restore-only). `lookup-only: true` on `actions/cache` does not disable saves.
- Does not analyze cache `key` / `restore-keys` expressions or `actions/checkout` `ref` values.

Explicit write-capable `cache-mode`:

GitHub gives low-trust runs read-only cache access by default. An explicit `cache-mode: write` or `cache-mode: write-only` opts a workflow or job out of that default, which reintroduces the cache-poisoning risk the default exists to prevent. In a workflow with a low-trust trigger, the rule reports each such declaration that takes effect:

- A job-level `cache-mode` of `write` or `write-only` is reported at its value. This includes a job that calls a reusable workflow, because the value raises the access the called workflow may request.
- A workflow-level `cache-mode` of `write` or `write-only` is reported at its value when at least one job has no `cache-mode` of its own and therefore inherits it. When every job sets its own `cache-mode`, the workflow-level value grants nothing and is not reported.
- `read`, `none`, an absent key, and a value outside the allowed set are not reported.
- A workflow without a low-trust trigger is not reported, whatever its `cache-mode`.
- The decision uses the decoded value, so a double-quoted spelling with YAML escapes (`"\x77rite"`) is reported like `write`. The message names the decoded value, and the report points at the value (parser spec §2.17).

An effective `cache-mode` of `read` or `none` does **not** suppress the write-capable cache step report above. The step cannot save in that case, so suppressing would be defensible, but it would relax an existing check and is left as a separate decision.

#### 5.8.5 `unredacted-secrets` — `output-commands`

- Allows users to add command names treated as output sinks by `unredacted-secrets`.
- Matching uses normalized command names (ASCII lower-case).
- Extended command names never replace the built-in sink command set.

#### 5.8.6 `forbidden-uses` — `allow` / `deny`

- A pattern matches the `owner/repo` of a remote `uses:` reference, without a sub-path or `@ref`. Both are compared in ASCII lower case.
- `deny` defines the patterns that the rule reports. A non-empty `deny` replaces the built-in list (`bad-org/*`). When `deny` is omitted or empty, the built-in list applies.
- `allow` defines exceptions to `deny`. A reference that matches both is not reported (an info diagnostic with `--verbose`). There are no built-in allow patterns.
- `allow` is not an allow-list. A reference that matches no `deny` pattern is not reported, also when it matches no `allow` pattern.
- Matching is deterministic for identical input and config.

#### 5.8.7 `expr-undefined-var` — `assume-events`

- Allows users to declare which trigger events the workflow is expected to handle.
- This provides event-type context for expression validation, suppressing false positives for event-specific context roots (e.g. `github.event.inputs` is valid under `workflow_dispatch`).
- Values are event name strings matching canonical GitHub event naming.

#### 5.8.8 `unpinned-uses` — `ignore-actions`

- Accepts a list of object entries.
- Each entry requires `owner`, a wildcard pattern matched against `owner/repo` case-insensitively.
- `refs` is optional. When omitted, `unpinned-uses` is suppressed for all refs of matching actions.
- When `refs` is present, it is a non-empty list of exact ref strings matched case-sensitively.
- Normalization trims surrounding whitespace; duplicate entries after normalization are ignored. Pattern matching uses ASCII lower-case normalization for `owner/repo`, while `refs` retain original case semantics.
- Unknown object keys, missing `owner`, empty `owner`, empty `refs`, empty ref elements, non-scalar `owner` values, or non-scalar `refs` entries are configuration errors. Scalar string items are configuration errors.
- An entry takes precedence over the workflow dependency lockfile (§4.5.4): a matching reference is not reported, whatever the lockfile says.

#### 5.8.9 `overprovisioned-secrets` — `max-step-env-secrets` / `max-job-secrets`

- `max-step-env-secrets`: Maximum number of `secrets.*` references allowed in a single step `env:` block before a diagnostic is emitted. Default: `5`.
- `max-job-secrets`: Maximum number of explicit secrets allowed in a single reusable workflow call `secrets:` block before a diagnostic is emitted. Default: `5`.
- Both values must be non-negative integers; values of `0` effectively require zero secret assignments.
- Setting either key suppresses the diagnostic only when the count is within the configured limit.
- Note: two explicitly named secrets in a step `env:` is a well-established least-privilege pattern and should not produce diagnostics under the default threshold.

#### 5.8.10 `bot-conditions` — `strict-detection`

- `strict-detection`: When `true`, report exclusion checks (`!=`) against spoofable bot contexts on PR-only workflows at info severity. Default: `false`.
- Rationale: `github.actor != 'dependabot[bot]'` is a common exclusion pattern with lower exploit impact than equality-based privilege grants; default-off reduces noise that would otherwise lead users to disable the rule entirely.
- Mitigation: A spoofable comparison is suppressed when the same expression AND-conjoins a non-spoofable trigger-author context (`github.event.pull_request.user.login` or `.id`) comparing the same literal with the **same operator** (`==` with `==`, `!=` with `!=`). Mismatched operators (for example `github.actor != 'dependabot[bot]' && github.event.pull_request.user.login == 'dependabot[bot]'`) do not mitigate.
- Trigger scope: Diagnostics are emitted only on PR-only workflows (`pull_request`, `pull_request_target`, `pull_request_review`, `pull_request_review_comment`). Mixed or non-PR triggers suppress all diagnostics for that workflow.

**Outcome matrix** (representative cases; `*` = any value):

| `strict-detection` | Operator | Workflow triggers | Mitigation (AND-conjoined) | Outcome |
| --- | --- | --- | --- | --- |
| `false` | `==` | PR-only | none | **warning** |
| `false` | `==` | PR-only | dual `==` on `user.login` / `user.id` | no diagnostic |
| `false` | `!=` | PR-only | any | no diagnostic |
| `true` | `!=` | PR-only | none | **info** |
| `true` | `!=` | PR-only | dual `!=` on `user.login` / `user.id` | no diagnostic |
| `true` | `!=` | PR-only | mismatched operator | **info** |
| `true` | `==` | PR-only | none | **warning** |
| `*` | `*` | mixed or non-PR | `*` | no diagnostic |
| `true` | `!=` | PR-only | none | **info** |
| `true` | `!=` | PR-only | dual `!=` on `user.login` / `user.id` | none |
| `true` | `!=` | PR-only | mismatched operator | **info** |
| `true` | `==` | PR-only | none | **warning** |
| `*` | `*` | mixed or non-PR | `*` | none |

#### 5.8.11 `run-env-context-direct-use` — `strict`

- `strict`: When `true`, `run-env-context-direct-use` reports shell single-quoted no-expand contexts instead of suppressing them. Default: `false`.
- no-expand heredoc (`<<'EOF'`) remains suppressed regardless of `strict`.
- Rationale: default behavior prioritizes noise reduction in intentional no-expand shell contexts; strict mode allows policy hardening for organizations that want explicit diagnostics.

#### 5.8.12 `run-inputs-context-direct-use` — `strict`

- `strict`: When `true`, `run-inputs-context-direct-use` reports shell single-quoted no-expand contexts instead of suppressing them. Default: `false`.
- no-expand heredoc (`<<'EOF'`) remains suppressed regardless of `strict`.
- Rationale: inputs are often routed through intentionally no-expand remote-shell patterns; default suppression avoids non-actionable diagnostics while preserving an explicit hardening opt-in.

#### 5.8.13 Cross-Rule Guardrails (No-Expand Context Policy)

- `run-env-context-direct-use` and `run-inputs-context-direct-use` share the same suppression gate for no-expand contexts to avoid drift across similar rules.
- no-expand heredoc suppression is unconditional in these direct-use rules.
- shell single-quoted suppression is conditional (`strict: false`) for env/inputs, but intentionally **not** for secrets.
- `run-secrets-context-direct-use` keeps diagnostics in shell single-quoted no-expand contexts and emits manual-refactor guidance when no safe fix can be attached.

Diagnostic outcome matrix (`run-env-context-direct-use`, `run-inputs-context-direct-use`, `run-secrets-context-direct-use`):

| Shell context | `strict` | `run-env` / `run-inputs` | `run-secrets` |
|---|---|---|---|
| Unquoted or double-quoted (expandable) | n/a | **diagnose** | **diagnose** |
| Shell single-quoted (`'...${{ }}...'`) | `false` | none | **diagnose** |
| Shell single-quoted (`'...${{ }}...'`) | `true` | **diagnose** | **diagnose** |
| Single-quoted heredoc (`<<'DELIM'` body) | any | none | none |

Auto-fix when a diagnostic is emitted:

| Shell context | `run-env` (`strict: true` only for single-quoted) | `run-inputs` (`strict: true` only for single-quoted) | `run-secrets` |
|---|---|---|---|
| Unquoted or double-quoted | fix when safe | fix when safe | fix when safe |
| Shell single-quoted | simple standalone token only | no fix | no fix |
| Single-quoted heredoc | n/a (suppressed) | n/a (suppressed) | n/a (suppressed) |

Notes:

- `strict` applies only to `run-env-context-direct-use` and `run-inputs-context-direct-use`.
- Single quotes nested inside a double-quoted string do not enter shell single-quote state; expressions there follow the expandable row.
- Complex single-quoted tokens (for example `'pre-${{ env.VERSION }}-post'`) are diagnosed under `strict: true` for env/inputs but remain no-fix.
- Shell single-quote detection is line-scoped (quotes are not tracked across newlines).
- The shell context is read from the script, which is the YAML value of `run:`. The quotes of a quoted YAML scalar are not shell quotes: `run: 'echo ${{ env.FOO }}'` is the script `echo ${{ env.FOO }}` and follows the expandable row. A shell quote written with a YAML escape counts: `run: 'echo ''${{ env.FOO }}'''` is the script `echo '${{ env.FOO }}'` and follows the single-quoted row. `template-injection` uses the same reading to decide whether a fix is offered.
- No fix is offered when the new shell text would need YAML escapes: the `run:` scalar has escapes already (§4.5.3), or the fix writes shell double quotes into a quoted YAML scalar (the `run-env` rewrite of a simple single-quoted token).

**Lesson learned**: the shell context was first read from the document line, from the start of the line to the expression. For a block scalar and for a plain scalar this is the script. For a quoted YAML scalar it is not, and the YAML quote was read as a shell quote. The results were wrong in both directions:

- `run: 'echo ${{ env.FOO }}'` was not reported by `run-env` and `run-inputs`, and `run-secrets` reported it as a no-expand context.
- `run: "echo '${{ env.FOO }}'"` is a no-expand context, and it was reported as expandable. The offered fix put a shell variable inside the single quotes, where the shell does not expand it, so the fix changed what the script prints.

A step written once with an anchor and reused by jobs with different shells has one text for all of them, so no shell form is right for every job. The step is part of an anchored node in every job, so these rules report it without a fix (§8.5).

### 5.9 Minimal and Advanced Example Configuration File

Minimal example (recommended default authoring style):

```yaml
rules:
  dangerous-triggers:
    severity: error
```

Advanced example (non-normative):

The following YAML shows a larger non-normative example with optional sections.

```yaml
rules:
  job-permissions-required:
    enabled: false

  dangerous-triggers:
    severity: error
    events:
      - issue_comment
      - pull_request_review_comment

  shell-name:
    severity: warning

  runner-label:
    known-hosted-labels:
      - custom-large
      - ubuntu-24.04-arm

  credentials:
    public-registries:
      - registry.example.com
      - mirror.example.net:5000

  cache-poisoning-trigger:
    untrusted-triggers:
      - discussion

  unredacted-secrets:
    output-commands:
      - tee

  forbidden-uses:
    deny:
      - some-untrusted-org/*

  expr-undefined-var:
    assume-events:
      - workflow_dispatch
      - repository_dispatch

  overprovisioned-secrets:
    max-step-env-secrets: 3
    max-job-secrets: 3

  # Online rules (default disabled; enable to activate network-assisted audit)
  known-vulnerable-actions:
    enabled: true
  impostor-commit:
    enabled: true
  ref-confusion:
    enabled: true
  stale-action-refs:
    enabled: true

exclusions:
  - file: ".github/workflows/legacy/*.yml"
    rules:
      - dangerous-triggers
      - job-permissions-required

  - file: ".github/workflows/release.yml"
    jobs:
      - publish
    rules:
      - credentials

fix:
  defaults:
    job-timeout-minutes: 15

  pinning:
    enable-network: true
    min-age-days: 14
    exclude-branches:
      - main
      - master
    ignore-actions:
      - uses: "slsa-framework/*"
        ref: "*"

  images:
    enable-network: true
    exclude-images:
      - scratch
    exclude-tags:
      - latest
    ignore-images:
      - "mcr.microsoft.com/**"

network:
  on-error: skip
  timeout-seconds: 30
  max-concurrency: 4
  github:
    ghes-api-url: ""
    ghes-fallback: false

output:
  sort-order: location    # location (default) | rule
```

### 5.10 Recommended Config File Name and Location

Discovery order (when neither `--config` nor `SEITON_CONFIG` is set):

1. `.github/seiton.yaml` (primary)
2. `.github/seiton.yml`
3. `seiton.yaml`
4. `seiton.yml`

Explicit-config precedence: `--config <path>` > `SEITON_CONFIG` env var > discovery order. When an explicit path is provided, that file is the sole config source. Prioritizing `.github/` keeps workflow-related policy close to workflow files.

### 5.11 Configuration Profile Reference

This section describes four canonical usage profiles. Each profile states which rules are active, what capabilities are available, and what config is required.

---

#### Profile 1: No Config (Default Behavior)

Config file is absent or empty. No configuration is required.

**Active rules:** All rules in §4.4 with Default = `✓`. Online rules (Default = `✗`) and opt-in local rules (`concurrency-limits`) require explicit `rules.<id>.enabled: true`.

**Auto-fix behavior:** Local-only fixes attach per §8.4 (rules marked ✓ Fixable or △ Partial). `unpinned-uses` / `unpinned-image` pin-network fixes require explicit opt-in (see Profile 3a).

---

#### Profile 2: Minimal Config

Minimal config overrides only the settings users want to change. All omitted settings use built-in defaults. Profile 1 rule activation is unchanged unless `rules.<id>.enabled: false` or `rules.<id>.severity` is specified.

**Typical use cases:**

- Silence a rule that generates too much noise during migration
- Raise severity of a rule to error for organization policy
- Exclude a specific legacy workflow file from certain rules
- Add custom runner labels or registry hosts

**Example:**

```yaml
rules:
  action-shell-is-required:
    enabled: false
  deny-write-all:
    severity: error
  runner-label:
    known-hosted-labels:
      - ubuntu-24.04-large
exclusions:
  - file: ".github/workflows/legacy-release.yml"
    rules:
      - runner-no-latest
```

Active rules: same as Profile 1 minus disabled rules; exclusion/suppression applies per §5.3–§5.5.

**Constraints:**
- All rules can be disabled or have their severity overridden via config (§5.7).

---

#### Profile 3: Network Access Enabled

Network access must be explicitly opted in. It enables two distinct network-backed capabilities:

**3a — Pin remediation** (`fix.pinning.enable-network: true` and/or `fix.images.enable-network: true`):

Adds auto-fix suggestions to `unpinned-uses` and `unpinned-image` by resolving SHAs and digests at remediation time. Configuration keys are specified in §5.12.

Active rules: same as Profile 1. **Additionally**, `unpinned-uses` and `unpinned-image` now carry auto-fix data.

**3b — Online rules** (`rules.<online-rule-id>.enabled: true`):

Activates the four online rules that require network access:

| Rule | Requires |
|---|---|
| `known-vulnerable-actions` | Advisory source (none yet; the rule reports nothing) |
| `impostor-commit` | Commit reachability check via GitHub API |
| `ref-confusion` | Branch/tag namespace query via GitHub API |
| `stale-action-refs` | Tag list via GitHub API |

**3a + 3b combined:** All §4.4 rules active; `unpinned-uses` and `unpinned-image` carry auto-fixes.

---

#### Profile 4: Advanced / Full Config

All sections are populated. Provides maximum control over every aspect of linting, additive customization, suppression scope, and network-assisted behavior.

**Active rules:** identical to Profile 3a + 3b combined when all online rules are enabled and fix network is on. Active rule set is determined by `rules.<id>.enabled`, exclusion patterns, and inline directives.

See §5.9 for a comprehensive non-normative configuration example covering all sections.

---

#### Profile Summary Table

| Profile | Config required | Local-AST rules active | Online rules active | `unpinned-*` carry fixes |
|---|---|---|---|---|
| 1 No config | None | All §4.4 local-AST (~48 rules) | ✗ | ✗ |
| 2 Minimal | Partial (only changed keys) | Same ± per-rule overrides | ✗ | ✗ |
| 3a Pin remediation | `fix.pinning.enable-network: true` | Same as Profile 1 | ✗ | ✓ |
| 3b Online rules | `rules.<id>.enabled: true` (4 rules) | Same as Profile 1 | ✓ (4 rules) | ✗ |
| 3a+3b | Both enabled | Same as Profile 1 | ✓ (4 rules) | ✓ |
| 4 Full config | All sections populated | 3a+3b ± per-rule overrides | ✓ (4 rules) | ✓ |

Non-normative guidance for progressive adoption:

1. Start with Profile 1 (no config). Review diagnostics.
2. Apply Profile 2 to silence known migration debt or raise policy-critical rule severity.
3. Enable Profile 3a when ready to auto-fix pinning issues at remediation time.
4. Enable Profile 3b when advisory and ref-confusion coverage is needed.
5. Graduate to Profile 4 only when the full control surface is required.

---

### 5.12 `fix` Section Specification

The `fix` top-level section groups auto-fix generation settings. All keys are optional; omitted keys use built-in defaults.

```yaml
fix:
  defaults:
    job-timeout-minutes: 15       # default timeout for job-timeout-minutes-required auto-fix

  pinning:
    enable-network: true          # enable SHA resolution for unpinned-uses fixes
    min-age-days: 14              # minimum tag age for pinning eligibility
    exclude-branches:             # branch refs to never pin
      - main
      - master
    ignore-actions:               # action patterns to skip
      - uses: "slsa-framework/*"
        ref: "*"

  images:
    enable-network: true          # enable digest resolution for unpinned-image fixes
    exclude-images:               # image names to skip ("scratch" always enforced)
      - scratch
    exclude-tags:                 # tag names to skip
      - latest
    ignore-images:                # glob patterns for images to skip
      - "mcr.microsoft.com/**"
```

- `fix.defaults.job-timeout-minutes`: integer. When set, `job-timeout-minutes-required` attaches auto-fix with this value. A missing key or a value `<= 0` disables fix attachment. An explicit `null` is a configuration error, as for the other typed keys: omit the key instead.
- `fix.pinning.enable-network`: when `true`, `unpinned-uses` diagnostics may receive network-resolved SHA fix payloads via the pin remediation engine. Default: `false`.
- `fix.pinning.min-age-days`: minimum age in days before a tag is eligible for SHA pinning. Default: `14`. `0` disables the constraint.
- `fix.pinning.exclude-branches`: branch names to never pin. Default: `["main", "master"]`.
- `fix.pinning.ignore-actions`: list of `{uses, ref}` wildcard patterns (`*` matches any sequence, `?` matches single char) to skip during SHA resolution. No regex.
- `fix.images.enable-network`: when `true`, `unpinned-image` diagnostics may receive network-resolved digest fix payloads. Default: `false`.
- `fix.images.exclude-images`: image names to skip. `scratch` is always enforced regardless of config.
- `fix.images.exclude-tags`: tag names to skip. Default: `["latest"]`.
- `fix.images.ignore-images`: glob patterns for images to skip entirely.

### 5.13 `network` Section Specification

The `network` top-level section groups shared network behavior settings used by all network-dependent features (pin remediation, online rules). All keys are optional; omitted keys use built-in defaults.

```yaml
network:
  on-error: skip                  # skip | fail
  timeout-seconds: 30
  max-concurrency: 4
  github:
    ghes-api-url: ""
    ghes-fallback: false
```

- `network.on-error`: controls behavior when network operations fail.
  - `skip` (default): resolution failures leave the diagnostic without fix and continue processing. Online rules do not check a reference whose lookup failed, and the run prints a warning with the count (§4.5.7).
  - `fail`: any resolution failure causes the operation to return an error immediately.
- `network.timeout-seconds`: HTTP request timeout in seconds. Pin remediation and the online rules apply it to each request (§4.5.7). A remediation or lookup of several requests can take longer in all. Default: **`30`**. Accepted range after validation: **`0`–`300`**; larger values emit an error diagnostic and normalize to **`300`**.
- `network.max-concurrency`: maximum concurrent network operations. When omitted, the effective default is **`min(4, logical processor count)`** (minimum **`1`**), so the implicit default never exceeds the cap. Accepted range after validation when set: **`1`**–**`logical processor count`**; larger values emit an error diagnostic and normalize to that cap.
- `network.github.ghes-api-url`: optional GitHub Enterprise Server API URL. Empty string = github.com only. When set, **must** be an absolute `https` URI; `http`, other schemes, and embedded credentials (`https://user@host/...`) are configuration errors. Stored value is normalized to absolute URI form.
- `network.github.ghes-fallback`: when `true` and `ghes-api-url` is set, repositories not found on GHES are read from github.com. Default: `false`. Pin remediation and the online rules decide the host once per repository: GHES, or github.com when GHES answers 404 for the repository (§4.5.7). A repository that GHES has but that lacks the ref is not read from github.com, because the repository of the same name on github.com can be another repository, and pinning to its commit would write that repository's code into the workflow. GHES also answers 404 for a private repository that the token cannot read, so such a repository is read from github.com and can be pinned to a commit of the repository of the same name there. A token that can read the GHES repository prevents this.

The owner and repository of a `uses:` go into the API request paths, so they are checked first. The owner may hold only ASCII letters, digits, `-` and `_` (managed user accounts add `_`). The repository may also hold `.`, but it cannot be `.` or `..`. GitHub allows no other names. Without the check, building the request URI turns `\` into `/` and removes `..` segments, so `uses: evil/x\..\..\victim\repo@v1` would send the requests to `repos/victim/repo` on the same trusted host, and pin remediation would write a commit of `victim/repo` into that `uses:`. For another name, `unpinned-uses` reports the reference without the pin hint or lockfile remediation, and its `help:` says `'<owner>/<repo>' is not a GitHub repository name, so it cannot be pinned`. The online rules collect no target and send no request. Pin remediation skips it with the reason `'<owner>/<repo>' is not a GitHub repository name`. `ActionRefResolver` throws `ArgumentException` that names the argument (`owner` or `repo`) before it sends a request. Such a `uses:` cannot run on GitHub.

HTTP clients that send the GitHub Bearer token use `AllowAutoRedirect = false` at the transport layer and manually follow **same-origin** `3xx` responses only; cross-origin redirects are not followed, so the token is not automatically replayed against a different scheme/host/port after a redirect response.

Token resolution:

- GitHub API token is resolved from environment variables in hardcoded order: `SEITON_GITHUB_TOKEN` → `GITHUB_TOKEN`.
- This order is not configurable. If no variable yields a token, API calls are made unauthenticated (lower rate limit).
- Rationale: exposing token env var selection in config creates an attack surface where a malicious config redirects token resolution to unintended environment variables.
- The token goes only to `https://api.github.com` and to the origin (https scheme, host and port, compared whole) of the GHES API URL in `GITHUB_API_URL`, which the Actions runner sets. A config file can come from the linted repository, such as a pull request from a fork, even when it is named by `--config` or `SEITON_CONFIG`. So `ghes-api-url` alone never makes a host trusted. A host that `GITHUB_API_URL` does not name gets no request at all, with or without the token: its answers, such as the SHA of a pin fix or the data of an online rule, cannot be trusted either. When online rules or the pin network are on, the CLI stops with an error before it sends anything. Outside GitHub Actions, set `GITHUB_API_URL` to the GHES API URL. The web lookup of reachability goes to `https://github.com` without the token.
- Lesson learned: until 2026-12-14 the token went to any `ghes-api-url`. A config file in a cloned repository or a fork pull request could enable an online rule and send the user's token to its own host. The first fix still trusted `ghes-api-url` of a config file named by `--config` or `SEITON_CONFIG`. A CI job that names a config file in the checkout reads it from the pull request, so a fork could send the token to its own host. The second fix still sent requests without the token to that host, and a pin fix wrote the SHA it answered into the workflow. Seiton keeps the stricter rule until a request to loosen it shows a safe way to name a trusted host.

Configuration parsing enforces resource caps on YAML payloads: **`1 048 576`** UTF-8 bytes total, **`64`** compound nesting depth, and **`50 000`** counted structural units. Oversized payloads fail validation with deterministic error messages. Wildcard pattern matching for `fix.pinning.ignore-actions` uses deterministic, bounded evaluation under these limits, so pattern evaluation cannot stall the process.

**Security note (configuration path):** `SEITON_CONFIG` / `--config` can name any absolute path. On shared CI runners, set them only to trusted locations. For fork pull request workflows, avoid pointing config at a file the PR branch can overwrite; use default discovery or defaults. CLI `--verbose` prints the resolved config path on stderr.


### 5.14 `output` Section Specification

The `output` top-level section controls diagnostic output behavior. All keys are optional; omitted keys use built-in defaults.

```yaml
output:
  sort-order: location            # location | rule
```

- `output.sort-order`: controls the order in which diagnostics are emitted.
  - `location` (default): sort by source position (StartLine → StartColumn → RuleId → Message). This matches the reading order of the source file and is the most natural output for interactive use.
  - `rule`: sort by rule priority first, then severity, then source position. Groups diagnostics by rule, useful for batch-fixing all instances of a single rule at a time.
- Rich human-readable CLI output (`text`, `github-actions`) replaces the source excerpt with a minimal YAML ancestor-chain gutter block when a structure path can be resolved (message prefix such as `jobs.'…'` / `steps[n]`, optional `structure-path` diagnostic metadata, or a structural ancestor including `jobs:` / `steps:` / `runs:`). Unrelated siblings are omitted with `...`; carets remain on the target line. When structure context cannot be built, the formatter falls back to the plain source snippet. Not applicable to `json`, `sarif`, or `--oneline`. See `.github/docs/Seiton_CLI_spec.md` §6.1.1 for the user-visible format.

---

## 6. Diagnostic Processing Contract

Diagnostic processing in linter entrypoint must be deterministic.

1. Start with parser diagnostics from parse result.
2. Append rule diagnostics from active rule set.
3. Apply stable sort according to configured sort order (see §6.2).
4. Deduplicate using deterministic diagnostic identity.
5. Apply final filtering phase.

Diagnostic identity for deduplication: `(severity, normalizedMessage, startLine)`. Column and byte offset are excluded so that parser diagnostics (reported at expression-internal positions) and lint diagnostics (reported at YAML key positions) on the same line with the same message are treated as duplicates. The message is **normalized** by stripping either the leading `jobs.'<id>'.steps[<n>] ` prefix or the leading `steps[<n>] ` prefix (if present, for action-metadata composite steps), so that alias-expanded or composite-expanded steps sharing the same source position are deduplicated even though each carries a distinct step index.

When a lint diagnostic duplicates a parser diagnostic (same identity), the lint diagnostic **replaces** the parser diagnostic so the `RuleId` is preserved for suppression and attribution.

#### 6.0.1 Accepted Parser/Linter Diagnostic Overlap

Some source lines may have diagnostics from both the parser (`[syntax-check]`) and a lint rule. Two categories:

- **Complementary**: Parser and lint rule detect semantically different issues on the same line (e.g., parser reports structural error, lint rule reports domain violation). Both diagnostics add value and are retained.
- **Redundant**: The same semantic check runs at both layers, but with different type resolution quality. The parser check uses static inference (dynamic contexts resolve to `any`), while the lint check uses override-aware inference (dynamic contexts resolve to concrete types). The parser must apply `any` guards (see `Seiton_Parser_spec.md` §7.4) to ensure it stays silent when type information is incomplete, deferring to the lint pass for concrete type checking.

Final filtering phase:

- Apply exclusion/suppression matches from config and inline directives according to §5.2 precedence.
- Keep deterministic behavior for identical inputs.

### 6.1 Observability Contract for Suppression

Linter output must include suppression observability data.

- Total suppressed diagnostic count.
- Per-rule suppressed count.
- Suppression application details containing at least:
  - `RuleId`
  - source location (`line`, `column`) of suppression directive/policy match anchor
  - matched diagnostic location (`line`, `column`)

This observability data enables CI detection of suppression increases.

### 6.2 Diagnostic Sort Order

Sort order is configurable via `output.sort-order` (§5.14).

| `sort-order` value | Sort key sequence |
|---|---|
| `location` (default) | StartLine → StartColumn → RuleId → Message |
| `rule` | RulePriority → Severity → StartLine → StartColumn → Message |

When multiple diagnostics share the same position under `location` sort, rule ID (lexicographic) breaks the tie. Under `rule` sort, lower priority numbers sort first.

---

## 7. Cross-Document Consistency Rule

When this specification is revised, also review and update:

- `.github/docs/Seiton_Linter_csharp_spec.md`
- `.github/docs/Seiton_Linter_go_spec.md`
- `.github/docs/Seiton_spec.md`
- `.github/docs/Seiton_Parser_spec.md` when parser/linter boundary changed

---

## 8. Auto-Fix Contract

Seiton supports optional auto-fix suggestions attached to diagnostics.
Fix application is separate from lint detection and must not be triggered automatically during normal lint runs.

### 8.1 Fix Data Model

A fix consists of a human-readable description and one or more text edits.

**TextEdit**:

| Field | Type | Description |
|---|---|---|
| Offset | int | UTF-8 byte offset into the original source (from `TextRange.Start`) |
| Length | int | Number of bytes to replace (0 = pure insertion) |
| NewText | string (UTF-8) | Replacement text (empty string = deletion) |

**DiagnosticFix**:

| Field | Type | Description |
|---|---|---|
| Description | string | Short human-readable description of the fix |
| Edits | TextEdit[] | Ordered list of non-overlapping edits |

Constraints:

- A `Diagnostic` may carry zero or one `DiagnosticFix`. Optional; absence is valid for all rules.
- A `DiagnosticFix` may contain one or more `TextEdit` entries.
- Multiple `TextEdit` entries in a single fix must be non-overlapping.
- A fix targets only the file that produced the diagnostic (single-file edits only).

### 8.1.1 Parser Data Required for Fix Generation

Auto-fix generation depends on parser output plus original source bytes.

- Quote presence comes from AST scalar nodes (`StringNode.Quoted`).
- YAML structural context (scalar/mapping/sequence position) comes from typed AST shape and node-specific types.
- Edit anchor position comes from node `TextRange` (`Start`/`Length` and line/column fields).
- Indentation and line-ending style are derived from original source text at fix application/generation time (not stored as dedicated parser fields).

Design note:

- Dedicated indentation fields in parser output are optional. They are not required by this contract because YAML indentation is recoverable from source lines and node ranges.

### 8.2 Fix Application Contract

When a caller applies fixes to source text:

1. Collect all `DiagnosticFix` entries to apply.
2. Sort edits in descending offset order (apply from end of file to start).
3. Apply each edit: replace bytes `[Offset, Offset + Length)` with `NewText`.
4. Applying fixes from multiple diagnostics that have overlapping edits is a conflict; overlapping fixes must not be applied together. Caller is responsible for conflict detection.
5. After all edits are applied, re-lint the resulting file to verify no regressions.

### 8.3 Rule Contract Extension for Fix

Rules that support auto-fix must attach `DiagnosticFix` to each fixable `Diagnostic` at the point of diagnostic creation.

- Fix generation must not perform I/O or make network requests.
- Fix generation must be deterministic for identical inputs.
- If a rule cannot guarantee a safe fix for a specific diagnostic instance, it must omit the `Fix` field rather than emit an unsafe fix.

The existing `GetDiagnostics()` contract is unchanged; fixes are embedded within returned `Diagnostic` values.

### 8.3.1 Parser-Originated Fixes

The parser may also attach `DiagnosticFix` to parser-originated diagnostics when a deterministic fix is available. Parser fixes follow the same data model and application contract as rule fixes (§8.1, §8.2).

Current parser-originated fixes:

| Diagnostic | Fix Description |
|---|---|
| Unknown key with a close match (`did you mean "Y"?`), in any section (Parser spec §3.4.2a) | Replace the key with the suggested key |
| Unknown event name with a close match (`on: unknown event "X". did you mean "Y"?`) | Replace the event name with the suggested name |

Parser fixes are always attached (no config gate) because they are on error paths only and the suggestion is unambiguous (single closest match within distance threshold). The exception is a document with an anchor or an alias below the root (§8.5).

### 8.4 Fixable Rule Catalog

The following table classifies each default rule by fix feasibility.

| Rule ID | Fix Feasibility | Fix Description |
|---|---|---|
| `deny-write-all` | ✓ Fixable | Replace `write-all` scalar with an explicit empty mapping baseline (`{}`) for least-privilege follow-up scoping. |
| `run-env-context-direct-use` | △ Partial fixable | Replace `${{ env.VAR }}` with `$VAR` (or `${VAR}` for POSIX shells) inside `run:` text. Diagnostics are suppressed in no-expand contexts (single-quoted shell strings and single-quoted heredocs) by default; with `strict: true`, shell single-quoted contexts are diagnosed and only standalone simple single-quoted tokens are auto-fixable. Compound expressions emit a help hint instead of a fix. |
| `job-permissions-required` | ✓ Fixable | Insert `permissions:` as the first key of the job, on the line after the job id key. When the job's steps reference popular actions with known permission requirements (from supplemental-required-permissions.json), the fix inserts the merged minimum required scopes (e.g., `contents: read` for `actions/checkout`). An action lists only the scopes it needs with its default inputs. A scope that only some inputs need, or an OIDC login that the action offers next to access keys (`aws-actions/configure-aws-credentials`, `azure/login`, `google-github-actions/auth`), is not listed: a missing scope fails the run where the user can see it, while an extra scope widens the token without a sign. A job-level block replaces the workflow-level one, so the inserted block also carries every workflow-level scope; when both name a scope, the wider access wins. When nothing is found from either source, the fix inserts `permissions: {}`. No fix is offered when the workflow-level block is `read-all` or `write-all` (their own rules replace them), or holds a scope or access that GitHub does not accept. |
| `unpinned-uses` | ✗ Not auto-fixable | Requires resolving current SHA for the referenced action/workflow at fix time (external I/O). Network-assisted remediation (§12) is withheld for the references listed in §4.5.4. |
| `escaped-uses` | ✗ Not auto-fixable | The user confirms the decoded reference before rewriting it. The diagnostic includes a preview of the value. |
| `unpinned-image` | ✗ Not auto-fixable | Requires resolving current digest for the referenced image at fix time (external I/O). |
| `dangerous-triggers` | ✗ Not auto-fixable | Correct replacement is semantic (remove event, or restructure trigger) and context-dependent. |
| `permissions` | ✗ Not auto-fixable | Correct value is context-dependent; `deny-write-all` / `deny-read-all` handle the scalar form. |
| `deprecated-permissions` | ✗ Not auto-fixable | Deleting the last scope leaves an invalid empty `permissions` mapping; whether to drop the whole block is user intent. |
| `job-structure` | ✗ Not auto-fixable | Structural problems (missing `runs-on`, conflicting keys) require user intent to resolve. |
| `reusable-workflow` | ✗ Not auto-fixable | Forbidden key removal requires user to confirm intent. |
| `popular-action-inputs` | △ Partial | When a unique closest input name is found (unambiguous Levenshtein match within threshold), replace the unknown input key with the suggested name. No fix is attached when no suggestion is found or when the match would be ambiguous. No fix is attached either when `uses:` names a major older than the one whose metadata the catalog holds (`metadataMajorVersion`, `Seiton_Update_spec.md` §4.3.5): `actions/attest@v3` has no `sbom-path`, which v4 added. Still open: inputs are checked against that one major only. An input that an older major has and the newer one removed is reported, and a ref pinned to a commit SHA still gets the fix. |
| `needs-graph` | ✗ Not auto-fixable | Unknown dependency target or cycle requires user to determine correct dependency. |
| `shell-name` | ✗ Not auto-fixable | Correct shell name is ambiguous; user must select. |
| `runner-label` | ✗ Not auto-fixable | Closest known label may be suggested but apply is ambiguous. |
| `runner-no-latest` | △ Partial | Built-in `*-latest` labels remain warn-only by default. When `rules.runner-no-latest.fix-mapping` provides a replacement for the matched label, attach a scalar replacement fix using that mapped value; labels without a mapping remain no-fix. |
| `id-naming` | △ Partial | For job IDs with invalid characters, auto-fix converts to kebab-case (underscores become `-` alongside other normalization) and updates `needs:` string references that match the old job ID under ASCII case-insensitive comparison, within the same workflow—unless the slug would duplicate another job id in that workflow under the same ASCII case-insensitive comparison (then no fix). Expression references (e.g. `needs.<id>.outputs`) are not updated automatically. |
| `glob-pattern` | ✗ Not auto-fixable | Glob correction requires understanding user intent. |
| `credentials` | ✗ Not auto-fixable | Adding credentials requires secrets names that are not known to linter. |
| `template-injection` | △ Partial | For `run:` script sinks with deterministic paths, auto-fix generates env var indirection (new env mapping + shell variable reference). Skips `actions/github-script` `script` inputs, heredoc no-expand bodies, and shell single-quoted strings. One fix per step per pass (multi-pass handles remaining). |
| `expr-undefined-var` | ✗ Not auto-fixable | Correct context variable cannot be inferred automatically. |
| `run-secrets-context-direct-use` | △ Partial | Replace simple `${{ secrets.KEY }}` / `${{ secrets['KEY'] }}` in `run:` by reusing an existing unique `env` mapping when present; otherwise insert a new step-local `env:` entry and rewrite to the generated shell variable. Compound expressions emit a help hint instead of a fix. No fix is offered for ambiguous mappings, no-expand heredocs, or shell single-quoted strings; for shell single-quoted no-expand contexts diagnostics remain with manual-refactor guidance. The insertion path additionally skips flow-style `env` and empty `env: {}` but replacement-only reuse may still be offered in those cases. |
| `run-inputs-context-direct-use` | △ Partial | Replace simple `${{ inputs.KEY }}` / `${{ github.event.inputs.KEY }}` (and bracket forms) in `run:` by reusing an existing unique `env` mapping when present; otherwise insert a new step-local `env:` entry and rewrite to the generated shell variable. Compound expressions (single `${{ ... }}` block referencing inputs, e.g. `${{ inputs.tag \|\| 'v1.0.0' }}`) are fixed by moving the entire expression to `env:` and rewriting to the shell variable. Diagnostics are suppressed in no-expand contexts (single-quoted shell strings and single-quoted heredocs) by default; with `strict: true`, shell single-quoted contexts are diagnosed again but remain no-fix (manual refactor required). The insertion path additionally skips flow-style `env` and empty `env: {}` but replacement-only reuse may still be offered in those cases. |
| `secrets-whole-context-access` | ✗ Not auto-fixable | Correct remediation (refactoring to specific key access) requires user intent about which secrets are needed. |
| `checkout-persist-credentials` | △ Partial | For deterministic cases, insert or replace `with.persist-credentials: false`. Expression-valued cases remain no-fix. Review downstream authenticated git commands such as `git push`, which may need explicit auth setup (for example `git remote set-url origin <url>` or `gh auth setup-git`). |
| `checkout-unsafe-pr` | △ Partial | For deterministic literal `true` values, replace `with.allow-unsafe-pr-checkout` with `false`. Expression-valued cases remain no-fix because intent and runtime value are not statically known. |
| `artipacked` | ✗ Not auto-fixable | Safe remediation depends on whether the user intends to change checkout auth behavior, artifact scope, or hidden-file upload behavior. |
| `background-steps` | ✗ Not auto-fixable | Remediation requires reordering steps, adjusting `background:` flags, splitting `parallel` groups, or adding `wait`/`cancel`/`wait-all` coordination. |
| `known-vulnerable-actions` | ✗ Not auto-fixable | Selecting a safe replacement version/commit requires advisory-aware upgrade policy and user intent. |
| `impostor-commit` | ✗ Not auto-fixable | Safe replacement SHA requires trusted repository graph/advisory resolution outside deterministic local edit. |
| `ref-confusion` | ✗ Not auto-fixable | Correct disambiguation (tag vs branch vs SHA) depends on project policy and intent. |
| `stale-action-refs` | ✗ Not auto-fixable | Updating stale pins requires repository/version policy and may change runtime behavior. |
| `deny-read-all` | ✓ Fixable | Replace `read-all` scalar with an explicit empty mapping baseline (`{}`) or configured least-privilege template when deterministic. |
| `deny-inherit-secrets` | ✗ Not auto-fixable | Determining exact secret pass-through list requires user intent and callee contract knowledge. |
| `job-timeout-minutes-required` | △ Partial | Insert `timeout-minutes: <default>` as the first key of the job only when `LintConfig.DefaultJobTimeoutMinutesForFix` is configured. |
| `github-app-token-inputs` | ✗ Not auto-fixable | Required repository/permission scopes cannot be inferred safely without repository policy context. |
| `workflow-secrets` | ✗ Not auto-fixable | Correct scope-minimized secret mapping requires repository-specific intent. |
| `job-secrets` | ✗ Not auto-fixable | Step-level secret scoping cannot be inferred safely in general. |
| `action-shell-is-required` | ✗ Not auto-fixable | Explicit shell choice is runtime/policy dependent. |
| `cache-poisoning-trigger` | ✗ Not auto-fixable | Trust-boundary-safe cache remediation is topology-dependent and cannot be inferred safely. |
| `self-hosted-runner-trigger` | ✗ Not auto-fixable | Runner isolation/guard strategy is environment/policy dependent. |
| `unredacted-secrets` | ✗ Not auto-fixable | Safe remediation requires sink-specific intent and may alter runtime behavior. |
| `secrets-outside-env` | ✗ Not auto-fixable | Correct env handoff placement is context and policy dependent. |
| `matrix` | ✗ Not auto-fixable | Matrix shape correction requires workflow-specific intent. |
| `env-var` | ✗ Not auto-fixable | Name/scope normalization can be policy- and runtime-specific. |
| `deprecated-commands` | ✗ Not auto-fixable | Migration to env files is command-context dependent and may require script restructuring. |
| `if-cond` | ✗ Not auto-fixable | Correct condition semantics cannot be inferred reliably. |
| `fake-ternary` | ✗ Not auto-fixable | Safe rewrite depends on desired branch semantics and value coercion behavior. |
| `archived-uses` | ✗ Not auto-fixable | Replacement dependency requires security and compatibility intent. |
| `insecure-commands` | ✗ Not auto-fixable | Safe command hardening is shell- and command-specific. |
| `overprovisioned-secrets` | ✗ Not auto-fixable | Minimum required secret set needs repository-specific knowledge. |
| `forbidden-uses` | ✗ Not auto-fixable | Allow/deny policy remediation requires governance intent. |
| `ref-version-mismatch` | ✗ Not auto-fixable | Correct lineage/version intent resolution is policy dependent. |
| `local-action-inputs` | ✗ Not auto-fixable | Action metadata validation is structural and requires user-driven fix decisions. |
| `outdated-action-runner` | ✗ Not auto-fixable | Upgrading to a supported action version requires compatibility review and user intent. |
| `dispatch-inputs` | ✗ Not auto-fixable | Input schema corrections require workflow-specific knowledge and user intent. |
| `schedule-event` | ✗ Not auto-fixable | Cron expression and timezone corrections require scheduler knowledge and user intent. |
| `workflow-call-input-default` | ✗ Not auto-fixable | Default value corrections require understanding of caller contracts and intended type semantics. |
| `use-trusted-publishing` | ✗ Not auto-fixable | Trusted publishing migration depends on registry ecosystem and release architecture. |
| `if-expr-wrapper` | ✓ Auto-fixable (safe cases) | Wraps single-line `if:` expressions in `${{ }}`, including quoted scalars. Fix is suppressed for block scalars (structural newline) and values already containing `${{` markers (would nest). |
| `unsound-condition` | ✓ Auto-fixable (safe cases) | Changes clip or keep chomping to strip chomping when Seiton can locate the block indicator and confirm that the edit leaves a single fenced expression. Preserves any explicit indentation indicator. |
| `unpinned-tools` | ✗ Not auto-fixable | Required version value depends on the intended tool release and repository compatibility policy. |
| `concurrency-limits` | ✗ Not auto-fixable | Concurrency group naming and cancel-in-progress policy depend on workflow semantics and user intent. |

### 8.5 Fix Safety Policy

- A fix must be semantically equivalent for the common case; it must not silently change runtime behavior in a way that is not obvious from its description.
- Unsafe transformations that cannot preserve clear intent and reviewability must not be provided as auto-fix; they may only appear as diagnostic message guidance.
- Security-critical rules (§8.5) must not offer fixes that would circumvent their intent (for example, `deny-write-all` fix replaces `write-all` with `{}` as a strict baseline, not with suppression).
- A rule offers no fix for a step or a job that is read through an alias, is inside an anchored node, or holds an anchor or an alias. The diagnostic is still reported, without the fix. A fix of the workflow-level `permissions:` is not offered when the document defines an anchor. An `id-naming` fix of a job ID is not offered when it would edit the `needs:` of such a job. Parser-originated fixes (§8.3.1) are not offered when the document defines an anchor. An anchor on the document root does not count for any of these, because an alias of the root is recursive and is not resolved. An alias of the root still counts, as every alias does.

**Design decision**: the parser reads an alias by replaying the events of its anchor, so a node read through an alias has the source position of the anchor. A fix that takes its position from such a node edits the text of the anchor, or inserts under the parent of the anchor. An edit inside an anchored node also changes every alias of it, and an alias can be under another parent, in another job, or under another shell. The AST does not record where an alias is used, so a rule cannot place a fix there. The check is made once for all rules, on the step or job that owns the diagnostic, so a rule whose fix edits only that step or job does not have to know about anchors. A workflow-level fix has no step or job to check, so the document is checked. The cost: a step or job that uses an anchor gets no fix also when a fix would be safe, such as an anchored step reused under one shell.

**Lesson learned**: checked on 2026-12-10. `checkout-persist-credentials` inserted `persist-credentials: false` in front of an anchored `runs-on:` line when a `with:` input was its alias, and inserted it again on each fix pass. `deny-write-all` wrote `{}` into an anchored `env:` value, and `if-expr-wrapper` and the `run-secrets-context-direct-use` and `run-inputs-context-direct-use` rules rewrote anchored `env:` values. A check that dropped only the edits at an anchored scalar was tried first. It missed inserts placed after the line of an aliased value (`uses: *co` without `with:`, an env entry after `A: *x`), which land outside the scalar and break the workflow. It also allowed inserts into an anchored mapping, which put a secret into a workflow-level `env: &e` that a step read with `env: *e`, and gave another action that read `with: *w` an extra input.

**Still open**: the network pin fixes of `unpinned-uses` and `unpinned-image` (§12) are made after the lint, so this check does not cover them. The diagnostic of an aliased `uses:` is at the anchored scalar. On 2026-12-10 a pin fix rewrote `U: &u actions/checkout@v6` under `env:` for a step with `uses: *u`.

---

## 9. Fix Engine Formatting Preservation Policy

This section defines implementation-level common rules for source-style preservation during auto-fix generation and application.

### 9.1 Indentation Preservation

- Fix engine must preserve existing indentation width/style of the surrounding block whenever inserting new lines.
- For inserted mapping entries, indentation depth must be inferred from sibling keys in the same mapping scope.
- If no sibling exists, indentation must be inferred from parent node indentation plus one YAML level.
- Tabs must not be introduced unless tabs already exist in the target file and the target scope uses tabs.

### 9.2 Line Ending Preservation

- Fix engine must preserve the dominant line ending style of the target file (`LF` or `CRLF`).
- New lines introduced by fixes must use the same dominant style.
- If mixed line endings exist, fix engine should preserve line endings of the nearest surrounding lines.

### 9.3 Quote Preservation

- For scalar replacement where value style is unchanged (string-to-string replacement), fix engine should preserve existing quote style from the replaced node (`single`, `double`, or unquoted).
- If preserving quote style would produce invalid YAML or invalid expression text, fix engine may switch quote style to a valid form.
- For inserted scalar values, fix engine should default to unquoted form when YAML-safe and expression-safe; otherwise use double quotes.

### 9.4 YAML Context Safety

- Fix engine must only emit edits that remain valid in the target YAML context (mapping key value, sequence item, scalar value).
- A fix that changes node kind (for example scalar to mapping) is allowed only when explicitly defined by that rule's fix contract.
- When node-kind transition is not explicitly defined, fix engine must keep the original node kind.
- A fix that adds lines to a step, a job, or a `with:` or `env:` mapping is not offered when that node is in flow style, also when the flow collection spans several lines. Block lines are not valid in a flow collection. The fix is also not offered when the end of a quoted value or key cannot be found.
- A fix that adds an entry before the entries of a mapping puts it on the line of the first key, not of the first value. A block scalar, or a value on the line after its key, starts on a later line, and a line put there becomes part of the value.
- A fix that adds an entry after another entry puts it after the last line of that entry's value. A value can go on over more indented lines, and a block sequence can also start its entries at the column of its key.
- A fix that adds a key to a job puts it on the line after the `:` of the job key, before the other keys. Next to `runs-on` it would have to find where that value ends, and a deeper key, such as a matrix variable, can also be named `runs-on`. The fix is not offered when something other than a tag, an anchor or a comment follows that `:` on its line, or when a tag or an anchor starts the value of the job on a later line.
- A fix that adds a `with:` or `env:` key to a step is not offered when the step already has that key with a null value or a value that is not a mapping (`with:` with nothing after it, `env: ~`). The parser keeps no value for such a key, so the fix would repeat it.
- A fix that writes a value over a null value replaces the null word (`~`, `null`), or adds the value after the `:` when there is no word. It is not offered when a tag or an anchor comes before the value.

**Lesson learned**: checked on 2026-12-10. The insert fixes found flow style only when it was on one line, and `checkout-persist-credentials` did not check the step at all. It inserted a block `with:` after `steps: [{uses: actions/checkout@v6}]` at the job's indentation, and again on each fix pass, because the step stayed unfixed. A step or job in a flow mapping over several lines got block lines without commas, and the document no longer parsed. `with: {}` got a second `with:` key. A check that reads one line cannot find flow style, because a flow collection can span lines.

**Lesson learned**: a review on 2026-12-10 found three more inputs that got block lines in a flow mapping. The check read the bytes after the slice of a value, but the slice of a quoted value is its decoded value when the text holds it, so it can end before the closing quote (`"feature\\"`, or `"main\` with the quote on the next line). The check also stopped at a line break before the `:` of an explicit key (`? build`), and before the `{` of an `env:` mapping on a later line. A later review found more inputs. A null value (`with: {ref: }`, `env: {A: ~}`) has an empty slice at the end of its key, so the check found the `:` after it instead of `,` or `}`, and the fix added its line as a step key. The slices of `"\\d+"` and `'''a'` are `\d+` and `'a` and start inside an escape, so the byte right before the slice was not the opening quote, and a block value lost its fix.

**Lesson learned**: checked on 2026-12-10. `checkout-persist-credentials` put its line on the line where the value of the first input starts. A `sparse-checkout: |` block scalar got the line as text, once on each fix pass, and `ref:` with its value on the next line no longer parsed. A null `persist-credentials: ~` got `false` written into its key (`persist-credentialsfalse: ~`), because the slice of a null value is empty at the end of its key, and after the next fix passes the key was repeated. A `with:` or `env:` key with nothing after it got a second key, because the parser keeps no value for it and the fix read only the AST.

**Lesson learned**: checked on 2026-12-10. `job-permissions-required` and `job-timeout-minutes-required` put their line right after the `runs-on:` line. When `runs-on` was a block sequence, also one whose entries start at the column of the key, a block mapping (`group:` and `labels:`), or a flow sequence over several lines, the line split the value and the document no longer parsed. Self-hosted runners and runner groups use these forms, and the permissions fix is on by default. Putting the line after the whole value still needed the `runs-on:` line, and the search for it also matched a deeper key. A matrix variable named `runs-on` got the line between its entries. Both fixes now put the line right after the job key.

**Lesson learned**: checked on 2026-12-14. From 1.7.4, the `job-permissions-required` fix did not read the workflow-level `permissions` block. A job-level block replaces that block, and the scopes it does not name are `none`. So a workflow with `id-token: write` at workflow level got `contents: read` or `{}` at job level, the OIDC login failed when the workflow ran, and a second lint reported no issue. The inference table knows only a few actions, so it cannot take the place of what the author declared.

### 9.5 Whitespace Stability

- Fix engine must minimize whitespace churn outside edited ranges.
- Trailing spaces must not be introduced by fixes.
- Existing blank-line grouping should be preserved unless the fix requires adding/removing exactly one logical block.

### 9.6 Fallback Policy

- If style-preserving edit generation fails (for example ambiguous indentation detection), the engine must not emit a potentially destructive fix.
- In that case, diagnostic remains without fix and should include remediation guidance text.

---

## 10. Fix Observability Contract

When a lint result includes diagnostics with fixes, the caller must be able to:

- Query which diagnostics in a `LintResult` have an associated `DiagnosticFix`.
- Count total fixable diagnostics.
- Apply fixes selectively (per-diagnostic or all-fixable).
- Run a dry-run preview mode that emits patch-style diff output without mutating source.

Fix application is a separate operation from linting and must not mutate the `LintResult` or the original source bytes.

### 10.1 JSON `fixable` Semantics

For JSON diagnostics output, `fixable` must represent **"fix-applicable when running with `--fix` under the same effective configuration"** rather than only "this diagnostic currently carries `DiagnosticFix` in check mode".

- `fixable = true` when the diagnostic already carries `DiagnosticFix`.
- `fixable = true` when the rule is fix-applicable in fix mode and all rule-specific prerequisites are satisfied under the current config/flags.
- `fixable = false` when prerequisites are missing (for example, required config defaults are unset, or network-assisted pin remediation is disabled for pinning rules).

This keeps machine-readable JSON aligned with user-observed behavior in `--fix` / `--fix --dry-run`.

### 10.2 Dry-Run Diff Preview

Dry-run preview is an output-only operation for fix review.

- Dry-run must not modify source files.
- Output format should be unified diff style with hunk headers (for example `@@ -a,b +c,d @@`) and `-` / `+` line markers.
- Preview scope should be limited to changed hunks, not full-file dump.
- Implementations should include configurable nearby context lines around each change (recommended default: 1-3 lines).
- Output target is runtime-defined (for example standard output in CLI mode), but behavior must remain deterministic for identical inputs.
- CLI implementations should present fix summary before residual diagnostics in apply/dry-run mode to preserve "what changed" -> "what remains" reading order.

---

## 11. Normative Evaluation Sequence for Exclusion

Exclusion-aware lint evaluation sequence is fixed as follows.

1. Parse workflow and obtain parser diagnostics/AST.
2. Validate exclusion configuration and inline directive syntax (including unknown rule ID errors).
3. Build active rule set.
4. Execute rules and collect rule diagnostics.
5. Apply severity overrides.
6. Sort and deduplicate diagnostics.
7. Apply exclusion/suppression filtering using §5.2 precedence.
8. Emit final diagnostics and suppression observability data (§6.1).

---

## 12. Network-Assisted Pin Remediation

This section specifies the optional network-assisted remediation feature that enables `unpinned-uses` and `unpinned-image` diagnostics to carry auto-fix suggestions by resolving SHA/digest values at fix application time.

### 12.1 Motivation and Scope

§8.3 and §8.4 classify `unpinned-uses` and `unpinned-image` as not auto-fixable because fix generation must not perform I/O. Network-assisted pin remediation is a **separate, opt-in operation** that satisfies this constraint by deferring resolution to an explicit remediation phase distinct from lint execution.

Comparison of reference tools:

| Aspect | pinact | dockerfile-pin | frizbee |
|---|---|---|---|
| GitHub Actions SHA | GitHub REST API | — | GitHub REST API |
| OCI image digest | — | OCI registry HEAD | OCI registry HEAD |
| GitHub token source | `PINACT_GITHUB_TOKEN` → `GITHUB_TOKEN` → keyring → ghtkn → anon | — | `GITHUB_TOKEN` → anon |
| GHES support | Yes (`ghes.api_url`, `ghes.fallback`) | No | No |
| Age filtering for updates | `--min-age` / `PINACT_MIN_AGE` (default 0; update target candidate filtering) | — | — |
| OCI auth | — | `authn.DefaultKeychain` (`~/.docker/config.json`) | `authn.DefaultKeychain` |
| Default excludes | `ignore_actions` (wildcard) | `ignore-images` (glob, negation) | `exclude_branches: [main, master]`; `scratch` always; `latest` by default |
| Separate command | `pinact run` | `dockerfile-pin run` | `frizbee actions` / `frizbee image` |
| Skip sentinel | — | — | `ErrReferenceSkipped` |

Design principles adopted for Seiton:
- Resolution is injected via an interface — not embedded in lint rules.
- Two separate resolver interfaces: one for GitHub Actions SHA, one for OCI image digest.
- Resolution is never called during `Check(utf8Yaml, filePath)`; only during an explicit `Remediate()` operation.
- Resolver caches results in-process to avoid redundant network calls across diagnostics.
- Resolver failures leave the diagnostic without a fix (`on-error: skip` behavior).

### 12.2 Resolver Interfaces

#### 12.2.1 `IActionShaResolver`

Resolves a GitHub Actions or Reusable Workflow reference to a pinned commit SHA.

```
Resolve(owner, repo, ref) -> (sha, tagComment, error)
```

- `owner`: repository owner (e.g. `actions`)
- `repo`: repository name (e.g. `checkout`)
- `ref`: tag, branch, or SHA string as it appears in the `uses:` value (e.g. `v4`, `main`)
- Returns: 40-hex SHA and annotation comment string, error.
  - Default comment: resolved ref string.
  - Canonical promotion: for alias-like version refs (`vN`, `vN.M`), resolver chooses the highest compatible concrete tag on the same resolved SHA when available.
- Returns `(null, null, SkippedError)` when the ref is excluded by configuration (matches `ignore_actions` patterns).
- The SHA and the comment come from an API response, so the fix checks them before it writes them (DP-SAFE-FIX, DP-UNTRUSTED-INPUT). The SHA must be 40 hex characters. The comment must be non-empty and have no white space or control character, as a Git tag name has neither; a line break in it would add YAML to the workflow. When either check fails, the diagnostic gets no fix.

#### 12.2.2 `IImageDigestResolver`

Resolves an OCI image reference to a pinned digest.

```
Resolve(imageRef) -> ImageDigestResolution
```

- `imageRef`: image reference with optional tag (e.g. `node:20.11.1`, `redis`, `ghcr.io/org/image:v1.2.3`). Tagless refs are treated as `latest`.
- Returns: `Digest` = `sha256:<hex>` on success.
- Returns `Digest: null`, `SkipReason: null` when the image does not exist (HTTP 404 from registry) or is already digest-pinned.
- Returns `Digest: null`, `SkipReason: "<reason>"` when the image ref is excluded by configuration (matches `exclude_images`, `exclude_tags`, or `ignore_images`). Remediation appends `SkipReason` to the diagnostic `help:` line.

#### 12.2.3 OCI Registry Protocol: HEAD Manifest + Bearer Token Flow

Implementations must use `HEAD /v2/{repo}/manifests/{reference}` with appropriate `Accept` headers to obtain the digest from the `Docker-Content-Digest` response header. This is rate-limit-friendly: Docker Hub counts `GET /manifests` as a **pull** (charged against the pull-rate quota), whereas `HEAD /manifests` is an **API request** (a separate, more generous quota).

**Bearer token challenge/response flow** (required for Docker Hub official images accessed without stored credentials):

1. Send `HEAD /v2/{repo}/manifests/{ref}` — no auth.
2. If the registry returns `401 Unauthorized` with a `WWW-Authenticate: Bearer realm="...",service="...",scope="..."` header:
   a. Send `GET {realm}?service={service}&scope={scope}` to the auth endpoint.
   b. Parse the JSON response for `access_token` (preferred) or `token`.
   c. Retry `HEAD /v2/{repo}/manifests/{ref}` with `Authorization: Bearer {token}`.
3. If the registry returns `200 OK`, read `Docker-Content-Digest` header value.
4. If the registry returns `404 Not Found` (at any stage), return no digest without error.
5. For any other non-success status, surface as a resolution error.

Security constraints on the bearer token flow:
- The `realm` URL obtained from `WWW-Authenticate` **must** use HTTPS. HTTP realm URLs are rejected without making a request.
- The flow is only triggered when the initial request is unauthenticated. If Basic credentials are found in `~/.docker/config.json`, they are sent on the first request and the bearer challenge flow is skipped (401 with Basic auth → error, not retry).

**Why HEAD does not consume the Docker Hub pull quota:**

Docker Hub's pull limit (e.g. 100 pulls/6 hours for anonymous users) is charged when a client downloads at least one layer (i.e. performs a `GET /v2/{repo}/blobs/` request). A `HEAD /v2/{repo}/manifests/{ref}` request retrieves only response headers — no manifest body, no layer data — and is not counted as a pull. This is why tools like `dockerfile-pin` and Seiton use HEAD for digest resolution.

**Lesson learned:**
Using HEAD for digest resolution is the correct approach (confirmed across reference implementations). Implementations must also support the anonymous bearer token challenge flow (RFC 6750), because Docker Hub official images (e.g. `node:20`, `python:3.12`) require it when no Docker credentials are configured.

### 12.3 Configuration

Network-assisted pin remediation is disabled by default. It must be explicitly enabled via the `fix` section (§5.12) and uses `network` settings (§5.13).

#### 12.3.1 `fix.pinning.enable-network` / `fix.images.enable-network`

When `false` (the default), no resolver is instantiated and the corresponding diagnostics carry no fix. When `true`, resolver implementations may be provided. Actions SHA pinning and OCI image digest pinning can be enabled independently.

#### 12.3.2 Token Resolution

Token resolution and network behavior (GHES, timeouts, concurrency, redirect safety) are specified in §5.13 and apply to all network-dependent features including pin remediation.

#### 12.3.3 `fix.pinning.ignore-actions`

List of `{uses, ref}` wildcard patterns (`*` matches any sequence, `?` matches single char) to skip during Actions SHA resolution. Equivalent to pinact's `ignore_actions`. Common use case: SLSA reusable workflows where the caller must not pin the SHA. No regex — wildcard matching only, eliminating ReDoS risk.

#### 12.3.4 `fix.pinning.exclude-branches`

Branch names (exact string match, ordinal) to never pin. Default: `["main", "master"]`. Matches frizbee's default behavior. Rationale: pinning a branch reference to its current SHA is semantically incorrect — the intent of a branch ref is to track the branch tip.

#### 12.3.5 `fix.pinning.min-age-days`

Minimum age in days a tag must have before it is considered eligible for SHA pinning. Default: `14`.

Rationale: a tag that was pushed very recently may be subject to a supply-chain compromise or rollback and should not be immediately trusted for pinning. Requiring a minimum age gives the community time to detect anomalies before a tool pins to a potentially malicious SHA.

When `min_age_days: 0`, the age constraint is disabled entirely and all tags are eligible regardless of creation time.

Age is computed from the later of the tag creation date (`tagger.date` for annotated tags; `commit.committer.date` for lightweight tags) and the current UTC time at resolution time.

Current implementation behavior:

1. If the requested ref is version-like (`vN`, `vN.M`, `vN.M.P`), resolver builds a candidate set from GitHub Releases first, then Tags as fallback.
2. Candidates are restricted to the same version family as the requested ref (for example `v4` -> `v4.*`, `v4.1` -> `v4.1.*`).
3. Candidates newer than cutoff are excluded (`published_at` for releases, `commit.committer.date` for tags).
4. Resolver selects the highest eligible candidate (semver-first ordering with deterministic string fallback), then resolves that candidate tag to SHA.
5. If no eligible candidate exists, remediation returns skip (no fix).

When the requested ref is not version-like, resolver keeps direct ref resolution and applies age gate to that resolved target.

Ref resolution order for `IActionShaResolver`:

1. Attempt `refs/tags/{ref}` first.
2. If tag lookup returns not found, attempt `refs/heads/{ref}` as branch fallback.
3. If neither exists, resolution fails according to `network.on-error`.

Rationale:
- GitHub Actions ecosystem commonly uses moving branch aliases such as `v1`.
- Without branch fallback, `min-age-days: 0` still cannot pin `owner/repo@v1` when `v1` is a branch but not a tag.

#### 12.3.6 `fix.images.exclude-images` and `fix.images.exclude-tags`

Image and tag names to skip during digest resolution. `exclude-images` and `exclude-tags` match complete names after trimming and lowercasing. Use `ignore-images` for glob patterns.

- `scratch` is always excluded regardless of configuration (enforced by resolver, matching frizbee's `MergeUserConfig` safety invariant).
- `latest` is excluded by default (matches frizbee's default `ExcludeTags`). Rationale: pinning `latest` is semantically vacuous — it will drift immediately.
- An entry without a registry host matches the repository path on any registry. An entry with a host matches only that registry.
- Docker Hub names are compared as Docker reads them, in the entries and in the image references: no host, `index.docker.io`, and `registry-1.docker.io` all mean `docker.io`, and a Docker Hub name with one segment is an official image under `library/`. So `library/ubuntu`, `docker.io/ubuntu`, and `docker.io/library/ubuntu` in `exclude-images` each match `ubuntu:24.04`, `docker.io/ubuntu:24.04`, and `index.docker.io/library/ubuntu:24.04`. An official image also matches by its short name (`ubuntu`), in `exclude-images` and in `ignore-images`. In an `ignore-images` pattern, a one-segment path behind a Docker Hub host gets `library/` unless it holds `**`: `docker.io/ubu*` covers official images, and `docker.io/**` covers all of Docker Hub.
- Why: an entry keeps seiton from asking the registry about an image. Before, an entry matched only references in its own spelling, so `docker.io/library/ubuntu` did not skip `ubuntu:24.04`, and seiton sent the request that the entry was meant to stop.

### 12.4 Resolution Caching

- Both resolvers must cache successful results in-process for the duration of a single remediation call.
- Cache key for `IActionShaResolver`: `(owner, repo, ref)`.
- Cache key for `IImageDigestResolver`: fully-qualified image reference string.
- Error results (non-skip, non-success) must not be cached to prevent false-negative propagation across files.
- Cache must be concurrency-safe.

### 12.5 Pin Fix Format

#### 12.5.1 Actions SHA Fix Format

An `unpinned-uses` diagnostic fix replaces the `@ref` portion of the `uses:` value. It is withheld for the step references listed in §4.5.4. Reusable workflow calls remain eligible.

- Before: `uses: actions/checkout@v6`
- After: `uses: actions/checkout@<sha40> # v6.0.2`

The separator between SHA and comment defaults to ` # ` (matches pinact's `separator` default). Comment usually follows the resolved ref string; for alias-like version refs (`vN`, `vN.M`) Seiton promotes the comment to the highest compatible concrete tag on the same commit when available (for example `v1` -> `v1.0.2`).

The comment must not become part of the value, and it must not hide the rest of the line:

| Form of the value | Fix |
|---|---|
| Plain | `uses: actions/checkout@<sha40> # v6.0.2` |
| Quoted | After the closing quote: `uses: "actions/checkout@<sha40>" # v6.0.2` |
| Before an existing comment | `uses: actions/checkout@<sha40> # v6.0.2 # existing` |
| More YAML follows on the line, such as `,` or `}` of a flow mapping | SHA without a comment: `{uses: actions/checkout@<sha40>, id: x}` |
| Block scalar (`>-`, `\|-`) | SHA without a comment |
| Plain, on a line after its key, when there is more than white space between them (`uses: # note`) | SHA without a comment, because the fix does not tell it apart from a block scalar |
| Ends with white space or a line break, such as a block scalar without `-` | No fix. The rule does not accept a SHA with white space after it |

If the ref is already a 40-hex SHA, it is considered already pinned; no fix is generated.

When a quoted value decodes to a different value from its source slice, rewrite it before using a pin fix (§4.5.5). The SHA is resolved from the owner, repository, and ref in the source slice.

**Edit anchor resolution:** Pin fixes replace the full `uses:` reference string (for example `actions/checkout@v6`), but the diagnostic `TextRange` may cover only the `@ref` suffix. When the same reference string appears multiple times in one file, edit offset resolution must use the diagnostic anchor (the `@ref` range start) to select the occurrence whose byte span contains that anchor—not the file's first textual match.

#### 12.5.2 OCI Digest Fix Format

An `unpinned-image` diagnostic fix appends `@sha256:<hex>` to the image reference, preserving the tag:

- Before: `image: node:20.11.1`
- After: `image: node:20.11.1@sha256:<hex>`
- Before: `uses: docker://ghcr.io/astral-sh/uv:latest`
- After: `uses: docker://ghcr.io/astral-sh/uv:latest@sha256:<hex>`

Tag is preserved (not replaced). This matches dockerfile-pin's output format. The digest is appended as `@sha256:...` so the image still references the same named tag, but is now content-addressed.

A value that ends with white space or a line break, such as a block scalar without `-`, gets no fix. The resolver ignores the white space, but the rule does not accept a digest with white space after it.

If the image reference already contains `@sha256:`, it is considered already pinned; no fix is generated.

### 12.6 Integration with Fix Catalog

When `fix.pinning.enable-network: true` and/or `fix.images.enable-network: true` and resolvers are injected:

| Rule ID | Fix Feasibility (with network) | Notes |
|---|---|---|
| `unpinned-uses` | ✓ Fixable (network-assisted) | Via `IActionShaResolver`. Not for the references listed in §4.5.4 |
| `unpinned-image` | ✓ Fixable (network-assisted) | Via `IImageDigestResolver` |

When `enable-network: false` (default), these rules remain ✗ Not auto-fixable as specified in §8.4.

### 12.7 Separation from Lint Contract

- `Check()` never performs network I/O; §8.3 is unchanged.
- `Remediate(diagnostics, resolvers)` is a separate entry point that accepts pre-collected diagnostics and resolver implementations.
- Callers are responsible for constructing and injecting resolver implementations; lint rules do not hold resolver references.
- The fix data model (§8.1) is unchanged — network-assisted fixes are `DiagnosticFix` values like any other.

### 12.8 Observability

When remediation is run:
- Callers can count how many `unpinned-uses`/`unpinned-image` diagnostics received fixes vs. were left without fix (skipped or failed).
- Skip reason (excluded by config) and failure reason (network error) must be distinguishable in the returned result.
- An `unpinned-uses` diagnostic without a reference to resolve, such as one whose remediation is withheld (§4.5.4), is neither skipped nor failed, because no resolution is attempted.
- Resolver implementations should log resolution attempts at debug level and failures at warning level.
