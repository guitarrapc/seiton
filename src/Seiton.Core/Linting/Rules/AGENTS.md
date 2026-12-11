# Lint Rule Implementation Guidelines

Agent instructions for adding or modifying lint rules under `src/Seiton.Core/Linting/Rules/`.

## Before You Start

1. Read `.claude/skills/test-first-development/SKILL.md` — test-first is mandatory for all `src/` changes.
2. Read Part 1 of `.github/docs/specs/architecture_spec_performance.md` — lint rules run per-event/job/step; allocation and caching rules apply.
3. Skim an existing rule similar to what you are building (see [Rule Archetypes](#rule-archetypes)).
4. If the rule changes observable behavior, plan spec updates per `.github/docs/docs_authoring_guidelines.md`.

## Architecture Overview

```
LintEngine.Check()
  → WorkflowVisitor traverses AST
  → each IRule receives Visit* callbacks
  → RuleBase collects Diagnostic instances
  → online rules collect uses: targets; with LintConfig.OnlineAudit set (filled by
    OnlineAuditEngine.ResolveAsync after a first lint), they call EvaluateTarget during traversal
```

Rules are **visitor passes** (`IPass` / `IRule`). They read the parsed AST through readonly-struct Ref facades (`WorkflowRef` / `JobRef` / `StepRef` / `EventRef` / `StringRef`, list/map refs) received in `Visit*` callbacks, emit diagnostics through `RuleBase` helpers, and must not re-parse YAML.

| Component | Role |
|-----------|------|
| `RuleBase` | Diagnostic helpers, `Config` access, location builders, default no-op visitor hooks |
| `OnlineRuleBase` | Collects `uses:` targets during traversal; evaluates each one when `LintConfig.OnlineAudit` holds resolved data |
| `RuleCatalog` | Factory registration, priority, opt-in policy, default severity, auto-fix metadata, allowed config keys |
| `RuleId` + `RuleIdExtensions` | Strongly typed ID and stable kebab-case string (`job-structure`, etc.) |
| `WorkflowVisitor` | `VisitWorkflowPre/Post`, `VisitEvent`, `VisitJobPre/Post`, `VisitStep` |

## Rule Archetypes

Pick the closest existing rule and follow its shape.

| Archetype | When to use | Examples |
|-----------|-------------|----------|
| **Step/job visitor** | Check a single AST field on `VisitStep` or `VisitJobPre` | `DenyReadAllRule`, `ShellNameRule` |
| **Job post visitor** | Per-job checks after all steps; simulate step order | `BackgroundStepsRule` |
| **Workflow-wide state** | Cross-job validation; reset state in `VisitWorkflowPre` | `IdNamingRule`, `ConcurrencyLimitsRule` |
| **Expression analysis** | Parse `${{ }}` via `Config.ParseExpression()` | `ExprUndefinedVarRule`, `IfCondRule` |
| **Configurable policy** | Read `rules.<id>.*` keys in `SetConfig` | `ForbiddenUsesRule`, `DangerousTriggersRule` |
| **Shared analyzer** | Logic reused by multiple rules | `RunContextDirectUseAnalyzer`, `BackgroundStepFlowAnalyzer` |
| **Data-driven** | Lookup tables from `data/` via `Seiton.Update` generators | `UnpinnedToolsRule`, `PopularActionInputsRule` |
| **Online audit** | Needs GitHub API / advisory data for `uses:` refs | `KnownVulnerableActionsRule`, `StaleActionRefsRule` |
| **Auto-fix** | Attach `DiagnosticFix` with `TextEdit[]` | `IfExprWrapperRule`, `IdNamingRule` |

### Local vs Online

- **Local rule** (`RuleBase`): synchronous AST pass. Register in `RuleCatalog.DefaultRuleFactories`.
- **Online rule** (`OnlineRuleBase` / `IOnlineRule`): collects `ActionAuditTarget` during traversal; `OnlineAuditEngine.ResolveAsync` resolves them, and the next lint with `LintConfig.OnlineAudit` set calls `EvaluateTarget`. Register in `RuleCatalog.OnlineRuleFactories`. **Always opt-in** (disabled by default).

### Default-on vs Opt-in

- **Default-on** (`OptIn: false` in `DefaultRuleFactories`): runs without config. Use for generally useful, low-cost checks.
- **Opt-in** (`OptIn: true`): user must add `rules.<id>.enabled: true` in `.github/seiton.yaml`. Use for expensive, noisy, or policy-specific rules (`concurrency-limits` is the current default-local opt-in example).

Online rules are always opt-in regardless of the `OptIn` flag on local entries.

## Implementation Checklist

Work in this order. Do not skip tests or catalog registration.

### 1. Define the rule contract (spec / issue)

Decide before coding:

- **Rule ID** (kebab-case, stable forever once shipped)
- **Default severity**: `error`, `warning`, `info`, or `mixed` (when the rule emits multiple severities)
- **Document kinds**: workflow only, action metadata only, or both (`SupportsDocumentKind`)
- **Activation**: default-on or opt-in
- **Config keys**: any `rules.<id>.<key>` options
- **Auto-fix**: yes/no
- **Diagnostic position policy**: which `TextRange` is reported (value vs key vs expression body)

### 2. Write failing tests first (Red)

Add `tests/Seiton.Core.Tests/RuleInterfaceTests.<YourRule>Rule.cs` as a `partial` of `RuleInterfaceTests`.

Standard table-driven pattern:

```csharp
[Test]
public async Task RuleRegression_MyRule_TableDriven()
{
    var cases = new[]
    {
        new RuleCase("ok-valid", """...""", []),
        new RuleCase("ng-violation", """...""", ["expected message fragment"]),
    };
    await AssertRuleCases(new MyRule(), "my-rule-id", cases);
}
```

Conventions:

- Case names: `ok-*` (no diagnostics), `ng-*` (expect diagnostics)
- `ExpectedSubstrings`: match `Diagnostic.Message` fragments (not full golden output)
- Pass `LintConfig` as 4th argument when testing rule-specific config
- For security / classification rules: **negative cases ≥ positive cases** (see test-first skill equivalence-class section)
- Reuse `AssertRuleCases` / `RuleCase` from an existing `RuleInterfaceTests.*.cs` file (copy the private helpers into your new file if needed)

Run the failing test:

```shell
dotnet test --project tests/Seiton.Core.Tests --treenode-filter /*/*/RuleInterfaceTests/RuleRegression_MyRule*
```

### 3. Implement the rule class (Green)

Create `src/Seiton.Core/Linting/Rules/<Name>Rule.cs`:

```csharp
public sealed class MyRule() : RuleBase(RuleId.MyRule)
{
    public override string Name => "My Rule";

    public override void VisitStep(StepRef step) { /* ... */ }
}
```

Implementation rules:

- **Subclass `RuleBase`** (or `OnlineRuleBase` for online rules). Do not implement `IRule` directly.
- **Primary constructor** with `RuleBase(RuleId.X)` — matches existing rules.
- **`sealed`** unless extension is required.
- **Guard early**: `if (Config.Utf8Yaml is null) return;` when reading source bytes.
- **Skip dynamic values**: if a field contains `${{ }}`, skip or handle explicitly (see `ExpressionScanHelpers`).
- **Read values through Refs**: absence is `HasValue == false` (default refs chain safely); exec dispatch is `step.Exec.Kind == StepExecKind.Action` + `step.Exec.AsAction()`; string values via `StringRef.Value` (UTF-8 span) / `.Slice` / `.ValueEquals("..."u8)`; maps via `TryGetValue(keySpan, out ...)`. Use `.Decode()` only when building diagnostic messages.
- **Emit via `Add*Error` / `Add*Warning` / `Add*Info`**: never construct `Diagnostic` directly in rules.
- **Messages are single-line**: `RuleBase` collapses embedded newlines; still avoid putting block-scalar content raw into messages when possible.
- **Locations must be actionable**: point at the YAML token the user should edit (see `Seiton_Linter_spec.md` §4.5 for intentional divergences).

Override `SupportsDocumentKind` when the rule applies to only one document type:

```csharp
public override bool SupportsDocumentKind(DocumentKind documentKind)
    => documentKind == DocumentKind.Workflow;
```

Override `SetConfig` when reading per-rule options:

```csharp
public override void SetConfig(LintConfig config)
{
    base.SetConfig(config);
    var ruleConfig = config.GetRuleConfig(Id);
    // read ruleConfig?.Events, etc.
}
```

### 4. Register the rule

Update **all** of the following in the same change:

| File | What to add |
|------|-------------|
| `Linting/RuleId.cs` | New enum member (before `Syntax` if catalog rule) |
| `Linting/RuleIdExtensions.cs` | `ToId()` case → kebab-case string |
| `Linting/RuleCatalog.cs` | `DefaultRuleFactories` or `OnlineRuleFactories` entry with **unique** `Priority` |
| `Linting/RuleCatalog.cs` | `GetDefaultSeverity()` case |
| `Linting/RuleCatalog.cs` | `GetSupportsAutoFix()` case (if applicable) |
| `Linting/RuleCatalog.cs` | `BuildAllowedRuleConfigKeys()` case (if rule has config keys) |

Priority rules:

- Lower number runs first.
- Priorities **29–32** are reserved for online rules.
- Duplicate priorities throw at startup — pick the next free integer.

If adding rule-specific config keys:

1. Add flag to `Linting/RuleKeyFlags.cs` (if new key type).
2. Add row to `LintConfigYamlParser.RuleKeyFlagEntries`.
3. Add `case` in `LintConfigYamlParser.AddRule()`.
4. Map allowed keys in `RuleCatalog.BuildAllowedRuleConfigKeys()`.

### 5. Update catalog tests

| File | Update |
|------|--------|
| `tests/Seiton.Core.Tests/RuleInterfaceTests.cs` | `RuleCatalog_DefaultRules_MatchDocumentedScope` count and order assertions |
| `tests/Seiton.Core.Tests/RuleCatalogDescriptorTests.cs` | Total descriptor count (`57 + 4 = 61` → increment) |
| `src/Seiton.Benchmark/Inputs/*-violations.yml` and `*-clean.yml` | Add a violation of the new rule, and the same shape without the violation. `BenchmarkRuleCoverageTests` fails until you do |

### 6. Run full verification

```shell
dotnet test --project tests/Seiton.Core.Tests --treenode-filter /*/*/RuleInterfaceTests/RuleRegression_MyRule*
dotnet test
cd src/Seiton.Benchmark && dotnet run -c Release
```

Benchmark gate (lint changes): `CoreLintBenchmark` and `RuleCoverageLintBenchmark` Mean and Allocated must not regress more than **+10%**.

### 7. Update documentation

Per `.github/docs/docs_authoring_guidelines.md`, new rules require **three** doc touchpoints:

1. `.github/docs/Seiton_Linter_spec.md` §4.4 rule catalog table
2. `.github/docs/Seiton_Linter_csharp_spec.md` rule table (if C#-specific notes apply)
3. `docs/rules.md` — full user-facing section (Summary / Why / Remediation / When fixing)

Also update when counts are listed:

- `.github/docs/feature_matrix.md` rule count and list
- `docs/rules.md` CLI example table at the top (if maintained manually)

Do **not** put step-by-step implementation HOW in specs; keep WHAT/WHY there, HOW here.

## Visitor Hook Selection

| Hook | Use when |
|------|----------|
| `VisitWorkflowPre` | Initialize per-file state; workflow-level keys (`on:`, `concurrency:`, `permissions:`) |
| `VisitWorkflowPost` | Cross-job checks needing full job list |
| `VisitEvent` | Trigger configuration (`on: push`, `schedule`, etc.) |
| `VisitJobPre` | Job keys before steps (`runs-on`, `needs`, reusable `uses:`) |
| `VisitJobPost` | After all steps; cross-step flow within a job (`wait`/`cancel` refs, concurrent background peak) | `BackgroundStepsRule` |
| `VisitStep` | Step-level `uses:`, `run:`, `if:`, `env:` |
| `VisitActionMetadataPre/Post` | Composite action `action.yml` structure |

`WorkflowVisitor` resets diagnostics on each `RuleBase` at the start of `VisitWorkflowPre`.

## Typical Ref API Patterns

> **Maintenance**: this section shows the canonical read patterns against the Ref facade. When the Ref surface or visitor signatures change, update these snippets **in the same change** — they are the first thing rule authors copy. Design background: `.github/docs/architecture_spec_ast.md`.

**Absence checks** — refs are structs; `default` = absent. Never use `is null` / `is { }` (always true on a struct) or test-side `IsNull()`/`IsNotNull()` (boxed-struct trap):

```csharp
if (!permissions.All.HasValue) return;          // absent
if (job.Steps.HasValue && job.Steps.Count == 0) // present but empty — distinct states
```

**Step exec dispatch + UTF-8 value compare** (per-step rules):

```csharp
public override void VisitStep(StepRef step)
{
    if (step.Exec.Kind != StepExecKind.Action || Config.Utf8Yaml is null) return;
    var action = step.Exec.AsAction();          // default ref when Kind mismatches
    if (!action.Uses.Value.StartsWith("actions/checkout"u8)) return;
    // string materialization only when emitting:
    AddStepWarning(step, $"'{action.Uses.Decode()}' ...", action.Uses.Range);
}
```

**Map lookup and enumeration** (`with:` inputs, outputs, services, ... — all `TryGetValue(ReadOnlySpan<byte>, out ...)`, case sensitivity is fixed per map type):

```csharp
if (action.Inputs.TryGetValue("persist-credentials"u8, out var node) && node.HasValue) { ... }

foreach (var (key, value) in job.Outputs)       // Entry deconstructs to (KeyRef, StringRef)
{
    var keySpan = key.Bytes;                    // UTF-8 span; key.Decode() only for messages
    if (key.ValueEquals("token"u8)) { ... }
}
```

**Event dispatch** (`VisitEvent`):

```csharp
public override void VisitEvent(EventRef ev)
{
    if (ev.Kind != EventKind.Webhook) return;
    var name = ev.EventName.Value;              // ReadOnlySpan<byte>
    // ev.AsWorkflowDispatch().Inputs / ev.AsWorkflowCall().Secrets for other kinds
}
```

**List iteration** (needs, wait targets, schedule entries, ...):

```csharp
var needs = job.Needs;                          // StringRefList over a range
for (var i = 0; i < needs.Count; i++)
{
    var target = needs[i];                      // StringRef
}
```

**Per-workflow state** — instance fields reset in `VisitWorkflowPre`; ref fields reset to `default`:

```csharp
private JobRef _currentJob;                     // value-equality (arena, id); valid within one parse
public override void VisitWorkflowPre(WorkflowRef workflow)
{
    base.VisitWorkflowPre(workflow);
    _currentJob = default;
    _seenIds.Clear();
}
```

**Skip dynamic values** — fields containing `${{ }}` still expose the raw text; check before treating a value as literal:

```csharp
if (ExpressionScanHelpers.ContainsExpressionMarker(node.Id, Arena)) return;
```

**Expressions in a value** — parse the YAML value, report at the source. `Value` is the source text, so a quoted scalar with escapes holds them: `'a == ''b'''` reads as `a == ''b''` and does not parse. `UnescapedValue` is the YAML value (`a == 'b'`), and `SourceIndexOf` maps an index in it back to `Value`. Both are the identity for a scalar without escapes (spec: `Seiton_Parser_spec.md` §2.6, `Seiton_Linter_spec.md` §4.5.3):

```csharp
var value = node.UnescapedValue;                // not node.Value
while (TryFindExpression(value, searchStart, out var bodyStart, out var bodyLength, out var next))
{
    searchStart = next;
    var parseResult = Config.ParseExpression(TrimAsciiWhiteSpace(value.Slice(bodyStart, bodyLength)));
    // An index in UnescapedValue is a document offset only after the mapping:
    var offset = node.Slice.Offset + node.SourceIndexOf(bodyStart - 3);
}

if (node.HasEscapes) { /* no fix that writes shell or other non-YAML text into this scalar */ }
```

Add the rule's case to `RuleInterfaceTests.EscapedExpressions.cs`: it lints the plain and the escaped spelling of one value and expects the same diagnostics.

**Shell context of a `run:` script** — read it from the script, not from the document line. The quotes of a quoted YAML scalar are not shell quotes (`run: 'echo ${{ env.X }}'` is the script `echo ${{ env.X }}`). Use `RunContextDirectUseAnalyzer.IsInsideShellSingleQuotes(runNode, scriptIndex)`, where `scriptIndex` is an index in `runNode.UnescapedValue`. A fix that writes shell double quotes must check `runNode.Quoted` first.

**Lazy cost at emission** — do not compute locations/messages on early-return paths; most steps emit nothing (see `RuleBase.BuildRefLocation` and its callers in `UnpinnedUsesRule` for the precedent, and use `Config.GetLineStarts()` — never scan from the start of the file per diagnostic).

## Diagnostic Conventions

### Severity

Choose the default in `RuleCatalog.GetDefaultSeverity` to match the most common emitted severity. Use `mixed` when the rule routinely emits both errors and warnings.

Emit helpers:

- `AddStepError`, `AddJobError`, `AddWorkflowError`, `AddEventError` → error
- `AddStepWarning`, `AddJobWarning`, … → warning
- `AddStepInfo`, … → info (verbose / informational only)

Users can override severity via config; the rule still emits using the semantic helper matching the violation type.

### Messages

- Stable, grep-friendly wording; existing rules are the style guide.
- Include the offending value in quotes when it aids debugging.
- For repeated identical messages across many steps, consider message deduplication (see performance skill §9).

### Locations

- Prefer `StringRef.Range` (or `.Expression.Range`) or specialized builders: `BuildUsesLocation`, `BuildStepLocation`, `BuildJobLocation`.
- For expressions inside `run:` scripts, use `Config.GetLineStarts()` and offset math (see `RunContextDirectUseAnalyzer`).
- Attach `help:` for non-obvious remediations.

### Auto-fix

When the rule can suggest safe edits:

1. Build `TextEdit` with byte offsets into `Config.Utf8Yaml`.
2. Pass `new DiagnosticFix(description, edits)` to an `Add*` overload that accepts `DiagnosticFix`.
3. Set `GetSupportsAutoFix` to `true` in `RuleCatalog`.
4. Add fix tests (see `RuleInterfaceTests.IfExprWrapperRule.cs`, `CheckoutPersistCredentialsRule.cs`).
5. Document side effects in `docs/rules.md` **When fixing**.

Quote-aware edits: when replacing a scalar, expand range to include YAML quotes if needed (see `IdNamingRule.BuildSliceReplacementEdit`).

## Performance Requirements (Lint-Specific)

Hot-path rules (per-step or per-expression) must follow:

| Do | Don't |
|----|-------|
| `Config.ParseExpression(expr)` | `ExpressionParser.Parse()` directly |
| `Config.GetLineStarts()` | `BuildLineStarts()` per call |
| `Config.GetDominantLineEnding()`, `Config.GetIndentationUnit()` in a fix | `FixFormatting.DetectDominantLineEnding(utf8Yaml)` per fix |
| `pair.Key.ToUtf8StringZeroCopy(utf8Yaml)` | `new Utf8String(span)` in loops |
| `ReadOnlySpan<byte>` comparisons (`"latest"u8`) | Allocating strings for comparisons |
| `stackalloc` / `ArrayPool` for scratch buffers | `new byte[]` / `new List<T>` per step |
| Static `readonly` for repeated UTF-8 literals | `.ToArray()` on literals in loops |

If a rule is inherently expensive (deep analysis, IO, network), make it **opt-in** rather than default-on.

Per-run state: use instance fields reset in `VisitWorkflowPre`, not static mutable state.

## Shared Logic

Before duplicating logic across rules:

- **Action ref parsing**: `ActionRefHelpers`
- **Run script context access**: `RunContextDirectUseAnalyzer`
- **Config list normalization**: `RuleConfigHelpers.BuildNormalizedSet`
- **Expression typing**: `ExpressionSemanticModel` (after `Config.ParseExpression`)

Extract a `*Analyzer` static class when **three or more** rules share non-trivial logic.

## Data-Driven Rules

When the rule depends on external datasets (action metadata, advisory lists, etc.):

1. Add pipeline under `src/Seiton.Update/` (see `update-pipeline` skill).
2. Store sources in `data/sources/<dataset>/`.
3. Generate lookup code into `src/Seiton.Core/Generated/`.
4. Keep the rule class thin — iterate AST, lookup generated data, emit diagnostics.

## Online Rule Extras

1. Extend `OnlineRuleBase` (override `EvaluateTarget`, optionally customize collection).
2. Register in `OnlineRuleFactories` with priority 29–32.
3. Add tests in `tests/Seiton.Core.Tests/OnlineAuditEngineTests.cs`.
4. Document network / token requirements in `docs/rules.md`.

`OnlineRuleBase` skips local paths (`./`), `docker://`, and unparseable refs automatically.

## Suppression and Exclusions

Rules participate in the standard suppression model without extra code:

- `# seiton: disable-next-line <rule-id>`
- `# seiton: disable-job <rule-id>`
- `.github/seiton.yaml` exclusions

Add suppression tests in `RuleInterfaceTests.Suppression.cs` when the rule has non-obvious span boundaries (e.g. diagnostics inside job bodies vs step keys).

## Common Mistakes

| Mistake | Fix |
|---------|-----|
| Registered in `RuleId` but not `RuleCatalog` | Rule never runs |
| Forgot `RuleIdExtensions.ToId()` | Config / CLI cannot reference the rule |
| Duplicate priority | Startup `InvalidOperationException` |
| `SupportsDocumentKind` too broad | False positives on `action.yml` |
| Strings allocated per step in tight loop | Benchmark regression |
| Missing negative tests | False positives ship to users |
| Changed rule ID after release | Breaking change — requires migration notes |
| `GetSupportsAutoFix` true but no `DiagnosticFix` | Misleading `seiton rules` output |

## Quick Reference: Files Touched by a New Rule

```
src/Seiton.Core/Linting/
  RuleId.cs
  RuleIdExtensions.cs
  RuleCatalog.cs
  RuleKeyFlags.cs              (if new config keys)
  LintConfigYamlParser.cs      (if new config keys)
  Rules/<Name>Rule.cs          (implementation)
  Rules/<Name>Analyzer.cs      (optional shared logic)

tests/Seiton.Core.Tests/
  RuleInterfaceTests.<Name>Rule.cs
  RuleInterfaceTests.cs          (catalog order/count)
  RuleCatalogDescriptorTests.cs
  OnlineAuditEngineTests.cs    (online rules only)

.github/docs/
  Seiton_Linter_spec.md
  Seiton_Linter_csharp_spec.md
  feature_matrix.md

docs/rules.md
```

## Related Skills

- `test-first-development` — red-green workflow, equivalence classes, benchmarks
- `performance-requirements` — allocation and caching patterns
- `document-spec-policy` — what belongs in `.github/docs/`
- `update-pipeline` — data-driven rule datasets
