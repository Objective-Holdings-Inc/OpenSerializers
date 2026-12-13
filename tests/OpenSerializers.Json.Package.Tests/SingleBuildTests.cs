// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace OpenSerializers.Json.Package.Tests;

/// <summary>
/// Package acceptance: one shared pack per class (not per test) and sequential
/// execution so concurrent packs cannot lock Tasks/bin outputs on CI.
/// </summary>
[ClassDataSource<PackageFeedFixture>(Shared = SharedType.PerTestSession)]
[NotInParallel]
public sealed class SingleBuildTests
{
    private readonly PackageFeedFixture _feed;

    public SingleBuildTests(PackageFeedFixture feed) => _feed = feed;

    [Test]
    public async Task The_consumer_config_maps_the_package_ids_of_this_repository_to_the_local_feed_only()
    {
        var consumer = _feed.CreateConsumer("ConsumerSourceMapping");

        var config = XDocument.Load(Path.Combine(consumer, "NuGet.Config"));
        var patterns = config
            .Descendants("packageSourceMapping")
            .Single()
            .Elements("packageSource")
            .ToDictionary(
                source => (string)source.Attribute("key")!,
                source => source.Elements("package").Select(package => (string)package.Attribute("pattern")!).ToArray()
            );

        await Assert.That(patterns["local"]).IsEquivalentTo(new[] { "OpenSerializers.*" });
        await Assert.That(patterns["nuget.org"]).IsEquivalentTo(new[] { "*" });
    }

    [Test]
    public async Task Pack_consume_and_single_build_includes_datacontract_roots()
    {
        var consumer = _feed.CreateConsumer("Consumer");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Consumer;

            [DataContract]
            public sealed class FooDto
            {
                [DataMember]
                public required string Name { get; init; }

                [DataMember]
                public FooDto[]? Related { get; init; }

                [DataMember]
                public List<FooDto>? Children { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class ConsumerJsonContext : JsonSerializerContext;
            """,
            program: """
            using System.Text.Json;
            using Consumer;

            var options = new JsonSerializerOptions { TypeInfoResolver = ConsumerJsonContext.Default };
            if (options.GetTypeInfo(typeof(FooDto)) is null) throw new Exception("FooDto missing");
            if (options.GetTypeInfo(typeof(FooDto[])) is null) throw new Exception("FooDto[] missing");
            if (options.GetTypeInfo(typeof(List<FooDto>)) is null) throw new Exception("List<FooDto> missing");
            var json = JsonSerializer.Serialize(new FooDto { Name = "x" }, options);
            _ = JsonSerializer.Deserialize<FooDto>(json, options);
            Console.WriteLine("ok");
            """
        );

        var build1 = _feed.Dotnet(consumer, "build --nologo");
        await Assert.That(build1.ExitCode).IsEqualTo(0).Because(build1.Output);
        await Assert.That(build1.Output).DoesNotContain("SYSLIB1031");

        var generated = Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories);
        await Assert.That(generated).IsNotEmpty().Because("generated OpenJson file should exist after one build");
        var generatedText = File.ReadAllText(generated[0]);
        await Assert.That(generatedText).Contains("FooDto");
        await Assert.That(generatedText).Contains("TypeInfoPropertyName = \"ListOf_");

        var runResult = _feed.Dotnet(consumer, "run --no-build --nologo");
        await Assert.That(runResult.ExitCode).IsEqualTo(0).Because(runResult.Output);

        File.AppendAllText(
            Path.Combine(consumer, "Models.cs"),
            """

            [DataContract]
            public sealed class BarDto
            {
                [DataMember]
                public required int Value { get; init; }
            }
            """
        );
        var rebuild = _feed.Dotnet(consumer, "build --nologo");
        await Assert.That(rebuild.ExitCode).IsEqualTo(0).Because(rebuild.Output);
        var generated2 = Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories);
        await Assert.That(File.ReadAllText(generated2.Single())).Contains("BarDto");
    }

    [Test]
    public async Task ListStarDto_with_EmitList_builds_without_SYSLIB1031()
    {
        var consumer = _feed.CreateConsumer("ConsumerList");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Consumer;

            [DataContract]
            public sealed record MoneyDetailsDto
            {
                [DataMember] public required string Id { get; init; }
            }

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
            [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
            public partial class AppJsonSerializerContext : JsonSerializerContext;
            """,
            program: """
            using System.Text.Json;
            using Consumer;

            var options = new JsonSerializerOptions { TypeInfoResolver = AppJsonSerializerContext.Default };
            if (options.GetTypeInfo(typeof(ListMoneyDetailsDto)) is null) throw new Exception("ListMoneyDetailsDto missing");
            if (options.GetTypeInfo(typeof(ListOrderDto)) is null) throw new Exception("ListOrderDto missing");
            if (options.GetTypeInfo(typeof(MoneyDetailsDto)) is null) throw new Exception("MoneyDetailsDto missing");
            if (options.GetTypeInfo(typeof(List<MoneyDetailsDto>)) is null) throw new Exception("List<MoneyDetailsDto> missing");
            if (options.GetTypeInfo(typeof(MoneyDetailsDto[])) is null) throw new Exception("MoneyDetailsDto[] missing");

            var payload = new ListMoneyDetailsDto
            {
                Items = [new MoneyDetailsDto { Id = "1" }],
                More = [new MoneyDetailsDto { Id = "2" }],
            };
            var json = JsonSerializer.Serialize(payload, options);
            _ = JsonSerializer.Deserialize<ListMoneyDetailsDto>(json, options);
            Console.WriteLine("ok-list");
            """
        );

        var build = _feed.Dotnet(consumer, "build --nologo");
        await Assert.That(build.ExitCode).IsEqualTo(0).Because(build.Output);
        await Assert.That(build.Output).DoesNotContain("SYSLIB1031");
        await Assert.That(build.Output).DoesNotContain("error CS");

        var generated = Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories).Single();
        var text = File.ReadAllText(generated);
        await Assert.That(text).Contains("ListMoneyDetailsDto");
        await Assert.That(text).Contains("TypeInfoPropertyName = \"ListOf_");
        await Assert.That(text).Contains("[JsonSerializable(typeof(global::Consumer.ListMoneyDetailsDto))]");

        var runResult = _feed.Dotnet(consumer, "run --no-build --nologo");
        await Assert.That(runResult.ExitCode).IsEqualTo(0).Because(runResult.Output);
    }

