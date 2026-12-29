# Provenance

The first sources in this repository were imported once, as a fresh tree, from the public
MIT package **MinimalSerializers** at source commit
`b47380afc91f1fc4aba02867910f796c251978e7` (NuGet `MinimalSerializers.Json` 1.0.7). No
history was carried over. The import is mechanical and byte for byte for every non-project
source file, apart from the exclusions below. Later slices rename types and MSBuild
properties; they are not byte-identical. The imported sources are relicensed under `LICENSE.md`, on the basis of the
copyright assignment of <DATE — PLACEHOLDER, owner to fill>.

| Source path | Path here |
| --- | --- |
| `src/MinimalSerializers.Json` | `src/MinimalSerializers.Json` |
| `src/MinimalSerializers.Json.Discovery` | `src/MinimalSerializers.Json.Discovery` |
| `src/MinimalSerializers.Json.Tasks` | `src/MinimalSerializers.Json.Tasks` |
| `tests/MinimalSerializers.Json.Tests` | `tests/MinimalSerializers.Json.Tests` |
| `tests/MinimalSerializers.Json.Package.Tests` | `tests/MinimalSerializers.Json.Package.Tests` |
| `samples/` | `samples/` |
| `benchmarks/` | `benchmarks/` |
| `Directory.Packages.props` | `Directory.Packages.props` |
| `NuGet.Config` | `NuGet.Config` |
| `MinimalSerializers.slnx` | `MinimalSerializers.slnx` |
| `coverage.runsettings` | dropped: it configured `coverlet.collector`, removed with xunit (TUnit runs on Microsoft.Testing.Platform) |
| `.csharpierignore` | `.csharpierignore` |
| `RELEASE_NOTES.md` | `RELEASE_NOTES.md` |

The root `Directory.Build.props` does not set `TargetFramework`: the pack host multi-targets `net10.0;net11.0` (task host stays `net10.0` so a .NET 10 SDK can load it) and both properties together fail the SDK. Each project file keeps the TFM from the source.

Project files are unchanged in this slice except that this repository's `Directory.Build.props`
(authors Objective Holdings, VERSION lockstep `0.1.0`) applies, and
`src/`, `tests/`, `samples/` and `benchmarks/` each import a local `Directory.Build.props` so
the tree builds on its own: implicit usings (as in the source root props), documentation
generation off (CS1591 would fail every imported type; XML docs land in S3), analyzer level
`none` and code-style-in-build off (tightened in S3). The package-acceptance fixture reads the
`VERSION` file instead of a `VersionPrefix` property that this repository does not use.

Excluded from the import:

- the source `AGENTS.md`, `.agents/` skills and `.github/workflows` (this repository has its
  own contract, review skills and paused workflows);
- the source `LICENSE` (copyright named a person; `LICENSE.md` here is the Objective Holdings Inc license);
- the source `Directory.Build.props` (authors, company, product and 1.0.7 version prefix; this
  repository's root props replace it);
- the source `README.md` (describes the published package; this repository's README replaces
  it);
- `PUBLISHING.md` and `scripts/publish-nuget.sh` (this repository does not publish);
- `.env.example`, source `.editorconfig`, `.gitignore`, `global.json` and `.config/` (this
  repository already has those).

## S2 rename

Behaviour is unchanged. Public surface is the same types and properties with new names.

| From | To |
| --- | --- |
| `MinimalSerializers.Json` (package, namespace, assembly, folder) | `OpenSerializers.Json` |
| `MinimalSerializers.Json.Discovery` | `OpenSerializers.Json.Discovery` |
| `MinimalSerializers.Json.Tasks` | `OpenSerializers.Json.Tasks` |
| `MinimalSerializers.Json.Tests` | `OpenSerializers.Json.Tests` |
| `MinimalSerializers.Json.Package.Tests` | `OpenSerializers.Json.Package.Tests` |
| `MinimalSerializers.Json.Benchmarks` | `OpenSerializers.Json.Benchmarks` |
| `MinimalSerializers.slnx` | `OpenSerializers.slnx` |
| `MinimalJsonSerializerContextAttribute` | `OpenJsonSerializerContextAttribute` |
| `AddMinimalJsonContext` | `AddOpenJsonContext` |
| `GenerateMinimalJsonSerializerContexts` | `GenerateOpenJsonSerializerContexts` |
| `MinimalJsonContextSourceEmitter` | `OpenJsonContextSourceEmitter` |
| `MinimalJsonSerializerEnabled` | `OpenJsonSerializerEnabled` |
| `MinimalJsonEmitArrays` | `OpenJsonEmitArrays` |
| `MinimalJsonEmitList` | `OpenJsonEmitList` |
| `MinimalJsonEmitDeclaredCollections` | `OpenJsonEmitDeclaredCollections` |
| `MinimalJsonEmitDictionaries` | `OpenJsonEmitDictionaries` |
| `MinimalJsonWarnOpenGenerics` | `OpenJsonWarnOpenGenerics` |
| `MinimalJson_EnableDesignTime` | `OpenJson_EnableDesignTime` |
| `MinimalJson_*` targets and properties | `OpenJson_*` |
| `*.MinimalJson.g.cs` | `*.OpenJson.g.cs` |
| `minimaljson/` intermediates, `stamp.minimaljson` | `openjson/`, `stamp.openjson` |
| Diagnostic prefix `MSJ` (`MSJ0001`–`MSJ0009`) | `OSJ` (`OSJ0001`–`OSJ0009`) |

## S3 cleanup

Behaviour is unchanged except documentation and analyzer tightness. Public surface is
the S2 names plus XML docs, null guards, comparison operators on `DiscoveredRoot`
(CA1036), and AOT annotations on `AddOpenJsonContext` (no new overload).

`OSJ0001`–`OSJ0009` are MSBuild/task diagnostics, not Roslyn analyzer diagnostics, so
this repository has no `AnalyzerReleases.*.md`.

Behaviour change from the source package (issue OpenSerializers-archive#5): abstract open generic `[DataContract]`
types are still skipped as roots, but now report OSJ0004 like concrete open generics. Source
1.0.4 skipped them silently (test `Abstract_open_generic_datacontract_does_not_warn`); that test
is replaced by `Abstract_open_generic_datacontract_warns_osj0004_and_closed_derived_type_stays_a_root`.
`OpenJsonWarnOpenGenerics=none` silences OSJ0004 for both.
