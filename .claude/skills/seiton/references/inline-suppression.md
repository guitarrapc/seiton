# Inline Suppression Directives

Use an inline directive for one line, step, job, or file. When the same suppression is needed in several files, use `exclusions` in `.github/seiton.yaml` (see `references/configuration.md`). Do not suppress a diagnostic that `--fix` can fix, even when the fix needs network access that you do not have.

seiton reads only `# seiton:` comments. It ignores the suppression comments of other linters. Translate their intent into seiton directives or `exclusions`.

## Directives

| Directive | Where | Scope |
|---|---|---|
| `# seiton: disable-next-line <rule-ids>` | Directly above the line that the diagnostic reports | That line |
| `# seiton: disable-step <rule-ids>` | Above a step item | That step, including a multi-line `run:` |
| `# seiton: disable-job <job-id> <rule-ids>` | Above `jobs:` | The job with that `jobs.<job-id>` key |
| `# seiton: disable-file <rule-ids>` | Top of the file | The whole file |

Separate rule IDs with commas, spaces, or both:

```yaml
# seiton: disable-next-line dangerous-triggers,job-permissions-required
# seiton: disable-next-line dangerous-triggers job-permissions-required
```

`disable-step` works for workflow steps and composite action steps. Blank lines, comments, and other directives can be between it and the step. Other YAML content between them makes the directive invalid.

## Placement of `disable-next-line`

Put the comment directly above the line in the diagnostic location (`file:line:col`). That line is often a key inside a step, not the step line. No other line can be between them, not even a comment. Give the reason in a comment above the directive. A reason comment that is already a few lines above is enough. seiton does not check this comment.

```yaml
steps:
  # Wrong: if-cond reports the if: line, not the step line
  # seiton: disable-next-line if-cond
  - run: echo ok
    if: ${{ true }}

  # Correct
  - run: echo ok
    # seiton: disable-next-line if-cond
    if: ${{ true }}
```

- `matrix`: an empty axis is reported at the axis key (for example `os:`). A duplicate value and an `exclude` value are reported at the value.
- Block scalar `if:` (`|` or `>`): `if-cond` and `unsound-condition` are reported at the `if:` key. Other diagnostics are on a line of the block, where a comment is a part of the value. Use `disable-step` or `disable-job` for them.
- A diagnostic inside a multi-line `run:`: use `disable-step`.

## `--ignore`

`seiton --ignore <text>` hides each diagnostic whose message contains `<text>`, or whose rule ID is `<text>` (case-insensitive). Part of a rule ID matches only the message. `syntax-check` is not a rule ID, so `--ignore syntax-check` hides nothing. You can give it more than one time. It changes no config. It only hides diagnostics from the output: with `--fix`, the fixes of hidden diagnostics are still applied.
