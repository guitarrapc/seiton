# seiton Fix Mode Reference

## Fix before exclusions

Run the fixes before you add `exclusions` or inline directives. Add the arguments of your first run, for example `--include-actions`:

```bash
seiton --fix --dry-run    # show the diff, change no file
seiton --fix              # apply the fixes
seiton                    # show what remains
```

## Flags

Each flag needs `--fix`. `--fix` does not accept stdin (`-`) or the `flow-json` and `flow-mermaid` formats.

| Flag | Effect |
|---|---|
| `--dry-run` | Print the unified diff. Change no file. |
| `--show-diff` | Apply the fixes and print the diff. `--dry-run` and `--check` take precedence. |
| `--check` | Change no file. Exit `1` when a fixable diagnostic, or any warning or error, exists. `--min-severity` filters the diagnostics first. `--check` takes precedence over `--dry-run`. |
| `--enable-pin-network` | Resolve action commit SHAs through the GitHub API. Same as `fix.pinning.enable-network: true`. |
| `--enable-image-network` | Resolve container image digests through the registry. Same as `fix.images.enable-network: true`. |

## Exit codes

| Command | `0` | `1` |
|---|---|---|
| `seiton --fix` | No warning or error remains after the fixes | A warning or error remains |
| `seiton --fix --dry-run` | No warning or error would remain after the fixes | A warning or error would remain |
| `seiton --fix --check` | No fixable diagnostic, and no warning or error | A fixable diagnostic, or a warning or error |

`2` means invalid options. `3` means a fatal error.

## What each fix changes

| Rule | Change | Condition |
|---|---|---|
| `popular-action-inputs` | Renames a misspelled input to the known input | Only when one match is clear |
| `unpinned-uses` | Pins the ref to a commit SHA and keeps the version as a comment | Needs `--enable-pin-network`. Skips refs that `actions.lock` manages |
| `unpinned-image` | Pins the image to a digest | Needs `--enable-image-network`. Skips `latest` and tagless images by default |
| `job-permissions-required` | Adds `permissions:` with the scopes of known actions, or `{}` | |
| `id-naming` | Renames a job ID to kebab-case (lowercase, `-` for `_` and invalid characters) and updates `needs:` | Not for a step ID. Not when the new ID is the ID of another job. Update `${{ needs.<id> }}` by hand |
| `deny-write-all`, `deny-read-all` | Replaces `write-all` or `read-all` with `{}` | Add back the scopes that the jobs need |
| `template-injection` | Moves the expression from `run:` to step `env:` | Not for some heredoc and quoting forms, or `actions/github-script` |
| `run-env-context-direct-use`, `run-secrets-context-direct-use`, `run-inputs-context-direct-use` | Replaces `${{ env.* }}`, `${{ secrets.* }}`, or `${{ inputs.* }}` in `run:` with a shell variable | Not for compound expressions |
| `runner-no-latest` | Replaces a `-latest` runner label | Needs `rules.runner-no-latest.fix-mapping` |
| `checkout-persist-credentials` | Sets `persist-credentials: false` | Not for expression values |
| `checkout-unsafe-pr` | Changes `allow-unsafe-pr-checkout: true` to `false` | |
| `job-timeout-minutes-required` | Adds `timeout-minutes` | Needs `fix.defaults.job-timeout-minutes` |
| `if-expr-wrapper` | Adds the missing `${{ }}` wrapper to `if:` | Single-line values only |
| `unsound-condition` | Changes the block scalar `if:` of a composite step to strip chomping (`\|-`) | |

When a diagnostic stays after `--fix`, read the Condition column for the flag or config key that the fix needs. Some diagnostics also name it in the message or in a `= help:` line. No flag or key brings back a fix that `--fix` withholds because of a YAML anchor or alias, or because the fix would add lines to flow style (`{ ... }` or `[ ... ]`). The pin fixes that use the network are not withheld for anchors.

### `unpinned-uses` and `actions.lock`

`--fix` does not pin a ref that `.github/workflows/actions.lock` manages. When the lockfile needs an entry, the diagnostic shows a `gh actions-lock` command. That command can also change `uses:` refs, so review its changes. Do not edit `actions.lock` by hand.

### `run-*-context-direct-use`

The fix uses `${NAME}` in bash and `$env:NAME` in pwsh. For `secrets.*` and `inputs.*`, it also adds the step `env:` entry. For `env.*`, the variable is already in the environment, so the fix changes only the reference.

```yaml
# Before
- run: echo "${{ secrets.MY_TOKEN }}"
- shell: pwsh
  run: Write-Host "${{ secrets.MY_TOKEN }}"

# After seiton --fix
- run: echo "${MY_TOKEN}"
  env:
    MY_TOKEN: ${{ secrets.MY_TOKEN }}
- shell: pwsh
  run: Write-Host "$env:MY_TOKEN"
  env:
    MY_TOKEN: ${{ secrets.MY_TOKEN }}
```

Fix settings (`fix:`) are in `references/configuration.md`.
