# Seiton Linter C# Implementation Specification

> C# implementation specification for the linter contract defined in `.github/docs/Seiton_Linter_spec.md`. This document captures C# runtime structures and behavior for rule execution, exclusion/suppression, and diagnostic output. See `.github/docs/Seiton_Linter_go_spec.md` for the Go target. Both language specs share the same outline; only language-specific content differs. Parser behavior is specified in `.github/docs/Seiton_Parser_spec.md` and `.github/docs/Seiton_Parser_csharp_spec.md`.

> **Cross-document synchronization rule**: `.github/docs/Seiton_Linter_spec.md` is the source of truth. When this C# spec is updated, also review and update `.github/docs/Seiton_Linter_spec.md` and `.github/docs/Seiton_Linter_go_spec.md` in the same PR/commit scope.

---

## 0. C# Preamble

### 0.1 Contract

This document defines the C# implementation contract for linter behavior under `Seiton_Linter_spec.md`.

In scope:

- `LintEngine` orchestration in C#
- `IPass` / `IRule` callbacks and traversal integration
- Rule configuration and exclusion/suppression application model
- Suppression observability output model in C# result types

Out of scope:

- YAML parse algorithm details
- AST schema definitions

### 0.2 Overview

The Seiton Linter C# implementation provides:

1. Input document kind classification and parse-first lint entrypoint (`LintEngine.Check`)
2. Visitor/pass traversal for workflow/event/job/step callbacks
3. Rule pack orchestration via `RuleCatalog`
4. Deterministic diagnostics post-processing (sort/dedup/filter)
5. Exclusion/suppression application and observability output (contract-driven)
6. GitHub Actions context-dependent expression semantic validation (via `ExprUndefinedVarRule` and expression semantic analyzer)

Inline suppression observability distinguishes C# result sources for file, job, step, and next-line directives. Step-scoped inline suppression is reported as `SuppressionSource.InlineStep` when it is the representative source for a suppressed diagnostic.

> **Boundary note**: Under the refined expression validation boundary (`Seiton_spec.md` §3), the linter owns GitHub Actions context-dependent expression validation: context availability, function availability by workflow position, dynamic property existence, and workflow-site-aware type suitability. The current C# implementation exposes an optional expression-artifact hook; when attached, the linter consumes those artifacts without re-parsing, and otherwise falls back to its existing expression parse cache.

### 0.3 Structure

Representative implementation surface:

- `LintEngine`
- `LintConfig`
- `LintResult`
- `WorkflowVisitor`
- `IPass`
- `IRule`
- `RuleCatalog`
- `RuleDescriptor`
- `RuleStatus`
- `RuleListResolver`

Current public ergonomics note:

- Rules read the AST exclusively through `readonly struct` Ref facades (`WorkflowRef` / `JobRef` / `StepRef` / `EventRef` / `StringRef`, list/map refs — see `Seiton_Parser_csharp_spec.md` §2.2): `LintResult.Workflow` returns `WorkflowRef`, `LintResult.ActionMetadata` returns `ActionMetadataRef`, and visitor callbacks receive refs. Default refs represent absence (`HasValue == false`) and chain safely without throwing.
- `LintResult` mirrors `ParseResult` value-resolution helpers for external callers (`GetString(StringNodeId)`, `GetString(Utf8Slice)`, `GetUtf8`, `GetBool/GetInt/GetFloat`, `GetRange`, copy methods).
- `RuleBase` exposes protected scalar-resolution helpers with the same public-type vocabulary so external custom rules can resolve `StringNodeId` / `BoolNodeId` / `IntNodeId` / `FloatNodeId` (e.g. cached handles) without any `AstArena` access.
- `AstArena` itself is internal implementation detail and not part of the public extension contract.

### 0.4 Runtime Model

Linter runtime assumes parser output as structural input and never reparses YAML structure.

- Parse result consumed first
- Rule traversal performed next
- Diagnostics collected, post-processed, and filtered by linter policies

### 0.5 Design

1. Keep parser/linter responsibility boundary strict.
2. Keep lint output deterministic for identical input/config.
3. Keep rule/exclusion policy behavior aligned with language-agnostic linter contract.
4. Keep the implemented rule catalog aligned with the rule inclusion policy in `Seiton_Linter_spec.md` §1.1; C# runtime-specific rules must not reintroduce style-only or tool-preference-only checks.

---

## 1. C# Runtime Surface

Primary types:

- `LintEngine`
- `LintConfig`
- `LintResult`
- `WorkflowVisitor`
- `IPass`
- `IRule`
- `RuleCatalog`
- `RuleDescriptor`
- `RuleStatus`
- `RuleListResolver`

---

## 2. Entry Point Mapping

Shared contract (`Seiton_Linter_spec.md` §2):

```
Check(utf8Yaml, filePath) -> LintResult
```

C# mapping:

- `LintEngine.Check(byte[] utf8Yaml, string filePath)` — parse-and-lint in one call
- `LintEngine.Check(ParseResult parseResult, byte[] utf8Yaml, string filePath, LintConfig? config = null)` — lint a pre-parsed result without re-parsing

Normative behavior follows `Seiton_Linter_spec.md` for:

- parser kind classification/routing
- parse-first flow
- fatal parse short-circuit
- rule execution
- deterministic post-processing

Current C# routing note:

- `LintEngine.Check` uses parser kind classification and executes rule traversal with per-rule kind filtering.
- When parser final classification is `Unknown`, `LintEngine.Check` falls back to the parser path-hint kind for result metadata so fatal parse errors on files like `action.yml` still report stable `DocumentKind` and rule-activation metadata.
- Each `IRule` declares document-kind applicability, and `LintEngine` activates only rules that support the finalized kind.
- `RuleBase` default applicability includes both workflow and action-metadata documents.

Reference runtime shape:

