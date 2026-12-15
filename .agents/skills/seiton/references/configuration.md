# seiton Configuration Reference

Full documentation: `https://github.com/guitarrapc/seiton/blob/main/docs/configuration.md`.

## Config file

seiton uses the first config that it finds:

1. `--config <path>` (`-c <path>`)
2. `SEITON_CONFIG`
3. `.github/seiton.yaml`, `.github/seiton.yml`, `seiton.yaml`, `seiton.yml` under the current directory

A config file is optional. An empty file gives the default settings, but seiton still uses it and does not read the files after it in this order. seiton searches only the current directory. In a nested repository, run seiton from that repository or pass `--config`.

```bash
seiton init [--output PATH] [--force]   # create .github/seiton.yaml
seiton validate-config                  # check keys, rule IDs, and the job IDs in exclusions
seiton --verbose                        # stderr: "verbose: config: <path> (discovered under cwd <dir>)"
```

## Schema

Values under `fix`, `network`, `output`, and `discovery` are the defaults, unless the comment says "example". Values under `rules` and `exclusions` are examples. List options under `rules` add to the built-in list. The exception is `forbidden-uses.deny`: your list replaces the default. In action patterns (`deny`, `allow`, `owner`, `uses`, `ref`), `*` matches any text, `/` included. `deny`, `allow`, `owner`, and `uses` match `owner/repo`, without a sub-path or `@ref`.

```yaml
rules:
  <rule-id>:
    enabled: true|false                # turn the rule on or off
    severity: info|warning|error       # override the default severity
  dangerous-triggers:
    events: [issue_comment]
  runner-label:
    known-hosted-labels: [my-org-runner]
  runner-no-latest:
    fix-mapping:                       # also enables the --fix rewrite
      ubuntu-latest: ubuntu-24.04
  credentials:
    public-registries: [registry.example.com]
  cache-poisoning-trigger:
    untrusted-triggers: [check_suite]
  self-hosted-runner-trigger:
    untrusted-triggers: [issue_comment]
  unredacted-secrets:
    output-commands: [tee]
  expr-undefined-var:
    assume-events: [workflow_dispatch]
  forbidden-uses:
    deny: ["deprecated-org/*"]                         # default: ["bad-org/*"]. This list replaces it
    allow: ["deprecated-org/still-supported-action"]   # exceptions to deny, not an allow-list
  unpinned-uses:
    ignore-actions:
      - owner: "my-org/*"              # required
        refs: [main]                   # optional: ignore only these refs
  overprovisioned-secrets:
    max-step-env-secrets: 5            # default
    max-job-secrets: 5                 # default
  bot-conditions:
    strict-detection: false            # true: also report != checks on PR-only workflows (info)
  run-env-context-direct-use:
    strict: false                      # true: also report single-quoted shell strings
  run-inputs-context-direct-use:
    strict: false                      # true: also report single-quoted shell strings

exclusions:
  - file: ".github/workflows/legacy-*.yml"   # glob, relative to the repository root
    jobs: [deploy]                           # optional: only these jobs
    rules: [unpinned-uses]                   # optional: omit, or use ["*"], for all rules
                                             # no jobs and all rules: seiton does not lint the file

discovery:
  skip-agentic-workflows: false        # true: skip files with "# gh-aw-metadata:" in the first 10 lines

fix:
  defaults:
    job-timeout-minutes: 15            # example. No default: when omitted, job-timeout-minutes-required has no fix
  pinning:
    enable-network: false              # same as --enable-pin-network
    min-age-days: 14                   # minimum commit age for a SHA pin
    exclude-branches: [main, master]   # do not pin these refs
    ignore-actions:                    # do not pin these refs, and skip them in online rules
      - uses: "slsa-framework/*"       # example. uses and ref are both required
        ref: "*"
  images:
    enable-network: false              # same as --enable-image-network
    exclude-images: [scratch]          # Docker Hub official images match by short name (ubuntu)
    exclude-tags: [latest]             # a tagless image (image: redis) counts as latest
    ignore-images: ["mcr.microsoft.com/**"]   # example

network:
  on-error: skip                       # skip: skip the ref and warn with the count. fail: stop at the first failure
  timeout-seconds: 30                  # each request, 0 to 300
  max-concurrency: 4                   # default: min(4, CPU count). Maximum: CPU count
  github:
    ghes-api-url: ""                   # GHES REST API URL (https only). When set, seiton ignores actions.lock
    ghes-fallback: false               # true: read a repository that GHES does not have from github.com

output:
  sort-order: location                 # location | rule
```

## gh-aw workflows

`discovery.skip-agentic-workflows: true` (or `--skip-agentic-workflows`) skips only files with `# gh-aw-metadata:` in the first 10 lines. It does not match file names or `DO NOT EDIT`. Add other generated files to `exclusions`:

```yaml
discovery:
  skip-agentic-workflows: true
exclusions:
  - file: ".github/workflows/agentics-maintenance.yml"   # no gh-aw-metadata line
```

## Config errors

| Condition | Message |
|---|---|
| Unknown top-level key | `unknown top-level key '<key>'` (with `Did you mean '<key>'?` when one is close) |
| Unknown rule ID | `unknown rule-id '<id>'` (with `Did you mean '<suggestion>'?` when one is close) |
| Invalid severity | `severity must be one of info, warning, error` |
| Unknown rule option | `unknown rule option '<key>'` |
| Option of a different rule | `rule '<id>' does not accept '<key>' config key` |
| YAML syntax error | `invalid lint config YAML: <details>` |
