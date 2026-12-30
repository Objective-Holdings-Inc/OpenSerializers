# Integration notes

This repository's job in the conversion is the STJ root emitter: discover
`[DataContract]` graphs, write `[JsonSerializable]` roots before `CoreCompile`,
let the built-in System.Text.Json source generator emit serializers. It does
**not** replace OpenTransport.Serialization. Nothing here is wired into
OpenEndpoints or OpenTransport yet.

## What this package is today

A consuming project:

1. References `OpenSerializers.Json`.
2. Declares one partial `JsonSerializerContext` tagged
   `[OpenJsonSerializerContext]`.
3. The MSBuild task walks **every** `[DataContract]` in that compilation,
   writes `*.OpenJson.g.cs`, and STJ source-gen runs in the same build.

Limits carried from the source package: open generics are skipped as roots
(abstract or not, each skip is reported as OSJ0004), no polymorphism, one
context per project, `DataMember.Name` is not mapped onto `[JsonPropertyName]`.

## OpenEndpoints

OpenEndpoints DESIGN-LOCK D10 and plan section 2.8: JSON serializers are
discovered from the **endpoint graph**. The host declares no serializer
context and tags nothing beyond `[DataContract]` / `[DataMember]`. No manual
`[JsonSerializable]` lists.

The **strict** path for endpoint request and response bytes is
OpenTransport.Serialization (runtime) plus
OpenTransport.Serialization.Generator.Core (`Emit(IEnumerable<ITypeSymbol> roots, …)`).
OpenEndpoints.Generator finds every request and response type, plus the
library's problem types, and hands that set to the OpenTransport core. That
path does not use this package.

This package is the STJ path, for hosts that still need a
`JsonSerializerContext` (REST/OpenAPI JSON until that host moves, and any
other STJ consumer). For OpenEndpoints to drive STJ the same way D10 drives
the strict codec, `JsonSerializableRootCollector` now exposes explicit-root
`Collect` overloads alongside the attribute-based MSBuild path:

```csharp
DiscoveryResult Collect(
    Compilation compilation,
    IReadOnlyList<ITypeSymbol> roots);

DiscoveryResult Collect(
    Compilation compilation,
    IReadOnlyList<ITypeSymbol> roots,
    DiscoveryOptions? options);
```

### Explicit-root discovery contract

- No `[OpenJsonSerializerContext]` on user types. The caller supplies the
  explicit roots directly.
- Walks **from those roots only** (nested DataContracts, collections,
  dictionaries as today), not from every DataContract in the compilation.
- Registers every usable explicit root as requested (including primitives,
  `Nullable<T>`, and explicit collection/array/dictionary roots regardless of
  `DiscoveryOptions.Include*`, while member discovery still honors those
  options).
- Returns one synthetic `DiscoveredContext` (`OpenJsonSerializerContext`,
  deriving from `JsonSerializerContext`) with `DiscoveredRoot` values (display
  name + optional `TypeInfoPropertyName`). The caller can emit that synthetic
  context directly via `OpenJsonContextSourceEmitter.Emit`, or construct its
  own `DiscoveredContext` with its chosen namespace, type name, and
  accessibility.
- Reports `OSJ0004` (`Error`) for any explicit root that is or contains an
  open generic (including abstract open generics) and `OSJ0010` (`Error`) for
  any unusable explicit root (null, `object`, `void`, ref-like struct,
  unresolved error type, static class, delegate, bare type parameter, pointer,
  non-collection interface, abstract type, file-local/inaccessible type,
  invalid C# identifier, constructed-type depth limit exceeded, non-JSON
  framework graph, or unresolvable polymorphic derived type (ambiguous generic
  match, failed unification, or violated generic constraint)). Attribute-based
  discovery also reports `OSJ0010` for unresolvable polymorphic derived types
  and constructed-type depth, node, ambiguous type-expansion, per-definition
  instance, or total reachable-type limits.
- One generated context per compilation is enough until OpenEndpoints says
  otherwise. The context type name is OpenEndpoints' choice (DESIGN-LOCK D4
  guard `CollectAcceptsExplicitRootTypes` is satisfied by the explicit-root
  API).

## OpenTransport

