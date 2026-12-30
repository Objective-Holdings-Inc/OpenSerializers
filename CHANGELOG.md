# Changelog

All notable changes to this repository. Nothing is published yet; the entries follow the slices
of the conversion.

## Unreleased

### Changed (reflection-free AddOpenJsonContext)

- Added public `IOpenJsonSerializerContext` (`public static abstract JsonSerializerContext DefaultContext { get; }`),
  implemented automatically by generated `[OpenJsonSerializerContext]` partials.
- Removed the reflection path (`GetDefaultContext` / `RequiresUnreferencedCode` / `RequiresDynamicCode` /
  `DynamicallyAccessedMembers`) from `JsonSerializerOptionsExtensions.AddOpenJsonContext<TContext>`, which now reads
  `TContext.DefaultContext` statically (closing `docs/aot-baseline.md` A1, pending build/publish confirmation).
- **Breaking for hand-written contexts:** `AddOpenJsonContext<TContext>` now constrains
  `where TContext : JsonSerializerContext, IOpenJsonSerializerContext`. Hand-written `JsonSerializerContext` subclasses
  that do not implement `IOpenJsonSerializerContext` fail to compile with `CS0311` until they add
  `static JsonSerializerContext IOpenJsonSerializerContext.DefaultContext => Default;`.

### Changed (license)

- The repository is licensed under the Objective Holdings Source-Available License 1.0 (`LICENSE.md`); it replaces the
  MIT license, and releases before its effective date stay available under MIT. New: `CLA.md`, the contribution rules
  in `CONTRIBUTING.md`, the pull request template, an SPDX file header on every owned code, build and script file
  (the emitted context source included, with its snapshot), and the NuGet license metadata (`PackageLicenseFile`, license acceptance, copyright,
  `source-available` tag, `LICENSE.md` packed). `THIRD-PARTY-NOTICES.md` for the Roslyn assemblies the package ships under `tasks/` is packed with the package; the repository's own
  `THIRD-PARTY-NOTICES.md` also attributes the vendored process skills.

### Added (explicit-root API)

