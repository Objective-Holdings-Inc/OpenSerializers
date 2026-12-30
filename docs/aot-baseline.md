# Native AOT baseline

Measured 2026-12-04 on `s3/cleanup` against `OpenSerializers.slnx` with
`TreatWarningsAsErrors`, `EnableAotAnalyzer`, `EnableTrimAnalyzer` and
`EnableSingleFileAnalyzer` on the runtime pack. New IL2026, IL3050, IL2090 or
IL2104 warnings outside this inventory fail the build.

The package is a **build-time generator**. Discovery and the MSBuild task run
inside the SDK process; they are exempt from `PublishAot`. The serializers STJ
emits from the generated roots must be AOT clean. The AOT publish smoke test
(`tests/OpenSerializers.Json.AotSmoke`, DESIGN-LOCK D6) exists at
`tests/OpenSerializers.Json.AotSmoke/AotSmokeTests.cs::PublishedBinaryRoundTripsGeneratedRoots`
and has been run successfully on this host (Native AOT publish + execute,
zero IL2026/IL3050/IL2090/IL2104, consumer exit 0 / `ok-aot`).

## Package status (measured in slice S3)

| Package | Native AOT | Evidence |
| --- | --- | --- |
| `OpenSerializers.Json` (runtime attribute + options helper) | compatible (no reflection remainders) | `IsAotCompatible=true`; trim/AOT/single-file analyzers on; A1 eliminated via `IOpenJsonSerializerContext`; AOT smoke uses `AddOpenJsonContext<TContext>` under `PublishAot` |
| `OpenSerializers.Json.Discovery` | **not a runtime package** | `IsAotCompatible=false`; AOT/trim/single-file analyzers off (MSBuild + Roslyn walk) |
| `OpenSerializers.Json.Tasks` | **not a runtime package** | `IsAotCompatible=false`; AOT/trim/single-file analyzers off (task host `net10.0`) |
| STJ-generated serializers from `*.OpenJson.g.cs` | compatible when the consumer uses the generated context | roots are closed `[JsonSerializable]` types; STJ source-gen emits AOT-friendly `JsonTypeInfo` |

## Recorded paths

| Id | Where | Status | Resolution |
| --- | --- | --- | --- |
| A1 | `JsonSerializerOptionsExtensions.AddOpenJsonContext<TContext>` | **Eliminated (2026-12-29)** | Generated `[OpenJsonSerializerContext]` partials implement `IOpenJsonSerializerContext` (`static abstract JsonSerializerContext DefaultContext { get; }`), so `AddOpenJsonContext<TContext>` reads `TContext.DefaultContext` statically with zero reflection or `RequiresUnreferencedCode`/`RequiresDynamicCode` annotations. Confirmed under `dotnet publish -p:PublishAot=true` by `AotSmokeTests`. |

No reflection-based runtime paths remain in `OpenSerializers.Json`.

## AOT consumer path (measured)

- DESIGN-LOCK D6 guard
  `tests/OpenSerializers.Json.AotSmoke/AotSmokeTests.cs::PublishedBinaryRoundTripsGeneratedRoots`
  packs `OpenSerializers.Json`, publishes a Native AOT consumer, and executes it.
- The consumer wires the generated context with reflection-free
  `AddOpenJsonContext<ConsumerJsonContext>()`, resolves `JsonTypeInfo` from the
  options chain, and round-trips with `JsonSerializer` overloads that take a
  `JsonSerializerContext` (preserving `JsonSourceGenerationOptions` camelCase).
- Setting `TypeInfoResolver = SomeContext.Default` alone is not sufficient for
  reflection-based `JsonSerializer` overloads; use context / `JsonTypeInfo<T>`
  overloads (as in the AOT smoke test and `AddOpenJsonContextPackageTests`).
