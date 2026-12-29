// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using OpenSerializers.Json.Discovery;
using Task = Microsoft.Build.Utilities.Task;

namespace OpenSerializers.Json.Tasks;

/// <summary>
/// MSBuild task that discovers DataContract graphs and writes [JsonSerializable] partial contexts
/// before CoreCompile so the built-in STJ generator sees them in a single build.
/// </summary>
public sealed class GenerateOpenJsonSerializerContexts : Task
{
    /// <summary>Compile items from the consuming project (sources the task parses).</summary>
    [Required]
    [SuppressMessage(
        "Performance",
        "CA1819:Properties should not return arrays",
        Justification = "MSBuild task items are ITaskItem[]."
    )]
    public ITaskItem[] CompileFiles { get; set; } = [];

    /// <summary>Reference paths from the consuming project (metadata the task loads).</summary>
    [SuppressMessage(
        "Performance",
        "CA1819:Properties should not return arrays",
        Justification = "MSBuild task items are ITaskItem[]."
    )]
    public ITaskItem[] ReferencePaths { get; set; } = [];

    /// <summary>MSBuild Using items from the consuming project (global usings, aliases, and static imports).</summary>
    [SuppressMessage(
        "Performance",
        "CA1819:Properties should not return arrays",
        Justification = "MSBuild task items are ITaskItem[]."
    )]
    public ITaskItem[] Usings { get; set; } = [];

    /// <summary>Directory under obj/ that receives <c>*.OpenJson.g.cs</c> and the stamp file.</summary>
    [Required]
    public string OutputDirectory { get; set; } = "";

    /// <summary>C# language version forwarded to the discovery parse. Default latest.</summary>
    public string LangVersion { get; set; } = "latest";

    /// <summary>When true, emits T[] roots for array members. Default true.</summary>
    public bool IncludeArrays { get; set; } = true;

    /// <summary>When true, emits List&lt;T&gt; roots for List members. Default true.</summary>
    public bool IncludeList { get; set; } = true;

    /// <summary>When true, also registers closed collection interface types found on members. Default true.</summary>
    public bool IncludeDeclaredCollectionInterfaces { get; set; } = true;

    /// <summary>When true, registers dictionary types found on members. Default true.</summary>
    public bool IncludeDictionaries { get; set; } = true;

    /// <summary>
    /// OSJ0004 open-generic warning mode: summary (default), all, or none.
    /// </summary>
    public string WarnOpenGenerics { get; set; } = "summary";

    /// <summary>Generated <c>*.OpenJson.g.cs</c> files written this run.</summary>
    [Output]
    [SuppressMessage(
        "Performance",
        "CA1819:Properties should not return arrays",
        Justification = "MSBuild task items are ITaskItem[]."
    )]
    public ITaskItem[] GeneratedFiles { get; set; } = [];