```csharp
public sealed class LintEngine
{
	public LintResult Check(byte[] utf8Yaml, string filePath)
	{
		// 1. Parse(utf8Yaml, filePath) -> ParseResult / internal ParseResultData
		// 2. Construct IRule set
		// 3. WorkflowVisitor.Visit(workflow)
		// 4. Collect diagnostics from each Rule
		// 5. FilterErrors -> Sort + Dedup -> Output
	}

	public LintResult Check(ParseResult parseResult, byte[] utf8Yaml, string filePath, LintConfig? config = null)
	{
		// Uses existing ParseResult without re-parsing.
		// Document kind is inferred from AST content; falls back to file-path hint
        // when AST is absent (fatal parse). Caller retains ParseResult ownership
        // and must keep it alive until the returned LintResult is disposed,
        // because LintResult borrows the parse arena for string/AST resolution.
	}
}
```

### 2.1. Multi-File Parallel Execution

Shared contract reference: `Seiton_Linter_spec.md` §2.1.

C# implementation:

- `CheckCommand` dispatches files via `Parallel.For` with `MaxDegreeOfParallelism = Environment.ProcessorCount`.
- Each worker thread owns an independent `LintEngine` instance via `ThreadLocal<LintEngine>`. No engine state is shared across threads.
- Results are written to a pre-allocated `FileCheckResult[]` slot array indexed by file position, guaranteeing deterministic aggregated diagnostic and summary output order.
- Each worker calls `CopyDiagnostics()` to create caller-owned diagnostic copies that survive engine reuse.
- Sequential fast path: when `resolvedFiles.Length <= 1`, input is stdin, or `Environment.ProcessorCount <= 1`, a single `LintEngine` is used without `Parallel.For`.

### 2.2 CLI UX Mapping

- `CheckCommand` maps JSON `fixable` semantics to fix-mode eligibility by enabling fix evaluation for `--format json` lint runs (without applying edits).
- `FixCommand` emits summary before residual diagnostics for apply/dry-run mode; `--fix --check` keeps diagnostics-first behavior.
- `JobTimeoutMinutesRequiredRule` emits `Help` when `fix.defaults.job-timeout-minutes` is missing so users can enable conditional auto-fix explicitly.
- Verbose mode includes excluded-file observability:
  - `--verbose`: count + preview list
  - `-vv`: full excluded path list
- No-config + high-volume lint output in text mode emits an init hint (`seiton init`) to improve first-run guidance.
- When no `FILES` are given and `<cwd>/.github/actions/`, `<cwd>/action.yml`, or `<cwd>/action.yaml` exists while `--include-actions` is off, `CheckCommand` emits a one-line `notice:` on stderr before file discovery (independent of verbose mode and diagnostic count).

---

## 3. Pass/Rule Mapping

Shared contract reference:

- `Seiton_Linter_spec.md` §4.1, §4.2, §4.3

C# mapping:

- `IPass` callbacks
- `WorkflowVisitor.Visit(Workflow)` traversal order
- `IRule : IPass` + `SetConfig` + `GetDiagnostics`

### 3.1 Pass Interface

```csharp
public interface IPass
{
	void VisitWorkflowPre(WorkflowRef workflow);
	void VisitWorkflowPost(WorkflowRef workflow);
	void VisitActionMetadataPre(ActionMetadataRef metadata);   // default no-op
	void VisitActionMetadataPost(ActionMetadataRef metadata);  // default no-op
	void VisitEvent(EventRef ev);
	void VisitJobPre(JobRef job);
	void VisitJobPost(JobRef job);
	void VisitStep(StepRef step);
}
```

Callbacks receive readonly-struct Ref facades (`Seiton_Parser_csharp_spec.md` §2.2), not node objects.

### 3.2 Visitor

```csharp
public sealed class WorkflowVisitor
{
	private readonly List<IPass> passes = [];

	public void AddPass(IPass pass) => passes.Add(pass);

	public void Visit(WorkflowRef workflow)
	{
		foreach (var pass in passes)
			pass.VisitWorkflowPre(workflow);

		foreach (var ev in workflow.On)          // EventRefList
		{
			foreach (var pass in passes)
				pass.VisitEvent(ev);
		}

		foreach (var (_, job) in workflow.Jobs)  // JobRefMap → JobRef
		{
			foreach (var pass in passes)
				pass.VisitJobPre(job);

			foreach (var step in job.Steps)      // StepRefList; empty when absent
			{
				VisitStepRecursive(step);        // VisitStep, then recurse into parallel children
			}

			foreach (var pass in passes)
				pass.VisitJobPost(job);
		}

		foreach (var pass in passes)
			pass.VisitWorkflowPost(workflow);
	}
}
```

Step traversal recurses into `parallel:` child steps (`step.Exec.AsParallel().Steps`). `WorkflowVisitor.VisitActionMetadata(ActionMetadataRef)` provides the equivalent traversal for action-metadata documents (`VisitActionMetadataPre` → composite `runs.steps` via `VisitStep` → `VisitActionMetadataPost`).

Traversal order:

```
VisitWorkflowPre(workflow)      // all passes
	for each event in workflow.On:
		VisitEvent(event)       // all passes
  for each job:
	VisitJobPre(job)            // all passes
	for each step:
	  VisitStep(step)           // all passes
	VisitJobPost(job)           // all passes
VisitWorkflowPost(workflow)     // all passes
```

### 3.3 Rule Interface

```csharp
public interface IRule : IPass
{
	RuleId Id { get; }
	string Name { get; }
	bool SupportsDocumentKind(DocumentKind documentKind);
	IReadOnlyList<Diagnostic> GetDiagnostics();
	void SetConfig(LintConfig config);
}
```

Each rule inspects AST refs in `IPass` callbacks and accumulates diagnostics internally.

### 3.4 Current C# Default Rule Pack

The current default rule scope in C# is:

> **Detail policy:** Rule behavior is defined in `Seiton_Linter_spec.md` §4.4. User-facing detail (path lists, examples, remediation) lives in [`docs/rules.md`](../../docs/rules.md). This table only records C#-specific implementation notes.

