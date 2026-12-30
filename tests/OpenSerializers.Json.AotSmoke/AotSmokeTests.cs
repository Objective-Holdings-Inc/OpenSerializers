// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OpenSerializers.Json.Package.Tests;
using TUnit.Assertions;
using TUnit.Core;

namespace OpenSerializers.Json.AotSmoke;

/// <summary>
/// DESIGN-LOCK D6 guard: packs OpenSerializers.Json into a scratch feed, publishes a
/// Native AOT consumer that wires the generated context via reflection-free
/// <c>AddOpenJsonContext&lt;TContext&gt;</c> (<c>IOpenJsonSerializerContext</c>) and
/// serializes with <c>JsonSerializerContext</c> overloads, and verifies the native binary
/// round-trips the generated DataContract roots with zero trim/AOT warnings.
/// </summary>
[NotInParallel]
public sealed class AotSmokeTests
{
    [Test]
    public async Task PublishedBinaryRoundTripsGeneratedRoots()
    {
        var repoRoot = FindRepoRoot();
        using var run = new RunFolder(repoRoot);
        var feedPath = Path.Combine(run.Path, "feed");
        var consumerPath = Path.Combine(run.Path, "AotConsumer");
        var publishPath = Path.Combine(run.Path, "publish");
        var packagesPath = Path.Combine(consumerPath, "packages");

        Directory.CreateDirectory(feedPath);
        Directory.CreateDirectory(packagesPath);
        Directory.CreateDirectory(publishPath);

        var baseVersion = File.ReadAllText(Path.Combine(repoRoot, "VERSION")).Trim();
        var packageVersion = baseVersion + "-aot.a" + Guid.NewGuid().ToString("N")[..8];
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

        var pack = PackWithRepoMutex(repoRoot, jsonCsproj, taskDll, feedPath, packageVersion);
        await Assert.That(pack.ExitCode).IsEqualTo(0).Because(pack.Output);

        WriteConsumer(consumerPath, feedPath, packagesPath, packageVersion);

        var rid = RuntimeInformation.RuntimeIdentifier;
        var publish = Run(
            consumerPath,
            "dotnet",
            $"publish -c Release -r \"{rid}\" -o \"{publishPath}\" --nologo -m:1 -p:UseSharedCompilation=false"
        );
        await Assert.That(publish.ExitCode).IsEqualTo(0).Because(publish.Output);
        await Assert.That(publish.Output).DoesNotContain("IL2026").Because(publish.Output);
        await Assert.That(publish.Output).DoesNotContain("IL3050").Because(publish.Output);
        await Assert.That(publish.Output).DoesNotContain("IL2090").Because(publish.Output);
        await Assert.That(publish.Output).DoesNotContain("IL2104").Because(publish.Output);
        await Assert.That(publish.Output).DoesNotContain("SYSLIB1031").Because(publish.Output);

        var binaryName = OperatingSystem.IsWindows() ? "AotConsumer.exe" : "AotConsumer";
        var binaryPath = Path.Combine(publishPath, binaryName);
        await Assert.That(File.Exists(binaryPath)).IsTrue().Because(publish.Output);

        var execute = Run(publishPath, binaryPath, string.Empty);
        await Assert.That(execute.ExitCode).IsEqualTo(0).Because(execute.Output);
        await Assert.That(execute.Output).Contains("ok-aot").Because(execute.Output);
    }

