// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace OpenSerializers.Json.Package.Tests;

/// <summary>
/// Package acceptance tests verifying that an AOT-clean consumer can declare
/// <c>[OpenJsonSerializerContext]</c> and wire it with <c>AddOpenJsonContext&lt;TContext&gt;</c>
/// without reflection.
/// </summary>
[ClassDataSource<AddOpenJsonContextFeedFixture>(Shared = SharedType.PerClass)]
[NotInParallel]
public sealed class AddOpenJsonContextPackageTests
{
    private readonly AddOpenJsonContextFeedFixture _feed;

    /// <summary>Creates tests bound to the local packed feed fixture.</summary>
    /// <param name="feed">Self-contained local NuGet feed fixture.</param>
    public AddOpenJsonContextPackageTests(AddOpenJsonContextFeedFixture feed) => _feed = feed;

    /// <summary>
    /// Verifies that a consumer with trim/AOT analyzers enabled and reflection-based STJ disabled
    /// compiles cleanly, registers the generated context via <c>AddOpenJsonContext</c>, and
    /// round-trips generated roots without reflection.
    /// </summary>
    [Test]
    public async Task Aot_clean_consumer_round_trips_via_AddOpenJsonContext_without_reflection()
    {
        var consumer = _feed.CreateAotConsumer("AotAddOpenJsonContextConsumer");

        File.WriteAllText(
            Path.Combine(consumer, "Models.cs"),
            """
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Consumer;

            [DataContract]
            public sealed class ItemDto
            {
                [DataMember]
                public required string Sku { get; init; }

                [DataMember]
                public required int Quantity { get; init; }
            }

            [DataContract]
            public sealed class OrderDto
            {
                [DataMember]
                public required string Id { get; init; }

                [DataMember]
                public required List<ItemDto> Items { get; init; }

                [DataMember]
                public required string[] Tags { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class ConsumerJsonContext : JsonSerializerContext;
            """
        );

        File.WriteAllText(
            Path.Combine(consumer, "Program.cs"),
            """
            using System.Text.Json;
            using System.Text.Json.Serialization.Metadata;
            using Consumer;
            using OpenSerializers.Json;

            var options = new JsonSerializerOptions();
            var returned = options.AddOpenJsonContext<ConsumerJsonContext>();
            if (!ReferenceEquals(returned, options))
            {
                throw new InvalidOperationException("AddOpenJsonContext did not return the same options instance.");
            }

            if (options.TypeInfoResolverChain.Count != 1
                || !ReferenceEquals(options.TypeInfoResolverChain[0], ConsumerJsonContext.Default))
            {
                throw new InvalidOperationException("ConsumerJsonContext.Default was not inserted into TypeInfoResolverChain.");
            }

            if (options.GetTypeInfo(typeof(OrderDto)) is not JsonTypeInfo<OrderDto> orderTypeInfo)
            {
                throw new InvalidOperationException("OrderDto JsonTypeInfo was not resolved from ConsumerJsonContext.");
            }

            if (options.GetTypeInfo(typeof(List<ItemDto>)) is not JsonTypeInfo<List<ItemDto>>)
            {
                throw new InvalidOperationException("List<ItemDto> JsonTypeInfo was not resolved from ConsumerJsonContext.");
            }

            if (options.GetTypeInfo(typeof(string[])) is not JsonTypeInfo<string[]>)
            {
                throw new InvalidOperationException("string[] JsonTypeInfo was not resolved from ConsumerJsonContext.");
            }

            var original = new OrderDto
            {
                Id = "order-42",
                Items = [new ItemDto { Sku = "widget-1", Quantity = 3 }],
                Tags = ["priority", "fragile"],
            };

            var json = JsonSerializer.Serialize(original, orderTypeInfo);
            var roundTripped = JsonSerializer.Deserialize(json, orderTypeInfo)
                ?? throw new InvalidOperationException("OrderDto deserialization returned null.");

            if (!string.Equals(roundTripped.Id, original.Id, StringComparison.Ordinal)
                || roundTripped.Items.Count != 1
                || !string.Equals(roundTripped.Items[0].Sku, "widget-1", StringComparison.Ordinal)
                || roundTripped.Items[0].Quantity != 3
                || roundTripped.Tags.Length != 2
                || !string.Equals(roundTripped.Tags[0], "priority", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Round-trip mismatch: {json}");
            }

            var appendedOptions = new JsonSerializerOptions();
            appendedOptions.AddOpenJsonContext<ConsumerJsonContext>(insertAtFront: false);
            if (appendedOptions.TypeInfoResolverChain.Count != 1
                || !ReferenceEquals(appendedOptions.TypeInfoResolverChain[^1], ConsumerJsonContext.Default))
            {
                throw new InvalidOperationException("AddOpenJsonContext(insertAtFront: false) did not append context.");
            }

            Console.WriteLine("ok-add-open-json-context");
            """
        );

        var build = AddOpenJsonContextFeedFixture.Dotnet(consumer, "build --nologo");
        await Assert.That(build.ExitCode).IsEqualTo(0).Because(build.Output);
        await Assert.That(build.Output).DoesNotContain("IL2026");
        await Assert.That(build.Output).DoesNotContain("IL3050");
        await Assert.That(build.Output).DoesNotContain("IL2091");
        await Assert.That(build.Output).DoesNotContain("SYSLIB1031");

        var generated = await Assert
            .That(Directory.GetFiles(consumer, "*.OpenJson.g.cs", SearchOption.AllDirectories))
            .HasSingleItem();
        var generatedText = await File.ReadAllTextAsync(generated);
        await Assert.That(generatedText).Contains("global::OpenSerializers.Json.IOpenJsonSerializerContext");
        await Assert.That(generatedText).Contains("DefaultContext => Default");

        var run = AddOpenJsonContextFeedFixture.Dotnet(consumer, "run --no-build --nologo");
        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Output);
        await Assert.That(run.Output).Contains("ok-add-open-json-context");
    }
}