| Rule ID | C# Implementation Notes |
|---|---|
| `job-structure` | — |
| `reusable-workflow` | Resolves `./` and `$/` through `ActionRefHelpers.ResolveLocalReferenceBaseDirectory` and parses the local workflow to read its contract. Enforces `$/.github/workflows/{filename}` and rejects `$/` when GHES is configured. A local contract retains the first job per request mode because later jobs with the same mode cannot be the first to exceed a caller's cap. |
| `permissions` | — |
| `deprecated-permissions` | Retired-scope notes come from `PermissionScopes.GetDeprecationNote` (generated from `data/sources/permissions/github/permissions.json`); lookup is UTF-8 span based so active scopes materialize no strings. |
| `popular-action-inputs` | Catalog-driven via `PopularActions` generated code. Edit-distance uses `EditDistance` helper. |
| `outdated-action-runner` | Reads `GetMaxDeprecatedMajorVersion()`, `GetMaxNode20MajorVersion()`, and `GetRunsUsing()` from the `PopularActions` generated catalog. The major of the ref is parsed from the UTF-8 span; a message is built only when a diagnostic is reported. |
| `unpinned-uses` | Local action existence checks use `ActionRefHelpers.ResolveLocalReferenceBaseDirectory` / `NormalizeFullPath`; on GitHub.com valid `$/` resolves from the repository root and is excluded from remote pinning checks. Invalid containment and configured-GHES cases receive explicit diagnostics. `LintConfig.GetWorkflowLock()` resolves lockfile state on demand from a fully qualified `FilePath`, also for in-memory YAML. Set `LintConfig.ReadWorkflowLockfile` to `false` to lint without the lockfile. Local action checks still use the path. `LintConfig.WorkflowLockfile` (internal, for the Playground) gives a lockfile already parsed by `ActionsLockfileParser`, with a repository-relative `FilePath`. When it is set, `WorkflowLock.ResolveGiven` makes the state from it, and the disk is not read whatever `ReadWorkflowLockfile` says. The caller parses it once and gives the same result to each run. `ActionsLockfileStore` keeps one parsed lockfile per repository root per `LintEngine` and reads it again when its size or last write time changes. For a repository with a lockfile it also keeps the file names of `.github/workflows`, and lists them again when the last write time of the directory changes. Whether that directory is missing or has exactly this spelling on disk is checked once per repository root for each `LintEngine`, so a later rename is not seen. Read errors are not kept. Repository root discovery for a fully qualified path (`LintConfig.GetRepositoryRoot()`, the lockfile state, and the local output resolvers of `expr-undefined-var`) uses one `RepositoryRootCache` per `LintEngine`. It keeps whether each directory has a `.git` entry for the life of the engine, so a `.git` entry that is created or removed later is not seen. Thus the next workflow of a known repository costs one file system call (size and time of the lockfile), and a second one (time of `.github/workflows`) when the repository has a lockfile. A file name that is on the kept list as typed is not looked up again. These calls stay per file so that a changed lockfile, a new workflow file, and a moved workflow directory are seen between runs. Measured per file (Windows, temporary repository on the system drive, 8 workflows of 3 steps on one engine, minimum of rounds; `WorkflowLockfileBenchmark` lints the same files): without a lockfile 380 → 150 µs and 11.4 → 8.4 KB, with a lockfile 440 → 175 µs and 11.8 → 7.7 KB, against 17 µs and 3.5 KB for a relative path. One file system call costs about 30 µs on that volume and about 3 µs on another drive of the same machine, so the gain depends on the volume. `local-action-inputs` looks at the disk only for a step that uses a local action (see its row), so a workflow without one costs about 55 µs without a lockfile and 100 µs with one. After lockfile resolution, matching a covered ref requires no allocation. A step `uses:` is classified by its source text (`StringRef.Value`), as a job `uses:` is. |
| `escaped-uses` | Reports when `StringRef.HasEscapes` is true for a step or job `uses:`. The message limits each preview to 128 UTF-16 code units and keeps the source range of the scalar. |
| `unpinned-image` | — |
| `dangerous-triggers` | — |
| `job-permissions-required` | Auto-fix uses `supplemental-required-permissions.json`. |
| `needs-graph` | — |
| `shell-name` | — |
| `runner-label` | Uses `RunnerLabels.g.cs` generated data. The deprecation check runs only on labels that passed the known-label check, so a retired label gets one unknown-label diagnostic and never both. |
| `runner-no-latest` | — |
| `id-naming` | — |
| `glob-pattern` | — |
| `deny-write-all` | — |
| `credentials` | — |
| `template-injection` | — |
| `unsound-contains` | — |
| `fake-ternary` | Visits the operands of a chain of `\|\|` in order and checks each `cond && a` with the operand after it as `b`. `a` is the last operand of the chain of `&&`. Before 2026-12-02 the rule looked for a `\|\|` node with a `&&` node as its left operand, so it found the idiom only in the first operand of a chain (`a \|\| c && 'x' \|\| 'y'` was not reported), and a long chain gave results that depended on its grouping. A `&&` or `\|\|` of booleans counts as a boolean `a` or `b`. The type inference takes `&&` and `\|\|` as any type, so before 2026-12-04 a condition such as `e == 'push' && r == 'main' \|\| e == 'dispatch' && i == 'true'` was reported, against the rule's own contract. |
| `bot-conditions` | Uses `BotActors` generated dataset. `!=` exclusion checks are gated by `strict-detection` rule config (default `false`). |
| `expr-undefined-var` | The line and column of each `${{ }}` of a value are counted from the one before (`ExpressionLocator`), not from the start of the value, which took 0.1 to 0.2 s for a 160 KB value. `CheckTemplateType`/`CheckTemplateTypeWithOverrides` for `${{ }}` type checks. `CheckEnvMappingType` for `env: ${{ expr }}`. `ValidateIndexAccess`/`ValidateIndexAccessWithOverrides` for index type checks. Uses `LocalActionOutputResolver` and `LocalReusableWorkflowOutputResolver`. |
| `run-env-context-direct-use` | `RunEnvContextDirectUseRule`: simple `${{ env.* }}` is fixable to shell variable form. Diagnostics are suppressed in no-expand contexts by default (single-quoted shell strings and single-quoted heredocs). `rules.run-env-context-direct-use.strict: true` re-enables shell single-quoted diagnostics; no-expand heredoc suppression remains. Shared diagnostic/fix matrix: `Seiton_Linter_spec.md` §5.8.13. |
| `run-secrets-context-direct-use` | `RunSecretsContextDirectUseRule`: keeps diagnostics in shell single-quoted no-expand contexts and emits shell no-expand specific manual-refactor guidance when fix is unavailable. Shared diagnostic/fix matrix: `Seiton_Linter_spec.md` §5.8.13. |
| `run-inputs-context-direct-use` | Suppresses diagnostics in no-expand contexts by default (single-quoted shell strings and single-quoted heredocs). `rules.run-inputs-context-direct-use.strict: true` re-enables shell single-quoted diagnostics without auto-fix; no-expand heredoc suppression remains. Shared diagnostic/fix matrix: `Seiton_Linter_spec.md` §5.8.13. |
| `secrets-whole-context-access` | Checked in `run:`, `env:`, and `with:` sinks at step and job level. |
| `checkout-persist-credentials` | — |
| `checkout-unsafe-pr` | Implemented as a `VisitStep` checkout input check for workflow and action-metadata composite steps. Literal `true` values are fixable to `false`; expression values emit diagnostics without fixes. |
| `artipacked` | Implemented as `VisitJobPost` step-order scan. Tracks unsafe legacy/v6+ checkout state and re-evaluates exclusion lines against tracked legacy checkouts using job-local temporary storage. V6+ runner-temp warnings are suppressed only by recursive subtree exclusions (for example `!../../_temp/**` or workspace-prefixed equivalents), not by bare or shallow `_temp` exclusions. Deferred scope does not implement checkout `with.path` correlation. |
| `background-steps` | Implemented as `VisitJobPost` via `BackgroundStepFlowAnalyzer`: one-pass job step simulation with forward scan on registry miss. Skips jobs without background flow. Attaches `structure-path` metadata for CLI structure snippets. |
| `workflow-secrets` | — |
| `job-secrets` | — |
| `local-action-inputs` | Local action metadata resolution uses `ActionRefHelpers`; `./`, `../`, and GitHub.com `$/` references are supported. The `$/` repository root prefers `.git` worktree markers, and `./` uses the base directory of `Seiton_Linter_spec.md` §4.5.2. Containment rejects links/reparse points, and caches use OS-aware filesystem path comparison. Only a step that uses a local action looks at the disk. The check that the workflow file exists comes after the step kind and the `uses:` form, so in-memory content with a path that is not on disk is still not checked, and the other steps cost no file system call. Measured per file with a fully qualified path (Windows, temporary repository on the system drive, 8 workflows of 3 steps without a local action, minimum of rounds): 165 → 55 µs without a lockfile and 215 → 100 µs with one, the same as with the rule off. Allocation does not change. |
| `action-shell-is-required` | Scoped to action-metadata documents. |