    /// <inheritdoc />
    public override bool Execute()
    {
        try
        {
            Directory.CreateDirectory(OutputDirectory);

            var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(ParseLangVersion(LangVersion));
            if (!TryBuildGlobalUsingsSource(Usings, parseOptions, out var globalUsingsSource))
            {
                DeleteStamp(OutputDirectory);
                return false;
            }

            var trees = new List<SyntaxTree>();
            if (globalUsingsSource.Length > 0)
            {
                // SDK ImplicitUsings and <Using> items live in obj/*.GlobalUsings.g.cs, which is
                // often not yet in @(Compile) when this target runs BeforeCompile.
                trees.Add(
                    CSharpSyntaxTree.ParseText(globalUsingsSource, parseOptions, path: "__OpenJson_ImplicitUsings.cs")
                );
            }
            foreach (var item in CompileFiles)
            {
                var path = item.ItemSpec;
                if (!File.Exists(path))
                {
                    continue;
                }

                // Skip previously generated files to avoid feedback loops.
                if (path.EndsWith(".OpenJson.g.cs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var text = File.ReadAllText(path);
                trees.Add(CSharpSyntaxTree.ParseText(text, parseOptions, path));
            }

            var references = new List<MetadataReference>();
            foreach (var item in ReferencePaths)
            {
                TryAddReference(references, item.ItemSpec);
            }

            var compilation = CreateDiscoveryCompilation(trees, references);
            if (compilation.ObjectType.TypeKind == TypeKind.Error)
            {
                var coreLibs = GetCoreLibReferences(compilation, references);
                if (coreLibs.Count > 1)
                {
                    var droppedCoreLibs = new HashSet<MetadataReference>(coreLibs.Skip(1));
                    var filteredReferences = references.Where(r => !droppedCoreLibs.Contains(r)).ToList();
                    compilation = CreateDiscoveryCompilation(trees, filteredReferences);
                }
            }

            if (compilation.ObjectType.TypeKind == TypeKind.Error)
            {
                Log.LogError(
                    "OSJ0006: OpenJson discovery could not resolve a usable core library (System.Object) from ReferencePaths."
                );
                DeleteStamp(OutputDirectory);
                return false;
            }

            var options = new DiscoveryOptions
            {
                IncludeArrays = IncludeArrays,
                IncludeList = IncludeList,
                IncludeDeclaredCollectionInterfaces = IncludeDeclaredCollectionInterfaces,
                IncludeDictionaries = IncludeDictionaries,
                OpenGenericWarningMode = ParseOpenGenericWarningMode(WarnOpenGenerics),
            };

            var result = JsonSerializableRootCollector.Collect(compilation, options);
            foreach (var d in result.Diagnostics)
            {
                LogDiagnostic(d);
            }

            var generated = new List<ITaskItem>();
            var writtenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var context in result.Contexts)
            {
                foreach (var d in context.Diagnostics)
                {
                    LogDiagnostic(d);
                }

                if (!context.IsPartial || !context.DerivesFromJsonSerializerContext)
                {
                    continue;
                }

                var source = OpenJsonContextSourceEmitter.Emit(context);
                var fileName = OpenJsonContextSourceEmitter.GetGeneratedFileName(context);
                var fullPath = Path.Combine(OutputDirectory, fileName);
                WriteIfChanged(fullPath, source);
                generated.Add(new TaskItem(fullPath));
                writtenNames.Add(fileName);
            }

            // Clean stale generated files.
            if (Directory.Exists(OutputDirectory))
            {
                foreach (var existing in Directory.EnumerateFiles(OutputDirectory, "*.OpenJson.g.cs"))
                {
                    var name = Path.GetFileName(existing);
                    if (!writtenNames.Contains(name))
                    {
                        File.Delete(existing);
                    }
                }
            }

            GeneratedFiles = [.. generated];

            // Never stamp a failed or empty-but-expected generation run. A stamp without
            // *.OpenJson.g.cs makes the MSBuild target look up-to-date forever.
            if (Log.HasLoggedErrors)
            {
                DeleteStamp(OutputDirectory);
                return false;
            }

            if (
                result.Contexts.Any(static c => c.IsPartial && c.DerivesFromJsonSerializerContext)
                && generated.Count == 0
            )
            {
                Log.LogError("OSJ0006: OpenJson contexts were discovered but no generated sources were written.");
                DeleteStamp(OutputDirectory);
                return false;
            }

            WriteStamp(OutputDirectory, generated);
            return true;
        }
        // MSBuild tasks convert unexpected exceptions to LogError so the build
        // reports OSJ0006 instead of an unhandled task crash.
#pragma warning disable CA1031
        catch (Exception ex)
        {
            Log.LogError("OSJ0006: Failed to generate OpenJson serializer contexts: {0}", ex.ToString());
            return false;
        }
#pragma warning restore CA1031
    }

    private void LogDiagnostic(DiscoveryDiagnostic d)
    {
        switch (d.Severity)
        {
            case DiscoveryDiagnosticSeverity.Error:
                Log.LogError("{0}: {1}", d.Id, d.Message);
                break;
            case DiscoveryDiagnosticSeverity.Warning:
                Log.LogWarning("{0}: {1}", d.Id, d.Message);
                break;
            default:
                Log.LogMessage(MessageImportance.Normal, "{0}: {1}", d.Id, d.Message);
                break;
        }
    }

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private bool TryBuildGlobalUsingsSource(ITaskItem[] usings, CSharpParseOptions parseOptions, out string source)
    {
        if (usings.Length == 0)
        {
            source = string.Empty;
            return true;
        }

        var lines = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in usings)
        {
            var target = item.ItemSpec?.Trim() ?? string.Empty;
            var alias = item.GetMetadata("Alias")?.Trim() ?? string.Empty;
            var isStatic = string.Equals(
                item.GetMetadata("Static")?.Trim(),
                "true",
                StringComparison.OrdinalIgnoreCase
            );

            if (target.Length == 0 || HasDisallowedUsingText(target) || HasDisallowedUsingText(alias))
            {
                Log.LogError("OSJ0006: Invalid <Using> item metadata for OpenJson discovery.");
                source = string.Empty;
                return false;
            }

            if (alias.Length > 0 && isStatic)
            {
                Log.LogError("OSJ0006: A <Using> item cannot specify both Alias and Static=true.");
                source = string.Empty;
                return false;
            }

            var line =
                alias.Length > 0 ? $"global using {alias} = {target};"
                : isStatic ? $"global using static {target};"
                : $"global using {target};";

            var tree = CSharpSyntaxTree.ParseText(line, parseOptions);
            var root = tree.GetRoot();
            if (
                tree.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)
                || root is not CompilationUnitSyntax { Members.Count: 0, Usings.Count: 1 }
            )
            {
                Log.LogError("OSJ0006: Invalid <Using> directive syntax for OpenJson discovery.");
                source = string.Empty;
                return false;
            }

            lines.Add(line);
        }

