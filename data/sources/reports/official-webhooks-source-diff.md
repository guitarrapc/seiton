# Official Source Diff Report: webhooks

- source-a: parsed schema input (raw schema file in-repo)
- source-b: parsed docs input (raw GitHub Docs markdown in-repo)
- exclude-schema-only: False
- generated-at-utc: 2026-11-28T14:24:46.1518414Z

Policy: normalized snapshot follows GitHub Docs for activity types when Docs table is parseable.

## Activity Type Mismatches
- check_suite
  - schema: [completed, requested, rerequested]
  - docs: [completed]
- issues
  - schema: [assigned, closed, deleted, demilestoned, edited, field_added, field_removed, labeled, locked, milestoned, opened, pinned, reopened, status_changed, transferred, typed, unassigned, unlabeled, unlocked, unpinned, untyped]
  - docs: [assigned, closed, deleted, demilestoned, edited, labeled, locked, milestoned, opened, pinned, reopened, transferred, typed, unassigned, unlabeled, unlocked, unpinned, untyped]

## Docs Only Events
- none

## Schema Only Events
- project
- project_card
- project_column
