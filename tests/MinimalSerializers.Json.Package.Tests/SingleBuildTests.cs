using System.Diagnostics;
using System.Text;
using FluentAssertions;
using Xunit;

namespace MinimalSerializers.Json.Package.Tests;

/// <summary>
/// Package acceptance: one shared pack per class (not per test) and sequential
/// execution so concurrent packs cannot lock Tasks/bin outputs on CI.
/// </summary>
[Collection(nameof(PackageAcceptanceCollection))]
public sealed class SingleBuildTests
{
    private readonly PackageFeedFixture _feed;

    public SingleBuildTests(PackageFeedFixture feed) => _feed = feed;

    [Fact]
    public void Pack_consume_and_single_build_includes_datacontract_roots()
    {
        var consumer = _feed.CreateConsumer("Consumer");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using MinimalSerializers.Json;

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

            [MinimalJsonSerializerContext]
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
        build1.ExitCode.Should().Be(0, because: build1.Output);
        build1.Output.Should().NotContain("SYSLIB1031");

        var generated = Directory.GetFiles(
            consumer,
            "*.MinimalJson.g.cs",
            SearchOption.AllDirectories
        );
        generated.Should().NotBeEmpty("generated MinimalJson file should exist after one build");
        var generatedText = File.ReadAllText(generated[0]);
        generatedText.Should().Contain("FooDto");
        generatedText.Should().Contain("TypeInfoPropertyName = \"ListOf_");

        _feed.Dotnet(consumer, "run --no-build --nologo").ExitCode.Should().Be(0);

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
        _feed.Dotnet(consumer, "build --nologo").ExitCode.Should().Be(0);
        var generated2 = Directory.GetFiles(
            consumer,
            "*.MinimalJson.g.cs",
            SearchOption.AllDirectories
        );
        File.ReadAllText(generated2.Single()).Should().Contain("BarDto");
    }

    [Fact]
    public void ListStarDto_with_EmitList_builds_without_SYSLIB1031()
    {
        var consumer = _feed.CreateConsumer("ConsumerList");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using MinimalSerializers.Json;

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

            [MinimalJsonSerializerContext]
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
        build.ExitCode.Should().Be(0, because: build.Output);
        build.Output.Should().NotContain("SYSLIB1031");
        build.Output.Should().NotContain("error CS");

        var generated = Directory
            .GetFiles(consumer, "*.MinimalJson.g.cs", SearchOption.AllDirectories)
            .Single();
        var text = File.ReadAllText(generated);
        text.Should().Contain("ListMoneyDetailsDto");
        text.Should().Contain("TypeInfoPropertyName = \"ListOf_");
        text.Should().Contain("[JsonSerializable(typeof(global::Consumer.ListMoneyDetailsDto))]");

        _feed.Dotnet(consumer, "run --no-build --nologo").ExitCode.Should().Be(0);
    }

    [Fact]
    public void ImplicitUsings_discovers_IReadOnlyList_members_without_file_using()
    {
        var consumer = _feed.CreateConsumer("ConsumerImplicitUsings");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using MinimalSerializers.Json;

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

            [MinimalJsonSerializerContext]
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
        build.ExitCode.Should().Be(0, because: build.Output);
        var generated = Directory
            .GetFiles(consumer, "*.MinimalJson.g.cs", SearchOption.AllDirectories)
            .Single();
        var text = File.ReadAllText(generated);
        text.Should().Contain("List<");
        text.Should().Contain("IReadOnlyList");
        _feed.Dotnet(consumer, "run --no-build --nologo").ExitCode.Should().Be(0);
    }

    [Fact]
    public void Generic_dto_inheritance_emits_MSJ0009_and_does_not_fail_discovery()
    {
        var consumer = _feed.CreateConsumer("ConsumerGeneric");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System;
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using MinimalSerializers.Json;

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

            [MinimalJsonSerializerContext]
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
        // Discovery must surface MSJ0009 rather than only a cryptic STJ CS0102.
        build.Output.Should().Contain("MSJ0009", because: build.Output);

        var generated = Directory.GetFiles(
            consumer,
            "*.MinimalJson.g.cs",
            SearchOption.AllDirectories
        );
        generated.Should().NotBeEmpty(because: build.Output);
        var text = File.ReadAllText(generated[0]);
        text.Should().Contain("QueryGroupResultDto");
        text.Should().Contain("QuerySubGroupResultDto");
        text.Should().Contain("HolderDto");
    }

