---
name: openserializers-csharp-coding-standards
description: Authoritative C# standards for OpenSerializers. Copied from ProjectFulcrum Api projectfulcrum-csharp-coding-standards. USE FOR any .cs write/edit: naming §0, var, CT last, csharpier. Not csharp-coding-standards.
invocable: false
---

# OpenSerializers C# Coding Standards

Copied from ProjectFulcrum `Api/.agents/skills/projectfulcrum-csharp-coding-standards`. Naming §0 is binding here. Fulcrum-only product rules (Raven, SignalR, TUnit, Api.slnx) do not apply to this repository.

This skill merges the general modern C# practices (from the base csharp-coding-standards) with ProjectFulcrum-specific rules for var usage, collection expressions, materialization choices, analyzer hygiene, CT forwarding, csharpier, builds, and Raven/test specifics.

**This is the authoritative skill for C# in this repo. Use openserializers-csharp-coding-standards instead of the generic csharp-coding-standards.**

## When to Use

**ALWAYS** for ANY writing, editing, or refactoring of C# code (\*.cs files) in Api/.

Use before you write code. Re-read before edits.

Load **`fulcrum-csharp-dev-graph`** only when two or more Do domains are in the change, product C# plus `Tests/**` must land together, or the user asks. One-domain C# stays on coding standards, roslynk, Stop `Api.slnx`, and guardian. Tests are never authored outside **`fulcrum-tunit-master`** when that graph is active (`FULCRUM/Api/Tests/AGENTS.md`).

See also:

- `.agents/AGENTS.md` for routing + agent map
- `.agents/agents/fulcrum-*.md` for personas
- Tests/AGENTS.md and Data/AGENTS.md for area specifics
- **`fulcrum-source-generated-logging`** — mandatory for any `ILogger` / log write
- **`fulcrum-source-generated-regex`** — mandatory for any `Regex` / pattern match
- tunit for TUnit specifics
- projectfulcrum-build-test-guardian for build + test workflow
- csharp-scripts only for file-based scratch apps

## Core Mandates (do it right the first time)

### 0. Naming is C# standards — hard-coded (never invent, never "discover from warnings")

**Language = C#. Use Microsoft C# / .NET Framework Design Guidelines naming. Do not use Dart, Java, or Python naming in C#.**

| Kind                                                         | Style                         | Examples                                              |
| ------------------------------------------------------------ | ----------------------------- | ----------------------------------------------------- |
| Namespaces, types, methods, properties, events, enum members | **PascalCase**                | `ResearchHub`, `StartProjectSessionAsync`             |
| Interfaces                                                   | **I** + PascalCase            | `IDataSession`                                        |
| Type parameters                                              | **T** + PascalCase            | `TState`                                              |
| Locals, parameters                                           | **camelCase**                 | `cancellationToken`, `hubUrl`                         |
| Private **instance** fields                                  | **\_camelCase**               | `_connection`, `_gate`                                |
| **static readonly** (any accessibility)                      | **PascalCase**                | `DefaultStepTimeout`, `MarkdownFence`                 |
| **const** (this repo only)                                   | **SCREAMING_SNAKE**           | `TEST_USERNAME` — **const only**, not static readonly |
| Async methods                                                | PascalCase + **Async** suffix | `ConnectAsync`                                        |

**Forbidden in C#:**

- `DEFAULT_STEP_TIMEOUT`, `STEP_TIMEOUT`, `MARKDOWN_FENCE` on **static readonly** or methods — that is not C#. PascalCase only for static readonly.
- snake_case methods/types, lowerCamelCase types, Dart-style file names for types.
- Renaming to SCREAMING because IDE1006 complained about PascalCase while a **broken** ALL_UPPER static-readonly rule was present. That conflict is fixed in `.editorconfig`: static readonly = PascalCase; const = SCREAMING.

**Dart/Flutter lives under `Apps/`.** Never apply Dart `lower_snake` file names or `lowerCamelCase` types to C#.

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

### 3. ToListAsync vs ToArrayAsync (inspect the *destination*)

**CRITICAL: Always inspect the ultimate target type first.**