    private static (int ExitCode, string Output) PackWithRepoMutex(
        string repoRoot,
        string jsonCsproj,
        string taskDll,
        string feedPath,
        string packageVersion
    )
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repoRoot)).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedRoot)))[..16];
        using var packMutex = new Mutex(initiallyOwned: false, name: "OpenSerializers.Pack." + hash);
        var acquired = false;
        try
        {
            try
            {
                acquired = packMutex.WaitOne(TimeSpan.FromMinutes(6));
                if (!acquired)
                {
                    throw new TimeoutException("Timed out waiting for the OpenSerializers pack mutex.");
                }
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            var noBuild = File.Exists(taskDll) ? " --no-build" : string.Empty;
            return Run(
                repoRoot,
                "dotnet",
                $"pack \"{jsonCsproj}\" -c Release -m:1 -o \"{feedPath}\" --nologo{noBuild} -p:Version={packageVersion} -p:PackageVersion={packageVersion}"
            );
        }
        finally
        {
            if (acquired)
            {
                packMutex.ReleaseMutex();
            }
        }
    }

    private static void WriteConsumer(string consumerPath, string feedPath, string packagesPath, string packageVersion)
    {
        File.WriteAllText(
            Path.Combine(consumerPath, "Directory.Build.props"),
            $$"""
            <Project>
              <PropertyGroup>
                <RestorePackagesPath>{{packagesPath}}</RestorePackagesPath>
              </PropertyGroup>
            </Project>
            """
        );
        File.WriteAllText(
            Path.Combine(consumerPath, "Directory.Packages.props"),
            """
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
              </PropertyGroup>
            </Project>
            """
        );
        File.WriteAllText(Path.Combine(consumerPath, ".editorconfig"), "root = true\n");
        File.WriteAllText(
            Path.Combine(consumerPath, "NuGet.Config"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="local" value="{feedPath}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <clear />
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
            Path.Combine(consumerPath, "AotConsumer.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <PublishAot>true</PublishAot>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <TrimmerSingleWarn>false</TrimmerSingleWarn>
                <InvariantGlobalization>true</InvariantGlobalization>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="OpenSerializers.Json" Version="{packageVersion}" />
              </ItemGroup>
            </Project>
            """
        );
        File.WriteAllText(
            Path.Combine(consumerPath, "Models.cs"),
            """
            using System;
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace AotConsumer;

            [DataContract]
            public sealed record OrderDto
            {
                [DataMember]
                public required Guid Id { get; init; }

                [DataMember]
                public required List<OrderItemDto> Items { get; init; }

                [DataMember]
                public OrderItemDto[]? Extras { get; init; }
            }

            [DataContract]
            public sealed record OrderItemDto
            {
                [DataMember]
                public required string Sku { get; init; }

                [DataMember]
                public required int Quantity { get; init; }
            }

            [OpenJsonSerializerContext]
            [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
            public partial class ConsumerJsonContext : JsonSerializerContext;
            """
        );
        File.WriteAllText(
            Path.Combine(consumerPath, "Program.cs"),
            """
            using System;
            using System.Text.Json;
            using System.Text.Json.Serialization.Metadata;
            using AotConsumer;
            using OpenSerializers.Json;

            // Prove reflection-free AddOpenJsonContext under PublishAot (DESIGN-LOCK C4 / A1).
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

            if (options.GetTypeInfo(typeof(OrderDto)) is not JsonTypeInfo<OrderDto>)
            {
                throw new InvalidOperationException("OrderDto JsonTypeInfo was not resolved from ConsumerJsonContext.");
            }

            var order = new OrderDto
            {
                Id = Guid.Parse("11111111-2222-3333-4444-555555555555"),
                Items = [new OrderItemDto { Sku = "SKU-1", Quantity = 2 }],
                Extras = [new OrderItemDto { Sku = "SKU-2", Quantity = 1 }],
            };
            // Context / JsonTypeInfo overloads keep JsonSourceGenerationOptions (camelCase) and stay AOT-clean.
            var json = JsonSerializer.Serialize(order, typeof(OrderDto), ConsumerJsonContext.Default);
            if (!json.Contains("\"sku\":\"SKU-1\"", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Expected camelCase payload, got: {json}");
            }

            var roundTripped = (OrderDto?)JsonSerializer.Deserialize(json, typeof(OrderDto), ConsumerJsonContext.Default)
                ?? throw new InvalidOperationException("Deserialization returned null");
            if (
                roundTripped.Id != order.Id
                || roundTripped.Items.Count != 1
                || roundTripped.Extras?.Length != 1
            )
            {
                throw new InvalidOperationException("Round-trip mismatch");
            }

            Console.WriteLine("ok-aot");
            """
        );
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
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        psi.Environment["UseSharedCompilation"] = "false";
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"failed to start {fileName}");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(6)))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // The process exited between timeout and kill.
            }

            throw new TimeoutException($"{fileName} {args} exceeded 6 minutes in {cwd}");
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
}
