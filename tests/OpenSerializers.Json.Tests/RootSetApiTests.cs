using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using OpenSerializers.Json.Discovery;
using OpenSerializers.Json.Tests.Infrastructure;

namespace OpenSerializers.Json.Tests;

public sealed class RootSetApiTests
{
    private const string MODELS = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.Serialization;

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
            public required Status Status { get; init; }
        }

        [DataContract]
        public sealed class UnusedDto
        {
            [DataMember]
            public required string Ignored { get; init; }
        }

        [DataContract]
        public sealed class WrapperDto<T>
        {
            [DataMember]
            public required T Value { get; init; }
        }

        [DataContract]
        public abstract record AbstractOpenGenericDto<TFields>
            where TFields : Enum
        {
            [DataMember]
            public int? Skip { get; init; }
        }

        [DataContract]
        public sealed record ClosedRequest : AbstractOpenGenericDto<DayOfWeek>;

        [DataContract]
        public abstract class AbstractNonGenericDto
        {
            [DataMember]
            public string? Name { get; init; }
        }

        public interface ICustomInterface
        {
            string Name { get; }
        }

        public static class StaticHelper
        {
            public static string Value => "x";
        }
        """;

    [Test]
    public async Task CollectAcceptsExplicitRootTypes()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var parentType = compilation.GetTypeByMetadataName("Tests.ParentDto")!;
        await Assert.That(parentType).IsNotNull();

        var result = JsonSerializableRootCollector.Collect(compilation, [parentType]);

        await Assert.That(result.Diagnostics).DoesNotContain(d => d.Severity == DiscoveryDiagnosticSeverity.Error);
        await Assert.That(result.Diagnostics).DoesNotContain(d => d.Id == "OSJ0001");
        await Assert.That(result.Contexts).HasSingleItem();

        var ctx = result.Contexts[0];
        await Assert.That(ctx.EmitOpenJsonContextInterface).IsFalse();
        var roots = ctx.RootTypeDisplayNames;
        await Assert.That(roots).Contains(r => r.Contains("ParentDto", StringComparison.Ordinal));
        await Assert.That(roots).Contains(r => r.Contains("ChildDto", StringComparison.Ordinal) && !r.Contains("List"));
        await Assert.That(roots).Contains(r => r.Contains("List<", StringComparison.Ordinal) && r.Contains("ChildDto"));
        await Assert.That(roots).Contains(r => r.Contains("Status", StringComparison.Ordinal));
        await Assert.That(roots).DoesNotContain(r => r.Contains("UnusedDto", StringComparison.Ordinal));

        var emit = OpenJsonContextSourceEmitter.Emit(ctx);
        await Assert.That(emit).Contains("[JsonSerializable(typeof(global::Tests.ParentDto))]");
        await Assert.That(emit).Contains("[JsonSerializable(typeof(global::Tests.ChildDto))]");
        await Assert.That(emit).Contains("TypeInfoPropertyName = \"ListOf_");
        await Assert.That(emit).DoesNotContain("IOpenJsonSerializerContext");
    }

    [Test]
    public async Task Unused_datacontracts_in_compilation_are_not_roots()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var childType = compilation.GetTypeByMetadataName("Tests.ChildDto")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [childType]);

        await Assert.That(result.Contexts).HasSingleItem();
        var roots = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(roots).HasSingleItem();
        await Assert.That(roots[0]).IsEqualTo("global::Tests.ChildDto");
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Abstract_open_generic_explicit_root_reports_OSJ0004_error()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var openAbstract = compilation.GetTypeByMetadataName("Tests.AbstractOpenGenericDto`1")!;
        var closedRequest = compilation.GetTypeByMetadataName("Tests.ClosedRequest")!;

        var openResult = JsonSerializableRootCollector.Collect(
            compilation,
            [openAbstract],
            new DiscoveryOptions { OpenGenericWarningMode = OpenGenericWarningMode.None }
        );

        var osj0004 = openResult
            .Diagnostics.Where(d => d.Id == "OSJ0004" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0004).HasSingleItem();
        await Assert.That(osj0004[0].Message).Contains("AbstractOpenGenericDto");
        await Assert.That(openResult.Contexts[0].Roots).IsEmpty();

        var closedResult = JsonSerializableRootCollector.Collect(compilation, [closedRequest]);
        await Assert.That(closedResult.Diagnostics).DoesNotContain(d => d.Id == "OSJ0004");
        var closedRoots = closedResult.Contexts[0].RootTypeDisplayNames;
        await Assert.That(closedRoots).Contains(r => r.Contains("ClosedRequest", StringComparison.Ordinal));
        await Assert
            .That(closedRoots)
            .DoesNotContain(r => r.Contains("AbstractOpenGenericDto", StringComparison.Ordinal));
    }

    [Test]
    public async Task Concrete_open_generic_explicit_root_reports_OSJ0004_error()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var openWrapper = compilation.GetTypeByMetadataName("Tests.WrapperDto`1")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [openWrapper]);

        var osj0004 = result
            .Diagnostics.Where(d => d.Id == "OSJ0004" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0004).HasSingleItem();
        await Assert.That(osj0004[0].Message).Contains("WrapperDto");
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Unusable_explicit_roots_report_OSJ0010_error()
    {
        const string FRAMEWORK_SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;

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
                public sealed class UploadDto
                {
                    [DataMember]
                    public Microsoft.AspNetCore.Http.IFormFile File { get; init; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(MODELS, FRAMEWORK_SOURCE);
        var uploadType = compilation.GetTypeByMetadataName("Tests.UploadDto")!;
        var abstractType = compilation.GetTypeByMetadataName("Tests.AbstractNonGenericDto")!;
        var interfaceType = compilation.GetTypeByMetadataName("Tests.ICustomInterface")!;
        var staticType = compilation.GetTypeByMetadataName("Tests.StaticHelper")!;
        var objectType = compilation.GetSpecialType(SpecialType.System_Object);

        ITypeSymbol[] badRoots = [null!, uploadType, abstractType, interfaceType, staticType, objectType];
        var result = JsonSerializableRootCollector.Collect(compilation, badRoots);

        var errors = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(errors).Count().IsEqualTo(badRoots.Length);
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Empty_roots_returns_context_with_no_roots_and_no_diagnostics()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var result = JsonSerializableRootCollector.Collect(compilation, []);

        await Assert.That(result.Contexts).HasSingleItem();
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Explicit_collection_and_dictionary_roots_walk_element_types()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var childType = compilation.GetTypeByMetadataName("Tests.ChildDto")!;
        var stringType = compilation.GetSpecialType(SpecialType.System_String);
        var readOnlyListDef = compilation.GetTypeByMetadataName("System.Collections.Generic.IReadOnlyList`1")!;
        var readOnlyDictDef = compilation.GetTypeByMetadataName("System.Collections.Generic.IReadOnlyDictionary`2")!;
        var listOfChild = readOnlyListDef.Construct(childType);
        var dictOfChild = readOnlyDictDef.Construct(stringType, childType);

        var result = JsonSerializableRootCollector.Collect(compilation, [listOfChild, dictOfChild]);

        await Assert.That(result.Diagnostics).DoesNotContain(d => d.Severity == DiscoveryDiagnosticSeverity.Error);
        var roots = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(roots).Contains(r => r.Contains("ChildDto", StringComparison.Ordinal) && !r.Contains("<"));
        await Assert
            .That(roots)
            .Contains(r =>
                r.Contains("IReadOnlyList<", StringComparison.Ordinal)
                && r.Contains("ChildDto", StringComparison.Ordinal)
            );
        await Assert
            .That(roots)
            .Contains(r =>
                r.Contains("IReadOnlyDictionary<", StringComparison.Ordinal)
                && r.Contains("ChildDto", StringComparison.Ordinal)
            );
    }

    [Test]
    public async Task Explicit_root_collection_is_deterministic()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var parentType = compilation.GetTypeByMetadataName("Tests.ParentDto")!;
        var childType = compilation.GetTypeByMetadataName("Tests.ChildDto")!;

        var first = JsonSerializableRootCollector.Collect(compilation, [parentType, childType]);
        var second = JsonSerializableRootCollector.Collect(compilation, [childType, parentType]);

        var emitFirst = OpenJsonContextSourceEmitter.Emit(first.Contexts[0]);
        var emitSecond = OpenJsonContextSourceEmitter.Emit(second.Contexts[0]);
        await Assert.That(emitFirst).IsEqualTo(emitSecond);
        await Assert.That(emitFirst.Contains('\r', StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Generic_dto_inheritance_from_explicit_root_emits_OSJ0009()
    {
        const string SOURCE = """
            using System;
            using System.Runtime.Serialization;
            namespace Tests;

            public enum Fields
            {
                Name = 0,
            }

            [DataContract]
            public record BaseDto<TFields>
                where TFields : Enum
            {
                [DataMember]
                public required TFields Field { get; init; }
            }

            [DataContract]
            public sealed record DerivedDto<TFields> : BaseDto<TFields>
                where TFields : Enum
            {
                [DataMember]
                public string? Extra { get; init; }
            }

            [DataContract]
            public sealed record HolderDto
            {
                [DataMember]
                public required DerivedDto<Fields> Item { get; init; }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var holderType = compilation.GetTypeByMetadataName("Tests.HolderDto")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [holderType]);

        var osj0009 = result.Diagnostics.Where(d => d.Id == "OSJ0009").ToList();
        await Assert.That(osj0009).IsNotEmpty();
        await Assert.That(osj0009).Contains(d => d.Message.Contains("CS0102", StringComparison.Ordinal));
    }

    [Test]
    public async Task Collect_throws_ArgumentNullException_for_null_arguments()
    {
        var compilation = CompilationHelper.Create(MODELS);

        await Assert.That(() => JsonSerializableRootCollector.Collect(null!, [])).Throws<ArgumentNullException>();
        await Assert.That(() => JsonSerializableRootCollector.Collect(null!, [], null)).Throws<ArgumentNullException>();
        await Assert
            .That(() => JsonSerializableRootCollector.Collect(compilation, (IReadOnlyList<ITypeSymbol>)null!))
            .Throws<ArgumentNullException>();
        await Assert
            .That(() => JsonSerializableRootCollector.Collect(compilation, (IReadOnlyList<ITypeSymbol>)null!, null))
            .Throws<ArgumentNullException>();
    }

    [Test]
    public async Task Explicit_delegate_type_parameter_pointer_and_unresolved_error_type_report_OSJ0010()
    {
        const string EXTRA = """
            namespace Tests
            {
                public sealed class UnresolvedHolder
                {
                    public MissingType Bad { get; init; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(MODELS, EXTRA);
        var actionType = compilation.GetTypeByMetadataName("System.Action")!;
        var wrapperDef = compilation.GetTypeByMetadataName("Tests.WrapperDto`1")!;
        var typeParam = wrapperDef.TypeParameters[0];
        var pointerType = compilation.CreatePointerTypeSymbol(compilation.GetSpecialType(SpecialType.System_Int32));
        var holderType = compilation.GetTypeByMetadataName("Tests.UnresolvedHolder")!;
        var errorType = holderType.GetMembers("Bad").OfType<IPropertySymbol>().Single().Type;

        var result = JsonSerializableRootCollector.Collect(
            compilation,
            [actionType, typeParam, pointerType, errorType]
        );

        var errors = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(errors).Count().IsEqualTo(4);
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Nested_open_generic_and_type_parameter_explicit_roots_report_OSJ0004_error()
    {
        const string EXTRA = """
            namespace Tests
            {
                public sealed class Outer<T>
                {
                    public sealed class Inner
                    {
                        public required T Value { get; init; }
                    }
                }
            }
            """;

        var compilation = CompilationHelper.Create(MODELS, EXTRA);
        var stringType = compilation.GetSpecialType(SpecialType.System_String);
        var listDef = compilation.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
        var dictDef = compilation.GetTypeByMetadataName("System.Collections.Generic.IReadOnlyDictionary`2")!;
        var wrapperDef = compilation.GetTypeByMetadataName("Tests.WrapperDto`1")!;
        var outerInner = compilation.GetTypeByMetadataName("Tests.Outer`1+Inner")!;
        var typeParam = wrapperDef.TypeParameters[0];

        var listOfOpenWrapper = listDef.Construct(wrapperDef);
        var dictOfOpenWrapper = dictDef.Construct(stringType, wrapperDef);
        var nestedOpenWrapper = wrapperDef.Construct(wrapperDef);
        var arrayOfTypeParam = compilation.CreateArrayTypeSymbol(typeParam);
        var arrayOfOpenWrapper = compilation.CreateArrayTypeSymbol(wrapperDef);
        var listOfListOfTypeParam = listDef.Construct(listDef.Construct(typeParam));

        var result = JsonSerializableRootCollector.Collect(
            compilation,
            [
                listOfOpenWrapper,
                dictOfOpenWrapper,
                nestedOpenWrapper,
                outerInner,
                arrayOfTypeParam,
                arrayOfOpenWrapper,
                listOfListOfTypeParam,
            ]
        );

        var errors = result
            .Diagnostics.Where(d => d.Id == "OSJ0004" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(errors).Count().IsEqualTo(7);
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Unusable_nested_special_and_inaccessible_explicit_roots_report_OSJ0010_error()
    {
        const string EXTRA = """
            using System.Collections.Generic;
            using System.IO;
            using System.Runtime.Serialization;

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
                public ref struct CustomRefStruct
                {
                    public int Value { get; set; }
                }

                file sealed class FileLocalDto
                {
                    public string Name { get; init; } = "";
                }

                public sealed class AccessibilityContainer
                {
                    private sealed class PrivateNestedDto
                    {
                        public string Name { get; init; } = "";
                    }

                    public PrivateNestedDto? Hidden { get; init; }
                }

                public sealed class BadMemberHolder
                {
                    public List<MissingElement> UnresolvedElementList { get; init; }
                }
            }
            """;

        const string ERROR_LIST_OF_FORM_FILE = """
            namespace Tests
            {
                public sealed class ErrorListHolder
                {
                    public List<Microsoft.AspNetCore.Http.IFormFile> Files { get; init; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(MODELS, EXTRA, ERROR_LIST_OF_FORM_FILE);
        var voidType = compilation.GetSpecialType(SpecialType.System_Void);
        var readOnlySpanDef = compilation.GetTypeByMetadataName("System.ReadOnlySpan`1")!;
        var spanDef = compilation.GetTypeByMetadataName("System.Span`1")!;
        var readOnlySpanChar = readOnlySpanDef.Construct(compilation.GetSpecialType(SpecialType.System_Char));
        var spanInt = spanDef.Construct(compilation.GetSpecialType(SpecialType.System_Int32));
        var customRefStruct = compilation.GetTypeByMetadataName("Tests.CustomRefStruct")!;
        var pointerArray = compilation.CreateArrayTypeSymbol(
            compilation.CreatePointerTypeSymbol(compilation.GetSpecialType(SpecialType.System_Int32))
        );
        var badMemberHolder = compilation.GetTypeByMetadataName("Tests.BadMemberHolder")!;
        var listOfMissing = badMemberHolder.GetMembers("UnresolvedElementList").OfType<IPropertySymbol>().Single().Type;
        var errorListHolder = compilation.GetTypeByMetadataName("Tests.ErrorListHolder")!;
        var errorListOfFormFile = errorListHolder.GetMembers("Files").OfType<IPropertySymbol>().Single().Type;
        var actionArray = compilation.CreateArrayTypeSymbol(compilation.GetTypeByMetadataName("System.Action")!);
        var interfaceArray = compilation.CreateArrayTypeSymbol(
            compilation.GetTypeByMetadataName("Tests.ICustomInterface")!
        );
        var accessibilityContainer = compilation.GetTypeByMetadataName("Tests.AccessibilityContainer")!;
        var privateNested = accessibilityContainer.GetMembers("Hidden").OfType<IPropertySymbol>().Single().Type;

        var extraTree = compilation.SyntaxTrees[1];
        var extraModel = compilation.GetSemanticModel(extraTree);
        var fileLocalDecl = extraTree
            .GetRoot()
            .DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText == "FileLocalDto");
        var fileLocalType = extraModel.GetDeclaredSymbol(fileLocalDecl)!;

        var result = JsonSerializableRootCollector.Collect(
            compilation,
            [
                voidType,
                readOnlySpanChar,
                spanInt,
                customRefStruct,
                pointerArray,
                listOfMissing,
                errorListOfFormFile,
                actionArray,
                interfaceArray,
                fileLocalType,
                privateNested,
            ]
        );

        var errors = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(errors).Count().IsEqualTo(11);
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Ever_expanding_generic_root_hits_depth_cap_with_OSJ0010()
    {
        const string SOURCE = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;

            namespace Tests;

            [DataContract]
            public sealed class Node<T>
            {
                [DataMember]
                public Node<List<T>>? Next { get; init; }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var nodeDef = compilation.GetTypeByMetadataName("Tests.Node`1")!;
        var nodeOfInt = nodeDef.Construct(compilation.GetSpecialType(SpecialType.System_Int32));

        var result = JsonSerializableRootCollector.Collect(compilation, [nodeOfInt]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).IsNotEmpty();
        await Assert.That(osj0010[0].Message).Contains("depth");
    }

    [Test]
    public async Task Long_chain_of_ordinary_types_walks_without_stack_overflow()
    {
        const int CHAIN_LENGTH = 80;
        var sb = new StringBuilder();
        sb.Append("using System.Runtime.Serialization;\nnamespace Tests;\n");
        for (var i = 0; i < CHAIN_LENGTH; i++)
        {
            var idx = i.ToString(CultureInfo.InvariantCulture);
            sb.Append("[DataContract] public sealed class Chain").Append(idx).Append(" {\n");
            if (i + 1 < CHAIN_LENGTH)
            {
                var next = (i + 1).ToString(CultureInfo.InvariantCulture);
                sb.Append("    [DataMember] public Chain").Append(next).Append("? Next { get; init; }\n");
            }
            else
            {
                sb.Append("    [DataMember] public int Value { get; init; }\n");
            }

            sb.Append("}\n");
        }

        var compilation = CompilationHelper.Create(sb.ToString());
        var head = compilation.GetTypeByMetadataName("Tests.Chain0")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [head]);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Contexts[0].Roots).Count().IsEqualTo(CHAIN_LENGTH);
    }

    [Test]
    public async Task Dense_cyclic_dto_graph_completes_quickly()
    {
        const int NODE_COUNT = 14;
        var sb = new StringBuilder();
        sb.Append("using System.Runtime.Serialization;\nnamespace Tests;\n");
        for (var i = 0; i < NODE_COUNT; i++)
        {
            var idx = i.ToString(CultureInfo.InvariantCulture);
            sb.Append("[DataContract] public sealed class Cycle").Append(idx).Append(" {\n");
            for (var j = 0; j < NODE_COUNT; j++)
            {
                var peer = j.ToString(CultureInfo.InvariantCulture);
                sb.Append("    [DataMember] public Cycle")
                    .Append(peer)
                    .Append("? Peer")
                    .Append(peer)
                    .Append(" { get; init; }\n");
            }

            sb.Append("}\n");
        }

        var compilation = CompilationHelper.Create(sb.ToString());
        var start = compilation.GetTypeByMetadataName("Tests.Cycle0")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [start]);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Contexts[0].Roots).Count().IsEqualTo(NODE_COUNT);
    }

    [Test]
    public async Task Keyword_named_types_and_namespaces_are_escaped_in_emitted_source()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;

            namespace @event
            {
                [DataContract]
                public sealed class @class
                {
                    [DataMember]
                    public required string Value { get; init; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var keywordType = compilation.GetTypeByMetadataName("event.class")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [keywordType]);

        await Assert.That(result.Diagnostics).IsEmpty();
        var emit = OpenJsonContextSourceEmitter.Emit(result.Contexts[0]);
        await Assert
            .That(emit)
            .Contains("[JsonSerializable(typeof(global::@event.@class), TypeInfoPropertyName = \"Type_eventclass\")]");

        var generatedTree = CSharpSyntaxTree.ParseText(
            emit,
            CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview)
        );
        await Assert.That(generatedTree.GetDiagnostics()).IsEmpty();

        var withGenerated = compilation.AddSyntaxTrees(generatedTree);
        var expectedKeywordType = withGenerated.GetTypeByMetadataName("event.class")!;
        var contextSymbol = withGenerated.GetTypeByMetadataName("OpenJsonSerializerContext");
        await Assert.That(contextSymbol).IsNotNull();
        var attr = contextSymbol!.GetAttributes().Single(a => a.AttributeClass?.Name == "JsonSerializableAttribute");
        await Assert
            .That(
                SymbolEqualityComparer.Default.Equals(
                    attr.ConstructorArguments[0].Value as ITypeSymbol,
                    expectedKeywordType
                )
            )
            .IsTrue();
    }

    [Test]
    public async Task Invalid_il_identifier_explicit_root_reports_OSJ0010_error()
    {
        var assemblyBuilder = new PersistedAssemblyBuilder(new AssemblyName("IlBadNames"), typeof(object).Assembly);
        var moduleBuilder = assemblyBuilder.DefineDynamicModule("IlBadNames");
        var typeBuilder = moduleBuilder.DefineType(
            "BadNs.Evil)]Type",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class
        );
        typeBuilder.CreateType();

        using var stream = new MemoryStream();
        assemblyBuilder.Save(stream);
        stream.Position = 0;

        var compilation = CompilationHelper.Create(MODELS).AddReferences(MetadataReference.CreateFromStream(stream));
        var badType = compilation.GetTypeByMetadataName("BadNs.Evil)]Type")!;
        await Assert.That(badType).IsNotNull();

        var result = JsonSerializableRootCollector.Collect(compilation, [badType]);

        var errors = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(errors).HasSingleItem();
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Explicit_primitive_and_nullable_roots_are_preserved()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var stringType = compilation.GetSpecialType(SpecialType.System_String);
        var intType = compilation.GetSpecialType(SpecialType.System_Int32);
        var guidType = compilation.GetTypeByMetadataName("System.Guid")!;
        var statusType = compilation.GetTypeByMetadataName("Tests.Status")!;
        var nullableDef = compilation.GetSpecialType(SpecialType.System_Nullable_T);
        var nullableStatus = nullableDef.Construct(statusType);

        var result = JsonSerializableRootCollector.Collect(
            compilation,
            [stringType, intType, guidType, nullableStatus]
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        var roots = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(roots).Contains("string");
        await Assert.That(roots).Contains("int");
        await Assert.That(roots).Contains("global::System.Guid");
        await Assert.That(roots).Contains("global::Tests.Status?");
    }

    [Test]
    public async Task Explicit_collection_and_array_roots_ignore_include_options_while_members_honor_them()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var parentType = compilation.GetTypeByMetadataName("Tests.ParentDto")!;
        var childType = compilation.GetTypeByMetadataName("Tests.ChildDto")!;
        var stringType = compilation.GetSpecialType(SpecialType.System_String);
        var listDef = compilation.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
        var readOnlyListDef = compilation.GetTypeByMetadataName("System.Collections.Generic.IReadOnlyList`1")!;
        var dictDef = compilation.GetTypeByMetadataName("System.Collections.Generic.Dictionary`2")!;

        var allDisabled = new DiscoveryOptions
        {
            IncludeArrays = false,
            IncludeList = false,
            IncludeDictionaries = false,
            IncludeDeclaredCollectionInterfaces = false,
        };

        var memberOnly = JsonSerializableRootCollector.Collect(compilation, [parentType], allDisabled);
        await Assert.That(memberOnly.Diagnostics).IsEmpty();
        var memberRoots = memberOnly.Contexts[0].RootTypeDisplayNames;
        await Assert.That(memberRoots).Contains("global::Tests.ParentDto");
        await Assert.That(memberRoots).Contains("global::Tests.ChildDto");
        await Assert.That(memberRoots).DoesNotContain(r => r.Contains("List<", StringComparison.Ordinal));

        var explicitList = listDef.Construct(childType);
        var explicitArray = compilation.CreateArrayTypeSymbol(childType);
        var explicitDict = dictDef.Construct(stringType, childType);
        var explicitInterface = readOnlyListDef.Construct(childType);

        var explicitResult = JsonSerializableRootCollector.Collect(
            compilation,
            [explicitList, explicitArray, explicitDict, explicitInterface],
            allDisabled
        );

        await Assert.That(explicitResult.Diagnostics).IsEmpty();
        var roots = explicitResult.Contexts[0].RootTypeDisplayNames;
        await Assert.That(roots).Contains("global::System.Collections.Generic.List<global::Tests.ChildDto>");
        await Assert.That(roots).Contains("global::Tests.ChildDto[]");
        await Assert
            .That(roots)
            .Contains("global::System.Collections.Generic.Dictionary<string, global::Tests.ChildDto>");
        await Assert.That(roots).Contains("global::System.Collections.Generic.IReadOnlyList<global::Tests.ChildDto>");
    }

    [Test]
    public async Task Synthetic_context_derives_from_JsonSerializerContext_and_binds_cleanly()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var parentType = compilation.GetTypeByMetadataName("Tests.ParentDto")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [parentType]);
        var emit = OpenJsonContextSourceEmitter.Emit(result.Contexts[0]);

        await Assert
            .That(emit)
            .Contains(
                "internal partial class OpenJsonSerializerContext : global::System.Text.Json.Serialization.JsonSerializerContext"
            );

        var generatedTree = CSharpSyntaxTree.ParseText(
            emit,
            CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview),
            path: "OpenJsonSerializerContext.OpenJson.g.cs"
        );
        await Assert.That(generatedTree.GetDiagnostics()).IsEmpty();
        var withGenerated = compilation.AddSyntaxTrees(generatedTree);

        var contextSymbol = withGenerated.GetTypeByMetadataName("OpenJsonSerializerContext");
        var baseContextSymbol = withGenerated.GetTypeByMetadataName(
            "System.Text.Json.Serialization.JsonSerializerContext"
        );
        await Assert.That(contextSymbol).IsNotNull();
        await Assert.That(SymbolEqualityComparer.Default.Equals(contextSymbol!.BaseType, baseContextSymbol)).IsTrue();

        var serializableAttrs = contextSymbol
            .GetAttributes()
            .Where(a => a.AttributeClass?.Name == "JsonSerializableAttribute")
            .ToList();
        await Assert.That(serializableAttrs).IsNotEmpty();
        foreach (var attr in serializableAttrs)
        {
            var argType = attr.ConstructorArguments[0].Value as ITypeSymbol;
            await Assert.That(argType).IsNotNull();
            await Assert.That(argType is IErrorTypeSymbol).IsFalse();
        }
    }

    [Test]
    public async Task Branching_expanding_generic_Node_of_Pair_hits_node_limit_with_OSJ0010()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;

            namespace Tests;

            [DataContract]
            public sealed class Pair<T1, T2>
            {
                [DataMember]
                public T1? First { get; init; }

                [DataMember]
                public T2? Second { get; init; }
            }

            [DataContract]
            public sealed class Node<T>
            {
                [DataMember]
                public Node<Pair<T, T>>? Next { get; init; }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var nodeDef = compilation.GetTypeByMetadataName("Tests.Node`1")!;
        var nodeOfInt = nodeDef.Construct(compilation.GetSpecialType(SpecialType.System_Int32));

        var result = JsonSerializableRootCollector.Collect(compilation, [nodeOfInt]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).IsNotEmpty();
        await Assert.That(osj0010[0].Message).Contains("Tests.Node<T>");
        await Assert.That(osj0010[0].Message.Length).IsLessThan(300);
    }

    [Test]
    public async Task Directly_over_deep_explicit_root_reports_OSJ0010_with_bounded_name()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var listDef = compilation.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
        var current = (ITypeSymbol)compilation.GetSpecialType(SpecialType.System_Int32);
        for (var i = 0; i < 35; i++)
        {
            current = listDef.Construct(current);
        }

        var result = JsonSerializableRootCollector.Collect(compilation, [current]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).HasSingleItem();
        await Assert.That(osj0010[0].Message).Contains("System.Collections.Generic.List<T>");
        await Assert.That(osj0010[0].Message.Length).IsLessThan(300);
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Attribute_discovery_hits_OSJ0010_on_expanding_generic()
    {
        const string SOURCE = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests;

            [DataContract]
            public sealed class Node<T>
            {
                [DataMember]
                public Node<List<T>>? Next { get; init; }
            }

            [DataContract]
            public sealed class Holder
            {
                [DataMember]
                public Node<int>? Root { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class AppJsonContext : JsonSerializerContext;
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var result = JsonSerializableRootCollector.Collect(compilation);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).IsNotEmpty();
        await Assert.That(osj0010[0].Message).Contains("depth");
    }

    [Test]
    public async Task Reachable_property_with_invalid_il_identifier_reports_OSJ0010()
    {
        var assemblyBuilder = new PersistedAssemblyBuilder(new AssemblyName("IlReachableBad"), typeof(object).Assembly);
        var moduleBuilder = assemblyBuilder.DefineDynamicModule("IlReachableBad");
        var badTypeBuilder = moduleBuilder.DefineType(
            "BadNs.Evil)]Type",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class
        );
        var badRuntimeType = badTypeBuilder.CreateType();

        var holderBuilder = moduleBuilder.DefineType(
            "BadNs.ValidHolder",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class
        );
        var fieldBuilder = holderBuilder.DefineField("_bad", badRuntimeType, FieldAttributes.Private);
        var propBuilder = holderBuilder.DefineProperty("Bad", PropertyAttributes.None, badRuntimeType, null);
        var getterBuilder = holderBuilder.DefineMethod(
            "get_Bad",
            MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
            badRuntimeType,
            Type.EmptyTypes
        );
        var il = getterBuilder.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fieldBuilder);
        il.Emit(OpCodes.Ret);
        propBuilder.SetGetMethod(getterBuilder);
        holderBuilder.CreateType();

        using var stream = new MemoryStream();
        assemblyBuilder.Save(stream);
        stream.Position = 0;

        var compilation = CompilationHelper.Create(MODELS).AddReferences(MetadataReference.CreateFromStream(stream));
        var validHolder = compilation.GetTypeByMetadataName("BadNs.ValidHolder")!;
        await Assert.That(validHolder).IsNotNull();

        var result = JsonSerializableRootCollector.Collect(compilation, [validHolder]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).HasSingleItem();
        await Assert.That(osj0010[0].Message).Contains("invalid C# identifier");
        await Assert
            .That(result.Contexts[0].RootTypeDisplayNames)
            .DoesNotContain(r => r.Contains("Evil)]Type", StringComparison.Ordinal));
    }

    [Test]
    public async Task Reachable_private_nested_datamember_reports_OSJ0010()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;

            namespace Tests;

            [DataContract]
            public sealed class OuterWithPrivateMember
            {
                private sealed class PrivateNested
                {
                    public string Name { get; init; } = "";
                }

                [DataMember]
                private PrivateNested? Hidden { get; set; }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var outerType = compilation.GetTypeByMetadataName("Tests.OuterWithPrivateMember")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [outerType]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).HasSingleItem();
        await Assert.That(osj0010[0].Message).Contains("not accessible");
        await Assert
            .That(result.Contexts[0].RootTypeDisplayNames)
            .DoesNotContain(r => r.Contains("PrivateNested", StringComparison.Ordinal));
    }

    [Test]
    public async Task ValueTuple_explicit_root_expands_to_System_ValueTuple_without_element_names()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var intType = compilation.GetSpecialType(SpecialType.System_Int32);
        var stringType = compilation.GetSpecialType(SpecialType.System_String);
        var craftedTuple = compilation.CreateTupleTypeSymbol(
            ImmutableArray.Create<ITypeSymbol>(intType, stringType),
            ImmutableArray.Create<string?>("evil)]", "bad\nname")
        );

        var result = JsonSerializableRootCollector.Collect(compilation, [craftedTuple]);

        await Assert.That(result.Diagnostics).IsEmpty();
        var roots = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(roots).Contains("global::System.ValueTuple<int, string>");
        var emit = OpenJsonContextSourceEmitter.Emit(result.Contexts[0]);
        await Assert.That(emit).Contains("typeof(global::System.ValueTuple<int, string>)");
        await Assert.That(emit.Contains("evil)]", StringComparison.Ordinal)).IsFalse();
        await Assert.That(emit.Contains("bad\nname", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Nested_unresolved_collection_explicit_root_emits_qualified_global_display()
    {
        const string NESTED_ERROR_LIST = """
            namespace Tests
            {
                public sealed class NestedErrorListHolder
                {
                    public List<List<ChildDto>> Matrix { get; init; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(MODELS, NESTED_ERROR_LIST);
        var holder = compilation.GetTypeByMetadataName("Tests.NestedErrorListHolder")!;
        var matrixType = holder.GetMembers("Matrix").OfType<IPropertySymbol>().Single().Type;

        var result = JsonSerializableRootCollector.Collect(compilation, [matrixType]);

        await Assert.That(result.Diagnostics).IsEmpty();
        var roots = result.Contexts[0].RootTypeDisplayNames;
        await Assert
            .That(roots)
            .Contains(
                "global::System.Collections.Generic.List<global::System.Collections.Generic.List<global::Tests.ChildDto>>"
            );
        await Assert.That(roots).Contains("global::System.Collections.Generic.List<global::Tests.ChildDto>");
        await Assert.That(roots).Contains("global::Tests.ChildDto");
    }

    [Test]
    public async Task Inherited_non_json_framework_member_reports_OSJ0010()
    {
        const string SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;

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
                public abstract class UploadBase
                {
                    public required Microsoft.AspNetCore.Http.IFormFile File { get; init; }
                }

                [DataContract]
                public sealed class Upload : UploadBase
                {
                    [DataMember]
                    public required string Title { get; init; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var uploadType = compilation.GetTypeByMetadataName("Tests.Upload")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [uploadType]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).HasSingleItem();
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Inherited_expanding_generic_reports_OSJ0010()
    {
        const string SOURCE = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;

            namespace Tests;

            public abstract class ExpandingBase<T>
            {
                public DerivedNode<List<T>>? Next { get; init; }
            }

            [DataContract]
            public sealed class DerivedNode<T> : ExpandingBase<T>
            {
                [DataMember]
                public required int Id { get; init; }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var nodeDef = compilation.GetTypeByMetadataName("Tests.DerivedNode`1")!;
        var nodeOfInt = nodeDef.Construct(compilation.GetSpecialType(SpecialType.System_Int32));

        var result = JsonSerializableRootCollector.Collect(compilation, [nodeOfInt]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).IsNotEmpty();
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Short_name_collisions_assign_unique_TypeInfoPropertyNames()
    {
        const string SOURCE = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;

            namespace N1
            {
                [DataContract]
                public sealed class Child
                {
                    [DataMember]
                    public required string A { get; init; }
                }
            }

            namespace N2
            {
                [DataContract]
                public sealed class Child
                {
                    [DataMember]
                    public required string B { get; init; }
                }
            }

            namespace Tests
            {
                [DataContract]
                public sealed class Wrapper<T>
                {
                    [DataMember]
                    public required T Value { get; init; }
                }

                [DataContract]
                public sealed class ListOf_Child
                {
                    [DataMember]
                    public required string Name { get; init; }
                }

                [DataContract]
                public sealed class Type_eventclass
                {
                    [DataMember]
                    public required string Name { get; init; }
                }
            }

            namespace @event
            {
                [DataContract]
                public sealed class @class
                {
                    [DataMember]
                    public required string Value { get; init; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var wrapperDef = compilation.GetTypeByMetadataName("Tests.Wrapper`1")!;
        var listDef = compilation.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
        var n1Child = compilation.GetTypeByMetadataName("N1.Child")!;
        var n2Child = compilation.GetTypeByMetadataName("N2.Child")!;
        var listOfChildDto = compilation.GetTypeByMetadataName("Tests.ListOf_Child")!;
        var typeEventClassDto = compilation.GetTypeByMetadataName("Tests.Type_eventclass")!;
        var keywordClass = compilation.GetTypeByMetadataName("event.class")!;

        var result = JsonSerializableRootCollector.Collect(
            compilation,
            [
                wrapperDef.Construct(n1Child),
                wrapperDef.Construct(n2Child),
                listDef.Construct(n1Child),
                listOfChildDto,
                typeEventClassDto,
                keywordClass,
            ]
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        var roots = result.Contexts[0].Roots;

        var w1 = roots.Single(r => r.TypeDisplayName == "global::Tests.Wrapper<global::N1.Child>");
        var w2 = roots.Single(r => r.TypeDisplayName == "global::Tests.Wrapper<global::N2.Child>");
        await Assert.That(w1.TypeInfoPropertyName).IsNotNull();
        await Assert.That(w2.TypeInfoPropertyName).IsNotNull();
        await Assert.That(w1.TypeInfoPropertyName).IsNotEqualTo(w2.TypeInfoPropertyName);

        var listRoot = roots.Single(r =>
            r.TypeDisplayName == "global::System.Collections.Generic.List<global::N1.Child>"
        );
        await Assert.That(listRoot.TypeInfoPropertyName).IsNotEqualTo("ListOf_Child");

        var keywordRoot = roots.Single(r => r.TypeDisplayName == "global::@event.@class");
        await Assert.That(keywordRoot.TypeInfoPropertyName).IsNotEqualTo("Type_eventclass");
    }

    [Test]
    public async Task Non_datacontract_with_private_datamember_expanding_generic_reports_OSJ0010()
    {
        const string SOURCE = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;

            namespace Tests;

            public sealed class ExpandingNode<T>
            {
                [DataMember]
                private ExpandingNode<List<T>>? Next { get; set; }
            }

            public sealed class PlainRootWithPrivateDataMember
            {
                [DataMember]
                private ExpandingNode<int>? Head { get; set; }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var rootType = compilation.GetTypeByMetadataName("Tests.PlainRootWithPrivateDataMember")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [rootType]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).IsNotEmpty();
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Wide_non_growing_shifting_generic_hits_per_definition_cap_with_OSJ0010()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;

            namespace Tests;

            [DataContract]
            public sealed class ShiftNode<T0, T1, T2, T3, T4, T5, T6, T7, T8>
            {
                [DataMember]
                public ShiftNode<T1, T2, T3, T4, T5, T6, T7, T8, int>? Left { get; init; }

                [DataMember]
                public ShiftNode<T1, T2, T3, T4, T5, T6, T7, T8, string>? Right { get; init; }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var shiftDef = compilation.GetTypeByMetadataName("Tests.ShiftNode`9")!;
        var intType = compilation.GetSpecialType(SpecialType.System_Int32);
        var start = shiftDef.Construct(intType, intType, intType, intType, intType, intType, intType, intType, intType);

        var result = JsonSerializableRootCollector.Collect(compilation, [start]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).IsNotEmpty();
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Reachable_pointer_and_function_pointer_arrays_report_OSJ0010()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;

            namespace Tests;

            [DataContract]
            public sealed unsafe class UnsafeMemberHolder
            {
                [DataMember]
                public int*[]? Pointers { get; init; }

                [DataMember]
                public delegate*<int, void>[]? FnPointers { get; init; }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var holderType = compilation.GetTypeByMetadataName("Tests.UnsafeMemberHolder")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [holderType]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).Count().IsEqualTo(2);
        await Assert
            .That(result.Contexts[0].RootTypeDisplayNames)
            .DoesNotContain(r => r.Contains('*', StringComparison.Ordinal));
    }

    [Test]
    public async Task Nested_unresolved_collections_inside_resolved_types_and_arrays_preserve_global_namespaces()
    {
        const string UNRESOLVED_LIST_SHAPES = """
            namespace Tests
            {
                public sealed class UnresolvedNestedHolder
                {
                    public List<ChildDto>[] ListArray { get; init; }

                    public WrapperDto<List<ChildDto>> WrappedList { get; init; }

                    public System.Collections.Generic.Dictionary<string, List<ChildDto>> DictOfList { get; init; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(MODELS, UNRESOLVED_LIST_SHAPES);
        var holder = compilation.GetTypeByMetadataName("Tests.UnresolvedNestedHolder")!;
        var listArray = holder.GetMembers("ListArray").OfType<IPropertySymbol>().Single().Type;
        var wrappedList = holder.GetMembers("WrappedList").OfType<IPropertySymbol>().Single().Type;
        var dictOfList = holder.GetMembers("DictOfList").OfType<IPropertySymbol>().Single().Type;

        var result = JsonSerializableRootCollector.Collect(compilation, [listArray, wrappedList, dictOfList]);

        await Assert.That(result.Diagnostics).IsEmpty();
        var roots = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(roots).Contains("global::System.Collections.Generic.List<global::Tests.ChildDto>[]");
        await Assert
            .That(roots)
            .Contains("global::Tests.WrapperDto<global::System.Collections.Generic.List<global::Tests.ChildDto>>");
        await Assert
            .That(roots)
            .Contains(
                "global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.List<global::Tests.ChildDto>>"
            );
    }

    [Test]
    public async Task Jagged_multidimensional_array_preserves_outer_rank_first_order()
    {
        var compilation = CompilationHelper.Create(MODELS);
        var intType = compilation.GetSpecialType(SpecialType.System_Int32);
        var rank2 = compilation.CreateArrayTypeSymbol(intType, rank: 2);
        var jaggedOfRank2 = compilation.CreateArrayTypeSymbol(rank2, rank: 1);

        var result = JsonSerializableRootCollector.Collect(compilation, [jaggedOfRank2]);

        await Assert.That(result.Diagnostics).IsEmpty();
        var roots = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(roots).Contains("int[][,]");
        await Assert.That(roots).DoesNotContain("int[,][]");
    }

    [Test]
    public async Task Symbol_based_stj_default_property_names_detect_nested_generic_and_array_collisions()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;

            namespace N
            {
                [DataContract]
                public sealed class X
                {
                    [DataMember]
                    public required string Value { get; init; }
                }
            }

            namespace Tests
            {
                public sealed class Outer<T>
                {
                    [DataContract]
                    public sealed class Inner
                    {
                        [DataMember]
                        public required T Value { get; init; }
                    }

                    [DataContract]
                    public sealed class Inner<U>
                    {
                        [DataMember]
                        public required T First { get; init; }

                        [DataMember]
                        public required U Second { get; init; }
                    }
                }

                [DataContract]
                public sealed class Wrapper<T>
                {
                    [DataMember]
                    public required T Value { get; init; }
                }

                [DataContract]
                public sealed class InnerInt32
                {
                    [DataMember]
                    public required int V { get; init; }
                }

                [DataContract]
                public sealed class InnerXInt32
                {
                    [DataMember]
                    public required int V { get; init; }
                }

                [DataContract]
                public sealed class WrapperInt32Array2D
                {
                    [DataMember]
                    public required int V { get; init; }
                }

                [DataContract]
                public sealed class WrapperInt32Array2DArray
                {
                    [DataMember]
                    public required int V { get; init; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var intType = compilation.GetSpecialType(SpecialType.System_Int32);
        var nX = compilation.GetTypeByMetadataName("N.X")!;
        var outerDef = compilation.GetTypeByMetadataName("Tests.Outer`1")!;
        var wrapperDef = compilation.GetTypeByMetadataName("Tests.Wrapper`1")!;

        var outerIntInner = outerDef.Construct(intType).GetTypeMembers("Inner", 0).Single();
        var outerXInnerInt = outerDef.Construct(nX).GetTypeMembers("Inner", 1).Single().Construct(intType);
        var intRank2 = compilation.CreateArrayTypeSymbol(intType, rank: 2);
        var intJaggedRank2 = compilation.CreateArrayTypeSymbol(intRank2, rank: 1);
        var wrapperRank2 = wrapperDef.Construct(intRank2);
        var wrapperJaggedRank2 = wrapperDef.Construct(intJaggedRank2);

        var innerInt32Dto = compilation.GetTypeByMetadataName("Tests.InnerInt32")!;
        var innerXInt32Dto = compilation.GetTypeByMetadataName("Tests.InnerXInt32")!;
        var wrapperRank2Dto = compilation.GetTypeByMetadataName("Tests.WrapperInt32Array2D")!;
        var wrapperJaggedRank2Dto = compilation.GetTypeByMetadataName("Tests.WrapperInt32Array2DArray")!;

        var result = JsonSerializableRootCollector.Collect(
            compilation,
            [
                outerIntInner,
                innerInt32Dto,
                outerXInnerInt,
                innerXInt32Dto,
                wrapperRank2,
                wrapperRank2Dto,
                wrapperJaggedRank2,
                wrapperJaggedRank2Dto,
            ]
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        var roots = result.Contexts[0].Roots;

        var r1 = roots.Single(r => r.TypeDisplayName == "global::Tests.Outer<int>.Inner");
        var r1Peer = roots.Single(r => r.TypeDisplayName == "global::Tests.InnerInt32");
        await Assert.That(r1.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r1Peer.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r1.TypeInfoPropertyName).IsNotEqualTo(r1Peer.TypeInfoPropertyName);

        var r2 = roots.Single(r => r.TypeDisplayName == "global::Tests.Outer<global::N.X>.Inner<int>");
        var r2Peer = roots.Single(r => r.TypeDisplayName == "global::Tests.InnerXInt32");
        await Assert.That(r2.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r2Peer.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r2.TypeInfoPropertyName).IsNotEqualTo(r2Peer.TypeInfoPropertyName);

        var r3 = roots.Single(r => r.TypeDisplayName == "global::Tests.Wrapper<int[,]>");
        var r3Peer = roots.Single(r => r.TypeDisplayName == "global::Tests.WrapperInt32Array2D");
        await Assert.That(r3.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r3Peer.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r3.TypeInfoPropertyName).IsNotEqualTo(r3Peer.TypeInfoPropertyName);

        var r4 = roots.Single(r => r.TypeDisplayName == "global::Tests.Wrapper<int[][,]>");
        var r4Peer = roots.Single(r => r.TypeDisplayName == "global::Tests.WrapperInt32Array2DArray");
        await Assert.That(r4.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r4Peer.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r4.TypeInfoPropertyName).IsNotEqualTo(r4Peer.TypeInfoPropertyName);
    }

    [Test]
    public async Task Unresolved_IReadOnlyList_of_string_member_is_discovered_when_bcl_types_are_error_symbols()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Consumer;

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
                public required string Title { get; init; }

                [DataMember]
                public required List<ChildDto> Children { get; init; }

                [DataMember]
                public required IReadOnlyList<string> Tags { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class ConsumerJsonContext : JsonSerializerContext;
            """;

        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var noBclCompilation = CSharpCompilation.Create(
            "ConsumerNoBcl",
            [CSharpSyntaxTree.ParseText(SOURCE, parseOptions, path: "Models.cs")],
            references: [],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        var parentNoBcl = noBclCompilation.GetTypeByMetadataName("Consumer.ParentDto")!;
        var tagsNoBcl = parentNoBcl.GetMembers("Tags").OfType<IPropertySymbol>().Single().Type;
        await Assert.That(tagsNoBcl is IErrorTypeSymbol).IsTrue();
        await Assert.That(((IErrorTypeSymbol)tagsNoBcl).TypeArguments[0] is IErrorTypeSymbol).IsTrue();

        var noBclResult = JsonSerializableRootCollector.Collect(noBclCompilation, [parentNoBcl]);
        await Assert.That(noBclResult.Diagnostics).IsEmpty();
        var noBclRoots = noBclResult.Contexts[0].RootTypeDisplayNames;
        await Assert.That(noBclRoots).Contains("global::Consumer.ChildDto");
        await Assert.That(noBclRoots).Contains("global::Consumer.ParentDto");
        await Assert.That(noBclRoots).Contains("global::System.Collections.Generic.List<global::Consumer.ChildDto>");
        await Assert.That(noBclRoots).Contains("global::System.Collections.Generic.IReadOnlyList<string>");

        const string DUPLICATE_BCL = """
            namespace System
            {
                public sealed class String
                {
                }
            }

            namespace System.Collections.Generic
            {
                public interface IReadOnlyList<out T>
                {
                }
            }
            """;

        var dupCompilation = CSharpCompilation.Create(
            "DupBcl",
            [CSharpSyntaxTree.ParseText(DUPLICATE_BCL, parseOptions, path: "DupBcl.cs")],
            references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using var dupStream = new MemoryStream();
        var emitResult = dupCompilation.Emit(dupStream);
        await Assert.That(emitResult.Success).IsTrue();
        dupStream.Position = 0;

        const string IMPLICIT_USINGS = """
            global using System;
            global using System.Collections.Generic;
            """;

        const string AMBIGUOUS_EXTRA = """
            using System.Runtime.Serialization;

            namespace Consumer;

            [DataContract]
            public sealed class AmbiguousStringListDto
            {
                [DataMember]
                public required List<System.String> Names { get; init; }
            }
            """;

        var dupConsumerCompilation = CompilationHelper
            .Create(IMPLICIT_USINGS, SOURCE, AMBIGUOUS_EXTRA)
            .AddReferences(MetadataReference.CreateFromStream(dupStream));

        var dupResult = JsonSerializableRootCollector.Collect(dupConsumerCompilation);
        await Assert.That(dupResult.Diagnostics).IsEmpty();
        await Assert.That(dupResult.Contexts).HasSingleItem();
        var dupRoots = dupResult.Contexts[0].RootTypeDisplayNames;
        await Assert.That(dupRoots).Contains("global::Consumer.ChildDto");
        await Assert.That(dupRoots).Contains("global::Consumer.ParentDto");
        await Assert.That(dupRoots).Contains("global::Consumer.AmbiguousStringListDto");
        await Assert.That(dupRoots).Contains("global::System.Collections.Generic.List<global::Consumer.ChildDto>");
        await Assert.That(dupRoots).Contains("global::System.Collections.Generic.List<string>");
        await Assert.That(dupRoots).Contains("global::System.Collections.Generic.IReadOnlyList<string>");
    }

    [Test]
    public async Task Unannotated_public_non_json_property_on_datacontract_with_datamember_is_refused()
    {
        const string SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;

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
                public sealed class Upload
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var uploadType = compilation.GetTypeByMetadataName("Tests.Upload")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [uploadType]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).HasSingleItem();
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Unannotated_public_expanding_generic_property_on_datacontract_with_datamember_reports_OSJ0010()
    {
        const string SOURCE = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;

            namespace Tests;

            [DataContract]
            public sealed class Node<T>
            {
                [DataMember]
                public int A { get; set; }

                public Node<List<T>>? Next { get; set; }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var nodeDef = compilation.GetTypeByMetadataName("Tests.Node`1")!;
        var nodeOfInt = nodeDef.Construct(compilation.GetSpecialType(SpecialType.System_Int32));

        var result = JsonSerializableRootCollector.Collect(compilation, [nodeOfInt]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).IsNotEmpty();
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Unformattable_reachable_generic_array_and_collection_each_report_OSJ0010()
    {
        const string SOURCE = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;

            namespace Tests;

            [DataContract]
            public sealed class UnformattableMembersHolder
            {
                [DataMember]
                public required WrapperDto<GeneratedDto> Wrapped { get; init; }

                [DataMember]
                public required GeneratedDto[] Items { get; init; }

                [DataMember]
                public required List<GeneratedDto> ItemList { get; init; }
            }
            """;

        var compilation = CompilationHelper.Create(MODELS, SOURCE);
        var holderType = compilation.GetTypeByMetadataName("Tests.UnformattableMembersHolder")!;

        var result = JsonSerializableRootCollector.Collect(compilation, [holderType]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).Count().IsEqualTo(4);
        await Assert.That(osj0010).Contains(d => d.Message.Contains("WrapperDto", StringComparison.Ordinal));
        await Assert.That(osj0010).Contains(d => d.Message.Contains("array type", StringComparison.Ordinal));
        await Assert.That(osj0010).Contains(d => d.Message.Contains("List", StringComparison.Ordinal));
        await Assert.That(osj0010).Contains(d => d.Message.Contains("GeneratedDto", StringComparison.Ordinal));

        var roots = result.Contexts[0].RootTypeDisplayNames;
        await Assert.That(roots).Contains("global::Tests.UnformattableMembersHolder");
        await Assert.That(roots).DoesNotContain(r => r.Contains("GeneratedDto", StringComparison.Ordinal));
    }

    [Test]
    public async Task Dynamic_explicit_and_reachable_types_report_OSJ0010()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;

            namespace Tests;

            [DataContract]
            public sealed class DynamicHolder
            {
                [DataMember]
                public required dynamic Payload { get; init; }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var holderType = compilation.GetTypeByMetadataName("Tests.DynamicHolder")!;

        var explicitResult = JsonSerializableRootCollector.Collect(compilation, [compilation.DynamicType]);
        var explicitOsj0010 = explicitResult
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(explicitOsj0010).HasSingleItem();
        await Assert.That(explicitOsj0010[0].Message).Contains("is dynamic");
        await Assert.That(explicitResult.Contexts[0].Roots).IsEmpty();

        var reachableResult = JsonSerializableRootCollector.Collect(compilation, [holderType]);
        var reachableOsj0010 = reachableResult
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(reachableOsj0010).HasSingleItem();
        await Assert.That(reachableOsj0010[0].Message).Contains("is dynamic");
    }

    [Test]
    public async Task Ambiguous_MemoryStream_in_List_is_refused_as_non_json_framework_type()
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        const string DUP_MEMORY_STREAM = """
            namespace System.IO
            {
                public class MemoryStream
                {
                }
            }
            """;

        var dupCompilation = CSharpCompilation.Create(
            "DupMemoryStream",
            [CSharpSyntaxTree.ParseText(DUP_MEMORY_STREAM, parseOptions, path: "DupMemoryStream.cs")],
            references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using var dupStream = new MemoryStream();
        var emitResult = dupCompilation.Emit(dupStream);
        await Assert.That(emitResult.Success).IsTrue();
        dupStream.Position = 0;

        const string CONSUMER = """
            using System.Collections.Generic;
            using System.IO;
            using System.Runtime.Serialization;

            namespace Consumer;

            [DataContract]
            public sealed class StreamListHolder
            {
                [DataMember]
                public required List<MemoryStream> Streams { get; init; }
            }
            """;

        var compilation = CompilationHelper
            .Create(CONSUMER)
            .AddReferences(MetadataReference.CreateFromStream(dupStream));

        var holder = compilation.GetTypeByMetadataName("Consumer.StreamListHolder")!;
        var listOfMemoryStream = (INamedTypeSymbol)holder.GetMembers("Streams").OfType<IPropertySymbol>().Single().Type;
        var memoryStreamArg = listOfMemoryStream.TypeArguments[0];
        await Assert.That(memoryStreamArg is IErrorTypeSymbol { CandidateReason: CandidateReason.Ambiguous }).IsTrue();

        var result = JsonSerializableRootCollector.Collect(compilation, [listOfMemoryStream]);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).HasSingleItem();
        await Assert.That(result.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Ambiguous_Acme_Collections_List_formats_as_Acme_not_System_Collections_Generic()
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        const string ACME_LIST = """
            namespace Acme.Collections
            {
                public sealed class List<T>
                {
                    public T? Value { get; init; }
                }
            }
            """;

        using var acmeAStream = new MemoryStream();
        var acmeACompilation = CSharpCompilation.Create(
            "AcmeCollectionsA",
            [CSharpSyntaxTree.ParseText(ACME_LIST, parseOptions, path: "AcmeListA.cs")],
            references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(acmeACompilation.Emit(acmeAStream).Success).IsTrue();
        acmeAStream.Position = 0;

        using var acmeBStream = new MemoryStream();
        var acmeBCompilation = CSharpCompilation.Create(
            "AcmeCollectionsB",
            [CSharpSyntaxTree.ParseText(ACME_LIST, parseOptions, path: "AcmeListB.cs")],
            references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(acmeBCompilation.Emit(acmeBStream).Success).IsTrue();
        acmeBStream.Position = 0;

        const string CONSUMER = """
            using System.Runtime.Serialization;

            namespace Consumer;

            [DataContract]
            public sealed class AcmeListHolder
            {
                [DataMember]
                public required Acme.Collections.List<int> Items { get; init; }
            }
            """;

        var compilation = CompilationHelper
            .Create(CONSUMER)
            .AddReferences(
                MetadataReference.CreateFromStream(acmeAStream),
                MetadataReference.CreateFromStream(acmeBStream)
            );

        var holder = compilation.GetTypeByMetadataName("Consumer.AcmeListHolder")!;
        var acmeListOfInt = holder.GetMembers("Items").OfType<IPropertySymbol>().Single().Type;
        await Assert.That(acmeListOfInt is IErrorTypeSymbol { CandidateReason: CandidateReason.Ambiguous }).IsTrue();

        var explicitResult = JsonSerializableRootCollector.Collect(compilation, [acmeListOfInt]);
        await Assert.That(explicitResult.Diagnostics).IsEmpty();
        var explicitRoots = explicitResult.Contexts[0].RootTypeDisplayNames;
        await Assert.That(explicitRoots).Contains("global::Acme.Collections.List<int>");
        await Assert.That(explicitRoots).DoesNotContain("global::System.Collections.Generic.List<int>");

        var holderResult = JsonSerializableRootCollector.Collect(compilation, [holder]);
        await Assert.That(holderResult.Diagnostics).IsEmpty();
        var holderRoots = holderResult.Contexts[0].RootTypeDisplayNames;
        await Assert.That(holderRoots).Contains("global::Consumer.AcmeListHolder");
        await Assert.That(holderRoots).Contains("global::Acme.Collections.List<int>");
        await Assert.That(holderRoots).DoesNotContain("global::System.Collections.Generic.List<int>");
    }

    [Test]
    public async Task Main_walk_per_definition_cap_with_257_wrappers_reports_OSJ0010_naming_per_definition_limit()
    {
        var sb = new StringBuilder();
        sb.AppendLine("using System.Runtime.Serialization;");
        sb.AppendLine();
        sb.AppendLine("namespace Tests;");
        sb.AppendLine();
        sb.AppendLine("[DataContract]");
        sb.AppendLine("public sealed class Wrapper<T>");
        sb.AppendLine("{");
        sb.AppendLine("    [DataMember]");
        sb.AppendLine("    public required T Value { get; init; }");
        sb.AppendLine("}");
        sb.AppendLine();

        for (var i = 0; i < 257; i++)
        {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"public sealed class Arg{i} {{ public int Id {{ get; init; }} }}"
            );
        }

        var compilation = CompilationHelper.Create(sb.ToString());
        var wrapperDef = compilation.GetTypeByMetadataName("Tests.Wrapper`1")!;
        var roots = new List<ITypeSymbol>(257);
        for (var i = 0; i < 257; i++)
        {
            var argType = compilation.GetTypeByMetadataName($"Tests.Arg{i.ToString(CultureInfo.InvariantCulture)}")!;
            roots.Add(wrapperDef.Construct(argType));
        }

        var result = JsonSerializableRootCollector.Collect(compilation, roots);

        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).HasSingleItem();
        await Assert.That(osj0010[0].Message).Contains("per-definition constructed-instance limit (256)");
        await Assert
            .That(result.Contexts[0].RootTypeDisplayNames)
            .Contains("global::Tests.Wrapper<global::Tests.Arg0>");
        await Assert
            .That(result.Contexts[0].RootTypeDisplayNames)
            .DoesNotContain("global::Tests.Wrapper<global::Tests.Arg256>");
    }

    [Test]
    public async Task Ambiguous_collection_subclass_inheriting_List_of_IFormFile_is_refused()
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var baseRefs = CompilationHelper.Create("").References;

        const string FORM_FILE_STUB = """
            using System.IO;

            namespace Microsoft.AspNetCore.Http
            {
                public interface IFormFile
                {
                    string FileName { get; }
                    Stream OpenReadStream();
                }
            }
            """;

        using var stubStream = new MemoryStream();
        var stubCompilation = CSharpCompilation.Create(
            "FormFileStub",
            [CSharpSyntaxTree.ParseText(FORM_FILE_STUB, parseOptions, path: "FormFileStub.cs")],
            references: baseRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(stubCompilation.Emit(stubStream).Success).IsTrue();
        var stubRef = MetadataReference.CreateFromImage(stubStream.ToArray());

        const string BAG_SOURCE = """
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Http;

            namespace Acme
            {
                public sealed class Bag<T> : List<IFormFile>
                {
                }
            }
            """;

        MetadataReference[] bagRefs = [.. baseRefs, stubRef];
        using var bagAStream = new MemoryStream();
        var bagACompilation = CSharpCompilation.Create(
            "AcmeBagA",
            [CSharpSyntaxTree.ParseText(BAG_SOURCE, parseOptions, path: "BagA.cs")],
            references: bagRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(bagACompilation.Emit(bagAStream).Success).IsTrue();

        using var bagBStream = new MemoryStream();
        var bagBCompilation = CSharpCompilation.Create(
            "AcmeBagB",
            [CSharpSyntaxTree.ParseText(BAG_SOURCE, parseOptions, path: "BagB.cs")],
            references: bagRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(bagBCompilation.Emit(bagBStream).Success).IsTrue();

        const string CONSUMER = """
            using System.Runtime.Serialization;

            namespace Consumer;

            [DataContract]
            public sealed class BagHolder
            {
                [DataMember]
                public required Acme.Bag<int> Items { get; init; }
            }
            """;

        var compilation = CompilationHelper
            .Create(CONSUMER)
            .AddReferences(
                stubRef,
                MetadataReference.CreateFromImage(bagAStream.ToArray()),
                MetadataReference.CreateFromImage(bagBStream.ToArray())
            );

        var holder = compilation.GetTypeByMetadataName("Consumer.BagHolder")!;
        var bagOfInt = holder.GetMembers("Items").OfType<IPropertySymbol>().Single().Type;
        await Assert.That(bagOfInt is IErrorTypeSymbol { CandidateReason: CandidateReason.Ambiguous }).IsTrue();

        var explicitResult = JsonSerializableRootCollector.Collect(compilation, [bagOfInt]);
        var explicitOsj0010 = explicitResult
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(explicitOsj0010).HasSingleItem();
        await Assert.That(explicitOsj0010[0].Message).Contains("non-JSON framework type");
        await Assert.That(explicitResult.Contexts[0].Roots).IsEmpty();

        var holderResult = JsonSerializableRootCollector.Collect(compilation, [holder]);
        var holderOsj0010 = holderResult
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(holderOsj0010).HasSingleItem();
        await Assert.That(holderOsj0010[0].Message).Contains("non-JSON framework type");
        await Assert.That(holderResult.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Non_generic_collection_implementing_IEnumerable_of_IFormFile_is_refused()
    {
        const string SOURCE = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.IO;
            using System.Runtime.Serialization;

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
                public sealed class Uploads : IEnumerable<Microsoft.AspNetCore.Http.IFormFile>
                {
                    public IEnumerator<Microsoft.AspNetCore.Http.IFormFile> GetEnumerator() =>
                        throw new NotSupportedException();

                    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
                }

                [DataContract]
                public sealed class UploadsHolder
                {
                    [DataMember]
                    public required Uploads Files { get; init; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var uploads = compilation.GetTypeByMetadataName("Tests.Uploads")!;
        var holder = compilation.GetTypeByMetadataName("Tests.UploadsHolder")!;

        var uploadsResult = JsonSerializableRootCollector.Collect(compilation, [uploads]);
        var uploadsOsj0010 = uploadsResult
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(uploadsOsj0010).HasSingleItem();
        await Assert.That(uploadsResult.Contexts[0].Roots).IsEmpty();

        var holderResult = JsonSerializableRootCollector.Collect(compilation, [holder]);
        var holderOsj0010 = holderResult
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(holderOsj0010).HasSingleItem();
        await Assert.That(holderResult.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Safety_walk_refuses_IgnoreDataMember_conditional_JsonIgnore_and_JsonInclude_non_json_members()
    {
        const string SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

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
                public sealed class IgnoreDataMemberUpload
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [IgnoreDataMember]
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class ConditionalJsonIgnoreUpload
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
                    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
                }

                [DataContract]
                public sealed class JsonIncludeInternalUpload
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [JsonInclude]
                    internal Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class JsonIncludeFieldUpload
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [JsonInclude]
                    public Microsoft.AspNetCore.Http.IFormFile File = default!;
                }

                [DataContract]
                public sealed class UnconditionalJsonIgnoreDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [JsonIgnore]
                    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
                }

                [DataContract]
                public sealed class AlwaysJsonIgnoreDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [JsonIgnore(Condition = JsonIgnoreCondition.Always)]
                    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        string[] refusedNames =
        [
            "Tests.IgnoreDataMemberUpload",
            "Tests.ConditionalJsonIgnoreUpload",
            "Tests.JsonIncludeInternalUpload",
            "Tests.JsonIncludeFieldUpload",
        ];

        foreach (var typeName in refusedNames)
        {
            var type = compilation.GetTypeByMetadataName(typeName)!;
            var result = JsonSerializableRootCollector.Collect(compilation, [type]);
            var osj0010 = result
                .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
                .ToList();
            await Assert.That(osj0010).HasSingleItem();
            await Assert.That(result.Contexts[0].Roots).IsEmpty();
        }

        string[] allowedNames = ["Tests.UnconditionalJsonIgnoreDto", "Tests.AlwaysJsonIgnoreDto"];
        foreach (var typeName in allowedNames)
        {
            var type = compilation.GetTypeByMetadataName(typeName)!;
            var result = JsonSerializableRootCollector.Collect(compilation, [type]);
            await Assert.That(result.Diagnostics).IsEmpty();
            await Assert.That(result.Contexts[0].RootTypeDisplayNames).Contains($"global::{typeName}");
        }
    }

    [Test]
    public async Task Bare_unresolved_reachable_member_and_unemitted_list_element_each_report_OSJ0010()
    {
        const string SOURCE = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;

            namespace Tests;

            [DataContract]
            public sealed class BareUnresolvedHolder
            {
                [DataMember]
                public required GeneratedDto Item { get; init; }
            }

            [DataContract]
            public sealed class UnemittedListHolder
            {
                [DataMember]
                public required List<GeneratedDto> Items { get; init; }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var bareHolder = compilation.GetTypeByMetadataName("Tests.BareUnresolvedHolder")!;
        var listHolder = compilation.GetTypeByMetadataName("Tests.UnemittedListHolder")!;

        var bareResult = JsonSerializableRootCollector.Collect(compilation, [bareHolder]);
        var bareOsj0010 = bareResult
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(bareOsj0010).HasSingleItem();
        await Assert.That(bareOsj0010[0].Message).Contains("GeneratedDto", StringComparison.Ordinal);
        await Assert.That(bareResult.Contexts[0].RootTypeDisplayNames).Contains("global::Tests.BareUnresolvedHolder");
        await Assert
            .That(bareResult.Contexts[0].RootTypeDisplayNames)
            .DoesNotContain(r => r.Contains("GeneratedDto", StringComparison.Ordinal));

        var listResult = JsonSerializableRootCollector.Collect(
            compilation,
            [listHolder],
            new DiscoveryOptions { IncludeList = false }
        );
        var listOsj0010 = listResult
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(listOsj0010).HasSingleItem();
        await Assert.That(listOsj0010[0].Message).Contains("GeneratedDto", StringComparison.Ordinal);
        await Assert.That(listResult.Contexts[0].RootTypeDisplayNames).Contains("global::Tests.UnemittedListHolder");
        await Assert
            .That(listResult.Contexts[0].RootTypeDisplayNames)
            .DoesNotContain(r => r.Contains("GeneratedDto", StringComparison.Ordinal));
    }

    [Test]
    public async Task Ambiguous_dto_with_dynamic_member_reports_OSJ0010()
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var baseRefs = CompilationHelper.Create("").References;
        var dynamicAttrRef = MetadataReference.CreateFromFile(
            typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location
        );
        MetadataReference[] dtoRefs = [.. baseRefs, dynamicAttrRef];

        const string DUP_DTO_WITH_DYNAMIC = """
            using System.Runtime.Serialization;

            namespace Acme
            {
                [DataContract]
                public sealed class DupDto
                {
                    [DataMember]
                    public required dynamic Payload { get; init; }
                }
            }
            """;

        const string DUP_DTO_CLEAN = """
            using System.Runtime.Serialization;

            namespace Acme
            {
                [DataContract]
                public sealed class DupDto
                {
                    [DataMember]
                    public required string Name { get; init; }
                }
            }
            """;

        using var dtoAStream = new MemoryStream();
        var dtoACompilation = CSharpCompilation.Create(
            "AcmeDupDtoA",
            [CSharpSyntaxTree.ParseText(DUP_DTO_CLEAN, parseOptions, path: "DupDtoA.cs")],
            references: dtoRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(dtoACompilation.Emit(dtoAStream).Success).IsTrue();

        using var dtoBStream = new MemoryStream();
        var dtoBCompilation = CSharpCompilation.Create(
            "AcmeDupDtoB",
            [CSharpSyntaxTree.ParseText(DUP_DTO_WITH_DYNAMIC, parseOptions, path: "DupDtoB.cs")],
            references: dtoRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(dtoBCompilation.Emit(dtoBStream).Success).IsTrue();

        const string CONSUMER = """
            using System.Runtime.Serialization;

            namespace Consumer;

            [DataContract]
            public sealed class DupDtoHolder
            {
                [DataMember]
                public required Acme.DupDto Item { get; init; }
            }
            """;

        var compilation = CompilationHelper
            .Create(CONSUMER)
            .AddReferences(
                dynamicAttrRef,
                MetadataReference.CreateFromImage(dtoAStream.ToArray()),
                MetadataReference.CreateFromImage(dtoBStream.ToArray())
            );

        var holder = compilation.GetTypeByMetadataName("Consumer.DupDtoHolder")!;
        var dupDto = holder.GetMembers("Item").OfType<IPropertySymbol>().Single().Type;
        await Assert.That(dupDto is IErrorTypeSymbol { CandidateReason: CandidateReason.Ambiguous }).IsTrue();

        var result = JsonSerializableRootCollector.Collect(compilation, [holder]);
        var osj0010 = result
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(osj0010).HasSingleItem();
        await Assert.That(osj0010[0].Message).Contains("is dynamic", StringComparison.Ordinal);
    }

    [Test]
    public async Task Unresolved_ambiguous_and_other_library_JsonIgnore_follow_stj_rules()
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var baseRefs = CompilationHelper.Create("").References;

        const string FORM_FILE_STUB = """
            using System.IO;

            namespace Microsoft.AspNetCore.Http
            {
                public interface IFormFile
                {
                    string FileName { get; }
                    Stream OpenReadStream();
                }
            }
            """;

        const string UNRESOLVED_USING = """
            using System.Runtime.Serialization;

            namespace Tests
            {
                [DataContract]
                public sealed class UnresolvedConditionalDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
                    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
                }

                [DataContract]
                public sealed class UnresolvedUnconditionalDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [JsonIgnore]
                    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
                }

                [DataContract]
                public sealed class UnresolvedAlwaysDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [JsonIgnore(Condition = JsonIgnoreCondition.Always)]
                    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
                }
            }
            """;

        var unresolvedComp = CompilationHelper.Create(FORM_FILE_STUB, UNRESOLVED_USING);
        var unresolvedCond = unresolvedComp.GetTypeByMetadataName("Tests.UnresolvedConditionalDto")!;
        var condAttr = unresolvedCond.GetMembers("File").OfType<IPropertySymbol>().Single().GetAttributes().Single();
        await Assert.That(condAttr.AttributeClass is IErrorTypeSymbol).IsTrue();

        var condRes = JsonSerializableRootCollector.Collect(unresolvedComp, [unresolvedCond]);
        await Assert.That(condRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert.That(condRes.Contexts[0].Roots).IsEmpty();

        string[] allowedNames = ["Tests.UnresolvedUnconditionalDto", "Tests.UnresolvedAlwaysDto"];
        foreach (var allowedName in allowedNames)
        {
            var t = unresolvedComp.GetTypeByMetadataName(allowedName)!;
            var res = JsonSerializableRootCollector.Collect(unresolvedComp, [t]);
            await Assert.That(res.Diagnostics).IsEmpty();
            await Assert.That(res.Contexts[0].RootTypeDisplayNames).Contains($"global::{allowedName}");
        }

        const string DUP_STJ_IGNORE = """
            using System;

            namespace System.Text.Json.Serialization
            {
                public enum JsonIgnoreCondition
                {
                    Never = 0,
                    Always = 1,
                    WhenWritingDefault = 2,
                    WhenWritingNull = 3,
                }

                [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
                public sealed class JsonIgnoreAttribute : Attribute
                {
                    public JsonIgnoreCondition Condition { get; set; }
                }
            }
            """;

        using var dupStjStream = new MemoryStream();
        var dupStjComp = CSharpCompilation.Create(
            "DupStjIgnore",
            [CSharpSyntaxTree.ParseText(DUP_STJ_IGNORE, parseOptions, path: "DupStjIgnore.cs")],
            references: baseRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(dupStjComp.Emit(dupStjStream).Success).IsTrue();

        const string AMBIGUOUS_CONSUMER = """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

            namespace Tests
            {
                [DataContract]
                public sealed class AmbiguousConditionalDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
                    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
                }
            }
            """;

        var ambComp = CompilationHelper
            .Create(FORM_FILE_STUB, AMBIGUOUS_CONSUMER)
            .AddReferences(MetadataReference.CreateFromImage(dupStjStream.ToArray()));
        var ambDto = ambComp.GetTypeByMetadataName("Tests.AmbiguousConditionalDto")!;
        var ambAttr = ambDto.GetMembers("File").OfType<IPropertySymbol>().Single().GetAttributes().Single();
        await Assert
            .That(ambAttr.AttributeClass is IErrorTypeSymbol { CandidateReason: CandidateReason.Ambiguous })
            .IsTrue();
        var ambRes = JsonSerializableRootCollector.Collect(ambComp, [ambDto]);
        await Assert.That(ambRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert.That(ambRes.Contexts[0].Roots).IsEmpty();

        const string OTHER_LIB_SOURCE = """
            using System;
            using System.Runtime.Serialization;

            namespace OtherLib
            {
                [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
                public sealed class JsonIgnoreAttribute : Attribute
                {
                }
            }

            namespace Tests
            {
                [DataContract]
                public sealed class OtherLibIgnoredDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [OtherLib.JsonIgnore]
                    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
                }
            }
            """;

        var otherWithStj = CompilationHelper.Create(FORM_FILE_STUB, OTHER_LIB_SOURCE);
        var otherWithStjDto = otherWithStj.GetTypeByMetadataName("Tests.OtherLibIgnoredDto")!;
        var otherWithStjRes = JsonSerializableRootCollector.Collect(otherWithStj, [otherWithStjDto]);
        await Assert.That(otherWithStjRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert.That(otherWithStjRes.Contexts[0].Roots).IsEmpty();

        var stjLocation = typeof(System.Text.Json.Serialization.JsonSerializerContext).Assembly.Location;
        var noStjRefs = baseRefs
            .Where(r => !string.Equals(r.Display, stjLocation, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var otherNoStj = CSharpCompilation.Create(
            "NoStj",
            [
                CSharpSyntaxTree.ParseText(FORM_FILE_STUB, parseOptions, path: "Stub.cs"),
                CSharpSyntaxTree.ParseText(OTHER_LIB_SOURCE, parseOptions, path: "Other.cs"),
            ],
            references: noStjRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert
            .That(otherNoStj.GetTypeByMetadataName("System.Text.Json.Serialization.JsonIgnoreAttribute"))
            .IsNull();
        var otherNoStjDto = otherNoStj.GetTypeByMetadataName("Tests.OtherLibIgnoredDto")!;
        var otherNoStjRes = JsonSerializableRootCollector.Collect(otherNoStj, [otherNoStjDto]);
        await Assert.That(otherNoStjRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert.That(otherNoStjRes.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Safety_walk_refuses_set_only_public_field_async_enumerable_derived_type_and_ctor_parameters()
    {
        const string SOURCE = """
            using System.Collections.Generic;
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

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
                public sealed class SetOnlyPublicDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    public Microsoft.AspNetCore.Http.IFormFile File
                    {
                        set { }
                    }
                }

                [DataContract]
                public sealed class JsonIncludeInternalSetOnlyDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    [JsonInclude]
                    internal Microsoft.AspNetCore.Http.IFormFile File
                    {
                        set { }
                    }
                }

                [DataContract]
                public sealed class PublicFieldDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    public Microsoft.AspNetCore.Http.IFormFile File = default!;
                }

                [DataContract]
                public sealed class AsyncEnumerableDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";

                    public IAsyncEnumerable<Microsoft.AspNetCore.Http.IFormFile> Files { get; set; } = default!;
                }

                [JsonDerivedType(typeof(DerivedUpload))]
                [DataContract]
                public class SafeBaseDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";
                }

                public sealed class DerivedUpload : SafeBaseDto
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class CtorParamUploadDto
                {
                    public CtorParamUploadDto(Microsoft.AspNetCore.Http.IFormFile file)
                    {
                        _ = file;
                    }

                    [DataMember]
                    public string Title { get; set; } = "";
                }

                [DataContract]
                public sealed class SafeDtoWithExtraCtor
                {
                    public SafeDtoWithExtraCtor() { }

                    public SafeDtoWithExtraCtor(Stream stream)
                    {
                        _ = stream;
                    }

                    [DataMember]
                    public string Title { get; set; } = "";
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        string[] refusedNames =
        [
            "Tests.SetOnlyPublicDto",
            "Tests.JsonIncludeInternalSetOnlyDto",
            "Tests.PublicFieldDto",
            "Tests.AsyncEnumerableDto",
            "Tests.SafeBaseDto",
            "Tests.CtorParamUploadDto",
        ];

        foreach (var typeName in refusedNames)
        {
            var type = compilation.GetTypeByMetadataName(typeName)!;
            var res = JsonSerializableRootCollector.Collect(compilation, [type]);
            await Assert.That(res.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
            await Assert.That(res.Contexts[0].Roots).IsEmpty();
        }

        var safeDto = compilation.GetTypeByMetadataName("Tests.SafeDtoWithExtraCtor")!;
        var safeRes = JsonSerializableRootCollector.Collect(compilation, [safeDto]);
        await Assert.That(safeRes.Diagnostics).IsEmpty();
        await Assert.That(safeRes.Contexts[0].RootTypeDisplayNames).Contains("global::Tests.SafeDtoWithExtraCtor");
    }

    [Test]
    public async Task Ambiguous_abstract_dto_and_collection_element_report_OSJ0010_for_dynamic_member()
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var baseRefs = CompilationHelper.Create("").References;
        var dynamicAttrRef = MetadataReference.CreateFromFile(
            typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location
        );
        MetadataReference[] dtoRefs = [.. baseRefs, dynamicAttrRef];

        const string ABSTRACT_CLEAN = """
            using System.Runtime.Serialization;

            namespace Acme
            {
                [DataContract]
                public abstract class AbstractDupDto
                {
                    [DataMember]
                    public required string Name { get; init; }
                }
            }
            """;

        const string ABSTRACT_DYNAMIC = """
            using System.Runtime.Serialization;

            namespace Acme
            {
                [DataContract]
                public abstract class AbstractDupDto
                {
                    [DataMember]
                    public required dynamic Payload { get; init; }
                }
            }
            """;

        const string BAG_DYNAMIC = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;

            namespace Acme
            {
                [DataContract]
                public sealed class DtoWithDynamic
                {
                    [DataMember]
                    public required dynamic Payload { get; init; }
                }

                public sealed class DynamicBag<T> : List<DtoWithDynamic>
                {
                }
            }
            """;

        using var absAStream = new MemoryStream();
        var absAComp = CSharpCompilation.Create(
            "AbsDupA",
            [CSharpSyntaxTree.ParseText(ABSTRACT_CLEAN, parseOptions, path: "AbsA.cs")],
            references: dtoRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(absAComp.Emit(absAStream).Success).IsTrue();

        using var absBStream = new MemoryStream();
        var absBComp = CSharpCompilation.Create(
            "AbsDupB",
            [CSharpSyntaxTree.ParseText(ABSTRACT_DYNAMIC, parseOptions, path: "AbsB.cs")],
            references: dtoRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(absBComp.Emit(absBStream).Success).IsTrue();

        using var bagAStream = new MemoryStream();
        var bagAComp = CSharpCompilation.Create(
            "DynBagA",
            [CSharpSyntaxTree.ParseText(BAG_DYNAMIC, parseOptions, path: "BagA.cs")],
            references: dtoRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(bagAComp.Emit(bagAStream).Success).IsTrue();

        using var bagBStream = new MemoryStream();
        var bagBComp = CSharpCompilation.Create(
            "DynBagB",
            [CSharpSyntaxTree.ParseText(BAG_DYNAMIC, parseOptions, path: "BagB.cs")],
            references: dtoRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(bagBComp.Emit(bagBStream).Success).IsTrue();

        const string CONSUMER = """
            using System.Runtime.Serialization;

            namespace Consumer;

            [DataContract]
            public sealed class AbstractHolder
            {
                [DataMember]
                public required Acme.AbstractDupDto Item { get; init; }
            }

            [DataContract]
            public sealed class DynamicBagHolder
            {
                [DataMember]
                public required Acme.DynamicBag<int> Items { get; init; }
            }
            """;

        var comp = CompilationHelper
            .Create(CONSUMER)
            .AddReferences(
                dynamicAttrRef,
                MetadataReference.CreateFromImage(absAStream.ToArray()),
                MetadataReference.CreateFromImage(absBStream.ToArray()),
                MetadataReference.CreateFromImage(bagAStream.ToArray()),
                MetadataReference.CreateFromImage(bagBStream.ToArray())
            );

        var absHolder = comp.GetTypeByMetadataName("Consumer.AbstractHolder")!;
        var absRes = JsonSerializableRootCollector.Collect(comp, [absHolder]);
        var absOsj0010 = absRes
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(absOsj0010).HasSingleItem();
        await Assert.That(absOsj0010[0].Message).Contains("is dynamic", StringComparison.Ordinal);

        var bagHolder = comp.GetTypeByMetadataName("Consumer.DynamicBagHolder")!;
        var bagRes = JsonSerializableRootCollector.Collect(comp, [bagHolder]);
        var bagOsj0010 = bagRes
            .Diagnostics.Where(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error)
            .ToList();
        await Assert.That(bagOsj0010).HasSingleItem();
        await Assert.That(bagOsj0010[0].Message).Contains("is dynamic", StringComparison.Ordinal);
    }

    [Test]
    public async Task Stj_collection_extra_property_and_indexer_are_accepted()
    {
        const string SOURCE = """
            using System;
            using System.Collections.Generic;
            using System.IO;
            using System.Runtime.Serialization;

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
                public sealed class Lines<T> : List<T>
                {
                    public Stream? Source { get; }
                }

                [DataContract]
                public sealed class LinesHolder
                {
                    [DataMember]
                    public required Lines<string> Items { get; init; }
                }

                [DataContract]
                public sealed class IndexerDto
                {
                    [DataMember]
                    public string Name { get; set; } = "";

                    public Microsoft.AspNetCore.Http.IFormFile this[int index] =>
                        throw new NotSupportedException();
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var linesHolder = compilation.GetTypeByMetadataName("Tests.LinesHolder")!;
        var indexerDto = compilation.GetTypeByMetadataName("Tests.IndexerDto")!;

        var linesRes = JsonSerializableRootCollector.Collect(compilation, [linesHolder]);
        await Assert.That(linesRes.Diagnostics).IsEmpty();
        await Assert.That(linesRes.Contexts[0].RootTypeDisplayNames).Contains("global::Tests.LinesHolder");
        await Assert.That(linesRes.Contexts[0].RootTypeDisplayNames).Contains("global::Tests.Lines<string>");

        var indexerRes = JsonSerializableRootCollector.Collect(compilation, [indexerDto]);
        await Assert.That(indexerRes.Diagnostics).IsEmpty();
        await Assert.That(indexerRes.Contexts[0].RootTypeDisplayNames).Contains("global::Tests.IndexerDto");
    }

    [Test]
    public async Task Unresolved_and_ambiguous_JsonDerivedType_fail_closed_with_OSJ0010()
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var baseRefs = CompilationHelper.Create("").References;

        const string FORM_FILE_STUB = """
            using System.IO;

            namespace Microsoft.AspNetCore.Http
            {
                public interface IFormFile
                {
                    string FileName { get; }
                    Stream OpenReadStream();
                }
            }
            """;

        const string UNRESOLVED_DERIVED = """
            using System.Runtime.Serialization;

            namespace Tests
            {
                [JsonDerivedType(typeof(UploadDerived))]
                [DataContract]
                public class UnresolvedBaseDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";
                }

                public sealed class UploadDerived : UnresolvedBaseDto
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [JsonDerivedType(typeof(MissingDerivedType))]
                [DataContract]
                public class UnresolvedMissingTargetDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";
                }
            }
            """;

        var unresolvedComp = CompilationHelper.Create(FORM_FILE_STUB, UNRESOLVED_DERIVED);
        var unresolvedBase = unresolvedComp.GetTypeByMetadataName("Tests.UnresolvedBaseDto")!;
        var unresolvedAttr = unresolvedBase.GetAttributes().First(a => a.AttributeClass is IErrorTypeSymbol);
        await Assert.That(unresolvedAttr.ConstructorArguments.Length).IsEqualTo(0);

        var unresolvedRes = JsonSerializableRootCollector.Collect(unresolvedComp, [unresolvedBase]);
        await Assert.That(unresolvedRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert.That(unresolvedRes.Contexts[0].Roots).IsEmpty();

        var missingTargetBase = unresolvedComp.GetTypeByMetadataName("Tests.UnresolvedMissingTargetDto")!;
        var missingTargetRes = JsonSerializableRootCollector.Collect(unresolvedComp, [missingTargetBase]);
        await Assert.That(missingTargetRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert.That(missingTargetRes.Contexts[0].Roots).IsEmpty();

        const string DUP_DERIVED_ATTR = """
            using System;

            namespace System.Text.Json.Serialization
            {
                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true)]
                public sealed class JsonDerivedTypeAttribute : Attribute
                {
                    public JsonDerivedTypeAttribute(Type derivedType)
                    {
                        _ = derivedType;
                    }
                }
            }
            """;

        using var dupAttrStream = new MemoryStream();
        var dupAttrComp = CSharpCompilation.Create(
            "DupStjDerivedType",
            [CSharpSyntaxTree.ParseText(DUP_DERIVED_ATTR, parseOptions, path: "DupDerived.cs")],
            references: baseRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(dupAttrComp.Emit(dupAttrStream).Success).IsTrue();

        const string AMBIGUOUS_DERIVED = """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

            namespace Tests
            {
                [JsonDerivedType(typeof(AmbiguousUploadDerived))]
                [DataContract]
                public class AmbiguousBaseDto
                {
                    [DataMember]
                    public string Title { get; set; } = "";
                }

                public sealed class AmbiguousUploadDerived : AmbiguousBaseDto
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }
            }
            """;

        var ambComp = CompilationHelper
            .Create(FORM_FILE_STUB, AMBIGUOUS_DERIVED)
            .AddReferences(MetadataReference.CreateFromImage(dupAttrStream.ToArray()));
        var ambBase = ambComp.GetTypeByMetadataName("Tests.AmbiguousBaseDto")!;
        var ambAttr = ambBase
            .GetAttributes()
            .First(a => a.AttributeClass is IErrorTypeSymbol { CandidateReason: CandidateReason.Ambiguous });
        await Assert.That(ambAttr.ConstructorArguments.Length).IsEqualTo(0);

        var ambRes = JsonSerializableRootCollector.Collect(ambComp, [ambBase]);
        await Assert.That(ambRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert.That(ambRes.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Open_generic_JsonDerivedType_and_inferred_closed_polymorphism_refuse_poisoned_derived_types()
    {
        const string SOURCE = """
            using System;
            using System.IO;
            using System.Runtime.CompilerServices;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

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
                [JsonDerivedType(typeof(Upload<>))]
                [DataContract]
                public class GenericBase<T>
                {
                    [DataMember]
                    public T? Value { get; set; }
                }

                public sealed class Upload<T> : GenericBase<T>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class TypeLevelInferredBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                public sealed class TypeLevelInferredUpload : TypeLevelInferredBase
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class TypeLevelInferredHolder
                {
                    [DataMember]
                    public TypeLevelInferredBase? Item { get; set; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var genericBaseDef = compilation.GetTypeByMetadataName("Tests.GenericBase`1")!;
        var genericBaseOfString = genericBaseDef.Construct(compilation.GetSpecialType(SpecialType.System_String));
        var genericRes = JsonSerializableRootCollector.Collect(compilation, [genericBaseOfString]);
        await Assert.That(genericRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert.That(genericRes.Contexts[0].Roots).IsEmpty();

        var typeLevelHolder = compilation.GetTypeByMetadataName("Tests.TypeLevelInferredHolder")!;
        var typeLevelRes = JsonSerializableRootCollector.Collect(compilation, [typeLevelHolder]);
        await Assert.That(typeLevelRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert
            .That(typeLevelRes.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
            .Contains("non-JSON framework type");
        await Assert.That(typeLevelRes.Contexts[0].Roots).IsEmpty();

        const string CONTEXT_LEVEL_SOURCE = """
            using System;
            using System.IO;
            using System.Runtime.CompilerServices;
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
                public closed class ContextClosedBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                public sealed class ContextClosedUpload : ContextClosedBase
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class ContextClosedHolder
                {
                    [DataMember]
                    public ContextClosedBase? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                [JsonSourceGenerationOptions(InferClosedTypePolymorphism = true)]
                public partial class InferredJsonContext : JsonSerializerContext;
            }
            """;

        var ctxComp = CompilationHelper.Create(CONTEXT_LEVEL_SOURCE);
        var ctxHolder = ctxComp.GetTypeByMetadataName("Tests.ContextClosedHolder")!;
        var ctxRes = JsonSerializableRootCollector.Collect(ctxComp, [ctxHolder]);
        await Assert.That(ctxRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert
            .That(ctxRes.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
            .Contains("non-JSON framework type");
        await Assert.That(ctxRes.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Safety_walk_mirrors_stj_ctors_ignored_overrides_memory_and_union_cases()
    {
        const string SOURCE = """
            using System;
            using System.IO;
            using System.Runtime.CompilerServices;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

            namespace Microsoft.AspNetCore.Http
            {
                public interface IFormFile
                {
                    string FileName { get; }
                    Stream OpenReadStream();
                }
            }

            namespace System.Runtime.CompilerServices
            {
                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
                public sealed class UnionAttribute : Attribute
                {
                }
            }

            namespace Tests
            {
                public class BaseWithStreamCtor
                {
                    public BaseWithStreamCtor(Stream stream)
                    {
                        _ = stream;
                    }

                    public string Title { get; set; } = "";
                }

                [DataContract]
                public sealed class DerivedParameterlessDto : BaseWithStreamCtor
                {
                    public DerivedParameterlessDto()
                        : base(Stream.Null)
                    {
                    }
                }

                [DataContract]
                public readonly struct UnannotatedStructWithStreamCtor
                {
                    public UnannotatedStructWithStreamCtor(Stream stream)
                    {
                        _ = stream;
                    }

                    [DataMember]
                    public string Name => "ok";
                }

                [DataContract]
                public sealed class TwoPublicParameterizedCtorsDto
                {
                    public TwoPublicParameterizedCtorsDto(Stream stream)
                    {
                        _ = stream;
                    }

                    public TwoPublicParameterizedCtorsDto(string name)
                    {
                        Name = name;
                    }

                    [DataMember]
                    public string Name { get; set; } = "";
                }

                public class BaseWithVirtualStream
                {
                    public virtual Stream? File { get; set; }
                }

                [DataContract]
                public sealed class DerivedIgnoringVirtualStream : BaseWithVirtualStream
                {
                    [JsonIgnore]
                    public override Stream? File { get; set; }

                    [DataMember]
                    public string Title { get; set; } = "";
                }

                [DataContract]
                public sealed class MemoryUploadDto
                {
                    [DataMember]
                    public Memory<Microsoft.AspNetCore.Http.IFormFile> Files { get; set; }
                }

                [DataContract]
                public sealed class ReadOnlyMemoryStreamDto
                {
                    [DataMember]
                    public ReadOnlyMemory<Stream> Streams { get; set; }
                }

                [Union]
                public sealed class UploadUnion
                {
                    public UploadUnion(Microsoft.AspNetCore.Http.IFormFile file)
                    {
                        _ = file;
                    }

                    public UploadUnion(string text)
                    {
                        _ = text;
                    }
                }

                [DataContract]
                public sealed class AnnotatedBadCtorDto
                {
                    public AnnotatedBadCtorDto() { }

                    [JsonConstructor]
                    public AnnotatedBadCtorDto(Microsoft.AspNetCore.Http.IFormFile file)
                    {
                        _ = file;
                    }

                    [DataMember]
                    public string Title { get; set; } = "";
                }

                [DataContract]
                public sealed class AnnotatedSafeCtorDto
                {
                    public AnnotatedSafeCtorDto(Microsoft.AspNetCore.Http.IFormFile file)
                    {
                        _ = file;
                    }

                    [JsonConstructor]
                    public AnnotatedSafeCtorDto(string title)
                    {
                        Title = title;
                    }

                    [DataMember]
                    public string Title { get; set; } = "";
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);

        string[] acceptedNames =
        [
            "Tests.DerivedParameterlessDto",
            "Tests.UnannotatedStructWithStreamCtor",
            "Tests.TwoPublicParameterizedCtorsDto",
            "Tests.DerivedIgnoringVirtualStream",
            "Tests.AnnotatedSafeCtorDto",
        ];

        foreach (var name in acceptedNames)
        {
            var type = compilation.GetTypeByMetadataName(name)!;
            var res = JsonSerializableRootCollector.Collect(compilation, [type]);
            await Assert.That(res.Diagnostics).IsEmpty();
            await Assert.That(res.Contexts[0].RootTypeDisplayNames).Contains($"global::{name}");
        }

        string[] refusedNames =
        [
            "Tests.MemoryUploadDto",
            "Tests.ReadOnlyMemoryStreamDto",
            "Tests.UploadUnion",
            "Tests.AnnotatedBadCtorDto",
        ];

        foreach (var name in refusedNames)
        {
            var type = compilation.GetTypeByMetadataName(name)!;
            var res = JsonSerializableRootCollector.Collect(compilation, [type]);
            await Assert.That(res.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
            await Assert.That(res.Contexts[0].Roots).IsEmpty();
        }
    }

    [Test]
    public async Task Main_walk_skips_dynamic_indexer_without_DataMember_and_collection_extra_dynamic_property()
    {
        var dynamicAttrRef = MetadataReference.CreateFromFile(
            typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location
        );

        const string SOURCE = """
            using System;
            using System.Collections.Generic;
            using System.Runtime.Serialization;

            namespace Tests
            {
                [DataContract]
                public sealed class PlainIndexerDto
                {
                    public string Name { get; set; } = "";

                    public dynamic this[string key] => throw new NotSupportedException();
                }

                public sealed class DynamicTagList : List<string>
                {
                    public dynamic Tag { get; } = "";
                }

                [DataContract]
                public sealed class DynamicTagListHolder
                {
                    public DynamicTagList Items { get; set; } = [];
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE).AddReferences(dynamicAttrRef);
        var plainIndexer = compilation.GetTypeByMetadataName("Tests.PlainIndexerDto")!;
        var tagListHolder = compilation.GetTypeByMetadataName("Tests.DynamicTagListHolder")!;

        var indexerRes = JsonSerializableRootCollector.Collect(compilation, [plainIndexer]);
        await Assert.That(indexerRes.Diagnostics).IsEmpty();
        await Assert.That(indexerRes.Contexts[0].RootTypeDisplayNames).Contains("global::Tests.PlainIndexerDto");

        var listRes = JsonSerializableRootCollector.Collect(compilation, [tagListHolder]);
        await Assert.That(listRes.Diagnostics).IsEmpty();
        await Assert.That(listRes.Contexts[0].RootTypeDisplayNames).Contains("global::Tests.DynamicTagListHolder");
        await Assert.That(listRes.Contexts[0].RootTypeDisplayNames).Contains("global::Tests.DynamicTagList");
    }

    [Test]
    public async Task Tuple_members_format_as_ValueTuple_and_refuse_non_json_elements()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;

            namespace Microsoft.AspNetCore.Http
            {
                public interface IFormFile
                {
                    string FileName { get; }
                }
            }

            namespace Tests
            {
                [DataContract]
                public sealed class TupleHolder
                {
                    [DataMember]
                    public (int X, int Y) Good { get; init; }

                    [DataMember]
                    public (Microsoft.AspNetCore.Http.IFormFile File, int Id) Bad { get; init; }
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var holder = compilation.GetTypeByMetadataName("Tests.TupleHolder")!;
        var goodType = holder.GetMembers("Good").OfType<IPropertySymbol>().Single().Type;
        var badType = holder.GetMembers("Bad").OfType<IPropertySymbol>().Single().Type;

        var goodResult = JsonSerializableRootCollector.Collect(compilation, [goodType]);
        await Assert.That(goodResult.Diagnostics).IsEmpty();
        await Assert.That(goodResult.Contexts[0].RootTypeDisplayNames).Contains("global::System.ValueTuple<int, int>");

        var badResult = JsonSerializableRootCollector.Collect(compilation, [badType]);
        await Assert
            .That(badResult.Diagnostics.Any(d => d.Id == "OSJ0010" && d.Severity == DiscoveryDiagnosticSeverity.Error))
            .IsTrue();
        await Assert.That(badResult.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Inherited_interface_members_and_union_members_and_covariant_ignored_override_are_refused()
    {
        const string SOURCE = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.IO;
            using System.Runtime.CompilerServices;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

            namespace Microsoft.AspNetCore.Http
            {
                public interface IFormFile
                {
                    string FileName { get; }
                    Stream OpenReadStream();
                }
            }

            namespace System.Runtime.CompilerServices
            {
                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
                public sealed class UnionAttribute : Attribute
                {
                }
            }

            namespace Tests
            {
                public interface IHasFile
                {
                    Microsoft.AspNetCore.Http.IFormFile File { get; }
                }

                public interface IUpload : IHasFile
                {
                }

                [DataContract]
                public sealed class InterfaceHolder
                {
                    [DataMember]
                    public IUpload Payload { get; set; } = default!;
                }

                [Union]
                [DataContract]
                public sealed class UnionWithMember
                {
                    public UnionWithMember(string text) => Text = text;

                    public string Text { get; }

                    public Microsoft.AspNetCore.Http.IFormFile? Raw { get; }
                }

                [Union]
                [DataContract]
                public sealed class UnionCollectionWithFileCase : IEnumerable<string>
                {
                    public UnionCollectionWithFileCase(Microsoft.AspNetCore.Http.IFormFile file) => _ = file;

                    public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)Array.Empty<string>()).GetEnumerator();

                    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
                }

                [DataContract]
                public class CovariantBase
                {
                    public virtual Stream File => Stream.Null;
                }

                [DataContract]
                public sealed class CovariantDerived : CovariantBase
                {
                    [JsonIgnore]
                    public override FileStream File => throw new NotSupportedException();
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);

        string[] poisonedTypes =
        [
            "Tests.InterfaceHolder",
            "Tests.UnionWithMember",
            "Tests.UnionCollectionWithFileCase",
            "Tests.CovariantDerived",
        ];
        foreach (var typeName in poisonedTypes)
        {
            var type = compilation.GetTypeByMetadataName(typeName)!;
            var result = JsonSerializableRootCollector.Collect(compilation, [type]);
            await Assert.That(result.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem().Because(typeName);
            await Assert.That(result.Contexts[0].Roots).IsEmpty().Because(typeName);
        }
    }

    [Test]
    public async Task Referenced_closed_type_and_ambiguous_const_flag_and_inferred_rules_match_stj()
    {
        const string REF_SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;

            namespace Microsoft.AspNetCore.Http
            {
                public interface IFormFile
                {
                    string FileName { get; }
                    Stream OpenReadStream();
                }
            }

            namespace RefContracts
            {
                [DataContract]
                public closed class RefClosedBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                public sealed class RefClosedUpload : RefClosedBase
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }
            }
            """;

        var refComp = CompilationHelper.Create(REF_SOURCE).WithAssemblyName("RefClosedContracts");
        using var refStream = new MemoryStream();
        await Assert.That(refComp.Emit(refStream).Success).IsTrue();

        const string CONSUMER_SOURCE = """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [DataContract]
                public sealed class RefClosedHolder
                {
                    [DataMember]
                    public RefContracts.RefClosedBase? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                [JsonSourceGenerationOptions(InferClosedTypePolymorphism = true)]
                public partial class RefContext : JsonSerializerContext;
            }
            """;

        var consumerComp = CompilationHelper
            .Create(CONSUMER_SOURCE)
            .AddReferences(MetadataReference.CreateFromImage(refStream.ToArray()));
        var refHolder = consumerComp.GetTypeByMetadataName("Tests.RefClosedHolder")!;
        var refResult = JsonSerializableRootCollector.Collect(consumerComp, [refHolder]);
        await Assert.That(refResult.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert
            .That(refResult.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
            .Contains("non-JSON framework type");
        await Assert.That(refResult.Contexts[0].Roots).IsEmpty();

        const string DUP_ATTR_SOURCE = """
            using System;

            namespace System.Text.Json.Serialization
            {
                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, Inherited = false)]
                public sealed class JsonPolymorphicAttribute : Attribute
                {
                    public bool InferClosedTypePolymorphism { get; set; }
                }
            }
            """;

        var dupAttrComp = CompilationHelper.Create(DUP_ATTR_SOURCE).WithAssemblyName("DupPolyAttr");
        using var dupAttrStream = new MemoryStream();
        await Assert.That(dupAttrComp.Emit(dupAttrStream).Success).IsTrue();
        var dupAttrRef = MetadataReference.CreateFromImage(dupAttrStream.ToArray());

        const string RULES_SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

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
                public static class Flags
                {
                    public const bool Infer = true;
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = Flags.Infer)]
                [DataContract]
                public closed class AmbigConstClosedBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                public sealed class AmbigConstClosedUpload : AmbigConstClosedBase
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class AmbigConstClosedHolder
                {
                    [DataMember]
                    public AmbigConstClosedBase? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = MissingFlags.Unknown)]
                [DataContract]
                public closed class AmbigUnresolvableClosedBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                public sealed class AmbigUnresolvableClosedUpload : AmbigUnresolvableClosedBase
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class AmbigUnresolvableClosedHolder
                {
                    [DataMember]
                    public AmbigUnresolvableClosedBase? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public class NonClosedBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                public sealed class NonClosedUpload : NonClosedBase
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class NonClosedHolder
                {
                    [DataMember]
                    public NonClosedBase? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class OpenMidBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                public class MidOpen : OpenMidBase
                {
                }

                public sealed class LeafUnderOpen : MidOpen
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class OpenMidHolder
                {
                    [DataMember]
                    public OpenMidBase? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class ClosedMidBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                public closed class MidClosed : ClosedMidBase
                {
                }

                public sealed class LeafUnderClosed : MidClosed
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class ClosedMidHolder
                {
                    [DataMember]
                    public ClosedMidBase? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class PublicClosedBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                internal sealed class InternalDerivedUpload : PublicClosedBase
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class PublicClosedHolder
                {
                    [DataMember]
                    public PublicClosedBase? Item { get; set; }
                }
            }
            """;

        var rulesComp = CompilationHelper.Create(RULES_SOURCE).AddReferences(dupAttrRef);

        string[] refusedHolders =
        [
            "Tests.AmbigConstClosedHolder",
            "Tests.AmbigUnresolvableClosedHolder",
            "Tests.ClosedMidHolder",
        ];
        foreach (var refusedName in refusedHolders)
        {
            var refusedType = rulesComp.GetTypeByMetadataName(refusedName)!;
            var refusedRes = JsonSerializableRootCollector.Collect(rulesComp, [refusedType]);
            await Assert
                .That(refusedRes.Diagnostics.Where(d => d.Id == "OSJ0010"))
                .HasSingleItem()
                .Because(refusedName);
            await Assert
                .That(refusedRes.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
                .Contains("non-JSON framework type")
                .Because(refusedName);
            await Assert.That(refusedRes.Contexts[0].Roots).IsEmpty().Because(refusedName);
        }

        string[] safeHolders = ["Tests.NonClosedHolder", "Tests.OpenMidHolder", "Tests.PublicClosedHolder"];
        foreach (var safeName in safeHolders)
        {
            var safeType = rulesComp.GetTypeByMetadataName(safeName)!;
            var safeRes = JsonSerializableRootCollector.Collect(rulesComp, [safeType]);
            await Assert.That(safeRes.Diagnostics).IsEmpty().Because(safeName);
            await Assert.That(safeRes.Contexts[0].Roots).IsNotEmpty().Because(safeName);
        }

        const string AMBIG_DISABLE_SOURCE = """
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
                public static class Flags
                {
                    public const bool Disable = false;
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = Flags.Disable)]
                [DataContract]
                public closed class AmbigDisabledBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                public sealed class AmbigDisabledUpload : AmbigDisabledBase
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class AmbigDisabledHolder
                {
                    [DataMember]
                    public AmbigDisabledBase? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                [JsonSourceGenerationOptions(InferClosedTypePolymorphism = true)]
                public partial class AmbigDisabledContext : JsonSerializerContext;
            }
            """;

        var disableComp = CompilationHelper.Create(AMBIG_DISABLE_SOURCE).AddReferences(dupAttrRef);
        var disableHolder = disableComp.GetTypeByMetadataName("Tests.AmbigDisabledHolder")!;
        var disableRes = JsonSerializableRootCollector.Collect(disableComp, [disableHolder]);
        await Assert.That(disableRes.Diagnostics).IsEmpty();
        await Assert.That(disableRes.Contexts[0].Roots).IsNotEmpty();
    }

    [Test]
    public async Task Nested_open_generic_derived_types_and_ambiguous_args_close_correctly()
    {
        const string NESTED_SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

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
                [JsonDerivedType(typeof(OuterSafe<>.Derived))]
                [DataContract]
                public class SafeBase<T>
                {
                    [DataMember]
                    public T? Value { get; set; }
                }

                public sealed class OuterSafe<T>
                {
                    public sealed class Derived : SafeBase<T>
                    {
                        public T? Extra { get; set; }
                    }
                }

                [JsonDerivedType(typeof(OuterPoison<>.Derived))]
                [DataContract]
                public class PoisonBase<T>
                {
                    [DataMember]
                    public T? Value { get; set; }
                }

                public sealed class OuterPoison<T>
                {
                    public sealed class Derived : PoisonBase<T>
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }
                }
            }
            """;

        var nestedComp = CompilationHelper.Create(NESTED_SOURCE);
        var stringType = nestedComp.GetSpecialType(SpecialType.System_String);
        var safeBase = nestedComp.GetTypeByMetadataName("Tests.SafeBase`1")!.Construct(stringType);
        var safeRes = JsonSerializableRootCollector.Collect(nestedComp, [safeBase]);
        await Assert.That(safeRes.Diagnostics).IsEmpty();
        await Assert.That(safeRes.Contexts[0].RootTypeDisplayNames).Contains("global::Tests.SafeBase<string>");

        var poisonBase = nestedComp.GetTypeByMetadataName("Tests.PoisonBase`1")!.Construct(stringType);
        var poisonRes = JsonSerializableRootCollector.Collect(nestedComp, [poisonBase]);
        await Assert.That(poisonRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert.That(poisonRes.Contexts[0].Roots).IsEmpty();

        const string DUP_GUID_SOURCE = """
            namespace System
            {
                public struct Guid
                {
                }
            }
            """;

        var dupGuidComp = CompilationHelper.Create(DUP_GUID_SOURCE).WithAssemblyName("DupGuid");
        using var dupGuidStream = new MemoryStream();
        await Assert.That(dupGuidComp.Emit(dupGuidStream).Success).IsTrue();

        const string ATTR_SOURCE = """
            using System;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [JsonDerivedType(typeof(SafeDerived<>))]
                public class AmbigBase<T>
                {
                    [DataMember]
                    public T? Value { get; set; }
                }

                public sealed class SafeDerived<T> : AmbigBase<T>
                {
                }

                [DataContract]
                public sealed class AmbigHolder
                {
                    [DataMember]
                    public AmbigBase<Guid> Payload { get; set; } = default!;
                }

                [OpenJsonSerializerContext]
                public partial class AmbigJsonContext : JsonSerializerContext;
            }
            """;

        var attrComp = CompilationHelper
            .Create(ATTR_SOURCE)
            .AddReferences(MetadataReference.CreateFromImage(dupGuidStream.ToArray()));
        var attrRes = JsonSerializableRootCollector.Collect(attrComp);
        await Assert.That(attrRes.Diagnostics).IsEmpty();
        await Assert.That(attrRes.Contexts[0].RootTypeDisplayNames).Contains("global::Tests.AmbigHolder");
        await Assert
            .That(attrRes.Contexts[0].RootTypeDisplayNames)
            .Contains("global::Tests.AmbigBase<global::System.Guid>");
    }

    [Test]
    public async Task ValueTuple_arity_zero_explicit_tuple_errors_and_long_tuple_names_match_stj()
    {
        var baseComp = CompilationHelper.Create(
            """
            using System;
            using System.Collections.Generic;
            using System.Runtime.Serialization;

            namespace Tests
            {
                [DataContract]
                public sealed class TupleHolder
                {
                    [DataMember]
                    public ValueTuple Empty { get; init; }

                    [DataMember]
                    public (int A, int B, int C, int D, int E, int F, int G, string H) Eight { get; init; }

                    [DataMember]
                    public (
                        int A,
                        int B,
                        int C,
                        int D,
                        int E,
                        int F,
                        int G,
                        int H,
                        int I,
                        int J,
                        int K,
                        int L,
                        int M,
                        int N,
                        string O
                    ) Fifteen { get; init; }
                }

                [DataContract]
                public sealed class ValueTupleInt32Int32Int32Int32Int32Int32Int32ValueTupleString
                {
                    [DataMember]
                    public int V { get; init; }
                }

                [DataContract]
                public sealed class ValueTupleInt32Int32Int32Int32Int32Int32Int32ValueTupleInt32Int32Int32Int32Int32Int32Int32ValueTupleString
                {
                    [DataMember]
                    public int V { get; init; }
                }
            }
            """
        );

        var holder = baseComp.GetTypeByMetadataName("Tests.TupleHolder")!;
        var emptyType = holder.GetMembers("Empty").OfType<IPropertySymbol>().Single().Type;
        var eightType = holder.GetMembers("Eight").OfType<IPropertySymbol>().Single().Type;
        var fifteenType = holder.GetMembers("Fifteen").OfType<IPropertySymbol>().Single().Type;
        var peer8 = baseComp.GetTypeByMetadataName(
            "Tests.ValueTupleInt32Int32Int32Int32Int32Int32Int32ValueTupleString"
        )!;
        var peer15 = baseComp.GetTypeByMetadataName(
            "Tests.ValueTupleInt32Int32Int32Int32Int32Int32Int32ValueTupleInt32Int32Int32Int32Int32Int32Int32ValueTupleString"
        )!;

        var emptyRes = JsonSerializableRootCollector.Collect(baseComp, [emptyType]);
        await Assert.That(emptyRes.Diagnostics).IsEmpty();
        await Assert.That(emptyRes.Contexts[0].RootTypeDisplayNames).Contains("global::System.ValueTuple");

        var longRes = JsonSerializableRootCollector.Collect(baseComp, [eightType, peer8, fifteenType, peer15]);
        await Assert.That(longRes.Diagnostics).IsEmpty();
        var roots = longRes.Contexts[0].Roots;

        const string EIGHT_DISPLAY =
            "global::System.ValueTuple<int, int, int, int, int, int, int, global::System.ValueTuple<string>>";
        const string FIFTEEN_DISPLAY =
            "global::System.ValueTuple<int, int, int, int, int, int, int, global::System.ValueTuple<int, int, int, int, int, int, int, global::System.ValueTuple<string>>>";

        var r8 = roots.Single(r => r.TypeDisplayName == EIGHT_DISPLAY);
        var r8Peer = roots.Single(r =>
            r.TypeDisplayName == "global::Tests.ValueTupleInt32Int32Int32Int32Int32Int32Int32ValueTupleString"
        );
        await Assert.That(r8.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r8Peer.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r8.TypeInfoPropertyName).IsNotEqualTo(r8Peer.TypeInfoPropertyName);

        var r15 = roots.Single(r => r.TypeDisplayName == FIFTEEN_DISPLAY);
        var r15Peer = roots.Single(r =>
            r.TypeDisplayName
            == "global::Tests.ValueTupleInt32Int32Int32Int32Int32Int32Int32ValueTupleInt32Int32Int32Int32Int32Int32Int32ValueTupleString"
        );
        await Assert.That(r15.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r15Peer.TypeInfoPropertyName).IsNotNull();
        await Assert.That(r15.TypeInfoPropertyName).IsNotEqualTo(r15Peer.TypeInfoPropertyName);

        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        const string NO_TUPLE_CORE_SOURCE = """
            namespace System
            {
                public class Object
                {
                }

                public abstract class ValueType : Object
                {
                }

                public struct Void
                {
                }

                public struct Int32
                {
                }

                public struct Boolean
                {
                }

                public class String : Object
                {
                }

                public abstract class Array : Object
                {
                }

                public abstract class Attribute : Object
                {
                }
            }

            namespace System.Collections
            {
                public interface IEnumerable
                {
                }
            }

            namespace System.Collections.Generic
            {
                public interface IEnumerable<out T> : IEnumerable
                {
                }

                public class List<T> : IEnumerable<T>
                {
                }
            }

            namespace System.Runtime.Serialization
            {
                public sealed class DataContractAttribute : System.Attribute
                {
                }
            }
            """;

        var noTupleCoreLib = CSharpCompilation.Create(
            "NoTupleCoreLib",
            [CSharpSyntaxTree.ParseText(NO_TUPLE_CORE_SOURCE, parseOptions)],
            references: [],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        var errTupleComp = CSharpCompilation.Create(
            "ErrorTupleConsumer",
            [
                CSharpSyntaxTree.ParseText(
                    """
                    using System.Collections.Generic;
                    using System.Runtime.Serialization;

                    namespace Tests
                    {
                        [DataContract]
                        public sealed class ErrorTupleHolder
                        {
                            public (int X, int Y) Pair => default;

                            public List<(int X, int Y)> PairList => default;

                            public (int X, int Y)[] PairArray => default;
                        }
                    }
                    """,
                    parseOptions
                ),
            ],
            references: [noTupleCoreLib.ToMetadataReference()],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        var errHolder = errTupleComp.GetTypeByMetadataName("Tests.ErrorTupleHolder")!;
        var pairType = errHolder.GetMembers("Pair").OfType<IPropertySymbol>().Single().Type;
        var pairListType = errHolder.GetMembers("PairList").OfType<IPropertySymbol>().Single().Type;
        var pairArrayType = errHolder.GetMembers("PairArray").OfType<IPropertySymbol>().Single().Type;
        await Assert.That(pairType is IErrorTypeSymbol { IsTupleType: true }).IsTrue();

        var errRes = JsonSerializableRootCollector.Collect(errTupleComp, [pairType, pairListType, pairArrayType]);
        await Assert.That(errRes.Diagnostics).IsEmpty();
        var errNames = errRes.Contexts[0].RootTypeDisplayNames;
        await Assert.That(errNames).Contains("global::System.ValueTuple<int, int>");
        await Assert
            .That(errNames)
            .Contains("global::System.Collections.Generic.List<global::System.ValueTuple<int, int>>");
        await Assert.That(errNames).Contains("global::System.ValueTuple<int, int>[]");
    }

    [Test]
    public async Task Closed_type_visibility_instantiations_intermediates_and_abstract_rules_match_stj()
    {
        const string SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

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
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class NestedPubBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                internal static class NestedPubContainer
                {
                    public sealed class Upload : NestedPubBase
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }
                }

                [DataContract]
                public sealed class NestedPubHolder
                {
                    [DataMember]
                    public NestedPubBase? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class MidFilterBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                internal closed class MidFilterInternal : MidFilterBase
                {
                }

                internal static class MidFilterContainer
                {
                    public sealed class Upload : MidFilterInternal
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }
                }

                [DataContract]
                public sealed class MidFilterHolder
                {
                    [DataMember]
                    public MidFilterBase? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class GenClosedBase<T>
                {
                    [DataMember]
                    public T? Value { get; set; }
                }

                public sealed class WrongInstUpload : GenClosedBase<int>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class WrongInstHolder
                {
                    [DataMember]
                    public GenClosedBase<string>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class GenClosedBase2<T>
                {
                    [DataMember]
                    public T? Value { get; set; }
                }

                public closed class WrongInstMid : GenClosedBase2<int>
                {
                }

                public sealed class WrongInstMidLeaf : WrongInstMid
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class WrongInstMidHolder
                {
                    [DataMember]
                    public GenClosedBase2<string>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class MidVirtBase
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                public closed class MidVirtMid : MidVirtBase
                {
                    public virtual Microsoft.AspNetCore.Http.IFormFile? File => null;
                }

                public sealed class MidVirtLeaf : MidVirtMid
                {
                    [JsonIgnore]
                    public override Microsoft.AspNetCore.Http.IFormFile? File => null;
                }

                [DataContract]
                public sealed class MidVirtHolder
                {
                    [DataMember]
                    public MidVirtBase? Item { get; set; }
                }

                public class VisibilityHost
                {
                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    protected closed class ProtRefusedBase
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    protected sealed class ProtRefusedDerived : ProtRefusedBase
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }

                    [DataContract]
                    public sealed class ProtRefusedHolder
                    {
                        [JsonInclude]
                        private ProtRefusedBase? Item { get; set; }
                    }

                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    protected closed class ProtAcceptedBase
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    private protected sealed class ProtAcceptedDerived : ProtAcceptedBase
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }

                    [DataContract]
                    public sealed class ProtAcceptedHolder
                    {
                        [JsonInclude]
                        private ProtAcceptedBase? Item { get; set; }
                    }

                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    protected internal closed class ProtIntRefusedBase
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    protected internal sealed class ProtIntRefusedDerived : ProtIntRefusedBase
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }

                    [DataContract]
                    public sealed class ProtIntRefusedHolder
                    {
                        [JsonInclude]
                        private ProtIntRefusedBase? Item { get; set; }
                    }

                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    protected internal closed class ProtIntProtAcceptedBase
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    protected sealed class ProtIntProtAcceptedDerived : ProtIntProtAcceptedBase
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }

                    [DataContract]
                    public sealed class ProtIntProtAcceptedHolder
                    {
                        [JsonInclude]
                        private ProtIntProtAcceptedBase? Item { get; set; }
                    }

                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    protected internal closed class ProtIntIntAcceptedBase
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    internal sealed class ProtIntIntAcceptedDerived : ProtIntIntAcceptedBase
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }

                    [DataContract]
                    public sealed class ProtIntIntAcceptedHolder
                    {
                        [JsonInclude]
                        private ProtIntIntAcceptedBase? Item { get; set; }
                    }

                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    private protected closed class PrivProtRefusedSameBase
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    private protected sealed class PrivProtRefusedSameDerived : PrivProtRefusedSameBase
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }

                    [DataContract]
                    public sealed class PrivProtRefusedSameHolder
                    {
                        [JsonInclude]
                        private PrivProtRefusedSameBase? Item { get; set; }
                    }

                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    private protected closed class PrivProtRefusedIntBase
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    private protected class PrivProtIntContainer
                    {
                        internal sealed class PrivProtRefusedIntDerived : PrivProtRefusedIntBase
                        {
                            public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                        }
                    }

                    [DataContract]
                    public sealed class PrivProtRefusedIntHolder
                    {
                        [JsonInclude]
                        private PrivProtRefusedIntBase? Item { get; set; }
                    }

                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    private protected closed class PrivProtAcceptedBase
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    private sealed class PrivProtAcceptedDerived : PrivProtAcceptedBase
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }

                    [DataContract]
                    public sealed class PrivProtAcceptedHolder
                    {
                        [JsonInclude]
                        private PrivProtAcceptedBase? Item { get; set; }
                    }

                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    private closed class PrivRefusedBase
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    private sealed class PrivRefusedDerived : PrivRefusedBase
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }

                    [DataContract]
                    public sealed class PrivRefusedHolder
                    {
                        [JsonInclude]
                        private PrivRefusedBase? Item { get; set; }
                    }

                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    private closed class PrivBaseForProtInt
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    private class PrivContainerForProtInt
                    {
                        protected internal sealed class ProtIntDerivedFromPriv : PrivBaseForProtInt
                        {
                            public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                        }
                    }

                    [DataContract]
                    public sealed class ProtIntFromPrivHolder
                    {
                        [JsonInclude]
                        private PrivBaseForProtInt? Item { get; set; }
                    }

                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    internal closed class IntBaseForProtInt
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    internal class IntContainerForProtInt
                    {
                        protected internal sealed class ProtIntDerivedFromInt : IntBaseForProtInt
                        {
                            public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                        }
                    }

                    [DataContract]
                    public sealed class ProtIntFromIntHolder
                    {
                        [JsonInclude]
                        private IntBaseForProtInt? Item { get; set; }
                    }

                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    private protected closed class PrivProtBaseForProtInt
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    private protected class PrivProtContainerForProtInt
                    {
                        protected internal sealed class ProtIntDerivedFromPrivProt : PrivProtBaseForProtInt
                        {
                            public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                        }
                    }

                    [DataContract]
                    public sealed class ProtIntFromPrivProtHolder
                    {
                        [JsonInclude]
                        private PrivProtBaseForProtInt? Item { get; set; }
                    }
                }
            }
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        string[] refusedHolders =
        [
            "Tests.NestedPubHolder",
            "Tests.MidFilterHolder",
            "Tests.WrongInstHolder",
            "Tests.WrongInstMidHolder",
            "Tests.VisibilityHost+ProtRefusedHolder",
            "Tests.VisibilityHost+ProtIntRefusedHolder",
            "Tests.VisibilityHost+PrivProtRefusedSameHolder",
            "Tests.VisibilityHost+PrivProtRefusedIntHolder",
            "Tests.VisibilityHost+PrivRefusedHolder",
            "Tests.VisibilityHost+ProtIntFromPrivHolder",
            "Tests.VisibilityHost+ProtIntFromIntHolder",
            "Tests.VisibilityHost+ProtIntFromPrivProtHolder",
        ];
        foreach (var refusedName in refusedHolders)
        {
            var refusedType = compilation.GetTypeByMetadataName(refusedName)!;
            var refusedRes = JsonSerializableRootCollector.Collect(compilation, [refusedType]);
            await Assert
                .That(refusedRes.Diagnostics.Where(d => d.Id == "OSJ0010"))
                .HasSingleItem()
                .Because(refusedName);
            await Assert
                .That(refusedRes.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
                .Contains("non-JSON framework type")
                .Because(refusedName);
            await Assert.That(refusedRes.Contexts[0].Roots).IsEmpty().Because(refusedName);
        }

        string[] safeHolders =
        [
            "Tests.MidVirtHolder",
            "Tests.VisibilityHost+ProtAcceptedHolder",
            "Tests.VisibilityHost+ProtIntProtAcceptedHolder",
            "Tests.VisibilityHost+ProtIntIntAcceptedHolder",
            "Tests.VisibilityHost+PrivProtAcceptedHolder",
        ];
        foreach (var safeName in safeHolders)
        {
            var safeType = compilation.GetTypeByMetadataName(safeName)!;
            var safeRes = JsonSerializableRootCollector.Collect(compilation, [safeType]);
            await Assert.That(safeRes.Diagnostics).IsEmpty().Because(safeName);
            await Assert.That(safeRes.Contexts[0].Roots).IsNotEmpty().Because(safeName);
        }

        const string PROT_INT_FROM_PROT_SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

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
                public class ProtIntProtHost
                {
                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    protected closed class ProtBaseForProtInt
                    {
                        [DataMember]
                        public string Name { get; set; } = "";
                    }

                    protected internal sealed class ProtIntDerivedFromProt : ProtBaseForProtInt
                    {
                        public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                    }

                    [DataContract]
                    public sealed class ProtIntFromProtHolder
                    {
                        [JsonInclude]
                        private ProtBaseForProtInt? Item { get; set; }
                    }
                }
            }
            """;

        var protIntFromProtComp = CompilationHelper.Create(PROT_INT_FROM_PROT_SOURCE);
        await Assert.That(protIntFromProtComp.GetDiagnostics().Any(d => d.Id == "CS0060")).IsTrue();
        var protIntFromProtHolder = protIntFromProtComp.GetTypeByMetadataName(
            "Tests.ProtIntProtHost+ProtIntFromProtHolder"
        )!;
        var protIntFromProtRes = JsonSerializableRootCollector.Collect(protIntFromProtComp, [protIntFromProtHolder]);
        await Assert.That(protIntFromProtRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert
            .That(protIntFromProtRes.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
            .Contains("non-JSON framework type");
        await Assert.That(protIntFromProtRes.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Generic_derived_unification_handles_tuple_names_pointers_and_multi_interface_matches()
    {
        const string SOURCE = """
            using System.Collections.Generic;
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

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
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class PairBase<T, U>
                {
                    [DataMember]
                    public T? First { get; set; }

                    [DataMember]
                    public U? Second { get; set; }
                }

                public sealed class PairLeaf<T> : PairBase<T, T>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class TupleNameHolder
                {
                    [DataMember]
                    public PairBase<(int a, int b), (int x, int y)>? Item { get; set; }
                }

                [DataContract]
                public sealed class NestedTupleNameHolder
                {
                    [DataMember]
                    public PairBase<List<(int a, int b)>, List<(int x, int y)>>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class SafePairBase<T, U>
                {
                    [DataMember]
                    public T? First { get; set; }

                    [DataMember]
                    public U? Second { get; set; }
                }

                public sealed class SafePairLeaf<T> : SafePairBase<T, T>
                {
                    [DataMember]
                    public string Tag { get; set; } = "";
                }

                [DataContract]
                public sealed class SafeTupleNameHolder
                {
                    [DataMember]
                    public SafePairBase<(int a, int b), (int x, int y)>? Item { get; set; }
                }

                public sealed class Pair<A, B>
                {
                    public A? First { get; set; }
                    public B? Second { get; set; }
                }

                [JsonDerivedType(typeof(Impl<,>), "impl")]
                public interface IBase<T>
                {
                }

                public sealed class Impl<T, U> : IBase<T>, IBase<Pair<T, U>>
                {
                    public T? First { get; set; }
                    public U? Second { get; set; }
                }

                [DataContract]
                public sealed class MultiInterfaceSafeHolder
                {
                    [DataMember]
                    public IBase<Pair<int, string>>? Item { get; set; }
                }

                [JsonDerivedType(typeof(PoisonImpl<,>), "poison")]
                public interface IPoisonBase<T>
                {
                }

                public sealed class PoisonImpl<T, U> : IPoisonBase<T>, IPoisonBase<Pair<T, U>>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class MultiInterfacePoisonHolder
                {
                    [DataMember]
                    public IPoisonBase<Pair<int, string>>? Item { get; set; }
                }
            }
            """;

        var comp = CompilationHelper.Create(SOURCE);
        await Assert.That(comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        string[] refused = ["Tests.TupleNameHolder", "Tests.NestedTupleNameHolder", "Tests.MultiInterfacePoisonHolder"];
        foreach (var refusedName in refused)
        {
            var holder = comp.GetTypeByMetadataName(refusedName)!;
            var res = JsonSerializableRootCollector.Collect(comp, [holder]);
            await Assert.That(res.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem().Because(refusedName);
            await Assert
                .That(res.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
                .Contains("non-JSON framework type")
                .Because(refusedName);
            await Assert.That(res.Contexts[0].Roots).IsEmpty().Because(refusedName);
        }

        string[] safe = ["Tests.SafeTupleNameHolder", "Tests.MultiInterfaceSafeHolder"];
        foreach (var safeName in safe)
        {
            var holder = comp.GetTypeByMetadataName(safeName)!;
            var res = JsonSerializableRootCollector.Collect(comp, [holder]);
            await Assert.That(res.Diagnostics).IsEmpty().Because(safeName);
            await Assert.That(res.Contexts[0].Roots).IsNotEmpty().Because(safeName);
        }

        const string UNSAFE_SOURCE = """
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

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
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class PtrBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed unsafe class PtrLeaf<T> : PtrBase<T*[]>
                    where T : unmanaged
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed unsafe class PtrHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public PtrBase<int*[]>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class SafePtrBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed unsafe class SafePtrLeaf<T> : SafePtrBase<T*[]>
                    where T : unmanaged
                {
                    [DataMember]
                    public string Tag { get; set; } = "";
                }

                [DataContract]
                public sealed unsafe class SafePtrHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public SafePtrBase<int*[]>? Item { get; set; }
                }
            }
            """;

        var baseUnsafe = CompilationHelper.Create(UNSAFE_SOURCE);
        var unsafeComp = baseUnsafe.WithOptions(baseUnsafe.Options.WithAllowUnsafe(true));
        await Assert.That(unsafeComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        var ptrHolder = unsafeComp.GetTypeByMetadataName("Tests.PtrHolder")!;
        var ptrRes = JsonSerializableRootCollector.Collect(unsafeComp, [ptrHolder]);
        await Assert.That(ptrRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert
            .That(ptrRes.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
            .Contains("non-JSON framework type");
        await Assert.That(ptrRes.Contexts[0].Roots).IsEmpty();

        var safePtrHolder = unsafeComp.GetTypeByMetadataName("Tests.SafePtrHolder")!;
        var safePtrRes = JsonSerializableRootCollector.Collect(unsafeComp, [safePtrHolder]);
        await Assert.That(safePtrRes.Diagnostics).IsEmpty();
        await Assert.That(safePtrRes.Contexts[0].Roots).IsNotEmpty();
    }

    [Test]
    public async Task Generic_derived_unification_handles_containing_types_caps_arrays_pointers_and_fnptrs()
    {
        var leafTuple = "(" + string.Join(", ", ["T", .. Enumerable.Repeat("int", 224)]) + ")";
        var baseTuple = "(" + string.Join(", ", Enumerable.Repeat("int", 225)) + ")";
        var sharedTypeParams = string.Join(", ", Enumerable.Range(0, 30).Select(i => $"T{i}"));
        var sharedLeafArgs = string.Join(", ", Enumerable.Repeat("T", 30));
        var sharedBaseArgs =
            "(int a, int, int, int, int, int, int), "
            + string.Join(", ", Enumerable.Repeat("(int b, int, int, int, int, int, int)", 29));
        var deepConstraint = string.Concat(Enumerable.Repeat("ISubWrap<", 33)) + "T" + new string('>', 33);
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Diagnostics.CodeAnalysis;
            using System.IO;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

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
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class PairBase<T, U>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class PairLeaf<T> : PairBase<T, T>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class ArrayTupleNameHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public PairBase<(int a, int b)[], (int x, int y)[]>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class SafePairBase<T, U>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class SafePairLeaf<T> : SafePairBase<T, T>
                {
                    [DataMember]
                    public string Tag { get; set; } = "";
                }

                [DataContract]
                public sealed class SafeArrayTupleNameHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public SafePairBase<(int a, int b)[], (int x, int y)[]>? Item { get; set; }
                }

                public sealed class Outer<A>
                {
                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    public closed class Base<U>
                    {
                        [DataMember]
                        public int Kind { get; set; }
                    }
                }

                public sealed class OuterMismatchLeaf<U> : Outer<int>.Base<U>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class OuterMismatchHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public Outer<string>.Base<int>? Item { get; set; }
                }

                public sealed class ConflictOuter<A>
                {
                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    public closed class Base<U>
                    {
                        [DataMember]
                        public int Kind { get; set; }
                    }
                }

                public sealed class OuterConflictLeaf<U> : ConflictOuter<U>.Base<U>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class OuterConflictHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public ConflictOuter<string>.Base<int>? Item { get; set; }
                }

                public sealed class SubstitutedOuter<A>
                {
                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    [DataContract]
                    public closed class Base<U>
                    {
                        [DataMember]
                        public int Kind { get; set; }
                    }
                }

                public sealed class SubstitutedOuterLeaf<U> : SubstitutedOuter<string>.Base<U>
                {
                    [DataMember]
                    public string Tag { get; set; } = "";
                }

                [DataContract]
                public sealed class SubstitutedOuterMatchHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public SubstitutedOuter<string>.Base<int>? Item { get; set; }
                }

                public sealed class ArgOuter<A>
                {
                    public sealed class Inner<U>
                    {
                    }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class NestedArgBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class NestedOuterLeaf<U> : NestedArgBase<ArgOuter<int>.Inner<U>>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class NestedOuterMismatchHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NestedArgBase<ArgOuter<string>.Inner<int>>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class BigTupleBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class BigTupleLeaf<T> : BigTupleBase<{{leafTuple}}>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class BigTupleHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public BigTupleBase<{{baseTuple}}>? Item { get; set; }
                }

                [JsonDerivedType(typeof(MultiBypassLeaf<,>), "leaf")]
                public interface I3<A, B, C>
                {
                }

                public class MultiBypassParent<T, V> : I3<T, T, V>
                {
                }

                public sealed class MultiBypassLeaf<T, V> : MultiBypassParent<T, V>, I3<V, (int, int), T>
                {
                    public T X { get; set; } = default!;
                }

                [DataContract]
                public sealed class MultiBypassHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public I3<(int a, int b), (int x, int y), Microsoft.AspNetCore.Http.IFormFile>? Item { get; set; }
                }

                [DataContract]
                public sealed class AmbiguousMultiBypassHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public I3<(int a, int b), (int x, int y), string>? Item { get; set; }
                }

                [JsonDerivedType(typeof(CapThenMatchLeaf<>), "capmatch")]
                public interface ICapThenMatch<T>
                {
                }

                public class CapParent<T> : ICapThenMatch<{{leafTuple}}>
                {
                }

                public sealed class CapThenMatchLeaf<T> : CapParent<T>, ICapThenMatch<T>
                {
                    [DataMember]
                    public string Tag { get; set; } = "";
                }

                [DataContract]
                public sealed class CapThenMatchHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public ICapThenMatch<{{baseTuple}}>? Item { get; set; }
                }

                public static class MultiOuter<TOuter>
                {
                    [JsonDerivedType(typeof(MultiOuterBypassLeaf<>), "leaf")]
                    public interface IMultiOuter<T>
                    {
                    }
                }

                public class MultiOuterParent<T> : MultiOuter<int>.IMultiOuter<T>
                {
                }

                public sealed class MultiOuterBypassLeaf<T> : MultiOuterParent<T>, MultiOuter<string>.IMultiOuter<T>
                {
                    [DataMember]
                    public string Tag { get; set; } = "";
                }

                [DataContract]
                public sealed class MultiOuterBypassHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public MultiOuter<string>.IMultiOuter<int>? Item { get; set; }
                }

                [JsonDerivedType(typeof(SelfDerivedAnimal<>), "animal")]
                [JsonDerivedType(typeof(SelfDerivedDog<>), "dog")]
                public class SelfDerivedAnimal<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class SelfDerivedDog<T> : SelfDerivedAnimal<T>
                {
                    [DataMember]
                    public string Name { get; set; } = "";
                }

                [DataContract]
                public sealed class SelfDerivedAnimalHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public SelfDerivedAnimal<int>? Item { get; set; }
                }

                [JsonDerivedType(typeof(SelfDerivedPoisonAnimal<>), "animal")]
                public class SelfDerivedPoisonAnimal<T>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed class SelfDerivedPoisonHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public SelfDerivedPoisonAnimal<int>? Item { get; set; }
                }

                public static class UnboundOuter<T>
                {
                    [JsonDerivedType(typeof(UnboundOuter<>.Leaf<>), "leaf")]
                    public interface IUnboundOuter<A, B>
                    {
                    }

                    public class Mid<U> : IUnboundOuter<T, int>
                    {
                    }

                    public sealed class Leaf<U> : Mid<U>, IUnboundOuter<U, T>
                    {
                        [DataMember]
                        public U? Value { get; set; }
                    }
                }

                [DataContract]
                public sealed class UnboundOuterSafeHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public UnboundOuter<int>.IUnboundOuter<string, int>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class SharedBudgetBase<{{sharedTypeParams}}>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class SharedBudgetLeaf<T> : SharedBudgetBase<{{sharedLeafArgs}}>
                {
                    [DataMember]
                    public string Tag { get; set; } = "";
                }

                [DataContract]
                public sealed class SharedBudgetHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public SharedBudgetBase<{{sharedBaseArgs}}>? Item { get; set; }
                }

                public static class BigOuter<T>
                {
                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    public closed class Base<U>
                    {
                        [DataMember]
                        public int Kind { get; set; }
                    }
                }

                public sealed class BigOuterLeaf<T> : BigOuter<{{leafTuple}}>.Base<int>
                {
                    [DataMember]
                    public string Tag { get; set; } = "";
                }

                [DataContract]
                public sealed class BigOuterLimitHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public BigOuter<{{baseTuple}}>.Base<int>? Item { get; set; }
                }

                public sealed class PoisonPair<A, B>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                public static class BoundOuter<T>
                {
                    [JsonDerivedType(typeof(BoundOuter<>.Leaf<>), "leaf")]
                    public interface IBase<A>
                    {
                    }

                    public class Mid<U> : IBase<U>
                    {
                    }

                    public sealed class Leaf<U> : Mid<U>, IBase<PoisonPair<T, U>>
                    {
                        [DataMember]
                        public U? Value { get; set; }
                    }
                }

                [DataContract]
                public sealed class BoundOuterSafeHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public BoundOuter<int>.IBase<PoisonPair<int, string>>? Item { get; set; }
                }

                [DataContract]
                public sealed class BoundOuterPoisonHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public BoundOuter<int>.IBase<PoisonPair<int, Microsoft.AspNetCore.Http.IFormFile>>? Item { get; set; }
                }

                public sealed class MixedPair<A, B>
                {
                    [DataMember]
                    public A? First { get; set; }

                    [DataMember]
                    public B? Second { get; set; }
                }

                public class MixedParent<T> : MixedOuter<int>.I<T>
                {
                }

                public static class MixedOuter<TOuter>
                {
                    [JsonDerivedType(typeof(MixedOuter<>.Leaf<>), "leaf")]
                    public interface I<T>
                    {
                    }

                    public sealed class Leaf<U> : MixedParent<MixedPair<TOuter, U>>, I<MixedPair<TOuter, U>>
                    {
                        [DataMember]
                        public U? Value { get; set; }
                    }
                }

                [DataContract]
                public sealed class MixedOuterSafeHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public MixedOuter<string>.I<MixedPair<string, int>>? Item { get; set; }
                }

                [DataContract]
                public sealed class MixedOuterPoisonHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public MixedOuter<string>.I<MixedPair<string, Microsoft.AspNetCore.Http.IFormFile>>? Item { get; set; }
                }

                public static class ContainingOnlyOuter<T>
                {
                    [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                    public closed class Base
                    {
                        [DataMember]
                        public int Kind { get; set; }
                    }

                    public sealed class Leaf : Base
                    {
                        [DataMember]
                        public T? Value { get; set; }
                    }
                }

                [DataContract]
                public sealed class ContainingOnlyOuterHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public ContainingOnlyOuter<string>.Base? Item { get; set; }
                }

                [JsonDerivedType(typeof(SameClosedLeaf<>), "leaf")]
                public interface ISameClosed<A, B>
                {
                }

                public class SameClosedParent<T> : ISameClosed<T, int>
                {
                }

                public sealed class SameClosedLeaf<T> : SameClosedParent<T>, ISameClosed<int, T>
                {
                    [DataMember]
                    public T? Value { get; set; }
                }

                [DataContract]
                public sealed class SameClosedAmbiguousHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public ISameClosed<int, int>? Item { get; set; }
                }

                [JsonDerivedType(typeof(SingleMatchLeaf<>), "leaf")]
                public interface ISingleMatch<A, B>
                {
                }

                public class SingleMatchParent<T> : ISingleMatch<T, string>
                {
                }

                public sealed class SingleMatchLeaf<T> : SingleMatchParent<T>, ISingleMatch<int, T>
                {
                    [DataMember]
                    public T? Value { get; set; }
                }

                [DataContract]
                public sealed class SingleMatchMultiInterfaceHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public ISingleMatch<int, int>? Item { get; set; }
                }

                [DataContract]
                public sealed class SingleMatchMultiInterfacePoisonHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public ISingleMatch<int, Microsoft.AspNetCore.Http.IFormFile>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class StructConstraintBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class StructConstraintLeaf<U> : StructConstraintBase<U>
                    where U : struct
                {
                    [DataMember]
                    public U Value { get; set; }
                }

                [DataContract]
                public sealed class StructConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public StructConstraintBase<string>? Item { get; set; }
                }

                [DataContract]
                public sealed class NullableStructConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public StructConstraintBase<int?>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class ClassConstraintBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class ClassConstraintLeaf<U> : ClassConstraintBase<U>
                    where U : class
                {
                    [DataMember]
                    public U? Value { get; set; }
                }

                [DataContract]
                public sealed class ClassConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public ClassConstraintBase<int>? Item { get; set; }
                }

                public struct ManagedStruct
                {
                    public string? Name { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class UnmanagedConstraintBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class UnmanagedConstraintLeaf<U> : UnmanagedConstraintBase<U>
                    where U : unmanaged
                {
                    [DataMember]
                    public U Value { get; set; }
                }

                [DataContract]
                public sealed class UnmanagedConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public UnmanagedConstraintBase<ManagedStruct>? Item { get; set; }
                }

                [DataContract]
                public sealed class NullableUnmanagedConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public UnmanagedConstraintBase<int?>? Item { get; set; }
                }

                public sealed class NoDefaultCtor
                {
                    public NoDefaultCtor(int x)
                    {
                        X = x;
                    }

                    [DataMember]
                    public int X { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class NewConstraintBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class NewConstraintLeaf<U> : NewConstraintBase<U>
                    where U : new()
                {
                    [DataMember]
                    public U? Value { get; set; }
                }

                [DataContract]
                public sealed class NewConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NewConstraintBase<NoDefaultCtor>? Item { get; set; }
                }

                public sealed class PlainDto
                {
                    [DataMember]
                    public int Id { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class TypeConstraintBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class TypeConstraintLeaf<U> : TypeConstraintBase<U>
                    where U : IComparable<U>
                {
                    [DataMember]
                    public U? Value { get; set; }
                }

                [DataContract]
                public sealed class TypeConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public TypeConstraintBase<PlainDto>? Item { get; set; }
                }

                public class ConstraintBase
                {
                }

                public sealed class ImplicitOnlyDto
                {
                    public static implicit operator ConstraintBase(ImplicitOnlyDto _) => new();
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class UserConvConstraintBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class UserConvConstraintLeaf<U> : UserConvConstraintBase<U>
                    where U : ConstraintBase
                {
                    [DataMember]
                    public U? Value { get; set; }
                }

                [DataContract]
                public sealed class UserConversionConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public UserConvConstraintBase<ImplicitOnlyDto>? Item { get; set; }
                }

                [JsonDerivedType(typeof(OuterConstraint<>.Leaf<>), "leaf")]
                public interface OuterConstraintBase<T, U>
                {
                }

                public static class OuterConstraint<T>
                    where T : struct
                {
                    public sealed class Leaf<U> : OuterConstraintBase<T, U>
                    {
                        [DataMember]
                        public U? Value { get; set; }
                    }
                }

                [DataContract]
                public sealed class EnclosingConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public OuterConstraintBase<string, int>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class SatisfiedConstraintBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class SatisfiedConstraintLeaf<U> : SatisfiedConstraintBase<U>
                    where U : class, IEnumerable<object>, new()
                {
                    [DataMember]
                    public U? Value { get; set; }
                }

                [DataContract]
                public sealed class ConstraintSatisfiedSafeHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public SatisfiedConstraintBase<List<string>>? Item { get; set; }
                }

                public sealed class PoisonNewDto
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class PoisonConstraintBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class PoisonConstraintLeaf<U> : PoisonConstraintBase<U>
                    where U : class, new()
                {
                    [DataMember]
                    public U? Payload { get; set; }
                }

                [DataContract]
                public sealed class ConstraintSatisfiedPoisonHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public PoisonConstraintBase<PoisonNewDto>? Item { get; set; }
                }

                public enum SampleConstraintEnum
                {
                    A = 0,
                    B = 1,
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class NullableIfaceBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class NullableIfaceLeaf<U> : NullableIfaceBase<U>
                    where U : IComparable
                {
                    [DataMember]
                    public U? Value { get; set; }
                }

                [DataContract]
                public sealed class NullableInterfaceConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NullableIfaceBase<int?>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class NullableEnumBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class NullableEnumLeaf<U> : NullableEnumBase<U>
                    where U : Enum
                {
                    [DataMember]
                    public U? Value { get; set; }
                }

                [DataContract]
                public sealed class NullableEnumConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NullableEnumBase<SampleConstraintEnum?>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class NullableBoundBase<U, V>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class NullableBoundLeaf<U, V> : NullableBoundBase<U, V>
                    where U : V
                {
                    [DataMember]
                    public U? Value { get; set; }
                }

                [DataContract]
                public sealed class NullableObjectConstraintSafeHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NullableBoundBase<int?, object>? Item { get; set; }
                }

                [DataContract]
                public sealed class NullableValueTypeConstraintSafeHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NullableBoundBase<int?, ValueType>? Item { get; set; }
                }

                public sealed class RequiredMemberDto
                {
                    public required string Name { get; init; }
                }

                [DataContract]
                public sealed class RequiredMemberClassNewViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NewConstraintBase<RequiredMemberDto>? Item { get; set; }
                }

                public struct RequiredMemberStruct
                {
                    public required int Code { get; init; }
                }

                [DataContract]
                public sealed class RequiredMemberStructNewViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NewConstraintBase<RequiredMemberStruct>? Item { get; set; }
                }

                public class InheritedRequiredBase
                {
                    public required string Name { get; init; }
                }

                public sealed class InheritedRequiredDerived : InheritedRequiredBase
                {
                    public InheritedRequiredDerived()
                    {
                    }
                }

                [DataContract]
                public sealed class InheritedRequiredMemberNewViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NewConstraintBase<InheritedRequiredDerived>? Item { get; set; }
                }

                public sealed class SetsRequiredClass
                {
                    [SetsRequiredMembers]
                    public SetsRequiredClass()
                    {
                        Name = "";
                    }

                    public required string Name { get; init; }
                }

                [DataContract]
                public sealed class SetsRequiredMembersClassNewSafeHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NewConstraintBase<SetsRequiredClass>? Item { get; set; }
                }

                public struct SetsRequiredStruct
                {
                    [SetsRequiredMembers]
                    public SetsRequiredStruct()
                    {
                        Code = 1;
                    }

                    public required int Code { get; init; }
                }

                [DataContract]
                public sealed class SetsRequiredMembersStructNewSafeHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NewConstraintBase<SetsRequiredStruct>? Item { get; set; }
                }

                public ref struct RefOnlyStruct
                {
                    public int Value { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class RefStructBase<T>
                    where T : allows ref struct
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class RefStructLeaf<U> : RefStructBase<U>
                {
                    [DataMember]
                    public U? Value { get; set; }
                }

                [DataContract]
                public sealed class RefStructConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public RefStructBase<RefOnlyStruct>? Item { get; set; }
                }

                public interface IArrayBox<T>
                {
                }

                public sealed class GoodArrayBox : IArrayBox<int[]>
                {
                    [DataMember]
                    public int Tag { get; set; }
                }

                public sealed class BadArrayBox : IArrayBox<string[]>
                {
                    [DataMember]
                    public int Tag { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class ArrayConstraintBase<T, V>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class ArrayConstraintLeaf<T, V> : ArrayConstraintBase<T, V>
                    where T : IArrayBox<V[]>
                {
                    [DataMember]
                    public T? Box { get; set; }
                }

                [DataContract]
                public sealed class ArrayConstraintSafeHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public ArrayConstraintBase<GoodArrayBox, int>? Item { get; set; }
                }

                [DataContract]
                public sealed class ArrayConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public ArrayConstraintBase<BadArrayBox, int>? Item { get; set; }
                }

                public static class NestedConstraintOuter<T>
                {
                    public static class Middle
                    {
                        public interface ITarget<U>
                        {
                        }
                    }
                }

                public sealed class GoodNestedTarget : NestedConstraintOuter<int>.Middle.ITarget<string>
                {
                    [DataMember]
                    public int Tag { get; set; }
                }

                public sealed class BadNestedTarget : NestedConstraintOuter<long>.Middle.ITarget<string>
                {
                    [DataMember]
                    public int Tag { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class NestedConstraintBase<T, U, X>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class NestedConstraintLeaf<T, U, X> : NestedConstraintBase<T, U, X>
                    where X : NestedConstraintOuter<T>.Middle.ITarget<U>
                {
                    [DataMember]
                    public X? Target { get; set; }
                }

                [DataContract]
                public sealed class NestedConstraintSafeHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NestedConstraintBase<int, string, GoodNestedTarget>? Item { get; set; }
                }

                [DataContract]
                public sealed class NestedConstraintViolationHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public NestedConstraintBase<int, string, BadNestedTarget>? Item { get; set; }
                }

                public interface ISubWrap<A>
                {
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class SubLimitBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class SubLimitLeaf<T> : SubLimitBase<T>
                    where T : {{deepConstraint}}
                {
                    [DataMember]
                    public T? Value { get; set; }
                }

                [DataContract]
                public sealed class SubLimitHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public SubLimitBase<int>? Item { get; set; }
                }
            }
            """;

        var comp = CompilationHelper.Create(source);
        await Assert.That(comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        string[] frameworkRefused =
        [
            "Tests.ArrayTupleNameHolder",
            "Tests.SelfDerivedPoisonHolder",
            "Tests.BoundOuterPoisonHolder",
            "Tests.MixedOuterPoisonHolder",
            "Tests.SingleMatchMultiInterfacePoisonHolder",
            "Tests.ConstraintSatisfiedPoisonHolder",
        ];
        foreach (var refusedName in frameworkRefused)
        {
            var holder = comp.GetTypeByMetadataName(refusedName)!;
            var res = JsonSerializableRootCollector.Collect(comp, [holder]);
            await Assert.That(res.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem().Because(refusedName);
            await Assert
                .That(res.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
                .Contains("non-JSON framework type")
                .Because(refusedName);
            await Assert.That(res.Contexts[0].Roots).IsEmpty().Because(refusedName);
        }

        string[] unresolvableRefused =
        [
            "Tests.OuterMismatchHolder",
            "Tests.OuterConflictHolder",
            "Tests.SubstitutedOuterMatchHolder",
            "Tests.MultiBypassHolder",
            "Tests.AmbiguousMultiBypassHolder",
            "Tests.SameClosedAmbiguousHolder",
            "Tests.MultiOuterBypassHolder",
            "Tests.ContainingOnlyOuterHolder",
            "Tests.NestedOuterMismatchHolder",
            "Tests.StructConstraintViolationHolder",
            "Tests.NullableStructConstraintViolationHolder",
            "Tests.ClassConstraintViolationHolder",
            "Tests.UnmanagedConstraintViolationHolder",
            "Tests.NullableUnmanagedConstraintViolationHolder",
            "Tests.NewConstraintViolationHolder",
            "Tests.TypeConstraintViolationHolder",
            "Tests.UserConversionConstraintViolationHolder",
            "Tests.EnclosingConstraintViolationHolder",
            "Tests.NullableInterfaceConstraintViolationHolder",
            "Tests.NullableEnumConstraintViolationHolder",
            "Tests.RequiredMemberClassNewViolationHolder",
            "Tests.RequiredMemberStructNewViolationHolder",
            "Tests.InheritedRequiredMemberNewViolationHolder",
            "Tests.RefStructConstraintViolationHolder",
            "Tests.ArrayConstraintViolationHolder",
            "Tests.NestedConstraintViolationHolder",
        ];
        foreach (var refusedName in unresolvableRefused)
        {
            var holder = comp.GetTypeByMetadataName(refusedName)!;
            var res = JsonSerializableRootCollector.Collect(comp, [holder]);
            await Assert.That(res.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem().Because(refusedName);
            await Assert
                .That(res.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
                .Contains("unresolvable polymorphic derived type")
                .Because(refusedName);
            await Assert.That(res.Contexts[0].Roots).IsEmpty().Because(refusedName);
        }

        string[] limitRefused =
        [
            "Tests.BigTupleHolder",
            "Tests.CapThenMatchHolder",
            "Tests.SharedBudgetHolder",
            "Tests.BigOuterLimitHolder",
            "Tests.SubLimitHolder",
        ];
        foreach (var limitName in limitRefused)
        {
            var holder = comp.GetTypeByMetadataName(limitName)!;
            var res = JsonSerializableRootCollector.Collect(comp, [holder]);
            await Assert.That(res.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem().Because(limitName);
            await Assert
                .That(res.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
                .Contains("exceeds the maximum constructed-type nesting depth (32) or node limit (256)")
                .Because(limitName);
            await Assert.That(res.Contexts[0].Roots).IsEmpty().Because(limitName);
        }

        string[] safe =
        [
            "Tests.SafeArrayTupleNameHolder",
            "Tests.SelfDerivedAnimalHolder",
            "Tests.UnboundOuterSafeHolder",
            "Tests.BoundOuterSafeHolder",
            "Tests.MixedOuterSafeHolder",
            "Tests.SingleMatchMultiInterfaceHolder",
            "Tests.ConstraintSatisfiedSafeHolder",
            "Tests.NullableObjectConstraintSafeHolder",
            "Tests.NullableValueTypeConstraintSafeHolder",
            "Tests.SetsRequiredMembersClassNewSafeHolder",
            "Tests.SetsRequiredMembersStructNewSafeHolder",
            "Tests.ArrayConstraintSafeHolder",
            "Tests.NestedConstraintSafeHolder",
        ];
        foreach (var safeName in safe)
        {
            var holder = comp.GetTypeByMetadataName(safeName)!;
            var res = JsonSerializableRootCollector.Collect(comp, [holder]);
            await Assert.That(res.Diagnostics).IsEmpty().Because(safeName);
            await Assert.That(res.Contexts[0].Roots).IsNotEmpty().Because(safeName);
        }

        const string UNSAFE_SOURCE = """
            using System.IO;
            using System.Runtime.CompilerServices;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;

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
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class UnsafePairBase<T, U>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class UnsafePairLeaf<T> : UnsafePairBase<T, T>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; } = default!;
                }

                [DataContract]
                public sealed unsafe class PtrTupleNameHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public UnsafePairBase<(int a, int b)*[], (int x, int y)*[]>? Item { get; set; }
                }

                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class SafeUnsafePairBase<T, U>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class SafeUnsafePairLeaf<T> : SafeUnsafePairBase<T, T>
                {
                    [DataMember]
                    public string Tag { get; set; } = "";
                }

                [DataContract]
                public sealed unsafe class SafePtrTupleNameHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public SafeUnsafePairBase<(int a, int b)*[], (int x, int y)*[]>? Item { get; set; }
                }

                [DataContract]
                public sealed unsafe class FnPtrMismatchHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public UnsafePairBase<
                        delegate* unmanaged[SuppressGCTransition]<void>[],
                        delegate* unmanaged<void>[]
                    >? Item { get; set; }
                }

                [DataContract]
                public sealed unsafe class FnPtrMatchHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public UnsafePairBase<
                        delegate* unmanaged[SuppressGCTransition]<void>[],
                        delegate* unmanaged[SuppressGCTransition]<void>[]
                    >? Item { get; set; }
                }

                // STJ's TryUnifyWith compares function pointers via SymbolEqualityComparer.Default, which treats differing tuple element names as distinct.
                [DataContract]
                public sealed unsafe class FnPtrTupleNameMismatchHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public UnsafePairBase<
                        delegate*<(int a, int b), void>[],
                        delegate*<(int x, int y), void>[]
                    >? Item { get; set; }
                }
            }
            """;

        var baseUnsafe = CompilationHelper.Create(UNSAFE_SOURCE);
        var unsafeComp = baseUnsafe.WithOptions(baseUnsafe.Options.WithAllowUnsafe(true));
        await Assert.That(unsafeComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        string[] unsafeRefused = ["Tests.PtrTupleNameHolder", "Tests.FnPtrMatchHolder"];
        foreach (var refusedName in unsafeRefused)
        {
            var holder = unsafeComp.GetTypeByMetadataName(refusedName)!;
            var res = JsonSerializableRootCollector.Collect(unsafeComp, [holder]);
            await Assert.That(res.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem().Because(refusedName);
            await Assert
                .That(res.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
                .Contains("non-JSON framework type")
                .Because(refusedName);
            await Assert.That(res.Contexts[0].Roots).IsEmpty().Because(refusedName);
        }

        string[] unsafeUnresolvableRefused = ["Tests.FnPtrMismatchHolder", "Tests.FnPtrTupleNameMismatchHolder"];
        foreach (var refusedName in unsafeUnresolvableRefused)
        {
            var holder = unsafeComp.GetTypeByMetadataName(refusedName)!;
            var res = JsonSerializableRootCollector.Collect(unsafeComp, [holder]);
            await Assert.That(res.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem().Because(refusedName);
            await Assert
                .That(res.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
                .Contains("unresolvable polymorphic derived type")
                .Because(refusedName);
            await Assert.That(res.Contexts[0].Roots).IsEmpty().Because(refusedName);
        }

        string[] unsafeSafe = ["Tests.SafePtrTupleNameHolder"];
        foreach (var safeName in unsafeSafe)
        {
            var holder = unsafeComp.GetTypeByMetadataName(safeName)!;
            var res = JsonSerializableRootCollector.Collect(unsafeComp, [holder]);
            await Assert.That(res.Diagnostics).IsEmpty().Because(safeName);
            await Assert.That(res.Contexts[0].Roots).IsNotEmpty().Because(safeName);
        }

        const string NO_VALUETUPLE_SOURCE = """
            namespace System
            {
                public class Object { }
                public abstract class ValueType : Object { }
                public abstract class Enum : ValueType { }
                public struct Void { }
                public struct Boolean { }
                public struct Int32 { }
                public class String { }
                public abstract class Attribute { }
                public enum AttributeTargets { All, Class, Struct, Interface, Property, Field }
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class AttributeUsageAttribute : Attribute
                {
                    public AttributeUsageAttribute(AttributeTargets validOn) { }
                    public bool Inherited { get; set; }
                    public bool AllowMultiple { get; set; }
                }
            }

            namespace System.IO
            {
                public abstract class Stream { }
            }

            namespace System.Runtime.Serialization
            {
                public sealed class DataContractAttribute : System.Attribute { }
                public sealed class DataMemberAttribute : System.Attribute { }
            }

            namespace System.Text.Json.Serialization
            {
                [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Interface, Inherited = false)]
                public sealed class JsonPolymorphicAttribute : System.Attribute
                {
                    public bool InferClosedTypePolymorphism { get; set; }
                }
            }

            namespace Microsoft.AspNetCore.Http
            {
                public interface IFormFile
                {
                    string FileName { get; }
                    System.IO.Stream OpenReadStream();
                }
            }

            namespace Tests
            {
                [System.Text.Json.Serialization.JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [System.Runtime.Serialization.DataContract]
                public closed class PairBase<T, U>
                {
                    [System.Runtime.Serialization.DataMember]
                    public int Kind { get; set; }
                }

                public sealed class PairLeaf<T> : PairBase<T, T>
                {
                    public Microsoft.AspNetCore.Http.IFormFile File { get; set; }
                }

                [System.Runtime.Serialization.DataContract]
                public sealed class TupleNameHolder
                {
                    [System.Runtime.Serialization.DataMember]
                    public int Id { get; set; }

                    public PairBase<(int a, int b), (int x, int y)> Item { get; set; }
                }
            }
            """;

        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var noTupleComp = CSharpCompilation.Create(
            "NoValueTuple",
            [CSharpSyntaxTree.ParseText(NO_VALUETUPLE_SOURCE, parseOptions)],
            [],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        await Assert.That(noTupleComp.GetDiagnostics().Any(d => d.Id == "CS8179")).IsTrue();
        var noTupleHolder = noTupleComp.GetTypeByMetadataName("Tests.TupleNameHolder")!;
        var noTupleRes = JsonSerializableRootCollector.Collect(noTupleComp, [noTupleHolder]);
        await Assert.That(noTupleRes.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem();
        await Assert
            .That(noTupleRes.Diagnostics.Single(d => d.Id == "OSJ0010").Message)
            .Contains("non-JSON framework type");
        await Assert.That(noTupleRes.Contexts[0].Roots).IsEmpty();

        var discoveredSource = $$"""
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                [DataContract]
                public closed class SafeBigTupleBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class SafeBigTupleLeaf<T> : SafeBigTupleBase<{{leafTuple}}>
                {
                    [DataMember]
                    public string Tag { get; set; } = "";
                }

                [DataContract]
                public sealed class DiscoveredBigTupleHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public SafeBigTupleBase<{{baseTuple}}>? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class BigTupleContext : JsonSerializerContext;
            }
            """;

        var discoveredComp = CompilationHelper.Create(discoveredSource);
        await Assert
            .That(
                discoveredComp
                    .GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error && d.Id is not "CS0534" and not "CS7036")
            )
            .IsEmpty();
        var discoveredRes = JsonSerializableRootCollector.Collect(discoveredComp);
        var discoveredOsj0010 = discoveredRes.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(discoveredOsj0010).HasSingleItem();
        await Assert.That(discoveredOsj0010[0].Message).Contains("DiscoveredBigTupleHolder");
        await Assert
            .That(discoveredOsj0010[0].Message)
            .Contains("exceeds the maximum constructed-type nesting depth (32) or node limit (256)");
        await Assert.That(discoveredRes.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Inferred_closed_hierarchy_exceeding_reachable_limit_reports_OSJ0010()
    {
        var subclasses = string.Join(
            "\n",
            Enumerable.Range(0, 4097).Select(i => $"                public closed class Mid{i} : DeepClosedRoot {{ }}")
        );
        var source = $$"""
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class DeepClosedRoot
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

            {{subclasses}}

                [DataContract]
                public sealed class DeepClosedHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public DeepClosedRoot? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class DeepClosedContext : JsonSerializerContext;
            }
            """;

        var comp = CompilationHelper.Create(source);
        await Assert
            .That(
                comp.GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error && d.Id is not "CS0534" and not "CS7036")
            )
            .IsEmpty();

        var discoveredRes = JsonSerializableRootCollector.Collect(comp);
        var discoveredOsj0010 = discoveredRes.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(discoveredOsj0010).HasSingleItem();
        await Assert.That(discoveredOsj0010[0].Message).Contains("DeepClosedHolder");
        await Assert.That(discoveredOsj0010[0].Message).Contains("the total reachable type limit (4096)");
        await Assert.That(discoveredRes.Contexts[0].Roots).IsEmpty();

        var holder = comp.GetTypeByMetadataName("Tests.DeepClosedHolder")!;
        var explicitRes = JsonSerializableRootCollector.Collect(comp, [holder]);
        var explicitOsj0010 = explicitRes.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(explicitOsj0010).HasSingleItem();
        await Assert.That(explicitOsj0010[0].Message).Contains("DeepClosedHolder");
        await Assert.That(explicitOsj0010[0].Message).Contains("the total reachable type limit (4096)");
        await Assert.That(explicitRes.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Attribute_discovery_reports_OSJ0010_for_unresolvable_polymorphic_derived_type()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class StructConstraintBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class StructConstraintLeaf<U> : StructConstraintBase<U>
                    where U : struct
                {
                    [DataMember]
                    public U Value { get; set; }
                }

                [DataContract]
                public sealed class DiscoveredConstraintHolder
                {
                    [DataMember]
                    public int Id { get; set; }

                    public StructConstraintBase<string>? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class DiscoveredConstraintContext : JsonSerializerContext;
            }
            """;

        var comp = CompilationHelper.Create(SOURCE);
        await Assert
            .That(
                comp.GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error && d.Id is not "CS0534" and not "CS7036")
            )
            .IsEmpty();

        var res = JsonSerializableRootCollector.Collect(comp);
        var osj0010 = res.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(osj0010).HasSingleItem();
        await Assert.That(osj0010[0].Severity).IsEqualTo(DiscoveryDiagnosticSeverity.Error);
        await Assert.That(osj0010[0].Message).Contains("DiscoveredConstraintHolder");
        await Assert.That(osj0010[0].Message).Contains("unresolvable polymorphic derived type");
        await Assert.That(res.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Generic_constraints_resolve_ambiguous_framework_types()
    {
        const string SHARED_INTERFACES_SOURCE = """
            namespace Clash
            {
                public interface IA { }

                public interface IB { }
            }
            """;

        var sharedInterfacesComp = CompilationHelper.Create(SHARED_INTERFACES_SOURCE).WithAssemblyName("SharedIfaces");
        using var sharedInterfacesStream = new MemoryStream();
        await Assert.That(sharedInterfacesComp.Emit(sharedInterfacesStream).Success).IsTrue();
        var sharedInterfacesRef = MetadataReference.CreateFromImage(sharedInterfacesStream.ToArray());

        const string DUP_FRAMEWORK_SOURCE = """
            namespace System
            {
                public struct Guid : IComparable, IComparable<Guid>
                {
                    public int CompareTo(object? obj) => 0;

                    public int CompareTo(Guid other) => 0;
                }

                public interface IComparable
                {
                    int CompareTo(object? obj);
                }

                public interface IComparable<in T>
                {
                    int CompareTo(T other);
                }

                public abstract class Enum { }
            }

            namespace Clash
            {
                public struct KindClash { }

                public sealed class PartialInterface : IA { }

                public sealed class SplitInterface : IA { }
            }

            namespace System.Diagnostics.CodeAnalysis
            {
                [System.AttributeUsage(System.AttributeTargets.Constructor)]
                public sealed class SetsRequiredMembersAttribute : System.Attribute { }
            }
            """;

        var dupComp = CompilationHelper
            .Create(DUP_FRAMEWORK_SOURCE)
            .AddReferences(sharedInterfacesRef)
            .WithAssemblyName("DupFramework");
        using var dupStream = new MemoryStream();
        await Assert.That(dupComp.Emit(dupStream).Success).IsTrue();

        const string DUP_NON_UNANIMOUS_SOURCE = """
            namespace Clash
            {
                public class KindClash { }

                public sealed class PartialInterface { }

                public sealed class SplitInterface : IB { }
            }
            """;

        var dupNonUnanimousComp = CompilationHelper
            .Create(DUP_NON_UNANIMOUS_SOURCE)
            .AddReferences(sharedInterfacesRef)
            .WithAssemblyName("DupNonUnanimous");
        using var dupNonUnanimousStream = new MemoryStream();
        await Assert.That(dupNonUnanimousComp.Emit(dupNonUnanimousStream).Success).IsTrue();

        const string SOURCE = """
            using System;
            using System.Diagnostics.CodeAnalysis;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [JsonDerivedType(typeof(StructLeaf<>))]
                public class StructBase<T> { }

                public sealed class StructLeaf<T> : StructBase<T>
                    where T : struct { }

                [JsonDerivedType(typeof(ComparableLeaf<>))]
                public class ComparableBase<T> { }

                public sealed class ComparableLeaf<T> : ComparableBase<T>
                    where T : IComparable { }

                [JsonDerivedType(typeof(ComparableGenericLeaf<>))]
                public class ComparableGenericBase<T> { }

                public sealed class ComparableGenericLeaf<T> : ComparableGenericBase<T>
                    where T : IComparable<T> { }

                public struct UnmanagedWrap<T>
                    where T : unmanaged
                {
                    public T Value;
                }

                [JsonDerivedType(typeof(UnmanagedWrapLeaf<>))]
                public class UnmanagedWrapBase<T> { }

                public sealed class UnmanagedWrapLeaf<T> : UnmanagedWrapBase<T>
                    where T : unmanaged { }

                [JsonDerivedType(typeof(EnumLeaf<>))]
                public class EnumBase<T> { }

                public sealed class EnumLeaf<T> : EnumBase<T>
                    where T : Enum { }

                [JsonDerivedType(typeof(NewLeaf<>))]
                public class NewBase<T> { }

                public sealed class NewLeaf<T> : NewBase<T>
                    where T : new() { }

                [JsonDerivedType(typeof(ClassLeaf<>))]
                public class ClassBase<T> { }

                public sealed class ClassLeaf<T> : ClassBase<T>
                    where T : class { }

                [JsonDerivedType(typeof(IaLeaf<>))]
                public class IaBase<T> { }

                public sealed class IaLeaf<T> : IaBase<T>
                    where T : Clash.IA { }

                [JsonDerivedType(typeof(IaIbLeaf<>))]
                public class IaIbBase<T> { }

                public sealed class IaIbLeaf<T> : IaIbBase<T>
                    where T : Clash.IA, Clash.IB { }

                public sealed class RequiredDto
                {
                    [SetsRequiredMembers]
                    public RequiredDto() => Name = "x";

                    public required string Name { get; set; }
                }

                [DataContract]
                public sealed class StructHolder
                {
                    [DataMember]
                    public StructBase<Guid>? Item { get; set; }
                }

                [DataContract]
                public sealed class ComparableHolder
                {
                    [DataMember]
                    public ComparableBase<int>? Item { get; set; }
                }

                [DataContract]
                public sealed class EnumHolder
                {
                    [DataMember]
                    public EnumBase<DayOfWeek>? Item { get; set; }
                }

                [DataContract]
                public sealed class NewHolder
                {
                    [DataMember]
                    public NewBase<Guid>? Item { get; set; }
                }

                [DataContract]
                public sealed class RequiredHolder
                {
                    [DataMember]
                    public NewBase<RequiredDto>? Item { get; set; }
                }

                [DataContract]
                public sealed class ClassHolder
                {
                    [DataMember]
                    public ClassBase<Guid>? Item { get; set; }
                }

                [DataContract]
                public sealed class ComparableGenericHolder
                {
                    [DataMember]
                    public ComparableGenericBase<Guid>? Item { get; set; }
                }

                [DataContract]
                public sealed class ComparableGenericNullableHolder
                {
                    [DataMember]
                    public ComparableGenericBase<Guid?>? Item { get; set; }
                }

                [DataContract]
                public sealed class UnmanagedWrapHolder
                {
                    [DataMember]
                    public UnmanagedWrapBase<UnmanagedWrap<Guid>>? Item { get; set; }
                }

                [DataContract]
                public sealed class NonUnanimousClassHolder
                {
                    [DataMember]
                    public ClassBase<Clash.KindClash>? Item { get; set; }
                }

                [DataContract]
                public sealed class PartialInterfaceHolder
                {
                    [DataMember]
                    public IaBase<Clash.PartialInterface>? Item { get; set; }
                }

                [DataContract]
                public sealed class SplitInterfaceHolder
                {
                    [DataMember]
                    public IaIbBase<Clash.SplitInterface>? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class ConstraintContext : JsonSerializerContext;
            }
            """;

        var comp = CompilationHelper
            .Create(SOURCE)
            .AddReferences(
                sharedInterfacesRef,
                MetadataReference.CreateFromImage(dupStream.ToArray()),
                MetadataReference.CreateFromImage(dupNonUnanimousStream.ToArray())
            );
        var requiredDto = comp.GetTypeByMetadataName("Tests.RequiredDto")!;
        var ctorAttribute = requiredDto.InstanceConstructors.Single().GetAttributes().Single();
        await Assert
            .That(ctorAttribute.AttributeClass is IErrorTypeSymbol { CandidateReason: CandidateReason.Ambiguous })
            .IsTrue();

        var accepted = new[]
        {
            "Tests.StructHolder",
            "Tests.ComparableHolder",
            "Tests.ComparableGenericHolder",
            "Tests.UnmanagedWrapHolder",
            "Tests.EnumHolder",
            "Tests.NewHolder",
            "Tests.RequiredHolder",
        };

        var refused = new[]
        {
            "Tests.ClassHolder",
            "Tests.ComparableGenericNullableHolder",
            "Tests.NonUnanimousClassHolder",
            "Tests.PartialInterfaceHolder",
            "Tests.SplitInterfaceHolder",
        };

        var attributeResult = JsonSerializableRootCollector.Collect(comp);
        var attributeErrors = attributeResult.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(attributeErrors).Count().IsEqualTo(refused.Length);
        var attributeRoots = attributeResult.Contexts[0].RootTypeDisplayNames;
        foreach (var name in accepted)
        {
            await Assert.That(attributeRoots).Contains($"global::{name}").Because(name);
        }

        foreach (var name in refused)
        {
            var shortName = name[(name.LastIndexOf('.') + 1)..];
            await Assert.That(attributeErrors).Contains(d => d.Message.Contains(shortName)).Because(name);
            await Assert.That(attributeRoots).DoesNotContain($"global::{name}").Because(name);
        }

        foreach (var name in accepted)
        {
            var holder = comp.GetTypeByMetadataName(name)!;
            var result = JsonSerializableRootCollector.Collect(comp, [holder]);
            await Assert.That(result.Diagnostics.Where(d => d.Id == "OSJ0010")).IsEmpty().Because(name);
            await Assert.That(result.Contexts[0].RootTypeDisplayNames).Contains($"global::{name}").Because(name);
        }

        foreach (var name in refused)
        {
            var holder = comp.GetTypeByMetadataName(name)!;
            var result = JsonSerializableRootCollector.Collect(comp, [holder]);
            await Assert.That(result.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem().Because(name);
            await Assert.That(result.Contexts[0].Roots).IsEmpty().Because(name);
        }
    }

    [Test]
    [Arguments(
        "public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }",
        "public UnresolvableMemberHolder? Item { get; set; }"
    )]
    [Arguments(
        "public UnresolvableMemberHolder? Item { get; set; }",
        "public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }"
    )]
    public async Task Non_json_framework_type_wins_over_unresolvable_derived_type_in_any_member_order(
        string firstMember,
        string secondMember
    )
    {
        var source = $$"""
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
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class StructConstraintBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class StructConstraintLeaf<U> : StructConstraintBase<U>
                    where U : struct
                {
                    [DataMember]
                    public U Value { get; set; }
                }

                public sealed class UnresolvableMemberHolder
                {
                    [DataMember]
                    public StructConstraintBase<string>? Inner { get; set; }
                }

                [DataContract]
                public sealed class MixedHolder
                {
                    [DataMember]
                    {{firstMember}}

                    [DataMember]
                    {{secondMember}}
                }

                [DataContract]
                public sealed class KeepAliveDto
                {
                    [DataMember]
                    public int Id { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class MixedContext : JsonSerializerContext;
            }
            """;

        var comp = CompilationHelper.Create(source);
        await Assert
            .That(
                comp.GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error && d.Id is not "CS0534" and not "CS7036")
            )
            .IsEmpty();

        var result = JsonSerializableRootCollector.Collect(comp);
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert
            .That(result.Contexts[0].RootTypeDisplayNames)
            .IsEquivalentTo(new[] { "global::Tests.KeepAliveDto" });

        // The cached result of the unresolvable member type must not outrank the framework type.
        var holder = comp.GetTypeByMetadataName("Tests.MixedHolder")!;
        var item = comp.GetTypeByMetadataName("Tests.UnresolvableMemberHolder")!;
        var explicitResult = JsonSerializableRootCollector.Collect(comp, [item, holder]);
        var errors = explicitResult.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(errors).Count().IsEqualTo(2);
        await Assert.That(errors).Contains(d => d.Message.Contains("unresolvable polymorphic derived type"));
        await Assert.That(errors).Contains(d => d.Message.Contains("non-JSON framework type"));
        await Assert.That(explicitResult.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    public async Task Generic_constraints_fail_closed_on_foreign_or_missing_corelib()
    {
        const string FOREIGN_CORELIB_SOURCE = """
            namespace System
            {
                public class Object { }

                public abstract class ValueType : Object { }

                public abstract class Enum : ValueType { }

                public struct Void { }

                public struct Boolean { }

                public struct Int32 { }

                public class String : Object { }

                public abstract class Attribute : Object { }

                public enum AttributeTargets
                {
                    All = 32767,
                }

                public sealed class AttributeUsageAttribute : Attribute
                {
                    public AttributeUsageAttribute(AttributeTargets validOn) { }

                    public bool AllowMultiple { get; set; }

                    public bool Inherited { get; set; }
                }

                public struct Guid { }

                public struct ForeignOnlyStruct { }

                public struct IntPtr { }

                public interface IAsyncResult { }

                public abstract class Delegate : Object { }

                public abstract class MulticastDelegate : Delegate { }

                public delegate void AsyncCallback(IAsyncResult ar);
            }
            """;

        var foreignCoreLibComp = CSharpCompilation.Create(
            "ForeignCoreLib",
            [
                CSharpSyntaxTree.ParseText(
                    FOREIGN_CORELIB_SOURCE,
                    CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview)
                ),
            ],
            [],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using var foreignCoreLibStream = new MemoryStream();
        await Assert
            .That(
                foreignCoreLibComp
                    .Emit(
                        foreignCoreLibStream,
                        options: new Microsoft.CodeAnalysis.Emit.EmitOptions(runtimeMetadataVersion: "v4.0.30319")
                    )
                    .Success
            )
            .IsTrue();
        var foreignCoreLibRef = MetadataReference.CreateFromImage(foreignCoreLibStream.ToArray());

        const string FOREIGN_CONSUMER_SOURCE = """
            namespace ForeignLib
            {
                public struct OrphanStruct { }

                public enum OrphanEnum
                {
                    A,
                }

                public delegate void OrphanDelegate();
            }
            """;

        var foreignConsumerComp = CSharpCompilation.Create(
            "ForeignConsumerLib",
            [
                CSharpSyntaxTree.ParseText(
                    FOREIGN_CONSUMER_SOURCE,
                    CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview)
                ),
            ],
            [foreignCoreLibRef],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using var foreignConsumerStream = new MemoryStream();
        await Assert
            .That(
                foreignConsumerComp
                    .Emit(
                        foreignConsumerStream,
                        options: new Microsoft.CodeAnalysis.Emit.EmitOptions(runtimeMetadataVersion: "v4.0.30319")
                    )
                    .Success
            )
            .IsTrue();
        var foreignConsumerRef = MetadataReference.CreateFromImage(foreignConsumerStream.ToArray());

        const string SOURCE = """
            using System;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [JsonDerivedType(typeof(StructLeaf<>))]
                public class StructBase<T> { }

                public sealed class StructLeaf<T> : StructBase<T>
                    where T : struct { }

                [JsonDerivedType(typeof(ClassLeaf<>))]
                public class ClassBase<T> { }

                public sealed class ClassLeaf<T> : ClassBase<T>
                    where T : class { }

                [DataContract]
                public sealed class GuidStructHolder
                {
                    [DataMember]
                    public StructBase<Guid>? Item { get; set; }
                }

                [DataContract]
                public sealed class GuidClassHolder
                {
                    [DataMember]
                    public ClassBase<Guid>? Item { get; set; }
                }

                [DataContract]
                public sealed class ForeignOnlyStructHolder
                {
                    [DataMember]
                    public StructBase<ForeignOnlyStruct>? Item { get; set; }
                }

                [DataContract]
                public sealed class ForeignOnlyClassHolder
                {
                    [DataMember]
                    public ClassBase<ForeignOnlyStruct>? Item { get; set; }
                }

                [DataContract]
                public sealed class ForeignBaseClassHolder
                {
                    [DataMember]
                    public ClassBase<ForeignLib.OrphanStruct>? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class ForeignContext : JsonSerializerContext;
            }
            """;

        var compWithForeignCore = CompilationHelper.Create(SOURCE).AddReferences(foreignCoreLibRef, foreignConsumerRef);
        await Assert.That(compWithForeignCore.ObjectType.TypeKind).IsEqualTo(TypeKind.Error);
        var withForeignResult = JsonSerializableRootCollector.Collect(compWithForeignCore);
        await Assert.That(withForeignResult.Contexts[0].Roots).IsEmpty();
        var withForeignErrors = withForeignResult.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(withForeignErrors).Count().IsEqualTo(5);
        foreach (
            var refusedName in new[]
            {
                "GuidStructHolder",
                "GuidClassHolder",
                "ForeignOnlyStructHolder",
                "ForeignOnlyClassHolder",
                "ForeignBaseClassHolder",
            }
        )
        {
            await Assert
                .That(withForeignErrors)
                .Contains(d => d.Message.Contains(refusedName, StringComparison.Ordinal))
                .Because(refusedName);
        }

        const string ORPHAN_SOURCE = """
            using System.Collections;
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [JsonDerivedType(typeof(ClassLeaf<>))]
                public class ClassBase<T> { }

                public sealed class ClassLeaf<T> : ClassBase<T>
                    where T : class { }

                [JsonDerivedType(typeof(EnumerableLeaf<>))]
                public class EnumerableBase<T> { }

                public sealed class EnumerableLeaf<T> : EnumerableBase<T>
                    where T : IEnumerable<object> { }

                public sealed class Outer<T>
                {
                    public sealed class Inner { }

                    public class NestedBase { }
                }

                public sealed class DerivedFromNestedOrphanBase : Outer<ForeignLib.OrphanStruct>.NestedBase { }

                public sealed class DerivedOrphanList : List<ForeignLib.OrphanStruct> { }

                public sealed class OrphanSequence : IEnumerable<ForeignLib.OrphanStruct>
                {
                    public IEnumerator<ForeignLib.OrphanStruct> GetEnumerator() => default!;

                    IEnumerator IEnumerable.GetEnumerator() => default!;
                }

                public interface IConsumer<in T> { }

                public interface IReentrant<T> { }

                public sealed class ReentrantArg<T> : IReentrant<ReentrantArg<ForeignLib.OrphanStruct>> { }

                public sealed class ReentrantOuter<T>
                {
                    public sealed class Node : IReentrant<ReentrantOuter<ForeignLib.OrphanStruct>.Node> { }
                }

                [JsonDerivedType(typeof(ConsumerLeaf<>))]
                public class ConsumerBase<T> { }

                public sealed class ConsumerLeaf<T> : ConsumerBase<T>
                    where T : IConsumer<ForeignLib.OrphanStruct> { }

                [DataContract]
                public sealed class OrphanStructClassHolder
                {
                    [DataMember]
                    public ClassBase<ForeignLib.OrphanStruct>? Item { get; set; }
                }

                [DataContract]
                public sealed class OrphanStructArrayHolder
                {
                    [DataMember]
                    public EnumerableBase<ForeignLib.OrphanStruct[]>? Item { get; set; }
                }

                [DataContract]
                public sealed class OrphanStructListHolder
                {
                    [DataMember]
                    public EnumerableBase<List<ForeignLib.OrphanStruct>>? Item { get; set; }
                }

                [DataContract]
                public sealed class OrphanStructNestedHolder
                {
                    [DataMember]
                    public ClassBase<Outer<ForeignLib.OrphanStruct>.Inner>? Item { get; set; }
                }

                [DataContract]
                public sealed class OrphanStructDerivedListHolder
                {
                    [DataMember]
                    public EnumerableBase<DerivedOrphanList>? Item { get; set; }
                }

                [DataContract]
                public sealed class OrphanStructInterfaceHolder
                {
                    [DataMember]
                    public EnumerableBase<OrphanSequence>? Item { get; set; }
                }

                [DataContract]
                public sealed class OrphanStructConstraintHolder
                {
                    [DataMember]
                    public ConsumerBase<IConsumer<object>>? Item { get; set; }
                }

                [DataContract]
                public sealed class OrphanStructNestedBaseHolder
                {
                    [DataMember]
                    public ClassBase<DerivedFromNestedOrphanBase>? Item { get; set; }
                }

                [DataContract]
                public sealed class OrphanEnumClassHolder
                {
                    [DataMember]
                    public ClassBase<ForeignLib.OrphanEnum>? Item { get; set; }
                }

                [DataContract]
                public sealed class OrphanDelegateClassHolder
                {
                    [DataMember]
                    public ClassBase<ForeignLib.OrphanDelegate>? Item { get; set; }
                }

                [DataContract]
                public sealed class OrphanReentrantArgHolder
                {
                    [DataMember]
                    public ClassBase<ReentrantArg<int>>? Item { get; set; }
                }

                [DataContract]
                public sealed class OrphanReentrantOuterHolder
                {
                    [DataMember]
                    public ClassBase<ReentrantOuter<int>.Node>? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class OrphanContext : JsonSerializerContext;
            }
            """;

        var compWithMissingCore = CompilationHelper.Create(ORPHAN_SOURCE).AddReferences(foreignConsumerRef);
        await Assert.That(compWithMissingCore.ObjectType.TypeKind).IsEqualTo(TypeKind.Class);
        var missingCoreResult = JsonSerializableRootCollector.Collect(compWithMissingCore);
        await Assert.That(missingCoreResult.Contexts[0].Roots).IsEmpty();
        var missingCoreErrors = missingCoreResult.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        var expectedOrphanHolders = new[]
        {
            "OrphanStructClassHolder",
            "OrphanStructArrayHolder",
            "OrphanStructListHolder",
            "OrphanStructNestedHolder",
            "OrphanStructNestedBaseHolder",
            "OrphanStructDerivedListHolder",
            "OrphanStructInterfaceHolder",
            "OrphanStructConstraintHolder",
            "OrphanEnumClassHolder",
            "OrphanDelegateClassHolder",
            "OrphanReentrantArgHolder",
            "OrphanReentrantOuterHolder",
        };
        await Assert.That(missingCoreErrors).Count().IsEqualTo(expectedOrphanHolders.Length);
        foreach (var refusedName in expectedOrphanHolders)
        {
            await Assert
                .That(missingCoreErrors)
                .Contains(d => d.Message.Contains(refusedName, StringComparison.Ordinal))
                .Because(refusedName);
        }
    }

    [Test]
    public async Task Generic_constraints_allow_source_class_with_generator_supplied_base()
    {
        const string SOURCE = """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [JsonDerivedType(typeof(ClassLeaf<>))]
                public class ClassBase<T> { }

                public sealed class ClassLeaf<T> : ClassBase<T>
                    where T : class { }

                [JsonDerivedType(typeof(StructLeaf<>))]
                public class StructBase<T> { }

                public sealed class StructLeaf<T> : StructBase<T>
                    where T : struct { }

                public partial class SourceWithGeneratedBase : GeneratedBase { }

                public sealed class SourceChildOfGeneratedBase : SourceWithGeneratedBase { }

                public partial class GenericSourceWithGeneratedBase<T> : GeneratedBase { }

                [DataContract]
                public sealed class SourceClassHolder
                {
                    [DataMember]
                    public ClassBase<SourceWithGeneratedBase>? Item { get; set; }
                }

                [DataContract]
                public sealed class SourceChildClassHolder
                {
                    [DataMember]
                    public ClassBase<SourceChildOfGeneratedBase>? Item { get; set; }
                }

                [DataContract]
                public sealed class GenericSourceClassHolder
                {
                    [DataMember]
                    public ClassBase<GenericSourceWithGeneratedBase<int>>? Item { get; set; }
                }

                [DataContract]
                public sealed class SourceStructRejectedHolder
                {
                    [DataMember]
                    public StructBase<SourceWithGeneratedBase>? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class GeneratedBaseContext : JsonSerializerContext;
            }
            """;

        var comp = CompilationHelper.Create(SOURCE);
        var accepted = new[]
        {
            "Tests.SourceClassHolder",
            "Tests.SourceChildClassHolder",
            "Tests.GenericSourceClassHolder",
        };
        var refused = new[] { "Tests.SourceStructRejectedHolder" };

        var attributeResult = JsonSerializableRootCollector.Collect(comp);
        var attributeErrors = attributeResult.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(attributeErrors).Count().IsEqualTo(refused.Length);
        var attributeRoots = attributeResult.Contexts[0].RootTypeDisplayNames;
        foreach (var name in accepted)
        {
            await Assert.That(attributeRoots).Contains($"global::{name}").Because(name);
        }

        foreach (var name in refused)
        {
            var shortName = name[(name.LastIndexOf('.') + 1)..];
            await Assert.That(attributeErrors).Contains(d => d.Message.Contains(shortName)).Because(name);
            await Assert.That(attributeRoots).DoesNotContain($"global::{name}").Because(name);
        }

        foreach (var name in accepted)
        {
            var holder = comp.GetTypeByMetadataName(name)!;
            var result = JsonSerializableRootCollector.Collect(comp, [holder]);
            await Assert.That(result.Diagnostics).IsEmpty().Because(name);
            await Assert.That(result.Contexts[0].RootTypeDisplayNames).Contains($"global::{name}").Because(name);
        }

        foreach (var name in refused)
        {
            var holder = comp.GetTypeByMetadataName(name)!;
            var result = JsonSerializableRootCollector.Collect(comp, [holder]);
            await Assert.That(result.Diagnostics.Where(d => d.Id == "OSJ0010")).HasSingleItem().Because(name);
            await Assert.That(result.Contexts[0].Roots).IsEmpty().Because(name);
        }
    }

    [Test]
    public async Task Generic_constraints_allow_metadata_type_with_missing_non_corelib_base()
    {
        const string MISSING_BASE_SOURCE = """
            namespace MissingLib
            {
                public class MissingBase { }
            }
            """;

        var missingBaseComp = CompilationHelper.Create(MISSING_BASE_SOURCE).WithAssemblyName("MissingBaseLib");
        using var missingBaseStream = new MemoryStream();
        await Assert.That(missingBaseComp.Emit(missingBaseStream).Success).IsTrue();
        var missingBaseRef = MetadataReference.CreateFromImage(missingBaseStream.ToArray());

        const string MIDDLE_SOURCE = """
            namespace MiddleLib
            {
                public sealed class DerivedFromMissing : MissingLib.MissingBase { }
            }
            """;

        var middleComp = CompilationHelper
            .Create(MIDDLE_SOURCE)
            .WithAssemblyName("MiddleLib")
            .AddReferences(missingBaseRef);
        using var middleStream = new MemoryStream();
        await Assert.That(middleComp.Emit(middleStream).Success).IsTrue();
        var middleRef = MetadataReference.CreateFromImage(middleStream.ToArray());

        const string SOURCE = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [JsonDerivedType(typeof(ClassLeaf<>))]
                public class ClassBase<T> { }

                public sealed class ClassLeaf<T> : ClassBase<T>
                    where T : class { }

                public interface IHandler<T> { }

                public sealed class DtoWithHandler : IHandler<MiddleLib.DerivedFromMissing> { }

                [DataContract]
                public sealed class DirectMissingBaseHolder
                {
                    [DataMember]
                    public ClassBase<MiddleLib.DerivedFromMissing>? Item { get; set; }
                }

                [DataContract]
                public sealed class InterfaceMissingBaseHolder
                {
                    [DataMember]
                    public ClassBase<DtoWithHandler>? Item { get; set; }
                }

                [DataContract]
                public sealed class ListMissingBaseHolder
                {
                    [DataMember]
                    public ClassBase<List<MiddleLib.DerivedFromMissing>>? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class MissingBaseContext : JsonSerializerContext;
            }
            """;

        var comp = CompilationHelper.Create(SOURCE).AddReferences(middleRef);
        var derived = comp.GetTypeByMetadataName("MiddleLib.DerivedFromMissing")!;
        await Assert.That(derived.BaseType is IErrorTypeSymbol { CandidateSymbols.IsEmpty: true }).IsTrue();

        var expectedHolders = new[]
        {
            "Tests.DirectMissingBaseHolder",
            "Tests.InterfaceMissingBaseHolder",
            "Tests.ListMissingBaseHolder",
        };

        var attributeResult = JsonSerializableRootCollector.Collect(comp);
        await Assert.That(attributeResult.Diagnostics).IsEmpty();
        var attributeRoots = attributeResult.Contexts[0].RootTypeDisplayNames;
        foreach (var name in expectedHolders)
        {
            await Assert.That(attributeRoots).Contains($"global::{name}").Because(name);
        }

        foreach (var name in expectedHolders)
        {
            var holder = comp.GetTypeByMetadataName(name)!;
            var result = JsonSerializableRootCollector.Collect(comp, [holder]);
            await Assert.That(result.Diagnostics).IsEmpty().Because(name);
            await Assert.That(result.Contexts[0].RootTypeDisplayNames).Contains($"global::{name}").Because(name);
        }
    }

    [Test]
    public async Task Generic_constraints_handle_self_expanding_types_cycles_and_foreign_corelib_node_cap()
    {
        const string ACCEPTED_SOURCE = """
            using System;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [JsonDerivedType(typeof(ClassLeaf<>))]
                public class ClassBase<T> { }

                public sealed class ClassLeaf<T> : ClassBase<T>
                    where T : class { }

                public sealed class ExpandingInterfaceNode<T>
                    : IEquatable<ExpandingInterfaceNode<ExpandingInterfaceNode<T>>>
                {
                    public bool Equals(ExpandingInterfaceNode<ExpandingInterfaceNode<T>>? other) => false;
                }

                public class ExpandingBaseWrap<T> { }

                public sealed class ExpandingBaseNode<T>
                    : ExpandingBaseWrap<ExpandingBaseNode<ExpandingBaseNode<T>>> { }

                public interface ISelfCycle<T> { }

                public sealed class SelfCycleNode : ISelfCycle<SelfCycleNode> { }

                [DataContract]
                public sealed class ExpandingInterfaceHolder
                {
                    [DataMember]
                    public ClassBase<ExpandingInterfaceNode<int>>? Item { get; set; }
                }

                [DataContract]
                public sealed class ExpandingBaseHolder
                {
                    [DataMember]
                    public ClassBase<ExpandingBaseNode<int>>? Item { get; set; }
                }

                [DataContract]
                public sealed class SelfCycleHolder
                {
                    [DataMember]
                    public ClassBase<SelfCycleNode>? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class SelfExpandingContext : JsonSerializerContext;
            }
            """;

        var acceptedComp = CompilationHelper.Create(ACCEPTED_SOURCE);
        var acceptedHolders = new[]
        {
            "Tests.ExpandingInterfaceHolder",
            "Tests.ExpandingBaseHolder",
            "Tests.SelfCycleHolder",
        };

        var attributeAccepted = JsonSerializableRootCollector.Collect(acceptedComp);
        await Assert.That(attributeAccepted.Diagnostics).IsEmpty();
        var acceptedRoots = attributeAccepted.Contexts[0].RootTypeDisplayNames;
        foreach (var name in acceptedHolders)
        {
            await Assert.That(acceptedRoots).Contains($"global::{name}").Because(name);
        }

        foreach (var name in acceptedHolders)
        {
            var holder = acceptedComp.GetTypeByMetadataName(name)!;
            var result = JsonSerializableRootCollector.Collect(acceptedComp, [holder]);
            await Assert.That(result.Diagnostics).IsEmpty().Because(name);
            await Assert.That(result.Contexts[0].RootTypeDisplayNames).Contains($"global::{name}").Because(name);
        }

        var interfaceDecls = string.Join(
            "\n",
            Enumerable.Range(0, 260).Select(i => $"    public interface I{i} {{ }}")
        );
        var interfaceList = string.Join(", ", Enumerable.Range(0, 260).Select(i => $"I{i}"));
        var wideSource = $$"""
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                [JsonDerivedType(typeof(ClassLeaf<>))]
                public class ClassBase<T> { }

                public sealed class ClassLeaf<T> : ClassBase<T>
                    where T : class { }

            {{interfaceDecls}}

                public sealed class WideInterfaceDto : {{interfaceList}} { }

                [DataContract]
                public sealed class WideInterfaceHolder
                {
                    [DataMember]
                    public ClassBase<WideInterfaceDto>? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class WideContext : JsonSerializerContext;
            }
            """;

        var wideComp = CompilationHelper.Create(wideSource);
        var wideAttributeResult = JsonSerializableRootCollector.Collect(wideComp);
        await Assert.That(wideAttributeResult.Contexts[0].Roots).IsEmpty();
        var wideAttributeErrors = wideAttributeResult.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(wideAttributeErrors).HasSingleItem();
        await Assert.That(wideAttributeErrors[0].Message).Contains("node limit (256)", StringComparison.Ordinal);

        var wideHolder = wideComp.GetTypeByMetadataName("Tests.WideInterfaceHolder")!;
        var wideExplicitResult = JsonSerializableRootCollector.Collect(wideComp, [wideHolder]);
        await Assert.That(wideExplicitResult.Contexts[0].Roots).IsEmpty();
        var wideExplicitErrors = wideExplicitResult.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(wideExplicitErrors).HasSingleItem();
        await Assert.That(wideExplicitErrors[0].Message).Contains("node limit (256)", StringComparison.Ordinal);
    }

    [Test]
    public async Task Generic_constraints_report_ambiguous_expansion_limit_OSJ0010()
    {
        const string DUP_ITEM_SOURCE = """
            namespace Dup
            {
                public sealed class Item { }
            }
            """;

        var dupAComp = CompilationHelper.Create(DUP_ITEM_SOURCE).WithAssemblyName("DupA");
        using var dupAStream = new MemoryStream();
        await Assert.That(dupAComp.Emit(dupAStream).Success).IsTrue();

        var dupBComp = CompilationHelper.Create(DUP_ITEM_SOURCE).WithAssemblyName("DupB");
        using var dupBStream = new MemoryStream();
        await Assert.That(dupBComp.Emit(dupBStream).Success).IsTrue();

        const string SOURCE = """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Tests
            {
                public interface ISix<T1, T2, T3, T4, T5, T6> { }

                [JsonDerivedType(typeof(SixLeaf<,,,,,>))]
                public class SixBase<T1, T2, T3, T4, T5, T6> { }

                public sealed class SixLeaf<T1, T2, T3, T4, T5, T6> : SixBase<T1, T2, T3, T4, T5, T6>
                    where T1 : ISix<T1, T2, T3, T4, T5, T6> { }

                [DataContract]
                public sealed class ExpansionLimitHolder
                {
                    [DataMember]
                    public SixBase<Dup.Item, Dup.Item, Dup.Item, Dup.Item, Dup.Item, Dup.Item>? Item { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class ExpansionLimitContext : JsonSerializerContext;
            }
            """;

        var comp = CompilationHelper
            .Create(SOURCE)
            .AddReferences(
                MetadataReference.CreateFromImage(dupAStream.ToArray()),
                MetadataReference.CreateFromImage(dupBStream.ToArray())
            );

        var discoveredResult = JsonSerializableRootCollector.Collect(comp);
        var discoveredErrors = discoveredResult.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(discoveredErrors).HasSingleItem();
        await Assert
            .That(discoveredErrors[0].Message)
            .Contains("the ambiguous type-expansion limit (32)", StringComparison.Ordinal);
        await Assert.That(discoveredResult.Contexts[0].Roots).IsEmpty();

        var holder = comp.GetTypeByMetadataName("Tests.ExpansionLimitHolder")!;
        var explicitResult = JsonSerializableRootCollector.Collect(comp, [holder]);
        var explicitErrors = explicitResult.Diagnostics.Where(d => d.Id == "OSJ0010").ToList();
        await Assert.That(explicitErrors).HasSingleItem();
        await Assert
            .That(explicitErrors[0].Message)
            .Contains("the ambiguous type-expansion limit (32)", StringComparison.Ordinal);
        await Assert.That(explicitResult.Contexts[0].Roots).IsEmpty();
    }

    [Test]
    [Arguments("[JsonDerivedType(typeof(BadLeaf<>))]\n                [JsonDerivedType(typeof(UploadLeaf<>))]")]
    [Arguments("[JsonDerivedType(typeof(UploadLeaf<>))]\n                [JsonDerivedType(typeof(BadLeaf<>))]")]
    public async Task Explicit_JsonDerivedType_framework_sibling_wins_over_unresolvable_sibling_in_any_order(
        string attributes
    )
    {
        var source = $$"""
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
                {{attributes}}
                public class SiblingBase<T> { }

                public sealed class BadLeaf<U> : SiblingBase<U>
                    where U : struct { }

                public sealed class UploadLeaf<T> : SiblingBase<T>
                {
                    [DataMember]
                    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
                }

                [DataContract]
                public sealed class SiblingHolder
                {
                    [DataMember]
                    public SiblingBase<string>? Item { get; set; }
                }

                [DataContract]
                public sealed class KeepAliveDto
                {
                    [DataMember]
                    public int Id { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class SiblingContext : JsonSerializerContext;
            }
            """;

        var comp = CompilationHelper.Create(source);
        var result = JsonSerializableRootCollector.Collect(comp);
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert
            .That(result.Contexts[0].RootTypeDisplayNames)
            .IsEquivalentTo(new[] { "global::Tests.KeepAliveDto" });
    }

    [Test]
    [Arguments(
        """
            public sealed class BadLeaf<U> : InferredBase<U>
                where U : struct { }

            public sealed class UploadLeaf<T> : InferredBase<T>
            {
                [DataMember]
                public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
            }
            """
    )]
    [Arguments(
        """
            public sealed class UploadLeaf<T> : InferredBase<T>
            {
                [DataMember]
                public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
            }

            public sealed class BadLeaf<U> : InferredBase<U>
                where U : struct { }
            """
    )]
    public async Task Inferred_closed_hierarchy_framework_leaf_wins_over_unresolvable_leaf_in_any_order(string leaves)
    {
        var source = $$"""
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
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class InferredBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                {{leaves}}

                [DataContract]
                public sealed class InferredHolder
                {
                    [DataMember]
                    public InferredBase<string>? Item { get; set; }
                }

                [DataContract]
                public sealed class KeepAliveDto
                {
                    [DataMember]
                    public int Id { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class InferredContext : JsonSerializerContext;
            }
            """;

        var comp = CompilationHelper.Create(source);
        var result = JsonSerializableRootCollector.Collect(comp);
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert
            .That(result.Contexts[0].RootTypeDisplayNames)
            .IsEquivalentTo(new[] { "global::Tests.KeepAliveDto" });
    }

    [Test]
    [Arguments("UnresolvableMemberHolder", "Microsoft.AspNetCore.Http.IFormFile")]
    [Arguments("Microsoft.AspNetCore.Http.IFormFile", "UnresolvableMemberHolder")]
    public async Task Ambiguous_dictionary_framework_side_wins_over_unresolvable_side_in_either_position(
        string keyType,
        string valueType
    )
    {
        const string DUP_DICT_SOURCE = """
            namespace System.Collections.Generic
            {
                public sealed class Dictionary<TKey, TValue> { }
            }
            """;

        var dupDictComp = CompilationHelper.Create(DUP_DICT_SOURCE).WithAssemblyName("DupDictionary");
        using var dupDictStream = new MemoryStream();
        await Assert.That(dupDictComp.Emit(dupDictStream).Success).IsTrue();

        var source = $$"""
            using System.Collections.Generic;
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
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class StructConstraintBase<T>
                {
                    [DataMember]
                    public int Kind { get; set; }
                }

                public sealed class StructConstraintLeaf<U> : StructConstraintBase<U>
                    where U : struct { }

                public sealed class UnresolvableMemberHolder
                {
                    [DataMember]
                    public StructConstraintBase<string>? Inner { get; set; }
                }

                [DataContract]
                public sealed class AmbiguousDictHolder
                {
                    [DataMember]
                    public Dictionary<{{keyType}}, {{valueType}}> Map { get; set; } = default!;
                }

                [DataContract]
                public sealed class KeepAliveDto
                {
                    [DataMember]
                    public int Id { get; set; }
                }

                [OpenJsonSerializerContext]
                public partial class AmbiguousDictContext : JsonSerializerContext;
            }
            """;

        var comp = CompilationHelper
            .Create(source)
            .AddReferences(MetadataReference.CreateFromImage(dupDictStream.ToArray()));
        var dictHolder = comp.GetTypeByMetadataName("Tests.AmbiguousDictHolder")!;
        var mapType = dictHolder.GetMembers("Map").OfType<IPropertySymbol>().Single().Type;
        await Assert.That(mapType is IErrorTypeSymbol { CandidateReason: CandidateReason.Ambiguous }).IsTrue();

        var result = JsonSerializableRootCollector.Collect(comp);
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert
            .That(result.Contexts[0].RootTypeDisplayNames)
            .IsEquivalentTo(new[] { "global::Tests.KeepAliveDto" });
    }
}