- If the destination property/variable/return is `List<T>` **because it is intentionally mutable** on a RavenDB entity (e.g. `public List<CategoryRef> Categories { get; set; } = [];` on Todo, CallLog, Document, etc. for tracked mutation/patching) → use `.ToListAsync(cancellationToken)` directly.
- Otherwise (read-only results, arrays, IReadOnly\*, iteration only, most query materialization) → use `.ToArrayAsync(cancellationToken)`.
- Never do the double `(await ...ToArrayAsync(ct)).ToList()` antipattern.
- In entity mappers (Create/Update) that assign to entity.List<> props, use ToListAsync.
- Update call sites and helpers accordingly when the consuming code stores in a mutable List.

Examples of good:

```csharp
entity.Categories = await dbSession.Categories.InsecureQuery
    .Where(...)
    .Select(...)
    .ToListAsync(cancellationToken);

var results = await query.ToArrayAsync(ct); // for IReadOnly or array consumption
```

### 4. CancellationToken discipline

- Always declare `CancellationToken cancellationToken = default` (or required param) on async methods and test methods.
- Always forward it to every async call that accepts it: `await FooAsync(..., cancellationToken);` (eliminates CA2016).
- In TUnit tests: declare CT on the test method, and pass it explicitly to ExecuteTestAsync( async () => {..}, cancellationToken );
- Update private ExecuteTestAsync helpers to accept the CT param (declare as `CancellationToken cancellationToken = default` and reference it e.g. \_ = cancellationToken; to avoid IDE0060 on helper).
- Link tokens for timeouts when needed.
- Never ignore CT in test setup or providers.

### 5. Zero warnings on your delta — ZERO TOLERANCE (do not leave a mess)

- Do not format or build on each `.cs` write. Stop runs `dotnet csharpier format` on the changed `.cs` files, then `dotnet build Api.slnx --no-restore -v q`. The solution must build. A mass refactor may leave errors until Stop. Warnings that already existed may stay. Do not call Roslynk `get_diagnostics` per file.
- Before claiming done: Stop `dotnet build Api.slnx --no-restore -v q`. The solution must build. Fix compile errors. Do not fail the turn on warnings that already existed.
- **Do not** "fix" a naming warning by inventing SCREAMING_SNAKE for non-const members. Use §0 naming. If two rules conflict, fix `.editorconfig` / the skill — do not paper over with bogus names.
- **Do not** leave CA1068 (CancellationToken not last), IDE1006 (naming), CS0108 (hides inherited — use `new` or rename), IDE0060, IDE0007, or CA1822 on code you wrote or edited.
- "Pre-existing elsewhere" is never an excuse for warnings **in files you changed**.
- If you introduced a test harness / SignalR client / hub helper, it must build **clean for that file** — match sibling clean code (e.g. Document hub client naming), do not copy a broken pattern and do not invent a worse one.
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
  - TUnitAssertions0016 / 0005 / TUnit0018 as before
  - IDE0052 / CS0414 / CS0169: dead members

### 6. Control structures must use braces (IDE0011)

- Always wrap if, else, for, foreach, while, using, lock etc. bodies in { } even for single statements.
- Avoid single-line if without braces.

### 7. Expression-bodied members where possible (IDE0022, IDE0090)

- Use => expression body for simple one-line methods, ctors, properties, etc. (e.g. private Foo() => expr; ).
- Use target-typed `new()` or `[]` for initialization to simplify (avoids IDE0090, IDE0300 etc.).

### 8. Mark as static / seal / readonly when possible (CA1822, CA1852, IDE0044, IDE0052)

- If a member does not access instance state, mark `static`.
- If a class has no subtypes, mark `sealed`.
- Make fields `readonly` if never reassigned after init.
- Remove private members/fields that are assigned but never read (or used only for init).

### 9. Test method hygiene (TUnit rules, IDE0060 in tests)

- Test methods should avoid direct mutation of instance fields (TUnit0018); prefer setup helpers or locals.
- Avoid `Assert.That(constantValue)` (TUnitAssertions0005); use meaningful conditions.
- For byte[]/collections: always .IsEquivalentTo(...) not .IsEqualTo(...) (TUnitAssertions0016).
- For private setup methods with unused params (e.g. configure, balance in test scenario builders), remove the param from signature and update call sites, or use the value.
- Naming violations like '\_**\_RULE_VIOLATION\_\_**' are intentional for rule-testing tests (ignore IDE1006 for those).
- Always pass CT from test methods and fix braces/expr in test code first.
- Avoid `Assert.That(constant)` (TUnitAssertions0005); use var x = true; Assert.That(x).
- Extract instance data assignments out of test method bodies into private helpers (TUnit0018).

