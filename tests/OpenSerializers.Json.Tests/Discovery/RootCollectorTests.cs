// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using OpenSerializers.Json.Discovery;
using OpenSerializers.Json.Tests.Infrastructure;

namespace OpenSerializers.Json.Tests.Discovery;

public sealed class RootCollectorTests
{
    private const string CONTEXT_AND_MODELS = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.Serialization;
        using System.Text.Json.Serialization;
        using OpenSerializers.Json;

        namespace Tests;

        public enum Status
        {
            [EnumMember(Value = "open")]
            Open = 0,
            Closed = 1,
        }

        [DataContract]
        public sealed class ChildDto
        {
            [DataMember]
            public required string Name { get; init; }
        }

        [DataContract]
        public sealed class ParentDto
        {
            [DataMember]
            public required ChildDto Child { get; init; }

            [DataMember]
            public required List<ChildDto> Children { get; init; }

            [DataMember]
            public required IReadOnlyCollection<string> Tags { get; init; }

            [DataMember]
            public required IReadOnlyDictionary<string, int> Counts { get; init; }

            [DataMember]
            public required Status Status { get; init; }

            [DataMember]
            public required byte[] Blob { get; init; }

            [DataMember]
            public required DateOnly Day { get; init; }

            [DataMember]
            public string? Notes { get; init; }
        }

        [DataContract]
        public sealed class WrapperDto<T>
        {
            [DataMember]
            public required T Value { get; init; }
        }

        [OpenJsonSerializerContext]
        public partial class TestJsonContext : JsonSerializerContext;
        """;

    [Test]
    public async Task Discovers_nested_graph_and_collection_roots()
    {
        var compilation = CompilationHelper.Create(CONTEXT_AND_MODELS);
        var result = JsonSerializableRootCollector.Collect(compilation);

        await Assert.That(result.Contexts).HasSingleItem();
        var ctx = result.Contexts[0];
        await Assert.That(ctx.IsPartial).IsTrue();
        await Assert.That(ctx.DerivesFromJsonSerializerContext).IsTrue();
        await Assert.That(ctx.EmitOpenJsonContextInterface).IsTrue();
        await Assert.That(ctx.TypeName).IsEqualTo("TestJsonContext");

        var roots = ctx.RootTypeDisplayNames;
        await Assert.That(roots).Contains(r => r.Contains("ParentDto") && !r.Contains("List") && !r.EndsWith("[]"));
        await Assert.That(roots).DoesNotContain(r => r.Contains("ParentDto[]"));
        await Assert.That(roots).DoesNotContain(r => r.Contains("List<") && r.Contains("ParentDto"));
        await Assert.That(roots).Contains(r => r.Contains("ChildDto"));
        await Assert.That(roots).Contains(r => r.Contains("List<") && r.Contains("ChildDto"));
        await Assert.That(roots).Contains(r => r.Contains("Status"));
        await Assert.That(roots).Contains(r => r.Contains("Dictionary"));
        await Assert.That(roots).Contains(r => r.Contains("IReadOnlyCollection") && r.Contains("string"));

        // Collection wrappers that appear as members get explicit TypeInfoPropertyName.
        await Assert
            .That(ctx.Roots)
            .Contains(r =>
                r.TypeDisplayName.Contains("List<")
                && r.TypeDisplayName.Contains("ChildDto")
                && r.TypeInfoPropertyName != null
                && r.TypeInfoPropertyName.StartsWith("ListOf_", StringComparison.Ordinal)
            );
    }

    [Test]
    public async Task Discovers_list_members_from_global_usings_without_file_using()
    {
        const string GLOBAL_USINGS = "global using System.Collections.Generic;";
        const string SOURCE = """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests;

            [DataContract]
            public sealed class ChildDto
            {
                [DataMember]
                public required string Name { get; init; }
            }

            [DataContract]
            public sealed class ParentDto
            {
                [DataMember]
                public required List<ChildDto> Children { get; init; }

