# Release Notes

## 0.1.0

First version under the Objective Holdings name: the rename of MinimalSerializers 1.0.7, imported at the commit named in `docs/provenance.md`. The 1.0.x numbers below are the history of the source package, not versions of this one.

- Packages, namespaces, assemblies, MSBuild properties and targets, the generated-file suffix and the diagnostic ids are renamed (`MSJ` to `OSJ`); the old-to-new table is in `docs/provenance.md`.
- Abstract open generic `[DataContract]` types are still skipped as roots, but each skip now reports OSJ0004 like any open generic (summary by default; `OpenJsonWarnOpenGenerics=none` silences it). The source package skipped them silently from 1.0.4.

## Provenance

The release notes of the source package, kept as history.

### 1.0.7

- Incremental builds skip discovery when sources and references are unchanged. Target Outputs no longer use a `**` glob (MSBuild treats that as a missing file, so generation ran every build). Generated files are always recorded in `FileWrites` so IncrementalClean cannot delete them when generation is skipped, which previously forced dependents to rebuild. A write-if-different fingerprint of compile identities and emit options reruns generation when a DTO file is removed or `OpenJsonEmit*` changes.
- Baseline is .NET 10+. The package targets `net10.0` and `net11.0`; the MSBuild task host is `net10.0`. .NET 8 and .NET 9 TFMs are dropped.

### 1.0.6

- Do not emit `[JsonSerializable]` roots for `JsonElement`, `JsonDocument`, `JsonValueKind`, or `System.Text.Json.Nodes.*`. STJ already converts those types; registering them as source-gen roots never completes CoreCompile.
- Omit DataContract types whose JSON graph contains `IFormFile`, `IFormFileCollection`, `Stream`, or `PipeReader` (multipart/runtime). No `[JsonIgnore]` or consumer csproj flag is required.
- Emit `T[]` / `List<T>` roots only when those shapes appear as members. Auto-emitting both for every DataContract triples STJ roots and never finishes CoreCompile on large graphs.
- Skip abstract DataContracts as JSON roots (generic bases). Concrete derived types stay registered.
- When the user context has no `JsonSourceGenerationOptions`, emit Metadata-only STJ generation so large graphs compile with analyzers enabled.
- Discovery always parses SDK implicit usings (`System.Collections.Generic`, …) so `List<T>` / `IReadOnlyList<T>` members resolve when source files rely on `ImplicitUsings` instead of a file-level `using`. No consumer csproj flag is required.
- When `List<T>` / `IReadOnlyList<T>` bind as ErrorType (task-host net8 TPA plus consumer net11 BCL), still emit those member collection roots from the generic name.

### 1.0.5

- Invalidate `stamp.openjson` before the incremental skip when `*.OpenJson.g.cs` is missing, so a leftover stamp cannot produce CS0534 (#7)

### 1.0.4

- OSJ0004 no longer warns for abstract open `[DataContract]` generics (they are still skipped as roots). Closed instantiations stay registered.

### 1.0.3

- Speed up package acceptance tests: pack once per class, disable parallelization (avoids CI hang from concurrent Tasks rebuilds)
- Includes 1.0.2 fixes: TypeInfoPropertyName for collection roots, OSJ0009 generic inheritance diagnostic, quieter OSJ0004

### 1.0.2

- Assign `TypeInfoPropertyName` for `List<T>` / array / collection roots to avoid SYSLIB1031 collisions with `List*Dto` types (#2)
- Detect generic DataContract inheritance `Derived<T> : Base<T>` and emit OSJ0009 guidance for the STJ CS0102 footgun (#3)
- Default OSJ0004 open-generic warnings to a single summary; configure with `OpenJsonWarnOpenGenerics=summary|all|none` (#5)
- Package + unit regression tests for `List*Dto` collisions and generic DTO inheritance (#4)

### 1.0.1

- Ship package README and release notes on nuget.org
- README cleanup: generic samples/docs; publishing moved to PUBLISHING.md

### 1.0.0

- Initial release of OpenSerializers.Json
- MSBuild pre-compile discovery of `[DataContract]` graphs
- Emits `[JsonSerializable]` roots including `T`, `T[]`, and `List<T>`
- `[OpenJsonSerializerContext]` attribute and `AddOpenJsonContext<T>()` helper
- Single-build guarantee with buildTransitive packaging
- Samples, tests, benchmarks, CI/release workflows