/// <summary>
/// Self-contained fixture that packs <c>OpenSerializers.Json</c> into a per-run local feed
/// under a repository-scoped mutex and creates isolated AOT-clean consumer projects.
/// </summary>
public sealed class AddOpenJsonContextFeedFixture : IDisposable
{
    private readonly RunFolder _run;

    /// <summary>Packs the local package feed once for the test class.</summary>
    public AddOpenJsonContextFeedFixture()
    {
        var repoRoot = FindRepoRoot();
        _run = new RunFolder(repoRoot);
        try
        {
            Feed = Path.Combine(_run.Path, "feed");
            Directory.CreateDirectory(Feed);

            var baseVersion = ReadPackageVersion(repoRoot);
            PackageVersion = baseVersion + "-pkg.a" + Guid.NewGuid().ToString("N")[..8];

            PackPackage(repoRoot, Feed, PackageVersion);
        }
        catch
        {
            _run.Dispose();
            throw;
        }
    }

    /// <summary>Path to the local NuGet feed containing the packed package.</summary>
    public string Feed { get; }

    /// <summary>Unique SemVer 2.0 prerelease version packed into <see cref="Feed"/>.</summary>
    public string PackageVersion { get; }

    /// <summary>Creates an isolated consumer project directory with trim/AOT analyzers enabled.</summary>
    /// <param name="name">Subfolder name under the run folder.</param>
    public string CreateAotConsumer(string name)
    {
        var consumer = Path.Combine(_run.Path, name);
        var packagesPath = Path.Combine(consumer, "packages");
        Directory.CreateDirectory(packagesPath);

        new XDocument(
            new XElement(
                "Project",
                new XElement("PropertyGroup", new XElement("RestorePackagesPath", packagesPath))
            )
        ).Save(Path.Combine(consumer, "Directory.Build.props"));

        new XDocument(
            new XElement(
                "Project",
                new XElement("PropertyGroup", new XElement("ManagePackageVersionsCentrally", "false"))
            )
        ).Save(Path.Combine(consumer, "Directory.Packages.props"));

        File.WriteAllText(Path.Combine(consumer, ".editorconfig"), "root = true\n");

        new XDocument(
            new XElement(
                "configuration",
                new XElement(
                    "packageSources",
                    new XElement("clear"),
                    new XElement("add", new XAttribute("key", "local"), new XAttribute("value", Feed)),
                    new XElement(
                        "add",
                        new XAttribute("key", "nuget.org"),
                        new XAttribute("value", "https://api.nuget.org/v3/index.json")
                    )
                ),
                new XElement(
                    "packageSourceMapping",
                    new XElement("clear"),
                    new XElement(
                        "packageSource",
                        new XAttribute("key", "local"),
                        new XElement("package", new XAttribute("pattern", "OpenSerializers.*"))
                    ),
                    new XElement(
                        "packageSource",
                        new XAttribute("key", "nuget.org"),
                        new XElement("package", new XAttribute("pattern", "*"))
                    )
                )
            )
        ).Save(Path.Combine(consumer, "NuGet.Config"));

        new XDocument(
            new XElement(
                "Project",
                new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                new XElement(
                    "PropertyGroup",
                    new XElement("OutputType", "Exe"),
                    new XElement("TargetFramework", "net11.0"),
                    new XElement("ImplicitUsings", "enable"),
                    new XElement("Nullable", "enable"),
                    new XElement("TreatWarningsAsErrors", "true"),
                    new XElement("IsAotCompatible", "true"),
                    new XElement("EnableTrimAnalyzer", "true"),
                    new XElement("EnableAotAnalyzer", "true"),
                    new XElement("EnableSingleFileAnalyzer", "true"),
                    new XElement("JsonSerializerIsReflectionEnabledByDefault", "false")
                ),
                new XElement(
                    "ItemGroup",
                    new XElement(
                        "PackageReference",
                        new XAttribute("Include", "OpenSerializers.Json"),
                        new XAttribute("Version", PackageVersion)
                    )
                )
            )
        ).Save(Path.Combine(consumer, "Consumer.csproj"));

        return consumer;
    }

