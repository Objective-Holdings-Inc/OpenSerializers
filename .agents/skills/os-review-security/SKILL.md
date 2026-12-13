---
name: os-review-security
description: Security review of MSBuild targets, generated source, path handling in the task, and any parser of untrusted input in this repo. Runs on a different model from the quality review.
---

# Security review

Run on the strongest available model, and always for changes to: the MSBuild task and targets
(path resolution, `Compile` items, output directory), the discovery walk of untrusted source
text, generated C# written to `obj/`, packing of task assemblies, and any parser of input that
is not the consumer's own compilation.

Check: a path from MSBuild properties cannot escape the project or intermediate output and a
symlink cannot widen them; generated source contains only type names from the compilation, never
secrets or machine paths; a parser refuses malformed input rather than guessing; secrets never
appear in logs, errors, reports or test fixtures; no stringly-typed security decision. A finding
names the input that triggers it, with a concrete fix. Findings, rounds and merging: `AGENTS.md`,
"Findings are fixed, not deferred".