                [DataMember]
                public required IReadOnlyList<string> Tags { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class TestJsonContext : JsonSerializerContext;
            """;

        var compilation = CompilationHelper.Create(GLOBAL_USINGS, SOURCE);
        var result = JsonSerializableRootCollector.Collect(compilation);
        var roots = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(roots).Contains(r => r.Contains("List<") && r.Contains("ChildDto"));
        await Assert.That(roots).Contains(r => r.Contains("IReadOnlyList") && r.Contains("string"));
    }

    [Test]
    public async Task Skips_JsonElement_DataMember_and_does_not_emit_JsonValueKind()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests;

            [DataContract]
            public sealed class EnvelopeDto
            {
                [DataMember]
                public JsonElement? Body { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class TestJsonContext : JsonSerializerContext;
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        await Assert
            .That(compilation.GetTypeByMetadataName("System.Text.Json.JsonElement"))
            .IsNotNull()
            .Because("the test compilation must resolve JsonElement");
        var result = JsonSerializableRootCollector.Collect(compilation);

        await Assert.That(result.Contexts).HasSingleItem();
        var names = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(names).Contains(r => r.Contains("EnvelopeDto") && !r.Contains("List") && !r.EndsWith("[]"));
        await Assert.That(names).DoesNotContain(r => r.Contains("JsonElement"));
        await Assert.That(names).DoesNotContain(r => r.Contains("JsonValueKind"));
        await Assert.That(names).DoesNotContain(r => r.Contains("JsonDocument"));
        await Assert.That(names).DoesNotContain(r => r.Contains("JsonNode"));
    }

    [Test]
    public async Task Skips_IFormFile_DataContract_as_json_root()
    {
        const string SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Microsoft.AspNetCore.Http
            {
                public interface IFormFile
                {
                    string FileName { get; }
                    Stream OpenReadStream();
                }
            }

            namespace Tests
            {
                [DataContract]
                public sealed class OkDto
                {
                    [DataMember]
                    public string Name { get; init; }
                }

                [DataContract]
                public sealed class UploadDto
                {
                    [DataMember]
                    public Microsoft.AspNetCore.Http.IFormFile File { get; init; }
                }

                [DataContract]
                public sealed class WrapperDto
                {
                    [DataMember]
                    public UploadDto Upload { get; init; }
                }

                [OpenJsonSerializerContext]
                public partial class TestJsonContext : JsonSerializerContext;
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var result = JsonSerializableRootCollector.Collect(compilation);

        await Assert.That(result.Contexts).HasSingleItem();
        var names = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(names).Contains(r => r.Contains("OkDto") && !r.Contains("List") && !r.EndsWith("[]"));
        await Assert.That(names).DoesNotContain(r => r.Contains("UploadDto"));
        await Assert.That(names).DoesNotContain(r => r.Contains("WrapperDto"));
        await Assert.That(names).DoesNotContain(r => r.Contains("IFormFile"));
        await Assert.That(names).DoesNotContain(r => r.Contains("Stream"));
    }

    [Test]
    public async Task Skips_open_generic_datacontract_with_summary_warning_by_default()
    {
        var compilation = CompilationHelper.Create(CONTEXT_AND_MODELS);
        var result = JsonSerializableRootCollector.Collect(compilation);
        var osj0004 = result.Diagnostics.Where(d => d.Id == "OSJ0004").ToList();
        await Assert.That(osj0004).HasSingleItem();
        await Assert.That(osj0004[0].Message).Contains("Skipped");
        await Assert.That(osj0004[0].Message).Contains("open generic");
        await Assert.That(result.Contexts[0].RootTypeDisplayNames).DoesNotContain(r => r.Contains("WrapperDto<T>"));
    }

    [Test]
    public async Task Open_generic_warning_mode_all_emits_per_type()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            [DataContract]
            public sealed class A<T>
            {
                [DataMember] public required T Value { get; init; }
            }

            [DataContract]
            public sealed class B<T>
            {
                [DataMember] public required T Value { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;
        var compilation = CompilationHelper.Create(SOURCE);
        var result = JsonSerializableRootCollector.Collect(
            compilation,
            new DiscoveryOptions { OpenGenericWarningMode = OpenGenericWarningMode.All }
        );
        var openGeneric = result.Diagnostics.Where(d => d.Id == "OSJ0004").ToList();
        await Assert.That(openGeneric).Count().IsEqualTo(2);
        await Assert.That(openGeneric).All(d => d.Message.Contains("was skipped"));
    }

    [Test]
    public async Task Abstract_open_generic_datacontract_warns_osj0004_and_closed_derived_type_stays_a_root()
    {
        const string SOURCE = """
            using System;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            [DataContract]
            public abstract record AbstractOpenGenericDto<TFields>
                where TFields : Enum
            {
                [DataMember] public int? Skip { get; init; }
            }

            [DataContract]
            public sealed record ClosedRequest : AbstractOpenGenericDto<DayOfWeek>;

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;
        var compilation = CompilationHelper.Create(SOURCE);
        var result = JsonSerializableRootCollector.Collect(
            compilation,
            new DiscoveryOptions { OpenGenericWarningMode = OpenGenericWarningMode.All }
        );
        var osj0004 = result.Diagnostics.Where(d => d.Id == "OSJ0004").ToList();
        await Assert.That(osj0004).HasSingleItem();
        await Assert.That(osj0004[0].Message).Contains("AbstractOpenGenericDto<TFields>");
        await Assert.That(result.Contexts[0].RootTypeDisplayNames).Contains(r => r.Contains("ClosedRequest"));
        await Assert
            .That(result.Contexts[0].RootTypeDisplayNames)
            .DoesNotContain(r => r.Contains("AbstractOpenGenericDto"));
    }

