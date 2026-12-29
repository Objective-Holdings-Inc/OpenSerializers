# OpenSerializers

Auto-generate **System.Text.Json `JsonSerializable` roots** from `[DataContract]` graphs
**before CoreCompile**, so the built-in STJ source generator can emit serializers in a
**single `dotnet build`**. C# only.

Status: **pre-release**. The source is source-available (see [License](#license)); no package is published yet. Packages are published by the release process in [docs/release.md of OpenTransport.NET](https://github.com/Objective-Holdings-Inc/OpenTransport.NET/blob/main/docs/release.md).

## Why

`JsonSerializerContext` is the AOT-friendly STJ path, but root registration is manual: every
DTO, every nested type, every `List<T>` / `T[]` / dictionary shape that appears as a member.
This package discovers the graph, writes `[JsonSerializable]` roots into `obj/` before
`CoreCompile`, and reuses the built-in STJ generator. There is no generator-to-generator
ordering trick: Roslyn generators cannot see each other's main outputs, so the roots are
compile-visible source from an MSBuild task.

This is **not** the strict OpenTransport wire codec. OpenTransport.Serialization walks the
same `[DataContract]` graph and emits its own JSON and MessagePack readers and writers.
OpenSerializers exists for the STJ path (REST/OpenAPI JSON and other hosts that still need a
`JsonSerializerContext`). How the two meet is in `docs/integration-notes.md` (later slice).

## Layout

| Path | What |
| --- | --- |
| `src/OpenSerializers.Json` | runtime attribute, options helper, pack host, `buildTransitive` targets |
| `src/OpenSerializers.Json.Discovery` | DataContract graph walk and root emitter |
| `src/OpenSerializers.Json.Tasks` | MSBuild task that runs before `CoreCompile` |
| `tests/`, `benchmarks/`, `samples/` | TUnit tests, BenchmarkDotNet, sample contracts and host |
| `docs/` | design notes, ADRs, provenance, AOT baseline, integration notes |
| `DESIGN-LOCK.md` | decisions that change only with the owner's say-so |

Native AOT status of each package is in `docs/aot-baseline.md`. How OpenEndpoints
and OpenTransport should consume this package is in `docs/integration-notes.md`.

## MSBuild properties

Consuming projects can configure build-time root discovery with MSBuild properties in a `<PropertyGroup>`:

| Property | Default | Purpose |
| --- | --- | --- |
| `OpenJsonSerializerEnabled` | `true` | Enables or disables build-time context generation targets. |
| `OpenJsonEmitArrays` | `true` | Emits `T[]` roots for array members. |
| `OpenJsonEmitList` | `true` | Emits `List<T>` roots for `List<T>` members. |
| `OpenJsonEmitDeclaredCollections` | `true` | Emits closed collection interface roots found on members. |
| `OpenJsonEmitDictionaries` | `true` | Emits dictionary roots found on members. |
| `OpenJsonWarnOpenGenerics` | `summary` | Controls `OSJ0004` warnings for skipped open generic `[DataContract]` types (both concrete and abstract): `summary` (one warning per project; aliases `one`, `default`, `true`, `1`, and fallback for unrecognized values), `all` (one warning per skipped type; aliases `verbose`, `each`), or `none` (silences `OSJ0004`; aliases `off`, `false`, `0`). |

```xml
<PropertyGroup>
  <OpenJsonWarnOpenGenerics>all</OpenJsonWarnOpenGenerics>
</PropertyGroup>
```

## Diagnostics

`OSJ0001`–`OSJ0010` are discovery/task diagnostics emitted during attribute-based or explicit-root discovery, generation, or packing (`OSJ0005` is reserved and unused). `OSJ0001`–`OSJ0006`, `OSJ0009`, and `OSJ0010` are emitted as message prefixes (not MSBuild diagnostic codes, so `<NoWarn>` and `<WarningsAsErrors>` cannot filter them by ID); `OSJ0007` and `OSJ0008` are emitted as MSBuild `<Error Code="..." />` codes:

| ID | Severity | Meaning |
| --- | --- | --- |
| `OSJ0001` | Info | `OpenJsonSerializerContextAttribute` was not found in referenced assemblies, or no `[OpenJsonSerializerContext]` type was found in the project. |
| `OSJ0002` | Warning | An `[OpenJsonSerializerContext]` type was found, but no `[DataContract]` types were discovered in the compilation. |
| `OSJ0003` | Error | A type marked `[OpenJsonSerializerContext]` is not declared `partial` or does not derive from `System.Text.Json.Serialization.JsonSerializerContext`. |
| `OSJ0004` | Warning / Error | One or more open generic `[DataContract]` types (concrete or abstract) were skipped as roots because open generics cannot be STJ roots. Closed instantiations reached through members or derived types are still registered. Controlled by `OpenJsonWarnOpenGenerics` in attribute discovery; always reported as an **Error** when passed directly to `Collect(Compilation, IReadOnlyList<ITypeSymbol>, ...)`. |
| `OSJ0006` | Error | The `GenerateOpenJsonSerializerContexts` MSBuild task failed unexpectedly, received invalid `<Using>` item metadata or syntax, could not resolve a usable core library (`System.Object`) from `ReferencePaths`, or discovered valid contexts without writing any generated source file. |
| `OSJ0007` | Error | The task assembly `OpenSerializers.Json.Tasks.dll` was not found at `$(OpenJson_TaskAssembly)` during a consumer build. |
| `OSJ0008` | Error | `OpenSerializers.Json.Tasks.dll` was missing when packing `OpenSerializers.Json`. Build `OpenSerializers.Json.Tasks` (`net10.0`) before packing, or pack without `NoBuild`. |
| `OSJ0009` | Warning | Generic `[DataContract]` inheritance (`Derived<T> : Base<T>`) shares type-argument identity with a generic `[DataContract]` base, which can cause STJ source generation to fail with `CS0102` (duplicate nested accessor types). Prefer composition or flattened types; closed constructions of both types are still registered. |
| `OSJ0010` | Error | A root cannot be serialized as a System.Text.Json root: reported by the explicit-root `Collect(Compilation, IReadOnlyList<ITypeSymbol>, ...)` API for unusable roots (null entry, `object`, `void`, `dynamic`, ref-like struct, unresolved error type, static class, delegate, bare type parameter, pointer, function pointer, non-collection interface, abstract type, file-local or inaccessible type, invalid C# identifier, or a graph referencing a non-JSON framework type such as `IFormFile` or `Stream`), and by both explicit-root and attribute-based discovery (`CollectRoots` / `WalkQueuedRoots`) when a reachable type is file-local, inaccessible, has an invalid C# identifier, is a pointer, function pointer, `dynamic`, or unformattable type, has an unresolvable polymorphic derived type (ambiguous generic match, failed unification, or violated generic constraint), or exceeds the constructed-type nesting depth (`32`), node limit (`256`), ambiguous type-expansion limit (`32`), per-definition constructed-instance cap (`256`), or total reachable-type cap (`4096`). |

## Build

```text
dotnet tool restore
dotnet csharpier check .
dotnet build
dotnet test
```

## License

`OpenSerializers` is **source-available** under the
[Objective Holdings Source-Available License 1.0](https://github.com/Objective-Holdings-Inc/OpenSerializers/blob/main/LICENSE.md) (`LicenseRef-Objective-Holdings-SAL-1.0`). It is not open
source.

- **Free to use** as a dependency of your own product or service, for individuals and for organizations whose group
  (the organization plus every company it controls, is controlled by, or shares control with), in its last completed
  fiscal year, had gross revenue of US$30 million or less **and** raised US$30 million or less in equity or debt
  financing.
- **Commercial license required** if either figure is above US$30 million. You have 90 days after the end of the fiscal
  year in which you crossed it. Contact `licensing@git.objective.holdings`.
- **No forks, ports or competing libraries**, for anyone, except a temporary fork used only to send us a pull request.
- **Contributions welcome** under our [Contributor License Agreement](https://github.com/Objective-Holdings-Inc/OpenSerializers/blob/main/CLA.md). See [CONTRIBUTING.md](https://github.com/Objective-Holdings-Inc/OpenSerializers/blob/main/CONTRIBUTING.md).

This summary is not the license. [LICENSE.md](https://github.com/Objective-Holdings-Inc/OpenSerializers/blob/main/LICENSE.md) is the binding text.

Versions published before 2026-12-29 (up to commit
`aaecb4b8a3da6b1f0fb9d49018b3e194cf752d37`) were released under the MIT License and remain under it, for those versions
only.