Scope notes:

- Parser diagnostics remain primary for YAML shape and required-key errors.
- Rule diagnostics add policy and metadata checks over parsed AST.
- `LintEngine` defaults to `RuleCatalog.CreateDefaultRules()` for local rules and `RuleCatalog.CreateOnlineRules()` for network-assisted rules, applies priority sort, then deduplicates identical diagnostics.
- Network-assisted rule IDs (`known-vulnerable-actions`, `impostor-commit`, `ref-confusion`, `stale-action-refs`) are registered in `RuleCatalog` with `IOnlineRule` factories. They extend `OnlineRuleBase` (which extends `RuleBase`) and participate in `WorkflowVisitor` traversal to collect `ActionAuditTarget` references. A first lint collects the targets; `OnlineAuditEngine.ResolveAsync` resolves them into `OnlineAuditResults`; a lint with `LintConfig.OnlineAudit` set calls `EvaluateTarget` during traversal, and `FinalizeRuleDiagnostics` applies severity overrides and suppression to the online diagnostics like any other rule. The CLI (`OnlineAuditSession`) is created only when `impostor-commit`, `ref-confusion`, or `stale-action-refs` is enabled (`LintEngine.IsRuleEnabled(RuleId, LintConfig)`), because `known-vulnerable-actions` has no advisory source. It runs the first lint over all files once, resolves all targets together, and returns the bytes it read, which `check` lints instead of reading the files again. It resolves a target that a fix writes before the final lint of that file. These rules are opt-in (disabled by default; enabled via `rules.<rule-id>.enabled: true`). **`OnlineAuditEngine`** accepts **optional** `fix.pinning.ignore-actions` entries (`IReadOnlyList<IgnoreActionEntry>`): patterns use **wildcard matching** (`*` / `?`), not regex. No ReDoS risk. Same semantics as `GitHubActionShaResolver.TryGetSkipReasonForUsesRef(...)`. `OnlineAuditResults.IsIgnored` matches the patterns against the ref as written of a target, so the answer does not depend on which targets were resolved first. The engine adds no lookup for a matched target, `OnlineRuleBase` does not evaluate it, and another target that needs the same reference still looks it up. `ResolveAsync` runs the lookups with `Parallel.ForEachAsync` (`MaxDegreeOfParallelism` = `network.max-concurrency`), so with `on-error: fail` the first exception cancels the others and is the one thrown. The engine applies no timeout of its own.
- `ActionAuditTarget.LockedCommit` holds the SHA-1 commit that `actions.lock` records for a step of an onboarded workflow (`WorkflowLock.TryGetLockedCommit`, same coverage as `unpinned-uses`, escaped `uses:` excluded). `Commit` is that commit or a SHA as written. `OnlineAuditEngine` looks up the ref as written and the locked commit separately, each with the advisory and the resolution.
- `ActionRefResolver(HttpClient, GitHubNetworkConfig, TimeSpan? requestTimeout, string? trustedGhesApiUrl)` applies `requestTimeout` to each request and throws `TimeoutException` past it. The tag read that lookups share takes no cancellation token, and the timeout still ends each page. With `ghes-fallback`, the API host is decided once per repository by `GET repos/{owner}/{repo}` on GHES (404: github.com).
- `ActionRefResolution.Reachability` (`CommitReachability`: `Unknown`, `Reachable`, `Unreachable`) answers whether a branch or tag contains the commit. `ActionRefResolver` asks the tag list and `branches-where-head`, then, for a repository on github.com, the web endpoint `branch_commits` (no token; any failure, a timeout included, is `Unknown`), then the compare API against the default branch. Only `branch_commits` answers `Unreachable`. `IsTagListComplete` is false when the repository has more than `MaxTagPages` (10) pages of 100 tags; the tag list is read once per repository. A commit that the repository does not have answers 404 or 422; both are `CommitExists: false`. Linter spec §4.5.7 records the decisions.
- Rule ID stability and compatibility policy follow `Seiton_Linter_spec.md` §4.4.
- Cross-rule guardrail: `RunContextDirectUseAnalyzer.ShouldSuppressNoExpandDirectUseDiagnostic(...)` is the shared suppression gate for env/inputs no-expand context handling. Secrets intentionally diverges to keep diagnostics in shell single-quoted contexts.
- No-expand heredocs: the bodies are found in one scan of the document and kept in `LintConfig` for the run. A heredoc can start in an earlier step, so the state at one expression depends on all lines before it. A scan for each expression made lint and fix time grow with the square of the number of expressions.

