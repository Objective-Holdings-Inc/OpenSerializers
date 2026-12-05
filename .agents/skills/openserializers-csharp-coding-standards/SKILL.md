---
name: openserializers-csharp-coding-standards
description: Authoritative C# standards for OpenSerializers. Copied on 2026-12-04 from the owner's internal C# coding standards (private reference) and adapted to this repository. USE FOR any .cs write/edit: naming §0, var, CT last on async code, csharpier.
invocable: false
---

# OpenSerializers C# Coding Standards

Provenance: copied on 2026-12-04 from the owner's internal C# coding standards (a private reference) and adapted to this repository. Naming §0 is binding here. Rules that only made sense for the owner's other applications (their database, their hub framework, their test framework, their tooling) are not part of this copy; this repository is a build-time generator (an MSBuild task and a discovery library) plus the small AOT-compatible runtime package `OpenSerializers.Json`, tested with TUnit and its built-in assertions.

This skill merges the general modern C# practices with the owner's rules for var usage, collection expressions, analyzer hygiene, token handling in async code, csharpier and builds.

**This is the authoritative skill for C# in this repo.**

## When to Use

**ALWAYS** for ANY writing, editing, or refactoring of C# code (\*.cs files) in this repository.

Use before you write code. Re-read before edits.

See also:

- `AGENTS.md` (the binding contract) and `DESIGN-LOCK.md`
- `.editorconfig` for the analyzer and naming rules
- the source-generated logging and source-generated regex rules below (§12 and §13)

## Core Mandates (do it right the first time)

### 0. Naming is C# standards — hard-coded (never invent, never "discover from warnings")

**Language = C#. Use Microsoft C# / .NET Framework Design Guidelines naming. Do not use Dart, Java, or Python naming in C#.**

| Kind                                                         | Style                         | Examples († marks an illustration)                    |
| ------------------------------------------------------------ | ----------------------------- | ----------------------------------------------------- |
| Namespaces, types, methods, properties, events, enum members | **PascalCase**                | `DiscoveredRoot`, `DiscoveryResult`                   |
| Interfaces                                                   | **I** + PascalCase            | `IRootSource` †                                       |
| Type parameters                                              | **T** + PascalCase            | `TContract` †                                         |
| Locals, parameters                                           | **camelCase**                 | `outputPath` †                                        |
| Private **instance** fields                                  | **\_camelCase**               | `_writer` †                                           |
| **static readonly** (any accessibility)                      | **PascalCase**                | `Utf8NoBom`, `Format`                                 |
| **const** (this repo only)                                   | **SCREAMING_SNAKE**           | `DATA_CONTRACT` — **const only**, not static readonly |
| Async methods                                                | PascalCase + **Async** suffix | `LoadAsync` † (no async API here today)               |

**Forbidden in C#:**

- `UTF8_NO_BOM`, `FORMAT` on **static readonly** or methods — that is not C#. PascalCase only for static readonly.
- snake_case methods/types, lowerCamelCase types, Dart-style file names for types.
- Renaming to SCREAMING because IDE1006 complained about PascalCase while a **broken** ALL_UPPER static-readonly rule was present. That conflict is fixed in `.editorconfig`: static readonly = PascalCase; const = SCREAMING.

If you are unsure, open `.editorconfig` § ".NET Naming Rules" — do not invent a third convention from a single warning.

### 1. var for all locals (non-negotiable)

- `var` everywhere for local declarations.
- Never use explicit types for locals: no `byte[] x =`, no `List<T> y =`, no `string name =`.
- Even for apparent or nullable: `var x = GetFoo();` `var y = (string?)null;`
- Enforced by .editorconfig (csharp*style_var*\*) + IDE0007 as warning.
- Fix before the compile step.

### 2. Modern collection initialization

- Use `[]`, target-typed `new()`, collection expressions.
- Prefer `var cats = new List<CategoryRef>();` or better `List<CategoryRef> cats = [];`
- Follow .editorconfig.

### 3. CancellationToken discipline (async code)

- An async public method takes `CancellationToken cancellationToken = default` as its **last** parameter (CA1068) and forwards it to every awaited call that accepts one: `await FooAsync(..., cancellationToken);` (eliminates CA2016).
- Link tokens for timeouts when needed.
- When forwarding a token to a call that has optional parameters in the middle, use the named argument `..., cancellationToken: cancellationToken` to avoid CS1503 or a wrong overload.
- No code in this repository uses a `CancellationToken` today; the rule applies to async API when it is added. Tests are written with TUnit; a test method that needs a token declares a trailing `CancellationToken` parameter, which TUnit supplies: do not create a token source.

