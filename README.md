# OpenSerializers

Auto-generate **System.Text.Json `JsonSerializable` roots** from `[DataContract]` graphs
**before CoreCompile**, so the built-in STJ source generator can emit serializers in a
**single `dotnet build`**. C# only.

Status: **pre-release**. The source is public under the MIT license; no package is published yet. Packages are published by the release process in [docs/release.md of OpenTransport.NET](https://github.com/Objective-Holdings-Inc/OpenTransport.NET/blob/main/docs/release.md).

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

## Build

```text
dotnet tool restore
dotnet csharpier check .
dotnet build
dotnet test
```

Licence: MIT.
