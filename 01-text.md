# Phase 01 · Prepare text

Read the [execution guide](execute.md) before editing. Use existing equivalents where available.

## Reference implementation

[TextFeatures.cs](TextFeatures.cs) · TextFeatures.Extract

Pass plain text from a trusted decoder. Example masking preserves UTF-16 offsets. Repeated lines are blanked. Explicit identifiers supplement the sample patterns.

## Target responsibilities for host integration

1. `TextReader.Read`

   Accept plain title and optional body. Decode structured inputs in a source adapter. Preserve separate fields and offsets before cleaning. Redact secrets before storing excerpts.
2. `FeatureBuilder.Extract`

   Normalize Unicode Form KC and lowercase invariantly. Preserve artifact identifiers before splitting punctuation. Count distinct typed words and adjacent phrases within a sentence. Keep negation and action terms. Emit sparse-text warnings.

## Acceptance tests

A blank body retains a usable title. Repeated headers do not create phrases. Preserve the difference between enable and do not enable.