OpenTransport.Serialization is the strict JSON and MessagePack wire codec
(Roslyn generator, no STJ context). This repository does not reference it
(DESIGN-LOCK D5).

STJ is still needed on the OpenTransport side for:

- **REST / OpenAPI legacy JSON** until those hosts move onto the strict codec.
- **The catalog reader** (JSON catalog documents are not the wire codec).

Those hosts can keep referencing `OpenSerializers.Json` as a normal STJ
consumer (`[OpenJsonSerializerContext]` + DataContract graphs) until they
either move to the strict codec or, if a generator already has the root set,
call the explicit-root API above.

## Concrete next steps

1. Owner: confirm whether OpenEndpoints REST handlers will ever use STJ, or
   only OpenTransport.Serialization. If only the strict codec, this package
   is not an OpenEndpoints dependency and the explicit-root API waits for a
   different STJ host.
2. Keep the attribute path for existing consumers while callers that already
   know their root set use the explicit-root `Collect(Compilation, IReadOnlyList<ITypeSymbol>, ...)`
   overloads.
3. OpenTransport catalog reader: list the catalog DTO types and decide
   whether they are a DataContract graph this package can discover, or a
   hand-written STJ context.
4. AOT smoke (`PublishedBinaryRoundTripsGeneratedRoots`): a consumer that
   exercises the generated context under `PublishAot=true`, including
   `AddOpenJsonContext<TContext>` (A1 is closed via
   `IOpenJsonSerializerContext`, pending build/publish confirmation; see
   `docs/aot-baseline.md`).
5. Product repos still on `MinimalSerializers.Json` 1.0.7 switch the
   PackageReference to `OpenSerializers.Json` after the first private pack,
   and rename `[MinimalJsonSerializerContext]` /
   `AddMinimalJsonContext` to the S2 names.

## Open questions for the owner

1. **Resolved (2026-12-29) — OpenEndpoints (Option A):** DTO projects declare
   `[OpenJsonSerializerContext]` and wire `options.AddOpenJsonContext<T>()`
   (zero-reflection). `OpenEndpoints` takes no `OpenSerializers.Json` package
   or MSBuild-task dependency, and its generated REST handlers stay on
   `OpenTransport.Serialization`.
2. **Resolved (2026-12-29) — Explicit-root `Collect` / emitter ownership:**
   Under Option A, `OpenEndpoints` does not call `OpenSerializers.Json`.
   `Collect(Compilation, IReadOnlyList<ITypeSymbol>, ...)` stays available in
   `OpenSerializers.Json.Discovery` for callers that already hold explicit root
   sets, with no active `OpenEndpoints` caller under this ruling.
3. **Resolved (2026-12-29) — OpenTransport:** `"Not at all"` — no
   `OpenSerializers` involvement with `OpenTransport` DTOs; `OpenTransport` D10
   stands unchanged.
4. **Resolved:** Abstract open generic DataContracts report `OSJ0004` warning
   in attribute discovery (test
   `Abstract_open_generic_datacontract_warns_osj0004_and_closed_derived_type_stays_a_root`).
   In the explicit-root API (`Collect(Compilation, IReadOnlyList<ITypeSymbol>, ...)`),
   any open generic (abstract or concrete, top-level or nested) reports
   `OSJ0004` as an **Error** so explicit roots are never silently skipped.
5. **Resolved (2026-12-29):** `AddOpenJsonContext<TContext>` is no longer
   reflection-based. Generated `[OpenJsonSerializerContext]` partials implement
   `IOpenJsonSerializerContext` (`static abstract DefaultContext`), keeping the
   helper as a source-generated, Native AOT-clean path with no trim/AOT
   annotations.
   - **Intentional breaking generic constraint:** `AddOpenJsonContext<TContext>`
     now constrains `where TContext : JsonSerializerContext, IOpenJsonSerializerContext`.
     `[OpenJsonSerializerContext]`-attributed partials implement
     `IOpenJsonSerializerContext` automatically via the generator. Hand-written
     `JsonSerializerContext` subclasses that do not implement
     `IOpenJsonSerializerContext` fail to compile with `CS0311` until they add
     `static JsonSerializerContext IOpenJsonSerializerContext.DefaultContext => Default;`.
