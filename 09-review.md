# Phase 09 · Record feedback

Read the [execution guide](execute.md) before editing. Use existing equivalents where available.

## Reference implementation

[ReviewStore.cs](ReviewStore.cs) · ReviewStore.Upsert → List → Record

The host checks privileges for every member and protects the state file. A decision closes that version. A request for evidence remains listed until updated evidence arrives. History includes prior versions.

## Target responsibilities for host integration

1. `ReviewReader.List`

   Filter saved proposals by interval and authorized seed set. Recheck every member. Display excerpts, missing evidence and reasons. Keep historic results independent of the rolling detection window.
2. `DecisionWriter.Record`

   Use optimistic concurrency. Save reviewer, timestamp, action, reason and immutable evidence version. Support accept, split, dismiss and request evidence. Reopen changed evidence separately. Never change source items automatically.

## Acceptance tests

Two reviewers edit the same version. Reject the stale write. A dismissed finding stays suppressed only for the same evidence version.

RequestEvidence creates a new pending version. Use the version returned by Record
for the next action. Accept, Split and Dismiss append a resolution after the request.
An unchanged replay of the original upsert preserves the decision. The local lock
covers one store instance. Multi-process deployments need transactional persistence.
