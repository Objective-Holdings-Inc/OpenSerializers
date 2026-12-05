# Glossary

- **Root**: a closed type listed in `[JsonSerializable(typeof(T))]` so the built-in
  System.Text.Json source generator emits a serializer for it.
- **Context**: a partial `JsonSerializerContext` that receives the generated roots. One context
  per project is the intended model until a host hands this package an explicit root set.
- **Graph walk**: starting from `[DataContract]` types in the compilation, following
  `[DataMember]` (and skipping `[IgnoreDataMember]` / `[JsonIgnore]`) to nested objects, enums,
  arrays, lists and dictionaries.
- **Open generic**: a type that still has unbound type parameters. It cannot be a JSON root.
  Closed instantiations found on members are registered.
- **Abstract open generic**: an abstract `[DataContract]` with unbound type parameters, used as
  a base so closed derived types can be roots. Skipped as a root and reported as OSJ0004 like any open generic.
- **Task**: the MSBuild task that runs before `CoreCompile` and writes `*.OpenJson.g.cs`.
- **STJ path**: System.Text.Json source generation. This repository. REST/OpenAPI JSON and
  other hosts that still need a `JsonSerializerContext`.
- **Strict wire codec**: OpenTransport.Serialization (JSON and MessagePack readers and writers
  generated from the same DataContract graph, no STJ context). A different repository.
- **Discovery**: the library that walks symbols and emits the root source. Used by the task;
  later also callable with an explicit root set from OpenEndpoints.
