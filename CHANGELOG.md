# Changelog

All notable changes to this repository. Nothing is published yet; the entries follow the slices
of the conversion.

## Unreleased

### Added

- Repository skeleton: contract, design lock, CI and release workflows (Actions paused), review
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
- Abstract open generic DataContracts remain skipped without OSJ0004 (source 1.0.4);
  tracked as an issue, not a behaviour change.

### Added (S3)

- `docs/aot-baseline.md`, `docs/integration-notes.md`.