    [Fact]
    public void Stamp_without_generated_sources_incremental_build_regenerates()
    {
        var consumer = _feed.CreateConsumer("ConsumerStampSkip");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using MinimalSerializers.Json;

            namespace Consumer;

            [DataContract]
            public sealed class FooDto
            {
                [DataMember]
                public required string Name { get; init; }
            }

            [MinimalJsonSerializerContext]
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
        build1.ExitCode.Should().Be(0, because: build1.Output);

        var generated = Directory.GetFiles(
            consumer,
            "*.MinimalJson.g.cs",
            SearchOption.AllDirectories
        );
        generated.Should().NotBeEmpty("generated MinimalJson file should exist after first build");
        var stamps = Directory.GetFiles(consumer, "stamp.minimaljson", SearchOption.AllDirectories);
        stamps.Should().NotBeEmpty("stamp.minimaljson should exist after first build");

        foreach (var path in generated)
        {
            File.Delete(path);
        }

        Directory
            .GetFiles(consumer, "*.MinimalJson.g.cs", SearchOption.AllDirectories)
            .Should()
            .BeEmpty();
        File.Exists(stamps[0]).Should().BeTrue("stamp must remain so this is an incremental skip");

        var incremental = _feed.Dotnet(consumer, "build --nologo");
        incremental.ExitCode.Should().Be(0, because: incremental.Output);
        incremental.Output.Should().NotContain("CS0534");
        incremental.Output.Should().NotContain("error CS");

        Directory
            .GetFiles(consumer, "*.MinimalJson.g.cs", SearchOption.AllDirectories)
            .Should()
            .NotBeEmpty("incremental build must regenerate *.MinimalJson.g.cs when stamp is stale");
        File.ReadAllText(
                Directory
                    .GetFiles(consumer, "*.MinimalJson.g.cs", SearchOption.AllDirectories)
                    .Single()
            )
            .Should()
            .Contain("FooDto");
    }

    [Fact]
    public void Second_build_skips_generation_and_CoreCompile()
    {
        var consumer = _feed.CreateConsumer("ConsumerIncremental");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using MinimalSerializers.Json;

            namespace Consumer;

            [DataContract]
            public sealed class FooDto
            {
                [DataMember]
                public required string Name { get; init; }
            }

            [MinimalJsonSerializerContext]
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
        build1.ExitCode.Should().Be(0, because: build1.Output);

        var stamp = Directory
            .GetFiles(consumer, "stamp.minimaljson", SearchOption.AllDirectories)
            .Should()
            .ContainSingle()
            .Subject;
        var generated = Directory
            .GetFiles(consumer, "*.MinimalJson.g.cs", SearchOption.AllDirectories)
            .Should()
            .ContainSingle()
            .Subject;
        var dll = Directory
            .GetFiles(Path.Combine(consumer, "bin"), "Consumer.dll", SearchOption.AllDirectories)
            .Should()
            .ContainSingle()
            .Subject;

        var stampTime = File.GetLastWriteTimeUtc(stamp);
        var generatedTime = File.GetLastWriteTimeUtc(generated);
        var dllTime = File.GetLastWriteTimeUtc(dll);

        const string skipGenerate =
            "Skipping target \"MinimalJson_GenerateContexts\" because all output files are up-to-date";

        var incremental = _feed.Dotnet(consumer, "build -v:n --nologo");
        incremental.ExitCode.Should().Be(0, because: incremental.Output);
        incremental.Output.Should().Contain(skipGenerate, because: incremental.Output);
        incremental
            .Output.Should()
            .Contain(
                "Skipping target \"CoreCompile\" because all output files are up-to-date",
                because: incremental.Output
            );

        File.GetLastWriteTimeUtc(stamp).Should().Be(stampTime);
        File.GetLastWriteTimeUtc(generated).Should().Be(generatedTime);
        File.GetLastWriteTimeUtc(dll).Should().Be(dllTime);

        File.AppendAllText(Path.Combine(consumer, "Models.cs"), "\n// touch for rediscovery\n");
        var afterTouch = _feed.Dotnet(consumer, "build -v:n --nologo");
        afterTouch.ExitCode.Should().Be(0, because: afterTouch.Output);
        afterTouch.Output.Should().NotContain(skipGenerate, because: afterTouch.Output);
    }

