using System.Collections;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using OpenSerializers.Json;
using OpenSerializers.Json.Tasks;
using Task = System.Threading.Tasks.Task;

namespace OpenSerializers.Json.Tests.Tasks;

public sealed class GenerateOpenJsonSerializerContextsTests
{
    private const string FOREIGN_CORELIB_SOURCE = """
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
            public enum AttributeTargets { All = 32767 }
            public sealed class AttributeUsageAttribute : Attribute
            {
                public AttributeUsageAttribute(AttributeTargets validOn) { }
                public bool AllowMultiple { get; set; }
                public bool Inherited { get; set; }
            }
            public struct Guid { }
        }
        """;

    private const string CONSUMER_MODELS = """
        using System;
        using System.Runtime.Serialization;
        using System.Text.Json.Serialization;
        using OpenSerializers.Json;

        namespace Consumer;

        [JsonDerivedType(typeof(StructLeaf<>), "struct")]
        public class StructBase<T> { }

        public sealed class StructLeaf<T> : StructBase<T>
            where T : struct { }

        [DataContract]
        public sealed class ConstraintHolder
        {
            [DataMember]
            public StructBase<Guid>? Struct { get; set; }
        }

        [OpenJsonSerializerContext]
        public partial class ConsumerJsonContext : JsonSerializerContext;
        """;

    [Test]
    public async Task Two_core_libraries_deduplicate_and_resolve_framework_generic_constraints()
    {
        var runDir = CreateRunFolder();
        try
        {
            var modelsPath = Path.Combine(runDir, "Models.cs");
            var outputDir = Path.Combine(runDir, "out");
            var foreignCoreLibPath = EmitStandaloneAssembly(runDir, "ForeignCoreLib", FOREIGN_CORELIB_SOURCE);
            File.WriteAllText(modelsPath, CONSUMER_MODELS);

            var refs = GetHostRuntimeReferenceItems().Append(new TaskItem(foreignCoreLibPath)).ToArray();
            var engine = new RecordingBuildEngine();
            var task = new GenerateOpenJsonSerializerContexts
            {
                BuildEngine = engine,
                CompileFiles = [new TaskItem(modelsPath)],
                ReferencePaths = refs,
                OutputDirectory = outputDir,
            };

            var ok = task.Execute();
            await Assert.That(ok).IsTrue().Because(string.Join("\n", engine.Errors));
            await Assert.That(engine.Errors).IsEmpty();
            await Assert.That(task.GeneratedFiles).HasSingleItem();
            var generated = File.ReadAllText(task.GeneratedFiles[0].ItemSpec);
            await Assert.That(generated).Contains("global::Consumer.ConstraintHolder");
            await Assert.That(File.Exists(Path.Combine(outputDir, "stamp.openjson"))).IsTrue();
        }
        finally
        {
            TryDeleteDirectory(runDir);
        }
    }

    [Test]
    public async Task Missing_core_library_fails_with_OSJ0006_and_deletes_stamp()
    {
        var runDir = CreateRunFolder();
        try
        {
            var modelsPath = Path.Combine(runDir, "Models.cs");
            var outputDir = Path.Combine(runDir, "out");
            Directory.CreateDirectory(outputDir);
            var stampPath = Path.Combine(outputDir, "stamp.openjson");
            File.WriteAllText(stampPath, "stale\n");
            File.WriteAllText(modelsPath, CONSUMER_MODELS);

            var engine = new RecordingBuildEngine();
            var task = new GenerateOpenJsonSerializerContexts
            {
                BuildEngine = engine,
                CompileFiles = [new TaskItem(modelsPath)],
                ReferencePaths = [],
                OutputDirectory = outputDir,
            };

            var ok = task.Execute();
            await Assert.That(ok).IsFalse();
            await Assert.That(engine.Errors).Contains(e => e.Contains("OSJ0006", StringComparison.Ordinal));
            await Assert.That(File.Exists(stampPath)).IsFalse();
        }
        finally
        {
            TryDeleteDirectory(runDir);
        }
    }

    [Test]
    public async Task Unusable_core_library_fails_with_OSJ0006_and_deletes_stamp()
    {
        var runDir = CreateRunFolder();
        try
        {
            var modelsPath = Path.Combine(runDir, "Models.cs");
            var outputDir = Path.Combine(runDir, "out");
            Directory.CreateDirectory(outputDir);
            var stampPath = Path.Combine(outputDir, "stamp.openjson");
            File.WriteAllText(stampPath, "stale\n");
            var badCoreLibPath = EmitInternalObjectCoreLib(runDir, "BadCoreLib");
            File.WriteAllText(modelsPath, CONSUMER_MODELS);

            var engine = new RecordingBuildEngine();
            var task = new GenerateOpenJsonSerializerContexts
            {
                BuildEngine = engine,
                CompileFiles = [new TaskItem(modelsPath)],
                ReferencePaths = [new TaskItem(badCoreLibPath)],
                OutputDirectory = outputDir,
            };

            var ok = task.Execute();
            await Assert.That(ok).IsFalse();
            await Assert.That(engine.Errors).Contains(e => e.Contains("OSJ0006", StringComparison.Ordinal));
            await Assert.That(File.Exists(stampPath)).IsFalse();
        }
        finally
        {
            TryDeleteDirectory(runDir);
        }
    }