### 3.5 Rule Catalog Introspection API

Public types for rule catalog introspection (used by `seiton rules` CLI command):

```csharp
// Describes a lint rule's static metadata without requiring instantiation for lint purposes.
public readonly record struct RuleDescriptor(
    string Id,
    string Name,
    bool IsOptIn,
    bool IsOnline,
    bool SupportsWorkflow,
    bool SupportsAction,
    string DefaultSeverity,
    bool SupportsAutoFix);

// Describes a rule's effective enabled state given a configuration.
public readonly record struct RuleStatus(
    RuleDescriptor Rule,
    bool Enabled,
    string Reason);
```

- `RuleCatalog.GetAllRuleDescriptors()` (internal) returns cached `IReadOnlyList<RuleDescriptor>` covering all registered rules (default local + online). Uses `Lazy<RuleDescriptor[]>` for thread-safe one-time initialization. External consumers access rule metadata through the public `RuleListResolver` facade.
- `RuleListResolver.Resolve(LintConfig?)` (public) computes `IReadOnlyList<RuleStatus>` reflecting the effective enabled/disabled state for each rule under the given configuration.
- `DefaultSeverity`: `"error"`, `"warning"`, `"info"`, or `"mixed"` (rule emits diagnostics at multiple severity levels depending on the specific condition).
- `SupportsAutoFix`: `true` when the rule can produce `DiagnosticFix` payloads for at least some of its diagnostics.

Reason values: `"default"`, `"config (enabled)"`, `"config (disabled)"`, `"opt-in (not configured)"`.

---

## 4. Exclusion and Suppression Mapping

Shared contract reference:

- `Seiton_Linter_spec.md` §5, §6.1, §11

C# implementation must provide:

- config-based exclusion matching
- inline next-line directive handling
- unknown rule-id as configuration error
- unknown exclusion `job.id` validation scoped to workflows whose path matches the exclusion `file` glob (`LintEngine.NormalizeExclusions`)
- exclusion `rules: ["*"]` normalized to all-rules suppression (`ExclusionNormalizer.IsAllRulesWildcard`)
- configuration diagnostics for exclusions attributed to `LintConfig.ConfigFilePath` when set
- severity override application
- suppression observability in `LintResult`

### 4.1 Rule-Specific Configuration Mapping

Shared contract reference:

- `Seiton_Linter_spec.md` §5.8

C# implementation must support rule-specific configuration within `rules.<rule-id>` entries. Each rule accepts the shared `Enabled` / `Severity` keys plus rule-specific keys.

Additive merge (`effective = built-in U user-extended`) is used for all additive list keys:

- `rules.dangerous-triggers.events`
- `rules.runner-label.known-hosted-labels`
- `rules.credentials.public-registries`
- `rules.cache-poisoning-trigger.untrusted-triggers`
- `rules.self-hosted-runner-trigger.untrusted-triggers`
- `rules.unredacted-secrets.output-commands`

Direct list keys:

- `rules.unpinned-uses.ignore-actions`
- `rules.forbidden-uses.allow` / `rules.forbidden-uses.deny`
- `rules.expr-undefined-var.assume-events`

Integer threshold keys (non-negative integer scalar, not a list):

- `rules.overprovisioned-secrets.max-step-env-secrets` — maximum `secrets.*` references in a step `env:` block before warning. Default: `5`.
- `rules.overprovisioned-secrets.max-job-secrets` — maximum explicit secrets in a reusable workflow call `secrets:` block before warning. Default: `5`.

Mapping requirements:

- Use deterministic deduplication after normalization.
- Normalization uses ASCII lower-case matching for event names, runner labels, and registry hosts.
- `rules.unpinned-uses.ignore-actions` normalization trims surrounding whitespace, lowercases the `owner/repo` wildcard pattern for case-insensitive matching, preserves ref case, rejects empty ref elements, and deduplicates identical normalized entries.
- Invalid customization entries are configuration errors.
- Extension never removes built-in defaults.
- Unknown rule-specific keys for a given rule ID are configuration errors (validated via `RuleCatalog` field mapping).

### 4.1.1 Security Analysis: Current Model vs Discriminated Union

Current model (`RuleConfig` with nullable per-rule fields + runtime allow-list validation) is simple and fast, but has the following security-relevant weaknesses:

- It permits representationally invalid intermediate states in memory (for example, `runner-label` carrying `events`).
- Correctness depends on every call path invoking validation/normalization before rule execution.
- Future code paths that construct `LintConfig` directly can accidentally bypass parser-level key rejection.

Discriminated-union style projection reduces these risks by making post-n‘‘‘alization state rule-shaped:

- Each rule receives a typed payload (`RuleSpecificConfig` derived type) or `None`.
- Mismatch between rule ID and customization shape is rejected during projection.
- Rule implementations can pattern-match on typed payloads instead of reading unrelated nullable fields.

Adopted direction in C# runtime:

- Keep the shared envelope (`Enabled`, `Severity`) in `RuleConfig`.
- Add `RuleConfig.Specific: RuleSpecificConfig` as the authoritative typed payload after normalization.

### 4.1.2 Implemented Typed Payload Contract

The C# runtime defines a discriminated-union style payload hierarchy:

