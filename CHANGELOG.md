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
