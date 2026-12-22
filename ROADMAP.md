# Phase map

Start with [AnalysisPipeline](AnalysisPipeline.cs) and [the integration checks](PipelineChecks.cs). The [execution guide](execute.md) explains how to adapt one phase.

| Phase guide | Source | Entry point |
|---|---|---|
| [Prepare text](01-text.md) | [TextFeatures.cs](TextFeatures.cs) | TextFeatures.Extract |
| [Index evidence](02-index.md) | [IncrementalIndex.cs](IncrementalIndex.cs) | IncrementalIndex.Apply → Freeze |
| [Retrieve candidates](03-retrieval.md) | [CandidateReader.cs](CandidateReader.cs) | CandidateReader.Find |
| [Discover intent](04-intent.md) | [IntentDiscovery.cs](IntentDiscovery.cs) | BatchPlanner.Pack → IntentDiscovery.RunAsync |
| [Compare across batches](05-pairs.md) | [Relationships.cs](Relationships.cs) | Relationships.Merge |
| [Propose coherent groups](06-groups.md) | [Proposals.cs](Proposals.cs) | Proposals.Expand |
| [Challenge a proposal](07-assessment.md) | [Proposals.cs](Proposals.cs) · [ReviewAssessment.cs](ReviewAssessment.cs) | Proposals.Check |
| [Process changes](08-processing.md) | [WorkQueue.cs](WorkQueue.cs) | WorkQueue.Enqueue → Lease → Commit |
| [Record feedback](09-review.md) | [ReviewStore.cs](ReviewStore.cs) | ReviewStore.Upsert → List → Record |
| [Retain and evaluate](10-maintenance.md) | [Maintenance.cs](Maintenance.cs) | RetentionJob.Sweep · QualityReport.Measure |
