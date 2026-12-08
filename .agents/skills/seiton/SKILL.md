---
name: seiton
description: Lint and fix GitHub Actions workflow files and action metadata files using seiton CLI. Use when you run seiton, fix its diagnostics, or edit .github/seiton.yaml.
---

# seiton

seiton lints GitHub Actions workflow files (`.github/workflows/*.yml`) and action metadata files (`action.yml`). `--fix` fixes some diagnostics automatically.

## Commands

```bash
seiton                          # lint .github/workflows/ under the current directory
seiton --include-actions        # also lint .github/actions/
seiton action.yml path/to/dir   # lint only the files and directories you give
seiton --fix --dry-run          # show the fixes as a diff, change no file
seiton --fix                    # apply the fixes
seiton rules                    # list rules: severity, fix support, enabled state
seiton init                     # create .github/seiton.yaml
seiton validate-config          # check the config
```

Run seiton from the repository root. With no file arguments, seiton reads only `.github/workflows/`. It does not read `.github/actions/` unless you add `--include-actions`. Give a root `action.yml` as an argument.

## Workflow

1. Run `seiton`. Add `--include-actions` when the repository has `.github/actions/`.
2. Run `seiton --fix --dry-run`. Check the diff. Then run `seiton --fix`.
3. Fix the other diagnostics by hand. The `= help:` line of a diagnostic often gives the fix or the config key.
4. Suppress a diagnostic only when the code is intentional. See "Suppress a diagnostic".
5. Run `seiton` again. Stop when only intended diagnostics remain.

Many diagnostics on a first run are normal. See `references/adoption-workflow.md`.

## Suppress a diagnostic

Do not suppress a diagnostic that `--fix` or a small edit can fix. Pick the scope that matches the reason:

| Reason | Use |
|---|---|
| Repository policy for all files | `rules.<rule-id>.severity` or `rules.<rule-id>.enabled: false` |
| Some files or jobs | `exclusions` |
| One line, step, job, or file | `# seiton: disable-...` comment (`references/inline-suppression.md`) |
| Generated gh-aw workflows | `discovery.skip-agentic-workflows: true` (`references/configuration.md`) |

## Exit codes

| Code | Meaning |
|---|---|
| `0` | No warning or error |
| `1` | A warning or error remains |
| `2` | Invalid command-line options |
| `3` | Fatal error, for example a file that seiton cannot read |

Warnings-only runs still exit `1` by default. Add `--min-severity error` when warnings must not fail CI.

## Online rules

`impostor-commit`, `ref-confusion`, and `stale-action-refs` check remote `uses:` refs through the GitHub API. They are off by default. Enable each one with `rules.<rule-id>.enabled: true`, and set `SEITON_GITHUB_TOKEN` or `GITHUB_TOKEN`. `known-vulnerable-actions` reports nothing yet. See `references/rules.md`.

## Output

- `--format text|json|sarif|github-actions|flow-json|flow-mermaid`. The default is `text`. When `GITHUB_ACTIONS` is set, the default is `github-actions`.
- `flow-json` and `flow-mermaid` print the workflow structure. They do not lint.
- `--oneline` prints one line for each diagnostic.
- `--verbose` prints the config path, the discovered files, and the suppression counts to stderr.

## Configuration

seiton reads the first of `.github/seiton.yaml`, `.github/seiton.yml`, `seiton.yaml`, `seiton.yml` under the current directory. `--config` (`-c`) or `SEITON_CONFIG` sets a different path. Run `seiton validate-config` after each change.

## References

- `references/rules.md`: rule IDs, severity, fix support, online rules
- `references/fix-mode.md`: fix flags, exit codes, what each fix changes
- `references/configuration.md`: `seiton.yaml` schema
- `references/inline-suppression.md`: `# seiton:` directives and placement
- `references/adoption-workflow.md`: first run on a repository
