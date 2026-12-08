# Adoption Workflow

Use this reference when a repository runs seiton for the first time and gets many diagnostics. In each command below, add the same arguments as your first run, for example `--include-actions` or `action.yml .github/workflows`.

Many diagnostics on a first run do not mean that seiton is broken. seiton enables a large rule set by default (`seiton rules` lists it). Most diagnostics are real issues that no tool checked before.

## Phase 1: errors only

```bash
seiton init
seiton validate-config
seiton --min-severity error
```

- Skip `seiton init` when the repository has a config file. When that file is `.github/seiton.yaml`, `seiton init` stops and changes nothing. Otherwise it writes `.github/seiton.yaml`, and auto-discovery reads that file in place of the existing one.
- Warnings alone still produce exit code `1`. Keep `--min-severity error` in CI until you enforce warnings.
- Exclude generated and demo workflows first (`exclusions`, `discovery.skip-agentic-workflows`).
- Move the intentional suppressions of other tools into `exclusions` or `# seiton:` directives.

## Phase 2: warnings (Fix before exclusions)

```bash
seiton --fix --dry-run
seiton --fix
seiton
```

- Review the dry-run diff before you add `exclusions`. `--fix` often fixes most diagnostics in one pass.
- Fix the rest by hand. Add scoped `exclusions` only for intentional cases. Do not disable a rule for all files to hide a few cases.

## Phase 3: opt-in and online rules

```yaml
rules:
  concurrency-limits:
    enabled: true
  impostor-commit:
    enabled: true
  ref-confusion:
    enabled: true
  stale-action-refs:
    enabled: true
```

These rules add new diagnostics. The online rules need a token in CI (see `references/rules.md`).

## Rules that often dominate a first run

| Rule ID | Severity | First response |
|---|---|---|
| `run-env-context-direct-use`, `run-secrets-context-direct-use`, `run-inputs-context-direct-use` | error | `seiton --fix` replaces the expression with a shell variable |
| `job-timeout-minutes-required` | error | Set `fix.defaults.job-timeout-minutes`, then run `seiton --fix` |
| `deny-inherit-secrets` | error | Pass only the secrets that the called workflow needs. If `secrets: inherit` is intentional, add a job-scoped exclusion |
| `job-permissions-required` | warning | `seiton --fix` adds `permissions:` |
| `if-expr-wrapper` | warning | `seiton --fix` adds the `${{ }}` wrapper |
| `if-cond` | warning | Fix the condition by hand |
| `ref-version-mismatch` | warning | Make the version comment or the version in the path match the ref |
| `unpinned-uses` | mixed | `seiton --fix --enable-pin-network`, or lock the workflow with `gh actions-lock` |

## Read the `--verbose` output

```text
verbose: config: /repo/.github/seiton.yaml (discovered under cwd /repo)
verbose: discovery: 12 file(s) resolved
verbose: discovery: skipped /repo/.github/workflows/foo.lock.yml (agentic workflow)
verbose: excluded: 1 file(s): /repo/.github/workflows/legacy.yml
verbose: suppressed: 3 diagnostic(s) (dangerous-triggers: 2, deny-inherit-secrets: 1)
verbose: total: 11 file(s) checked in 10.0 ms
```

- `skipped`: `skip-agentic-workflows` removed the file before the lint.
- `excluded`: a file-only exclusion matched. seiton reports nothing for that file.
- `suppressed`: `exclusions` or inline directives hid these diagnostics. A `suppressed` count with errors left means that the suppressions cover only part of the diagnostics.

## Agent checklist

1. Check that this is a first run, not a regression after a seiton upgrade.
2. Run `seiton --verbose --min-severity error`. Note the file table and the rule table.
3. Run `seiton --fix --dry-run`. Report how many diagnostics `--fix` can fix.
4. Exclude generated and demo files.
5. Check whether the config recently enabled opt-in or online rules.
6. Do Phase 1, 2, and 3 in sequence. Do not aim for zero diagnostics on the first day.