    [Fact]
    public void Removing_a_compile_item_reruns_generation()
    {
        var consumer = _feed.CreateConsumer("ConsumerRemoveDto");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using MinimalSerializers.Json;

            namespace Consumer;

            [DataContract]
            public sealed class FooDto
            {
                [DataMember]
                public required string Name { get; init; }
            }

            [MinimalJsonSerializerContext]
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
        build1.ExitCode.Should().Be(0, because: build1.Output);
        File.ReadAllText(
                Directory
                    .GetFiles(consumer, "*.MinimalJson.g.cs", SearchOption.AllDirectories)
                    .Should()
                    .ContainSingle()
                    .Subject
            )
            .Should()
            .Contain("BarDto");

        File.Delete(Path.Combine(consumer, "BarDto.cs"));
        const string skipGenerate =
            "Skipping target \"MinimalJson_GenerateContexts\" because all output files are up-to-date";
        var afterDelete = _feed.Dotnet(consumer, "build -v:n --nologo");
        afterDelete.ExitCode.Should().Be(0, because: afterDelete.Output);
        afterDelete.Output.Should().NotContain(skipGenerate, because: afterDelete.Output);
        File.ReadAllText(
                Directory
                    .GetFiles(consumer, "*.MinimalJson.g.cs", SearchOption.AllDirectories)
                    .Should()
                    .ContainSingle()
                    .Subject
            )
            .Should()
            .NotContain("BarDto");
    }

    [Fact]
    public void Changing_emit_option_reruns_generation()
    {
        var consumer = _feed.CreateConsumer("ConsumerEmitOption");
        WriteModelsAndProgram(
            consumer,
            models: """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using MinimalSerializers.Json;

            namespace Consumer;

            [DataContract]
            public sealed class FooDto
            {
                [DataMember]
                public required string Name { get; init; }
            }

            [MinimalJsonSerializerContext]
            public partial class ConsumerJsonContext : JsonSerializerContext;
            """,
            program: """
            Console.WriteLine("ok-option");
            """
        );

        var build1 = _feed.Dotnet(consumer, "build --nologo");
        build1.ExitCode.Should().Be(0, because: build1.Output);

        const string skipGenerate =
            "Skipping target \"MinimalJson_GenerateContexts\" because all output files are up-to-date";
        var afterOption = _feed.Dotnet(
            consumer,
            "build -v:n --nologo -p:MinimalJsonEmitArrays=false"
        );
        afterOption.ExitCode.Should().Be(0, because: afterOption.Output);
        afterOption.Output.Should().NotContain(skipGenerate, because: afterOption.Output);
    }

    [Fact]
    public void Transitive_dependent_without_context_skips_generation_on_second_build()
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
                <PackageReference Include="MinimalSerializers.Json" Version="{_feed.PackageVersion}" />
              </ItemGroup>
            </Project>
            """
        );
        WriteModelsAndProgram(
            lib,
            models: """
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using MinimalSerializers.Json;

            namespace Lib;

            [DataContract]
            public sealed class FooDto
            {
                [DataMember]
                public required string Name { get; init; }
            }

            [MinimalJsonSerializerContext]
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
        build1.ExitCode.Should().Be(0, because: build1.Output);

