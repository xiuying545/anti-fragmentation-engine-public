# Anti-Fragmentation Engine

Which separate work items might contribute to one outcome? An observatory schedules exposures, aligns tiles and publishes a composite image. Three teams can describe those steps in very different words. This .NET 8 reference explores how to identify a possible connection and how to challenge it.

## Run the offline checks

```sh
dotnet build Engine.csproj -c Release -warnaserror
dotnet run --project Engine.csproj -c Release --no-build
```

The console harness uses synthetic records, an in-memory function and temporary state files. It needs no third-party packages, external model, credentials or database.

## V3 · Read the change before comparing records

Use `new AnalysisPipeline(ScreeningConfig.Load())` to enable V3. Copy
[screening.json](screening.json) with the application. The project already does this on build.
The parameterless constructor keeps the full analysis baseline for measurement.

```csharp
var engine = new AnalysisPipeline(ScreeningConfig.Load());
var report = await engine.AnalyzeAsync(view, null, context, policy: new ReviewPolicy(10));
foreach (var route in report.Screening!.Routes)
    Console.WriteLine($"{route.Id} {route.Kind} {route.Action} {route.Reading?.Question}");
```

The limit is illustrative. Supply comparable estimates and an appropriate policy.
Pass Context.DeclaredKind as Repair, Feature, Maintenance, Enhancement, Configuration or
Investigation. DeclaredRepair also accepts the existing boolean signal.

1. [WorkReading](WorkReading.cs) evaluates the title and the entire description separately.
   Route.Reading keeps source passages with UTF-16 offsets, proposed changes, title and body
   categories, and one clarification question. A change is a rule hypothesis, not a verified fact.
   A weak repair verb and an expected result alone cannot establish previous support.
   Distinct clauses can carry different changes. Check exclusions and NeedsConfirmation before
   relying on the change list. Roles and conditions require human confirmation.
2. Show RuleAlerts, RegistrationAlerts and ClassificationChecks independently of Findings.
   Review routes flag local concerns including conflicting declarations and scope changes.
   Provisional means title-only evidence. Clarify indicates insufficient context. Low and
   Local skip optional inference. Continue indexing all authorized records regardless of route.
3. Batch selects ambiguous work. Group routes eligible pairs. Deep requests manual analysis
   via deepAnalyze. Time alone cannot create a pair. Inspect Screening.LimitedIds for truncation.
   Pair scores prioritize comparisons and never prove that work belongs together.
4. For in-process evidence extraction pass a LocalModel implementing the [work contract](intent.md).
   Set extractionCallLimit to bound calls including retries. Pair inference has a separate
   pairBudget. For deterministic offline use, pass null. A plain IIntentModel without
   IWorkEvidence uses fragment inference. Select the correct adapter when comparing results.
5. Pass chronological corrections to AnalysisPipeline.Feedback(report.Screening!, corrections).
   Persist them in the authorized host. Version rules when changing weights and recreate the
   pipeline. Clear caches on revocation and use a separate instance per scope. Feedback does
   not modify rules or train a model.

Run [the V3 checks](WorkReadingChecks.cs) before rollout. Negation, reference resolution,
abbreviations and multilingual text remain heuristic. Audit a sample of skipped records.
Measure accuracy and inference cost on labeled examples before changing thresholds.

## Start here

- [Phase map and source files](ROADMAP.md) · [Agent execution guide](execute.md)
- [Architecture](ARCHITECTURE.md) · [Local inference protocol](intent.md)
- [End-to-end example](PipelineChecks.cs) · [Ranking checks](RetrievalChecks.cs)

## Minimal use inside the project

```csharp
using AntiFragmentation;

var now = DateTimeOffset.UtcNow;
var index = new IncrementalIndex("observatory", 1);
index.Apply(new(new Item("A", "Optics", now, "Plan exposures", Anchor:"sky-27"), 1, true));
index.Apply(new(new Item("B", "Compute", now, "Align tiles", Anchor:"sky-27"), 1, true));
var view = index.Freeze(now);
var pipeline = new AnalysisPipeline(ScreeningConfig.Load());
var report = await pipeline.AnalyzeAsync(view, null, new Dictionary<string,Context>());
foreach (var finding in report.Findings)
    Console.WriteLine($"{finding.Proposal.Signal} / {finding.Priority}");
```

The artifact connects the two items. Without model evidence or context, the priority is Clarify. Pass an implementation of IIntentModel to enable independent semantic discovery. Use the optional challenge pass only on selected groups.

## Scope and limitations

All ten phases have reference code. The original Engine is a standalone overlap demo. Start new integrations with AnalysisPipeline. It runs analysis on a supplied snapshot. The caller schedules work, persists selected findings, supplies access checks and executes retention callbacks. No production server or model is bundled.

