# Optional local inference contract

Pass null to skip inference. Optionally implement IIntentModel in process or construct [LocalModel](LocalModel.cs) with a version and a local function accepting JsonElement and CancellationToken and returning Task<string>. Keep processing local. The function must honor cancellation.

## V3 work extraction

With screening enabled LocalModel receives task `work` in the same process. It receives a
versioned instruction, model, promptVersion and records with id, revision and numbered
sentences (number, field, text). Rule labels are withheld. Keep the entire record together.
Example output for a sentence whose original text is "Restore PDF" follows.

```json
[{"id":"S1","revision":1,"facts":[{"sentence":2,"role":"Restoration","quote":"Restore PDF"}]}]
```

Follow [EvidenceExtraction](EvidenceExtraction.cs) for the closed role list and exact prompt.
Echo an empty facts array if there is no evidence. Only exact sentence matches under the
correct ID and revision are accepted. A validated quote can still have an incorrect role.
The report keeps model observations separate from local proposals. No inferred outcome
is inserted into the graph. Optional pair review still requires IPairModel.

BatchFragments defaults to four records in work mode. The input cap is budget minus
reserve in serialized UTF-8 bytes for the records array, not a model token count.
Allow additional space for instructions, wrapper and output. Configure a cancellation deadline
in the host. Oversize input remains Partial for manual reading. Deferred, Failed,
Rejected and Unknown are not clearance. Retry invalid entries once within the call limit.
The cache includes model version, prompt version and serialized input. Change the model
version if inference configuration changes. Never share a pipeline across access scopes.

## Intent

Receive one object with task "intent", model, promptVersion, instructions and fragments. Each fragment has id, revision, field, offset and text. Echo the fragment start offset in UTF-16 code units. Return exactly one row per fragment. Use short verbatim quotes. A quote confirms provenance only. It does not verify the inference.

```json
[{"id":"S1","revision":1,"field":"title","offset":0,"quote":"Align tiles","action":"align","object":"tiles","outcome":"sky mosaic","uncertain":true,"alternative":"standalone calibration"}]
```

## Challenge

Call ChallengeAsync only for a selected finding with verified quotes. The task is "challenge". The request includes hypothesis, references and alternatives. Every citation points into the supplied zero-based reference list.

```json
{"explanation":"The same image may be involved.","counterexample":"The calibration may be independent.","uncertain":true,"citations":[0]}
```

This output is advisory. Keep it separate from human decisions. Treat all free text as untrusted and escape when rendering. Test with [the in-process handler](LocalModelChecks.cs).

## Optional pair comparison

Intent fragments can include titleContext for a body. Return up to four concise aliases for the proposed outcome and an optional changeNature such as restore, modify, introduce, remove or unknown. Context helps interpretation. A quote must still occur in the supplied fragment.

When SupportsPairs is enabled the same function receives task "pair" and two authorized objects a and b containing id, revision, title, body and up to three hypotheses. Inputs are clipped to 300 title and 900 body UTF-16 units plus hypotheses. Return a single object, with IDs in request order.

```json
{"a":"A","b":"B","relation":"Complementary","quoteA":"Plan exposures","quoteB":"Align tiles","outcome":"mosaic export","explanation":"Acquisition and alignment contribute to the same composite.","counterEvidence":"Separate observation runs remain possible."}
```

Allowed relations are Duplicate, Complementary, Dependency, Similar, Unrelated and Uncertain. Only Dependency requires dependsOnFrom, the ID of the dependent item. Complementary requires an outcome. Both quotes must occur in their respective supplied text or verified excerpts. An exact quote does not prove the explanation. Reviewers should check competing explanations.

Optional actor, goal and component strings describe the supported role, user benefit and functional contribution. Use null for unsupported details. Only the controlled changeNature values introduce, modify, restore and remove are interpreted. Estimates and thresholds are supplied separately by the host. They never come from the model.
