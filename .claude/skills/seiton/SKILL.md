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
seiton --fix --check            # change no file. Exit 1 when a fix is pending or a warning or error exists
seiton rules                    # list rules: severity, fix support, enabled state
seiton init                     # create .github/seiton.yaml
seiton validate-config          # check the config
```

Run seiton from the repository root. With no file arguments, seiton reads only `.github/workflows/`. It does not read `.github/actions/` unless you add `--include-actions`. With file or directory arguments, seiton reads only those, so lint a root `action.yml` with `seiton action.yml .github/workflows`. Put options before the file arguments: seiton reads each word after the first file argument as a file. `exclusions` and `discovery.skip-agentic-workflows` also apply to file and directory arguments.

## Workflow

1. Run `seiton`. Add `--include-actions` when the repository has `.github/actions/`. When it has a root `action.yml`, run `seiton action.yml .github/workflows`.
2. Run `seiton --fix --dry-run` with the same arguments as step 1. Check the diff. Some fixes need a config value or a network flag, for example `fix.defaults.job-timeout-minutes` or `--enable-pin-network`. The `= help:` line of the diagnostic names it. Set what you can and run the dry run again. Then run `seiton --fix`.
3. Fix by hand the diagnostics that `--fix` did not fix. If a fix needs something that you cannot supply (for example, network access), leave the diagnostic. Do not suppress it for that reason, also not with an `ignore-actions` entry that a `= help:` line suggests.
4. Suppress a diagnostic only when the code is intentional. See "Suppress a diagnostic".
5. Run `seiton` again. Stop when only intended diagnostics and the diagnostics that you left in step 3 remain. Report the ones that you left.

Many diagnostics on a first run are normal. See `references/adoption-workflow.md`.

## Suppress a diagnostic

Suppress a diagnostic only when the code is intentional. Otherwise fix it. Pick the narrowest scope that matches the reason:

| Reason | Use |
|---|---|
| Repository policy for all files | `rules.<rule-id>.severity` or `rules.<rule-id>.enabled: false` |
| Several files, or a file that you must not edit | `exclusions` |
| One line, step, job, or file that you can edit | `# seiton: disable-...` comment (`references/inline-suppression.md`) |
| Generated gh-aw workflows | `discovery.skip-agentic-workflows: true`. It skips only files with `# gh-aw-metadata:`. Add other generated files to `exclusions` (`references/configuration.md`) |

## Exit codes

| Code | Meaning |
|---|---|
| `0` | No warning or error |
| `1` | A warning or error remains |
| `2` | Invalid command-line options |
| `3` | Fatal error, for example a file that seiton cannot read |

Warnings-only runs still exit `1` by default. Add `--min-severity error` when warnings must not fail CI. This flag also removes the warnings from the output. To keep them in the CI log, also run `seiton` in a step with `continue-on-error: true`.

## CI

`seiton install --ci` writes a workflow template to `.github/workflows/seiton.yml`. The template runs `seiton --include-actions`. To fail only on errors, use its commented `--min-severity error` line instead. Set each seiton version in it (`seiton-version:` and the Docker image tags) to the one that `seiton version` prints. Then lint and fix the new file like the other workflows. When online rules are enabled, give the seiton step `GITHUB_TOKEN: ${{ github.token }}` in `env:`. A Docker run also needs `-e GITHUB_TOKEN`.

## Online rules

`impostor-commit`, `ref-confusion`, and `stale-action-refs` check remote `uses:` refs through the GitHub API. They are off by default. Enable each one with `rules.<rule-id>.enabled: true`, and set `SEITON_GITHUB_TOKEN` or `GITHUB_TOKEN`. To keep refs out of the lookup (for example, private repositories), use `fix.pinning.ignore-actions`. `known-vulnerable-actions` reports nothing yet. See `references/rules.md`.

## Output

- `--format text|json|sarif|github-actions|flow-json|flow-mermaid`. The default is `text`. When `GITHUB_ACTIONS` is set, the default is `github-actions`.
- `flow-json` and `flow-mermaid` print the workflow structure. They do not lint.
- Diagnostics go to stdout. The summary and notices go to stderr, so `seiton --format sarif > results.sarif` writes only SARIF.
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