- Added `JsonSerializableRootCollector.Collect(Compilation, IReadOnlyList<ITypeSymbol>)` and
  `JsonSerializableRootCollector.Collect(Compilation, IReadOnlyList<ITypeSymbol>, DiscoveryOptions?)`
  to walk only an explicit root set without requiring `[OpenJsonSerializerContext]` or scanning
  unused `[DataContract]` types in the compilation (OpenSerializers#2).
- Added `OSJ0010` error diagnostics for unusable explicit roots, `OSJ0004` error diagnostics for
  explicit open generics (top-level or nested), bounded constructed-type nesting depth with
  iterative `O(V+E)` framework-graph reachability, keyword identifier escaping and C# identifier
  validation, explicit `\n` line endings in `OpenJsonContextSourceEmitter`, and
  `DiscoveredContext.EmitJsonSerializerContextBase` so the synthetic `OpenJsonSerializerContext`
  declares `: global::System.Text.Json.Serialization.JsonSerializerContext`.

### Changed (discovery diagnostics)

- Attribute-based discovery now also emits `OSJ0010` errors for unresolvable polymorphic derived
  types. A type whose graph contains a non-JSON framework type is still skipped silently,
  regardless of member declaration order.
- `GenerateOpenJsonSerializerContexts` now compiles against SDK-resolved `ReferencePaths`,
  deduplicating multiple CoreLibs and failing with `OSJ0006` (deleting the stamp) if no usable
  CoreLib (`System.Object`) resolves, so consumer target-framework BCL types stay single-CoreLib
  without ambiguity.

### Changed (first surface)

- Tests migrated from xunit to TUnit 1.76.45 on Microsoft.Testing.Platform (`global.json` selects
  the runner). `Verify.Xunit` became `Verify.TUnit`; `xunit`, `xunit.runner.visualstudio`,
  `Microsoft.NET.Test.Sdk`, `coverlet.collector` and the unused
  `Microsoft.CodeAnalysis.CSharp.SourceGenerators.Testing.XUnit` are gone from the central package
  versions, and `coverage.runsettings` with them (OpenSerializers-archive#8).
- Package tests write below the git-ignored `artifacts/package-tests/<guid>` of the repository, not
  the system temp folder, and cleanup no longer swallows exceptions: only `IOException` and
  `UnauthorizedAccessException` are logged, everything else escapes; the timeout kill ignores only
  `InvalidOperationException` (OpenSerializers-archive#12, OpenSerializers-archive#13).
- Test locals `msj0004` and `msj0009` renamed to `osj0004` and `osj0009` (OpenSerializers-archive#14).
- Recorded in `AGENTS.md` that this repository has no runtime to instrument and so no
  OpenTelemetry (OpenSerializers-archive#9).
- Abstract open generic DataContracts now report OSJ0004 when skipped as roots, like concrete
  open generics (summary by default, `OpenJsonWarnOpenGenerics=none` silences). Closed derived
  types stay roots. This reverses the source 1.0.4 silent skip (OpenSerializers-archive#5).

### Removed

- The `release-beta` and `release-production` workflows: they pushed this repository's package to nuget.org on
  their own. The release train of OpenTransport.NET packs and pushes all the packages of the five repositories
  in lockstep behind an approval (OpenSerializers#8).
- FluentAssertions 8.11.0 (Xceed non-commercial community licence): no commercial or
  community-licensed test dependencies in this repository. Every assertion is translated one for
  one to TUnit's built-in assertions, and the new `Scripts/BannedPackages.cs` fails on a banned
  package id, or an id that starts with one (`bannedPackages`), in a tracked project file
  (`*.csproj`, `*.fsproj`, `*.vbproj`, `*.props`, `*.targets`), `packages.lock.json` or
  `#:package` directive, reading each file as a whole. It needs no private pattern, and CI runs it
  on every change.
- `JsonSchema.Net`, `JsonPointer.Net` and `Json.More.Net` are banned too (owner decision of
  2026-12-06, spec issue OpenTransport-archive#87): they join `bannedPackages` in `Scripts/BannedPackages.cs`, and the new
  `Scripts/banned-packages-selftest.sh`, which CI runs before the scan, checks each id and form.

### Added

- Repository skeleton: contract, design lock, CI workflows (Actions paused), review
  skills, VERSION lockstep at `0.1.0`.
- Fresh-tree import of MinimalSerializers at
  `b47380afc91f1fc4aba02867910f796c251978e7` (see `docs/provenance.md`). Version here is
  `0.1.0`, not the source package's 1.0.7.

### Changed

- Rename MinimalSerializers to OpenSerializers (`.Json` family kept). Packages, namespaces,
  assemblies, MSBuild properties/targets, generated-file suffix, and diagnostic ids (`MSJ` to
  `OSJ`). Full table in `docs/provenance.md`.

### Changed (S3 cleanup)

- Nullable, XML docs on the public surface, csharpier, `AnalysisLevel` latest-all,
  warnings as errors, 0/0 on `OpenSerializers.slnx`.
- Public API baseline (`PublicAPI.Shipped.txt` empty, `PublicAPI.Unshipped.txt` filled)
  on `OpenSerializers.Json` and `OpenSerializers.Json.Discovery`.
- Runtime pack `IsAotCompatible=true` with trim/AOT/single-file analyzers.
  Discovery and the MSBuild task are build-time (`IsAotCompatible=false`).
  `AddOpenJsonContext` is annotated `RequiresUnreferencedCode` /
  `RequiresDynamicCode` (see `docs/aot-baseline.md` A1).
- Architecture guards D1 and D5.
- Abstract open generic DataContracts remain skipped as roots (S3 kept source 1.0.4 behaviour,
  no OSJ0004); see the first-surface entry below for the change (OpenSerializers-archive#5).

### Added (S3)

- `docs/aot-baseline.md`, `docs/integration-notes.md`.
