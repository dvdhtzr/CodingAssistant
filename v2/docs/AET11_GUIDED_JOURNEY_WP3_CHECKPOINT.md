# AET-11 Guided Journey — work package 3 source checkpoint

Based on the approved [guided journey plan](AET11_GUIDED_JOURNEY_PLAN.md) and [WP2 source checkpoint](AET11_GUIDED_JOURNEY_STATE_CHECKPOINT.md).

## Implemented

- `6a7524c6aa39a6af094d2e35e968bf824416ce17`: one shared in-flight validated read per project/client/key/epoch; persistent journey projection shares normal workroom readbacks, without an extra polling loop. Reload invalidates the scoped cache. Successful requirements and plan approvals require a persisted exact matching approval before explicit-action continuation. No follow-on mutation.
- `d572da659d9c5234711b01b12f481605338bacb5`: compact persistent journey guide, role/stage/status, actual last durable activity, recommended action, explicit scoped focus target, one-time saved-project landing and direct new-project discovery. Explicit hash destinations remain available; the initial journey route resolves its first presentation destination only, and subsequent background activity cannot choose another workspace. Workroom navigation keeps visited conversation/planning/engineering/quality state mounted within the selected project; project switches and authentication boundaries still discard that presentation context.
- This checkpoint strengthens browser fixtures and existing real-Host browser script to exercise direct approval continuation, new and reopened project landing, explicit inspection, draft retention, source/lineage safeguards and retained deletion/reconnect checks. Existing exact approvals, stop and repair controls remain.

## Boundaries and pending evidence

No changes to Host admission contracts, authorization, local model pins, execution or delivery policy. A guide is advisory and directs the owner to the existing controls; it does not submit approvals or admit jobs. Background activity never dispatches a mutation. No owner-local data touched.

Source changes only: full TypeScript compile/build, deterministic journey suite, built-browser fixtures, and real-Host replay have not been run. No acceptance or measured click-count claim. Preserve existing V9 requirements and AET scenario coverage. WP4 will reduce competing routine actions and presentation-only confirmation detours while keeping exact approval semantics and access to alternatives/defer/advanced operations. WP5 remains a single consolidated usability gate including actual owner replay of the preserved Calculation Journal. No merge, AET-11 qualification, AO6, V10 or production execution authorization.