- `DangerousTriggersSpecificConfig`
- `RunnerLabelSpecificConfig`
- `CredentialsSpecificConfig`
- `UntrustedTriggersSpecificConfig`
- `UnredactedSecretsSpecificConfig`
- `ExprUndefinedVarSpecificConfig`
- `ForbiddenUsesSpecificConfig`
- `RuleSpecificConfig.None`

Projection contract:

- `LintConfigLibrary.NormalizeRules` MUST normalize and validate `RuleConfig.Specific` after field validation.
- `LintEngine.NormalizeRules` MUST perform the same normalization for directly supplied in-memory configs.
- Rule implementations MUST consume `RuleConfig.Specific` only (no legacy field fallback).
- External callers that invoke `IRule.SetConfig` directly MUST pass configs produced by `LintEngine` or an equivalent projector/normalizer path; passing raw, unnormalized `RuleConfig` is out of contract.

Security outcome:

- The normalized runtime config consumed by rules is now rule-ID aligned and strongly typed.
- Attack surface from malformed cross-rule customization payloads is reduced to parser diagnostics.

### 4.2 Auto-Fix Mapping

Shared contract reference:

- `Seiton_Linter_spec.md` §8

C# runtime mapping for fix-capable diagnostics:

- `Diagnostic` carries optional fix payload (`DiagnosticFix?`)
- `DiagnosticFix` carries human description and one-or-more `TextEdit`
- `TextEdit` uses UTF-8 byte offset/length semantics aligned with `TextRange.Start`/`Length`

Reference shape:

```csharp
public readonly record struct TextEdit(int Offset, int Length, string NewText);

public readonly record struct DiagnosticFix(string Description, TextEdit[] Edits);
```

Implementation requirements:

- Rules attach fix payload only when remediation is deterministic and safe.
- A single diagnostic fix must not contain overlapping edits.
- Cross-diagnostic overlapping edits are conflict cases and must be rejected by fix-application layer (`FixApplyConflictException`; message includes conflicting `rule-id` values when fixes are applied from diagnostics).
- Fix application must be independent from `LintEngine.Check` (no in-place mutation during linting).
- `PinFixFormatter.TryFindReplacementOffset` resolves replacement byte offsets from the diagnostic anchor so duplicate identical `uses` strings in one file each receive distinct edits.
- `FixCommand.ApplyPinRemediationAsync` applies pin fixes through `SelectNonConflictingBatch` and may iterate (re-lint + re-remediate) when a batch cannot include all resolved pins.

### 4.3 Fix Engine Formatting Preservation Mapping

Shared contract reference:

- `Seiton_Linter_spec.md` §9

C# fix-engine implementation must enforce the following preservation policies:

- Indentation: infer from sibling keys in same mapping scope; fallback to parent + one YAML level.
- Line endings: preserve dominant file style (`LF`/`CRLF`) and use it for inserted lines.
- A document can have a fix for each step, so a fix must not scan the document. Line positions come from `LintConfig.GetLineStarts()`, and `LintConfig` keeps the dominant line ending and the indentation unit for the run.
- Quote style: preserve existing quote form for scalar-to-scalar replacement when valid.
- YAML context safety: keep node kind unless rule contract explicitly defines a kind transition.
- Whitespace stability: avoid churn outside edit ranges and never introduce trailing spaces.
- Fallback: when style-safe edit synthesis is ambiguous, do not emit fix.

Time of one `LintEngine.Check` with fixes, before and after the values of the document were kept in `LintConfig` for the run (best run, 2026-12-01). Without fixes, the first three documents took about 1.6, 6.2 and 1.9 ms both before and after. The last two took 17.7 and 22.4 ms before, and 1.6 and 2.0 ms after, because their diagnostics need the heredocs too:

| Document | Fixes | Before | After |
|---|---|---|---|
| Benchmark workflow (Large, 45 KB) | 140 | 10.8 ms | 1.6 ms |
| The same with four times the jobs (179 KB) | 560 | 154 ms | 6.6 ms |
| 480 steps with `github.event.issue.title` in `run` (51 KB) | 560 | 60 ms | 2.1 ms |
| 480 steps with `inputs` in `run` (45 KB) | 560 | 58 ms | 1.8 ms |
| 480 steps with `env` in `run` (55 KB) | 560 | 30 ms | 2.1 ms |

C# implementation note:

- Quote and range data come from AST (`StringRef.Quoted`, `TextRange`).
- Indentation and line-ending style are recovered from original source bytes/text.

### 4.4 Fix Observability Mapping

Shared contract reference:

- `Seiton_Linter_spec.md` §10

C# result model must allow caller-side fix operations:

- enumerate diagnostics that include fix payload
- count fixable diagnostics
- apply selected fixes (single or batch)

`LintResult` remains immutable as lint output; fix application produces separate updated source content.

Dry-run preview mapping:

- `FixEngine` provides unified diff generation from source + selected fixes.
- Preview APIs return diff text and support direct writer output (for CLI standard output use).
- Preview operation does not mutate source bytes.

Representative shape:

```csharp
public static string BuildUnifiedDiff(
	byte[] utf8Yaml,
	IEnumerable<Diagnostic> diagnosticsWithFix,
	string filePath,
	int contextLines = 2);

public static void WriteUnifiedDiff(
	TextWriter writer,
	byte[] utf8Yaml,
	IEnumerable<Diagnostic> diagnosticsWithFix,
	string filePath,
	int contextLines = 2);
```

Output contract:

- Unified diff hunk format with `@@ -a,b +c,d @@`
- Changed-line focused output with configurable context lines
- Deterministic output for identical input bytes + fix selection

### 4.5 Network-Assisted Pin Remediation Mapping

Shared contract reference:

- `Seiton_Linter_spec.md` §12

C# implementation mapping for network-assisted pin remediation.

#### 4.5.1 Resolver Interfaces

