# Rules

This page documents all lint rules included in Seiton. It is the **canonical user-facing reference** for detailed rule behavior, examples, and remediation guidance. Implementation specs (`.github/docs/Seiton_Linter_*.md`) carry only brief summaries and cross-reference this document.

> **Tip:** Run `seiton rules` to see all rules and their effective enabled/disabled status in your terminal. Use `seiton rules --format json` for machine-readable output. See [Usage](usage.md#seiton-rules) for details.

Rule sections use **Summary** (what it detects), **Why** (risk and intent), **Remediation** (how to fix), when needed, and **When fixing** (side effects and follow-up checks). For auto-fixable rules, always read **When fixing** before applying broad `--fix` updates.

Default rules are enabled with no configuration required.

```shell
$ seiton rules
Rule                                     Enabled   Type     Severity   Fix   Document   Reason
---------------------------------------------------------------------------------------------------------
job-structure                            yes       local    error      no    both       default
reusable-workflow                        yes       local    error      no    both       default
permissions                              yes       local    mixed      no    both       default
popular-action-inputs                    yes       local    warning    yes   both       default
unpinned-uses                            yes       local    mixed      yes   both       default
unpinned-image                           yes       local    warning    yes   both       default
dangerous-triggers                       yes       local    warning    no    both       default
job-permissions-required                 yes       local    warning    yes   both       default
needs-graph                              yes       local    error      no    both       default
shell-name                               yes       local    mixed      no    both       default
runner-label                             yes       local    mixed      no    both       default
id-naming                                yes       local    error      yes   both       default
glob-pattern                             yes       local    error      no    both       default
dispatch-inputs                          yes       local    error      no    both       default
schedule-event                           yes       local    error      no    both       default
deny-write-all                           yes       local    error      yes   both       default
credentials                              yes       local    mixed      no    both       default
template-injection                       yes       local    error      yes   both       default
expr-undefined-var                       yes       local    error      no    both       default
run-env-context-direct-use               yes       local    error      yes   both       default
runner-no-latest                         yes       local    warning    yes   both       default
run-secrets-context-direct-use           yes       local    error      yes   both       default
run-inputs-context-direct-use            yes       local    error      yes   both       default
secrets-whole-context-access             yes       local    error      no    both       default
checkout-persist-credentials             yes       local    warning    yes   both       default
deny-read-all                            yes       local    error      yes   both       default
deny-inherit-secrets                     yes       local    error      no    both       default
job-timeout-minutes-required             yes       local    error      yes   both       default
github-app-token-inputs                  yes       local    error      no    both       default
cache-poisoning-trigger                  yes       local    warning    no    both       default
self-hosted-runner-trigger               yes       local    warning    no    both       default
unredacted-secrets                       yes       local    warning    no    both       default
secrets-outside-env                      yes       local    warning    no    both       default
workflow-secrets                         yes       local    error      no    both       default
job-secrets                              yes       local    error      no    both       default
action-shell-is-required                 yes       local    error      no    action     default
matrix                                   yes       local    warning    no    both       default
env-var                                  yes       local    warning    no    both       default
deprecated-commands                      yes       local    warning    no    both       default
if-cond                                  yes       local    warning    no    both       default
fake-ternary                             yes       local    warning    no    both       default
archived-uses                            yes       local    warning    no    both       default
insecure-commands                        yes       local    warning    no    both       default
overprovisioned-secrets                  yes       local    warning    no    both       default
forbidden-uses                           yes       local    warning    no    both       default
ref-version-mismatch                     yes       local    warning    no    both       default
use-trusted-publishing                   yes       local    warning    no    both       default
local-action-inputs                      yes       local    mixed      no    workflow   default
workflow-call-input-default              yes       local    error      no    both       default
outdated-action-runner                   yes       local    mixed      no    both       default
if-expr-wrapper                          yes       local    warning    yes   both       default
concurrency-limits                       no        local    warning    no    workflow   opt-in (not configured)
unsound-condition                        yes       local    warning    yes   action     default
unpinned-tools                           yes       local    warning    no    both       default
unsound-contains                         yes       local    mixed      no    workflow   default
bot-conditions                           yes       local    mixed      no    workflow   default
artipacked                               yes       local    mixed      no    workflow   default
checkout-unsafe-pr                       yes       local    warning    yes   both       default
background-steps                         yes       local    mixed      no    workflow   default
deprecated-permissions                   yes       local    warning    no    both       default
escaped-uses                             yes       local    error      no    both       default
known-vulnerable-actions                 no        online   error      no    workflow   opt-in (not configured)
impostor-commit                          no        online   error      no    workflow   opt-in (not configured)
ref-confusion                            no        online   error      no    workflow   opt-in (not configured)
stale-action-refs                        no        online   warning    no    workflow   opt-in (not configured)

65 rules total (60 enabled, 5 disabled)

To enable an opt-in rule, add to .github/seiton.yaml:
  rules:
    <rule-id>:
      enabled: true

Online rules use the GitHub API. Set GITHUB_TOKEN (or SEITON_GITHUB_TOKEN) to avoid rate limits.
```

**Legend:**

| Symbol | Meaning |
|---|---|
| ✓ | Rule is **on by default** (no config required). |
| ✗ | Rule is **off by default**; opt in with `rules.<id>.enabled: true`. |
| — | Rule works fully **offline** (no network access). |
| online | Rule requires **network access** (GitHub API); opt-in only. |
| △ | Auto-fix is **partial** (applies only to some cases). |

---

## Rule Index

### Correctness

- [job-structure](#job-structure)
- [reusable-workflow](#reusable-workflow)
- [permissions](#permissions)
- [needs-graph](#needs-graph)
- [background-steps](#background-steps)
- [shell-name](#shell-name)
- [id-naming](#id-naming)
- [glob-pattern](#glob-pattern)
- [runner-label](#runner-label)
- [runner-no-latest](#runner-no-latest)
- [popular-action-inputs](#popular-action-inputs)
- [action-shell-is-required](#action-shell-is-required)
- [matrix](#matrix)
- [env-var](#env-var)
- [if-cond](#if-cond)
- [fake-ternary](#fake-ternary)
- [if-expr-wrapper](#if-expr-wrapper)
- [unsound-condition](#unsound-condition)
- [concurrency-limits](#concurrency-limits)
- [deprecated-commands](#deprecated-commands)
- [dispatch-inputs](#dispatch-inputs)
- [schedule-event](#schedule-event)
- [workflow-call-input-default](#workflow-call-input-default)
- [local-action-inputs](#local-action-inputs)
- [outdated-action-runner](#outdated-action-runner)

### Security

- [template-injection](#template-injection)
- [dangerous-triggers](#dangerous-triggers)
- [run-env-context-direct-use](#run-env-context-direct-use)
- [run-secrets-context-direct-use](#run-secrets-context-direct-use)
- [run-inputs-context-direct-use](#run-inputs-context-direct-use)
- [secrets-whole-context-access](#secrets-whole-context-access)
- [expr-undefined-var](#expr-undefined-var)
- [cache-poisoning-trigger](#cache-poisoning-trigger)
- [self-hosted-runner-trigger](#self-hosted-runner-trigger)
- [insecure-commands](#insecure-commands)
- [unsound-contains](#unsound-contains)
- [bot-conditions](#bot-conditions)
- [artipacked](#artipacked)

### Permissions & Secrets

- [deny-write-all](#deny-write-all)
- [deny-read-all](#deny-read-all)
- [job-permissions-required](#job-permissions-required)
- [credentials](#credentials)
- [checkout-persist-credentials](#checkout-persist-credentials)
- [checkout-unsafe-pr](#checkout-unsafe-pr)
- [workflow-secrets](#workflow-secrets)
- [job-secrets](#job-secrets)
- [unredacted-secrets](#unredacted-secrets)
- [secrets-outside-env](#secrets-outside-env)
- [overprovisioned-secrets](#overprovisioned-secrets)
- [deny-inherit-secrets](#deny-inherit-secrets)
- [deprecated-permissions](#deprecated-permissions)

### Supply Chain

- [unpinned-uses](#unpinned-uses)
- [escaped-uses](#escaped-uses)
- [unpinned-image](#unpinned-image)
- [unpinned-tools](#unpinned-tools)
- [archived-uses](#archived-uses)
- [ref-version-mismatch](#ref-version-mismatch)
- [forbidden-uses](#forbidden-uses)
- [github-app-token-inputs](#github-app-token-inputs)
- [job-timeout-minutes-required](#job-timeout-minutes-required)
- [use-trusted-publishing](#use-trusted-publishing)

### Online (opt-in)

- [known-vulnerable-actions](#known-vulnerable-actions)
- [impostor-commit](#impostor-commit)
- [ref-confusion](#ref-confusion)
- [stale-action-refs](#stale-action-refs)

---

## Correctness

---

### `job-structure`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates core job shape. `uses` (reusable workflow call) is mutually exclusive with `steps` and `runs-on`. Each job must be either a reusable-call form (`uses`) or an executable form (`runs-on` + `steps`).

**Why:** Invalid job shape causes workflow parse/runtime failures and makes execution intent ambiguous for reviewers.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    steps:                  # ERROR: "runs-on" section is missing
      - run: echo hello
```

```yaml
on: push
jobs:
  reuse:
    uses: owner/repo/.github/workflows/reuse.yml@a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0 # v1
    steps:                  # ERROR: cannot have both uses and steps
      - run: echo hello
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

---

### `reusable-workflow`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates reusable workflow call semantics. `with` and `secrets` are only valid under a `uses` job. Reusable-call jobs must not contain incompatible execution keys (`steps`, `container`, `services`, etc.). Same-repository calls using either `./` or `$/` are resolved locally when possible. The self-repository form must be `$/.github/workflows/{filename}` without a subdirectory and is unavailable on GitHub Enterprise Server. A same-repository call with an `@ref` suffix is an error at the suffix, because the call always runs the caller's commit. Remove the suffix.

For a local call, an explicit `cache-mode` on the calling job, or inherited from the caller's workflow level, caps what the called workflow may request. GitHub rejects the run when the called workflow asks for more:

| Caller `cache-mode` | Called workflow may use |
|---|---|
| none set | any |
| `write` | any |
| `read` | `read`, `none` |
| `write-only` | `write-only`, `none` |
| `none` | `none` |

The called workflow's job-level values count, and its workflow-level value counts when at least one job has no `cache-mode` of its own. Remote calls are not checked.

**Why:** Reusable-call contract violations fail late at runtime and can silently bypass intended inputs/secrets wiring.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    with:                   # ERROR: key 'with' requires uses
      target: prod
    steps:
      - run: echo ng
```

```yaml
on: push
jobs:
  reuse:
    uses: owner/repo/.github/workflows/reuse.yml@a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0 # v1
    container: node:20      # ERROR: incompatible with uses
```

```yaml
# .github/workflows/build.yml (called workflow)
on: workflow_call
cache-mode: write
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: make build
```

```yaml
on: push
jobs:
  reuse:
    cache-mode: read
    uses: ./.github/workflows/build.yml   # ERROR: called workflow requests 'write'; only 'read' or 'none' is allowed
```

**Remediation:**

```yaml
on: push
jobs:
  reuse:
    uses: owner/repo/.github/workflows/reuse.yml@a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0 # v1
    with:
      target: prod
```

---

### `permissions`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates `permissions` values. Scalar must be `read-all` or `write-all`. Per-scope values must be `read`, `write`, or `none`. Even when valid, scalar permissions (`read-all`, `write-all`) emit a warning because explicit per-scope mapping is preferred.

**Why:** Strict permission value validation prevents invalid tokens and nudges workflows toward explicit least-privilege declarations.

**Example trigger:**

```yaml
on: push
permissions: admin-all              # ERROR: must be 'read-all' or 'write-all'
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ng
```

```yaml
on: push
permissions: read-all               # WARNING: overly broad; prefer explicit per-scope mapping
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ng
```

```yaml
on: push
jobs:
  build:
    permissions:
      contents: admin              # ERROR: must be 'read', 'write', or 'none'
    runs-on: ubuntu-24.04
    steps:
      - run: echo ng
```

**Remediation:** Replace scalar permissions with explicit per-scope mapping at the job level:

```yaml
# Before (workflow-level scalar)
on: push
permissions: read-all
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ng

---
# After (job-level explicit scopes)
on: push
jobs:
  build:
    permissions:
      contents: read
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

---

### `needs-graph`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates the job dependency graph. Errors on unknown dependency targets and circular dependencies.

**Why:** Broken dependency graphs create deadlocks or incorrect execution order, leading to partial or unreliable CI results.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    needs: nonexistent       # ERROR: references unknown job
    runs-on: ubuntu-24.04
    steps:
      - run: echo ng
```

```yaml
on: push
jobs:
  a:
    needs: b                 # ERROR: cyclic dependencies detected
    runs-on: ubuntu-24.04
    steps:
      - run: echo a
  b:
    needs: a
    runs-on: ubuntu-24.04
    steps:
      - run: echo b
```

**Remediation:**

```yaml
on: push
jobs:
  setup:
    runs-on: ubuntu-24.04
    steps:
      - run: echo setup
  build:
    needs: setup
    runs-on: ubuntu-24.04
    steps:
      - run: echo build
```

---

### `background-steps`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates background step flow in workflow jobs: `wait` / `cancel` references must target defined background steps in execution order, and a job must not run more than 10 background steps concurrently.

**Why:** GitHub Actions rejects invalid background references at runtime and limits concurrent background steps to 10 per job. Catching these issues early avoids failed workflow runs.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-latest
    steps:
      - wait: [svc]
      - id: svc
        run: npm start
        background: true
```

**Remediation:** Define background steps before `wait` / `cancel` references, mark targets with `background: true` (or run them inside `parallel`), and split large `parallel` groups so at most 10 backgrounds are active at once:

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-latest
    steps:
      - id: svc
        run: npm start
        background: true
      - wait: [svc]
```

**When fixing:**

- `parallel` child steps are implicitly background; waiting on their ids after the `parallel` block is allowed.
- `wait` / `cancel` id matching is case-insensitive.
- Peak-count warnings exclude steps whose `if:` folds to a constant falsy value; non-constant `if:` conditions are excluded from the count (under-count is possible).
- Diagnostics attach `structure-path` metadata for richer CLI snippets.

**Peak count and non-constant `if:` (intentional under-count):**

Seiton only adds a step to the concurrent peak when its `if:` is absent or folds to a constant truthy value at lint time. Dynamic conditions are skipped so default-on lint stays quiet on common patterns. Runtime may still run more than 10 backgrounds; split `parallel` groups when that risk matters.

```yaml
# No peak warning: each child has non-constant if:, so none count toward the limit.
on: push
jobs:
  build:
    runs-on: ubuntu-latest
    steps:
      - parallel:
          - id: child0
            run: echo 0
            if: ${{ github.ref == 'main' }}
          # ... child1 .. child10 with the same if: pattern
```

```yaml
# Peak warning: eleven unconditional parallel children all count.
on: push
jobs:
  build:
    runs-on: ubuntu-latest
    steps:
      - parallel:
          - id: child0
            run: echo 0
          # ... child1 .. child10 without if:
```

---

### `shell-name`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates shell names in workflow/job defaults and `run` steps. Reports shells outside the supported set for the target platform.

**Why:** Unsupported shell declarations fail at execution time and can silently diverge behavior across runner platforms.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo hello
        shell: zsh             # ERROR: invalid shell name
```

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo hello
        shell: cmd             # ERROR: cmd is not available on ubuntu
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo hello
        shell: bash
```

---

### `id-naming`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Validates `job.id` and `step.id` values. IDs must use only alphanumeric characters, hyphens, and underscores.

**Why:** Invalid IDs break references such as `needs`, `steps.<id>`, and outputs, which can lead to skipped dependencies or empty runtime values.

**Example trigger:**

```yaml
on: push
jobs:
  1build:                   # ERROR: must start with a letter or _
    runs-on: ubuntu-24.04
    steps:
      - run: echo ng
```

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - id: setup.v1          # ERROR: invalid step ID
        run: echo ng
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - id: setup-v1
        run: echo ok
```

**When fixing:**

- Auto-fix rewrites deterministic `needs` string references in the same workflow.
- Expression references (for example `${{ needs.old-id.outputs.x }}`) may still require manual updates.
- If normalization would create duplicates, auto-fix is not attached.

---

### `glob-pattern`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates glob syntax in event trigger filters. Reports invalid patterns and incompatible filter combinations (`branches` vs `branches-ignore`, `paths` vs `paths-ignore`, `tags` vs `tags-ignore`).

**Why:** Invalid trigger filters cause workflows to run too often or not at all, which can break release and protection pipelines.

**Example trigger:**

```yaml
on:
  push:
    branches:
      - "**[invalid"          # ERROR: invalid glob syntax
    branches-ignore:          # ERROR: incompatible with branches
      - develop
```

**Remediation:**

```yaml
on:
  push:
    branches:
      - main
      - "feature/**"
```

---

### `runner-label`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns on unknown GitHub-hosted runner labels in `runs-on`, and on labels that GitHub has deprecated. Reports an error when the labels of one job select different operating systems (`xcode-*` labels are macOS). Self-hosted labels and expression-only values are excluded.

**Why:** Unknown or conflicting runner labels lead to scheduling failures or platform mismatches that destabilize CI. A deprecated label still runs today, but GitHub fails jobs on it during brownouts and then removes it. The warning names the labels to use instead and links the announcement.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-9999     # WARNING: unknown label
    steps:
      - run: echo ng
```

```yaml
on: push
jobs:
  build:
    runs-on: [ubuntu-latest, windows-latest]  # ERROR: OS conflict
    steps:
      - run: echo ng
```

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-22.04    # WARNING: deprecated label, use "ubuntu-24.04" or "ubuntu-26.04"
    steps:
      - run: echo ng
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

**Configuration:**

- `known-hosted-labels`: Add runner labels that should be treated as known GitHub-hosted labels (reduces unknown-label false positives). It does not turn off the deprecated-label warning.
- See: [configuration.md#runner-labelknown-hosted-labels](configuration.md#runner-labelknown-hosted-labels)

---

### `runner-no-latest`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Warns when moving `*-latest` runner labels (`ubuntu-latest`, `windows-latest`, `macos-latest`) are used. These labels silently change the underlying runner when GitHub releases a new version. Also detects custom labels configured via `fix-mapping`.

**Why:** Moving runner aliases can change image contents and default toolchains without any workflow diff, causing sudden CI regressions. Pinning to explicit versions keeps execution environments reproducible.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-latest   # WARNING: prefer explicit version
    steps:
      - run: echo ng
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

**When fixing:**

- `seiton --fix` can rewrite labels when `rules.runner-no-latest.fix-mapping` is configured. If the job uses a YAML anchor or alias, the label receives a warning without a replacement.
- After pinning, verify tool/runtime compatibility on the new fixed image.
- For custom/self-hosted labels, ensure the replacement label exists in the runner fleet.

**Configuration:**

- `fix-mapping`: Define a label replacement map (`source -> pinned`) used by detection and `seiton --fix` rewrite targets.
- See: [configuration.md#runner-no-latestfix-mapping](configuration.md#runner-no-latestfix-mapping)

---

### `popular-action-inputs`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Validates input names for well-known popular actions. Reports unknown input keys that are likely typos.

**Why:** Input typos are often silently ignored by actions, so workflows can succeed while executing unintended defaults.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@de0fac2e4500dabe0009e67214ff5f5447ce83dd # v6.0.2
        with:
          persist-credentials: false
          fetch-depht: 1      # ERROR: typo; did you mean 'fetch-depth'?
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@de0fac2e4500dabe0009e67214ff5f5447ce83dd # v6.0.2
        with:
          persist-credentials: false
          fetch-depth: 1
```

**When fixing:**

- Auto-fix is attached only for unambiguous closest matches.
- Seiton knows the inputs of one major of each action, usually the latest. When `uses:` names an older major, such as `actions/attest@v3`, no fix is attached, because that major can lack the suggested input. A ref pinned to a commit SHA has no major that Seiton can read, so it still gets the fix.
- Confirm the suggested key matches intent, not only spelling similarity.
- Re-run the job to verify behavior did not change unexpectedly.

---

### `action-shell-is-required`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Requires an explicit `shell` declaration on composite action `run` steps. Applies only to action-metadata files.

**Why:** Composite actions must be explicit about shell semantics to stay portable across caller workflows and runner OSes.

**Example trigger (action.yml):**

```yaml
name: My action
description: Sample composite action
runs:
  using: composite
  steps:
    - run: echo hello
      # ERROR: shell is required for composite action run steps
```

**Remediation:**

```yaml
name: My action
description: Sample composite action
runs:
  using: composite
  steps:
    - run: echo hello
      shell: bash
```

---

### `matrix`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates `strategy.matrix` definitions. Reports inconsistent keys, invalid `include`/`exclude` shapes, and suspicious expansion patterns.

**Why:** Matrix shape errors can explode combinations, skip intended targets, or fail jobs unpredictably.

**Example trigger:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    strategy:
      matrix:
        os: []              # ERROR: axis has no values
        exclude:
          - arch: x64       # ERROR: unknown axis 'arch'
    steps:
      - run: echo ng
```

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    strategy:
      matrix:
        node: [10, 12, 14]
        os: [ubuntu-24.04, macos-15]
        exclude:
          - node: 13        # ERROR: value 13 does not match matrix combinations
            os: ubuntu-24.04
    steps:
      - run: echo ng
```

**Remediation:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    strategy:
      matrix:
        node: [10, 12, 14]
        os: [ubuntu-24.04, macos-15]
        exclude:
          - node: 10
            os: macos-15
    steps:
      - run: echo ok
```

---

### `env-var`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates environment variable names in `env:` blocks follow the portable naming convention `[A-Z_][A-Z0-9_]*`. Reports names that contain lowercase letters, dashes, or start with a digit.

**Why:** Portable env naming avoids shell-specific parsing differences and reduces subtle cross-platform failures.

**Example trigger:**

```yaml
on: push
env:
  foobar: x           # WARNING: not portable (lowercase)
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - env:
          foo-bar: x     # WARNING: not portable (contains dash)
        run: echo ng "${foo-bar}"
```

**Remediation:** Rename environment variables to use only uppercase letters, digits, and underscores:

```yaml
on: push
env:
  FOOBAR: x
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - env:
          FOO_BAR: x
        run: echo ok "${FOO_BAR}"
```

When a lowercase `env:` key only forwards an input or secret to a single `with:` field, you can often skip the intermediate variable and reference the context directly:

```yaml
# Avoid: lowercase env key used only to pass inputs into with:
env:
  upstream: ${{ inputs.upstream }}
steps:
  - uses: actions/checkout@v7
    with:
      ref: ${{ env.upstream }}

# Option A: uppercase env key (update every reference)
env:
  UPSTREAM: ${{ inputs.upstream }}
steps:
  - uses: actions/checkout@v7
    with:
      ref: ${{ env.UPSTREAM }}

# Option B: pass inputs directly when used once
steps:
  - uses: actions/checkout@v7
    with:
      ref: ${{ inputs.upstream }}
```

---

### `if-cond`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns on malformed, constant, or unsound `if` conditions. Reports always-true / always-false conditions and context misuse.

**Why:** Unsound conditions weaken workflow control-flow guarantees and can unintentionally run or skip privileged steps.

**Example trigger:**

```yaml
jobs:
  build:
    if: ${{ false }}        # ERROR: constant expression in condition
    runs-on: ubuntu-24.04
    steps:
      - if: ${{ !false }}   # ERROR: constant expression
        run: echo ng
      - if: ${{ 42 }}       # ERROR: constant expression
        run: echo ng
      - if: "${{ github.event_name == 'push' }} "  # ERROR: always true (trailing chars)
        run: echo ng
```

**Remediation:**

```yaml
jobs:
  build:
    if: ${{ github.ref != '' }}
    runs-on: ubuntu-24.04
    steps:
      - if: ${{ success() }}
        run: echo ok
```

---

### `fake-ternary`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when `cond && a || b` fake ternary idioms are used in expression-bearing fields. This pattern has different semantics from a true ternary when `a` is falsy.

The idiom is found at any operand of a chain of `||`: `inputs.a || inputs.c && 'x' || 'y'` is reported like `inputs.c && 'x' || 'y'`. Nothing is reported when `a` and `b` are both booleans, such as comparisons, `!x`, `success()`, `github.ref_protected`, and `&&` or `||` of booleans. An input of type `boolean` is not seen as a boolean, so `cond && true || inputs.deploy` is still reported.

**Why:** Fake ternary patterns are easy to misread and produce incorrect branches when the middle value can be falsy.

**Example trigger:**

```yaml
jobs:
  build:
    # ERROR: fake ternary pattern
    if: ${{ github.ref_name == 'main' && 'prod' || 'dev' }}
    runs-on: ubuntu-24.04
    steps:
      - if: ${{ inputs.deploy && 'yes' || 'no' }}
        run: echo ng
```

**Remediation:** Use explicit `if`-based branching or GitHub Actions' native conditional:

```yaml
jobs:
  build:
    if: ${{ github.ref_name == 'main' }}
    runs-on: ubuntu-24.04
    steps:
      - if: ${{ inputs.deploy }}
        run: echo yes
```

---

### `if-expr-wrapper`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Warns when `if:` conditions are missing the `${{ }}` expression wrapper. Auto-fix is offered for single-line scalars without existing `${{` markers.

**Why:** Unwrapped conditions can be interpreted as plain strings and evaluated differently than intended, weakening gate logic.

**Example trigger:**

```yaml
jobs:
  build:
    if: github.ref != 'refs/heads/main'   # WARNING: missing ${{ }} wrapper
    runs-on: ubuntu-24.04
    steps:
      - if: github.event_name == 'push'   # WARNING: missing ${{ }} wrapper
        run: echo ng
      - if: "!cancelled()"                # WARNING: missing ${{ }} wrapper
        run: echo ng
```

**Remediation:** Wrap expressions in `${{ }}`:

```yaml
jobs:
  build:
    if: ${{ github.ref != 'refs/heads/main' }}
    runs-on: ubuntu-24.04
    steps:
      - if: ${{ github.event_name == 'push' }}
        run: echo ok
      - if: ${{ !cancelled() }}
        run: echo ok
```

**When fixing:**

- Auto-fix targets single-line scalar forms only.
- A quoted condition loses its quotes when the wrapped value is valid without them: `if: "!cancelled()"` becomes `if: ${{ !cancelled() }}`.
- The quotes stay when the value needs them. This is the case when the value contains `: ` or ` #`, or when the condition is in a flow mapping: `if: "github.ref == 'a: b'"` becomes `if: "${{ github.ref == 'a: b' }}"`.
- No auto-fix is attached to an unquoted condition in a flow mapping (`{ if: github.ref == 'x', ... }`); add the wrapper and quotes by hand.
- Re-check quoting and operator behavior (`!`, function calls) after wrapping.

> **Note:** Bare `true`, `false`, `always()`, `failure()`, `cancelled()`, `success()` literals are intentionally excluded from this rule since GitHub Actions handles them natively.

---

### `unsound-condition`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Warns when the `if:` of a composite step in action metadata uses a YAML block scalar (`|` or `>`) together with a fenced expression `${{ ... }}`. A trailing newline preserved by clip or keep chomping makes the final value a non-empty string, so the condition becomes truthy unexpectedly.

The rule checks `action.yml` and `action.yaml`. GitHub removes trailing line breaks from workflow conditions.

**Why:** This pattern can make a condition effectively always truthy and unintentionally run guarded steps.

**Example trigger:**

```yaml
runs:
  using: composite
  steps:
    - if: |
        ${{ github.event_name == 'push' }}
      shell: bash
      run: echo ng
```

**Remediation:** Use strip chomping so the trailing newline is removed:

```yaml
runs:
  using: composite
  steps:
    - if: |-
        ${{ github.event_name == 'push' }}
      shell: bash
      run: echo ok
```

**When fixing:**

- Auto-fix changes clip or keep chomping to strip chomping when Seiton can locate the indicator and confirm that the edit leaves a single fenced expression. It preserves any explicit indentation indicator.
- Validate behavior on representative events after chomping changes.

---

### `concurrency-limits`

| Default | Network | Auto-fix |
|---|---|---|
| ✗ | — | ✗ |

Warns when workflows or jobs lack `concurrency` settings with explicit `cancel-in-progress`. Without concurrency limits, parallel runs can waste resources and cause race conditions.

**Why:** Missing concurrency controls can trigger overlapping deploys and non-deterministic state transitions in shared environments.

**Example trigger:**

```yaml
on: push
# WARNING: workflow does not declare concurrency
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ng
```

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    concurrency: my-group  # WARNING: missing 'cancel-in-progress'
    steps:
      - run: echo ng
```

**Remediation:** Add a `concurrency` block with `group` and `cancel-in-progress`:

```yaml
on: push
concurrency:
  group: ${{ github.workflow }}-${{ github.ref }}
  cancel-in-progress: true
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

**When fixing:**

- `cancel-in-progress: true` can terminate in-flight runs; ensure this behavior is acceptable for deploy/release jobs.
- Design `group` keys carefully to avoid unrelated branches canceling each other.
- With `queue: max`, set `cancel-in-progress: false`. GitHub rejects `queue: max` together with `cancel-in-progress: true`, and seiton reports it as a `syntax-check` error.

> **Note:** Reusable-only workflows (`on: workflow_call`) and workflow-call jobs (`uses:`) are skipped. When workflow-level concurrency is set, job-level checks are suppressed.

---

### `unsound-contains`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Detects `contains()` conditions that treat a plain string like a membership list, allowing substring matches to bypass the intended check.

**Why:** Substring membership checks are bypass-prone and can let attacker-influenced values satisfy privileged conditions.

**Example trigger:**

```yaml
jobs:
  deploy:
    if: ${{ contains('refs/heads/main refs/heads/develop', github.ref) }}
    runs-on: ubuntu-24.04
    steps:
      - run: echo ng
```

**Remediation:** Use an actual array via `fromJSON()` or explicit equality checks:

```yaml
jobs:
  deploy:
    if: ${{ contains(fromJSON('["refs/heads/main","refs/heads/develop"]'), github.ref) }}
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

> **Severity note:** This rule emits an error when the second argument is user-controllable (for example `github.ref`, `github['ref']`, `github.actor`, `env.*`, `env['NAME']`, `inputs.*`) and an info diagnostic for other context references.

---

### `bot-conditions`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when a workflow gates privileged behavior on spoofable bot actor contexts such as `github.actor`, `github['actor']`, `github.triggering_actor`, `github.event.pull_request.sender.login`, `github.event['pull_request'].sender['login']`, `github.actor_id`, or `github['event']['pull_request']['sender']['id']`.

**Why:** Actor identity in trigger context can be spoofed or misattributed; privileged bot-only logic should bind to trusted PR-author context.

**Example trigger:**

```yaml
on: pull_request
jobs:
  automerge:
    if: ${{ github.actor == 'dependabot[bot]' }}
    runs-on: ubuntu-24.04
    permissions:
      contents: write
      pull-requests: write
    steps:
      - run: gh pr merge --auto --merge "$PR_URL"
        env:
          PR_URL: ${{ github.event.pull_request.html_url }}
          GH_TOKEN: ${{ github.token }}
```

**Remediation:** Prefer a context tied to the PR author rather than the trigger actor:

```yaml
on: pull_request
jobs:
  automerge:
    if: ${{ github.event.pull_request.user.login == 'dependabot[bot]' }}
    runs-on: ubuntu-24.04
    permissions:
      contents: write
      pull-requests: write
    steps:
      - run: gh pr merge --auto --merge "$PR_URL"
        env:
          PR_URL: ${{ github.event.pull_request.html_url }}
          GH_TOKEN: ${{ github.token }}
```

**Notes:**

- **Severity:**
  - **warning** — equality checks (`==`): grants privileges to a bot identity that can be spoofed.
  - **info** — inequality checks (`!=`): exclusion pattern with lower risk (attacker gains only normal processing). Reported only when `strict-detection: true` (default: off).

- **Suppression:** The diagnostic is suppressed entirely when:
  - A spoofable context comparison is AND-conjoined with a non-spoofable trigger-author context (`github.event.pull_request.user.login` or `github.event.pull_request.user.id`) checking the same literal value with the same operator (`==` with `==`, `!=` with `!=`).
  - Workflow triggers are not PR-only — for example `on: push` only, `on: schedule` only, or mixed triggers such as `push` + `pull_request` where `github.event.pull_request.user.login` is unavailable on non-PR events and `github.actor` is the practical cross-trigger bot check.
  - Diagnostics remain for PR-only workflows (`pull_request`, `pull_request_target`, `pull_request_review`, `pull_request_review_comment` only) where a trigger-author alternative is actionable.
- Known bot ID comparisons such as `github.actor_id == '49699333'` and equivalent bracket/index-style forms like `github['ACTOR_ID'] == 49699333` are also flagged. Prefer the corresponding trigger-author context like `github.event.pull_request.user.id`.

**Configuration:**

- `strict-detection`: Enable detection of inequality checks (`!=`) against spoofable contexts. This pattern is often used for exclusion (for example, "if not a bot") and has lower risk than equality checks, but it can still be bypassed by spoofing the trigger actor. Default is `false` to reduce false positives in common exclusion patterns.
- See: [configuration.md#bot-conditionsstrict-detection](configuration.md#bot-conditionsstrict-detection)

<a id="bot-conditions-decision-matrix"></a>

**Decision matrix** (when does this rule report? `*` = any value):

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

PR-only means `pull_request`, `pull_request_target`, `pull_request_review`, or `pull_request_review_comment` only (no `push`, `schedule`, `workflow_dispatch`, etc.).

---

### `artipacked`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Detects credential leakage risk when `actions/checkout` (without `persist-credentials: false`) is followed later in the same job by `actions/upload-artifact` uploading a dangerous path (root-like, parent-directory, or workspace-expression forms).

**Why:** Combining persisted git credentials with broad artifact uploads can leak repository credentials to downloadable artifacts.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@b4ffde65f46336ab88eb53be808477a3936bae11 # v4
      - uses: actions/upload-artifact@5d5d22a31266ced268874388b861e4b58bb5c2f3 # v4
        with:
          name: my-artifact
          path: .
          include-hidden-files: true
```

**Remediation:** Set `persist-credentials: false` on the checkout step, or upload only specific subdirectories:

```yaml
steps:
  - uses: actions/checkout@b4ffde65f46336ab88eb53be808477a3936bae11 # v4
    with:
      persist-credentials: false
  - uses: actions/upload-artifact@5d5d22a31266ced268874388b861e4b58bb5c2f3 # v4
    with:
      name: my-artifact
      path: dist/
```

**When fixing:**

- If you disable persisted credentials, verify later authenticated git operations still succeed with explicit auth.
- If you narrow artifact paths, ensure required files are still included for downstream consumers.

**Notes:**

<details>
<summary>Edge cases and detection details</summary>

- **Dangerous paths** include `.`, `..`, `*`, `./*`, `./**`, `./**/*`, `**`, `**/*`, `${{ github.workspace }}`, `${{ github.workspace }}/**`, `${{ github.workspace }}/..`, `../../_temp`, and their variants. Bracket-form expressions (`${{ github['workspace'] }}`) and normalized equivalents (`repo/..`) are also recognized. Workspace-expression suffixes are recognized only when the suffix is empty or starts with `/` or `\`.
- **Severity split:** error for legacy checkout (v1–v5, credentials in `.git/config`) with hidden-file upload risk; warning for checkout v6+ when the upload path can reach `$RUNNER_TEMP` (e.g., `../..`, `../../_temp`).
- **Hidden-file behavior:** `actions/upload-artifact@v4.4+` excludes hidden files by default. For unparseable refs (branch names, SHAs, arbitrary tags), the rule conservatively assumes hidden-file inclusion.
- **Exclusion suppression:** legacy case can be suppressed by globs like `!.git/**`, `!.git/config`, `!repo/.git/**`, or `!**/.git/**` when they cover all reachable `.git/config` locations. Bare `!.git` never suppresses. For v6+, suppression requires a recursive runner-temp subtree exclusion (`!../../_temp/**`).
- **Deferred scope:** checkout `with.path` subdirectory correlation with upload paths is not yet implemented.
- This rule is independent of `checkout-persist-credentials`. The latter flags every checkout without `persist-credentials: false`; `artipacked` only fires when a later dangerous upload in the same job can expose credentials.

</details>

---

### `deprecated-commands`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Detects deprecated workflow command syntax (`::set-output`, `::save-state`, `::add-path`, `::set-env`) in `run` scripts. These commands are blocked or unsafe on modern runners.

**Why:** Deprecated command channels bypass current hardening and are increasingly unsupported on modern GitHub-hosted runners.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo "::set-output name=digest::$DIGEST"
        # ERROR: workflow command "set-output" was deprecated
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo "result=ok" >> "$GITHUB_OUTPUT"
```

---

### `dispatch-inputs`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates `workflow_dispatch` input definitions for structural correctness. Reports excessive input count (max 25), type/option mismatches, invalid defaults, and duplicate options.

**Why:** Invalid dispatch input schemas break manual/API-triggered workflows and can invalidate release/runbook entrypoints.

**Example trigger:**

```yaml
on:
  workflow_dispatch:
    inputs:
      env:
        type: choice
        # ERROR: choice type must define non-empty options
      mode:
        type: string
        options:            # ERROR: options only valid for 'choice' type
          - fast
          - slow
      count:
        type: number
        default: abc        # ERROR: default is not a valid number
      flag:
        type: boolean
        default: yes        # ERROR: boolean default must be 'true' or 'false'
```

**Remediation:**

```yaml
on:
  workflow_dispatch:
    inputs:
      env:
        type: choice
        options:
          - staging
          - production
      mode:
        type: string
        default: fast
      count:
        type: number
        default: 10
      flag:
        type: boolean
        default: true
```

---

### `schedule-event`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates `schedule` cron expressions for syntax correctness, minimum interval enforcement (5 minutes), and timezone validity.

The interval is the shortest one between two times in the cron expression. The rule does not apply `timezone` to it: when a daylight saving change makes an interval shorter than in the cron expression, the shorter interval is not counted.

**Why:** An invalid schedule never runs. The shortest interval that GitHub Actions supports is 5 minutes, so a cron with a shorter one does not run as often as it asks for.

**Example trigger:**

```yaml
on:
  schedule:
    - cron: "* * * * *"           # ERROR: more frequent than GitHub supports (the shortest interval is 1 minute)
    - cron: "0,30,33 * * * *"     # ERROR: the shortest interval is 3 minutes (from 30 to 33)
    - cron: "0 0 31 2 *"         # valid syntax but Feb 31 never triggers (no error, but suspicious)
    - cron: "0 25 * * *"         # ERROR: invalid hour value (0-23)
    - cron: "0 0 * * 7"          # ERROR: day of week is 0-6 (Sunday is 0)
```

**Remediation:**

```yaml
on:
  schedule:
    - cron: "*/15 * * * *"       # every 15 minutes (meets 5-min minimum)
    - cron: "0 9 * * 1-5"        # weekdays at 09:00
```

---

### `workflow-call-input-default`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates `workflow_call` input default values match their declared types. Also reports an error when a required input has a default value (the default will never be used).

**Why:** Invalid workflow-call defaults create reusable workflow contract drift and break downstream callers.

**Example trigger:**

```yaml
on:
  workflow_call:
    inputs:
      enabled:
        type: boolean
        default: yes              # ERROR: boolean default must be 'true' or 'false'
      retries:
        type: number
        default: many             # ERROR: number default is not numeric
      name:
        type: string
        required: true
        default: foo              # ERROR: required input's default will never be used
```

**Remediation:**

```yaml
on:
  workflow_call:
    inputs:
      enabled:
        type: boolean
        default: true
      retries:
        type: number
        default: 3
      name:
        type: string
        required: true
```

---

### `local-action-inputs`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Validates that local/composite action invocations (`uses: ./path`, `../path`, or `$/path`) provide all required inputs and do not pass unknown input keys. Also warns on deprecated inputs. Applies only to workflow files.

It also checks the YAML value of `runs.using`. `node12` and `node16` are errors. `node20` is a warning on GitHub Cloud and is accepted when `network.github.ghes-api-url` is configured. The other accepted values are `node24`, `composite`, and `docker`.

**Why:** Local action contract mismatches fail execution at call sites and are easy to miss during action evolution.

**Given the following local action (`./actions/deploy/action.yml`):**

```yaml
name: Deploy
description: Deploy to target environment
inputs:
  target:
    description: Deployment target
    required: true
  environment:
    description: Environment name
    required: true
  dry-run:
    description: Skip actual deployment
    required: false
    default: "false"
```

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: ./actions/deploy
        with:
          target: prod
          unknown-key: x          # ERROR: unknown input 'unknown-key'
          # (missing 'environment' which is required by action.yml)
```

**Remediation:** Provide all required inputs and remove unknown keys:

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: ./actions/deploy
        with:
          target: prod
          environment: production
```

> **Note:** This rule reads the local action's `action.yml` / `action.yaml` from disk. It only works when the workflow file path is available and the action metadata file exists.

---

### `outdated-action-runner`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Reports popular action versions that declare retired Node.js runtimes. GitHub Cloud runs these actions on Node 24. When `network.github.ghes-api-url` is configured, Seiton accepts `node20` and reports older runtimes without assuming a Node 24 fallback.

| Runtime of the referenced major | Severity |
|---|---|
| `node16` or older (`node12`, `node16`) | error |
| `node20` (retired on GitHub Cloud on 2026-09-23) | warning on GitHub Cloud |

The runtime of each major comes from the popular-actions catalog. When the runtime changed inside one major, the latest release of that major decides.

**Why:** The action was built and tested for a runtime that the runner no longer has. On Node 24 it can fail or behave differently. Actions for `node12` and `node16` are the most likely to break, so they are errors.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@v3   # ERROR: node16 or older
      - uses: actions/checkout@v4   # WARNING: node20
```

**Remediation:** Update to a newer major version of the action:

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@v6
```

> **Note:** Catalog entries match an exact action name. The `actions/cache` entry does not cover `actions/cache/save` or `actions/cache/restore`. Refs without a recognized major use the catalog's current runtime. The rule cannot infer a major from a commit SHA or a version comment (`actions/checkout@<sha> # v4.2.2`). In a standalone `action.yml`, the rule checks `uses:` refs in composite steps. For a local action called from a workflow, `local-action-inputs` checks the action's own `runs.using`.

---

## Security

---

### `template-injection`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Detects unsafe direct interpolation of untrusted `github.event`-origin data into `run` script sinks. Using `${{ github.event.* }}` directly in a script can allow attackers to inject arbitrary shell commands through PR titles, comments, or labels.

**Why:** Event payload values are often user-controlled in fork/comment flows, so direct interpolation crosses trust boundaries and can lead to command injection.

**Example trigger:**

```yaml
- run: |
    echo "PR title: ${{ github.event.pull_request.title }}"
  # ERROR: pull_request.title is user-controlled
```

**Remediation:** Map untrusted values into environment variables first, then reference them as `$VAR` in the script:

```yaml
- env:
    PR_TITLE: ${{ github.event.pull_request.title }}
  run: |
    echo "PR title: $PR_TITLE"
```

**When fixing:**

- Auto-fix covers deterministic `run:` sink cases; some heredoc/quoting forms and `actions/github-script` remain manual.
- No auto-fix is attached when the `run:` value is a quoted YAML scalar that already has escapes (`''` or `\"`): the new shell text would need YAML escapes of its own.
- Prefer moving full expressions to `env:` and keeping shell scripts variable-only.
- Verify sensitive values are not echoed after migration.

---

### `dangerous-triggers`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when high-risk trigger events (`pull_request_target`, `workflow_run`, etc.) are used. These events execute with elevated repository context and write permissions.

**Why:** High-privilege trigger types can execute attacker-influenced code with repository-level authority, making fork and event-chain abuse significantly more dangerous.

**GitHub's default policy:** Since 2026-12-02, GitHub blocks `pull_request_target` by default in public repositories unless an Actions event policy allows it. Private and internal repositories and GitHub Enterprise Server are not affected. Seiton cannot see the repository visibility or its policies, so this rule reports `pull_request_target` in every repository. See the [announcement](https://github.blog/changelog/2026-11-02-pull_request_target-blocked-by-default-december-2/) and [Securely using `pull_request_target`](https://docs.github.com/actions/reference/security/securely-using-pull_request_target#default-policy-for-pull_request_target).

**Example trigger:**

```yaml
on: pull_request_target    # WARNING: potentially dangerous trigger
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ng
```

**Remediation:** Restrict the trigger scope, add strict condition guards, or replace with a safer event. Common approaches:

- Switch to `pull_request` (unprivileged fork context) when secrets are not needed
- In a public repository that must keep `pull_request_target`, allow it with an Actions event policy that targets the workflow file
- Add `if:` conditions (e.g. `github.event.pull_request.head.repo.full_name == github.repository`) to limit execution to trusted sources
- Isolate privileged work into a separate job gated by an explicit condition
- Use `on: push` when the workflow only needs to run on commits to the default branch

```yaml
# Approach A: switch to a safer event
on: pull_request
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

```yaml
# Approach B: guard with condition on pull_request_target
on: pull_request_target
jobs:
  build:
    runs-on: ubuntu-24.04
    if: ${{ github.event.pull_request.head.repo.full_name == github.repository }}
    steps:
      - run: echo ok
```

**When fixing:**

- Switching to `pull_request` reduces privilege and can disable secret-dependent steps by design.
- Conditional guards reduce risk but do not fully remove trust-boundary complexity; keep privileged operations isolated.
- Re-test approval/deploy flows after trigger changes to confirm expected execution paths.

**Configuration:**

- `events`: Add trigger event names treated as dangerous for this rule (additive to built-in defaults).
- See: [configuration.md#dangerous-triggersevents](configuration.md#dangerous-triggersevents)

---

### `run-env-context-direct-use`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Errors when `${{ env.* }}` is directly interpolated inside a `run` script. Shell variable expansion (`$VAR` / `$env:VAR`) must be used instead. By default, no diagnostic is emitted in shell no-expand contexts (single-quoted shell strings and single-quoted heredocs).

**Why:** Expression interpolation happens before shell execution and can mismatch shell quoting/expansion semantics, producing brittle behavior.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo "${{ env.VERSION }}"  # ERROR: use $VERSION instead
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo "$VERSION"
```

**When fixing:**

- Use `$VAR` for POSIX shells and `$env:VAR` for PowerShell.
- Enable `rules.run-env-context-direct-use.strict: true` to diagnose shell single-quoted contexts.
- Simple standalone single-quoted forms like `'${{ env.VERSION }}'` are auto-fixed by rewriting to double-quoted shell-variable form (`"${VERSION}"` / `"$env:VERSION"`) when strict mode is enabled.
- Compound expressions are not auto-fixed; move them into `env:` first, then reference shell variables.
- No auto-fix is attached inside no-expand heredocs or complex single-quoted regions (e.g. `'pre-${{ env.VERSION }}-post'`); review these manually.

Replace `${{ env.VAR }}` with `$VAR` (bash/sh) or `$env:VAR` (PowerShell).

For compound expressions (e.g. `${{ env.TAG || 'fallback' }}`), no auto-fix is available. A help message suggests moving the entire expression to an `env:` block and referencing the shell variable instead.

**Shell context policy**

| Shell context | `strict` | Outcome |
|---|---|---|
| Unquoted or double-quoted (expandable) | n/a | Diagnose |
| Shell single-quoted (`'...${{ }}...'`) | `false` | Suppress |
| Shell single-quoted (`'...${{ }}...'`) | `true` | Diagnose |
| Single-quoted heredoc (`<<'EOF'` body) | any | Suppress |

Auto-fix when a diagnostic is emitted:

| Shell context | Outcome |
|---|---|
| Unquoted or double-quoted | Fix when safe |
| Shell single-quoted | Simple standalone token only (`strict: true` only) |
| Single-quoted heredoc | n/a (suppressed) |
| Complex single-quoted (e.g. `'pre-${{ env.X }}-post'`) | No fix (diagnosed under `strict: true` only) |

- Single quotes inside a double-quoted string do not suppress detection.
- Shell single-quote detection is line-scoped (quotes are not tracked across newlines).
- The shell context is read from the script, not from the YAML quoting. `run: 'echo ${{ ... }}'` is a single-quoted YAML scalar with an unquoted shell expression, so it is diagnosed.
- No auto-fix is attached when the new shell text would need YAML escapes: the `run:` value is a quoted YAML scalar that already has escapes (`''` or `\"`), or the fix would write shell double quotes into a quoted YAML scalar.

---

### `run-secrets-context-direct-use`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Errors when `${{ secrets.* }}` is directly interpolated inside a `run` script. Secrets should be mapped via `env:` and referenced through shell variables.

**Why:** Direct secret interpolation increases disclosure risk via logs and debugging output and weakens masking assumptions.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: |
          curl -H "Authorization: Bearer ${{ secrets.TOKEN }}"
        # ERROR: use env: indirection
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - env:
          TOKEN: ${{ secrets.TOKEN }}
        run: |
          curl -H "Authorization: Bearer $TOKEN"
```

**When fixing:**

- Auto-fix rewrites simple `${{ secrets.KEY }}` / `${{ secrets['KEY'] }}` by reusing an existing unique `env` mapping when present, or inserts a step `env:` entry and rewrites to the shell variable when `fix` is enabled.
- For compound expressions, move logic to `env:` manually and keep `run:` shell-variable-only; no fix is offered.
- Confirm secrets are not printed after refactoring.

Auto-fix replaces simple secret expressions when fix mode is on (`seiton --fix` or `fix` enabled in config). With no existing mapping, it adds `env: SECRET_NAME: ${{ secrets.SECRET_NAME }}` and rewrites the `run:` reference. Ambiguous mappings, heredoc no-expand bodies, and shell single-quoted strings remain no-fix. Shell single-quoted no-expand contexts still emit diagnostics with guidance for manual boundary refactoring.

**Shell context policy**

Unlike `run-env` / `run-inputs`, this rule keeps diagnostics in shell single-quoted contexts because secrets handling is security-sensitive. Only single-quoted heredocs are suppressed (no shell expansion occurs there).

| Shell context | Outcome |
|---|---|
| Unquoted or double-quoted (expandable) | Diagnose |
| Shell single-quoted (`'...${{ }}...'`) | Diagnose (manual-refactor guidance; no auto-fix) |
| Single-quoted heredoc (`<<'EOF'` body) | Suppress |

Auto-fix when a diagnostic is emitted:

| Shell context | Outcome |
|---|---|
| Unquoted or double-quoted | Fix when safe |
| Shell single-quoted | No fix |
| Single-quoted heredoc | n/a (suppressed) |

- The shell context is read from the script, not from the YAML quoting. `run: 'echo ${{ secrets.TOKEN }}'` is a single-quoted YAML scalar with an unquoted shell expression, so it follows the expandable row.
- No auto-fix is attached when the `run:` value is a quoted YAML scalar that already has escapes (`''` or `\"`): the new shell text would need YAML escapes of its own.

- Single quotes inside a double-quoted string do not suppress detection.
- Shell single-quote detection is line-scoped (quotes are not tracked across newlines).
- The shell context is read from the script, not from the YAML quoting. `run: 'echo ${{ ... }}'` is a single-quoted YAML scalar with an unquoted shell expression, so it is diagnosed.
- No auto-fix is attached when the new shell text would need YAML escapes: the `run:` value is a quoted YAML scalar that already has escapes (`''` or `\"`), or the fix would write shell double quotes into a quoted YAML scalar.

---

### `run-inputs-context-direct-use`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Errors when `${{ inputs.* }}` or `${{ github.event.inputs.* }}` are directly interpolated inside a `run` script. Inputs may be user-controlled. By default, no diagnostic is emitted inside shell no-expand contexts (single-quoted shell strings and single-quoted heredocs).

**Why:** Inputs can carry untrusted user data; direct interpolation into shell commands introduces injection and quoting risks.

**Example trigger:**

```yaml
on:
  workflow_dispatch:
    inputs:
      benchmark:
        required: false
        type: string
jobs:
  test:
    runs-on: ubuntu-24.04
    steps:
      - run: echo "${{ inputs.benchmark }}"   # ERROR: use env: indirection
```

**Remediation:**

```yaml
on:
  workflow_dispatch:
    inputs:
      benchmark:
        required: false
        type: string
jobs:
  test:
    runs-on: ubuntu-24.04
    steps:
      - env:
          BENCHMARK: ${{ inputs.benchmark }}
        run: echo "$BENCHMARK"
```

**When fixing:**

- Auto-fix may reuse an existing unique `env` mapping or insert a step-local mapping when deterministic.
- No fix is attached for ambiguous mappings.
- Enable `rules.run-inputs-context-direct-use.strict: true` to diagnose shell single-quoted contexts.
- Strict mode does not auto-fix shell single-quoted contexts (env mapping cannot be safely rewritten inside no-expand quotes); refactor manually.
- no-expand heredocs remain suppressed regardless of strict mode.
- Re-test dispatch/reusable-call paths after migration to confirm quoting and default behaviors.

**Notes:**

Auto-fix reuses an existing unique `env` mapping for the same input when available. Otherwise, when `fix` is enabled, it inserts a step-local `env:` entry and rewrites simple or compound expressions to a shell variable. For no-expand heredocs and shell single-quoted strings, this rule suppresses diagnostics to avoid non-actionable guidance. The env-insertion path additionally skips flow-style `env` and empty `env: {}`.

**Shell context policy**

| Shell context | `strict` | Outcome |
|---|---|---|
| Unquoted or double-quoted (expandable) | n/a | Diagnose |
| Shell single-quoted (`'...${{ }}...'`) | `false` | Suppress |
| Shell single-quoted (`'...${{ }}...'`) | `true` | Diagnose |
| Single-quoted heredoc (`<<'EOF'` body) | any | Suppress |

Auto-fix when a diagnostic is emitted:

| Shell context | Outcome |
|---|---|
| Unquoted or double-quoted | Fix when safe |
| Shell single-quoted | No fix (diagnosed under `strict: true` only) |
| Single-quoted heredoc | n/a (suppressed) |
| Complex single-quoted (e.g. `'pre-${{ inputs.X }}-post'`) | No fix (diagnosed under `strict: true` only) |

- Single quotes inside a double-quoted string do not suppress detection.
- Shell single-quote detection is line-scoped (quotes are not tracked across newlines).
- The shell context is read from the script, not from the YAML quoting. `run: 'echo ${{ ... }}'` is a single-quoted YAML scalar with an unquoted shell expression, so it is diagnosed.
- No auto-fix is attached when the new shell text would need YAML escapes: the `run:` value is a quoted YAML scalar that already has escapes (`''` or `\"`), or the fix would write shell double quotes into a quoted YAML scalar.

---

### `secrets-whole-context-access`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Errors when an expression references the entire `secrets` context as an object (e.g. `${{ toJson(secrets) }}`). This leaks all secrets simultaneously.

**Why:** Whole-context access collapses secret least-privilege boundaries and can expose every secret in one expression path.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo "${{ toJson(secrets) }}"  # ERROR: exposes all secrets
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - env:
          MY_SECRET: ${{ secrets.MY_SECRET }}
        run: some-command --token "$MY_SECRET"
```

**When fixing:**

- Replace bulk `secrets` usage with explicit per-key mappings only for required values.
- Avoid dynamic key selection patterns that force whole-context references.
- Verify logs and diagnostic output do not serialize secret-bearing objects.

---

### `expr-undefined-var`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Errors when expressions reference context roots unavailable in the current scope (e.g. `steps.*` at job level).

**Why:** Out-of-scope expression roots can evaluate unexpectedly and cause silent logic drift in conditions and computed values.

**Example trigger:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    if: ${{ steps.prep.outputs.ok == 'true' }}  # ERROR: "steps" not allowed here
    steps:
      - run: echo ok
```

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    if: ${{ matrix.os == 'ubuntu-24.04' }}     # ERROR: "matrix" not allowed here
    steps:
      - run: echo ok
```

**Remediation:** Use only the context variables available at the expression's scope:

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    if: ${{ github.ref == 'refs/heads/main' }}
    steps:
      - id: prep
        run: echo "ok=true" >> "$GITHUB_OUTPUT"
      - if: ${{ steps.prep.outputs.ok == 'true' }}
        run: echo ok
```

**When fixing:**

- Move each expression to a scope where the referenced context root is valid (workflow/job/step).
- Verify differences between `matrix`, `steps`, and `needs` availability after refactoring.
- Re-test both expected true and false paths for guarded steps.

**Configuration:**

- `assume-events`: Assume additional trigger events during expression validation to reduce event-context false positives.
- See: [configuration.md#expr-undefined-varassume-events](configuration.md#expr-undefined-varassume-events)

---

### `cache-poisoning-trigger`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when a **write-capable** `actions/cache` step, or an explicit **`cache-mode: write`** / **`cache-mode: write-only`**, appears in a workflow whose `on:` includes a **low-trust trigger** that can run on the default-branch cache scope. This aligns with [GitHub Actions read-only cache tokens for low-trust triggers](https://github.blog/changelog/2026-06-26-read-only-actions-cache-for-untrusted-triggers/) and the [dependency caching reference](https://docs.github.com/en/actions/reference/workflows-and-actions/dependency-caching#cache-access-for-low-trust-workflow-triggers).

The built-in set covers default-branch events that can result from outside user activity in a public repository. The rule matches event names regardless of activity filters.

`discussion`, `discussion_comment`, `fork`, `gollum`, `issue_comment`, `issues`, `pull_request_target`, `watch`, `workflow_run`.

These events also run on the default branch, but are **not** flagged by default because an outside user cannot start them directly. Add them to [`untrusted-triggers`](configuration.md#cache-poisoning-triggeruntrusted-triggers) if you want them flagged (`image_version` cannot be added):

- `check_run`, `check_suite`, `status`: started by apps and CI integrations.
- `branch_protection_rule`, `image_version`, `label`, `milestone`, `public`: started only by users with triage, write, or admin permission.

`push`, `workflow_dispatch`, `repository_dispatch`, `delete`, `registry_package`, `page_build`, and `schedule` may write default-branch caches by default.

Other events excluded from the built-in set:

- `pull_request`, `pull_request_review`, `pull_request_review_comment`: PR caches are scoped to the merge ref (`refs/pull/.../merge`). A merged `pull_request` run can have a branch as its `GITHUB_REF`.
- `create`, `deployment`, `deployment_status`, `merge_group`, `release`: they run on their own ref.
- `workflow_call`: it runs on the caller's ref.

**Why:** Low-trust events running on the default-branch context could previously poison caches that trusted workflows (`push`, `schedule`, etc.) later restored. GitHub now issues read-only cache tokens for those runs, but using restore-only cache steps on low-trust triggers remains best practice and avoids save warnings in workflow logs.

**Write-capable vs restore-only:**

| Action | Reported |
|---|---|
| `actions/cache` | Yes (restores and saves) |
| `actions/cache/save` | Yes |
| `actions/cache/restore` | No (restore-only) |

`lookup-only: true` on `actions/cache` skips download but **does not** disable saves.

**Explicit `cache-mode`:**

GitHub gives low-trust runs read-only cache access by default. Declaring `cache-mode: write` or `cache-mode: write-only` opts out of that default and lets a low-trust run write caches that trusted workflows later restore.

| Declaration | Reported |
|---|---|
| Job-level `cache-mode: write` / `write-only` | Yes, including a job that calls a reusable workflow |
| Workflow-level `cache-mode: write` / `write-only` | Yes, when at least one job has no `cache-mode` of its own |
| Workflow-level value that every job overrides | No (it grants nothing) |
| `cache-mode: read` / `none`, or no `cache-mode` | No |

`cache-mode: read` or `none` does not silence the write-capable cache step warning; switch the step to `actions/cache/restore` as well.

```yaml
on: pull_request_target
jobs:
  build:
    runs-on: ubuntu-24.04
    cache-mode: write                # WARNING: cache write access on low-trust trigger
    steps:
      - run: make build
```

**Example trigger:**

```yaml
on: pull_request_target
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/cache@v6       # WARNING: write-capable cache on low-trust trigger
        with:
          path: ~/.npm
          key: npm-${{ runner.os }}
```

**Not reported (`pull_request`):**

```yaml
on: pull_request
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/cache@v6
        with:
          path: ~/.npm
          key: npm-${{ runner.os }}
```

**Remediation:**

- On low-trust triggers, use `actions/cache/restore` (restore-only) or split workflows so trusted triggers (`push`, `schedule`, `workflow_dispatch`, etc.) perform cache saves.
- Keep cache saves on trusted triggers that update the default-branch cache scope.
- Remove a write-capable `cache-mode` from low-trust workflows, or set `cache-mode: read` / `none` to state the restriction explicitly.

```yaml
# Trusted trigger: save caches
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/cache@v6
        with:
          path: ~/.npm
          key: npm-${{ runner.os }}
```

```yaml
# Low-trust trigger: restore only
on: pull_request_target
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/cache/restore@v4
        with:
          path: ~/.npm
          key: npm-${{ runner.os }}
```

**When fixing:**

- Prefer strict trust-boundary separation: trusted runs write, low-trust runs restore-only.
- Workflow-level `on:` with both trusted and low-trust triggers still reports write-capable cache steps (the low-trust event may run the same job).
- Confirm cache hit-rate after segmentation.

**Configuration:**

- `untrusted-triggers`: Add trigger events treated as low-trust by this rule (additive to built-in defaults).
- See: [configuration.md#cache-poisoning-triggeruntrusted-triggers](configuration.md#cache-poisoning-triggeruntrusted-triggers)

---

### `self-hosted-runner-trigger`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when self-hosted runners are used in workflows with untrusted triggers. Compromised host isolation can expose long-lived credentials and filesystem state.

**Why:** Self-hosted runners are persistent infrastructure, so untrusted workload execution increases lateral-movement and credential-exfiltration risk.

**Example trigger:**

```yaml
on: pull_request
jobs:
  build:
    runs-on: self-hosted              # WARNING: self-hosted on untrusted trigger
    steps:
      - run: echo ok
```

**Remediation:** Prevent untrusted code from running on persistent infrastructure. Common approaches:

- Route untrusted trigger paths to ephemeral GitHub-hosted runners
- Restrict triggers so forks cannot reach self-hosted runners (`push` only, or `pull_request` with branch filter for internal repos)
- Use ephemeral/just-in-time self-hosted runners that are destroyed after each job
- Gate self-hosted jobs with environment protection rules

```yaml
# Approach A: switch to GitHub-hosted runner for untrusted triggers
on: pull_request
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

```yaml
# Approach B: gate self-hosted with environment protection
on: pull_request_target
jobs:
  deploy:
    runs-on: self-hosted
    environment: production
    if: ${{ github.event.pull_request.head.repo.full_name == github.repository }}
    steps:
      - run: echo ok
```

**When fixing:**

- Moving to GitHub-hosted runners can change tooling/network assumptions; validate environment parity.
- `if` guards are defense-in-depth, not a substitute for strong runner isolation.
- For unavoidable self-hosted use, combine trigger restrictions with ephemeral runner lifecycle controls.

**Configuration:**

- `untrusted-triggers`: Add trigger events treated as untrusted by this rule (additive to built-in defaults).
- See: [configuration.md#self-hosted-runner-triggeruntrusted-triggers](configuration.md#self-hosted-runner-triggeruntrusted-triggers)

---

### `insecure-commands`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Detects unsafe command construction from untrusted inputs in `run` scripts.

**Why:** Insecure command channels and untrusted command construction can reopen deprecated command-injection vectors.

**Example trigger:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    env:
      ACTIONS_ALLOW_UNSECURE_COMMANDS: true  # ERROR: insecure commands enabled
    steps:
      - run: echo "insecure commands are enabled"
```

**Remediation:** Remove `ACTIONS_ALLOW_UNSECURE_COMMANDS` and migrate to environment files:

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo "/usr/local/custom-bin" >> "$GITHUB_PATH"
```

**When fixing:**

- Remove `ACTIONS_ALLOW_UNSECURE_COMMANDS` at all scopes (workflow/job/step) to prevent inherited bypasses.
- Migrate scripts to environment-file APIs (`$GITHUB_OUTPUT`, `$GITHUB_ENV`, `$GITHUB_PATH`).
- Re-test custom/composite actions that may still assume legacy command behavior.

---

## Permissions & Secrets

---

### `deny-write-all`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✓ |

Errors when workflow or job permissions are set to `write-all`.

**Why:** `write-all` grants broad write access and maximizes impact if `GITHUB_TOKEN` or derived credentials are abused.

**Example trigger:**

```yaml
on: push
permissions: write-all             # ERROR: write-all is forbidden
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ng
```

**Remediation:** Replace `write-all` with an explicit minimal scope map:

```yaml
on: push
permissions:
  contents: read
  packages: write
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

**When fixing:**

- Auto-fix replaces `write-all` with `permissions: {}` as a safe baseline.
- Expect follow-up failures until required scopes are re-added explicitly.
- Reintroduce scopes incrementally per failing action/job.

---

### `deny-read-all`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✓ |

Errors when workflow or job permissions are set to `read-all`. Explicit least-privilege scope declarations must be used.

**Why:** Even read-only global scopes can expose excessive repository metadata and content beyond job requirements.

**Example trigger:**

```yaml
on: push
permissions: read-all               # ERROR: read-all is too broad
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ng
```

**Remediation:** Replace `read-all` with an explicit scope map:

```yaml
on: push
permissions:
  contents: read
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

**When fixing:**

- Replace scalar defaults with explicit minimal scopes and verify each job.
- Jobs relying on implicit reads (for example checkout/package metadata) may fail until scopes are restored.

---

### `job-permissions-required`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✓ |

Warns when a job omits an explicit `permissions:` declaration. Without explicit permissions the job inherits potentially broad defaults.

This applies to **reusable-workflow call jobs (job-level `uses:`) as well**: the caller-side `permissions:` caps the token the called workflow receives, so callers should declare scopes matched to the callee instead of passing the inherited defaults through.

When auto-fix is enabled, the fix infers minimum required permission scopes from known popular actions used in the job's steps (e.g. `actions/checkout` requires `contents: read`). If multiple actions require the same scope, the highest access level wins (write > read). A job-level `permissions:` replaces the workflow-level one, so the fix also copies every scope of the workflow-level `permissions:` into the job; when both name a scope, the higher access wins. When nothing is found from either source, the fix inserts `permissions: {}`.

**Why:** Implicit permission inheritance hides effective access and makes least-privilege review harder.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    # WARNING: no permissions declared
    steps:
      - run: echo ng
```

**Remediation:** Add an explicit `permissions:` map to every job:

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    permissions:
      contents: read
    steps:
      - uses: actions/checkout@v6
```

If the job uses only actions without known permission requirements, `permissions: {}` is inserted as the first key of the job:

```yaml
on: push
jobs:
  build:
    permissions: {}
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

**When fixing:**

- Inferred scopes are catalog-based; custom/unknown actions still need manual permission tuning.
- An action adds only the scopes it needs with its default inputs, for example `pages: write` and `id-token: write` for `actions/deploy-pages`, and `attestations: write` and `id-token: write` for `actions/attest` and `actions/attest-build-provenance`. A scope that only some inputs need is not added: `actions/attest` needs `artifact-metadata: write` to create a storage record, which it does with `push-to-registry: true` unless `create-storage-record` is `false`.
- Cloud login actions that can use OIDC, such as `aws-actions/configure-aws-credentials`, `azure/login`, and `google-github-actions/auth`, add no scope. They also accept access keys or a credentials file, which need no `id-token`. If the job logs in with OIDC, add `id-token: write` yourself.
- `permissions: {}` is intentionally strict and may break jobs until scopes are added.
- Workflow-level scopes are carried down to the job, so a scope such as `id-token: write` is not lost.
- No fix is offered when the workflow-level `permissions:` is `read-all` or `write-all` (fix those with [`deny-read-all`](#deny-read-all) / [`deny-write-all`](#deny-write-all) first), or holds a scope or access that GitHub does not accept.
- Validate reusable workflow calls against callee token expectations after adding explicit permissions.

---

### `credentials`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when custom or private registry images are used in `job.container` or `job.services.*` without a `credentials` block.

**Why:** Private image pulls without explicit credential handling either fail at runtime or encourage unsafe hardcoded secrets.

**Example trigger:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    container:
      image: registry.example.com/team/app:1.0.0  # ERROR: no credentials
    services:
      db:
        image: private.example.org/team/db:15     # ERROR: no credentials
    steps:
      - run: echo ng
```

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    container:
      image: example.com/owner/image
      credentials:
        username: user
        password: pass             # ERROR: hardcoded password
    steps:
      - run: echo ng
```

**Remediation:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    container:
      image: registry.example.com/team/app:1.0.0
      credentials:
        username: ${{ secrets.REG_USER }}
        password: ${{ secrets.REG_PASS }}
    steps:
      - run: echo ok
```

**Configuration:**

- `public-registries`: Add registry hosts treated as public / credential-optional (additive to built-in defaults).
- See: [configuration.md#credentialspublic-registries](configuration.md#credentialspublic-registries)

---

### `checkout-persist-credentials`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Warns when `actions/checkout` is used without `persist-credentials: false`.

Legacy `actions/checkout` versions persist credentials in `.git/config`; `actions/checkout@v6+` stores them in a separate file under `$RUNNER_TEMP`. Either way, leaving credentials persisted broadens later-step and artifact exposure.

**Why:** Persisted credentials can be consumed by later commands or leaked via unsafe artifact paths, expanding credential exposure.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@de0fac2e4500dabe0009e67214ff5f5447ce83dd # v6.0.2; WARNING: should set persist-credentials to false
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@de0fac2e4500dabe0009e67214ff5f5447ce83dd # v6.0.2
        with:
          persist-credentials: false
```

**When fixing:**

- Review later authenticated git commands; for example, `git push` may require explicit auth setup such as `git remote set-url origin <url>` or `gh auth setup-git`.
- Auto-fix inserts/replaces deterministic scalar values only; expression-valued cases are manual.
- Review `artipacked` findings together when artifact upload paths are broad.

---

### `checkout-unsafe-pr`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Warns when `actions/checkout` sets `allow-unsafe-pr-checkout` to `true` or to an expression in workflows or composite action metadata.

`allow-unsafe-pr-checkout` is required to check out fork pull request code from workflows triggered by `pull_request_target` or `workflow_run`. These triggers run in the base repository context, with its `GITHUB_TOKEN`, secrets, default-branch cache scope, and runner access, so fetching and executing fork code there commonly leads to pwn request vulnerabilities. The default value is safe (`false`), so missing inputs, literal `false`, and other static non-`true` values are not reported.

**Why:** A `true` value is an explicit opt-in after reviewing those risks. Seiton reports it for every `actions/checkout` ref, regardless of the current workflow trigger, because the setting itself is the risk signal and workflows or composite actions are often reused, copied, or later retargeted to dangerous triggers.

**Example trigger:**

```yaml
on: pull_request_target
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@v7
        with:
          allow-unsafe-pr-checkout: true  # WARNING: unsafe PR checkout enabled
```

**Remediation:**

```yaml
on: pull_request_target
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@v7
        with:
          allow-unsafe-pr-checkout: false
```

**When fixing:**

- Auto-fix replaces deterministic literal `true` values with `false`, preserving quote style where possible.
- Expression-valued cases are diagnostic-only because Seiton cannot prove the runtime value.
- If the unsafe checkout is intentional, use inline suppression or config exclusions at the nearest supported scope and document the reason.

---

### `workflow-secrets`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Errors when workflow-level `env` assigns `secrets.*` or `github.token` values in multi-job workflows. Secrets scoped this broadly are available to all jobs, including those that do not need them.

**Why:** Workflow-level secret assignment fans out sensitive values to unrelated jobs, violating least-privilege boundaries.

**Example trigger:**

```yaml
on: push
env:
  GITHUB_TOKEN: ${{ github.token }}         # ERROR: exposed to all jobs
  DATADOG_API_KEY: ${{ secrets.DATADOG_API_KEY }}
jobs:
  test:
    runs-on: ubuntu-24.04
    steps:
      - run: npm test              # does not need secrets
  deploy:
    runs-on: ubuntu-24.04
    steps:
      - run: ./deploy.sh           # needs GITHUB_TOKEN
```

**Remediation:** Move secret assignments to the minimal job or step scope:

```yaml
on: push
jobs:
  test:
    runs-on: ubuntu-24.04
    steps:
      - run: npm test
  deploy:
    runs-on: ubuntu-24.04
    steps:
      - env:
          GITHUB_TOKEN: ${{ github.token }}
        run: ./deploy.sh
```

**When fixing:**

- Moving secrets to narrower scopes can break jobs that implicitly depended on broad workflow `env`.
- Prefer step-local `env` for one-command usage; use job-level only when multiple steps truly need the same secret.
- Re-validate fork/PR behavior after scope changes because secret availability may differ by event.

---

### `job-secrets`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Errors when job-level `env` assigns `secrets.*` or `github.token` values in jobs with multiple steps.

**Why:** Job-level secret scoping exposes sensitive values to every step, even when only one step needs them.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    env:
      GITHUB_TOKEN: ${{ github.token }}     # ERROR: exposed to all steps
    steps:
      - run: npm test               # does not need token
      - run: ./publish.sh           # needs token
```

**Remediation:** Move secret assignments to the specific step that requires them:

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - run: npm test
      - env:
          GITHUB_TOKEN: ${{ github.token }}
        run: ./publish.sh
```

**When fixing:**

- Narrowing to step-level `env` requires checking all later steps that previously read the same variable.
- Keep secret-bearing steps minimal and avoid passing secret values via intermediate files/artifacts.
- Re-run publish/deploy paths to confirm required credentials are still present where needed.

---

### `unredacted-secrets`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when secret-derived environment variables appear to be printed via output commands (`echo`, `printf`, `Write-Host`, `Write-Output`). GitHub masking is not guaranteed for transformed or derived secret values.

**Why:** Printed secret derivatives can bypass masking heuristics and persist in logs, summaries, and external log sinks.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    env:
      TOKEN: ${{ secrets.GITHUB_TOKEN }}
    steps:
      - run: echo "${TOKEN}"     # WARNING: secret-derived variable printed
```

**Remediation:** Avoid printing secret values. If debugging is needed, use `::add-mask`:

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - env:
          TOKEN: ${{ secrets.GITHUB_TOKEN }}
        run: |
          echo "::add-mask::${TOKEN}"
          # use $TOKEN in commands without printing it
```

**When fixing:**

- Mask before any potential output; masking after printing is ineffective.
- Avoid printing transformed/partial secret values, not only raw secret strings.
- If debugging is required, log presence/length/state flags instead of values.

**Configuration:**

- `output-commands`: Add commands watched as output sinks for secret-printing detection (additive to built-in defaults).
- See: [configuration.md#unredacted-secretsoutput-commands](configuration.md#unredacted-secretsoutput-commands)

---

### `secrets-outside-env`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when `secrets.*` appears in `if` conditions, `uses:` references, or reusable-call input values instead of a controlled `env:` handoff.

**Why:** Using secrets outside controlled `env` handoff broadens exposure surfaces and makes secret flow harder to audit.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - if: ${{ secrets.GITHUB_TOKEN != '' }}   # ERROR: secrets in step.if
        run: echo ng
```

**Remediation:** Move secret access to explicit `env:` mapping at the minimal scope needed:

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - env:
          TOKEN: ${{ secrets.GITHUB_TOKEN }}
        run: |
          if [ -n "$TOKEN" ]; then echo ok; fi
```

**When fixing:**

- Move secret access to the narrowest scope that still satisfies runtime needs.
- Re-check condition semantics after migration because expression-time and shell-time evaluation differ.
- Avoid passing secrets through `uses:` inputs unless the called action contract explicitly requires it.

---

### `overprovisioned-secrets`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when secrets are mapped at a broader scope (workflow or job) than is required. Enforces least-privilege secret handoff boundaries.

**Why:** Over-broad secret mappings increase blast radius and accidental disclosure probability across unrelated steps/jobs.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - env:
          TOKEN: ${{ secrets.GITHUB_TOKEN }}
          API_KEY: ${{ secrets.API_KEY }}
          SECRET_KEY: ${{ secrets.SECRET_KEY }}
          PRIVATE_KEY: ${{ secrets.PRIVATE_KEY }}
          APP_ID: ${{ secrets.APP_ID }}
          DEPLOY_KEY: ${{ secrets.DEPLOY_KEY }}  # ERROR: more than 5 secrets
        run: echo ng
```

**Remediation:** Restrict secret mapping to the minimum required:

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - env:
          TOKEN: ${{ secrets.GITHUB_TOKEN }}
        run: echo "Step 1 only needs TOKEN"
      - env:
          API_KEY: ${{ secrets.API_KEY }}
        run: echo "Step 2 only needs API_KEY"
```

**When fixing:**

- Split mappings by step responsibility so each step receives only required secrets.
- Watch for hidden coupling where multiple scripts assumed a single shared secret namespace.
- Verify no secrets are re-exported into broader scopes (`job.env`, artifacts, cache keys).

---

### `deny-inherit-secrets`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Errors when a reusable workflow call job uses `secrets: inherit`. Full secret inheritance propagates all secrets across workflow boundaries without explicit declaration.

**Why:** `secrets: inherit` bypasses explicit contract boundaries and can leak unnecessary secrets into called workflows.

**Example trigger:**

```yaml
on: push
jobs:
  reuse:
    uses: owner/repo/.github/workflows/reuse.yml@a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0 # v1
    secrets: inherit          # ERROR: full secret inheritance is forbidden
```

**Remediation:** Map only the required secrets explicitly:

```yaml
on: push
jobs:
  reuse:
    uses: owner/repo/.github/workflows/reuse.yml@a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0 # v1
    secrets:
      token: ${{ secrets.GITHUB_TOKEN }}
```

**When fixing:**

- Enumerate only required secret keys based on the callee workflow contract.
- After replacing `inherit`, test all called workflow paths to catch missing secret mappings early.
- Keep secret key names explicit and stable to make cross-workflow review auditable.

---

### `deprecated-permissions`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when `permissions:` declares a scope GitHub has retired. Retired scopes are still accepted by GitHub Actions, so `permissions` keeps validating their values; this rule reports them separately so they can be removed.

Retired scopes:

| Scope | Reason |
|---|---|
| `models` | [GitHub Models is retired](https://github.blog/changelog/2026-07-30-github-models-is-now-retired/) |
| `repository-projects` | The scope covers only Projects (classic), which is [retired on GitHub.com](https://github.blog/changelog/2024-05-23-sunset-notice-projects-classic/) |

**Why:** A retired scope grants nothing. Leaving it in place misrepresents the job's actual token permissions during review and hides the fact that the underlying feature is gone.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    permissions:
      contents: read
      models: read            # WARNING: permission scope "models" was deprecated
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

**Remediation:** Drop the retired scope:

```yaml
on: push
jobs:
  build:
    permissions:
      contents: read
    runs-on: ubuntu-24.04
    steps:
      - run: echo ok
```

**When fixing:**

- Removing the last remaining scope leaves an empty `permissions:` mapping, which is invalid. Delete the whole `permissions:` block or keep at least one active scope.
- The retired scope list is generated from `data/sources/permissions/github/permissions.json`; a scope only becomes deprecated after GitHub retires it, not when it merely disappears from the docs table. Retired scopes stay valid for [`permissions`](#permissions) because GitHub Actions still accepts them.

---

## Supply Chain

---

### `unpinned-uses`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ (✓ with `--enable-pin-network`) |

Warns when `uses:` references are not pinned to a full 40-character commit SHA. Mutable refs (`@v4`, `@main`) can be silently updated by the action maintainer.

On GitHub.com, valid self-repository references beginning with `$/` are bound by GitHub to the running workflow or action commit, so they do not require an `@ref` and are not reported as unpinned. They are unavailable on GitHub Enterprise Server. Repository-escaping or link-traversing local paths are diagnosed as invalid. An `@ref` suffix on a local action step is reported at the suffix:

- `$/`: an error. GitHub runs `$/` at the running commit and does not accept a suffix. Remove it.
- `./` and `../`: a warning. GitHub reads the whole value, suffix included, as a path in the runner workspace, and an earlier step can check out other files there. Remove the suffix only if no directory has that name. To run an action at another ref, check out that ref and point `./` at the checkout.

[`reusable-workflow`](#reusable-workflow) reports the suffix on a local reusable workflow call.

A workflow step that the [workflow dependency lockfile](https://docs.github.com/en/actions/concepts/security/workflow-dependency-lockfiles) (`.github/workflows/actions.lock`) covers is not reported: GitHub runs the commit that the lockfile records.

**Why:** Mutable refs weaken supply-chain integrity because the referenced code can change without any workflow diff.

**Example trigger:**

```yaml
- uses: actions/checkout@v6       # WARNING: not SHA-pinned
- uses: actions/checkout@main     # WARNING: not SHA-pinned
```

**Remediation:**

- **Approach A:** Pin to the commit SHA and retain the version as a comment. `seiton --fix --enable-pin-network` resolves and applies SHA pins.
- **Approach B:** Keep readable refs in workflows and lock them. The lockfile also covers the actions that your actions use. Seiton does not write the lockfile. Generate it with the GitHub CLI extension.

```yaml
# Approach A: SHA pin
- uses: actions/checkout@de0fac2e4500dabe0009e67214ff5f5447ce83dd # v6.0.2
```

```shell
# Approach B: lockfile
gh extension install github/gh-actions-lock
gh actions-lock                            # all workflows
gh actions-lock .github/workflows/ci.yml   # one workflow
```

**When fixing:**

- Network remediation requires connectivity/API quota and is more reliable with `GITHUB_TOKEN` set. Verify that resolved SHAs match the intended release line and policy before merge.
- When the same unpinned action appears in multiple steps or jobs, `--fix --enable-pin-network` pins each occurrence independently.
- A `uses:` whose owner or repository has characters that GitHub does not allow in those names, such as `owner.name/repo` or `\`, cannot be pinned. The diagnostic has no pin hint, and the `help:` line says why.
- The version comment is left out where it would break the YAML or become part of the value, such as in `{uses: actions/checkout@v6}` on one line or in a block scalar (`uses: >-`).
- When [`escaped-uses`](#escaped-uses) reports a quoted `uses:`, rewrite it before using a lockfile or pin fix. Seiton skips lockfile coverage and pin fix suggestions for that spelling.
- If fix edits from different rules overlap, Seiton applies non-conflicting fixes first and retries remaining fixes on the updated file. If a fix still cannot be applied, the command reports conflicting `rule-id` values and stops on that file.
- `gh actions-lock` can also rewrite `uses:` refs, for example `v4` to a full version tag. Review its changes to workflow files.
- Keep exceptions explicit via `ignore-actions` so mutable-ref usage remains auditable.

**Notes:**

| File | Step that is not SHA-pinned | `--fix --enable-pin-network` |
|---|---|---|
| Workflow in the lockfile, step has an entry | Not reported | — |
| Workflow in the lockfile, step has no entry | Reported. GitHub fails the run until you run `gh actions-lock <path>` for the workflow. A ref such as `refs/heads/main` or `main~1` cannot be locked, so change it to a short tag or branch name first | Does not pin |
| `action.yml`, the lockfile records the ref | Reported. Pin it together with the lockfile (see below) | Does not pin |
| Lockfile invalid | Reported with the reason. Run `gh actions-lock --verify`, or restore the file that `gh actions-lock` wrote | Does not pin |
| Lockfile version v0.0.1 | Reported. Run `gh actions-lock <path>` to upgrade the lockfile | Does not pin |
| Lockfile of a newer version | Reported. Update Seiton | Does not pin |
| Other workflow or `action.yml`, or no lockfile | Reported | Pins |

- Seiton does not pin a ref that the lockfile records, because the SHA would need a lockfile entry of its own.
- The lockfile does not cover reusable workflow calls (`jobs.<job_id>.uses`) or container images. Pin those by SHA or digest.
- A workflow in the lockfile that calls an `action.yml` of the same repository needs a lockfile entry for each ref in it. A workflow that is in no lockfile runs the ref as written, so it is reported. To pin it, call the action as `$/` in the workflows of the lockfile, pin the ref, and run `gh actions-lock <path>` for those workflows in the same change. `gh actions-lock` does not lock actions that a workflow calls as `./`.
- The lockfile is ignored for stdin input, and when `network.github.ghes-api-url` is set, because GitHub Enterprise Server does not support lockfiles.
- In the [Playground](usage.md#config-and-lockfile-tabs), paste the lockfile into the Lockfile tab.

**Configuration:**

- `ignore-actions`: Define action patterns excluded from SHA-pinning checks (`owner` required, `refs` optional).
- See: [configuration.md#unpinned-usesignore-actions](configuration.md#unpinned-usesignore-actions)

---

### `escaped-uses`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Reports a quoted step or job `uses:` when its decoded YAML value differs from the source slice, for example because of an escape or folded line break. The message previews the decoded YAML value. The parser can use a slice of the source that already equals the decoded value, in which case this rule does not report it.

**Why:** A `uses:` never needs an escape. An escape hides the reference that GitHub runs: `"\x65vil-org/a@v1"` runs `evil-org/a@v1`. Reviewers, `grep`, and the other Seiton rules read the text as written. For example, [`forbidden-uses`](#forbidden-uses) with `deny: evil-org/*` does not match `\x65vil-org/a`, and [`unpinned-uses`](#unpinned-uses) does not see `"actions/cache@v\x34"` as `v4`.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: "actions/c\x61che@v6"   # ERROR: GitHub reads it as 'actions/cache@v6'
  reuse:
    uses: "o/r/.github/workflows/a.yml@v\x31"   # ERROR: GitHub reads it as 'o/r/.github/workflows/a.yml@v1'
```

**Remediation:** Confirm the decoded reference, then write it without escapes or line breaks. If the preview is marked `(truncated)`, check the rest of the value in the workflow.

```yaml
      - uses: actions/cache@v6
```

**When fixing:**

- The preview escapes control and formatting characters, line and paragraph separators, literal backslashes, and apostrophes.
- Single quotes count too: `'a''b'` is the value `a'b`. A backslash in a plain or single-quoted scalar is not an escape, so `'actions/cache@v\x34'` is not reported.

---

### `unpinned-image`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ (✓ with `--enable-image-network`) |

Warns when container image references in `docker://`, `job.container.image`, or `job.services.*.image` are not pinned by digest.

**Why:** Tag-based image refs are mutable and can resolve to different image contents over time, reducing reproducibility.

**Example trigger:**

```yaml
container:
  image: ubuntu:22.04    # WARNING: not digest-pinned
```

**Remediation:**

```yaml
container:
  image: ubuntu@sha256:a6d2f...
```

**When fixing:**

- Network digest resolution may fail under registry rate limits or missing private-registry credentials.
- Re-test jobs after pinning because digest changes can alter packages and runtime behavior.
- Maintain a periodic digest refresh process to avoid stale pins.
- Tagless refs (for example `image: redis`) are treated as the `latest` tag. By default, `fix.images.exclude-tags` includes `latest`, so `--fix --enable-image-network` does not pin them. Use an explicit tag (for example `redis:7`) or set `fix.images.exclude-tags: []` in config.
- When pinning is skipped by config, the diagnostic `help:` line explains why (for example `pinning skipped: tag 'latest' matches fix.images.exclude-tags`).

---

### `unpinned-tools`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when known tool-setup actions rely on an unpinned tool version. The list of known actions comes from `data/sources/unpinned-tools/targets.json` and currently covers `aquasecurity/setup-trivy` in both workflow steps and composite action steps. To add a new action, add it to `targets.json`, then run `dotnet run --project src/Seiton.Update -- fetch-unpinned-tools` and `dotnet run --project src/Seiton.Update -- sync-unpinned-tools`. Do not edit `data/sources/unpinned-tools/github/unpinned_tools.json`: the fetch step writes it again.

**Why:** Floating tool versions make scan/build outputs non-reproducible and can introduce unexpected behavior changes.

**Example trigger:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: aquasecurity/setup-trivy@v0.2.0
```

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: aquasecurity/setup-trivy@v0.2.0
        with:
          version: latest
```

**Remediation:** Pin `with.version` to a concrete tool version:

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: aquasecurity/setup-trivy@v0.2.0
        with:
          version: v0.51.2
```

Dynamic values such as `version: ${{ inputs.trivy-version }}` are also warned because they may resolve to an unpinned latest channel.

---

### `archived-uses`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when `uses:` references point to GitHub-archived repositories. Archived repositories are read-only and no longer receive security fixes.

The rule checks a built-in list without network access, so it reports only these repositories. Owner and repository names are compared case-insensitively.

- `actions-rs/toolchain`, `actions-rs/cargo`, `actions-rs/audit-check`, `actions-rs/clippy-check`
- `actions/create-release`, `actions/upload-release-asset`, `actions/setup-ruby`, `actions/setup-elixir`, `actions/setup-haskell`

The list adds only archived repositories in the GitHub-owned `actions` organization that have an `action.yml` at the root. The `actions-rs` entries were in the list before this criterion and stay. The rule does not report other archived repositories. To block one, add it to [`forbidden-uses`](#forbidden-uses) `deny`.

**Why:** Archived dependencies are effectively unmaintained and accumulate unpatched vulnerabilities.

**Example trigger:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions-rs/toolchain@v1   # WARNING: repository is archived
```

**Remediation:** Replace with an actively maintained alternative:

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: dtolnay/rust-toolchain@stable
```

---

### `ref-version-mismatch`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when a version annotation or comment does not match the resolved commit's lineage. Prevents misleading provenance narratives.

**Why:** Version/lineage mismatches undermine auditability and can mislead incident response and supply-chain review.

**Example trigger:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: owner/action-v1@v2.0.0   # ERROR: path hint 'v1' mismatches ref 'v2'
```

**Remediation:** Align the version annotation with the actual pinned SHA:

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: owner/action-v2@v2.1.0
```

---

### `forbidden-uses`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when a `uses:` reference matches a `deny` pattern and no `allow` pattern.

**Why:** A deny policy is a primary control against risky or unapproved third-party actions.

**Example trigger:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: bad-org/unsafe-action@v1   # WARNING: matches the default deny pattern bad-org/*
```

**Remediation:** Replace the action with one that matches no `deny` pattern:

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: approved-org/safe-action@v1
```

To keep one action of a denied owner, add it to `allow`:

```yaml
rules:
  forbidden-uses:
    deny:
      - "deprecated-org/*"
    allow:
      - "deprecated-org/still-supported-action"
```

**Configuration:**

- `deny`: wildcard patterns for the references to report. A pattern matches the `owner/repo` of a reference, without a sub-path or `@ref`. A non-empty `deny` replaces the default `bad-org/*`. It does not add to it.
- `allow`: exceptions to `deny`. It is not an allow-list: a reference that matches no `deny` pattern is not reported.
- See: [configuration.md#forbidden-usesdeny--allow](configuration.md#forbidden-usesdeny--allow)

---

### `github-app-token-inputs`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Errors when `actions/create-github-app-token` is invoked without permission-limiting inputs, or when `owner`-scoped token issuance omits `repositories` to constrain the installation scope.

**Why:** Over-broad app token issuance can grant unintended cross-repository write capabilities.

**Example trigger:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      # ERROR: missing permission constraints
      - uses: actions/create-github-app-token@v3
```

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      # ERROR: owner set without repositories constraint
      - uses: actions/create-github-app-token@v3
        with:
          owner: ${{ github.repository_owner }}
          permission-issues: write
```

**Remediation:**

```yaml
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/create-github-app-token@v3
        with:
          client-id: ${{ vars.APP_CLIENT_ID }}
          private-key: ${{ secrets.APP_PRIVATE_KEY }}
          repositories: repo-a,repo-b
          permission-contents: read
```

---

### `job-timeout-minutes-required`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | △ |

Errors when executable jobs omit `timeout-minutes`. Prevents runaway jobs from consuming unlimited runner time.

**Why:** Missing timeouts allow hung jobs to consume runner capacity indefinitely and delay other pipelines.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    # ERROR: missing timeout-minutes
    steps:
      - run: echo ng
```

**Remediation:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    timeout-minutes: 15
    steps:
      - run: echo ok
```

**When fixing:**

- Auto-fix is attached only when `fix.defaults.job-timeout-minutes` is configured.
- Choose timeout values per workload type; one global value may be too strict or too loose.
- Monitor new timeouts to tune false cancellations.

Auto-fix is available when `fix.defaults.job-timeout-minutes` is set in [configuration](configuration.md).
When this default is not configured, diagnostics include a help hint showing the exact config key to add.

---

### `use-trusted-publishing`

| Default | Network | Auto-fix |
|---|---|---|
| ✓ | — | ✗ |

Warns when a publishing or release workflow uses long-lived credentials instead of a trusted OIDC/provenance-based publishing flow.

**Why:** Long-lived publish credentials expand breach impact; trusted publishing reduces secret lifetime and provenance ambiguity.

**Example trigger:**

```yaml
on: push
jobs:
  publish:
    runs-on: ubuntu-24.04
    steps:
      - run: npm publish             # WARNING: no id-token permission
```

```yaml
on: push
jobs:
  publish:
    runs-on: ubuntu-24.04
    steps:
      - run: twine upload dist/*     # WARNING: use trusted publishing
```

**Remediation:** Adopt trusted publishing with OIDC:

```yaml
on: push
jobs:
  publish:
    permissions:
      id-token: write
    runs-on: ubuntu-24.04
    steps:
      - run: npm publish
```

---

## Online (opt-in)

These rules call the GitHub API. Enable them manually:

```yaml
# seiton.yaml
rules:
  impostor-commit:
    enabled: true
  stale-action-refs:
    enabled: true
```

When the config enables `impostor-commit`, `ref-confusion`, or `stale-action-refs`, `seiton check` and `seiton --fix` look up each remote `uses:` reference through the GitHub API before they lint. `known-vulnerable-actions` alone sends no request.

- **Token.** Set `SEITON_GITHUB_TOKEN` or `GITHUB_TOKEN`. Without a token, GitHub allows 60 API requests per hour, and one reference can take several.
- **Failures.** With `network.on-error: skip` (default), a reference whose lookup fails is not checked, and Seiton prints a warning with the count. With `fail`, the run stops with a fatal error at the first failure. `network.timeout-seconds` limits each request.
- **Names.** A reference whose owner or repository has characters that GitHub does not allow in those names, such as `\` or a `..` repository, is not looked up.
- **Suppression.** Online diagnostics follow severity overrides, inline suppression, and exclusions like other rules. `fix.pinning.ignore-actions` also excludes references from the lookup. It matches the ref as written, so a step locked to a commit is still checked when the same commit written as a SHA in another step is ignored.
- **Lockfile.** For a step that `.github/workflows/actions.lock` covers in an onboarded workflow, GitHub runs the locked commit, not the ref as written. `impostor-commit` and `stale-action-refs` check that locked commit, and the message names the lockfile. `ref-confusion` still checks the ref as written, because the ref decides which commit the next lock records. A SHA-256 locked commit is not checked.

---

### `known-vulnerable-actions`

| Default | Network | Auto-fix |
|---|---|---|
| ✗ | online | ✗ |

Errors when `uses:` references resolve to action versions listed in known vulnerability advisory data.

> **Not active yet.** Seiton has no advisory source, so this rule reports nothing even when it is enabled, and enabling it alone sends no request.

**Why:** Known-vulnerable action versions represent documented exploit paths and should be removed from the pipeline trust chain.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/example@v1   # ERROR: known vulnerable version
```

**Remediation:** Upgrade to the fixed release line or pin to a non-vulnerable commit.

---

### `impostor-commit`

| Default | Network | Auto-fix |
|---|---|---|
| ✗ | online | ✗ |

Errors when the commit that a `uses:` runs is missing from the referenced repository, or is in its object storage but in the history of no branch or tag. The commit is a SHA as written, or the locked commit of a step that the lockfile covers. Detects ghost or impostor commit supply-chain abuse.

GitHub serves a commit that a fork pushed under the name of the parent repository. Seiton asks, cheapest first:

1. Is the commit the commit of a tag, or the head of a branch?
2. GitHub's web lookup of the branches and tags that contain the commit (github.com only, sent without a token).
3. Does the default branch contain the commit?

Only the web lookup can show that no branch or tag contains the commit. When no step decides, for example for a private or GitHub Enterprise Server repository, the rule reports nothing.

**Why:** Unreachable SHAs can indicate impostor commit attacks that bypass normal tag/branch trust assumptions.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@abc1234567890abc1234567890abc1234567890a
        # ERROR: commit is not reachable in the repository
```

**Remediation:** Replace with a verified commit from the trusted tag/release mapping.

---

### `ref-confusion`

| Default | Network | Auto-fix |
|---|---|---|
| ✗ | online | ✗ |

Errors when a symbolic ref (tag or branch name) in `uses:` is ambiguous — the same name exists in both refs/tags and refs/heads.

**Why:** Ambiguous refs create non-deterministic resolution and weaken provenance guarantees for reviewed workflows.

**Example trigger:**

```yaml
on: push
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - uses: owner/action@v2      # ERROR: ambiguous ref (tag and branch both exist)
```

**Remediation:** Use a full SHA pin, or enforce ref-namespace disambiguation policy.

---

### `stale-action-refs`

| Default | Network | Auto-fix |
|---|---|---|
| ✗ | online | ✗ |

Warns when the commit that a `uses:` runs is not the commit of any current tag. The commit is a SHA as written, or the locked commit of a step that the lockfile covers, so a locked branch ref such as `@main` is reported. Seiton reads at most 1,000 tags of a repository; when it has more, a commit that is not among them is not reported, unless no branch or tag contains it. When `impostor-commit` is enabled, a commit that it reports is not reported again. When it is disabled, this rule also reports a commit that the repository does not have or that no branch or tag contains.

**Why:** Stale pins miss upstream fixes and security patches, increasing long-term supply-chain exposure.

**Remediation:** Update the pinned SHA to the commit of a release tag. For a locked step, use a tag ref and lock it again.