    [Test]
    public async Task ImplicitUsings_discovers_IReadOnlyList_members_without_file_using()
    {
        var consumer = _feed.CreateConsumer("ConsumerImplicitUsings");
        WriteModelsAndProgram(
            consumer,
            models: """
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
            """,
            program: """
            using System.Text.Json;
            using Consumer;

            var options = new JsonSerializerOptions { TypeInfoResolver = ConsumerJsonContext.Default };
            if (options.GetTypeInfo(typeof(ParentDto)) is null) throw new Exception("ParentDto missing");
            if (options.GetTypeInfo(typeof(List<ChildDto>)) is null) throw new Exception("List<ChildDto> missing");
            if (options.GetTypeInfo(typeof(IReadOnlyList<string>)) is null) throw new Exception("IReadOnlyList<string> missing");
            var json = JsonSerializer.Serialize(
                new ParentDto { Title = "t", Children = [new ChildDto { Name = "c" }], Tags = ["a"] },
                options);
            _ = JsonSerializer.Deserialize<ParentDto>(json, options);
            Console.WriteLine("ok-implicit");
            """
        );

        var build = _feed.Dotnet(consumer, "build --nologo");
        await Assert.That(build.ExitCode).IsEqualTo(0).Because(build.Output);
        var generated = Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories).Single();
        var text = File.ReadAllText(generated);
        await Assert.That(text).Contains("List<");
        await Assert.That(text).Contains("IReadOnlyList");
        var runResult = _feed.Dotnet(consumer, "run --no-build --nologo");
        await Assert.That(runResult.ExitCode).IsEqualTo(0).Because(runResult.Output);
    }

    [Test]
    public async Task Generic_dto_inheritance_emits_OSJ0009_and_does_not_fail_discovery()
    {
        var consumer = _feed.CreateConsumer("ConsumerGeneric");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System;
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Consumer;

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
            public partial class AppJsonSerializerContext : JsonSerializerContext;
            """,
            program: """
            using System.Text.Json;
            using Consumer;

            var options = new JsonSerializerOptions { TypeInfoResolver = AppJsonSerializerContext.Default };
            if (options.GetTypeInfo(typeof(HolderDto)) is null) throw new Exception("HolderDto missing");
            Console.WriteLine("ok-generic");
            """
        );

        var build = _feed.Dotnet(consumer, "build --nologo");
        // Discovery must surface OSJ0009 rather than only a cryptic STJ CS0102.
        await Assert.That(build.Output).Contains("OSJ0009").Because(build.Output);

        var generated = Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories);
        await Assert.That(generated).IsNotEmpty().Because(build.Output);
        var text = File.ReadAllText(generated[0]);
        await Assert.That(text).Contains("QueryGroupResultDto");
        await Assert.That(text).Contains("QuerySubGroupResultDto");
        await Assert.That(text).Contains("HolderDto");
    }

    [Test]
    public async Task Stamp_without_generated_sources_incremental_build_regenerates()
    {
        var consumer = _feed.CreateConsumer("ConsumerStampSkip");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Consumer;

            [DataContract]
            public sealed class FooDto
            {
                [DataMember]
                public required string Name { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class ConsumerJsonContext : JsonSerializerContext;
            """,
            program: """
            using System.Text.Json;
            using Consumer;

            var options = new JsonSerializerOptions { TypeInfoResolver = ConsumerJsonContext.Default };
            if (options.GetTypeInfo(typeof(FooDto)) is null) throw new Exception("FooDto missing");
            Console.WriteLine("ok-stamp");
            """
        );

        var build1 = _feed.Dotnet(consumer, "build --nologo");
        await Assert.That(build1.ExitCode).IsEqualTo(0).Because(build1.Output);

        var generated = Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories);
        await Assert.That(generated).IsNotEmpty().Because("generated OpenJson file should exist after first build");
        var stamps = Directory.GetFiles(consumer, "stamp.openjson", SearchOption.AllDirectories);
        await Assert.That(stamps).IsNotEmpty().Because("stamp.openjson should exist after first build");

        foreach (var path in generated)
        {
            File.Delete(path);
        }

        await Assert.That(Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories)).IsEmpty();
        await Assert.That(File.Exists(stamps[0])).IsTrue().Because("stamp must remain so this is an incremental skip");

        var incremental = _feed.Dotnet(consumer, "build --nologo");
        await Assert.That(incremental.ExitCode).IsEqualTo(0).Because(incremental.Output);
        await Assert.That(incremental.Output).DoesNotContain("CS0534");
        await Assert.That(incremental.Output).DoesNotContain("error CS");

        await Assert
            .That(Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories))
            .IsNotEmpty()
            .Because("incremental build must regenerate *.OpenJson.g.cs when stamp is stale");
        await Assert
            .That(
                File.ReadAllText(Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories).Single())
            )
            .Contains("FooDto");
    }

    [Test]
    public async Task Second_build_skips_generation_and_CoreCompile()
    {
        var consumer = _feed.CreateConsumer("ConsumerIncremental");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Consumer;

            [DataContract]
            public sealed class FooDto
            {
                [DataMember]
                public required string Name { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class ConsumerJsonContext : JsonSerializerContext;
            """,
            program: """
            using System.Text.Json;
            using Consumer;

            var options = new JsonSerializerOptions { TypeInfoResolver = ConsumerJsonContext.Default };
            if (options.GetTypeInfo(typeof(FooDto)) is null) throw new Exception("FooDto missing");
            Console.WriteLine("ok-incremental");
            """
        );

        var build1 = _feed.Dotnet(consumer, "build --nologo");
        await Assert.That(build1.ExitCode).IsEqualTo(0).Because(build1.Output);

        var stamp = await Assert
            .That(Directory.GetFiles(consumer, "stamp.openjson", SearchOption.AllDirectories))
            .HasSingleItem();
        var generated = await Assert
            .That(Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories))
            .HasSingleItem();
        var dll = await Assert
            .That(Directory.GetFiles(Path.Combine(consumer, "bin"), "Consumer.dll", SearchOption.AllDirectories))
            .HasSingleItem();

        var stampTime = File.GetLastWriteTimeUtc(stamp);
        var generatedTime = File.GetLastWriteTimeUtc(generated);
        var dllTime = File.GetLastWriteTimeUtc(dll);

        const string SKIP_GENERATE =
            "Skipping target \"OpenJson_GenerateContexts\" because all output files are up-to-date";

        var incremental = _feed.Dotnet(consumer, "build -v:n --nologo");
        await Assert.That(incremental.ExitCode).IsEqualTo(0).Because(incremental.Output);
        await Assert.That(incremental.Output).Contains(SKIP_GENERATE).Because(incremental.Output);
        await Assert
            .That(incremental.Output)
            .Contains("Skipping target \"CoreCompile\" because all output files are up-to-date")
            .Because(incremental.Output);

        await Assert.That(File.GetLastWriteTimeUtc(stamp)).IsEqualTo(stampTime);
        await Assert.That(File.GetLastWriteTimeUtc(generated)).IsEqualTo(generatedTime);
        await Assert.That(File.GetLastWriteTimeUtc(dll)).IsEqualTo(dllTime);

        File.AppendAllText(Path.Combine(consumer, "Models.cs"), "\n// touch for rediscovery\n");
        var afterTouch = _feed.Dotnet(consumer, "build -v:n --nologo");
        await Assert.That(afterTouch.ExitCode).IsEqualTo(0).Because(afterTouch.Output);
        await Assert.That(afterTouch.Output).DoesNotContain(SKIP_GENERATE).Because(afterTouch.Output);
    }

    [Test]
    public async Task Removing_a_compile_item_reruns_generation()
    {
        var consumer = _feed.CreateConsumer("ConsumerRemoveDto");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Consumer;

            [DataContract]
            public sealed class FooDto
            {
                [DataMember]
                public required string Name { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class ConsumerJsonContext : JsonSerializerContext;
            """,
            program: """
            Console.WriteLine("ok-remove");
            """
        );
        File.WriteAllText(
            Path.Combine(consumer, "BarDto.cs"),
            """
            using System.Runtime.Serialization;

            namespace Consumer;

            [DataContract]
            public sealed class BarDto
            {
                [DataMember]
                public required string Name { get; init; }
            }
            """
        );

        var build1 = _feed.Dotnet(consumer, "build --nologo");
        await Assert.That(build1.ExitCode).IsEqualTo(0).Because(build1.Output);
        var generatedWithBar = await Assert
            .That(Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories))
            .HasSingleItem();
        await Assert.That(File.ReadAllText(generatedWithBar)).Contains("BarDto");

        File.Delete(Path.Combine(consumer, "BarDto.cs"));
        const string SKIP_GENERATE =
            "Skipping target \"OpenJson_GenerateContexts\" because all output files are up-to-date";
        var afterDelete = _feed.Dotnet(consumer, "build -v:n --nologo");
        await Assert.That(afterDelete.ExitCode).IsEqualTo(0).Because(afterDelete.Output);
        await Assert.That(afterDelete.Output).DoesNotContain(SKIP_GENERATE).Because(afterDelete.Output);
        var generatedWithoutBar = await Assert
            .That(Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories))
            .HasSingleItem();
        await Assert.That(File.ReadAllText(generatedWithoutBar)).DoesNotContain("BarDto");
    }

    [Test]
    public async Task Changing_emit_option_reruns_generation()
    {
        var consumer = _feed.CreateConsumer("ConsumerEmitOption");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Consumer;

            [DataContract]
            public sealed class FooDto
            {
                [DataMember]
                public required string Name { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class ConsumerJsonContext : JsonSerializerContext;
            """,
            program: """
            Console.WriteLine("ok-option");
            """
        );

        var build1 = _feed.Dotnet(consumer, "build --nologo");
        await Assert.That(build1.ExitCode).IsEqualTo(0).Because(build1.Output);

        const string SKIP_GENERATE =
            "Skipping target \"OpenJson_GenerateContexts\" because all output files are up-to-date";
        var afterOption = _feed.Dotnet(consumer, "build -v:n --nologo -p:OpenJsonEmitArrays=false");
        await Assert.That(afterOption.ExitCode).IsEqualTo(0).Because(afterOption.Output);
        await Assert.That(afterOption.Output).DoesNotContain(SKIP_GENERATE).Because(afterOption.Output);
    }

    [Test]
    public async Task Transitive_dependent_without_context_skips_generation_on_second_build()
    {
        var root = _feed.CreateConsumer("ConsumerGraph");
        var lib = Path.Combine(root, "Lib");
        var app = Path.Combine(root, "App");
        Directory.CreateDirectory(lib);
        Directory.CreateDirectory(app);

        File.WriteAllText(
            Path.Combine(lib, "Lib.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="OpenSerializers.Json" Version="{_feed.PackageVersion}" />
              </ItemGroup>
            </Project>
            """
        );
        WriteModelsAndProgram(
            lib,
            models: """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Lib;

            [DataContract]
            public sealed class FooDto
            {
                [DataMember]
                public required string Name { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class LibJsonContext : JsonSerializerContext;
            """,
            program: """
            namespace Lib;
            public static class LibMarker
            {
                public static string Ok => "lib";
            }
            """
        );

        File.WriteAllText(
            Path.Combine(app, "App.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\Lib\Lib.csproj" />
              </ItemGroup>
            </Project>
            """
        );
        File.WriteAllText(
            Path.Combine(app, "Program.cs"),
            """
            using Lib;
            Console.WriteLine(LibMarker.Ok);
            """
        );

        var build1 = _feed.Dotnet(app, "build --nologo");
        await Assert.That(build1.ExitCode).IsEqualTo(0).Because(build1.Output);

        var libStamp = await Assert
            .That(Directory.GetFiles(lib, "stamp.openjson", SearchOption.AllDirectories))
            .HasSingleItem();
        var appStamps = Directory.GetFiles(app, "stamp.openjson", SearchOption.AllDirectories);
        await Assert
            .That(appStamps)
            .HasSingleItem()
            .Because("App must write stamp.openjson even without a serializer context");
        var appStamp = appStamps[0];
        var libDll = await Assert
            .That(Directory.GetFiles(Path.Combine(lib, "bin"), "Lib.dll", SearchOption.AllDirectories))
            .HasSingleItem();
        var appDll = await Assert
            .That(Directory.GetFiles(Path.Combine(app, "bin"), "App.dll", SearchOption.AllDirectories))
            .HasSingleItem();

        var libStampTime = File.GetLastWriteTimeUtc(libStamp);
        var libDllTime = File.GetLastWriteTimeUtc(libDll);
        var appStampTime = File.GetLastWriteTimeUtc(appStamp);
        var appDllTime = File.GetLastWriteTimeUtc(appDll);

        var incremental = _feed.Dotnet(app, "build -v:n --nologo");
        await Assert.That(incremental.ExitCode).IsEqualTo(0).Because(incremental.Output);
        await Assert
            .That(incremental.Output)
            .Contains("Skipping target \"OpenJson_GenerateContexts\" because all output files are up-to-date")
            .Because(incremental.Output);
        await Assert
            .That(incremental.Output)
            .Contains("Skipping target \"CoreCompile\" because all output files are up-to-date")
            .Because(incremental.Output);

        await Assert.That(File.GetLastWriteTimeUtc(libStamp)).IsEqualTo(libStampTime);
        await Assert.That(File.GetLastWriteTimeUtc(libDll)).IsEqualTo(libDllTime);
        await Assert.That(File.GetLastWriteTimeUtc(appStamp)).IsEqualTo(appStampTime);
        await Assert.That(File.GetLastWriteTimeUtc(appDll)).IsEqualTo(appDllTime);
    }

    [Test]
    public async Task Packed_release_notes_open_with_this_version_and_keep_the_source_history_as_provenance()
    {
        var nupkg = Path.Combine(_feed.Feed, $"OpenSerializers.Json.{_feed.PackageVersion}.nupkg");
        using var archive = ZipFile.OpenRead(nupkg);
        using var nuspecStream = archive.GetEntry("OpenSerializers.Json.nuspec")!.Open();
        var nuspec = XDocument.Load(nuspecStream);
        var notes = nuspec.Descendants().Single(e => e.Name.LocalName == "releaseNotes").Value.Replace("\r\n", "\n");

        await Assert.That(notes).StartsWith($"# Release Notes\n\n## {_feed.BaseVersion}\n");
        var provenance = notes.IndexOf("\n## Provenance", StringComparison.Ordinal);
        await Assert.That(provenance).IsGreaterThan(0).Because("the 1.0.x history is kept, labelled as provenance");
        await Assert.That(notes[..provenance]).DoesNotContain("Initial release");
        await Assert.That(notes[provenance..]).Contains("Initial release of OpenSerializers.Json");
    }

    private static void WriteModelsAndProgram(string consumer, string models, string program)
    {
        File.WriteAllText(Path.Combine(consumer, "Models.cs"), models);
        File.WriteAllText(Path.Combine(consumer, "Program.cs"), program);
    }
}

/// <summary>
/// Packs OpenSerializers.Json once and reuses the local feed for all package tests.
/// </summary>
public sealed class PackageFeedFixture : IDisposable
{
    private readonly RunFolder _run;

    public PackageFeedFixture()
    {
        RepoRoot = FindRepoRoot();
        _run = new RunFolder(RepoRoot);
        Artifacts = _run.Path;
        Feed = Path.Combine(Artifacts, "feed");
        Directory.CreateDirectory(Feed);

        BaseVersion = ReadPackageVersion(RepoRoot);
        // Unique SemVer 2.0 prerelease: numeric identifiers cannot have leading zeros.
        PackageVersion = BaseVersion + "-pkg.a" + Guid.NewGuid().ToString("N")[..8];

        // Single pack for the whole class. Sequential, and skip rebuild when CI already built Tasks.
        var jsonCsproj = Path.Combine(RepoRoot, "src/OpenSerializers.Json/OpenSerializers.Json.csproj");
        var taskDll = Path.Combine(
            RepoRoot,
            "src/OpenSerializers.Json.Tasks/bin/Release/net10.0/OpenSerializers.Json.Tasks.dll"
        );
        var noBuild = File.Exists(taskDll) ? " --no-build" : string.Empty;
        var pack = Dotnet(
            RepoRoot,
            $"pack \"{jsonCsproj}\" -c Release -m:1 -o \"{Feed}\" --nologo{noBuild} -p:Version={PackageVersion} -p:PackageVersion={PackageVersion}"
        );
        if (pack.ExitCode != 0)
        {
            throw new InvalidOperationException($"pack failed\n{pack.Output}");
        }
    }

    public string RepoRoot { get; }
    public string Artifacts { get; }
    public string Feed { get; }
    public string BaseVersion { get; }
    public string PackageVersion { get; }

    public string CreateConsumer(string name)
    {
        var consumer = Path.Combine(Artifacts, name);
        Directory.CreateDirectory(consumer);
        Directory.CreateDirectory(Path.Combine(consumer, "packages"));

        File.WriteAllText(
            Path.Combine(consumer, "Directory.Build.props"),
            $$"""
            <Project>
              <PropertyGroup>
                <RestorePackagesPath>{{Path.Combine(consumer, "packages")}}</RestorePackagesPath>
              </PropertyGroup>
            </Project>
            """
        );
        // The consumer lives below the repository's artifacts folder: its own files stop the repository's central
        // package versions and editorconfig from applying to it.
        File.WriteAllText(
            Path.Combine(consumer, "Directory.Packages.props"),
            """
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
              </PropertyGroup>
            </Project>
            """
        );
        File.WriteAllText(Path.Combine(consumer, ".editorconfig"), "root = true\n");
        File.WriteAllText(
            Path.Combine(consumer, "NuGet.Config"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="local" value="{Feed}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="local">
                  <package pattern="OpenSerializers.*" />
                </packageSource>
                <packageSource key="nuget.org">
                  <package pattern="*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """
        );
        File.WriteAllText(
            Path.Combine(consumer, "Consumer.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="OpenSerializers.Json" Version="{PackageVersion}" />
              </ItemGroup>
            </Project>
            """
        );
        return consumer;
    }

    public (int ExitCode, string Output) Dotnet(string cwd, string args) => Run(cwd, "dotnet", args);

    public void Dispose() => _run.Dispose();

    private static string ReadPackageVersion(string repoRoot)
    {
        var versionFile = Path.Combine(repoRoot, "VERSION");
        if (!File.Exists(versionFile))
        {
            throw new InvalidOperationException("VERSION file not found");
        }

        var version = File.ReadAllText(versionFile).Trim();
        if (version.Length == 0)
        {
            throw new InvalidOperationException("VERSION file is empty");
        }

        return version;
    }

    internal static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenSerializers.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate repo root.");
    }

    private static (int ExitCode, string Output) Run(string cwd, string fileName, string args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = args,
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // A test build shares no MSBuild node and no compiler server with another session of the machine.
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        psi.Environment["UseSharedCompilation"] = "false";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("failed to start");
        var stdoutTask = p.StandardOutput.ReadToEndAsync();
        var stderrTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(4)))
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // The process exited between the timeout and the kill; the timeout below still reports it.
            }

            throw new TimeoutException($"dotnet {args} exceeded 4 minutes in {cwd}");
        }

        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();
        var output = new StringBuilder();
        output.Append(stdout);
        if (stderr.Length > 0)
        {
            output.Append('\n').Append(stderr);
        }

        return (p.ExitCode, output.ToString());
    }
}