        var libStamp = Directory
            .GetFiles(lib, "stamp.minimaljson", SearchOption.AllDirectories)
            .Should()
            .ContainSingle()
            .Subject;
        var appStamp = Directory
            .GetFiles(app, "stamp.minimaljson", SearchOption.AllDirectories)
            .Should()
            .ContainSingle("App must write stamp.minimaljson even without a serializer context")
            .Subject;
        var libDll = Directory
            .GetFiles(Path.Combine(lib, "bin"), "Lib.dll", SearchOption.AllDirectories)
            .Should()
            .ContainSingle()
            .Subject;
        var appDll = Directory
            .GetFiles(Path.Combine(app, "bin"), "App.dll", SearchOption.AllDirectories)
            .Should()
            .ContainSingle()
            .Subject;

        var libStampTime = File.GetLastWriteTimeUtc(libStamp);
        var libDllTime = File.GetLastWriteTimeUtc(libDll);
        var appStampTime = File.GetLastWriteTimeUtc(appStamp);
        var appDllTime = File.GetLastWriteTimeUtc(appDll);

        var incremental = _feed.Dotnet(app, "build -v:n --nologo");
        incremental.ExitCode.Should().Be(0, because: incremental.Output);
        incremental
            .Output.Should()
            .Contain(
                "Skipping target \"MinimalJson_GenerateContexts\" because all output files are up-to-date",
                because: incremental.Output
            );
        incremental
            .Output.Should()
            .Contain(
                "Skipping target \"CoreCompile\" because all output files are up-to-date",
                because: incremental.Output
            );

        File.GetLastWriteTimeUtc(libStamp).Should().Be(libStampTime);
        File.GetLastWriteTimeUtc(libDll).Should().Be(libDllTime);
        File.GetLastWriteTimeUtc(appStamp).Should().Be(appStampTime);
        File.GetLastWriteTimeUtc(appDll).Should().Be(appDllTime);
    }

    private static void WriteModelsAndProgram(string consumer, string models, string program)
    {
        File.WriteAllText(Path.Combine(consumer, "Models.cs"), models);
        File.WriteAllText(Path.Combine(consumer, "Program.cs"), program);
    }
}

[CollectionDefinition(nameof(PackageAcceptanceCollection), DisableParallelization = true)]
public sealed class PackageAcceptanceCollection : ICollectionFixture<PackageFeedFixture>;

/// <summary>
/// Packs MinimalSerializers.Json once and reuses the local feed for all package tests.
/// </summary>
public sealed class PackageFeedFixture : IDisposable
{
    public PackageFeedFixture()
    {
        RepoRoot = FindRepoRoot();
        Artifacts = Path.Combine(
            Path.GetTempPath(),
            "minimaljson-pkg-tests",
            Guid.NewGuid().ToString("N")
        );
        Feed = Path.Combine(Artifacts, "feed");
        Directory.CreateDirectory(Feed);

        var baseVersion = ReadPackageVersion(RepoRoot);
        // Unique SemVer 2.0 prerelease: numeric identifiers cannot have leading zeros.
        PackageVersion = baseVersion + "-pkg.a" + Guid.NewGuid().ToString("N")[..8];

        // Single pack for the whole class. Sequential, and skip rebuild when CI already built Tasks.
        var jsonCsproj = Path.Combine(
            RepoRoot,
            "src/MinimalSerializers.Json/MinimalSerializers.Json.csproj"
        );
        var taskDll = Path.Combine(
            RepoRoot,
            "src/MinimalSerializers.Json.Tasks/bin/Release/net10.0/MinimalSerializers.Json.Tasks.dll"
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
                <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
                <RestorePackagesPath>{{Path.Combine(consumer, "packages")}}</RestorePackagesPath>
              </PropertyGroup>
            </Project>
            """
        );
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
                <PackageReference Include="MinimalSerializers.Json" Version="{PackageVersion}" />
              </ItemGroup>
            </Project>
            """
        );
        return consumer;
    }

    public (int ExitCode, string Output) Dotnet(string cwd, string args) =>
        Run(cwd, "dotnet", args);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Artifacts))
            {
                Directory.Delete(Artifacts, recursive: true);
            }
        }
        catch
        {
            // best-effort temp cleanup
        }
    }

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

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MinimalSerializers.slnx")))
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
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("failed to start");
        var stdoutTask = p.StandardOutput.ReadToEndAsync();
        var stderrTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(4)))
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch
            {
                // ignore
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