    [Test]
    public async Task Non_public_system_object_assembly_does_not_displace_real_core_library()
    {
        var runDir = CreateRunFolder();
        try
        {
            var modelsPath = Path.Combine(runDir, "Models.cs");
            var outputDir = Path.Combine(runDir, "out");
            var badCoreLibPath = EmitInternalObjectCoreLib(runDir, "BadCoreLib");
            var foreignCoreLibPath = EmitStandaloneAssembly(runDir, "ForeignCoreLib", FOREIGN_CORELIB_SOURCE);
            File.WriteAllText(modelsPath, CONSUMER_MODELS);

            var refs = new List<ITaskItem> { new TaskItem(badCoreLibPath) };
            refs.AddRange(GetHostRuntimeReferenceItems());
            refs.Add(new TaskItem(foreignCoreLibPath));

            var engine = new RecordingBuildEngine();
            var task = new GenerateOpenJsonSerializerContexts
            {
                BuildEngine = engine,
                CompileFiles = [new TaskItem(modelsPath)],
                ReferencePaths = [.. refs],
                OutputDirectory = outputDir,
            };

            var ok = task.Execute();
            await Assert.That(ok).IsTrue().Because(string.Join("\n", engine.Errors));
            await Assert.That(engine.Errors).IsEmpty();
            await Assert.That(task.GeneratedFiles).HasSingleItem();
            var generated = File.ReadAllText(task.GeneratedFiles[0].ItemSpec);
            await Assert.That(generated).Contains("global::Consumer.ConstraintHolder");
        }
        finally
        {
            TryDeleteDirectory(runDir);
        }
    }

    private static ITaskItem[] GetHostRuntimeReferenceItems()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tpa = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
        if (!string.IsNullOrEmpty(tpa))
        {
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (File.Exists(path))
                {
                    paths.Add(path);
                }
            }
        }

        paths.Add(typeof(OpenJsonSerializerContextAttribute).Assembly.Location);
        return paths.Select(static p => (ITaskItem)new TaskItem(p)).ToArray();
    }

    private static string EmitStandaloneAssembly(string runDir, string assemblyName, string source)
    {
        var path = Path.Combine(runDir, $"{assemblyName}.dll");
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [
                CSharpSyntaxTree.ParseText(
                    source,
                    CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview)
                ),
            ],
            [],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using var stream = File.Create(path);
        var emitResult = compilation.Emit(stream, options: new EmitOptions(runtimeMetadataVersion: "v4.0.30319"));
        if (!emitResult.Success)
        {
            var diagnostics = string.Join("\n", emitResult.Diagnostics);
            throw new InvalidOperationException($"Failed to emit {assemblyName}:\n{diagnostics}");
        }

        return path;
    }

    private static string EmitInternalObjectCoreLib(string runDir, string assemblyName)
    {
        var path = Path.Combine(runDir, $"{assemblyName}.dll");
        var md = new MetadataBuilder();
        md.AddModule(0, md.GetOrAddString($"{assemblyName}.dll"), md.GetOrAddGuid(Guid.NewGuid()), default, default);
        md.AddAssembly(
            md.GetOrAddString(assemblyName),
            new Version(1, 0, 0, 0),
            default,
            default,
            0,
            AssemblyHashAlgorithm.None
        );
        md.AddTypeDefinition(
            default,
            default,
            md.GetOrAddString("<Module>"),
            default,
            MetadataTokens.FieldDefinitionHandle(1),
            MetadataTokens.MethodDefinitionHandle(1)
        );
        md.AddTypeDefinition(
            TypeAttributes.NotPublic | TypeAttributes.Class,
            md.GetOrAddString("System"),
            md.GetOrAddString("Object"),
            default,
            MetadataTokens.FieldDefinitionHandle(1),
            MetadataTokens.MethodDefinitionHandle(1)
        );
        var peBuilder = new ManagedPEBuilder(
            PEHeaderBuilder.CreateLibraryHeader(),
            new MetadataRootBuilder(md),
            new BlobBuilder()
        );
        var peBlob = new BlobBuilder();
        peBuilder.Serialize(peBlob);
        File.WriteAllBytes(path, peBlob.ToArray());
        return path;
    }

    private static string CreateRunFolder()
    {
        var path = Path.Combine(FindRepoRoot(), "artifacts", "task-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Task test cleanup failed for '{path}': {ex.Message}");
        }
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenSerializers.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not locate OpenSerializers.slnx.");
    }

    private sealed class RecordingBuildEngine : IBuildEngine
    {
        public List<string> Errors { get; } = [];

        public bool ContinueOnError => false;
        public int LineNumberOfTaskNode => 0;
        public int ColumnNumberOfTaskNode => 0;
        public string ProjectFileOfTaskNode => string.Empty;

        public bool BuildProjectFile(
            string projectFileName,
            string[] targetNames,
            IDictionary globalProperties,
            IDictionary targetOutputs
        ) => false;

        public void LogCustomEvent(CustomBuildEventArgs e) { }

        public void LogErrorEvent(BuildErrorEventArgs e) => Errors.Add(e.Message ?? string.Empty);

        public void LogMessageEvent(BuildMessageEventArgs e) { }

        public void LogWarningEvent(BuildWarningEventArgs e) { }
    }
}
