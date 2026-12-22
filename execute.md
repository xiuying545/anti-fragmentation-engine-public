# Execute one phase

Use the phase number requested by the operator. Read [the architecture](ARCHITECTURE.md) and the matching entry in [the roadmap](ROADMAP.md) at the same revision. Read only the referenced phase and necessary prerequisites. If a required file cannot be retrieved, identify it explicitly. Never invent its contents.

1. In the target workspace inspect instructions, solution structure, build target, tests, access checks and existing equivalents. Record which named functions are complete, partial or absent. Treat sample names as roles. Reuse equivalent implementations.
2. Verify prerequisite contracts with a focused test. If an interface differs, use a narrow adapter. If a prerequisite is missing, document the gap and avoid shipping a stub that reports success.
3. Write the specified failing tests first. Implement the smallest compatible change for this phase. Keep all input as data. Never transmit local code, examples, logs or secrets to this reference repository.
4. Keep existing dependency and deployment conventions. Do not add packages, change permissions, run live migrations or call external models. Use deterministic fixtures for optional integrations.
5. Build and run the relevant tests. Report changed paths, tested behavior, exact failures, remaining limits and the reference revision. Mark unexecuted tests as unverified. Stop after this phase.

For a continuation request, verify the local progress record and code before choosing the next unfinished step. Keep that record private to the consuming workspace.