### 10. Formatting & build hygiene (mandatory)

- Stop runs `dotnet csharpier format` on the changed `.cs` files, then builds `Api.slnx`. Do not format on each write.
- For .md: `markdownlint --fix <file>` then `markdownlint <file>` (exit 0). Skill `fulcrum-markdownlint`.
- No per-edit format, build, or `get_diagnostics`. Stop formats the changed `.cs` files and builds `Api.slnx`.
- Do **not** wipe Fulcrum RavenDB after normal tests/builds; see `Tests/AGENTS.md` (exceptional reset only).
- Follow projectfulcrum-build-test-guardian workflow for tests.
- Stop `dotnet build Api.slnx --no-restore -v q` when C# is stamped. The solution must build. Existing warnings may stay.

### 11. Common mistakes that lead to 400+ warnings (avoid these)

- Forgetting to add braces (IDE0011) - always { }
- Using new T[] { } instead of [] (IDE0300)
- Using IsEqualTo for collections/byte[] instead of IsEquivalentTo (TUnitAssertions0016)
- Using Assert.That(true) or constants (TUnitAssertions0005) - use var x = true; Assert.That(x)
- Assigning to \_fields inside test lambdas (TUnit0018) - call helper like RefreshScopeForCurrentUser()
- Declaring CT in test but not passing to ExecuteTestAsync (CA2016, IDE0060)
- Not using var (IDE0007)
- Not making simple methods expression body (IDE0022)
- Not marking static (CA1822)
- Leaving unused fields/members (IDE0052, CS0414, CS0169)
- Not removing unused params in private test helpers (IDE0060)
- Multi var declarators (IDE0007)
- Not simplifying null checks (IDE0270)
- Throwing or catching bare `Exception` / `System.Exception` (CA2201) — always use a specific derived type (e.g. `ArgumentException`, `InvalidOperationException`, `NotSupportedException`). Be explicit about what went wrong. Bad: `throw new Exception("not found")`; Good: `throw new ArgumentException($"Property {name} not found on {type}", nameof(name))`.
- Using public fields on classes for data carriers, scenarios, or DTOs (use `record` or `init`-only properties instead)

Always: Stop formats the changed `.cs` files and `dotnet build Api.slnx` must succeed before tests. Existing warnings may stay.

Update this skill when new patterns appear.

## General Modern C# Practices (from base standards)

(These are incorporated; see original csharp-coding-standards for full details on records, value objects, async/await, Span/Memory, API design, error handling with Results, pattern matching, etc.)

Key principles:

- Use records for immutable data, readonly record struct for value objects. **Never use public fields for data carriers, test scenarios, or DTOs** — even in tests. Records give you immutability, equality, `with` expressions, and deconstruction for free.
- Prefer async, pass CT everywhere.
- Use Span/Memory for perf.
- Result type for expected errors.
- Avoid reflection, mutable DTOs, etc.

**Test data rule**: Scenario objects, test data bags, and small DTOs returned from setup helpers **must** be records. Public-field classes like the old `ReceiveMoneyScenario` are forbidden.

## Routing reminder (in .agents/AGENTS.md)

When in Api/, after top level agents, use this skill for C# authoring.

## Related

- Always consult projectfulcrum-build-test-guardian for build/test after changes.
- Data/AGENTS.md for Raven specifics.
- Tests/AGENTS.md + tunit for test authoring.

Violating these (especially var, CT forwarding, and Stop `Api.slnx` while errors remain) wastes cycles and violates the contract.

### 12. Prefer raw / interpolated string literals — no string concatenation