- Isolate each permission scope, analyzer generation and cache. Supply trusted visibility and monotonic revisions including revocations. Rebuild on permission changes and stop serving old snapshots.
- The memory index updates changed documents. Freezing and analyzing a snapshot still touches the full visible corpus. Keep snapshots bounded and use a storage adapter for large datasets.
- Masks cover a few sample patterns only. Sanitize inputs at the source. Use protected storage for local JSON. One process and one live instance per state file. Use transactional storage for multi-instance deployments.
- Exact outcome labels can miss paraphrases. A shared label or artifact is a hypothesis. Reviewers verify all findings. No source edits or automatic decisions.

## Relationship checks in the existing pipeline

Pass null for fully deterministic analysis. Optional local inference uses a function in the same process. See [example](LocalModelChecks.cs). Supply preloaded facts via the optional evidence array. No endpoint or lookup service is used.

```csharp
var report = await pipeline.AnalyzeAsync(view, null, context, ct: cancellationToken);
```

A pair budget controls new comparisons per analysis, separately from intent batches. Outputs are proposals. Search candidates can still be missed when text, aliases, artifacts, and neighbors provide no useful connection. Offline fixtures test control flow, not prediction accuracy.

## Outcome and effort review

Use the [review brief guide](07-assessment.md) for effort coverage, parent checks, alternative explanations and single-item classification checks. The following continues the minimal example above with fictional inputs.

```csharp
var facts = new Dictionary<string, Context> {
    ["A"] = new(EstimateMd:12, Project:"North", ParentChecked:true),
    ["B"] = new(EstimateMd:9, Project:"South", ParentChecked:true)
};
var assessed = await pipeline.AnalyzeAsync(view, null, facts, policy:new ReviewPolicy(ThresholdMd:20));
var review = assessed.Findings.Single().Brief!;
Console.WriteLine($"{review.Effort.KnownMd} MD / {review.Effort.Status}");
foreach (var question in review.Questions) Console.WriteLine(question);
```

The known estimate is above the illustrative limit. Without semantic evidence, the shared artifact still requires clarification.

## Review indirect evidence

Use the same AnalyzeAsync call. Display report.PotentialGroups separately from
report.Findings. Never sum across overlapping suggestions.

```csharp
foreach (var trail in report.PotentialGroups)
{
    var brief = trail.Brief!;
    Console.WriteLine(brief.ProposedOutcome ?? "Confirm the shared result");
    Console.WriteLine($"{brief.Effort.KnownMd} MD ({brief.Effort.Status})");
    foreach (var question in brief.Questions) Console.WriteLine(question);
}
```

- A connected set of 3–20 items spanning at most 90 days can trigger a separate
  Clarify review through dependency or complementary edges. The 90 days apply
  to groups of existing edges by default. Skip
  oversized sets, conflicts, duplicates and sets already covered as a whole.
- A shared goal must occur inside each supporting quote (8–160 characters).
  It can suggest a comparison across different step outcomes. A chain names
  a proposed goal only when exactly one is supported by every member.
  A matching phrase does not establish a common requirement.
- Edges expose Deferred for budget, invalid, unavailable or uncertain results.
  Original outcome evidence remains available at reduced confidence. Hints
  alone remain graph-only. Within an evidence tier, prioritize two known
  non-rollup estimates individually below but jointly above the configured limit.
- Effort.PossibleDuplicates lists both sides withheld from the estimate
  until reconciled. A missing total means unknown, never zero.
- One additional intent request per batch can recover missing, malformed or
  ambiguous entries. A malformed envelope retries the entire unresolved set.
  Inference failures stay pending. Use a new prompt version after upgrading
  the adapter and clear any old cached interpretations.

See [offline regression cases](RecoveryChecks.cs). They test behavior with
synthetic inputs, not accuracy on real records.

## Weighted review

