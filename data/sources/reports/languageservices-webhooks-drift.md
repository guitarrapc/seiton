# Drift Report: webhooks snapshot and actions/languageservices

- snapshot: webhook_types.json (official sources and supplemental-activity-types.json)
- languageservices: workflow-v1.0.json of actions/languageservices (raw file in-repo)

Policy: this report changes nothing in the snapshot. When a difference is a value that GitHub accepts, add it to supplemental-activity-types.json.

## Activity Type Differences
- image_version
  - only in languageservices: [created, deleted, ready]
- project
  - only in snapshot: [updated]

## Events Only in languageservices
- pull_request_comment

## Events Only in Snapshot
- none
