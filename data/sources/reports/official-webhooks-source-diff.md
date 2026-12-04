# Official Source Diff Report: webhooks

- source-a: parsed schema input (raw schema file in-repo)
- source-b: parsed docs input (raw GitHub Docs markdown in-repo)
- exclude-schema-only: False
- generated-at-utc: 2026-12-04T22:43:23.4838088Z

Policy: normalized snapshot follows GitHub Docs for activity types when Docs table is parseable.

## Activity Type Mismatches
- check_suite
  - schema: [completed, requested, rerequested]
  - docs: [completed]

## Docs Only Events
- none

## Schema Only Events
- project
- project_card
- project_column