Read [the seven dimensions and examples](07-assessment.md#weighted-review).
The existing pipeline returns one live analysis in `report.Reviews` per
strict or indirect proposal. Match by `Proposal.Key`. Present coverage and
the range alongside the score. Review recommendations never change source items.

## Cross-period review and audit

Run the offline checks with the two commands at the top of this file. RegressionChecks.cs
covers the window boundaries, conflict handling, evidence lifecycle and concurrency.

```csharp
var policy = new ReviewPolicy(ThresholdMd: 10, ConcentrationDays: 7,
    OutcomeDays: 30, LinkedDays: 90);
var report = await pipeline.AnalyzeAsync(view, model, context, links, policy: policy);
```

The threshold is an example. The host supplies a snapshot covering the required history.
OutcomeDays controls model outcomes and recorded outcomes. LinkedDays controls dependencies,
request origins, matching acceptance references with the same recorded outcome, and chains.
Both are inclusive elapsed days. Require 1 <= OutcomeDays <= LinkedDays <= 3650.
ConcentrationDays only describes timing. Lexical retrieval retains its own short window.
Use stable scoped identifiers for Origin and AcceptanceRef. Leave unknown fields null.
Avoid generic values such as "N/A" that could join unrelated records.

One analysis presents one finding per exact member set. Inspect edge signals for other
explanations. Within one access partition the sorted member IDs identify a case. Changing the
primary signal creates an evidence version under the same case. Legacy keys remain
readable. Use the key and version returned by Upsert when recording a decision.
A proposed outcome that differs from a supplied outcome requires clarification,
including possible aliases. No synonym equivalence is assumed.
Opposite extracted actions on the same object require clarification. This finite vocabulary
cannot detect arbitrary negation. Independent delivery challenges a consolidation.
At least three eligible estimates in [90%, 100%) of a configured limit trigger a question
only when complete combined work exceeds the limit and every estimate is below it.
These heuristics require validation against labeled data before operational use.

Use Reviews for the final recommendation and read the coverage and evidence alongside it.
The score is a weighted summary of observed evidence. It has no probability calibration.
Use a single ReviewStore instance per file and access partition. RequestEvidence returns a new
version. Refresh the review, then submit the resolution with the returned version and reason.
The original request remains in history. Concurrent resolutions compete for the same version.
The host must enforce identity, validate supporting material and authorize each member.

## Effort checks before AI

For immediate warnings run this at ingestion and after actual effort or estimate changes.
Persist the result before invoking optional inference so a failed provider cannot
prevent display. Use an authorized snapshot and trusted context from the same revision.

```csharp
var limits = new ReviewPolicy(ThresholdMd: 10m, EffortWindowDays: 7);
var alerts = EffortRules.Evaluate(view, context, limits);
```

The numbers are examples. Configure the applicable limit for each policy scope.
The combined pipeline also returns Report.RuleAlerts after merging local facts.
Keep alerts visible independently of Findings, model scores and reviewer recommendations.
These are nonblocking prompts for review. They never modify input records or establish intent.

| Code | Meaning |
|---|---|
| MD_ESTIMATE_OVER / MD_ACTUAL_OVER | A single item exceeds the limit, including a rollup evaluated on its own |
| MD_ESTIMATE_COMBINED_OVER / MD_ACTUAL_COMBINED_OVER | Peak known work on at least two positive non-rollup items sharing a trusted Origin exceeds the limit |
| MD_ESTIMATE_POTENTIAL_OVER / MD_ACTUAL_POTENTIAL_OVER | Shared parent with incomplete origin data. Verify the peak and exclude copies before counting. |
| MD_ESTIMATE_MISSING | A non-rollup item has no estimate |
| MD_ESTIMATE_INVALID / MD_ACTUAL_INVALID | Negative input needs correction and is excluded from totals |
| MD_LIMIT_UNSET | No threshold was provided. Overages have not been evaluated |

Use decimal person-days for EstimateMd and optional ActualMd. Equality is allowed.
Supply cumulative actual work per item, never add it to its estimate. Zero is valid.
Origin must identify one original request across the authorized scope. Resolve duplicate
allocations upstream. A project or group name alone is insufficient. Windows use item
creation times, inclusive of the endpoint, not actual effort dates. Each metric returns only
its highest combined window per origin, with the earliest peak winning ties.
Incomplete totals may still exceed the threshold. Missing actual data gives no assurance
that actual work is within the limit. See EffortRuleChecks.cs for the synthetic cases.

## Registration checks without AI

Call RegistrationRules.Evaluate(view, context, policy) on the authorized snapshot
before optional inference. AnalyzeAsync also returns Report.RegistrationAlerts.
Display these alongside RuleAlerts even if there are no model findings.
Include retained registrations within the desired window to compare across imports.

| Code | Evidence |
|---|---|
| DUPLICATE_CANDIDATE | Different item IDs with equal normalized nonempty title and description of at least 12 characters |
| POSSIBLE_DUPLICATE | Equal informative titles (at least six letters or digits) with short or template bodies. Verify before grouping. |
| REPEATED_DESCRIPTION | Same normalized body of at least 40 characters including at least 24 letters or digits |
| RELATED_ITEMS | Common original request, common parent, or a shared title stem with distinct numbered parts or technical components |

Text uses Unicode Form KC, invariant lower case and collapsed whitespace. Numbers and
negations are retained. Distinct IDs are required. Text uses OutcomeDays (30 by
default), references use LinkedDays (90 by default), measured by creation date.
Use scoped request and parent IDs. Common form prompts and identical descriptions under five or more distinct titles are suppressed as standalone description signals. This heuristic may miss real copies. Review the original text.
The strongest code for an identical set appears once with all supporting reasons.
Partially overlapping sets can appear separately. Import time, batch size and group
alone never trigger these rules. Warnings never merge items or change MD totals.
Reconcile potential copies before relying on aggregate effort.
