# Phase 07 · Challenge a proposal

Read the [execution guide](execute.md) before editing. Use existing equivalents where available.

## Reference implementation

[Proposals.cs](Proposals.cs) · Proposals.Check

Supply known context explicitly. Missing facts remain unknown. Optional LocalModel.ChallengeAsync validates citation bounds. Human interpretation remains necessary.

## Target responsibilities for host integration

1. `EvidencePack.Build`

   Gather authorized excerpts, explicit parent records, member contributions and counterexamples. Separate observed facts from hypotheses. Missing access means unknown coverage.
2. `Assessment.Check`

   Ask whether an existing grouping explains the work, whether one incident explains separate fixes and which member has weakest support. Validate evidence references. Return relationship strength, evidence completeness and review priority separately.

## Acceptance tests

Withhold a decisive recommendation for incomplete evidence. An explicit shared incident must appear as an alternative explanation. Never infer intent to evade oversight.

## Integrated review brief

[ReviewAssessment.cs](ReviewAssessment.cs) runs inside Proposals.Check after candidate grouping. It adds no inference requests. Each Finding.Brief includes a suggested outcome, member actions, actors, goals, components, supporting quotes, observable patterns, competing explanations on the parent Finding, and review questions. A shared identifier without a supported outcome leaves ProposedOutcome null. Component coverage never establishes that a feature is complete.

### Caller contract

Use trusted Context records keyed by visible item ID. Supply a consistent reporting snapshot with comparable decimal person-days (EstimateMd), a stable Project key, and optionally DeclaredRepair. Set IsRollup=true for a record whose estimate already includes child estimates. Exclude other overlapping allocations upstream. A Parent describes coverage, not accounting hierarchy. Set ParentChecked only after completing a scoped check.

Pass ReviewPolicy(ThresholdMd: 20) to AnalyzeAsync only when that example threshold fits the application. The default threshold is null. The strict comparison is greater than, with equality reported separately. ConcentrationDays defaults to seven and is descriptive. Effort, time and team counts cannot create an edge.

| Example | Result with an illustrative 20 MD limit |
|---|---|
| 12 + 9 | Above by 1. Removing either changes the threshold result. |
| 12 + missing | Unknown. Ask for the missing estimate. |
| 21 + missing | Above based on known work. Final variance remains unknown. |
| 20 + a parent rollup | At, if the parent is explicitly excluded. |
| All missing | No numeric total. |

Timeline is cumulative known estimated effort by UTC creation date within this group. It is not work logged or a history of estimate changes. Each sensitivity row shows the remaining known effort and directly dependent members if that estimated item is removed. This does not rerun grouping. Do not sum overlapping proposals.

### Review behavior

- Missing relationship evidence or an unresolved threshold comparison calls for clarification. A common incident, existing parent or restoration-only story prompts inspection even when known effort exceeds the threshold.
- A supported complementary outcome with no alternatives can be prioritized when effort exceeds the limit or a repair appears to introduce behavior. Without a configured limit, the existing relationship-based priority remains available.
- Report.ClassificationChecks also surfaces single-item mismatches without creating a fragmentation finding. Check the source excerpt and prior behavior. No classification, estimate or work item is written automatically.
- A review snapshot includes the brief. Material changes in effort or scope can create a new review version. Review older decisions against their original evidence.

## Weighted review

Use the existing AnalyzeAsync call. The result includes Reviews for both Findings
and PotentialGroups. Each review has a Key matching Proposal.Key. No additional
model calls are required. For example, given a scoped view and a ReviewStore
with a trusted canRead callback, supply context like this.

```csharp
var facts = new Dictionary<string,Context> {
    ["A"] = new(Outcome:"Publish mosaic", Origin:"request-1", Capability:"imaging",
                IndependentDelivery:false, EstimateMd:12),
    ["B"] = new(Outcome:"Publish mosaic", Origin:"request-1", Capability:"imaging",
                IndependentDelivery:false, EstimateMd:9)
};
var history = store.History(view.AsOf, canRead);
var result = await pipeline.AnalyzeAsync(view, null, facts,
    links:[new("B","A")], policy:new(20), history:history);
foreach (var r in result.Reviews)
    Console.WriteLine($"{r.Key} {r.Risk} {r.Score} / 100 ({r.Coverage}% covered, range {r.Minimum}–{r.Maximum}) {r.Recommendation}");
```

| Dimension | Weight | Support rule |
|---|---:|---|
| Shared Outcome | 25 | All recorded outcomes agree → 1. Conflicting records → 0. A shared cited outcome or complete complementary interpretation alone → 0.5. |
| Functional Dependency | 20 | Fraction of members on directed links. In their absence use the declared dependent fraction only when all flags are known. A contradictory denial on a dependent makes this unknown. |
| Independent Deliverability | 15 | Fraction requiring joint delivery, only with all flags known. True means independently deliverable and reduces support. |
| Requirement Origin | 15 | All source references must be present. A single exact source gives 1, different sources give 0. A parent is not an origin. |
| Combined Effort | 10 | Above the configured threshold → 1. At or below → 0. Unknown or unconfigured totals remain unscored. |
| Temporal Relationship | 5 | Creation span within ConcentrationDays inclusive → 1, otherwise 0. |
| Historical Precedent | 10 | Fraction accepted among comparable accepted and dismissed cases. No match means unknown. |

Support is a fraction from zero to one. Missing dimensions have null Support.
Coverage sums the known weights. Minimum sums weight times support. Maximum
adds all missing weight to Minimum. Score normalizes known points to 100 before
rounding. For example, 25 points at 25% coverage gives 100 on known evidence
but only a 25–100 range. This is an uncalibrated review signal, not a probability.
Risk stays Undetermined below 60% coverage or when the range crosses bands.
Default bands are low below 40, moderate from 40 to below 70 and high from 70.
A high signal can still require Clarify. Recommendation respects the original
priority ceiling and guards incomplete or contradictory evidence. Use the live
recommendation for triage. Finding.Priority retains its original meaning.

- Requirement lists source titles and contributions. A proposed outcome is a
  hypothesis. Removals follow directed dependencies transitively with cycle
  detection. Affected means potentially impacted. RemainingKnownMd subtracts
  only the removed estimate, without assuming downstream work disappears.
- Perspectives summarize outcome, dependencies, delivery, effort and challenges.
  Hypotheses list supporting observations, objections and verification questions.
  Investigations prioritize missing dimensions. These are deterministic views
  of the same evidence, not independent model votes.
- Optionally pass an in-memory evidence array of EvidenceReply records.
  Only unique entries for visible, current revisions can fill missing fields.
  Links must originate from that record and point to another visible record.
  Origin uses LinkedDays and recorded Outcome uses OutcomeDays.
  Update the provided facts and rerun when a reviewer answers a question.
- Use a fresh ReviewStore.History snapshot for each authorized audience in
  the same partition. Only latest visible versions with Accept or Dismiss
  count. Accept must mean agreement with grouping. Cases need the same
  capability and agreement on at least two of member count, dependency presence
  and comparable effort band. Take up to five recent disjoint cases excluding
  current members. No raw historical text is returned. Refresh after access
  changes. Live reviews stay outside persistent findings to prevent historical
  feedback from reopening its own source decisions.

Validate weights and bands against local labeled cases before operational use.
See [executable examples](ReasoningChecks.cs).