    [Test]
    public async Task Open_generic_warning_mode_none_is_silent()
    {
        var compilation = CompilationHelper.Create(CONTEXT_AND_MODELS);
        var result = JsonSerializableRootCollector.Collect(
            compilation,
            new DiscoveryOptions { OpenGenericWarningMode = OpenGenericWarningMode.None }
        );
        await Assert.That(result.Diagnostics).DoesNotContain(d => d.Id == "OSJ0004");
    }

    [Test]
    public async Task List_dto_name_gets_mangled_list_roots_without_short_name_collision()
    {
        const string SOURCE = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            [DataContract]
            public sealed record MoneyDetailsDto
            {
                [DataMember] public required string Id { get; init; }
            }

            // Common API naming: "list response" DTOs that collide with List<T> short names.
            [DataContract]
            public sealed record ListMoneyDetailsDto
            {
                [DataMember] public required MoneyDetailsDto[] Items { get; init; }
                [DataMember] public required List<MoneyDetailsDto> More { get; init; }
            }

            [DataContract]
            public sealed record ListOrderDto
            {
                [DataMember] public required string Id { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;
        var compilation = CompilationHelper.Create(SOURCE);
        var result = JsonSerializableRootCollector.Collect(compilation);
        var ctx = result.Contexts[0];

        await Assert
            .That(ctx.Roots)
            .Contains(r =>
                r.TypeDisplayName.Contains("ListMoneyDetailsDto", StringComparison.Ordinal)
                && !r.TypeDisplayName.Contains("List<", StringComparison.Ordinal)
                && r.TypeInfoPropertyName == null
            );

        var listOfMoney = ctx.Roots.Single(r =>
            r.TypeDisplayName.Contains("List<", StringComparison.Ordinal)
            && r.TypeDisplayName.Contains("MoneyDetailsDto", StringComparison.Ordinal)
            && !r.TypeDisplayName.Contains("ListMoney", StringComparison.Ordinal)
        );
        await Assert.That(listOfMoney.TypeInfoPropertyName).IsNotNull().And.IsNotEmpty();
        await Assert.That(listOfMoney.TypeInfoPropertyName).StartsWith("ListOf_");

        // Emitted attributes must use TypeInfoPropertyName for List<> roots.
        var emit = OpenJsonContextSourceEmitter.Emit(ctx);
        await Assert.That(emit).Contains("TypeInfoPropertyName = \"ListOf_");
        await Assert
            .That(emit)
            .Contains("typeof(global::System.Collections.Generic.List<global::Tests.MoneyDetailsDto>)");
        // User DTO keeps bare registration (no forced rename unless colliding with another DTO).
        await Assert.That(emit).Contains("[JsonSerializable(typeof(global::Tests.ListMoneyDetailsDto))]");
        await Assert.That(emit).Contains("[JsonSerializable(typeof(global::Tests.ListOrderDto))]");

        // All TypeInfoPropertyName values must be unique.
        var names = ctx
            .Roots.Where(r => r.TypeInfoPropertyName is not null)
            .Select(r => r.TypeInfoPropertyName!)
            .ToList();
        await Assert.That(names).HasDistinctItems();
    }

    [Test]
    public async Task Generic_dto_inheritance_emits_OSJ0009()
    {
        const string SOURCE = """
            using System;
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            public enum CategoryFields
            {
                Name = 0,
                Code = 1,
            }

            [DataContract]
            public record QuerySubGroupResultDto<TFields>
                where TFields : Enum
            {
                [DataMember] public required TFields FieldName { get; init; }
                [DataMember] public required string? Value { get; init; }
            }

            [DataContract]
            public sealed record QueryGroupResultDto<TFields> : QuerySubGroupResultDto<TFields>
                where TFields : Enum
            {
                [DataMember]
                public IReadOnlyCollection<QuerySubGroupResultDto<TFields>>? SubGroupResults { get; init; }
            }

            [DataContract]
            public sealed record HolderDto
            {
                [DataMember]
                public required QueryGroupResultDto<CategoryFields> Group { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;
        var compilation = CompilationHelper.Create(SOURCE);
        var result = JsonSerializableRootCollector.Collect(compilation);

        var osj0009 = result.Diagnostics.Where(d => d.Id == "OSJ0009").ToList();
        await Assert.That(osj0009).IsNotEmpty();
        await Assert.That(osj0009).Contains(d => d.Message.Contains("CS0102", StringComparison.Ordinal));
        await Assert
            .That(osj0009)
            .Contains(d =>
                d.Message.Contains("QueryGroupResultDto", StringComparison.Ordinal)
                && d.Message.Contains("QuerySubGroupResultDto", StringComparison.Ordinal)
            );

        // Closed constructions still registered.
        var roots = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(roots).Contains(r => r.Contains("QueryGroupResultDto") && r.Contains("CategoryFields"));
        await Assert.That(roots).Contains(r => r.Contains("QuerySubGroupResultDto") && r.Contains("CategoryFields"));
    }

    [Test]
    public async Task Emit_is_deterministic()
    {
        var compilation = CompilationHelper.Create(CONTEXT_AND_MODELS);
        var result = JsonSerializableRootCollector.Collect(compilation);
        var a = OpenJsonContextSourceEmitter.Emit(result.Contexts[0]);
        var b = OpenJsonContextSourceEmitter.Emit(result.Contexts[0]);
        await Assert.That(a).IsEqualTo(b);
        await Assert.That(a).Contains("[JsonSerializable(typeof(");
        await Assert.That(a).Contains("partial class TestJsonContext");
        await Assert.That(a).Contains("global::OpenSerializers.Json.IOpenJsonSerializerContext");
        await Assert.That(a).Contains("DefaultContext => Default");
    }

    [Test]
    public async Task Context_whose_attribute_type_is_not_resolvable_is_found_by_name()
    {
        // The task compilation can lack the assembly of the attribute: the attribute is then an error type, and the
        // context is found by the name of that type. Reading the attributes of the symbols must not throw.
        var compilation = CompilationHelper.Create(CONTEXT_AND_MODELS);
        var withoutPackage = compilation.RemoveReferences(
            compilation.References.Where(r => Path.GetFileName(r.Display) == "OpenSerializers.Json.dll")
        );

        var result = JsonSerializableRootCollector.Collect(withoutPackage);

        await Assert.That(result.Contexts).HasSingleItem();
        await Assert
            .That(result.Contexts[0].Diagnostics)
            .DoesNotContain(d => d.Severity == DiscoveryDiagnosticSeverity.Error);
        await Assert.That(result.Diagnostics).Contains(d => d.Id == "OSJ0001");
    }

    [Test]
    public async Task Non_partial_context_is_error()
    {
        const string SOURCE = """
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;
            [OpenJsonSerializerContext]
            public class BadContext : JsonSerializerContext;
            """;
        var compilation = CompilationHelper.Create(SOURCE);
        var result = JsonSerializableRootCollector.Collect(compilation);
        await Assert.That(result.Contexts).HasSingleItem();
        await Assert
            .That(result.Contexts[0].Diagnostics)
            .Contains(d => d.Id == "OSJ0003" && d.Severity == DiscoveryDiagnosticSeverity.Error);
    }

    [Test]
    public async Task Empty_datacontracts_warns()
    {
        const string SOURCE = """
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;
            [OpenJsonSerializerContext]
            public partial class EmptyContext : JsonSerializerContext;
            """;
        var compilation = CompilationHelper.Create(SOURCE);
        var result = JsonSerializableRootCollector.Collect(compilation);
        await Assert.That(result.Diagnostics).Contains(d => d.Id == "OSJ0002");
    }

    [Test]
    public async Task Respects_IgnoreDataMember_and_JsonIgnore()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            [DataContract]
            public sealed class Node
            {
                [DataMember]
                public required string Keep { get; init; }

                [IgnoreDataMember]
                public required Other Skip1 { get; init; }

                [JsonIgnore]
                public required Other Skip2 { get; init; }
            }

            [DataContract]
            public sealed class Other
            {
                [DataMember]
                public required string X { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;
        var compilation = CompilationHelper.Create(SOURCE);
        var result = JsonSerializableRootCollector.Collect(compilation);
        var roots = result.Contexts[0].RootTypeDisplayNames;
        // Other is still a DataContract itself so it is included as a root; ignored members should not force extra collection roots only via walk — Other still discovered as DataContract type.
        await Assert.That(roots).Contains(r => r.Contains("Node"));
        await Assert.That(roots).Contains(r => r.Contains("Other"));
    }

    [Test]
    public async Task ErrorType_immutable_collections_use_immutable_namespace()
    {
        const string SOURCE = """
            using System.Collections.Immutable;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            [DataContract]
            public sealed class EnvelopeDto
            {
                [DataMember]
                public ImmutableArray<string> Tags { get; init; }

                [DataMember]
                public ImmutableDictionary<string, int> Counts { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        await Assert
            .That(compilation.GetTypeByMetadataName("System.Collections.Immutable.ImmutableArray`1"))
            .IsNull()
            .Because("the test compilation must leave ImmutableArray as ErrorType");
        var result = JsonSerializableRootCollector.Collect(compilation);
        var names = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(names).Contains(r => r.Contains("EnvelopeDto"));
        await Assert
            .That(names)
            .Contains(r => r.Contains("System.Collections.Immutable.ImmutableArray") && r.Contains("string"));
        await Assert
            .That(names)
            .Contains(r => r.Contains("System.Collections.Immutable.ImmutableDictionary") && r.Contains("string"));
        await Assert.That(names).DoesNotContain(r => r.Contains("System.Collections.Generic.Immutable"));
    }

    [Test]
    public async Task SearchOption_enum_member_does_not_omit_the_datacontract()
    {
        const string SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            [DataContract]
            public sealed class FilterDto
            {
                [DataMember]
                public SearchOption Mode { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var names = JsonSerializableRootCollector.Collect(compilation).Contexts[0].RootTypeDisplayNames;
        await Assert.That(names).Contains(r => r.Contains("FilterDto") && !r.Contains("List"));
    }

    [Test]
    public async Task Nested_non_datacontract_with_stream_omits_parent_root()
    {
        const string SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            public sealed class Wrapper
            {
                public Stream Content { get; init; }
            }

            [DataContract]
            public sealed class EnvelopeDto
            {
                [DataMember]
                public Wrapper Value { get; init; }
            }

            [DataContract]
            public sealed class OkDto
            {
                [DataMember]
                public string Name { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var names = JsonSerializableRootCollector.Collect(compilation).Contexts[0].RootTypeDisplayNames;
        await Assert.That(names).Contains(r => r.Contains("OkDto"));
        await Assert.That(names).DoesNotContain(r => r.Contains("EnvelopeDto"));
        await Assert.That(names).DoesNotContain(r => r.Contains("Wrapper"));
        await Assert.That(names).DoesNotContain(r => r.Contains("Stream"));
    }

    [Test]
    public async Task Cyclic_datacontracts_with_stream_on_one_side_omit_both()
    {
        const string SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            [DataContract]
            public sealed class NodeA
            {
                [DataMember]
                public NodeB Next { get; init; }

                [DataMember]
                public Stream Payload { get; init; }
            }

            [DataContract]
            public sealed class NodeB
            {
                [DataMember]
                public NodeA Prev { get; init; }
            }

            [DataContract]
            public sealed class OkDto
            {
                [DataMember]
                public string Name { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var names = JsonSerializableRootCollector.Collect(compilation).Contexts[0].RootTypeDisplayNames;
        await Assert.That(names).Contains(r => r.Contains("OkDto"));
        await Assert.That(names).DoesNotContain(r => r.Contains("NodeA"));
        await Assert.That(names).DoesNotContain(r => r.Contains("NodeB"));
        await Assert.That(names).DoesNotContain(r => r.Contains("Stream"));
    }

    [Test]
    public async Task Nested_poco_public_stream_field_omits_parent()
    {
        const string SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            public sealed class Wrapper
            {
                public Stream Content;
            }

            [DataContract]
            public sealed class EnvelopeDto
            {
                [DataMember]
                public Wrapper Value { get; init; }
            }

            [DataContract]
            public sealed class OkDto
            {
                [DataMember]
                public string Name { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var names = JsonSerializableRootCollector.Collect(compilation).Contexts[0].RootTypeDisplayNames;
        await Assert.That(names).Contains(r => r.Contains("OkDto"));
        await Assert.That(names).DoesNotContain(r => r.Contains("EnvelopeDto"));
        await Assert.That(names).DoesNotContain(r => r.Contains("Wrapper"));
        await Assert.That(names).DoesNotContain(r => r.Contains("Stream"));
    }

    [Test]
    public async Task Nested_poco_nonpublic_stream_field_without_JsonInclude_does_not_omit_parent()
    {
        const string SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            public sealed class Wrapper
            {
                private Stream _content;
                internal Stream InternalContent;
            }

            [DataContract]
            public sealed class EnvelopeDto
            {
                [DataMember]
                public Wrapper Value { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var names = JsonSerializableRootCollector.Collect(compilation).Contexts[0].RootTypeDisplayNames;
        await Assert.That(names).Contains(r => r.Contains("EnvelopeDto"));
        await Assert.That(names).DoesNotContain(r => r.Contains("Stream"));
    }

    [Test]
    public async Task Application_type_named_Stream_does_not_omit_parent()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;
            namespace Tests;

            public sealed class Stream
            {
                public string Name { get; init; }
            }

            [DataContract]
            public sealed class EnvelopeDto
            {
                [DataMember]
                public Stream Value { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class Ctx : JsonSerializerContext;
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var names = JsonSerializableRootCollector.Collect(compilation).Contexts[0].RootTypeDisplayNames;
        await Assert.That(names).Contains(r => r.Contains("EnvelopeDto"));
        await Assert.That(names).Contains(r => r.Contains("Tests.Stream"));
    }
}
