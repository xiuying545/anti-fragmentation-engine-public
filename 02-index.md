# Phase 02 · Index evidence

Read the [execution guide](execute.md) before editing. Use existing equivalents where available.

## Reference implementation

[IncrementalIndex.cs](IncrementalIndex.cs) · IncrementalIndex.Apply → Freeze

Apply replaces affected postings under a process lock. Publish one frozen view per batch. Keep tombstones and issue a newer revision for visibility changes. Statistics are computed on the visible snapshot.

## Target responsibilities for host integration

1. `IndexWriter.Apply`

   Key each document by partition, generation and stable ID. Store revision and field lengths. Ignore replays and older versions. Diff old and new typed terms inside a transaction.
2. `PostingStore.Read`

   Index (partition, generation, kind, value, document). Maintain document frequency once per item, separate title and body frequencies and nonempty field lengths. Update all counts on removal. Batch reads with visibility checks.

## Acceptance tests

Index two items sharing a repeated term. Frequency equals two. Replay, edit one and delete the other. Compare all counts with a clean rebuild.
