# Architecture

A fragment is a piece of work that may belong to a larger outcome. Many divisions of work are intentional. Surface evidence and let a person interpret it.

## Boundaries

Use a stable (source, item ID) key inside an access partition. A seed is the starting item. The candidate pool contains all visible items across allowed teams. Restrict reads before counting, ranking or packaging text for inference. At display time, recompute or withhold any group affected by a permission change. Never expose hidden counts through explanations.

## Two independent paths

1. Deterministic retrieval uses a typed inverted index over title, body and explicit references. Compare dates relative to each seed, including across calendar boundaries.
2. Optional semantic discovery reads eligible items even when retrieval found nothing. It proposes intents with quoted evidence. Accept a concept tag only after validating the source and the proposed mapping.

Merge versioned evidence by ordered item pair. Assess relationships before forming groups. A proposal retains member roles, contradictory facts and missing information. Review decisions attach to immutable versions. Processing and review run on independent schedules.

## Contracts

| Record | Required values |
|---|---|
| Item | Partition, source, ID, revision, created UTC, title |
| Evidence | Item key, revision, field, span, method, algorithm version |
| Pair | Two distinct keys, input revisions, signals, limitations |
| Proposal | Sorted members, common outcome, supporting evidence, counterexamples |
| Decision | Proposal revision, action, reason, actor, time |

An unavailable model, missing text or truncated retrieval limits coverage. Never interpret these conditions as a clean result. The pipeline uses a scoped index view and quoted fragment evidence. The legacy demo uses simple string keys. Production adapters own persistence, access controls and provenance.