    /// <summary>Executes <c>dotnet</c> in <paramref name="cwd"/> with shared build servers disabled.</summary>
    /// <param name="cwd">Working directory for the process.</param>
    /// <param name="args">Command-line arguments passed to <c>dotnet</c>.</param>
    public static (int ExitCode, string Output) Dotnet(string cwd, string args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = args,
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        psi.Environment["UseSharedCompilation"] = "false";

        using var process =
            Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet process.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(4)))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Process exited between timeout and kill; timeout exception below reports it.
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

        return (process.ExitCode, output.ToString());
    }

    /// <inheritdoc />
    public void Dispose() => _run.Dispose();

    private static void PackPackage(string repoRoot, string feed, string packageVersion)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repoRoot))
            .ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedRoot)))[
            ..16
        ];
        using var packMutex = new Mutex(initiallyOwned: false, name: "OpenSerializers.Pack." + hash);
        var acquired = false;
        try
        {
            try
            {
                acquired = packMutex.WaitOne(TimeSpan.FromMinutes(6));
                if (!acquired)
                {
                    throw new TimeoutException(
                        "Timed out waiting for the OpenSerializers pack mutex."
                    );
                }
            }
            catch (AbandonedMutexException)
            {
                // Previous holder terminated unexpectedly; ownership transferred to this thread.
                acquired = true;
            }

            var jsonCsproj = Path.Combine(repoRoot, "src", "OpenSerializers.Json", "OpenSerializers.Json.csproj");
            var taskDll = Path.Combine(
                repoRoot,
                "src",
                "OpenSerializers.Json.Tasks",
                "bin",
                "Release",
                "net10.0",
                "OpenSerializers.Json.Tasks.dll"
            );
            var noBuild = File.Exists(taskDll) ? " --no-build" : string.Empty;
            var pack = Dotnet(
                repoRoot,
                $"pack \"{jsonCsproj}\" -c Release -m:1 -o \"{feed}\" --nologo{noBuild} -p:Version={packageVersion} -p:PackageVersion={packageVersion}"
            );
            if (pack.ExitCode != 0)
            {
                throw new InvalidOperationException($"pack failed\n{pack.Output}");
            }
        }
        finally
        {
            if (acquired)
            {
                packMutex.ReleaseMutex();
            }
        }
    }

    private static string ReadPackageVersion(string repoRoot)
    {
        var versionFile = Path.Combine(repoRoot, "VERSION");
        if (!File.Exists(versionFile))
        {
            throw new InvalidOperationException("VERSION file not found.");
        }

        var version = File.ReadAllText(versionFile).Trim();
        if (version.Length == 0)
        {
            throw new InvalidOperationException("VERSION file is empty.");
        }

        return version;
    }

    private static string FindRepoRoot()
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
}
