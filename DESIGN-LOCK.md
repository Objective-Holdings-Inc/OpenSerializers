---
lockVersion: 4
date: 2026-12-29
owner: the owner
built: false
---

# OpenSerializers design lock

Decisions here change only with the owner's say-so. A change needs `lockVersion + 1`, a new
change record with the owner's quoted instruction, and the guard tests kept. `built: false`
means no guard exists yet; each decision's guard is the test the implementation must create with
exactly that name.

## Locked decisions

### D1. The library is its own C# library called OpenSerializers

- Decision: the STJ root-emitter lives here as `OpenSerializers`, C# only, `.Json` family kept
  (package `OpenSerializers.Json`, namespaces and MSBuild properties renamed from the source
  package in a later slice).
- Owner words: "converting MinimalSerializers to OpenSerializers in the Objective Holdings
  company as a repo, cleaning it up and integrating it into OpenTransport and OpenEndpoints"
  (2026-12-04)
- Date: 2026-12-04
- Ports: none
- Guard: `tests/OpenSerializers.Json.Tests/ArchitectureTests.cs::NoReferenceToAnyProductProject`
- Status: LOCKED

### D2. Source-available licence, private until the owner says public

- Decision: the Objective Holdings Source-Available License 1.0 (`LICENSE.md`; C3); the repository stays private and
  nothing is published until the owner says so.
- Owner words: "licence MIT for all of these repos"; "Your repo stays PRIVATE until [the owner] says
  public" (relayed, 2026-11-30 and 2026-12-01)
- Date: 2026-11-30
- Ports: none
- Guard: `Scripts/BannedTerms.cs::exists`
- Status: LOCKED

### D3. Roots are written before CoreCompile; STJ emits the serializers

- Decision: an MSBuild task discovers the `[DataContract]` graph and writes
  `[JsonSerializable]` roots as compile-visible source before `CoreCompile`. The built-in
  System.Text.Json source generator then emits the serializers in a single build. There is no
  generator-to-generator injection and no call into STJ generator internals.
- Owner words: package description of the source: "Auto-generate System.Text.Json
  JsonSerializable roots from DataContract graphs before CoreCompile so the built-in STJ source
  generator can emit serializers in a single build" (relayed, 2026-12-04)
- Date: 2026-12-04
- Ports: none
- Guard: `tests/OpenSerializers.Json.Package.Tests/SingleBuildTests.cs::SerializersAreProducedInOneBuild`
- Status: LOCKED

### D4. JSON AOT for endpoints: the user declares nothing

- Decision: when OpenEndpoints consumes this package (or the OpenTransport serialization core),
  JSON serializers are discovered from the endpoint graph. The host declares no serializer
  context and tags nothing beyond the `[DataContract]` / `[DataMember]` its types already
  carry. No manual `[JsonSerializable]` lists. This repository's current public surface still
  uses a context attribute because that is the source package; the API that receives an
  explicit root set from OpenEndpoints is the integration work, recorded in
  `docs/integration-notes.md`, not a change of this lock.
- Owner words: "JSON serializers are DISCOVERED AUTOMATICALLY from the endpoint graph, nothing
  declared by the user, no manual JsonSerializable lists" (ruling of 2026-12-01 for JSON AOT in
  OpenEndpoints, relayed 2026-12-04)
- Clarifying note (2026-12-29 owner ruling, C4): narrows D4 for consumer-declared JSON
  contexts while keeping explicit-root `Collect(Compilation, IReadOnlyList<ITypeSymbol>)`
  intact. Under Option A, DTO projects declare and register their own
  `[OpenJsonSerializerContext]` and wire `options.AddOpenJsonContext<T>()` (source-generated
  and reflection-free via `IOpenJsonSerializerContext` —
  `"Work on making it not reflection and keep it as a source generator."`), and
  `OpenEndpoints` remains independent with no `OpenSerializers.Json` dependency or MSBuild
  task (its generated REST runtime uses `OpenTransport.Serialization`; OpenTransport
  exclusion: `"Not at all"`). This narrows D4's original assumption that a host would call
  explicit-root `Collect` for REST DTOs; the explicit-root
  `Collect(Compilation, IReadOnlyList<ITypeSymbol>, ...)` API and its guard below remain
  intact.
- Date: 2026-12-01
- Ports: none
- Guard: `tests/OpenSerializers.Json.Tests/RootSetApiTests.cs::CollectAcceptsExplicitRootTypes` (built: true)
- Status: LOCKED

### D5. The strict wire codec stays OpenTransport.Serialization

- Decision: OpenTransport.Serialization (runtime) and OpenTransport.Serialization.Generator
  (Roslyn generator) are the strict JSON and MessagePack codecs. This repository does not
  replace them. STJ remains for REST/OpenAPI legacy JSON and the catalog reader until those
  hosts move.
- Owner words: "the OpenTransport serialization core is the strict wire codec, a different
  thing" (relayed, 2026-12-04); OpenEndpoints DESIGN-LOCK D10 (2026-12-01)
