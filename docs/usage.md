# Usage

This page describes how to use `seiton` locally and in CI/CD. To try Seiton without installing, use the [Playground](#playground-browser) (browser lint + interactive Flow tab).

## Help

```shell
$ seiton --help
Usage: [command] [arguments...] [options...] [-h|--help] [--version]

Lint workflow files by default, or apply fixes when --fix is specified.

Arguments:
  [0] <string[]>    Workflow files or directories to lint. Auto-discovers .github/workflows/ if omitted.

Options:
  -c, --config <string?>       Path to config file. Auto-discovered from .github/seiton.yaml in the current directory if omitted. [Default: null]
  --stdin-filename <string>    Filename used when reading from stdin (-). [Default: @"<stdin>"]
  --ignore <string[]?>         Substring patterns for messages, or whole rule IDs (not syntax-check), to ignore (case-insensitive). Ignored diagnostics are not reported or fixed. [Default: null]
  --min-severity <string?>     Minimum severity to report: error | warning | info. [Default: null]
  --format <string?>           Output format: text | json | sarif | github-actions | flow-json | flow-mermaid (flow formats are check-only). Defaults to text outside GitHub Actions when SEITON_FORMAT is unset. [Default: null]
  --oneline                    Print each diagnostic on a single line.
  --color <ColorMode>          Color mode: auto | always | never. [Default: Auto]
  --no-color                   Disable color output (overrides --color).
  -v, --verbose                Print progress information to stderr. Use -vv for more detailed output.
  --skip-agentic-workflows     Skip Agentic Workflow files (with # gh-aw-metadata: header).
  --fix                        Enable fix mode on the root command.
  --dry-run                    Print unified diff without modifying files (requires --fix).
  --show-diff                  Print unified diff after applying fixes (requires --fix; --dry-run takes precedence).
  --check                      Exit non-zero if fixable diagnostics remain after filtering, without applying fixes (requires --fix).
  --enable-pin-network         Allow network requests to resolve action SHA pins (requires --fix).
  --enable-image-network       Allow network requests to resolve container image digests (requires --fix).
  --include-actions            When no FILES are provided, include .github/actions/ and a root action.yml or action.yaml in auto-discovery.

Commands:
  check              Lint workflow files.
  init               Generate a starter seiton config file. Typical flow: init, then validate-config, then lint with --verbose to confirm discovery.
  install            Install agent skill files and/or a CI workflow template into the workspace.
  rules              List all available lint rules and their effective status.
  validate-config    Validate the seiton config file. Run after init and before production linting.
  version            Show version and runtime information.
```

---

## Basic Usage
With no arguments, `seiton` discovers and lints all `*.yml` / `*.yaml` files under `.github/workflows/` relative to the current working directory:

```sh
seiton
```

To lint the actions under `.github/actions/` and a root `action.yml` / `action.yaml` as well, pass `--include-actions` explicitly:

```sh
seiton --include-actions
```

When `.github/actions/` or a root `action.yml` / `action.yaml` exists and you run `seiton` without file arguments and without `--include-actions`, seiton prints an early notice before discovery:

```text
notice: action metadata files are not included; re-run with --include-actions
```

Pass explicit file paths to lint specific files:

```sh
seiton .github/workflows/ci.yml .github/workflows/release.yml
```

Pass a directory to expand all `*.yml` / `*.yaml` files within it:

```sh
seiton .github/workflows/
```

Read from stdin with `-`. Use `--stdin-filename` to supply a filename for diagnostic messages:

```sh
cat .github/workflows/ci.yml | seiton --stdin-filename ci.yml -
```

---

## Commands

### seiton

Lint one or more GitHub Actions YAML files. This is the primary user-facing operation.

```sh
seiton [FILES...] [FLAGS]
```

Arguments after `--` are files, also when they start with `-`:

```sh
seiton -- -ci.yml
```

Identical to the default command in check mode. Provided for scripting clarity.

```sh
seiton check [FILES...] [FLAGS]
```

### seiton --fix

To apply auto-fixes, use the root command with `--fix`.

> **Docker:** `--fix` requires a writable mount (omit `:ro`). `--dry-run` and `--check` work with `:ro`.

```sh
seiton --fix [FILES...] [FLAGS]
```

`--fix` reports but does not fix a step or job that contains, is, or is inside a YAML anchor (`&name`) or alias (`*name`). A fix there could also change every other place that reads the anchor. Each step of such a job is checked on its own. A job ID is not renamed when the rename would also edit the `needs:` of such a job. If the workflow defines an anchor, `--fix` also skips the workflow-level `permissions:` and syntax errors such as a misspelled key. An anchor on the whole document (`--- &name`) does not count for any of this, but an alias of it does. Pin fixes that use the network still apply.

`--fix` also reports but does not fix when the fix would add lines to a step, job, `with:` or `env:` written in YAML flow style (`{ ... }` or `[ ... ]`). Flow style cannot hold those lines.

Use `--dry-run` to preview diffs without modifying files:

```sh
seiton --fix --dry-run
```

Recommended workflow: run `--fix --dry-run` first to review changes, then apply with `--fix`. To apply fixes and print the diff in one step (e.g. local development), use `--show-diff`:

```sh
seiton --fix --show-diff
```

When both `--dry-run` and `--show-diff` are given, `--dry-run` takes precedence (files are not modified).

Use `--check` to exit non-zero if any fixable diagnostic remains after filtering (for example, after `--min-severity`) without applying fixes:

```sh
seiton --fix --check
```

Use `--enable-pin-network` to allow network requests for resolving action SHA pins, and `--enable-image-network` for container image digest resolution. These are disabled by default to avoid unexpected network access.

```sh
seiton --fix --enable-pin-network --enable-image-network
```

`--fix` does not pin refs that `.github/workflows/actions.lock` manages. When the lockfile needs an entry, it suggests a `gh actions-lock` command, which can also rewrite `uses:` refs. Reusable workflow calls remain eligible for SHA pinning. See [rules.md#unpinned-uses](rules.md#unpinned-uses).

After fixes are applied, a summary is printed to stderr showing per-file fix counts and remaining issues:

```
Fixed 6 of 7 issues in 2 files (1 remaining)

| File        | Fixed | Remaining |
|-------------|------:|----------:|
| ci.yml      |     4 |         0 |
| release.yml |     2 |         1 |
1 error remains in 1 file
```

### seiton init

Generate a starter config file at `.github/seiton.yaml`:

```sh
seiton init
```

**Recommended setup flow** for a new repository:

```sh
seiton init                      # 1. create .github/seiton.yaml
seiton validate-config           # 2. validate YAML and rule IDs
seiton --verbose                 # 3. lint and confirm config on stderr
```

In a **nested clone** inside a monorepo, run `seiton` from the nested repo directory (or pass `--config`, `-c` / `SEITON_CONFIG` for a config outside cwd) — see [Configuration: Nested repositories](configuration.md#nested-repositories-and-monorepos).

`seiton` with no file arguments discovers workflows only under `<cwd>/.github/workflows/` (and actions under `<cwd>/.github/actions/` and in `<cwd>/action.yml` / `<cwd>/action.yaml` when `--include-actions` is set). Run from the repository root, or pass explicit paths (for example `seiton .github/workflows`).

Specify a custom output path:

```sh
seiton init --output seiton.yaml
```

Overwrite an existing config file:

```sh
seiton init --force
```

### seiton rules

List all available lint rules and their effective enabled/disabled status:

```sh
seiton rules
```

Use `--config` to see how a specific config file affects rule states:

```sh
seiton rules --config .github/seiton.yaml
```

Output as JSON for programmatic consumption:

```sh
seiton rules --format json
```

The `rules` command supports `text` and `json` only. Diagnostic and flow formats are rejected.

Example text output:

```
Rule                                     Enabled   Type     Severity   Fix   Document   Reason
---------------------------------------------------------------------------------------------------------
job-structure                            yes       local    error      no    both       default
template-injection                       yes       local    error      yes   both       default
unpinned-uses                            yes       local    mixed      yes   both       default
concurrency-limits                       no        local    warning    no    workflow   opt-in (not configured)
known-vulnerable-actions                 no        online   error      no    workflow   opt-in (not configured)
...redacted for brevity...

65 rules total (60 enabled, 5 disabled)

To enable an opt-in rule, add to .github/seiton.yaml:
  rules:
    <rule-id>:
      enabled: true

Online rules use the GitHub API. Set GITHUB_TOKEN (or SEITON_GITHUB_TOKEN) to avoid rate limits.
```

Columns:

- **Rule** — Rule ID (the identifier used in config files and inline directives).
- **Enabled** — Whether the rule is active (`yes`) or inactive (`no`).
- **Type** — `local` (offline) or `online` (requires network).
- **Severity** — Default diagnostic severity: `error`, `warning`, or `mixed` (rule emits multiple severities depending on the condition; `info` can also occur in some cases).
- **Fix** — Whether the rule supports auto-fix (`yes` or `no`).
- **Document** — Which file types the rule applies to: `workflow`, `action`, or `both`.
- **Reason** — Why the rule has its current state: `default`, `config (enabled)`, `config (disabled)`, or `opt-in (not configured)`.

### seiton validate-config

Validate the resolved config file. Useful in CI jobs that maintain `.github/seiton.yaml`:

```sh
seiton validate-config
```

Catches YAML/schema issues, unknown rule IDs, duplicate exclusions, and **unknown job IDs in job-scoped exclusions** (by scanning matching workflow files under `.github/workflows/`). Configuration errors are reported against the config file path — not mixed into workflow lint output.

Duplicate exclusion scopes emit a single `info` diagnostic on the config file (display rule id `syntax-check` when `RuleId` is null). The message lists each duplicate entry as `exclusions[N] (line L)` so you can jump to the YAML without searching.

Use `--verbose` to inspect config resolution and quick validation stats (parse time, enabled rules, exclusions, job-id cross-check):

```sh
seiton validate-config --verbose
```

### seiton version

Print the version, build metadata, and target platform:

```sh
seiton version
```

### seiton install

Install agent skill files for coding agents (Claude Code, GitHub Copilot, Cursor, etc.) into the workspace:

```sh
seiton install --skills
```

Install for a specific target platform:

```sh
# Claude Code (default)
seiton install --skills --target claude

# GitHub Copilot
seiton install --skills --target copilot

# Cursor
seiton install --skills --target cursor
```

Override the output directory:

```sh
seiton install --skills --output path/to/custom/dir
```

> Tip: install to your user profile directory to use the skill as a user-level skill (shared across repositories on the same machine).

```sh
seiton install --skills --output "$HOME/.claude/skills/seiton"
```

Overwrite existing skill files:

```sh
seiton install --skills --force
```

Install a CI workflow template (`.github/workflows/seiton.yml`):

```sh
seiton install --ci
```

Install both skill files and CI workflow at once:

```sh
seiton install --skills --ci
```

Installed skill files include a `SKILL.md` (agent instruction manifest) and `references/` directory with detailed rule, fix-mode, and configuration documentation that agents can consult. The CI workflow template installs Seiton with `guitarrapc/setup-seiton` and runs it on pull requests and pushes with the default **`github-actions`** output (job log + job summary). A commented step shows the Docker alternative, and a commented optional job shows how to enable SARIF upload for GitHub Code Scanning. The template passes Seiton's own lint.

---

## Flags

### Input Flags

| Flag | Type | Default | Description |
|---|---|---|---|
| `--config`, `-c` | `string` | (auto-discover) | Explicit config file path. |
| `--stdin-filename` | `string` | `<stdin>` | Filename used for diagnostics when reading from stdin. |
| `--include-actions` | `bool` | `false` | Expand no-arg discovery to also include `.github/actions/` and a root `action.yml` / `action.yaml`. |

### Lint Flags

| Flag | Type | Default | Description |
|---|---|---|---|
| `--ignore` | `string[]` | (none) | Case-insensitive substring patterns for messages, or whole rule IDs (not `syntax-check`), to ignore. Ignored diagnostics are not reported or fixed. Repeatable. |
| `--min-severity` | `error\|warning\|info` | (none) | Suppress diagnostics below this severity. |
| `--fix` | `bool` | `false` | Run in fix mode on the root command. |

### Fix Flags

These flags are valid only when `--fix` is enabled on the root command.

| Flag | Type | Default | Description |
|---|---|---|---|
| `--dry-run` | `bool` | `false` | Print unified diffs to stdout without modifying files. |
| `--show-diff` | `bool` | `false` | Apply fixes and print unified diffs to stdout. Ignored when `--dry-run` or `--check` is active. |
| `--check` | `bool` | `false` | Exit non-zero if fixable diagnostics remain after filtering; do not apply fixes. |
| `--enable-pin-network` | `bool` | `false` | Enable network access for action SHA pinning resolution. |
| `--enable-image-network` | `bool` | `false` | Enable network access for container image digest resolution. |

### Output Flags

| Flag | Type | Default | Description |
|---|---|---|---|
| `--format` | `text\|json\|sarif\|github-actions\|flow-json\|flow-mermaid` | `text` (see below) | Output format for diagnostics. `flow-json` / `flow-mermaid` are check-only and emit workflow structure instead of diagnostics. |
| `--oneline` | `bool` | `false` | Emit one diagnostic per line (`text` and `github-actions`). |
| `--color` | `auto\|always\|never` | `auto` | Color output control. |
| `--no-color` | `bool` | `false` | Alias for `--color=never`. |
| `--verbose` | `bool` | `false` | Enable verbose progress output to stderr. |

---

## Environment Variables

The following environment variables are recognized. A flag always takes precedence over its corresponding environment variable.

| Environment Variable | Equivalent | Description |
|---|---|---|
| `SEITON_CONFIG` | `--config` | Config file path. |
| `SEITON_FORMAT` | `--format` | Output format (`text`, `json`, `sarif`, `github-actions`, `flow-json`, `flow-mermaid`). |
| `SEITON_NO_COLOR` | `--no-color` | Any non-empty value disables color. |
| `NO_COLOR` | `--no-color` | Standard `NO_COLOR` convention (fallback). |
| `SEITON_GITHUB_TOKEN` | (internal) | GitHub API token for online rules and network-assisted remediation. Takes priority over `GITHUB_TOKEN`. |
| `GITHUB_TOKEN` | (internal) | GitHub API token fallback for online rules and network-assisted remediation. |

When `CI` is set, automatic color detection behaves as `never`.

When `GITHUB_ACTIONS` is set and you do not pass an explicit `--format` (or `SEITON_FORMAT`), the default output format is **`github-actions`** instead of `text`. Other CI systems keep `text`. Use `--format text` to force the classic flat log on GitHub Actions.

---

## Output Formats

Seiton has two output families:

| Family | Formats | Purpose |
|---|---|---|
| **Diagnostics** | `text`, `github-actions`, `json`, `sarif` | Lint findings (default workflow). |
| **Flow** | `flow-json`, `flow-mermaid` | Parsed workflow structure — jobs, `needs` edges, steps, matrix variants — for visualization and tooling. |

Flow formats are **`check`-only**: they skip lint rules, always exit `0` on success, and are rejected by `--fix`. The `flow-json` contract is shared with the [Playground](#playground-browser) Flow tab; `flow-mermaid` renders the same structure as a Mermaid diagram for GitHub Markdown.

### GitHub Actions (`github-actions`)

Optimized for [GitHub Actions](https://docs.github.com/en/actions): diagnostics are wrapped per file with `::group::` / `::endgroup::` so logs are foldable by file, and a Markdown summary is written to the job summary tab when `GITHUB_STEP_SUMMARY` is writable. This is the **default format on GitHub Actions** when `--format` (or `SEITON_FORMAT`) is not specified.

If `GITHUB_STEP_SUMMARY` is unavailable or not writable, the summary is printed to stderr instead. Use `--format text` to force classic flat output on CI.

```yaml
# Simplest CI step — no --format flag needed on GitHub Actions
- name: Run seiton
  run: seiton
```

Example stdout (job log):

```text
::group::.github/workflows/ci.yml
warning[runner-no-latest]: jobs.'build'.runs-on label 'ubuntu-latest' is a moving latest label; prefer explicit version-pinned runner labels
  --> .github/workflows/ci.yml:6:14
    |
   6 |     runs-on: ubuntu-latest
    |              ^^^^^^^^^^^^
    |
::endgroup::
```

Example job summary (`GITHUB_STEP_SUMMARY`):

```markdown
## Seiton
1 warning in 1 file

| File   | Warnings |
|--------|---------:|
| ci.yml |        1 |
```

See `.github/docs/Seiton_CLI_spec.md` §6.5 for the full contract.

### Text (default locally)

Human-readable output includes the severity/rule header plus a source excerpt:

```
error[template-injection]: "github.event.pull_request.title" is potentially untrusted. avoid using it directly in inline scripts. instead, pass it through an environment variable. see https://docs.github.com/en/actions/security-for-github-actions/security-guides/security-hardening-for-github-actions#good-practices-for-mitigating-script-injection-attacks for more details
  --> .github/workflows/ci.yml:7:32
    |
   7 |       - run: 'echo "Title: ${{ github.event.pull_request.title }}"'
    |                                ^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^
    |
```

Use `--oneline` to produce one line per diagnostic (useful for `grep`/`awk` pipelines), for example:

```
.github/workflows/ci.yml:7:32: error [template-injection] "github.event.pull_request.title" is potentially untrusted. avoid using it directly in inline scripts. instead, pass it through an environment variable. see https://docs.github.com/en/actions/security-for-github-actions/security-guides/security-hardening-for-github-actions#good-practices-for-mitigating-script-injection-attacks for more details
```

### JSON

Structured JSON array for programmatic consumption. **Diagnostics are written to stdout only.** Summary lines (`N errors, M warnings in K file(s)`) and all `--verbose` progress go to **stderr**, so piping stdout yields valid JSON.

```sh
# Bash: diagnostics only
seiton --format json 2>/dev/null

# Bash: keep summary on the terminal
seiton --format json
```

**PowerShell** Can pass to `ConvertFrom-Json` directly.
```powershell
seiton --format json | ConvertFrom-Json
```

```json
[
  {
    "file": ".github/workflows/ci.yml",
    "line": 7,
    "col": 32,
    "severity": "error",
    "ruleId": "template-injection",
    "message": "\"github.event.pull_request.title\" is potentially untrusted. avoid using it directly in inline scripts. instead, pass it through an environment variable. see https://docs.github.com/en/actions/security-for-github-actions/security-guides/security-hardening-for-github-actions#good-practices-for-mitigating-script-injection-attacks for more details",
    "fixable": false
  }
]
```

### SARIF

[SARIF 2.1](https://sarifweb.azurewebsites.net/) output for GitHub Advanced Security code scanning. File paths in results are relative to the working directory (with `%WORKING_DIR%` / `originalUriBaseIds` for resolution), making SARIF files easier to share in issues and reviews.

```sh
seiton --format sarif > seiton.sarif
```

### Flow JSON (`flow-json`)

Machine-readable workflow structure for visualization and tooling — the same contract consumed by the Playground flow tab. Instead of diagnostics, `check` emits the parsed workflow flow: jobs, `needs` edges, steps (`run` / `uses` / `parallel` / `wait` / `wait-all` / `cancel`), `background` flags, raw `if` expressions, statically expanded matrix combinations (`include`/`exclude` applied; dynamic `${{ }}` matrices stay unexpanded), and reusable-workflow jobs as opaque leaves. Lint rules are not executed and the exit code is always `0` unless option/config errors occur.

`flow-json` is supported by `check` only; `fix` rejects it.

```sh
seiton check --format flow-json .github/workflows/ci.yml
```

```json
{
  "version": 1,
  "workflows": [
    {
      "file": ".github/workflows/ci.yml",
      "name": "CI",
      "on": ["push"],
      "jobs": [
        {
          "id": "build",
          "kind": "job",
          "line": 4,
          "endLine": 11,
          "needs": [],
          "reducedNeeds": [],
          "runsOn": ["ubuntu-latest"],
          "steps": [
            { "kind": "uses", "line": 7, "endLine": 7, "uses": "actions/checkout@v7" },
            { "kind": "parallel", "line": 8, "endLine": 8, "steps": [
              { "kind": "run", "line": 9, "endLine": 9, "run": "npm run build-app1" },
              { "kind": "run", "line": 10, "endLine": 10, "run": "npm run build-app2" }
            ] }
          ]
        },
        {
          "id": "deploy",
          "kind": "job",
          "line": 11,
          "endLine": 16,
          "needs": ["build"],
          "reducedNeeds": ["build"],
          "runsOn": ["ubuntu-latest"],
          "steps": [
            { "kind": "run", "line": 15, "endLine": 15, "run": "echo deploy" }
          ]
        }
      ]
    }
  ]
}
```

### Flow Mermaid (`flow-mermaid`)

The same flow structure as `flow-json`, rendered as a [Mermaid](https://mermaid.js.org/) `flowchart` for pasting into GitHub Markdown (PRs, issues, docs). Jobs become subgraphs with chained step nodes, `needs` edges connect jobs, `parallel` boundaries become nested subgraphs with unchained (simultaneous) children, and reusable-workflow jobs are subroutine nodes. Like `flow-json`, it is check-only and `fix` rejects it.

The output is always **exactly one diagram**, so piping it into a single ```` ```mermaid ```` code block just works. When multiple workflow files are checked, each workflow becomes a wrapper subgraph (`w0`, `w1`, …) labeled with its file name, and node ids are prefixed accordingly — a second `flowchart` keyword inside one code block would be a Mermaid parse error.

```sh
seiton check --format flow-mermaid > flow.md   # all workflows, one diagram
```

```sh
seiton check --format flow-mermaid .github/workflows/ci.yml
```

````
flowchart LR
  %% .github/workflows/ci.yml — CI
  subgraph j0["build"]
    direction TB
    j0n0["uses: actions/checkout@v7"]
    subgraph j0g1["parallel"]
      direction TB
      j0n2["run: npm run build-app1"]
      j0n3["run: npm run build-app2"]
    end
  end
    j0n0 --> j0g1
  subgraph j1["deploy"]
    direction TB
    j1n0["run: echo deploy"]
  end
  j0 --> j1
````

---

## Suppress Errors

### Command-Line

Use `--ignore` with one or more patterns to suppress diagnostics (case-insensitive). A pattern suppresses a diagnostic when the message contains it, or when it is the whole rule ID. Part of a rule ID matches only the message, so `--ignore 'unpinned'` does not suppress every `unpinned-uses` diagnostic:

```sh
# Suppress every diagnostic of one rule
seiton --ignore 'unpinned-uses'

# Suppress the warning for one unknown runner label
seiton --ignore 'label "my-runner" is unknown'

# Combine multiple patterns
seiton --ignore 'runner-no-latest' --ignore 'label "my-runner" is unknown'
```

`syntax-check` is only the label of parser diagnostics, not a rule ID, so `--ignore 'syntax-check'` suppresses nothing.

With `--fix`, an ignored diagnostic is not fixed either: `--fix` does not write its fix, `--dry-run` does not show it, and `--fix --check` does not count it. The fixes of other diagnostics still apply.

To turn a rule off for every run, set `rules.<rule-id>.enabled: false` in the [config file](configuration.md#enabling-and-disabling-rules), or use the inline directives below.

### Inline Directives

Add `# seiton: disable-next-line <rule-id>` in your workflow file to suppress the next line:

```yaml
steps:
  # seiton: disable-next-line unpinned-uses
  - uses: actions/checkout@v6
```

Suppress a whole step, including diagnostics reported inside a multi-line `run:` block:

```yaml
steps:
  # seiton: disable-step unredacted-secrets
  - name: Setup Cosign keys
    run: |
      echo "${SYNCED_COSIGN_PRIVATE_KEY}" > cosign.key
```

Suppress for an entire job:

```yaml
# seiton: disable-job build unpinned-uses,job-permissions-required
jobs:
  build:
    ...
```

Suppress for the entire file (place at the top):

```yaml
# seiton: disable-file dangerous-triggers
```

Multiple rule IDs can be comma-separated or whitespace-separated. See [Configuration](configuration.md) for file-level exclusions.

---

## Including Action Metadata Files

By default, no-arg discovery covers only `.github/workflows/`. To also include `.github/actions/` and a root `action.yml` / `action.yaml`:

```sh
seiton --include-actions
```

Action metadata files are always accepted when passed explicitly:

```sh
seiton action.yml .github/actions/my-action/action.yml
```

YAML anchors (`&name`) are supported in workflow files only. The runner fails to load an action metadata file that has an anchor, even when no alias uses it, so seiton reports each anchor as a `syntax-check` error.

Aliases that expand a file to more than 50,000 YAML nodes, 15 MB of text, or 64 levels are a `syntax-check` error, and the file is not linted. In an action metadata file, the anchor errors are then not reported. GitHub has limits of 50,000 nodes, 10 MB, and 50 levels.

---

## Docker

Official container images are published to GHCR for `linux/amd64` and `linux/arm64`.

Available tags include:

- `ghcr.io/guitarrapc/seiton:latest`
- `ghcr.io/guitarrapc/seiton:1.10.0`
- `ghcr.io/guitarrapc/seiton:v1.10.0`

To confirm the image works:

```sh
docker run --rm ghcr.io/guitarrapc/seiton:v1.10.0 version
```

Lint all workflow files (read-only mount):

```sh
docker run --rm -v "$PWD:/repo:ro" ghcr.io/guitarrapc/seiton:v1.10.0
```

Lint a specific file:

```sh
docker run --rm -v "$PWD:/repo:ro" ghcr.io/guitarrapc/seiton:v1.10.0 .github/workflows/ci.yml
```

Apply fixes (omit `:ro` — writable mount is required):

```sh
docker run --rm -v "$PWD:/repo" ghcr.io/guitarrapc/seiton:v1.10.0 --fix
```

> `--fix --dry-run` and `--fix --check` do not write files, so `:ro` is fine for those.

---

## GitHub Actions

On GitHub Actions, `seiton` defaults to `--format github-actions`: rich diagnostics on stdout and a Markdown summary on the run page (`GITHUB_STEP_SUMMARY`). No extra flags are required.

The simplest native setup is [`guitarrapc/setup-seiton`](https://github.com/guitarrapc/setup-seiton). It installs the release binary and adds it to `PATH`. Alternatively, use the Docker image when you want a containerized run without a separate install step.

### Simplest setup: setup-seiton (job summary + GHA default format)

```yaml
- uses: actions/checkout@de0fac2e4500dabe0009e67214ff5f5447ce83dd # v6.0.2
  with:
    persist-credentials: false
- uses: guitarrapc/setup-seiton@92f424f8dae8130d8f6299c74716356437d746ba # v1.0.2
- run: seiton
```

Pin a specific version:

```yaml
- uses: guitarrapc/setup-seiton@92f424f8dae8130d8f6299c74716356437d746ba # v1.0.2
  with:
    seiton-version: 1.10.0
```

### .NET tool (dnx)

Use this when the .NET SDK 10.0 or later is available and you do not want to add another action. `--yes` accepts the confirmation prompt.

```yaml
- uses: actions/checkout@de0fac2e4500dabe0009e67214ff5f5447ce83dd # v6.0.2
  with:
    persist-credentials: false
- uses: actions/setup-dotnet@26b0ec14cb23fa6904739307f278c14f94c95bf1 # v5.4.0
  with:
    dotnet-version: 10.0.x
- run: dnx --yes seiton@1.10.0 -- --include-actions
```

On Windows runners, use `dotnet tool exec --yes seiton@1.10.0` instead of `dnx`. See [.NET Tool](installation.md#net-tool) for the reason.

### Docker

The command passes `--format github-actions`, because a container sees a variable of the runner, such as `GITHUB_ACTIONS`, only when `docker run` passes it with `-e`. This command does not write the job summary. Seiton prints the summary to stderr, in the step log, instead. To get the job summary, use setup-seiton or the .NET tool.

```yaml
- name: Run seiton in Docker
  run: docker run --rm -v "$PWD:/repo:ro" ghcr.io/guitarrapc/seiton:latest --format github-actions
```


### Code Scanning: setup-seiton with SARIF

```yaml
name: Lint GitHub Actions

on:
  push:
    branches: [main]
  pull_request:
    branches: [main]

permissions: {}

jobs:
  seiton:
    permissions:
      security-events: write
      contents: read
    runs-on: ubuntu-24.04
    timeout-minutes: 10
    steps:
      - uses: actions/checkout@de0fac2e4500dabe0009e67214ff5f5447ce83dd # v6.0.2
        with:
          persist-credentials: false

      - uses: guitarrapc/setup-seiton@92f424f8dae8130d8f6299c74716356437d746ba # v1.0.2
        with:
          seiton-version: 1.10.0

      - name: Run seiton
        run: seiton --format sarif > seiton.sarif

      - name: Upload SARIF
        uses: github/codeql-action/upload-sarif@03e4368ac7daa2bd82b3e85262f3bf87ee112f57 # v3.36.0
        if: always()
        with:
          sarif_file: seiton.sarif
```

For in-place `--fix`, run the native binary from `setup-seiton` or use a writable Docker mount (omit `:ro`).

### Code Scanning: Docker with SARIF

Use this when you want the least amount of setup and Docker is available. Lint-only (read-only mount).

```yaml
name: Lint GitHub Actions

on:
  push:
    branches: [main]
  pull_request:
    branches: [main]

permissions: {}

jobs:
  seiton:
    permissions:
      security-events: write
      contents: read
    runs-on: ubuntu-24.04
    timeout-minutes: 10
    steps:
      - uses: actions/checkout@de0fac2e4500dabe0009e67214ff5f5447ce83dd # v6.0.2
        with:
          persist-credentials: false

      - name: Run seiton in Docker
        run: docker run --rm -v "$PWD:/repo:ro" ghcr.io/guitarrapc/seiton:v1.10.0 --format sarif > seiton.sarif

      - name: Upload SARIF
        uses: github/codeql-action/upload-sarif@03e4368ac7daa2bd82b3e85262f3bf87ee112f57 # v3.36.0
        if: always()
        with:
          sarif_file: seiton.sarif
```

---

## Exit Codes

| Code | Meaning |
|---|---|
| `0` | No warnings or errors found (info diagnostics may exist). |
| `1` | One or more warnings, errors, or fixable diagnostics found. |
| `2` | Invalid command-line options. |
| `3` | Fatal error (for example config parse failure or unreadable file). |

**CI:** By default, warnings alone still produce exit code `1`. To fail the job only on errors, pass `--min-severity error`. Seiton also prints this hint when warnings are the only actionable findings.

---

## Playground (browser)

The [seiton playground](https://guitarrapc.github.io/seiton/) runs linting in your browser via WebAssembly. Your workflow YAML is not uploaded to a server for analysis.

Good for a first try without installing the CLI: paste YAML, review diagnostics, then open the **Flow** tab to explore the job DAG and intra-job step flow (background steps, `parallel` boundaries, matrix variants). That view uses the same [`flow-json`](#flow-json-flow-json) contract as `seiton check --format flow-json`. To paste a Mermaid diagram into a PR or doc, use [`flow-mermaid`](#flow-mermaid-flow-mermaid) from the CLI.

### Config and Lockfile tabs

The panel below the editor has two tabs:

- **Config:** the content of `.github/seiton.yaml`.
- **Lockfile:** the content of `.github/workflows/actions.lock`. Lint uses it the same way as the CLI does: a step that the lockfile covers is not reported as [`unpinned-uses`](rules.md#unpinned-uses), and **Apply all fixes** does not pin it.
  - The **workflow + actions.lock** sample loads a workflow and its lockfile together. The lockfile covers every step, so no step is reported. To see a step that it does not cover, delete that step's line under the workflow in the Lockfile tab. Every other sample clears the Lockfile tab.
  - The template select has a lockfile for the default sample, and one that locks another workflow only.
  - When the lockfile cannot be used, the tab shows why and gets a red dot.
  - An empty tab means no lockfile.

The playground cannot run `gh actions-lock`. Paste a lockfile that it generated.

### Sharing a link (Share button)

Share copies a URL whose hash contains a compressed **v2 payload**: workflow YAML, lint config and lockfile (each when non-empty), and the selected virtual file path. Opening the link restores all of them in the playground.

**Older links** that only encoded workflow YAML (v1) still open correctly; config and lockfile stay empty for those URLs.

**URL length limits:** If the full URL would exceed browser limits (~8 KB total, ~16 KB hash), Share tries again with **workflow YAML only** and shows a toast. If it is still too long, Share copies a **text bundle** (workflow + config + lockfile + path) to the clipboard instead of updating the URL.

---

## Troubleshooting

### YAML parse error on `run:` steps containing `: `

A common mistake in GitHub Actions workflows is writing a `run:` value that contains a colon followed by a space (`: `). YAML interprets this as a mapping value indicator, causing a fatal parse error.

**Broken:**

```yaml
- run: echo "Title: ${{ github.event.pull_request.title }}"
```

**Fix — use a block scalar:**

```yaml
- run: |
    echo "Title: ${{ github.event.pull_request.title }}"
```

**Fix — use quotes:**

```yaml
- run: 'echo "Title: ${{ github.event.pull_request.title }}"'
```

Seiton reports an explanatory hint alongside the YAML parse error to help identify this issue.
