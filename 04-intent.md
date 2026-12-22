# Phase 04 · Discover intent

Read the [execution guide](execute.md) before editing. Use existing equivalents where available.

## Reference implementation

[IntentDiscovery.cs](IntentDiscovery.cs) · BatchPlanner.Pack → IntentDiscovery.RunAsync

Use the [in-process function](LocalModel.cs) or implement IIntentModel locally. The [data contract](intent.md) operates per field fragment. Supply a model-aware cost function. Clear the per-scope cache on access changes and expiry.

## Target responsibilities for host integration

1. `BatchPlanner.Pack`

   Group by permitted access scope. Pack pending items within a configured token budget including output reserve. Split large bodies at sentence boundaries. Process items independently of lexical hits.
2. `IntentReader.Validate`

   Use a local implementation or a fake. Require item ID, revision, proposed outcome, action, object, evidence and uncertainty. Verify every quote in the supplied field. Reject fabricated IDs and quarantine malformed responses. Cache per item revision, model and prompt version.

## Acceptance tests

Two differently phrased items can propose the same outcome. A title containing commands is treated as data. Model outage leaves intent pending.
