# Phase 06 · Propose coherent groups

Read the [execution guide](execute.md) before editing. Use existing equivalents where available.

## Reference implementation

[Proposals.cs](Proposals.cs) · Proposals.Expand

Require pairwise evidence for the same signal. The greedy search preserves alternatives but can miss subgroups. ReviewStore.Upsert handles versioned deduplication.

## Target responsibilities for host integration

1. `GroupBuilder.Expand`

   Start at each seed and visit strong edges in stable order. Admit a member only if it contributes evidence to a common specific outcome and satisfies the span limit. Reject explicit contradictions. Keep alternatives for ambiguous bridges.
2. `GroupStore.Upsert`

   Deduplicate exact member sets within the same outcome. Preserve overlapping alternatives and two-item proposals. Keep a separate evidence revision. Avoid enumerating every possible subset.

## Acceptance tests

A shares one artifact with B. B shares a different concept with C. Keep the two explanations separate. Changing input order must preserve membership.