### 4. Zero warnings on your delta — ZERO TOLERANCE (do not leave a mess)

- Do not format or build on each `.cs` write. Before claiming done run `dotnet csharpier format .` (it formats the whole tree: `git status` must show only files you changed), then `dotnet build` (`TreatWarningsAsErrors=true`: the solution must build without warnings).
- **Do not** "fix" a naming warning by inventing SCREAMING_SNAKE for non-const members. Use §0 naming. If two rules conflict, fix `.editorconfig` / the skill — do not paper over with bogus names.
- **Do not** leave CA1068 (CancellationToken not last), IDE1006 (naming), CS0108 (hides inherited — use `new` or rename), IDE0060, IDE0007, or CA1822 on code you wrote or edited.
- "Pre-existing elsewhere" is never an excuse for warnings **in files you changed**.
- If you introduced a test harness or helper, it must build **clean for that file** — match sibling clean code, do not copy a broken pattern and do not invent a worse one.
- Common ones to avoid:
  - **IDE1006**: wrong casing — apply §0; static readonly = PascalCase; const = SCREAMING only
  - **CS0108**: hides inherited member — intentional `new` + docs, or different name; never ignore
  - **CA1068**: `CancellationToken` must be last parameter
  - IDE0007: use var
  - IDE0060: unused params — use or remove
  - IDE0390/IDE0391: remove unnecessary `async`
  - IDE0022: expression body where appropriate
  - IDE0011: always braces
  - IDE0300: use `[]`
  - CA1822: mark static when no instance state
  - IDE0052 / CS0414 / CS0169: dead members

### 5. Control structures must use braces (IDE0011)

- Always wrap if, else, for, foreach, while, using, lock etc. bodies in { } even for single statements.
- Avoid single-line if without braces.

### 6. Expression-bodied members where possible (IDE0022, IDE0090)

- Use => expression body for simple one-line methods, ctors, properties, etc. (e.g. private Foo() => expr; ).
- Use target-typed `new()` or `[]` for initialization to simplify (avoids IDE0090, IDE0300 etc.).

### 7. Mark as static / seal / readonly when possible (CA1822, CA1852, IDE0044, IDE0052)

- If a member does not access instance state, mark `static`.
- If a class has no subtypes, mark `sealed`.
- Make fields `readonly` if never reassigned after init.
- Remove private members/fields that are assigned but never read (or used only for init).

### 8. Test method hygiene

- Test methods should avoid direct mutation of instance fields; prefer setup helpers or locals.
- Tests use TUnit (`[Test]`, `[Arguments]`) with its built-in assertions (`await Assert.That(actual).IsEqualTo(expected)`); no other assertion library. Do not assert on a constant (`await Assert.That(true).IsTrue()`); use meaningful conditions.
- For byte[]/collections: compare contents (`IsEquivalentTo(...)`), not references.
- For private setup methods with unused params, remove the param from signature and update call sites, or use the value.
- Fix braces and expression bodies in test code first.
- Extract instance data assignments out of test method bodies into private helpers.

### 9. Formatting & build hygiene (mandatory)

- Run `dotnet csharpier format .` (it formats the whole tree: `git status` must show only files you changed), then `dotnet build` (warnings are errors). Do not format on each write.
- For .md: `markdownlint --fix <file>` then `markdownlint <file>` (exit 0), with the repo config.
- No per-edit format or build.
- After bulk or suspected bad edits, `git checkout -- thefile.cs` then a targeted edit. Clean when an incremental build is lying about errors.

### 10. Common mistakes that lead to hundreds of warnings (avoid these)

- Forgetting to add braces (IDE0011) - always { }
- Using new T[] { } instead of [] (IDE0300)
- Comparing collections/byte[] by reference instead of by content
- Asserting on constants (`true.Should().BeTrue()`) - use a real condition
- Not forwarding a token to an awaited call that accepts one (CA2016)
- Not using var (IDE0007)
- Not making simple methods expression body (IDE0022)
- Not marking static (CA1822)
- Leaving unused fields/members (IDE0052, CS0414, CS0169)
- Not removing unused params in private test helpers (IDE0060)
- Multi var declarators (IDE0007)
- Not simplifying null checks (IDE0270)
- Throwing or catching bare `Exception` / `System.Exception` (CA2201) — always use a specific derived type (e.g. `ArgumentException`, `InvalidOperationException`, `NotSupportedException`). Be explicit about what went wrong. Bad: `throw new Exception("not found")`; Good: `throw new ArgumentException($"Property {name} not found on {type}", nameof(name))`.
- Using public fields on classes for data carriers, scenarios, or DTOs (use `record` or `init`-only properties instead)
- Stubbing entire tests with an always-true assertion
- Leaving or creating public-field mutable data classes (e.g. `public Guid Foo;`) for scenarios or DTOs: convert to `record` immediately

