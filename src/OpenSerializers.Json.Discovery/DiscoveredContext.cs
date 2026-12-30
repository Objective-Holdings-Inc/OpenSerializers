// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Collections.Immutable;

namespace OpenSerializers.Json.Discovery;

/// <summary>
/// A partial <c>JsonSerializerContext</c> discovered in the compilation, with the roots to emit.
/// </summary>
public sealed class DiscoveredContext
{
    /// <summary>
    /// Creates a discovered context record.
    /// </summary>
    /// <param name="namespaceName">Containing namespace, or empty for the global namespace.</param>
    /// <param name="typeName">Simple type name of the context.</param>
    /// <param name="accessibility">C# accessibility keyword to emit (<c>public</c>, <c>internal</c>, …).</param>
    /// <param name="isPartial">True when the type is declared partial (required to emit).</param>
    /// <param name="derivesFromJsonSerializerContext">True when the type derives from JsonSerializerContext.</param>
    /// <param name="roots">Roots to emit as <c>[JsonSerializable]</c> attributes.</param>
    /// <param name="diagnostics">Per-context diagnostics (OSJ0003 when the type cannot be emitted).</param>
    /// <param name="emitMetadataGenerationMode">When true, emit Metadata-only STJ source-gen on the generated partial.</param>
    /// <param name="emitJsonSerializerContextBase">When true, emit <c>: global::System.Text.Json.Serialization.JsonSerializerContext</c> on the generated partial.</param>
    /// <param name="emitOpenJsonContextInterface">When true, implement <c>global::OpenSerializers.Json.IOpenJsonSerializerContext</c> on the generated partial.</param>
    public DiscoveredContext(
        string namespaceName,
        string typeName,
        string accessibility,
        bool isPartial,
        bool derivesFromJsonSerializerContext,
        ImmutableArray<DiscoveredRoot> roots,
        ImmutableArray<DiscoveryDiagnostic> diagnostics,
        bool emitMetadataGenerationMode = false,
        bool emitJsonSerializerContextBase = false,
        bool emitOpenJsonContextInterface = false
    )
    {
        NamespaceName = namespaceName;
        TypeName = typeName;
        Accessibility = accessibility;
        IsPartial = isPartial;
        DerivesFromJsonSerializerContext = derivesFromJsonSerializerContext;
        Roots = roots;
        Diagnostics = diagnostics;
        EmitMetadataGenerationMode = emitMetadataGenerationMode;
        EmitJsonSerializerContextBase = emitJsonSerializerContextBase;
        EmitOpenJsonContextInterface = emitOpenJsonContextInterface;
    }

    /// <summary>Containing namespace, or empty for the global namespace.</summary>
    public string NamespaceName { get; }

    /// <summary>Simple type name of the context.</summary>
    public string TypeName { get; }

    /// <summary>C# accessibility keyword to emit (<c>public</c>, <c>internal</c>, …).</summary>
    public string Accessibility { get; }

    /// <summary>True when the type is declared partial (required to emit).</summary>
    public bool IsPartial { get; }

    /// <summary>True when the type derives from JsonSerializerContext.</summary>
    public bool DerivesFromJsonSerializerContext { get; }

    /// <summary>Roots to emit as [JsonSerializable] attributes.</summary>
    public ImmutableArray<DiscoveredRoot> Roots { get; }

    /// <summary>
    /// Convenience projection of <see cref="Roots"/> type display names (stable order).
    /// Prefer <see cref="Roots"/> when TypeInfoPropertyName matters.
    /// </summary>
    public ImmutableArray<string> RootTypeDisplayNames => [.. Roots.Select(static r => r.TypeDisplayName)];

    /// <summary>Per-context diagnostics (OSJ0003 when the type cannot be emitted).</summary>
    public ImmutableArray<DiscoveryDiagnostic> Diagnostics { get; }

    /// <summary>
    /// When true, the generated partial emits Metadata-only STJ source-gen
    /// (no duplicate <c>JsonSourceGenerationOptions</c> on the user partial).
    /// </summary>
    public bool EmitMetadataGenerationMode { get; }

    /// <summary>
    /// When true, the generated partial declares
    /// <c>: global::System.Text.Json.Serialization.JsonSerializerContext</c>.
    /// </summary>
    public bool EmitJsonSerializerContextBase { get; }

    /// <summary>
    /// When true, the generated partial implements
    /// <c>global::OpenSerializers.Json.IOpenJsonSerializerContext</c> and forwards
    /// <c>DefaultContext</c> to <c>Default</c> so <c>AddOpenJsonContext</c> needs no reflection.
    /// </summary>
    public bool EmitOpenJsonContextInterface { get; }

    /// <summary>Namespace-qualified metadata name, or the simple name in the global namespace.</summary>
    public string FullyQualifiedMetadataName =>
        string.IsNullOrEmpty(NamespaceName) ? TypeName : NamespaceName + "." + TypeName;
}
