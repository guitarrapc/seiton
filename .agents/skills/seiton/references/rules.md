# seiton Rules Reference

`seiton rules` prints the same data for the installed version. Each rule has a section at `https://github.com/guitarrapc/seiton/blob/main/docs/rules.md#<rule-id>`.

- **Severity**: the default severity. `mixed` means that the severity depends on the case.
- **Fix**: `yes` means that `--fix` can fix some cases. See `references/fix-mode.md` for the conditions.
- **Scope**: `workflow`, `action` (action metadata), or `both`.
- **Default**: `on`, or `opt-in` (enable it in the config).

To change a rule, see `references/configuration.md`.

## Correctness

| Rule ID | Severity | Fix | Scope | Default |
|---|---|---|---|---|
| job-structure | error | no | both | on |
| reusable-workflow | error | no | both | on |
| permissions | mixed | no | both | on |
| needs-graph | error | no | both | on |
| background-steps | mixed | no | workflow | on |
| shell-name | mixed | no | both | on |
| id-naming | error | yes | both | on |
| glob-pattern | error | no | both | on |
| runner-label | mixed | no | both | on |
| runner-no-latest | warning | yes | both | on |
| popular-action-inputs | warning | yes | both | on |
| action-shell-is-required | error | no | action | on |
| matrix | warning | no | both | on |
| env-var | warning | no | both | on |
| if-cond | warning | no | both | on |
| fake-ternary | warning | no | both | on |
| if-expr-wrapper | warning | yes | both | on |
| unsound-condition | warning | yes | action | on |
| concurrency-limits | warning | no | workflow | opt-in |
| deprecated-commands | warning | no | both | on |
| dispatch-inputs | error | no | both | on |
| schedule-event | error | no | both | on |
| workflow-call-input-default | error | no | both | on |
| local-action-inputs | mixed | no | workflow | on |
| outdated-action-runner | mixed | no | both | on |

## Security

| Rule ID | Severity | Fix | Scope | Default |
|---|---|---|---|---|
| template-injection | error | yes | both | on |
| dangerous-triggers | warning | no | both | on |
| run-env-context-direct-use | error | yes | both | on |
| run-secrets-context-direct-use | error | yes | both | on |
| run-inputs-context-direct-use | error | yes | both | on |
| secrets-whole-context-access | error | no | both | on |
| expr-undefined-var | error | no | both | on |
| cache-poisoning-trigger | warning | no | both | on |
| self-hosted-runner-trigger | warning | no | both | on |
| insecure-commands | warning | no | both | on |
| unsound-contains | mixed | no | workflow | on |
| bot-conditions | mixed | no | workflow | on |
| artipacked | mixed | no | workflow | on |

## Permissions & Secrets

| Rule ID | Severity | Fix | Scope | Default |
|---|---|---|---|---|
| deny-write-all | error | yes | both | on |
| deny-read-all | error | yes | both | on |
| job-permissions-required | warning | yes | both | on |
| credentials | mixed | no | both | on |
| checkout-persist-credentials | warning | yes | both | on |
| checkout-unsafe-pr | warning | yes | both | on |
| workflow-secrets | error | no | both | on |
| job-secrets | error | no | both | on |
| unredacted-secrets | warning | no | both | on |
| secrets-outside-env | warning | no | both | on |
| overprovisioned-secrets | warning | no | both | on |
| deny-inherit-secrets | error | no | both | on |
| deprecated-permissions | warning | no | both | on |

## Supply Chain

| Rule ID | Severity | Fix | Scope | Default |
|---|---|---|---|---|
| unpinned-uses | mixed | yes | both | on |
| escaped-uses | error | no | both | on |
| unpinned-image | warning | yes | both | on |
| unpinned-tools | warning | no | both | on |
| archived-uses | warning | no | both | on |
| ref-version-mismatch | warning | no | both | on |
| forbidden-uses | warning | no | both | on |
| github-app-token-inputs | error | no | both | on |
| job-timeout-minutes-required | error | yes | both | on |
| use-trusted-publishing | warning | no | both | on |

## Online (opt-in)

| Rule ID | Severity | Fix | Scope | Default |
|---|---|---|---|---|
| known-vulnerable-actions | error | no | workflow | opt-in |
| impostor-commit | error | no | workflow | opt-in |
| ref-confusion | error | no | workflow | opt-in |
| stale-action-refs | warning | no | workflow | opt-in |

`impostor-commit`, `ref-confusion`, and `stale-action-refs` call the GitHub API.

- Enable each rule with `rules.<rule-id>.enabled: true`. When `impostor-commit`, `ref-confusion`, or `stale-action-refs` is enabled, `seiton` and `seiton --fix` look up each remote `uses:` ref before they lint.
- `known-vulnerable-actions` has no advisory source yet. It reports nothing and sends no request.
- Set `SEITON_GITHUB_TOKEN` or `GITHUB_TOKEN` (seiton uses the first one that is set). Without a token, GitHub allows 60 requests per hour, and one ref can use several.
- If a lookup fails, `network.on-error: skip` (the default) skips that ref and prints a warning with the count to stderr. The exit code does not change. `network.on-error: fail` stops the run at the first failure with exit `3`.
- `fix.pinning.ignore-actions` also removes refs from the lookup. `rules.unpinned-uses.ignore-actions` does not.
- Severity overrides, `exclusions`, and inline directives apply as for other rules.
- For a step that `.github/workflows/actions.lock` covers, `impostor-commit` and `stale-action-refs` check the locked commit. `ref-confusion` checks the ref as written.

`concurrency-limits` and `known-vulnerable-actions` are the opt-in rules that do not use the network.
