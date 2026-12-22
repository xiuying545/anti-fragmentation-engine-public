# Phase 10 · Retain and evaluate

Read the [execution guide](execute.md) before editing. Use existing equivalents where available.

## Reference implementation

[Maintenance.cs](Maintenance.cs) · RetentionJob.Sweep · QualityReport.Measure

The host supplies expiry records, protected IDs and transactional tryRemove. Recheck the lease, retention hold and version inside that callback. Leave review expiry unspecified unless explicitly configured.

## Target responsibilities for host integration

1. `RetentionJob.Sweep`

   Separate temporary inputs, derived features and review records. Configure expiry per class. Default to dry run. Protect active leases, open cases and retained evidence. Delete in bounded transactions with posting and counter updates.
2. `QualityReport.Measure`

   Sample proposals and unmatched items across teams. Track confirmed groups per reviewed group, missed known pairs, truncation, latency and cost. Record denominators and missing labels. Tune on separate time periods.

## Acceptance tests

Repeat a cleanup safely. Preserve retained evidence. Compare counters with a rebuild. Never report perfect recall from reviewed proposals alone.