        var ordered = lines.OrderBy(static l => l, StringComparer.Ordinal).ToList();
        source = string.Join("\n", ordered);
        return true;
    }

    private static bool HasDisallowedUsingText(string value)
    {
        if (
            value.Contains("//", StringComparison.Ordinal)
            || value.Contains("/*", StringComparison.Ordinal)
            || value.Contains("*/", StringComparison.Ordinal)
        )
        {
            return true;
        }

        foreach (var ch in value)
        {
            if (char.IsControl(ch) || ch is ';' or '{' or '}' or '#' or '"' or '\'')
            {
                return true;
            }
        }

        return false;
    }

    private static OpenGenericWarningMode ParseOpenGenericWarningMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return OpenGenericWarningMode.Summary;
        }

        return value.Trim().ToUpperInvariant() switch
        {
            "ALL" or "VERBOSE" or "EACH" => OpenGenericWarningMode.All,
            "NONE" or "OFF" or "FALSE" or "0" => OpenGenericWarningMode.None,
            "SUMMARY" or "ONE" or "DEFAULT" or "TRUE" or "1" => OpenGenericWarningMode.Summary,
            _ => OpenGenericWarningMode.Summary,
        };
    }

    private static void WriteIfChanged(string path, string content)
    {
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path);
            if (string.Equals(existing, content, StringComparison.Ordinal))
            {
                return;
            }
        }

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, Encoding.UTF8);
        File.Copy(tmp, path, overwrite: true);
        File.Delete(tmp);
    }

    private static void WriteStamp(string outputDirectory, List<ITaskItem> generated)
    {
        Directory.CreateDirectory(outputDirectory);
        var stamp = Path.Combine(outputDirectory, "stamp.openjson");
        // Paths only (no timestamp). An empty stamp is valid: the project has no
        // contexts, and InvalidateStaleStamp must not treat that as stale.
        // Always rewrite so the stamp is newer than Inputs after this run.
        var payload = new StringBuilder();
        foreach (
            var path in generated
                .Select(static g => g.ItemSpec)
                .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
        )
        {
            payload.AppendLine(path);
        }

        File.WriteAllText(stamp, payload.ToString(), Utf8NoBom);
    }

    private static void DeleteStamp(string outputDirectory)
    {
        var stamp = Path.Combine(outputDirectory, "stamp.openjson");
        if (File.Exists(stamp))
        {
            File.Delete(stamp);
        }
    }

    private static CSharpCompilation CreateDiscoveryCompilation(
        List<SyntaxTree> trees,
        List<MetadataReference> references
    ) =>
        CSharpCompilation.Create(
            assemblyName: "OpenJson_Discovery_Assembly",
            syntaxTrees: trees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

    private static List<MetadataReference> GetCoreLibReferences(
        CSharpCompilation compilation,
        List<MetadataReference> references
    )
    {
        var coreLibs = new List<MetadataReference>();
        foreach (var reference in references)
        {
            if (
                compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly
                && assembly.Modules.All(static m => m.ReferencedAssemblies.IsEmpty)
                && assembly.GetTypeByMetadataName("System.Object")
                    is { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public, BaseType: null }
            )
            {
                coreLibs.Add(reference);
            }
        }

        return coreLibs;
    }

    private static void TryAddReference(List<MetadataReference> references, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        if (
            references
                .OfType<PortableExecutableReference>()
                .Any(r => string.Equals(r.FilePath, path, StringComparison.OrdinalIgnoreCase))
        )
        {
            return;
        }

        references.Add(MetadataReference.CreateFromFile(path));
    }

    private static LanguageVersion ParseLangVersion(string? value)
    {
        if (
            string.IsNullOrWhiteSpace(value)
            || value.Equals("latest", StringComparison.OrdinalIgnoreCase)
            || value.Equals("preview", StringComparison.OrdinalIgnoreCase)
        )
        {
            return LanguageVersion.Preview;
        }

        return LanguageVersionFacts.TryParse(value, out var lv) ? lv : LanguageVersion.Preview;
    }
}
