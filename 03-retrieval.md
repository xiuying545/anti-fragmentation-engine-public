# Phase 03 · Retrieve candidates

Read the [execution guide](execute.md) before editing. Use existing equivalents where available.

## Implementation order

1. **WindowPlanner.cs** — `WindowPlanner.Select`

   Use a fixed UTC snapshot. For each seed, include items created within 168 hours on either side, capped at the snapshot. Retrieve across permitted teams. Keep a configurable 14-day expansion for explicit evidence.
2. **CandidateReader.cs** — `CandidateReader.Find`

   Use postings for up to 12 rare words, 8 phrases and 10 identifiers. Drop self, stale revisions and duplicates. Cap postings per key, return truncated coverage and log aggregate counts only. Rank as detailed below.

## Acceptance tests

Include a second team exactly seven days away. Exclude seven days plus one second. Exercise month boundaries, denied items, empty text, tied scores and a very common term.

## Production ranking recipe

The compact [example](Engine.cs) uses simpler overlap scoring. For a larger index use these independent ranked lists.

1. For each distinct query word and field compute IDF = ln(1 + (N - df + 0.5)/(df + 0.5)). Use visible nonempty field count N and its matching field frequency df. Skip empty fields and zero averages.
2. Multiply IDF by tf × 2.2 / (tf + 1.2 × (0.25 + 0.75 × length / averageLength)). Sum title contributions at weight 2.5 and body at 1. Query selection weights do not apply again.
3. Rank exact identifier hits separately by specificity. Rank phrase hits by distinct matched phrases. Ignore empty channels. Keep at most 20 hits per channel. Use ordinal stable IDs to break ties.
4. For each item sum 1 / (60 + one-based rank) over present lists. Keep 15 results with evidence and truncation flags. A rank of 1 and 3 gives about 0.03227. This orders candidates only.
5. Validate a synthetic large posting list with a configured cap. Verify bounded reads, one batch per channel per page, and no full pairwise scan. Track missed labeled pairs when tuning caps.

If two items share no terms, references or identifiers, forward their eligibility to Phase 4 independently. Never manufacture an edge from a shared date.

## Working reference

Run `dotnet run --project Engine.csproj -c Release` with .NET 8. No third-party references are required. The [test driver](Program.cs) runs the legacy checks and [retrieval checks](RetrievalChecks.cs).

```csharp
using AntiFragmentation;

var now = DateTimeOffset.UtcNow;
var rows = new VersionedItem[] {
    new(new Item("S1", "Optics", now.AddDays(-10), "Schedule exposures", Anchor: "sky-27"), 1, true),
    new(new Item("S2", "Compute", now, "Align tiles", Anchor: "sky-27"), 1, true)
};
var reader = new CandidateReader(new SnapshotIndex(rows, now));
var result = reader.Find("S1");
Console.WriteLine(result!.Hits.Single().Evidence.Single().Extended); // True
```

## Integration order for coding assistants

1. Inspect the host's .NET target, namespaces, text analyzer, typed postings, permission boundaries, revision handling and test setup. Keep the legacy [Engine](Engine.cs) API for existing consumers. Do not call its simple Find method as a substitute for ranked retrieval.
2. Adapt [WindowPlanner.cs](WindowPlanner.cs) and [CandidateReader.cs](CandidateReader.cs). Map the records and IRetrievalIndex contract in [RetrievalIndex.cs](RetrievalIndex.cs) to local equivalents. Reuse the existing analyzer and storage. SnapshotIndex is a small plain-text example with Unicode letter and number runs and explicit case-sensitive artifact IDs. Do not rebuild it per seed.
3. Bind one reader to a consistent access scope, index generation and as-of instant. Supply source-qualified IDs and current revisions as of that instant. Resolve revocations and deletions before filtering by creation time. Seed selection can be narrower than the authorized candidate pool. Never accept visibility flags from client input.
4. GetSeed returns null for inaccessible or missing seeds. Preload scoped statistics with the seed. For each channel batch all selected terms into one Read operation. Join to the authorized current revision, use an inclusive time range, exclude the seed and deduplicate per term and item before limiting. Order each term by creation time then ordinal ID. Fetch cap + 1 per term and set HasMore from the extra row. Return at most cap. Check cancellation and invalidate mixed snapshots.
5. Field counts use nonempty word fields. Df includes the seed once and counts documents across both fields. TitleDf and BodyDf count their respective fields separately. Identifier Df uses all visible items. Cache aggregate properties to avoid database calls inside scoring loops.
6. Return matched keys, ranks, limits and revisions only to authorized callers. Recheck access on display. Evidence is a search explanation, not a source quotation. Keep separate source spans if later phases need exact excerpts. Emit aggregate counters only.
7. Run the checks against the local adapter, including one read per active channel and permission revocation. Report gaps. Do not implement later phases.

### Limits

Only identifiers use the longer window. Set ExtendedDays equal to Days to disable it. Capped lists favor earlier items and may miss recent ones. RowsVisited counts returned postings scored or inspected, excluding lookahead and index construction. Snapshot construction processes every authorized input once and sorts posting lists. Production latency depends on storage, permissions and query plans. Rank fusion does not guarantee that an identifier-only hit survives the final limit.
