# Phase 08 · Process changes

Read the [execution guide](execute.md) before editing. Use existing equivalents where available.

## Reference implementation

[WorkQueue.cs](WorkQueue.cs) · WorkQueue.Enqueue → Lease → Commit

Use a private file per partition. DrainAsync uses two-minute leases. Call Renew from long-running handlers. Requeue impacted neighbors with a higher work revision. Hosts provide scheduling, cancellation and recovery of failed jobs.

## Target responsibilities for host integration

1. `WorkQueue.Lease`

   Persist input revision, stage, attempts, lease expiry and next retry UTC. Use atomic claims and a bounded worker pool. Check cancellation between pages and renew leases for long calls.
2. `Worker.Commit`

   Reject stale writes with revision and lease checks. Commit output and stage progress together. Retry transient faults with capped backoff. Revisit affected neighbors on edits, deletes and visibility changes.

## Acceptance tests

Crash after claim, resume after expiry, then submit the old result. Only the latest lease may publish. A model outage leaves lexical processing available.