```csharp
/// <summary>
/// Resolves a GitHub Actions / Reusable Workflow reference to a pinned commit SHA.
/// </summary>
public interface IActionShaResolver
{
    /// <summary>
    /// Resolves owner/repo@ref to a resolution record.
    /// Skipped resolutions return null SHA/tag and may include SkipReason.
    /// </summary>
    Task<ActionShaResolution> ResolveAsync(
        string owner, string repo, string refStr,
        CancellationToken cancellationToken = default);
}

public readonly record struct ActionShaResolution(
    string? Sha,
    string? TagComment,
    string? SkipReason = null);

public readonly record struct ImageDigestResolution(
    string? Digest,
    string? SkipReason = null);

/// <summary>
/// Resolves an OCI image reference to a pinned digest.
/// </summary>
public interface IImageDigestResolver
{
    /// <summary>
    /// Resolves imageRef (e.g. "node:20.11.1") to a digest result.
    /// <see cref="ImageDigestResolution.SkipReason"/> is set when excluded by configuration.
    /// <see cref="ImageDigestResolution.Digest"/> is null when skipped, not found (404), or already pinned.
    /// </summary>
    Task<ImageDigestResolution> ResolveAsync(
        string imageRef,
        CancellationToken cancellationToken = default);
}
```

C# implementation notes:

- Both interfaces are `async`; resolution may perform network I/O.
- `IActionShaResolver` expresses skip via `ActionShaResolution` (`Sha`/`TagComment` null, optional `SkipReason`).
- `IImageDigestResolver` expresses configuration skip via `ImageDigestResolution.SkipReason`; remediation appends this to diagnostic `help:` (same UX as action pinning).
- `ImageDigestResolution` with null `Digest` and null `SkipReason` indicates 404 image-not-found or already-pinned input (not an error — callers should not generate a fix).
- Implementations must cache successful resolutions in-process for the duration of a single `RemediateAsync` call.
- Error results (non-skip failures) must not be cached.
- Resolver implementations are injected by caller — not instantiated by `LintEngine`.
- `GitHubActionShaResolver` resolves refs in order: `refs/tags/{ref}` first, then `refs/heads/{ref}` fallback when tag is not found.
- `GitHubActionShaResolver` and `OciImageDigestResolver` take `TimeSpan? requestTimeout` (`network.timeout-seconds`), apply it to each request, and throw `TimeoutException` past it, like `ActionRefResolver`. `PinRemediationEngine` applies no timeout of its own. With `ghes-fallback`, `GitHubActionShaResolver` decides the API host once per repository by `GET repos/{owner}/{repo}` on GHES (404: github.com; another failure throws) and sends every request of that repository to that host.
- Canonical tag-comment promotion applies to alias-like version refs (`vN`, `vN.M`): resolver may map resolved SHA back to the highest compatible concrete tag (for example `v1` -> `v1.0.2`). Promotion is skipped for concrete patch refs (`vN.M.P`) to avoid unnecessary API calls.
- When a uses-ref is skipped (for example min-age gate), resolver may set `ActionShaResolution.SkipReason`; remediation appends this to diagnostic help so users can understand why `--fix --enable-pin-network` did not pin.

**Comparison with `dockerfile-pin` (Go reference):**