- Prefer C# raw string literals (`"""..."""`) and interpolated raw strings (`$"""..."""`) for multi-line text, prompts, system messages, frame payloads, and any multi-fragment string content.
- Prefer single-expression interpolation (`$"...{x}..."` or `$"""...{x}..."""`) over joining pieces with `+`.
- **Do not** build multi-line prompts, AI instructions, or user-facing multi-line messages with `"..." + "..." + ...` or repeated `message += ...` concatenation.
- When a string grows conditionally, rebuild with one `$"""..."""` (or compose via a clear intermediate) rather than appending fragments with `+`.
- `const string` multi-line values must use `"""` raw literals, not concatenated `"...\n" + "..."` chains.
- Simple single-token joins that are not multi-line prose (e.g. path separators via `Path.Combine`, or intentional single-char joins) are fine; this rule targets readable multi-line / multi-clause string construction.

### 13. No premature abstractions (hard-learned)

- **Do not** invent static helpers, “shared extractors,” or micro-frameworks to DRY 3–10 lines of obvious code across sibling classes.
- Prefer **duplicate clear code in the consumer/endpoint** over a one-off `FormatIngest`-style type that wraps path resolve + one service call + a catch that swallows failures.
- Extract a shared type only when it carries real domain behavior reused in multiple layers, has non-trivial invariants, or is already a established platform primitive — not “I see two similar methods.”
- Consumer handlers: use `Consumer<,>` base + override `HandleAsync` + `LogAndReturn`. No outer try/catch/Stopwatch/completion logs in the concrete type (base `HandleCoreAsync` owns that sausage).
- If you catch yourself writing `internal static class X` for a single call site family during a migration, **stop** and put the code in the callers.

### 13.1 No single-caller wrappers (MWT hubs / MinimalEndpoints `HandleAsync`)

No single-caller wrapper methods on MinimalWebTransport hubs/endpoints or MinimalEndpoints `HandleAsync`. If A is the only caller of B and A is `return B(...)` / `=> B(...)` with the same signature (including an iterator split solely for `[EnumeratorCancellation]`), the body belongs on A. `[EnumeratorCancellation]` goes on the public iterator. Forbidden: `StreamAsync => StreamCoreAsync`. MeetingHub forwarding to mapped `_chat.HandleAsync` is a real adapter — leave it. `AIRealtimeVoiceClient` template-method `*CoreAsync` overrides stay. `AguiRunEndpoint.HandleAsync => hub.RunAsync` is pipeline binding — leave it.

### 14. SignalR hubs: ONE IDataSession per hub invocation (hard-learned, non-negotiable)

The Document hub / AI chat failures of 2026-07 (StartSession silent, Raven concurrency, empty AI pane) came from **multiple Raven sessions** and **index waits**, not from "AI never calling StartSession".

**Rules:**

1. **Ctor-inject `IDataSession` on the hub.** That is the only session for that hub method.
2. **Ctor-inject `IServiceProvider hubServices` (hub activation scope).** Resolve tools, composers, TTS, realtime clients from `HubServices` — **never** from `Context.GetHttpContext().RequestServices` for anything that takes `IDataSession`. RequestServices is connection-scoped for SignalR and yields a **different** session instance.
3. **AI tools take `IDataSession` from DI.** Do **not** open `documentStore.CreateTransientSession(user)` inside tools when they run under a hub. Shared session = no second tracked CLR instance for the same document id.
4. **Never `using`/dispose the hub session** inside a tool. The hub owns the lifetime.
5. **Session bootstrap / collab markdown saves:** use `SaveChangesAsync(waitForIndexesAfterSaveChanges: false)`. Waiting on `DocumentRecursiveIndex` (vector embeddings) stalls chat open for 15s+ and looks like "AI never starts".
6. When `waitForIndexes` is true, `DbSession` uses `throwOnTimeout: false` — index lag must not fail the unit of work.
7. Log at every stage of StartSession / CreateSession / PersistDocument / tool execute with `ConnectionId`, `DocumentId`, `ConversationId`, `DbSessionHash`, and elapsed ms.

**Anti-patterns (will be rejected):**

- `Context.RequestServices.GetRequiredService<SomeToolThatTakesIDataSession>()`
- `using var session = store.CreateTransientSession(user)` in hub-scoped tools
- `SaveChangesAsync(true)` on StartSession / conversation link / collab content persist
- "Fix" that only increases Flutter timeouts without fixing the server session model

Update this section when hub session bugs reappear.

### 15. Hard-learned from build breaks (add to first-try checklist)

