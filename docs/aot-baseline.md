# Native AOT baseline

Measured 2026-12-04 on `s3/cleanup` against `OpenSerializers.slnx` with
`TreatWarningsAsErrors`, `EnableAotAnalyzer`, `EnableTrimAnalyzer` and
`EnableSingleFileAnalyzer` on the runtime pack. New IL2026, IL3050, IL2090 or
IL2104 warnings outside this inventory fail the build.

The package is a **build-time generator**. Discovery and the MSBuild task run
inside the SDK process; they are exempt from `PublishAot`. The serializers STJ
emits from the generated roots must be AOT clean. The AOT publish smoke
(`tests/OpenSerializers.Json.AotSmoke`, DESIGN-LOCK D6) is a later slice. This
file is the inventory that slice replaces.

## Package status (measured in slice S3)

| Package | Native AOT | Evidence |
| --- | --- | --- |
| `OpenSerializers.Json` (runtime attribute + options helper) | compatible with annotated remainder A1 | `IsAotCompatible=true`; trim/AOT/single-file analyzers on; build 0/0 |
| `OpenSerializers.Json.Discovery` | **not a runtime package** | `IsAotCompatible=false`; AOT/trim/single-file analyzers off (MSBuild + Roslyn walk) |
| `OpenSerializers.Json.Tasks` | **not a runtime package** | `IsAotCompatible=false`; AOT/trim/single-file analyzers off (task host `net10.0`) |
| STJ-generated serializers from `*.OpenJson.g.cs` | compatible when the consumer uses the generated context | roots are closed `[JsonSerializable]` types; STJ source-gen emits AOT-friendly `JsonTypeInfo` |

## Recorded paths

| Id | Where | Why it remains | Replacement |
| --- | --- | --- | --- |
| A1 | `JsonSerializerOptionsExtensions.AddOpenJsonContext<TContext>` | reads `TContext.Default` by reflection (`Type.GetProperty`) so a generated context can be inserted without the caller constructing it | insert a `JsonSerializerContext` instance the caller already holds onto `JsonSerializerOptions.TypeInfoResolverChain`. Public surface is unchanged in this conversion (rename only). |

A1 is annotated `RequiresUnreferencedCode` and `RequiresDynamicCode`, and `TContext`
is marked `DynamicallyAccessedMembers(PublicProperties)`. An AOT host that calls
the helper will fail trim analysis until it switches to the direct insert.

## What was not measured here

- `dotnet publish -p:PublishAot=true` of a consumer. DESIGN-LOCK D6 names
  `PublishedBinaryRoundTripsGeneratedRoots`; that project does not exist yet.
- A consumer that uses `AddOpenJsonContext` under Native AOT will not trim clean
  (A1). A consumer that sets `TypeInfoResolver = SomeContext.Default` (the
  package-acceptance tests) is the AOT-clean path.