Always: `dotnet csharpier format .` and `dotnet build` must succeed before tests.

Update this skill when new patterns appear.

## General Modern C# Practices

Key principles:

- Use records for immutable data, readonly record struct for value objects. **Never use public fields for data carriers, test scenarios, or DTOs** — even in tests. Records give you immutability, equality, `with` expressions, and deconstruction for free.
- Async code passes its token per §3.
- Use Span/Memory for perf.
- Avoid reflection, mutable DTOs, etc.

**Test data rule**: Scenario objects, test data bags, and small DTOs returned from setup helpers **must** be records. Public-field classes are forbidden.

### 11. Prefer raw / interpolated string literals — no string concatenation

- Prefer C# raw string literals (`"""..."""`) and interpolated raw strings (`$"""..."""`) for multi-line text, generated source, diagnostics messages, and any multi-fragment string content.
- Prefer single-expression interpolation (`$"...{x}..."` or `$"""...{x}..."""`) over joining pieces with `+`.
- **Do not** build multi-line text with `"..." + "..." + ...` or repeated `message += ...` concatenation.
- When a string grows conditionally, rebuild with one `$"""..."""` (or compose via a clear intermediate) rather than appending fragments with `+`.
- `const string` multi-line values must use `"""` raw literals, not concatenated `"...\n" + "..."` chains.
- Simple single-token joins that are not multi-line prose (e.g. path separators via `Path.Combine`, or intentional single-char joins) are fine; this rule targets readable multi-line / multi-clause string construction.

### 12. Source-generated logging

- Nothing in this repository uses `ILogger` today. The MSBuild task reports through its task logging helper (`Log.LogError("OSJ0006: ...")`, `Log.LogWarning`) with an `OSJ` diagnostic id.
- If `ILogger` logging is ever added: every log site uses `[LoggerMessage]` partial methods (CA1848 is a warning in `.editorconfig`), never interpolate or concatenate log text, the first `Exception` argument is not a template hole, and each log class has stable unique `EventId`s.

### 13. Source-generated regex

- **Every compile-time-known** pattern uses `[GeneratedRegex]` on a partial method/property returning `Regex`. Prefer over `new Regex` and over `RegexOptions.Compiled`.
- No new static `Regex.IsMatch(input, "literal")` (or Match/Replace/Split) for fixed patterns — own the pattern on a generated member.
- Dynamic/user patterns only: document why; use `NonBacktracking` + match timeout; never drop NonBacktracking on untrusted input “for perf.”
- Regex is never used to parse structured data (JSON, C# source); see the NO HACKS list in `AGENTS.md`.

### 14. No premature abstractions (hard-learned)

- **Do not** invent static helpers, “shared extractors,” or micro-frameworks to DRY 3–10 lines of obvious code across sibling classes.
- Prefer **duplicate clear code in the caller** over a one-off helper type that wraps a path resolve, one service call and a catch that swallows failures.
- Extract a shared type only when it carries real domain behavior reused in multiple layers, has non-trivial invariants, or is already an established platform primitive — not “I see two similar methods.”
- If you catch yourself writing `internal static class X` for a single call site family, **stop** and put the code in the callers.
- No single-caller wrapper methods: if A is the only caller of B and A is `return B(...)` / `=> B(...)` with the same signature (including an iterator split solely for `[EnumeratorCancellation]`), the body belongs on A. `[EnumeratorCancellation]` goes on the public iterator. A real adapter between two different contracts, or a template-method override, is not a wrapper — leave it.

### 15. JSON is generated by the built-in System.Text.Json source generator

- This package discovers `[DataContract]` graphs and writes the `[JsonSerializable]` roots before `CoreCompile` (see `AGENTS.md`). Do **not** hand-maintain `[JsonSerializable]` lists for those graphs and do **not** invent a second context policy.

### 16. Error arm first

- Never read a success payload before checking and handling the error arm.