- When forwarding CT to calls that have optional params in the middle (e.g. CreatePasswordAsync(contact, pw, PassCodeDto?, ct)), use named arg syntax `..., cancellationToken: cancellationToken` to avoid CS1503 type mismatch or wrong overload selection.

### 16. Source-generated logging (mandatory — load `fulcrum-source-generated-logging`)

- **Every** log site uses `[LoggerMessage]` partial methods.
- **Placement:** nested `private static partial class Log` inside a non-static caller; or methods/nest on a static caller; or **peer** static `*Log` in the **same file**. **Shared** multi-caller messages only → `FULCRUM/Api/ServiceDefaults/Logging/` themed classes (or library-local multi-caller theme like MessageBus). No orphan single-caller `Diagnostics/FooLog.cs`.
- **Never** interpolate into logs: no `LogInformation($"…{x}…")`, no `string.Format` / `+` message building for log text.
- **Never** add new `logger.LogInformation` / `LogError` / `LogDebug` / `LogWarning` / `LogCritical` / `LogTrace` extension calls — even with constant templates. CA1848 may be severity `none` in `.editorconfig`; agents still enforce this skill.
- First `Exception` arg is special (not a `{Ex}` template hole). Stable unique `EventId`s per log class.
- When editing a file that still has extension/`$` logs, **fix those call sites in-file** while present.

### 17. Source-generated regex (mandatory — load `fulcrum-source-generated-regex`)

- **Every compile-time-known** pattern uses `[GeneratedRegex]` on a partial method/property returning `Regex`. Prefer over `new Regex` and over `RegexOptions.Compiled`.
- No new static `Regex.IsMatch(input, "literal")` (or Match/Replace/Split) for fixed patterns — own the pattern on a generated member.
- Dynamic/user patterns only: document why; use `NonBacktracking` + match timeout; never drop NonBacktracking on untrusted input “for perf.”
- Repo examples: `Libraries/ClientFiltering/Extensions/Helpers.cs`, `Data/Documents/Markdown/MarkdownSectionParser.cs`.

### 18. JSON is already source-generated via MinimalSerializers (do not re-solve)

- Wire DTOs: `[DataContract]` / `[DataMember]` + `Contracts.ContractsJsonSerializerContext` with `[MinimalJsonSerializerContext]` (`MinimalSerializers.Json`). Roots are discovered — do **not** hand-maintain `[JsonSerializable]` lists for Contracts or invent a second STJ context policy.
- See `Contracts/ContractsJsonSerializerContext.cs`. Logging/regex skills explicitly exclude JSON for this reason.
- Before editing test setup registrations for providers (e.g. new SubjectProvider(...)), read the actual ctor in Data/Providers/*Provider.cs to match exact param count/order (session is rarely a direct dep).
- After bulk or suspected bad edits, `git checkout -- thefile.cs` then a targeted edit. Stop formats and builds.
- For test methods declaring CT but no inner async work yet (stubs), add `_ = cancellationToken;` immediately in body to kill IDE0060 without losing the declared param for future.
- Stop `dotnet build Api.slnx` must succeed. Existing warnings may stay. Clean when an incremental build is lying about errors.
- Update this SKILL.md with any new analyzer or pattern you encounter while cleaning.
- Never leave or create public-field mutable data classes (e.g. `public Guid Foo;`) for scenarios or DTOs. Convert to `record` immediately. Stubbing entire tests with `var ok = true; Assert.That(ok)` is also forbidden.

### 16. Result and union access order

- Never read a success payload before checking and handling the error arm.
- For legacy `Result<TSuccess>`, check `Failure`, report/return/throw with `Error`, and only then read `Success`.
- For `SuccessResult`, check `Value is MinimalError error` or `Failure` first; after the branch returns, the remaining case is `SuccessOutcome`.
- For `ValidationResult`, match `ValidationError` first, report/return it, and then use `ValidationOutcome`.
- For an exhaustive two-case union, do not add a redundant second success-type guard after the error branch. Consume the remaining arm directly with a cast or equivalent remaining-arm pattern.
- Preserve the distinction between legacy `Result<TSuccess>` and generated endpoint/message unions; do not perform a blind global migration based on names such as `Result`, `Success`, or `Error`.