| Aspect | dockerfile-pin (Go) | Seiton (C#) |
|---|---|---|
| HTTP method | `remote.Head()` via go-containerregistry | `HttpMethod.Head` |
| Auth handling | `authn.DefaultKeychain` (handles bearer + Basic + credential helpers automatically) | Basic from `~/.docker/config.json`; anonymous bearer challenge via RFC 6750 flow |
| 404 image not found | `Exists()` returns `false, nil` | `Resolve()` returns `ImageDigestResolution` with null digest and null skip reason |
| Error caching | Not cached (transient errors retried) | Not cached |
| Existence check | Separate `Exists(imageRef) -> (bool, error)` method | Not exposed (folded into `Resolve` returning `null`) |

**Lesson learned:** The C# implementation was already using HEAD requests before this comparison. The key gap identified was the absence of the anonymous bearer token challenge flow, which caused digest resolution to fail silently for Docker Hub official images when no Docker credentials are configured.

#### 4.5.1a `OciImageDigestResolver` — Implementation Constraints

`OciImageDigestResolver` is the concrete `IImageDigestResolver` implementation. Key behavioral guarantees:

**Request protocol:**
- Uses `HEAD /v2/{repo}/manifests/{reference}` (never GET manifest). This avoids consuming Docker Hub's pull-rate quota (HEAD counts as an API request, not a pull).
- Sends OCI + Docker manifest `Accept` headers to ensure multi-arch index digests are returned.
- Reads `Docker-Content-Digest` response header for the digest value.

**Authentication order:**
1. If `~/.docker/config.json` (or `$DOCKER_CONFIG/config.json`) contains credentials for the registry host, the stored `auth` value (Basic) is sent on the first request.
2. If no stored credentials exist and the registry returns `401 Unauthorized` with `WWW-Authenticate: Bearer ...`, the anonymous bearer token flow (§12.2.3) is executed:
   - `realm`, `service`, and `scope` are extracted from the challenge header.
   - `GET {realm}?service={service}&scope={scope}` is sent to the auth endpoint.
   - The returned `access_token` (or `token`) is used as a Bearer credential for the manifest HEAD retry.
3. If stored credentials are present and the registry still returns 401 (wrong password, expired credentials), resolution fails with an error — the bearer challenge flow is **not** attempted when credentials were already sent.
4. The `realm` URL from the challenge **must** be HTTPS; HTTP realm URLs are rejected without requesting a token.

**HTTP status handling:**

| Status | Behavior |
|---|---|
| `200 OK` | Extract `Docker-Content-Digest` header; validate as `sha256:<64-hex>` |
| `401 Unauthorized` (no stored auth) | Trigger bearer token challenge flow (see above) |
| `401 Unauthorized` (with stored auth) | Throw `InvalidOperationException` — permanent auth failure |
| `404 Not Found` | Return `null` — image does not exist, no error |
| Any other non-2xx | Throw `InvalidOperationException` with status code |

**Caching:**
- `_successCache: ConcurrentDictionary<string, string>` keyed by normalized `{registry}/{repo}:{tag}`.
- Only successful digest resolutions are cached; 404 and error results are not cached so transient failures can be retried.

#### 4.5.2 Remediation Entry Point

```csharp
public sealed class PinRemediationEngine
{
    public PinRemediationEngine(
        IActionShaResolver? actionShaResolver,
        IImageDigestResolver? imageDigestResolver,
        FixPinningConfig pinningConfig,
        FixImagesConfig imagesConfig,
        NetworkConfig networkConfig)
    { }

    /// <summary>
    /// Attaches network-resolved fix payloads to unpinned-uses / unpinned-image diagnostics.
    /// Returns a new collection where fixable diagnostics carry DiagnosticFix.
    /// Does not mutate LintResult.
    /// </summary>
    public Task<IReadOnlyList<Diagnostic>> RemediateAsync(
        IReadOnlyList<Diagnostic> diagnostics,
        byte[] utf8Yaml,
        CancellationToken cancellationToken = default);
}
```

#### 4.5.3 Configuration Mapping

Pin remediation configuration maps from the `fix` and `network` sections of the configuration file (§5.12, §5.13, §12.3):

```csharp
public sealed record FixConfig
{
    public FixDefaultsConfig Defaults { get; init; } = new();
    public FixPinningConfig Pinning { get; init; } = new();
    public FixImagesConfig Images { get; init; } = new();
}

public sealed record FixDefaultsConfig
{
    /// <summary>
    /// Default timeout-minutes value for job-timeout-minutes-required auto-fix.
    /// null or <= 0 disables fix attachment.
    /// </summary>
    public int? JobTimeoutMinutes { get; init; }
}

public sealed record FixPinningConfig
{
    public bool EnableNetwork { get; init; } = false;
    public int MinAgeDays { get; init; } = 14;
    public IReadOnlyList<string> ExcludeBranches { get; init; } = ["main", "master"];
    public IReadOnlyList<IgnoreActionEntry> IgnoreActions { get; init; } = [];
}

public sealed record FixImagesConfig
{
    public bool EnableNetwork { get; init; } = false;
    public IReadOnlyList<string> ExcludeImages { get; init; } = ["scratch"];
    public IReadOnlyList<string> ExcludeTags { get; init; } = ["latest"];
    public IReadOnlyList<string> IgnoreImages { get; init; } = [];
}

public sealed record IgnoreActionEntry(string NamePattern, string RefPattern);

public sealed record NetworkConfig
{
    public NetworkErrorMode OnError { get; init; } = NetworkErrorMode.Skip;
    public int TimeoutSeconds { get; init; } = 30;
    public int MaxConcurrency { get; init; } = LintConfigResourceLimits.DefaultNetworkMaxConcurrency;
    public GitHubNetworkConfig GitHub { get; init; } = new();
}

public enum NetworkErrorMode { Skip, Fail }

public sealed record GitHubNetworkConfig
{
    // Token env var order (SEITON_GITHUB_TOKEN → GITHUB_TOKEN) is hardcoded
    // and not configurable via config file — prevents malicious config injection.
    public string? GhesApiUrl { get; init; } = null;
    public bool GhesFallback { get; init; } = false;
}
```

Safety invariants:

- `NormalizeNetwork` caps `NetworkConfig.MaxConcurrency` at `Environment.ProcessorCount` (minimum `1`). Values greater than this emit an error and clamp (see `.github/docs/Seiton_Linter_spec.md` § network). Omitted `max-concurrency` defaults to **`LintConfigResourceLimits.DefaultNetworkMaxConcurrency`**, i.e. **`min(4, max(1, Environment.ProcessorCount))`**, so implicit defaults never exceed the cap.
- `LintConfigYamlParser` builds the config DOM from VYaml’s pull parser. For the normal `LintConfigLibrary.Validate` path, DOM parsing uses the **same** `byte[]` as `LintConfig.Utf8Yaml` (no redundant full-size copy). Non–array-backed `ReadOnlyMemory<byte>` inputs fall back to an `ArrayPool<byte>` copy.
- `scratch` must always be in `ExcludeImages` (enforced at construction, matching §12.3.8).
- `EnableNetwork: false` (the default) prevents resolver construction — `PinRemediationEngine` with `EnableNetwork: false` must not make any network calls even if resolver implementations are injected.
- Token resolution order is hardcoded as a code-internal constant: `["SEITON_GITHUB_TOKEN", "GITHUB_TOKEN"]`. This value is not exposed in config to prevent config-injection attacks.
- `FixPinningConfig.MinAgeDays = 0` disables age filtering only; ref resolution still follows tag-first and branch-fallback lookup.

#### 4.5.4 Fix Format

Actions SHA fix (§12.5.1):
- `TextEdit` replaces the `@ref` portion of the `uses:` scalar value.
- Replacement: `@<sha40> # <originalRef>` using ` # ` separator.
- If ref is already a 40-hex SHA, no fix is generated.

OCI digest fix (§12.5.2):
- `TextEdit` appends `@sha256:<hex>` immediately after the tag in the image reference.
- Tag is preserved; digest is appended.
- If image reference already contains `@sha256:`, no fix is generated.

#### 4.5.5 Integration with LintEngine and Fix Catalog

- `LintEngine.Check()` is unchanged — it never performs network I/O (§8.3 preserved).
- `PinRemediationEngine.RemediateAsync()` is a separate operation, not called from `Check()`.
- When `EnableNetwork: true`, `unpinned-uses` and `unpinned-image` diagnostics may receive fixes from `RemediateAsync()`; §8.4 catalog status changes to ✓ Fixable (network-assisted) for those rules.
- Diagnostics without a resolver result (skip or on-error: skip) remain without fix payload.

#### 4.5.6 Observability

`RemediateAsync` must return enough information to distinguish:

- Diagnostics that received a fix (resolved successfully)
- Diagnostics skipped by configuration (excluded by `IgnoreActions`/`ExcludeImages`/`ExcludeBranches`)
- Diagnostics where resolution failed and `on-error: skip` left them without fix

This maps to a `RemediationResult` wrapper:

```csharp
public sealed record RemediationResult(
    IReadOnlyList<Diagnostic> Diagnostics,
    int ResolvedCount,
    int SkippedCount,
    int FailedCount);
```

---

## 5. Cross-Document Consistency Rule

When this document is revised, also review and update:

- `.github/docs/Seiton_Linter_spec.md`
- `.github/docs/Seiton_spec.md` when parser/linter boundary wording changes