- Date: 2026-12-01
- Ports: none
- Guard: `tests/OpenSerializers.Json.Tests/ArchitectureTests.cs::JsonPackageDoesNotReferenceOpenTransportSerialization`
- Status: LOCKED

### D6. Fully Native-AOT compatible produced code; the generator is build-time

- Decision: every runtime surface a consumer runs is Native-AOT and trim compatible, with the
  trim and AOT analyzers on and warnings as errors. The discovery library, the MSBuild task and
  the pack host are build-time components and are exempt from `PublishAot`. The serializers STJ
  emits from the generated roots must be AOT clean; an AOT publish smoke of a consumer that
  uses those roots is the proof.
- Owner words: "they must be FULLY NATIVE-AOT compatible (trimming and AOT analyzers on, an AOT
  publish smoke test in CI, no reflection-only paths: use source generators)" (relayed by the
  Orchestrator, 2026-12-01)
- Date: 2026-12-01
- Ports: none
- Guard: `tests/OpenSerializers.Json.AotSmoke/AotSmokeTests.cs::PublishedBinaryRoundTripsGeneratedRoots`
- Status: LOCKED

## Change records

### C1. Initial lock

- Date: 2026-12-04
- Owner instruction: the instructions quoted in D1 to D6, relayed by the Orchestrator from the
  owner request of 2026-12-04 and the OpenEndpoints JSON AOT ruling of 2026-12-01.
- Evidence: none (pre-build)

### C2. Publication bump

- Date: 2026-12-06
- Owner instruction: owner decision, 2026-12-06: `lockVersion` moves once, at publication, with every change accepted since the last bump (lockVersion 1, 2026-12-04); and no personal names in files.
- Change: `lockVersion` 1 to 2: publication bump, no normative change since lockVersion 1. The text of D1 to D6 is unchanged except that a personal name inside the owner words of D2 is replaced by `[the owner]`. Not included: the first surface (771857c: the `OSJ0004` diagnostic for abstract open generics, TUnit, package test hygiene) and the removal of FluentAssertions with the package gate (869a880, the owner decision of 2026-12-06 that no repository takes a commercial or community-licensed test dependency, and the ban of the three JsonSchema.Net packages, OpenSerializers-archive#23) change no decision D1 to D6; each is a rule of `AGENTS.md` and the gate script, not a decision of this lock.
- Evidence: none to run: no test pins `lockVersion`, and the guards of D1 to D6 are unchanged.

### C3. Source-available licence

- Date: 2026-12-13
- Owner instruction: owner decision, 2026-12-13, verbatim: "Update all of our OSS licensing so that copy left (ie forking into new libraries or personal use is expressly forbidden and all use by any company over $30 million in gross revenue requires a license. Everyone else is free to use until that point. Contributions welcome." and "Push everything. The quitclaim can come later."
- Change: D2 now names the Objective Holdings Source-Available License 1.0 (`LICENSE.md`) instead of MIT; its owner words stay as the record of the earlier decision. Releases and revisions before the effective date of the new licence stay available under MIT for those releases and revisions (LICENSE.md, Section 14.2). `lockVersion` 2 to 3: this change edits the text of a decision, so it does not wait for the publication bump.
- Evidence: none to run: no test pins `lockVersion`, and the guard of D2 (`Scripts/BannedTerms.cs::exists`) is unchanged apart from its file header.

### C4. Option A integration scope, OpenTransport exclusion, and reflection-free AddOpenJsonContext

- Date: 2026-12-29
- Owner instruction: owner rulings, 2026-12-29:
  - `OpenEndpoints` Option A stands: DTO projects declare and register `[OpenJsonSerializerContext]`; `OpenEndpoints` takes no `OpenSerializers.Json` package or MSBuild-task dependency, and its generated REST runtime uses `OpenTransport.Serialization`.
  - `OpenTransport`: `"Not at all"` (no `OpenSerializers` involvement with `OpenTransport` DTOs; D5 and `OpenTransport` D10 stand unchanged).
  - `AddOpenJsonContext<TContext>`: `"Work on making it not reflection and keep it as a source generator."` (A1 eliminated via `IOpenJsonSerializerContext`).
- Change: `lockVersion` 3 to 4. Adds the 2026-12-29 clarifying note to D4 narrowing D4 for consumer-declared JSON contexts (DTO projects declare and register `[OpenJsonSerializerContext]`; `OpenEndpoints` stays independent with no `OpenSerializers.Json` dependency or MSBuild task) while keeping the explicit-root `Collect(Compilation, IReadOnlyList<ITypeSymbol>)` API and `CollectAcceptsExplicitRootTypes` guard intact; D5 and D6 stand unchanged (and `OpenSerializers.Json` no longer carries the A1 reflection remainder).
- Evidence: `tests/OpenSerializers.Json.Tests/Runtime/OptionsExtensionsTests.cs`, `tests/OpenSerializers.Json.Tests/Discovery/RootCollectorTests.cs`, `tests/OpenSerializers.Json.Tests/RootSetApiTests.cs`, and `tests/OpenSerializers.Json.Package.Tests/AddOpenJsonContextPackageTests.cs` (build/test pending on a build-enabled host).
