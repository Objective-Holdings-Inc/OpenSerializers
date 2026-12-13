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
  year in which you crossed it. Contact `licensing@<DOMAIN — PLACEHOLDER, owner to fill>`.
- **No forks, ports or competing libraries**, for anyone, except a temporary fork used only to send us a pull request.
- **Contributions welcome** under our [Contributor License Agreement](https://github.com/Objective-Holdings-Inc/OpenSerializers/blob/main/CLA.md). See [CONTRIBUTING.md](https://github.com/Objective-Holdings-Inc/OpenSerializers/blob/main/CONTRIBUTING.md).

This summary is not the license. [LICENSE.md](https://github.com/Objective-Holdings-Inc/OpenSerializers/blob/main/LICENSE.md) is the binding text.

Versions published before `<EFFECTIVE DATE — PLACEHOLDER, owner to fill>` (up to commit
`aaecb4b8a3da6b1f0fb9d49018b3e194cf752d37`) were released under the MIT License and remain under it, for those versions
only.
