# Phase 05 · Compare across batches

Read the [execution guide](execute.md) before editing. Use existing equivalents where available.

## Reference implementation

[Relationships.cs](Relationships.cs) · Relationships.Merge

Pass validated hypotheses only. Exact normalized outcome labels provide separate bounded buckets. Explicit conflicts veto positive signals. Uncertain hypotheses are excluded from semantic matching.

## Target responsibilities for host integration

1. `PairBuilder.Merge`

   Generate candidates from shared validated concepts, specific artifacts and explicit links in addition to text. Use one canonical ordered pair per partition. Union evidence and retain its origin. Recompute when either revision changes.
2. `RelationJudge.Classify`

   Separate duplicate, complementary, dependency, similar, uncertain and unrelated. Require an outcome plus distinct contributions for complementary. Shared time or team alone is insufficient. Preserve contradictory excerpts.

## Acceptance tests

Place related items in different batches and reverse processing order. Expect one pair. Separate two repairs sharing a generic component.

## Integrated candidate review

- Relationships.Merge adds outcome aliases within OutcomeDays and shared object hints within up to seven days. A hint alone cannot create a proposal. Explicit Link(From,To) means From depends on To. Edge.DependsOnFrom preserves direction independently of sorted endpoint IDs.
- AnalysisPipeline.Investigate considers up to eight directly connected neighbors per qualifying hub and probes possible missing links within fourteen days. A two-hop path alone never merges groups. Explicit conflicts veto inference.
- If the model implements IPairModel and enables SupportsPairs, compare strongest candidates first. Budget is 12 new attempts by default. Cache successful responses per model, prompt, revisions and input within the scoped pipeline. ClearCache clears both caches. Keep one pipeline per authorized partition.
- A rejected response, timeout or exhausted budget leaves uncertainty. A shared artifact may still produce a reviewable suggestion. Graph.LimitedIds confines incomplete coverage to affected members. Valid fragments survive bad siblings. Unresolved entries receive one retry. Inference failures stay pending.
- Proposals.Expand requires pairwise support for the same label. An identical artifact group is suppressed when a verified group contains exactly the same members. Explicit counterevidence is included in the review.

See [checks](PipelineChecks.cs) and [the local contract](intent.md). Validate on labeled examples before changing review thresholds.
