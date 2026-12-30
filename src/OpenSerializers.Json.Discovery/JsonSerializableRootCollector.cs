// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace OpenSerializers.Json.Discovery;

/// <summary>
/// Discovers DataContract graphs and OpenJsonSerializerContext partials in a compilation.
/// </summary>
public static class JsonSerializableRootCollector
{
    private const int MAX_CONSTRUCTED_TYPE_DEPTH = 32;
    private const int MAX_CONSTRUCTED_TYPE_NODES = 256;
    private const int MAX_CONSTRUCTED_INSTANCES_PER_DEFINITION = 256;
    private const int MAX_REACHABLE_TYPES = 4096;
    private const int MAX_AMBIGUOUS_EXPANSIONS = 32;

    private readonly record struct RootEntry(DiscoveredRoot Root, string DefaultStjName);

    private readonly record struct SafetyWalkSymbols(
        INamedTypeSymbol? DataMemberAttr,
        INamedTypeSymbol? IgnoreDataMemberAttr,
        INamedTypeSymbol? JsonIgnoreAttr,
        INamedTypeSymbol? JsonIncludeAttr,
        INamedTypeSymbol? JsonDerivedTypeAttr,
        INamedTypeSymbol? JsonConstructorAttr,
        INamedTypeSymbol? JsonPolymorphicAttr,
        INamedTypeSymbol? UnionAttr,
        bool ContextInfersClosedPolymorphism
    );

    private enum DiscoveryLimitKind
    {
        None,
        ConstructedTypeDepthOrNodes,
        PerDefinitionInstances,
        TotalReachableTypes,
        AmbiguousExpansions,
    }

    private enum SafetyFailureKind
    {
        None,
        NonJsonFrameworkType,
        UnresolvableDerivedType,
    }

    /// <summary>
    /// Walks <paramref name="compilation"/> for <c>[OpenJsonSerializerContext]</c> partials and
    /// <c>[DataContract]</c> graphs, and returns the roots each context should emit.
    /// </summary>
    /// <param name="compilation">Compilation to walk. Must not be null.</param>
    public static DiscoveryResult Collect(Compilation compilation) => Collect(compilation, options: null);

    /// <summary>
    /// Walks <paramref name="compilation"/> for <c>[OpenJsonSerializerContext]</c> partials and
    /// <c>[DataContract]</c> graphs, and returns the roots each context should emit.
    /// </summary>
    /// <param name="compilation">Compilation to walk. Must not be null.</param>
    /// <param name="options">Collection-root and OSJ0004 options. Null uses defaults.</param>
    public static DiscoveryResult Collect(Compilation compilation, DiscoveryOptions? options)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        options ??= new DiscoveryOptions();
        var diagnostics = ImmutableArray.CreateBuilder<DiscoveryDiagnostic>();
        var contexts = ImmutableArray.CreateBuilder<DiscoveredContext>();

        var dataContractAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.DATA_CONTRACT);
        var dataMemberAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.DATA_MEMBER);
        var ignoreDataMemberAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.IGNORE_DATA_MEMBER);
        var jsonIgnoreAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_IGNORE);
        var jsonIncludeAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_INCLUDE);
        var jsonDerivedTypeAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_DERIVED_TYPE);
        var jsonConstructorAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_CONSTRUCTOR);
        var jsonPolymorphicAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_POLYMORPHIC);
        var jsonSourceGenOptionsAttr = compilation.GetTypeByMetadataName(
            WellKnownTypeNames.JSON_SOURCE_GENERATION_OPTIONS
        );
        var unionAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.UNION_ATTRIBUTE);
        var openJsonAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.OPEN_JSON_SERIALIZER_CONTEXT);
        var jsonContextBase = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_SERIALIZER_CONTEXT);

        if (openJsonAttr is null)
        {
            diagnostics.Add(
                new DiscoveryDiagnostic(
                    "OSJ0001",
                    DiscoveryDiagnosticSeverity.Info,
                    "OpenJsonSerializerContextAttribute type was not found in referenced assemblies."
                )
            );
        }

        var contextSymbols = FindContextTypes(compilation, openJsonAttr).ToList();
        if (contextSymbols.Count == 0)
        {
            diagnostics.Add(
                new DiscoveryDiagnostic(
                    "OSJ0001",
                    DiscoveryDiagnosticSeverity.Info,
                    openJsonAttr is null
                        ? "No [OpenJsonSerializerContext] types were found (attribute type was not resolvable from references)."
                        : "No [OpenJsonSerializerContext] types were found."
                )
            );
            return new DiscoveryResult(contexts.ToImmutable(), diagnostics.ToImmutable());
        }

        var safetySymbols = new SafetyWalkSymbols(
            dataMemberAttr,
            ignoreDataMemberAttr,
            jsonIgnoreAttr,
            jsonIncludeAttr,
            jsonDerivedTypeAttr,
            jsonConstructorAttr,
            jsonPolymorphicAttr,
            unionAttr,
            HasContextInferClosedTypePolymorphism(compilation, jsonSourceGenOptionsAttr, openJsonAttr, jsonContextBase)
        );

        var roots = CollectRoots(compilation, options, dataContractAttr, safetySymbols, diagnostics);

        if (roots.Length == 0)
        {
            diagnostics.Add(
                new DiscoveryDiagnostic(
                    "OSJ0002",
                    DiscoveryDiagnosticSeverity.Warning,
                    "An OpenJsonSerializerContext was found but no [DataContract] types were discovered."
                )
            );
        }

        foreach (var context in contextSymbols)
        {
            var ctxDiagnostics = ImmutableArray.CreateBuilder<DiscoveryDiagnostic>();
            var isPartial = IsPartialType(context);
            var derives = DerivesFrom(context, jsonContextBase);
            var accessibility = context.DeclaredAccessibility switch
            {
                Accessibility.Public => "public",
                Accessibility.Internal => "internal",
                Accessibility.Protected => "protected",
                Accessibility.Private => "private",
                Accessibility.ProtectedAndInternal => "private protected",
                Accessibility.ProtectedOrInternal => "protected internal",
                _ => "internal",
            };

            if (!isPartial)
            {
                ctxDiagnostics.Add(
                    new DiscoveryDiagnostic(
                        "OSJ0003",
                        DiscoveryDiagnosticSeverity.Error,
                        $"Type '{context.ToDisplayString()}' must be declared partial."
                    )
                );
            }

            if (!derives)
            {
                ctxDiagnostics.Add(
                    new DiscoveryDiagnostic(
                        "OSJ0003",
                        DiscoveryDiagnosticSeverity.Error,
                        $"Type '{context.ToDisplayString()}' must derive from JsonSerializerContext."
                    )
                );
            }

            var ns =
                context.ContainingNamespace?.IsGlobalNamespace == true
                    ? string.Empty
                    : context.ContainingNamespace?.ToDisplayString() ?? string.Empty;

            contexts.Add(
                new DiscoveredContext(
                    ns,
                    context.Name,
                    accessibility,
                    isPartial,
                    derives,
                    roots,
                    ctxDiagnostics.ToImmutable(),
                    emitMetadataGenerationMode: !HasJsonSourceGenerationOptions(context),
                    emitOpenJsonContextInterface: true
                )
            );
        }

        return new DiscoveryResult(contexts.ToImmutable(), diagnostics.ToImmutable());
    }

    /// <summary>
    /// Walks only the supplied <paramref name="roots"/> and their reachable graph in
    /// <paramref name="compilation"/>, without scanning for <c>[OpenJsonSerializerContext]</c>
    /// or other <c>[DataContract]</c> types in the assembly.
    /// </summary>
    /// <param name="compilation">Compilation containing the root types. Must not be null.</param>
    /// <param name="roots">Explicit root type symbols to walk. Must not be null.</param>
    public static DiscoveryResult Collect(Compilation compilation, IReadOnlyList<ITypeSymbol> roots) =>
        Collect(compilation, roots, options: null);

    /// <summary>
    /// Walks only the supplied <paramref name="roots"/> and their reachable graph in
    /// <paramref name="compilation"/>, without scanning for <c>[OpenJsonSerializerContext]</c>
    /// or other <c>[DataContract]</c> types in the assembly.
    /// </summary>
    /// <param name="compilation">Compilation containing the root types. Must not be null.</param>
    /// <param name="roots">Explicit root type symbols to walk. Must not be null.</param>
    /// <param name="options">Collection-root options. Null uses defaults.</param>
    public static DiscoveryResult Collect(
        Compilation compilation,
        IReadOnlyList<ITypeSymbol> roots,
        DiscoveryOptions? options
    )
    {
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentNullException.ThrowIfNull(roots);
        options ??= new DiscoveryOptions();

        var diagnostics = ImmutableArray.CreateBuilder<DiscoveryDiagnostic>();
        var queue = new Queue<ITypeSymbol>();
        var explicitRoots = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var genericInheritanceWarned = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var safetyCache = new Dictionary<ITypeSymbol, SafetyFailureKind>(SymbolEqualityComparer.Default);
        var limitCache = new Dictionary<ITypeSymbol, bool>(SymbolEqualityComparer.Default);

        var dataContractAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.DATA_CONTRACT);
        var dataMemberAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.DATA_MEMBER);
        var ignoreDataMemberAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.IGNORE_DATA_MEMBER);
        var jsonIgnoreAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_IGNORE);
        var jsonIncludeAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_INCLUDE);
        var jsonDerivedTypeAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_DERIVED_TYPE);
        var jsonConstructorAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_CONSTRUCTOR);
        var jsonPolymorphicAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_POLYMORPHIC);
        var jsonSourceGenOptionsAttr = compilation.GetTypeByMetadataName(
            WellKnownTypeNames.JSON_SOURCE_GENERATION_OPTIONS
        );
        var unionAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.UNION_ATTRIBUTE);
        var openJsonAttr = compilation.GetTypeByMetadataName(WellKnownTypeNames.OPEN_JSON_SERIALIZER_CONTEXT);
        var jsonContextBase = compilation.GetTypeByMetadataName(WellKnownTypeNames.JSON_SERIALIZER_CONTEXT);

        var safetySymbols = new SafetyWalkSymbols(
            dataMemberAttr,
            ignoreDataMemberAttr,
            jsonIgnoreAttr,
            jsonIncludeAttr,
            jsonDerivedTypeAttr,
            jsonConstructorAttr,
            jsonPolymorphicAttr,
            unionAttr,
            HasContextInferClosedTypePolymorphism(compilation, jsonSourceGenOptionsAttr, openJsonAttr, jsonContextBase)
        );

        for (var i = 0; i < roots.Count; i++)
        {
            TryEnqueueExplicitRoot(
                compilation,
                roots[i],
                i,
                dataContractAttr,
                safetySymbols,
                safetyCache,
                limitCache,
                genericInheritanceWarned,
                diagnostics,
                explicitRoots,
                queue
            );
        }

        var discoveredRoots = WalkQueuedRoots(
            compilation,
            queue,
            options,
            dataContractAttr,
            safetySymbols,
            genericInheritanceWarned,
            safetyCache,
            limitCache,
            diagnostics,
            explicitRoots
        );

        var context = new DiscoveredContext(
            string.Empty,
            "OpenJsonSerializerContext",
            "internal",
            isPartial: true,
            derivesFromJsonSerializerContext: true,
            discoveredRoots,
            [],
            emitMetadataGenerationMode: true,
            emitJsonSerializerContextBase: true
        );

        return new DiscoveryResult([context], diagnostics.ToImmutable());
    }

    private static void TryEnqueueExplicitRoot(
        Compilation compilation,
        ITypeSymbol? root,
        int index,
        INamedTypeSymbol? dataContractAttr,
        SafetyWalkSymbols safetySymbols,
        Dictionary<ITypeSymbol, SafetyFailureKind> safetyCache,
        Dictionary<ITypeSymbol, bool> limitCache,
        HashSet<INamedTypeSymbol> genericInheritanceWarned,
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics,
        HashSet<ITypeSymbol> explicitRoots,
        Queue<ITypeSymbol> queue
    )
    {
        if (root is null)
        {
            diagnostics.Add(
                new DiscoveryDiagnostic(
                    "OSJ0010",
                    DiscoveryDiagnosticSeverity.Error,
                    $"Explicit root at index {index.ToString(CultureInfo.InvariantCulture)} is null and cannot be a System.Text.Json root."
                )
            );
            return;
        }

        var normalizedRoot = StripNrt(root);
        if (ExceedsConstructedTypeLimits(normalizedRoot, limitCache))
        {
            ReportConstructedTypeLimitExceeded(
                diagnostics,
                normalizedRoot,
                isExplicitRoot: true,
                DiscoveryLimitKind.ConstructedTypeDepthOrNodes
            );
            return;
        }

        if (normalizedRoot is ITypeParameterSymbol)
        {
            diagnostics.Add(
                new DiscoveryDiagnostic(
                    "OSJ0010",
                    DiscoveryDiagnosticSeverity.Error,
                    $"Explicit root '{root.ToDisplayString()}' cannot be a System.Text.Json root."
                )
            );
            return;
        }

        if (TryFindOpenGenericOrNestedTypeParameter(normalizedRoot, out var openGenericType))
        {
            diagnostics.Add(
                new DiscoveryDiagnostic(
                    "OSJ0004",
                    DiscoveryDiagnosticSeverity.Error,
                    $"Explicit open generic root '{root.ToDisplayString()}' cannot be a System.Text.Json root."
                )
            );
            if (openGenericType is not null)
            {
                DiagnoseGenericDtoInheritance(openGenericType, dataContractAttr, diagnostics, genericInheritanceWarned);
            }

            return;
        }

        if (TryGetUnusableRootReason(compilation, normalizedRoot, out var unusableReason))
        {
            diagnostics.Add(
                new DiscoveryDiagnostic(
                    "OSJ0010",
                    DiscoveryDiagnosticSeverity.Error,
                    $"Explicit root '{root.ToDisplayString()}' {unusableReason} and cannot be a System.Text.Json root."
                )
            );
            return;
        }

        var safetyFailure = AnalyzeGraphSafety(
            compilation,
            normalizedRoot,
            safetySymbols,
            safetyCache,
            limitCache,
            out var limitExceeded
        );
        if (limitExceeded != DiscoveryLimitKind.None)
        {
            ReportConstructedTypeLimitExceeded(diagnostics, normalizedRoot, isExplicitRoot: true, limitExceeded);
            return;
        }

        if (safetyFailure == SafetyFailureKind.NonJsonFrameworkType)
        {
            diagnostics.Add(
                new DiscoveryDiagnostic(
                    "OSJ0010",
                    DiscoveryDiagnosticSeverity.Error,
                    $"Explicit root '{root.ToDisplayString()}' cannot be serialized as JSON because it is or references a non-JSON framework type."
                )
            );
            return;
        }

        if (safetyFailure == SafetyFailureKind.UnresolvableDerivedType)
        {
            ReportUnresolvableDerivedType(diagnostics, normalizedRoot, isExplicitRoot: true);
            return;
        }

        explicitRoots.Add(normalizedRoot);
        queue.Enqueue(normalizedRoot);
    }

    private static bool TryFindOpenGenericOrNestedTypeParameter(ITypeSymbol root, out INamedTypeSymbol? openGenericType)
    {
        openGenericType = null;
        var visitedNodes = 0;
        var stack = new Stack<ITypeSymbol>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            if (++visitedNodes > MAX_CONSTRUCTED_TYPE_NODES)
            {
                return false;
            }

            var current = stack.Pop();
            switch (current)
            {
                case ITypeParameterSymbol:
                    return true;
                case IArrayTypeSymbol array:
                    stack.Push(array.ElementType);
                    break;
                case IPointerTypeSymbol pointer:
                    stack.Push(pointer.PointedAtType);
                    break;
                case IFunctionPointerTypeSymbol fnPtr:
                    stack.Push(fnPtr.Signature.ReturnType);
                    foreach (var param in fnPtr.Signature.Parameters)
                    {
                        stack.Push(param.Type);
                    }

                    break;
                case INamedTypeSymbol named:
                    if (named.IsTupleType && !named.TupleElements.IsEmpty)
                    {
                        foreach (var element in named.TupleElements)
                        {
                            stack.Push(element.Type);
                        }

                        break;
                    }

                    if (IsOpenGeneric(named))
                    {
                        openGenericType = named;
                        return true;
                    }

                    foreach (var arg in named.TypeArguments)
                    {
                        stack.Push(arg);
                    }

                    if (named.ContainingType is not null)
                    {
                        stack.Push(named.ContainingType);
                    }

                    break;
            }
        }

        return false;
    }

    private static bool TryGetUnusableRootReason(Compilation compilation, ITypeSymbol root, out string? reason)
    {
        reason = null;
        var visitedNodes = 0;
        var stack = new Stack<(ITypeSymbol Type, bool IsContainingType)>();
        stack.Push((root, false));

        while (stack.Count > 0)
        {
            if (++visitedNodes > MAX_CONSTRUCTED_TYPE_NODES)
            {
                reason =
                    $"exceeds the maximum constructed-type node limit of {MAX_CONSTRUCTED_TYPE_NODES.ToString(CultureInfo.InvariantCulture)}";
                return true;
            }

            var (raw, isContainingType) = stack.Pop();
            var current = StripNrt(raw);

            if (isContainingType)
            {
                if (current is INamedTypeSymbol container)
                {
                    if (!HasValidNamedTypeIdentifiers(container))
                    {
                        reason = "contains an invalid C# identifier";
                        return true;
                    }

                    if (container.IsFileLocal)
                    {
                        reason = "is file-local";
                        return true;
                    }

                    if (!compilation.IsSymbolAccessibleWithin(container, compilation.Assembly))
                    {
                        reason = "is not accessible from the compilation assembly";
                        return true;
                    }

                    foreach (var arg in container.TypeArguments)
                    {
                        stack.Push((arg, false));
                    }

                    if (container.ContainingType is not null)
                    {
                        stack.Push((container.ContainingType, true));
                    }
                }

                continue;
            }

            if (current.SpecialType == SpecialType.System_Object)
            {
                reason = "is System.Object";
                return true;
            }

            if (current.SpecialType == SpecialType.System_Void)
            {
                reason = "is System.Void";
                return true;
            }

            if (current.IsRefLikeType)
            {
                reason = "is a ref-like type";
                return true;
            }

            if (current is IDynamicTypeSymbol)
            {
                reason = "is dynamic";
                return true;
            }

            if (current is IArrayTypeSymbol array)
            {
                stack.Push((array.ElementType, false));
                continue;
            }

            if (current is IErrorTypeSymbol error)
            {
                if (error.IsTupleType && !error.TupleElements.IsEmpty)
                {
                    foreach (var element in error.TupleElements)
                    {
                        stack.Push((element.Type, false));
                    }

                    continue;
                }

                if (TryResolveUnanimousAmbiguousCandidate(error, out var candidate))
                {
                    if (candidate.SpecialType == SpecialType.System_Object)
                    {
                        reason = "is System.Object";
                        return true;
                    }

                    if (candidate.SpecialType == SpecialType.System_Void)
                    {
                        reason = "is System.Void";
                        return true;
                    }

                    if (candidate.IsRefLikeType)
                    {
                        reason = "is a ref-like type";
                        return true;
                    }

                    if (candidate.IsFileLocal)
                    {
                        reason = "is file-local";
                        return true;
                    }

                    if (!compilation.IsSymbolAccessibleWithin(candidate, compilation.Assembly))
                    {
                        reason = "is not accessible from the compilation assembly";
                        return true;
                    }

                    if (candidate.IsStatic)
                    {
                        reason = "is static";
                        return true;
                    }

                    if (
                        candidate.TypeKind
                        is TypeKind.TypeParameter
                            or TypeKind.Delegate
                            or TypeKind.Error
                            or TypeKind.Unknown
                    )
                    {
                        reason = "is not a serializable type kind";
                        return true;
                    }

                    if (candidate.ContainingType is not null)
                    {
                        stack.Push((candidate.ContainingType, true));
                    }

                    if (
                        candidate.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                        && error.TypeArguments.Length == 1
                    )
                    {
                        stack.Push((error.TypeArguments[0], false));
                        continue;
                    }

                    var isCandidateCollectionOrDictionary =
                        IsKnownCollectionDefinition(candidate.OriginalDefinition)
                        || IsKnownDictionaryDefinition(candidate.OriginalDefinition)
                        || IsSupportedCollection(candidate, out _)
                        || IsSupportedDictionary(candidate, out _, out _);
                    if (candidate.TypeKind == TypeKind.Interface && !isCandidateCollectionOrDictionary)
                    {
                        reason = "is a non-collection interface";
                        return true;
                    }

                    if (
                        candidate.TypeKind == TypeKind.Class
                        && candidate.IsAbstract
                        && !isCandidateCollectionOrDictionary
                    )
                    {
                        reason = "is abstract";
                        return true;
                    }

                    foreach (var arg in error.TypeArguments)
                    {
                        stack.Push((arg, false));
                    }

                    continue;
                }

                var isKnownErrorCollection =
                    error.CandidateSymbols.IsEmpty
                    && (
                        (error.TypeArguments.Length == 1 && IsKnownCollectionTypeName(error.Name))
                        || (error.TypeArguments.Length == 2 && IsKnownDictionaryTypeName(error.Name))
                    );
                if (!isKnownErrorCollection)
                {
                    reason = "is an unresolved error type";
                    return true;
                }

                if (!HasValidNamedTypeIdentifiers(error))
                {
                    reason = "contains an invalid C# identifier";
                    return true;
                }

                foreach (var arg in error.TypeArguments)
                {
                    stack.Push((arg, false));
                }

                continue;
            }

            if (current is INamedTypeSymbol named)
            {
                if (named.IsTupleType && !named.TupleElements.IsEmpty)
                {
                    foreach (var element in named.TupleElements)
                    {
                        stack.Push((element.Type, false));
                    }

                    continue;
                }

                if (!HasValidNamedTypeIdentifiers(named))
                {
                    reason = "contains an invalid C# identifier";
                    return true;
                }

                if (named.IsFileLocal)
                {
                    reason = "is file-local";
                    return true;
                }

                if (!compilation.IsSymbolAccessibleWithin(named, compilation.Assembly))
                {
                    reason = "is not accessible from the compilation assembly";
                    return true;
                }

                if (named.IsStatic)
                {
                    reason = "is static";
                    return true;
                }

                if (named.TypeKind is TypeKind.TypeParameter or TypeKind.Delegate or TypeKind.Error or TypeKind.Unknown)
                {
                    reason = "is not a serializable type kind";
                    return true;
                }

                if (named.ContainingType is not null)
                {
                    stack.Push((named.ContainingType, true));
                }

                if (
                    named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                    && named.TypeArguments.Length == 1
                )
                {
                    stack.Push((named.TypeArguments[0], false));
                    continue;
                }

                var isCollectionOrDictionary =
                    IsSupportedCollection(named, out _) || IsSupportedDictionary(named, out _, out _);
                if (named.TypeKind == TypeKind.Interface && !isCollectionOrDictionary)
                {
                    reason = "is a non-collection interface";
                    return true;
                }

                if (named.TypeKind == TypeKind.Class && named.IsAbstract && !isCollectionOrDictionary)
                {
                    reason = "is abstract";
                    return true;
                }

                foreach (var arg in named.TypeArguments)
                {
                    stack.Push((arg, false));
                }

                continue;
            }

            reason = "is not a serializable type kind";
            return true;
        }

        return false;
    }

    private static bool TryGetReachableTypeInvalidReason(Compilation compilation, ITypeSymbol root, out string? reason)
    {
        reason = null;
        var visitedNodes = 0;
        var stack = new Stack<ITypeSymbol>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            if (++visitedNodes > MAX_CONSTRUCTED_TYPE_NODES)
            {
                reason =
                    $"exceeds the maximum constructed-type node limit of {MAX_CONSTRUCTED_TYPE_NODES.ToString(CultureInfo.InvariantCulture)}";
                return true;
            }

            var current = StripNrt(stack.Pop());
            switch (current)
            {
                case IArrayTypeSymbol array:
                    stack.Push(array.ElementType);
                    break;
                case IPointerTypeSymbol:
                    reason = "is a pointer type";
                    return true;
                case IFunctionPointerTypeSymbol:
                    reason = "is a function pointer type";
                    return true;
                case IDynamicTypeSymbol:
                    reason = "is dynamic";
                    return true;
                case IErrorTypeSymbol error:
                    if (error.IsTupleType && !error.TupleElements.IsEmpty)
                    {
                        foreach (var element in error.TupleElements)
                        {
                            stack.Push(element.Type);
                        }

                        break;
                    }

                    if (TryResolveUnanimousAmbiguousCandidate(error, out var candidate))
                    {
                        if (candidate.IsFileLocal)
                        {
                            reason = "is file-local";
                            return true;
                        }

                        if (!compilation.IsSymbolAccessibleWithin(candidate, compilation.Assembly))
                        {
                            reason = "is not accessible from the compilation assembly";
                            return true;
                        }

                        if (candidate.ContainingType is not null)
                        {
                            stack.Push(candidate.ContainingType);
                        }
                    }
                    else if (!HasValidNamedTypeIdentifiers(error))
                    {
                        reason = "contains an invalid C# identifier";
                        return true;
                    }

                    foreach (var arg in error.TypeArguments)
                    {
                        stack.Push(arg);
                    }

                    break;
                case INamedTypeSymbol named:
                    if (named.IsTupleType && !named.TupleElements.IsEmpty)
                    {
                        foreach (var element in named.TupleElements)
                        {
                            stack.Push(element.Type);
                        }

                        break;
                    }

                    if (!HasValidNamedTypeIdentifiers(named))
                    {
                        reason = "contains an invalid C# identifier";
                        return true;
                    }

                    if (named.IsFileLocal)
                    {
                        reason = "is file-local";
                        return true;
                    }

                    if (!compilation.IsSymbolAccessibleWithin(named, compilation.Assembly))
                    {
                        reason = "is not accessible from the compilation assembly";
                        return true;
                    }

                    foreach (var arg in named.TypeArguments)
                    {
                        stack.Push(arg);
                    }

                    if (named.ContainingType is not null)
                    {
                        stack.Push(named.ContainingType);
                    }

                    break;
                default:
                    reason = "is not a serializable type kind";
                    return true;
            }
        }

        return false;
    }

    private static bool HasValidNamedTypeIdentifiers(INamedTypeSymbol named)
    {
        if (named.IsTupleType && !named.TupleElements.IsEmpty)
        {
            return named.TupleUnderlyingType is not { } underlying
                || underlying is IErrorTypeSymbol
                || HasValidNamedTypeIdentifiers(underlying);
        }

        for (var current = named; current is not null; current = current.ContainingType)
        {
            if (!SyntaxFacts.IsValidIdentifier(current.Name))
            {
                return false;
            }
        }

        for (var ns = named.ContainingNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
        {
            if (!SyntaxFacts.IsValidIdentifier(ns.Name))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ExceedsConstructedTypeLimits(ITypeSymbol type, Dictionary<ITypeSymbol, bool> cache)
    {
        if (cache.TryGetValue(type, out var cached))
        {
            return cached;
        }

        var visitedNodes = 0;
        var stack = new Stack<(ITypeSymbol Type, int Depth)>();
        stack.Push((type, 1));

        while (stack.Count > 0)
        {
            var (current, depth) = stack.Pop();
            visitedNodes++;
            if (depth > MAX_CONSTRUCTED_TYPE_DEPTH || visitedNodes > MAX_CONSTRUCTED_TYPE_NODES)
            {
                cache[type] = true;
                return true;
            }

            if (
                !SymbolEqualityComparer.Default.Equals(current, type)
                && cache.TryGetValue(current, out var childCached)
                && childCached
            )
            {
                cache[type] = true;
                return true;
            }

            switch (current)
            {
                case IArrayTypeSymbol array:
                    stack.Push((array.ElementType, depth + 1));
                    break;
                case IPointerTypeSymbol pointer:
                    stack.Push((pointer.PointedAtType, depth + 1));
                    break;
                case IFunctionPointerTypeSymbol fnPtr:
                    stack.Push((fnPtr.Signature.ReturnType, depth + 1));
                    foreach (var param in fnPtr.Signature.Parameters)
                    {
                        stack.Push((param.Type, depth + 1));
                    }

                    break;
                case INamedTypeSymbol named:
                    if (named.IsTupleType && !named.TupleElements.IsEmpty)
                    {
                        foreach (var element in named.TupleElements)
                        {
                            stack.Push((element.Type, depth + 1));
                        }

                        break;
                    }

                    foreach (var arg in named.TypeArguments)
                    {
                        stack.Push((arg, depth + 1));
                    }

                    if (named.ContainingType is not null)
                    {
                        stack.Push((named.ContainingType, depth + 1));
                    }

                    break;
            }
        }

        cache[type] = false;
        return false;
    }

    private static string FormatBoundedTypeName(ITypeSymbol type) =>
        type switch
        {
            INamedTypeSymbol named => named.OriginalDefinition.ToDisplayString(),
            IArrayTypeSymbol => "array type",
            IPointerTypeSymbol => "pointer type",
            IFunctionPointerTypeSymbol => "function pointer type",
            IDynamicTypeSymbol => "dynamic",
            _ => type.Name is { Length: > 0 } name ? name : type.TypeKind.ToString(),
        };

    private static IEnumerable<INamedTypeSymbol> FindContextTypes(
        Compilation compilation,
        INamedTypeSymbol? openJsonAttr
    )
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            var root = tree.GetRoot();
            foreach (var decl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(decl) is not INamedTypeSymbol symbol)
                {
                    continue;
                }

                if (HasOpenJsonContextAttribute(symbol, openJsonAttr))
                {
                    yield return symbol;
                }
            }
        }
    }

    private static bool HasOpenJsonContextAttribute(INamedTypeSymbol symbol, INamedTypeSymbol? openJsonAttr)
    {
        if (openJsonAttr is not null && HasAttribute(symbol, openJsonAttr))
        {
            return true;
        }

        // Fallback when the attribute assembly isn't fully resolvable in the task compilation.
        foreach (var attribute in symbol.GetAttributes())
        {
            var name = attribute.AttributeClass?.Name;
            if (name is "OpenJsonSerializerContextAttribute" or "OpenJsonSerializerContext")
            {
                return true;
            }

            var display = attribute.AttributeClass?.ToDisplayString();
            if (display is not null && display.EndsWith("OpenJsonSerializerContextAttribute", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasJsonSourceGenerationOptions(INamedTypeSymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            var name = attribute.AttributeClass?.Name;
            if (name is "JsonSourceGenerationOptionsAttribute" or "JsonSourceGenerationOptions")
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasContextInferClosedTypePolymorphism(
        Compilation compilation,
        INamedTypeSymbol? jsonSourceGenOptionsAttr,
        INamedTypeSymbol? openJsonAttr,
        INamedTypeSymbol? jsonContextBase
    )
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            var root = tree.GetRoot();
            foreach (var decl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(decl) is not INamedTypeSymbol symbol)
                {
                    continue;
                }

                if (
                    !HasOpenJsonContextAttribute(symbol, openJsonAttr)
                    && !DerivesFromJsonSerializerContext(symbol, jsonContextBase)
                )
                {
                    continue;
                }

                if (HasJsonSourceGenerationInferClosedPolymorphism(compilation, symbol, jsonSourceGenOptionsAttr))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool DerivesFromJsonSerializerContext(INamedTypeSymbol symbol, INamedTypeSymbol? jsonContextBase)
    {
        if (DerivesFrom(symbol, jsonContextBase))
        {
            return true;
        }

        for (var current = symbol.BaseType; current is not null; current = current.BaseType)
        {
            if (string.Equals(current.Name, "JsonSerializerContext", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasJsonSourceGenerationInferClosedPolymorphism(
        Compilation compilation,
        INamedTypeSymbol symbol,
        INamedTypeSymbol? jsonSourceGenOptionsAttr
    )
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            var attrClass = attribute.AttributeClass;
            var matches = attrClass is not null and not IErrorTypeSymbol
                ? (
                    jsonSourceGenOptionsAttr is not null
                    && SymbolEqualityComparer.Default.Equals(attrClass, jsonSourceGenOptionsAttr)
                )
                    || string.Equals(
                        GetFullMetadataName(attrClass),
                        WellKnownTypeNames.JSON_SOURCE_GENERATION_OPTIONS,
                        StringComparison.Ordinal
                    )
                : IsUnresolvedOrAmbiguousAttribute(
                    attribute,
                    WellKnownTypeNames.JSON_SOURCE_GENERATION_OPTIONS,
                    "System.Text.Json.Serialization",
                    "JsonSourceGenerationOptions",
                    "JsonSourceGenerationOptionsAttribute"
                );
            if (!matches)
            {
                continue;
            }

            var resolvedFromNamedArg = false;
            if (attribute.AttributeConstructor is not null)
            {
                foreach (var namedArg in attribute.NamedArguments)
                {
                    if (!string.Equals(namedArg.Key, "InferClosedTypePolymorphism", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (namedArg.Value.Kind != TypedConstantKind.Error && namedArg.Value.Value is bool flag)
                    {
                        if (flag)
                        {
                            return true;
                        }

                        resolvedFromNamedArg = true;
                        break;
                    }

                    if (attribute.ApplicationSyntaxReference is null)
                    {
                        return true;
                    }
                }
            }

            if (
                !resolvedFromNamedArg
                && TryGetBoolNamedArgumentFromSyntax(
                    compilation,
                    attribute,
                    "InferClosedTypePolymorphism",
                    out var syntaxFlag
                )
                && syntaxFlag
            )
            {
                return true;
            }
        }

        return false;
    }

    private static void TryRegisterErrorTypeCollection(
        Compilation compilation,
        IErrorTypeSymbol error,
        DiscoveryOptions options,
        SortedDictionary<string, RootEntry> rootsByDisplay,
        INamedTypeSymbol? dataContractAttr,
        SafetyWalkSymbols safetySymbols,
        Dictionary<ITypeSymbol, SafetyFailureKind> safetyCache,
        Dictionary<ITypeSymbol, bool> limitCache,
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics,
        Action<ITypeSymbol?> enqueue,
        bool forceInclude
    )
    {
        if (error.IsTupleType && !error.TupleElements.IsEmpty)
        {
            var tupleSafetyFailure = AnalyzeGraphSafety(
                compilation,
                error,
                safetySymbols,
                safetyCache,
                limitCache,
                out var tupleLimitExceeded
            );
            if (tupleLimitExceeded != DiscoveryLimitKind.None)
            {
                ReportConstructedTypeLimitExceeded(
                    diagnostics,
                    error,
                    isExplicitRoot: forceInclude,
                    tupleLimitExceeded
                );
                return;
            }

            if (tupleSafetyFailure == SafetyFailureKind.UnresolvableDerivedType)
            {
                ReportUnresolvableDerivedType(diagnostics, error, isExplicitRoot: forceInclude);
                return;
            }

            if (tupleSafetyFailure != SafetyFailureKind.None)
            {
                return;
            }

            if (!TryFormatGlobalDisplay(error, out var tupleDisplay))
            {
                ReportUnformattableType(diagnostics, error, isExplicitRoot: forceInclude);
                return;
            }

            AddRoot(rootsByDisplay, new DiscoveredRoot(tupleDisplay), GetStjDefaultPropertyName(error));
            foreach (var element in error.TupleElements)
            {
                enqueue(element.Type);
            }

            return;
        }

        var hasCandidate = TryResolveUnanimousAmbiguousCandidate(error, out var candidate);
        var isKnownCollection = hasCandidate
            ? error.TypeArguments.Length == 1 && IsKnownCollectionDefinition(candidate.OriginalDefinition)
            : error.CandidateSymbols.IsEmpty
                && error.TypeArguments.Length == 1
                && IsKnownCollectionTypeName(error.Name);
        var isKnownDictionary = hasCandidate
            ? error.TypeArguments.Length == 2 && IsKnownDictionaryDefinition(candidate.OriginalDefinition)
            : error.CandidateSymbols.IsEmpty
                && error.TypeArguments.Length == 2
                && IsKnownDictionaryTypeName(error.Name);

        if (isKnownCollection)
        {
            var element = StripNrt(error.TypeArguments[0]);
            var safetyFailure = AnalyzeGraphSafety(
                compilation,
                element,
                safetySymbols,
                safetyCache,
                limitCache,
                out var limitExceeded
            );
            if (limitExceeded != DiscoveryLimitKind.None)
            {
                ReportConstructedTypeLimitExceeded(diagnostics, error, isExplicitRoot: forceInclude, limitExceeded);
                return;
            }

            if (safetyFailure == SafetyFailureKind.UnresolvableDerivedType)
            {
                ReportUnresolvableDerivedType(diagnostics, error, isExplicitRoot: forceInclude);
                return;
            }

            if (safetyFailure != SafetyFailureKind.None)
            {
                return;
            }

            var include =
                forceInclude
                || (error.Name == "List" ? options.IncludeList : options.IncludeDeclaredCollectionInterfaces);
            if (include)
            {
                if (!TryFormatGlobalDisplay(error, out var display))
                {
                    ReportUnformattableType(diagnostics, error, isExplicitRoot: forceInclude);
                    return;
                }

                var prefix = error.Name == "List" ? "ListOf" : "CollectionOf";
                AddRoot(
                    rootsByDisplay,
                    new DiscoveredRoot(
                        display,
                        TypeDisplayNameFormatter.ToTypeInfoPropertyNameFromDisplay(prefix, display)
                    ),
                    GetStjDefaultPropertyName(error)
                );
            }

            enqueue(element);
            return;
        }

        if (isKnownDictionary)
        {
            var key = StripNrt(error.TypeArguments[0]);
            var value = StripNrt(error.TypeArguments[1]);
            var keySafetyFailure = AnalyzeGraphSafety(
                compilation,
                key,
                safetySymbols,
                safetyCache,
                limitCache,
                out var keyLimitExceeded
            );
            var valueSafetyFailure = AnalyzeGraphSafety(
                compilation,
                value,
                safetySymbols,
                safetyCache,
                limitCache,
                out var valueLimitExceeded
            );
            var dictLimitExceeded = keyLimitExceeded != DiscoveryLimitKind.None ? keyLimitExceeded : valueLimitExceeded;
            if (dictLimitExceeded != DiscoveryLimitKind.None)
            {
                ReportConstructedTypeLimitExceeded(diagnostics, error, isExplicitRoot: forceInclude, dictLimitExceeded);
                return;
            }

            if (
                keySafetyFailure == SafetyFailureKind.NonJsonFrameworkType
                || valueSafetyFailure == SafetyFailureKind.NonJsonFrameworkType
            )
            {
                return;
            }

            if (
                keySafetyFailure == SafetyFailureKind.UnresolvableDerivedType
                || valueSafetyFailure == SafetyFailureKind.UnresolvableDerivedType
            )
            {
                ReportUnresolvableDerivedType(diagnostics, error, isExplicitRoot: forceInclude);
                return;
            }

            if (forceInclude || options.IncludeDictionaries)
            {
                if (!TryFormatGlobalDisplay(error, out var display))
                {
                    ReportUnformattableType(diagnostics, error, isExplicitRoot: forceInclude);
                    return;
                }

                AddRoot(
                    rootsByDisplay,
                    new DiscoveredRoot(
                        display,
                        TypeDisplayNameFormatter.ToTypeInfoPropertyNameFromDisplay("DictionaryOf", display)
                    ),
                    GetStjDefaultPropertyName(error)
                );
            }

            enqueue(key);
            enqueue(value);
            return;
        }

        if (!hasCandidate)
        {
            if (!IsPrimitiveLike(error))
            {
                ReportUnformattableType(diagnostics, error, isExplicitRoot: forceInclude);
            }

            return;
        }

        var candidateSafetyFailure = AnalyzeGraphSafety(
            compilation,
            error,
            safetySymbols,
            safetyCache,
            limitCache,
            out var candidateLimitExceeded
        );
        if (candidateLimitExceeded != DiscoveryLimitKind.None)
        {
            ReportConstructedTypeLimitExceeded(
                diagnostics,
                error,
                isExplicitRoot: forceInclude,
                candidateLimitExceeded
            );
            return;
        }

        if (candidateSafetyFailure == SafetyFailureKind.UnresolvableDerivedType)
        {
            ReportUnresolvableDerivedType(diagnostics, error, isExplicitRoot: forceInclude);
            return;
        }

        if (candidateSafetyFailure != SafetyFailureKind.None)
        {
            return;
        }

        if (
            candidate.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && error.TypeArguments.Length == 1
        )
        {
            if (forceInclude)
            {
                if (TryFormatGlobalDisplay(error, out var nullableDisplay))
                {
                    AddRoot(rootsByDisplay, new DiscoveredRoot(nullableDisplay), GetStjDefaultPropertyName(error));
                }
                else
                {
                    ReportUnformattableType(diagnostics, error, isExplicitRoot: true);
                }
            }

            enqueue(error.TypeArguments[0]);
            return;
        }

        if (IsPrimitiveLike(candidate))
        {
            if (forceInclude)
            {
                if (TryFormatGlobalDisplay(error, out var primitiveDisplay))
                {
                    AddRoot(rootsByDisplay, new DiscoveredRoot(primitiveDisplay), GetStjDefaultPropertyName(error));
                }
                else
                {
                    ReportUnformattableType(diagnostics, error, isExplicitRoot: true);
                }
            }

            return;
        }

        if (candidate.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Enum)
        {
            if (!candidate.IsAbstract)
            {
                if (!TryFormatGlobalDisplay(error, out var display))
                {
                    ReportUnformattableType(diagnostics, error, isExplicitRoot: forceInclude);
                    return;
                }

                AddRoot(rootsByDisplay, new DiscoveredRoot(display), GetStjDefaultPropertyName(error));
            }

            foreach (var symbol in error.CandidateSymbols)
            {
                if (symbol is INamedTypeSymbol ambiguousCandidate && ambiguousCandidate.TypeKind != TypeKind.Enum)
                {
                    var constructed = ConstructCandidate(ambiguousCandidate, error.TypeArguments);
                    EnqueueCollectionAndDictionaryTypeArguments(constructed, enqueue);
                    WalkMembers(
                        constructed,
                        dataContractAttr,
                        safetySymbols.DataMemberAttr,
                        safetySymbols.IgnoreDataMemberAttr,
                        safetySymbols.JsonIgnoreAttr,
                        enqueue
                    );
                }
            }

            foreach (var arg in error.TypeArguments)
            {
                enqueue(arg);
            }
        }
    }

    private static bool TryFormatGlobalDisplay(ITypeSymbol type, out string display)
    {
        var stripped = StripNrt(type);

        if (stripped is IArrayTypeSymbol)
        {
            var ranks = new List<int>();
            var inner = stripped;
            while (inner is IArrayTypeSymbol arr)
            {
                ranks.Add(arr.Rank);
                inner = StripNrt(arr.ElementType);
            }

            if (!TryFormatGlobalDisplay(inner, out var innerDisplay))
            {
                display = string.Empty;
                return false;
            }

            var sb = new StringBuilder(innerDisplay);
            foreach (var rank in ranks)
            {
                sb.Append('[');
                if (rank > 1)
                {
                    sb.Append(',', rank - 1);
                }

                sb.Append(']');
            }

            display = sb.ToString();
            return true;
        }

        if (stripped is INamedTypeSymbol { IsTupleType: true, TupleElements.Length: > 0 } tuple)
        {
            return TryFormatTupleGlobalDisplay(tuple.TupleElements, out display);
        }

        if (stripped is IErrorTypeSymbol error)
        {
            if (TryFormatAmbiguousErrorType(error, out display))
            {
                return true;
            }

            if (error.SpecialType == SpecialType.System_Nullable_T && error.TypeArguments.Length == 1)
            {
                if (!TryFormatGlobalDisplay(error.TypeArguments[0], out var underlyingDisplay))
                {
                    display = string.Empty;
                    return false;
                }

                display = underlyingDisplay + "?";
                return true;
            }

            if (TryFormatSpecialType(error.SpecialType, out display))
            {
                return true;
            }

            if (error.CandidateSymbols.IsEmpty)
            {
                if (error.TypeArguments.Length == 1 && IsKnownCollectionTypeName(error.Name))
                {
                    if (!TryFormatGlobalDisplay(error.TypeArguments[0], out var inner))
                    {
                        display = string.Empty;
                        return false;
                    }

                    display = $"global::{ErrorTypeCollectionNamespace(error.Name)}.{error.Name}<{inner}>";
                    return true;
                }

                if (error.TypeArguments.Length == 2 && IsKnownDictionaryTypeName(error.Name))
                {
                    if (
                        !TryFormatGlobalDisplay(error.TypeArguments[0], out var keyDisplay)
                        || !TryFormatGlobalDisplay(error.TypeArguments[1], out var valueDisplay)
                    )
                    {
                        display = string.Empty;
                        return false;
                    }

                    display =
                        $"global::{ErrorTypeCollectionNamespace(error.Name)}.{error.Name}<{keyDisplay}, {valueDisplay}>";
                    return true;
                }
            }

            display = string.Empty;
            return false;
        }

        if (stripped is INamedTypeSymbol named && ContainsErrorType(named))
        {
            if (
                named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                && named.TypeArguments.Length == 1
            )
            {
                if (!TryFormatGlobalDisplay(named.TypeArguments[0], out var underlyingDisplay))
                {
                    display = string.Empty;
                    return false;
                }

                display = underlyingDisplay + "?";
                return true;
            }

            var sb = new StringBuilder();
            if (named.ContainingType is not null)
            {
                if (!TryFormatGlobalDisplay(named.ContainingType, out var containerDisplay))
                {
                    display = string.Empty;
                    return false;
                }

                sb.Append(containerDisplay).Append('.');
            }
            else if (named.ContainingNamespace is { IsGlobalNamespace: false } ns)
            {
                AppendGlobalNamespacePrefix(sb, ns);
            }
            else
            {
                sb.Append("global::");
            }

            sb.Append(EscapeIdentifierIfKeyword(named.Name));
            if (named.TypeArguments.Length > 0)
            {
                sb.Append('<');
                for (var i = 0; i < named.TypeArguments.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }

                    if (!TryFormatGlobalDisplay(named.TypeArguments[i], out var argDisplay))
                    {
                        display = string.Empty;
                        return false;
                    }

                    sb.Append(argDisplay);
                }

                sb.Append('>');
            }

            display = sb.ToString();
            return true;
        }

        display = TypeDisplayNameFormatter.ToGlobalDisplayString(stripped);
        return true;
    }

    private static bool TryFormatTupleGlobalDisplay(ImmutableArray<IFieldSymbol> elements, out string display)
    {
        if (elements.IsEmpty)
        {
            display = string.Empty;
            return false;
        }

        var rest = (string?)null;
        for (var chunkStart = (elements.Length - 1) / 7 * 7; chunkStart >= 0; chunkStart -= 7)
        {
            var chunkEnd = Math.Min(chunkStart + 7, elements.Length);
            var sb = new StringBuilder("global::System.ValueTuple<");
            for (var i = chunkStart; i < chunkEnd; i++)
            {
                if (i > chunkStart)
                {
                    sb.Append(", ");
                }

                if (!TryFormatGlobalDisplay(elements[i].Type, out var elementDisplay))
                {
                    display = string.Empty;
                    return false;
                }

                sb.Append(elementDisplay);
            }

            if (rest is not null)
            {
                sb.Append(", ").Append(rest);
            }

            sb.Append('>');
            rest = sb.ToString();
        }

        display = rest ?? string.Empty;
        return rest is not null;
    }

    private static bool TryFormatSpecialType(SpecialType specialType, out string display)
    {
        display = specialType switch
        {
            SpecialType.System_Boolean => "bool",
            SpecialType.System_Byte => "byte",
            SpecialType.System_SByte => "sbyte",
            SpecialType.System_Int16 => "short",
            SpecialType.System_UInt16 => "ushort",
            SpecialType.System_Int32 => "int",
            SpecialType.System_UInt32 => "uint",
            SpecialType.System_Int64 => "long",
            SpecialType.System_UInt64 => "ulong",
            SpecialType.System_Single => "float",
            SpecialType.System_Double => "double",
            SpecialType.System_Decimal => "decimal",
            SpecialType.System_Char => "char",
            SpecialType.System_String => "string",
            SpecialType.System_Object => "object",
            SpecialType.System_DateTime => "global::System.DateTime",
            SpecialType.System_IntPtr => "nint",
            SpecialType.System_UIntPtr => "nuint",
            _ => string.Empty,
        };
        return display.Length > 0;
    }

    private static bool TryResolveUnanimousAmbiguousCandidate(IErrorTypeSymbol error, out INamedTypeSymbol candidate)
    {
        candidate = null!;
        if (error.CandidateReason != CandidateReason.Ambiguous || error.CandidateSymbols.IsEmpty)
        {
            return false;
        }

        if (
            error.CandidateSymbols[0] is not INamedTypeSymbol first
            || first is IErrorTypeSymbol
            || !HasValidNamedTypeIdentifiers(first)
            || error.TypeArguments.Length != first.Arity
        )
        {
            return false;
        }

        var preferred = first;
        var preferredIsSpecial = IsSpecialOrNullable(first);
        var canonicalKey = GetCanonicalUnconstructedTypeKey(first);

        for (var i = 1; i < error.CandidateSymbols.Length; i++)
        {
            if (
                error.CandidateSymbols[i] is not INamedTypeSymbol current
                || current is IErrorTypeSymbol
                || !HasValidNamedTypeIdentifiers(current)
            )
            {
                return false;
            }

            if (!string.Equals(canonicalKey, GetCanonicalUnconstructedTypeKey(current), StringComparison.Ordinal))
            {
                return false;
            }

            if (!preferredIsSpecial && IsSpecialOrNullable(current))
            {
                preferred = current;
                preferredIsSpecial = true;
            }
        }

        candidate = preferred;
        return true;
    }

    private static bool IsSpecialOrNullable(INamedTypeSymbol type) =>
        type.SpecialType != SpecialType.None || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

    private static bool TryFormatAmbiguousErrorType(IErrorTypeSymbol error, out string display)
    {
        display = string.Empty;
        if (!TryResolveUnanimousAmbiguousCandidate(error, out var candidate))
        {
            return false;
        }

        if (
            candidate.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && error.TypeArguments.Length == 1
        )
        {
            if (!TryFormatGlobalDisplay(error.TypeArguments[0], out var underlyingDisplay))
            {
                return false;
            }

            display = underlyingDisplay + "?";
            return true;
        }

        if (error.TypeArguments.Length == 0 && TryFormatSpecialType(candidate.SpecialType, out var specialDisplay))
        {
            display = specialDisplay;
            return true;
        }

        var sb = new StringBuilder();
        if (candidate.ContainingType is not null)
        {
            if (!TryFormatGlobalDisplay(candidate.ContainingType, out var containerDisplay))
            {
                return false;
            }

            sb.Append(containerDisplay).Append('.');
        }
        else if (candidate.ContainingNamespace is { IsGlobalNamespace: false } ns)
        {
            AppendGlobalNamespacePrefix(sb, ns);
        }
        else
        {
            sb.Append("global::");
        }

        sb.Append(EscapeIdentifierIfKeyword(candidate.Name));
        if (error.TypeArguments.Length > 0)
        {
            sb.Append('<');
            for (var i = 0; i < error.TypeArguments.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                if (!TryFormatGlobalDisplay(error.TypeArguments[i], out var argDisplay))
                {
                    return false;
                }

                sb.Append(argDisplay);
            }

            sb.Append('>');
        }

        display = sb.ToString();
        return true;
    }

    private static string GetCanonicalUnconstructedTypeKey(INamedTypeSymbol type)
    {
        var sb = new StringBuilder();
        if (type.ContainingNamespace is { IsGlobalNamespace: false } ns)
        {
            var nsSegments = new Stack<string>();
            for (var cur = ns; cur is { IsGlobalNamespace: false }; cur = cur.ContainingNamespace)
            {
                nsSegments.Push(cur.Name);
            }

            while (nsSegments.Count > 0)
            {
                sb.Append(nsSegments.Pop()).Append('.');
            }
        }

        var typeSegments = new Stack<INamedTypeSymbol>();
        for (var cur = type; cur is not null; cur = cur.ContainingType)
        {
            typeSegments.Push(cur);
        }

        var firstSegment = true;
        while (typeSegments.Count > 0)
        {
            var seg = typeSegments.Pop();
            if (!firstSegment)
            {
                sb.Append('+');
            }

            firstSegment = false;
            sb.Append(seg.Name).Append('`').Append(seg.Arity.ToString(CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static void AppendGlobalNamespacePrefix(StringBuilder sb, INamespaceSymbol ns)
    {
        sb.Append("global::");
        var segments = new Stack<string>();
        for (var curNs = ns; curNs is { IsGlobalNamespace: false }; curNs = curNs.ContainingNamespace)
        {
            segments.Push(EscapeIdentifierIfKeyword(curNs.Name));
        }

        while (segments.Count > 0)
        {
            sb.Append(segments.Pop()).Append('.');
        }
    }

    private static bool ContainsErrorType(ITypeSymbol type)
    {
        var stack = new Stack<ITypeSymbol>();
        stack.Push(type);
        while (stack.Count > 0)
        {
            var current = StripNrt(stack.Pop());
            switch (current)
            {
                case IErrorTypeSymbol:
                    return true;
                case IArrayTypeSymbol array:
                    stack.Push(array.ElementType);
                    break;
                case INamedTypeSymbol named:
                    if (named.IsTupleType && !named.TupleElements.IsEmpty)
                    {
                        foreach (var element in named.TupleElements)
                        {
                            stack.Push(element.Type);
                        }

                        break;
                    }

                    foreach (var arg in named.TypeArguments)
                    {
                        stack.Push(arg);
                    }

                    if (named.ContainingType is not null)
                    {
                        stack.Push(named.ContainingType);
                    }

                    break;
            }
        }

        return false;
    }

    private static string EscapeIdentifierIfKeyword(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    private static bool IsKnownCollectionTypeName(string name) =>
        name
            is "List"
                or "IList"
                or "ICollection"
                or "IEnumerable"
                or "IReadOnlyList"
                or "IReadOnlyCollection"
                or "ISet"
                or "HashSet"
                or "IReadOnlySet"
                or "ImmutableArray"
                or "ImmutableList";

    private static bool IsKnownDictionaryTypeName(string name) =>
        name is "Dictionary" or "IDictionary" or "IReadOnlyDictionary" or "ImmutableDictionary";

    private static string ErrorTypeCollectionNamespace(string name) =>
        name is "ImmutableArray" or "ImmutableList" or "ImmutableDictionary"
            ? "System.Collections.Immutable"
            : "System.Collections.Generic";

    private static bool IsKnownCollectionDefinition(INamedTypeSymbol definition)
    {
        var name = definition.Name;
        var ns = definition.ContainingNamespace?.ToDisplayString();
        if (ns is "System.Collections.Generic")
        {
            return name
                is "List"
                    or "IList"
                    or "ICollection"
                    or "IEnumerable"
                    or "IReadOnlyList"
                    or "IReadOnlyCollection"
                    or "ISet"
                    or "HashSet"
                    or "IReadOnlySet";
        }

        return ns is "System.Collections.Immutable" && name is "ImmutableArray" or "ImmutableList";
    }

    private static bool IsKnownDictionaryDefinition(INamedTypeSymbol definition)
    {
        var name = definition.Name;
        var ns = definition.ContainingNamespace?.ToDisplayString();
        if (ns is "System.Collections.Generic")
        {
            return name is "Dictionary" or "IDictionary" or "IReadOnlyDictionary";
        }

        return ns is "System.Collections.Immutable" && name is "ImmutableDictionary";
    }

    private static ImmutableArray<DiscoveredRoot> CollectRoots(
        Compilation compilation,
        DiscoveryOptions options,
        INamedTypeSymbol? dataContractAttr,
        SafetyWalkSymbols safetySymbols,
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics
    )
    {
        var queue = new Queue<ITypeSymbol>();
        var openGenericSkips = new List<string>();
        var genericInheritanceWarned = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var safetyCache = new Dictionary<ITypeSymbol, SafetyFailureKind>(SymbolEqualityComparer.Default);
        var limitCache = new Dictionary<ITypeSymbol, bool>(SymbolEqualityComparer.Default);

        foreach (var type in GetAllNamedTypes(compilation.Assembly.GlobalNamespace))
        {
            if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Enum))
            {
                continue;
            }

            if (type.IsStatic)
            {
                continue;
            }

            if (!HasNamedAttribute(type, dataContractAttr, "DataContractAttribute", "DataContract"))
            {
                continue;
            }

            if (IsOpenGeneric(type))
            {
                // An open generic cannot be a JSON root, abstract or not: skipping it is always reported.
                openGenericSkips.Add(type.ToDisplayString());
                // Surface the STJ CS0102 footgun on the open definition as well as closed uses.
                DiagnoseGenericDtoInheritance(type, dataContractAttr, diagnostics, genericInheritanceWarned);
                continue;
            }

            queue.Enqueue(type);
        }

        EmitOpenGenericDiagnostics(options, openGenericSkips, diagnostics);

        return WalkQueuedRoots(
            compilation,
            queue,
            options,
            dataContractAttr,
            safetySymbols,
            genericInheritanceWarned,
            safetyCache,
            limitCache,
            diagnostics
        );
    }

    private static ImmutableArray<DiscoveredRoot> WalkQueuedRoots(
        Compilation compilation,
        Queue<ITypeSymbol> queue,
        DiscoveryOptions options,
        INamedTypeSymbol? dataContractAttr,
        SafetyWalkSymbols safetySymbols,
        HashSet<INamedTypeSymbol> genericInheritanceWarned,
        Dictionary<ITypeSymbol, SafetyFailureKind> safetyCache,
        Dictionary<ITypeSymbol, bool> limitCache,
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics,
        HashSet<ITypeSymbol>? explicitRoots = null
    )
    {
        // Keyed by typeof display string so we keep a single entry per closed type.
        var rootsByDisplay = new SortedDictionary<string, RootEntry>(StringComparer.Ordinal);
        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var instancesByDefinition = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);

        while (queue.Count > 0)
        {
            var rawCurrent = queue.Dequeue();
            if (rawCurrent is null)
            {
                continue;
            }

            var stripped = StripNrt(rawCurrent);
            var isExplicit = explicitRoots is not null && explicitRoots.Contains(stripped);
            var current = isExplicit ? stripped : UnwrapNullable(stripped);
            if (current.SpecialType is SpecialType.System_Object or SpecialType.System_Void)
            {
                continue;
            }

            if (!visited.Add(current))
            {
                continue;
            }

            if (visited.Count > MAX_REACHABLE_TYPES)
            {
                ReportConstructedTypeLimitExceeded(
                    diagnostics,
                    current,
                    isExplicitRoot: isExplicit,
                    DiscoveryLimitKind.TotalReachableTypes
                );
                continue;
            }

            if (current is IErrorTypeSymbol error)
            {
                if (TryGetReachableTypeInvalidReason(compilation, error, out var errorInvalidReason))
                {
                    diagnostics.Add(
                        new DiscoveryDiagnostic(
                            "OSJ0010",
                            DiscoveryDiagnosticSeverity.Error,
                            $"Type '{FormatBoundedTypeName(error)}' {errorInvalidReason} and cannot be a System.Text.Json root."
                        )
                    );
                    continue;
                }

                // Duplicate BCL refs or missing ImplicitUsings make List<T> ErrorType.
                // Still register known collection shapes from the parsed generic name.
                TryRegisterErrorTypeCollection(
                    compilation,
                    error,
                    options,
                    rootsByDisplay,
                    dataContractAttr,
                    safetySymbols,
                    safetyCache,
                    limitCache,
                    diagnostics,
                    Enqueue,
                    forceInclude: isExplicit
                );
                continue;
            }

            if (
                current is INamedTypeSymbol { IsGenericType: true } open
                && open.TypeArguments.Any(static a => a is ITypeParameterSymbol)
            )
            {
                continue;
            }

            if (ExceedsPerDefinitionCap(current, instancesByDefinition))
            {
                ReportConstructedTypeLimitExceeded(
                    diagnostics,
                    current,
                    isExplicitRoot: isExplicit,
                    DiscoveryLimitKind.PerDefinitionInstances
                );
                continue;
            }

            if (TryGetReachableTypeInvalidReason(compilation, current, out var invalidReason))
            {
                diagnostics.Add(
                    new DiscoveryDiagnostic(
                        "OSJ0010",
                        DiscoveryDiagnosticSeverity.Error,
                        $"Type '{FormatBoundedTypeName(current)}' {invalidReason} and cannot be a System.Text.Json root."
                    )
                );
                continue;
            }

            if (
                isExplicit
                && current
                    is INamedTypeSymbol
                    {
                        OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
                        TypeArguments.Length: 1
                    } nullableRoot
            )
            {
                if (TryFormatGlobalDisplay(nullableRoot, out var nullableDisplay))
                {
                    AddRoot(
                        rootsByDisplay,
                        new DiscoveredRoot(nullableDisplay),
                        GetStjDefaultPropertyName(nullableRoot)
                    );
                }
                else
                {
                    ReportUnformattableType(diagnostics, nullableRoot, isExplicitRoot: true);
                }

                Enqueue(nullableRoot.TypeArguments[0]);
                continue;
            }

            switch (current)
            {
                case INamedTypeSymbol primitive when IsPrimitiveLike(primitive):
                    if (isExplicit)
                    {
                        if (TryFormatGlobalDisplay(primitive, out var primitiveDisplay))
                        {
                            AddRoot(
                                rootsByDisplay,
                                new DiscoveredRoot(primitiveDisplay),
                                GetStjDefaultPropertyName(primitive)
                            );
                        }
                        else
                        {
                            ReportUnformattableType(diagnostics, primitive, isExplicitRoot: true);
                        }
                    }

                    continue;
                case IArrayTypeSymbol array:
                {
                    var arraySafetyFailure = AnalyzeGraphSafety(
                        compilation,
                        array,
                        safetySymbols,
                        safetyCache,
                        limitCache,
                        out var arrayLimitExceeded
                    );
                    if (arrayLimitExceeded != DiscoveryLimitKind.None)
                    {
                        ReportConstructedTypeLimitExceeded(
                            diagnostics,
                            array,
                            isExplicitRoot: isExplicit,
                            arrayLimitExceeded
                        );
                        continue;
                    }

                    if (arraySafetyFailure == SafetyFailureKind.UnresolvableDerivedType)
                    {
                        ReportUnresolvableDerivedType(diagnostics, array, isExplicitRoot: isExplicit);
                        continue;
                    }

                    if (arraySafetyFailure != SafetyFailureKind.None)
                    {
                        continue;
                    }

                    if (isExplicit || options.IncludeArrays)
                    {
                        AddArrayRoot(
                            rootsByDisplay,
                            array,
                            mangle: !IsPrimitiveLike(array.ElementType),
                            diagnostics,
                            isExplicitRoot: isExplicit
                        );
                    }
                    Enqueue(array.ElementType);
                    continue;
                }
                case INamedTypeSymbol named when IsSupportedDictionary(named, out var key, out var value):
                {
                    var dictSafetyFailure = AnalyzeGraphSafety(
                        compilation,
                        named,
                        safetySymbols,
                        safetyCache,
                        limitCache,
                        out var dictLimitExceeded
                    );
                    if (dictLimitExceeded != DiscoveryLimitKind.None)
                    {
                        ReportConstructedTypeLimitExceeded(
                            diagnostics,
                            named,
                            isExplicitRoot: isExplicit,
                            dictLimitExceeded
                        );
                        continue;
                    }

                    if (dictSafetyFailure == SafetyFailureKind.UnresolvableDerivedType)
                    {
                        ReportUnresolvableDerivedType(diagnostics, named, isExplicitRoot: isExplicit);
                        continue;
                    }

                    if (dictSafetyFailure != SafetyFailureKind.None)
                    {
                        continue;
                    }

                    if (isExplicit || options.IncludeDictionaries)
                    {
                        AddCollectionLikeRoot(
                            rootsByDisplay,
                            named,
                            "DictionaryOf",
                            diagnostics,
                            isExplicitRoot: isExplicit
                        );
                    }
                    Enqueue(key);
                    Enqueue(value);
                    continue;
                }
                case INamedTypeSymbol named when IsSupportedCollection(named, out var element):
                {
                    var collSafetyFailure = AnalyzeGraphSafety(
                        compilation,
                        named,
                        safetySymbols,
                        safetyCache,
                        limitCache,
                        out var collLimitExceeded
                    );
                    if (collLimitExceeded != DiscoveryLimitKind.None)
                    {
                        ReportConstructedTypeLimitExceeded(
                            diagnostics,
                            named,
                            isExplicitRoot: isExplicit,
                            collLimitExceeded
                        );
                        continue;
                    }

                    if (collSafetyFailure == SafetyFailureKind.UnresolvableDerivedType)
                    {
                        ReportUnresolvableDerivedType(diagnostics, named, isExplicitRoot: isExplicit);
                        continue;
                    }

                    if (collSafetyFailure != SafetyFailureKind.None)
                    {
                        continue;
                    }

                    if (
                        named.OriginalDefinition.Name == "List"
                        && IsKnownCollectionDefinition(named.OriginalDefinition)
                    )
                    {
                        if (isExplicit || options.IncludeList)
                        {
                            if (TryFormatGlobalDisplay(named, out var listDisplay))
                            {
                                AddRoot(
                                    rootsByDisplay,
                                    new DiscoveredRoot(
                                        listDisplay,
                                        TypeDisplayNameFormatter.ToTypeInfoPropertyName("ListOf", element)
                                    ),
                                    GetStjDefaultPropertyName(named)
                                );
                            }
                            else
                            {
                                ReportUnformattableType(diagnostics, named, isExplicitRoot: isExplicit);
                            }
                        }
                    }
                    else if (isExplicit || options.IncludeDeclaredCollectionInterfaces)
                    {
                        AddCollectionLikeRoot(
                            rootsByDisplay,
                            named,
                            "CollectionOf",
                            diagnostics,
                            isExplicitRoot: isExplicit
                        );
                    }
                    Enqueue(element);
                    continue;
                }
                case INamedTypeSymbol named:
                {
                    // Multipart DTOs (IFormFile members) are form-bound, not JSON.
                    // Rooting them makes STJ expand HttpContext and never complete.
                    var namedSafetyFailure = AnalyzeGraphSafety(
                        compilation,
                        named,
                        safetySymbols,
                        safetyCache,
                        limitCache,
                        out var namedLimitExceeded
                    );
                    if (namedLimitExceeded != DiscoveryLimitKind.None)
                    {
                        ReportConstructedTypeLimitExceeded(
                            diagnostics,
                            named,
                            isExplicitRoot: isExplicit,
                            namedLimitExceeded
                        );
                        continue;
                    }

                    if (namedSafetyFailure == SafetyFailureKind.UnresolvableDerivedType)
                    {
                        ReportUnresolvableDerivedType(diagnostics, named, isExplicitRoot: isExplicit);
                        continue;
                    }

                    if (namedSafetyFailure != SafetyFailureKind.None)
                    {
                        continue;
                    }

                    if (named.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Enum)
                    {
                        RegisterObjectOrEnum(
                            named,
                            rootsByDisplay,
                            dataContractAttr,
                            diagnostics,
                            genericInheritanceWarned,
                            isExplicitRoot: isExplicit
                        );
                        if (named.TypeKind != TypeKind.Enum)
                        {
                            WalkMembers(
                                named,
                                dataContractAttr,
                                safetySymbols.DataMemberAttr,
                                safetySymbols.IgnoreDataMemberAttr,
                                safetySymbols.JsonIgnoreAttr,
                                Enqueue
                            );
                        }
                    }
                    continue;
                }
            }
        }

        ResolveShortNameCollisions(rootsByDisplay);

        return [.. rootsByDisplay.Values.Select(static e => e.Root)];

        void Enqueue(ITypeSymbol? type)
        {
            if (type is null)
            {
                return;
            }

            queue.Enqueue(type);
        }
    }

    private static void ReportConstructedTypeLimitExceeded(
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics,
        ITypeSymbol type,
        bool isExplicitRoot,
        DiscoveryLimitKind limitKind
    )
    {
        var prefix = isExplicitRoot ? "Explicit root" : "Type";
        var detail = limitKind switch
        {
            DiscoveryLimitKind.PerDefinitionInstances =>
                $"the per-definition constructed-instance limit ({MAX_CONSTRUCTED_INSTANCES_PER_DEFINITION.ToString(CultureInfo.InvariantCulture)})",
            DiscoveryLimitKind.TotalReachableTypes =>
                $"the total reachable type limit ({MAX_REACHABLE_TYPES.ToString(CultureInfo.InvariantCulture)})",
            DiscoveryLimitKind.AmbiguousExpansions =>
                $"the ambiguous type-expansion limit ({MAX_AMBIGUOUS_EXPANSIONS.ToString(CultureInfo.InvariantCulture)})",
            _ =>
                $"the maximum constructed-type nesting depth ({MAX_CONSTRUCTED_TYPE_DEPTH.ToString(CultureInfo.InvariantCulture)}) or node limit ({MAX_CONSTRUCTED_TYPE_NODES.ToString(CultureInfo.InvariantCulture)})",
        };
        diagnostics.Add(
            new DiscoveryDiagnostic(
                "OSJ0010",
                DiscoveryDiagnosticSeverity.Error,
                $"{prefix} '{FormatBoundedTypeName(type)}' exceeds {detail} and cannot be a System.Text.Json root."
            )
        );
    }

    private static void ReportUnformattableType(
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics,
        ITypeSymbol type,
        bool isExplicitRoot
    )
    {
        var prefix = isExplicitRoot ? "Explicit root" : "Type";
        diagnostics.Add(
            new DiscoveryDiagnostic(
                "OSJ0010",
                DiscoveryDiagnosticSeverity.Error,
                $"{prefix} '{FormatBoundedTypeName(type)}' contains an unresolved or unformattable type and cannot be emitted as a System.Text.Json root."
            )
        );
    }

    private static void ReportUnresolvableDerivedType(
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics,
        ITypeSymbol type,
        bool isExplicitRoot
    )
    {
        var prefix = isExplicitRoot ? "Explicit root" : "Type";
        diagnostics.Add(
            new DiscoveryDiagnostic(
                "OSJ0010",
                DiscoveryDiagnosticSeverity.Error,
                $"{prefix} '{FormatBoundedTypeName(type)}' cannot be serialized as JSON because its type graph contains an unresolvable polymorphic derived type."
            )
        );
    }

    private static void EmitOpenGenericDiagnostics(
        DiscoveryOptions options,
        List<string> openGenericSkips,
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics
    )
    {
        if (openGenericSkips.Count == 0)
        {
            return;
        }

        openGenericSkips.Sort(StringComparer.Ordinal);

        switch (options.OpenGenericWarningMode)
        {
            case OpenGenericWarningMode.None:
                return;
            case OpenGenericWarningMode.All:
                foreach (var name in openGenericSkips)
                {
                    diagnostics.Add(
                        new DiscoveryDiagnostic(
                            "OSJ0004",
                            DiscoveryDiagnosticSeverity.Warning,
                            $"Open generic DataContract type '{name}' was skipped."
                        )
                    );
                }
                return;
            default:
                // Summary (default)
                if (openGenericSkips.Count == 1)
                {
                    diagnostics.Add(
                        new DiscoveryDiagnostic(
                            "OSJ0004",
                            DiscoveryDiagnosticSeverity.Warning,
                            $"Skipped 1 open generic DataContract type: '{openGenericSkips[0]}'. Set OpenJsonWarnOpenGenerics=all for per-type details."
                        )
                    );
                }
                else
                {
                    diagnostics.Add(
                        new DiscoveryDiagnostic(
                            "OSJ0004",
                            DiscoveryDiagnosticSeverity.Warning,
                            $"Skipped {openGenericSkips.Count} open generic DataContract types. Set OpenJsonWarnOpenGenerics=all for per-type details, or none to silence."
                        )
                    );
                }
                return;
        }
    }

    private static bool IsOpenGeneric(INamedTypeSymbol type)
    {
        if (!type.IsGenericType)
        {
            return false;
        }

        if (type.IsUnboundGenericType)
        {
            return true;
        }

        return type.TypeParameters.Length > 0 && type.TypeArguments.Any(a => a is ITypeParameterSymbol);
    }

    private static void RegisterObjectOrEnum(
        INamedTypeSymbol type,
        SortedDictionary<string, RootEntry> rootsByDisplay,
        INamedTypeSymbol? dataContractAttr,
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics,
        HashSet<INamedTypeSymbol> genericInheritanceWarned,
        bool isExplicitRoot
    )
    {
        // Primitives/BCL scalars are handled by STJ without explicit roots.
        if (IsPrimitiveLike(type))
        {
            return;
        }

        DiagnoseGenericDtoInheritance(type, dataContractAttr, diagnostics, genericInheritanceWarned);

        // Abstract DataContracts are bases. Rooting the closed generic base alongside
        // a concrete derived type hangs STJ.
        if (type.IsAbstract)
        {
            return;
        }

        // Plain object/enum roots keep STJ default names unless a later collision forces a rename.
        // Do not also emit T[] / List<T> for every object — that triples STJ roots and
        // makes CoreCompile never finish on large graphs. Collection shapes are
        // registered when they appear as members.
        if (TryFormatGlobalDisplay(type, out var display))
        {
            AddRoot(rootsByDisplay, new DiscoveredRoot(display), GetStjDefaultPropertyName(type));
        }
        else
        {
            ReportUnformattableType(diagnostics, type, isExplicitRoot);
        }
    }

    /// <summary>
    /// STJ source-gen can emit duplicate nested accessor classes (CS0102) for closed forms of
    /// <c>Derived&lt;T&gt; : Base&lt;T&gt;</c> DataContract graphs. Detect and warn clearly.
    /// </summary>
    private static void DiagnoseGenericDtoInheritance(
        INamedTypeSymbol type,
        INamedTypeSymbol? dataContractAttr,
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics,
        HashSet<INamedTypeSymbol> genericInheritanceWarned
    )
    {
        if (!type.IsGenericType || type.TypeArguments.Length == 0)
        {
            return;
        }

        if (type.BaseType is not { SpecialType: not SpecialType.System_Object } baseType || !baseType.IsGenericType)
        {
            return;
        }

        if (
            !HasNamedAttribute(baseType.OriginalDefinition, dataContractAttr, "DataContractAttribute", "DataContract")
            && !HasNamedAttribute(baseType, dataContractAttr, "DataContractAttribute", "DataContract")
        )
        {
            // Also accept when the open generic definition carries the attribute (common case).
            var openBase = baseType.OriginalDefinition;
            if (!HasNamedAttribute(openBase, dataContractAttr, "DataContractAttribute", "DataContract"))
            {
                // Still diagnose if both sides are DataContract-shaped via attribute name fallback
                // on either the constructed or definition form — already covered above.
            }
        }

        // Require the base to be a DataContract type (constructed or its open definition).
        var baseIsDataContract =
            HasNamedAttribute(baseType, dataContractAttr, "DataContractAttribute", "DataContract")
            || HasNamedAttribute(
                baseType.OriginalDefinition,
                dataContractAttr,
                "DataContractAttribute",
                "DataContract"
            );
        if (!baseIsDataContract)
        {
            return;
        }

        // Same type-argument identity (Derived<T> : Base<T> / Derived<T,U> : Base<T,U> with matching args).
        if (!SharesTypeArgumentsWithBase(type, baseType))
        {
            return;
        }

        // Dedupe on the open definition so open + closed constructions share one warning.
        var key = type.OriginalDefinition;
        if (!genericInheritanceWarned.Add(key))
        {
            return;
        }

        diagnostics.Add(
            new DiscoveryDiagnostic(
                "OSJ0009",
                DiscoveryDiagnosticSeverity.Warning,
                $"Generic DataContract inheritance '{type.ToDisplayString()} : {baseType.ToDisplayString()}' can break System.Text.Json source generation with CS0102 (duplicate nested accessor types). Prefer composition or flattened records without Derived<T> : Base<T>. Closed constructions of both types are still registered."
            )
        );
    }

    private static bool SharesTypeArgumentsWithBase(INamedTypeSymbol derived, INamedTypeSymbol baseType)
    {
        // Match when every base type argument appears in the derived type argument list
        // in the same order for the overlapping prefix (covers Derived<T> : Base<T> and
        // Derived<T,U> : Base<T>).
        if (baseType.TypeArguments.Length == 0 || derived.TypeArguments.Length == 0)
        {
            return false;
        }

        if (baseType.TypeArguments.Length > derived.TypeArguments.Length)
        {
            return false;
        }

        for (var i = 0; i < baseType.TypeArguments.Length; i++)
        {
            if (!SymbolEqualityComparer.Default.Equals(baseType.TypeArguments[i], derived.TypeArguments[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static void AddArrayRoot(
        SortedDictionary<string, RootEntry> rootsByDisplay,
        IArrayTypeSymbol array,
        bool mangle,
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics,
        bool isExplicitRoot
    )
    {
        if (!TryFormatGlobalDisplay(array, out var display))
        {
            ReportUnformattableType(diagnostics, array, isExplicitRoot);
            return;
        }

        var name = mangle ? TypeDisplayNameFormatter.ToTypeInfoPropertyName("ArrayOf", array.ElementType) : null;
        AddRoot(rootsByDisplay, new DiscoveredRoot(display, name), GetStjDefaultPropertyName(array));
    }

    private static void AddCollectionLikeRoot(
        SortedDictionary<string, RootEntry> rootsByDisplay,
        INamedTypeSymbol named,
        string prefix,
        ImmutableArray<DiscoveryDiagnostic>.Builder diagnostics,
        bool isExplicitRoot
    )
    {
        if (!TryFormatGlobalDisplay(named, out var display))
        {
            ReportUnformattableType(diagnostics, named, isExplicitRoot);
            return;
        }

        // Always assign a mangled name for collection/dictionary closed shapes so they cannot
        // collide with user DTOs named List* / Dictionary* / etc.
        // Use the full closed type for uniqueness (includes element args).
        var name = TypeDisplayNameFormatter.ToTypeInfoPropertyNameFromDisplay(prefix, display);
        AddRoot(rootsByDisplay, new DiscoveredRoot(display, name), GetStjDefaultPropertyName(named));
    }

    private static void AddRoot(
        SortedDictionary<string, RootEntry> rootsByDisplay,
        DiscoveredRoot root,
        string defaultStjName
    )
    {
        if (string.IsNullOrWhiteSpace(root.TypeDisplayName))
        {
            return;
        }

        // Prefer an entry that already has an explicit TypeInfoPropertyName.
        // Prefer ListOf_* over CollectionOf_* for the same List<T> display.
        if (rootsByDisplay.TryGetValue(root.TypeDisplayName, out var existingEntry))
        {
            var existing = existingEntry.Root;
            if (existing.TypeInfoPropertyName is null && root.TypeInfoPropertyName is not null)
            {
                rootsByDisplay[root.TypeDisplayName] = new RootEntry(root, defaultStjName);
            }
            else if (
                existing.TypeInfoPropertyName is not null
                && root.TypeInfoPropertyName is not null
                && existing.TypeInfoPropertyName.StartsWith("CollectionOf_", StringComparison.Ordinal)
                && root.TypeInfoPropertyName.StartsWith("ListOf_", StringComparison.Ordinal)
            )
            {
                rootsByDisplay[root.TypeDisplayName] = new RootEntry(root, defaultStjName);
            }

            return;
        }

        rootsByDisplay[root.TypeDisplayName] = new RootEntry(root, defaultStjName);
    }

    /// <summary>
    /// If two non-wrapper roots would still share the same STJ default property name,
    /// or a root's default property name is a C# keyword, assign unique TypeInfoPropertyName values.
    /// </summary>
    private static void ResolveShortNameCollisions(SortedDictionary<string, RootEntry> rootsByDisplay)
    {
        var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (display, entry) in rootsByDisplay)
        {
            if (entry.Root.TypeInfoPropertyName is not null)
            {
                continue;
            }

            var shortName = entry.DefaultStjName;
            if (!groups.TryGetValue(shortName, out var list))
            {
                list = [];
                groups[shortName] = list;
            }

            list.Add(display);
        }

        foreach (var (shortName, displays) in groups)
        {
            if (displays.Count < 2 && SyntaxFacts.GetKeywordKind(shortName) == SyntaxKind.None)
            {
                continue;
            }

            displays.Sort(StringComparer.Ordinal);
            for (var i = 0; i < displays.Count; i++)
            {
                var display = displays[i];
                var mangled =
                    TypeDisplayNameFormatter.ToTypeInfoPropertyNameFromDisplay("Type", display)
                    + (i == 0 ? string.Empty : $"_{(i + 1).ToString(CultureInfo.InvariantCulture)}");
                rootsByDisplay[display] = new RootEntry(
                    new DiscoveredRoot(display, mangled),
                    rootsByDisplay[display].DefaultStjName
                );
            }
        }

        // Also ensure assigned property names are unique across all roots.
        EnsureUniquePropertyNames(rootsByDisplay);
    }

    private static void EnsureUniquePropertyNames(SortedDictionary<string, RootEntry> rootsByDisplay)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var ordered = rootsByDisplay.Keys.ToList();

        // Pass 1: reserve ALL default STJ property names before assigning explicit ones.
        foreach (var display in ordered)
        {
            var entry = rootsByDisplay[display];
            if (entry.Root.TypeInfoPropertyName is null)
            {
                used.Add(entry.DefaultStjName);
            }
        }

        // Pass 2: deduplicate explicit TypeInfoPropertyName values against reserved defaults and each other.
        foreach (var display in ordered)
        {
            var entry = rootsByDisplay[display];
            if (entry.Root.TypeInfoPropertyName is null)
            {
                continue;
            }

            var name = entry.Root.TypeInfoPropertyName;
            if (used.Add(name))
            {
                continue;
            }

            var candidate = name + "_2";
            for (var suffix = 3; !used.Add(candidate); suffix++)
            {
                candidate = name + "_" + suffix.ToString(CultureInfo.InvariantCulture);
            }

            rootsByDisplay[display] = new RootEntry(new DiscoveredRoot(display, candidate), entry.DefaultStjName);
        }
    }

    /// <summary>
    /// Computes STJ's default <c>TypeInfoPropertyName</c> directly from <paramref name="type"/>,
    /// matching <c>System.Text.Json.SourceGeneration</c>: unsanitized simple type names (preserving
    /// underscores), all generic type arguments in scope (including containing types' arguments)
    /// appended in outer-to-inner order, and <c>Array</c> / <c>Array{rank}D</c> suffixes for arrays.
    /// </summary>
    private static string GetStjDefaultPropertyName(ITypeSymbol type)
    {
        var stripped = StripNrt(type);
        if (stripped is IArrayTypeSymbol array)
        {
            var suffix = array.Rank == 1 ? "Array" : $"Array{array.Rank.ToString(CultureInfo.InvariantCulture)}D";
            return GetStjDefaultPropertyName(array.ElementType) + suffix;
        }

        if (stripped is INamedTypeSymbol { IsTupleType: true, TupleElements.Length: > 0 } tuple)
        {
            var sb = new StringBuilder();
            var elements = tuple.TupleElements;
            for (var chunkStart = 0; chunkStart < elements.Length; chunkStart += 7)
            {
                sb.Append("ValueTuple");
                var chunkEnd = Math.Min(chunkStart + 7, elements.Length);
                for (var i = chunkStart; i < chunkEnd; i++)
                {
                    sb.Append(GetStjDefaultPropertyName(elements[i].Type));
                }
            }

            return sb.ToString();
        }

        if (stripped is INamedTypeSymbol named)
        {
            var sb = new StringBuilder(named.Name);
            var typeArgStack = new Stack<ImmutableArray<ITypeSymbol>>();
            for (var current = named; current is not null; current = current.ContainingType)
            {
                if (current.TypeArguments.Length > 0)
                {
                    typeArgStack.Push(current.TypeArguments);
                }
            }

            while (typeArgStack.Count > 0)
            {
                foreach (var arg in typeArgStack.Pop())
                {
                    sb.Append(GetStjDefaultPropertyName(arg));
                }
            }

            return sb.ToString();
        }

        return stripped.Name;
    }

    private static bool IsPrimitiveLike(ITypeSymbol type)
    {
        if (type.SpecialType is not SpecialType.None and not SpecialType.System_Object)
        {
            return true;
        }

        var display = type.ToDisplayString();
        if (
            display
            is "System.Guid"
                or "System.DateTime"
                or "System.DateTimeOffset"
                or "System.DateOnly"
                or "System.TimeOnly"
                or "System.TimeSpan"
                or "System.Uri"
                or "System.Version"
                or "System.Decimal"
                or "decimal"
                or "System.Text.Json.JsonElement"
                or "System.Text.Json.JsonDocument"
                or "System.Text.Json.JsonValueKind"
        )
        {
            return true;
        }

        var ns = type.ContainingNamespace?.ToDisplayString();
        if (ns is "System.Text.Json.Nodes")
        {
            return true;
        }

        return IsNonJsonFrameworkTypeName(
            type.Name,
            type.ContainingNamespace?.ToDisplayString(),
            requireNamespace: type is not IErrorTypeSymbol
        );
    }

    private static bool ExceedsPerDefinitionCap(
        ITypeSymbol type,
        Dictionary<INamedTypeSymbol, int> instancesByDefinition
    )
    {
        if (type is not INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } named)
        {
            return false;
        }

        var def = named.OriginalDefinition;
        if (
            def.SpecialType == SpecialType.System_Nullable_T
            || IsKnownCollectionDefinition(def)
            || IsKnownDictionaryDefinition(def)
        )
        {
            return false;
        }

        var nextCount = instancesByDefinition.TryGetValue(def, out var count) ? count + 1 : 1;
        instancesByDefinition[def] = nextCount;
        return nextCount > MAX_CONSTRUCTED_INSTANCES_PER_DEFINITION;
    }

    /// <summary>
    /// Classifies when this type's JSON graph would pull multipart/runtime types
    /// (<c>IFormFile</c>, <c>Stream</c>, …) or contain an unresolvable polymorphic
    /// derived type. Those graphs make STJ source-gen fail or never complete; omit
    /// the whole type as a JSON root. No consumer <c>[JsonIgnore]</c> or csproj flag
    /// is required.
    /// </summary>
    private static SafetyFailureKind AnalyzeGraphSafety(
        Compilation compilation,
        ITypeSymbol type,
        SafetyWalkSymbols safetySymbols,
        Dictionary<ITypeSymbol, SafetyFailureKind> cache,
        Dictionary<ITypeSymbol, bool> limitCache,
        out DiscoveryLimitKind limitExceeded
    )
    {
        limitExceeded = DiscoveryLimitKind.None;
        var start = UnwrapNullable(type);
        if (cache.TryGetValue(start, out var cachedStart))
        {
            return cachedStart;
        }

        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var instancesByDefinition = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        var worklist = new Stack<ITypeSymbol>();
        visited.Add(start);
        worklist.Push(start);
        // A non-JSON framework type anywhere in the graph wins over an unresolvable derived type, so
        // the walk records the latter and goes on: the result does not depend on member order.
        var hasUnresolvableDerivedType = false;

        while (worklist.Count > 0)
        {
            var current = worklist.Pop();
            if (ExceedsConstructedTypeLimits(current, limitCache))
            {
                limitExceeded = DiscoveryLimitKind.ConstructedTypeDepthOrNodes;
                return SafetyFailureKind.None;
            }

            if (visited.Count > MAX_REACHABLE_TYPES)
            {
                limitExceeded = DiscoveryLimitKind.TotalReachableTypes;
                return SafetyFailureKind.None;
            }

            if (ExceedsPerDefinitionCap(current, instancesByDefinition))
            {
                limitExceeded = DiscoveryLimitKind.PerDefinitionInstances;
                return SafetyFailureKind.None;
            }

            if (cache.TryGetValue(current, out var cached))
            {
                if (cached == SafetyFailureKind.NonJsonFrameworkType)
                {
                    cache[start] = cached;
                    return cached;
                }

                // UnresolvableDerivedType is cached only after a full walk of that type found no
                // non-JSON framework type, so its graph needs no second walk.
                hasUnresolvableDerivedType |= cached == SafetyFailureKind.UnresolvableDerivedType;
                continue;
            }

            if (IsNonJsonFrameworkType(current))
            {
                cache[current] = SafetyFailureKind.NonJsonFrameworkType;
                cache[start] = SafetyFailureKind.NonJsonFrameworkType;
                return SafetyFailureKind.NonJsonFrameworkType;
            }

            if (current is IErrorTypeSymbol error)
            {
                if (error.IsTupleType && !error.TupleElements.IsEmpty)
                {
                    foreach (var element in error.TupleElements)
                    {
                        EnqueueNeighbor(element.Type);
                    }

                    continue;
                }

                if (TryResolveUnanimousAmbiguousCandidate(error, out _))
                {
                    foreach (var symbol in error.CandidateSymbols)
                    {
                        if (symbol is INamedTypeSymbol candidate)
                        {
                            EnqueueNeighbor(ConstructCandidate(candidate, error.TypeArguments));
                        }
                    }
                }

                foreach (var arg in error.TypeArguments)
                {
                    EnqueueNeighbor(arg);
                }

                continue;
            }

            if (current is IArrayTypeSymbol array)
            {
                EnqueueNeighbor(array.ElementType);
                continue;
            }

            if (current is not INamedTypeSymbol named)
            {
                continue;
            }

            if (IsPrimitiveLike(named) || named.TypeKind == TypeKind.Enum)
            {
                continue;
            }

            if (named.IsTupleType && !named.TupleElements.IsEmpty)
            {
                foreach (var element in named.TupleElements)
                {
                    EnqueueNeighbor(element.Type);
                }

                continue;
            }

            if (
                !TryEnqueueJsonDerivedTypes(
                    compilation,
                    named,
                    safetySymbols.JsonDerivedTypeAttr,
                    EnqueueNeighbor,
                    out var hasExplicitDerivedTypeAttribute,
                    out var derivedLimitExceeded
                )
            )
            {
                if (derivedLimitExceeded != DiscoveryLimitKind.None)
                {
                    limitExceeded = derivedLimitExceeded;
                    return SafetyFailureKind.None;
                }

                hasUnresolvableDerivedType = true;
            }

            var typeOverride = GetJsonPolymorphicInferClosedOverride(
                compilation,
                named,
                safetySymbols.JsonPolymorphicAttr
            );
            if (
                IsClosedAbstractClass(named)
                && (typeOverride ?? safetySymbols.ContextInfersClosedPolymorphism)
                && !hasExplicitDerivedTypeAttribute
                && !TryEnqueueInferredDerivedTypes(compilation, named, EnqueueNeighbor, out var inferredLimitExceeded)
            )
            {
                if (inferredLimitExceeded != DiscoveryLimitKind.None)
                {
                    limitExceeded = inferredLimitExceeded;
                    return SafetyFailureKind.None;
                }

                hasUnresolvableDerivedType = true;
            }

            if (IsUnionType(named, safetySymbols.UnionAttr))
            {
                foreach (var ctor in named.InstanceConstructors)
                {
                    if (
                        ctor.DeclaredAccessibility == Accessibility.Public
                        && ctor.Parameters.Length == 1
                        && ctor.Parameters[0].RefKind == RefKind.None
                    )
                    {
                        EnqueueNeighbor(ctor.Parameters[0].Type);
                    }
                }
            }

            EnqueueCollectionAndDictionaryTypeArguments(named, EnqueueNeighbor);

            if (IsStjCollectionType(named))
            {
                continue;
            }

            var ignoredProperties = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
            for (
                var hierarchyType = named;
                hierarchyType is not null
                    && hierarchyType.SpecialType != SpecialType.System_Object
                    && hierarchyType.SpecialType != SpecialType.System_ValueType;
                hierarchyType = hierarchyType.BaseType
            )
            {
                if (IsNonJsonFrameworkType(hierarchyType))
                {
                    cache[current] = SafetyFailureKind.NonJsonFrameworkType;
                    cache[start] = SafetyFailureKind.NonJsonFrameworkType;
                    return SafetyFailureKind.NonJsonFrameworkType;
                }

                EnqueueSelectedMemberTypes(
                    hierarchyType,
                    safetySymbols.DataMemberAttr,
                    safetySymbols.IgnoreDataMemberAttr,
                    safetySymbols.JsonIgnoreAttr,
                    safetySymbols.JsonIncludeAttr,
                    EnqueueNeighbor,
                    forSafetyWalk: true,
                    ignoredProperties: ignoredProperties
                );
            }

            if (named.TypeKind == TypeKind.Interface)
            {
                foreach (var baseIface in named.AllInterfaces)
                {
                    if (IsNonJsonFrameworkType(baseIface))
                    {
                        cache[current] = SafetyFailureKind.NonJsonFrameworkType;
                        cache[start] = SafetyFailureKind.NonJsonFrameworkType;
                        return SafetyFailureKind.NonJsonFrameworkType;
                    }

                    EnqueueSelectedMemberTypes(
                        baseIface,
                        safetySymbols.DataMemberAttr,
                        safetySymbols.IgnoreDataMemberAttr,
                        safetySymbols.JsonIgnoreAttr,
                        safetySymbols.JsonIncludeAttr,
                        EnqueueNeighbor,
                        forSafetyWalk: true,
                        ignoredProperties: ignoredProperties
                    );
                }
            }

            EnqueueDeserializationConstructorParameters(named, safetySymbols.JsonConstructorAttr, EnqueueNeighbor);
        }

        if (hasUnresolvableDerivedType)
        {
            cache[start] = SafetyFailureKind.UnresolvableDerivedType;
            return SafetyFailureKind.UnresolvableDerivedType;
        }

        foreach (var safe in visited)
        {
            cache[safe] = SafetyFailureKind.None;
        }

        return SafetyFailureKind.None;

        void EnqueueNeighbor(ITypeSymbol? neighbor)
        {
            if (neighbor is null)
            {
                return;
            }

            var unwrapped = UnwrapNullable(neighbor);
            if (visited.Add(unwrapped))
            {
                worklist.Push(unwrapped);
            }
        }
    }

    private static INamedTypeSymbol ConstructCandidate(
        INamedTypeSymbol candidate,
        ImmutableArray<ITypeSymbol> typeArguments
    )
    {
        if (typeArguments.Length == 0 || !candidate.IsGenericType)
        {
            return candidate;
        }

        var def = candidate.IsUnboundGenericType ? candidate.OriginalDefinition : candidate.ConstructedFrom;
        if (def.Arity != typeArguments.Length)
        {
            return candidate;
        }

        var args = new ITypeSymbol[typeArguments.Length];
        for (var i = 0; i < typeArguments.Length; i++)
        {
            var arg = typeArguments[i];
            if (arg.SpecialType == SpecialType.System_Void || arg is IPointerTypeSymbol or IFunctionPointerTypeSymbol)
            {
                return candidate;
            }

            args[i] = arg;
        }

        return def.Construct(args);
    }

    private static void EnqueueCollectionAndDictionaryTypeArguments(
        INamedTypeSymbol named,
        Action<ITypeSymbol?> enqueue
    )
    {
        EnqueueKnownGenericTypeArgs(named, enqueue);
        foreach (var iface in named.AllInterfaces)
        {
            EnqueueKnownGenericTypeArgs(iface, enqueue);
        }
    }

    private static bool IsAsyncEnumerableDefinition(INamedTypeSymbol definition) =>
        definition.Name == "IAsyncEnumerable"
        && definition.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic";

    private static bool IsMemoryDefinition(INamedTypeSymbol definition) =>
        definition.Name is "Memory" or "ReadOnlyMemory"
        && definition.Arity == 1
        && definition.ContainingNamespace?.ToDisplayString() == "System";

    private static bool IsKeyValuePairDefinition(INamedTypeSymbol definition) =>
        definition.Name == "KeyValuePair"
        && definition.Arity == 2
        && definition.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic";

    private static bool IsStjCollectionType(INamedTypeSymbol named)
    {
        var def = named.OriginalDefinition;
        if (
            def.SpecialType == SpecialType.System_Collections_IEnumerable
            || IsAsyncEnumerableDefinition(def)
            || IsMemoryDefinition(def)
        )
        {
            return true;
        }

        foreach (var iface in named.AllInterfaces)
        {
            var ifaceDef = iface.OriginalDefinition;
            if (
                ifaceDef.SpecialType == SpecialType.System_Collections_IEnumerable
                || IsAsyncEnumerableDefinition(ifaceDef)
            )
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryEnqueueJsonDerivedTypes(
        Compilation compilation,
        INamedTypeSymbol named,
        INamedTypeSymbol? jsonDerivedTypeAttr,
        Action<ITypeSymbol?> enqueue,
        out bool hasExplicitDerivedTypeAttribute,
        out DiscoveryLimitKind limitExceeded
    )
    {
        hasExplicitDerivedTypeAttribute = false;
        limitExceeded = DiscoveryLimitKind.None;
        var allResolved = true;
        foreach (var attribute in named.GetAttributes())
        {
            var attrClass = attribute.AttributeClass;
            var matches = attrClass is not null and not IErrorTypeSymbol
                ? (
                    jsonDerivedTypeAttr is not null
                    && SymbolEqualityComparer.Default.Equals(attrClass, jsonDerivedTypeAttr)
                )
                    || string.Equals(
                        GetFullMetadataName(attrClass),
                        WellKnownTypeNames.JSON_DERIVED_TYPE,
                        StringComparison.Ordinal
                    )
                : IsUnresolvedOrAmbiguousAttribute(
                    attribute,
                    WellKnownTypeNames.JSON_DERIVED_TYPE,
                    "System.Text.Json.Serialization",
                    "JsonDerivedType",
                    "JsonDerivedTypeAttribute"
                );
            if (!matches)
            {
                continue;
            }

            hasExplicitDerivedTypeAttribute = true;
            var derivedType = (ITypeSymbol?)null;
            if (attribute.ConstructorArguments.Length >= 1)
            {
                var firstArg = attribute.ConstructorArguments[0];
                if (
                    firstArg.Kind == TypedConstantKind.Error
                    || firstArg.Value is not ITypeSymbol resolvedArg
                    || resolvedArg is IErrorTypeSymbol
                )
                {
                    allResolved = false;
                    continue;
                }

                derivedType = resolvedArg;
            }
            else if (!TryResolveDerivedTypeFromSyntax(compilation, attribute, out derivedType))
            {
                allResolved = false;
                continue;
            }

            if (derivedType is null or IErrorTypeSymbol)
            {
                allResolved = false;
                continue;
            }

            if (derivedType is INamedTypeSymbol namedDerived && HasOpenGenericInHierarchy(namedDerived))
            {
                if (
                    !TryCloseDerivedType(
                        compilation,
                        namedDerived,
                        named,
                        out var closedDerivedType,
                        out var closeLimitExceeded
                    )
                )
                {
                    if (closeLimitExceeded != DiscoveryLimitKind.None)
                    {
                        limitExceeded = closeLimitExceeded;
                        return false;
                    }

                    allResolved = false;
                    continue;
                }

                enqueue(closedDerivedType);
                continue;
            }

            enqueue(derivedType);
        }

        return allResolved;
    }

    private static bool TryResolveDerivedTypeFromSyntax(
        Compilation compilation,
        AttributeData attribute,
        out ITypeSymbol? derivedType
    )
    {
        derivedType = null;
        if (
            attribute.ApplicationSyntaxReference?.GetSyntax() is not AttributeSyntax syntax
            || syntax.ArgumentList is null
            || syntax.ArgumentList.Arguments.Count == 0
        )
        {
            return false;
        }

        var derivedTypeArg = (AttributeArgumentSyntax?)null;
        var args = syntax.ArgumentList.Arguments;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.NameEquals is not null)
            {
                continue;
            }

            if (arg.NameColon is not null)
            {
                if (string.Equals(arg.NameColon.Name.Identifier.ValueText, "derivedType", StringComparison.Ordinal))
                {
                    derivedTypeArg = arg;
                    break;
                }

                continue;
            }

            if (i == 0)
            {
                derivedTypeArg = arg;
                break;
            }
        }

        if (derivedTypeArg is null)
        {
            return false;
        }

        var expr = derivedTypeArg.Expression;
        while (expr is ParenthesizedExpressionSyntax paren)
        {
            expr = paren.Expression;
        }

        if (expr is not TypeOfExpressionSyntax typeofExpr || !compilation.ContainsSyntaxTree(typeofExpr.SyntaxTree))
        {
            return false;
        }

        var semanticModel = compilation.GetSemanticModel(typeofExpr.SyntaxTree);
        var resolved =
            semanticModel.GetTypeInfo(typeofExpr.Type).Type
            ?? semanticModel.GetSymbolInfo(typeofExpr.Type).Symbol as ITypeSymbol;
        if (resolved is null or IErrorTypeSymbol)
        {
            return false;
        }

        derivedType = resolved;
        return true;
    }

    private static bool? GetJsonPolymorphicInferClosedOverride(
        Compilation compilation,
        INamedTypeSymbol named,
        INamedTypeSymbol? jsonPolymorphicAttr
    )
    {
        foreach (var attribute in named.GetAttributes())
        {
            var attrClass = attribute.AttributeClass;
            var matches = attrClass is not null and not IErrorTypeSymbol
                ? (
                    jsonPolymorphicAttr is not null
                    && SymbolEqualityComparer.Default.Equals(attrClass, jsonPolymorphicAttr)
                )
                    || string.Equals(
                        GetFullMetadataName(attrClass),
                        WellKnownTypeNames.JSON_POLYMORPHIC,
                        StringComparison.Ordinal
                    )
                : IsUnresolvedOrAmbiguousAttribute(
                    attribute,
                    WellKnownTypeNames.JSON_POLYMORPHIC,
                    "System.Text.Json.Serialization",
                    "JsonPolymorphic",
                    "JsonPolymorphicAttribute"
                );
            if (!matches)
            {
                continue;
            }

            if (attribute.AttributeConstructor is not null)
            {
                foreach (var namedArg in attribute.NamedArguments)
                {
                    if (!string.Equals(namedArg.Key, "InferClosedTypePolymorphism", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (namedArg.Value.Kind != TypedConstantKind.Error && namedArg.Value.Value is bool flag)
                    {
                        return flag;
                    }

                    if (attribute.ApplicationSyntaxReference is null)
                    {
                        return true;
                    }
                }
            }

            if (
                TryGetBoolNamedArgumentFromSyntax(
                    compilation,
                    attribute,
                    "InferClosedTypePolymorphism",
                    out var syntaxFlag
                )
            )
            {
                return syntaxFlag;
            }
        }

        return null;
    }

    private static bool TryGetBoolNamedArgumentFromSyntax(
        Compilation compilation,
        AttributeData attribute,
        string propertyName,
        out bool value
    )
    {
        value = false;
        if (attribute.ApplicationSyntaxReference?.GetSyntax() is not AttributeSyntax syntax)
        {
            return false;
        }

        var args = syntax.ArgumentList?.Arguments;
        if (args is null)
        {
            return false;
        }

        foreach (var arg in args.Value)
        {
            if (
                arg.NameEquals is null
                || !string.Equals(arg.NameEquals.Name.Identifier.ValueText, propertyName, StringComparison.Ordinal)
            )
            {
                continue;
            }

            var expr = arg.Expression;
            while (expr is ParenthesizedExpressionSyntax paren)
            {
                expr = paren.Expression;
            }

            if (expr is LiteralExpressionSyntax literal)
            {
                if (literal.IsKind(SyntaxKind.TrueLiteralExpression))
                {
                    value = true;
                    return true;
                }

                if (literal.IsKind(SyntaxKind.FalseLiteralExpression))
                {
                    value = false;
                    return true;
                }
            }

            if (compilation.ContainsSyntaxTree(expr.SyntaxTree))
            {
                var constant = compilation.GetSemanticModel(expr.SyntaxTree).GetConstantValue(expr);
                if (constant.HasValue && constant.Value is bool constBool)
                {
                    value = constBool;
                    return true;
                }
            }

            value = true;
            return true;
        }

        return false;
    }

    private static bool IsUnionType(INamedTypeSymbol named, INamedTypeSymbol? unionAttr)
    {
        var def = named.OriginalDefinition;
        if (HasSyntaxModifierToken(def, "union"))
        {
            return true;
        }

        foreach (var attribute in def.GetAttributes())
        {
            var attrClass = attribute.AttributeClass;
            if (attrClass is not null and not IErrorTypeSymbol)
            {
                if (
                    (unionAttr is not null && SymbolEqualityComparer.Default.Equals(attrClass, unionAttr))
                    || string.Equals(
                        GetFullMetadataName(attrClass),
                        WellKnownTypeNames.UNION_ATTRIBUTE,
                        StringComparison.Ordinal
                    )
                )
                {
                    return true;
                }

                continue;
            }

            if (
                IsUnresolvedOrAmbiguousAttribute(
                    attribute,
                    WellKnownTypeNames.UNION_ATTRIBUTE,
                    "System.Runtime.CompilerServices",
                    "Union",
                    "UnionAttribute"
                )
            )
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasSyntaxModifierToken(INamedTypeSymbol type, string keywordText)
    {
        foreach (var declRef in type.DeclaringSyntaxReferences)
        {
            if (declRef.GetSyntax() is not BaseTypeDeclarationSyntax baseDecl)
            {
                continue;
            }

            foreach (var token in baseDecl.ChildTokens())
            {
                if (
                    token != baseDecl.Identifier
                    && string.Equals(token.ValueText, keywordText, StringComparison.Ordinal)
                )
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsClosedAbstractClass(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Class, IsAbstract: true, IsClosed: true };

    private static bool TryEnqueueInferredDerivedTypes(
        Compilation compilation,
        INamedTypeSymbol named,
        Action<ITypeSymbol?> enqueue,
        out DiscoveryLimitKind limitExceeded
    )
    {
        limitExceeded = DiscoveryLimitKind.None;
        var globalNamespace = named.ContainingModule?.GlobalNamespace;
        if (globalNamespace is null)
        {
            return true;
        }

        var moduleTypes = new List<INamedTypeSymbol>();
        var scanStack = new Stack<INamespaceOrTypeSymbol>();
        scanStack.Push(globalNamespace);
        while (scanStack.Count > 0)
        {
            var symbol = scanStack.Pop();
            if (symbol is INamespaceSymbol ns)
            {
                foreach (var childNs in ns.GetNamespaceMembers())
                {
                    scanStack.Push(childNs);
                }

                foreach (var childType in ns.GetTypeMembers())
                {
                    scanStack.Push(childType);
                }

                continue;
            }

            if (symbol is not INamedTypeSymbol type)
            {
                continue;
            }

            moduleTypes.Add(type);
            foreach (var nested in type.GetTypeMembers())
            {
                scanStack.Push(nested);
            }
        }

        var rootDef = named.OriginalDefinition;
        var walkedClosedDefs = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default) { rootDef };
        var closedWorklist = new Stack<INamedTypeSymbol>();
        closedWorklist.Push(rootDef);
        var allClosed = true;

        while (closedWorklist.Count > 0)
        {
            var parentDef = closedWorklist.Pop();
            if (walkedClosedDefs.Count > MAX_REACHABLE_TYPES)
            {
                limitExceeded = DiscoveryLimitKind.TotalReachableTypes;
                return false;
            }

            foreach (var candidate in moduleTypes)
            {
                if (
                    candidate.TypeKind != TypeKind.Class
                    || SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, parentDef)
                    || candidate.BaseType is not { } candidateBase
                    || !SymbolEqualityComparer.Default.Equals(candidateBase.OriginalDefinition, parentDef)
                )
                {
                    continue;
                }

                if (IsClosedAbstractClass(candidate))
                {
                    var candidateDef = candidate.OriginalDefinition;
                    if (walkedClosedDefs.Add(candidateDef))
                    {
                        closedWorklist.Push(candidateDef);
                    }

                    continue;
                }

                if (!IsDerivedAtLeastAsVisibleAs(candidate, named))
                {
                    continue;
                }

                if (!HasOpenGenericInHierarchy(candidate))
                {
                    enqueue(candidate);
                    continue;
                }

                if (
                    TryCloseDerivedType(
                        compilation,
                        candidate,
                        named,
                        out var closedDerivedType,
                        out var closeLimitExceeded
                    )
                )
                {
                    enqueue(closedDerivedType);
                }
                else if (closeLimitExceeded != DiscoveryLimitKind.None)
                {
                    limitExceeded = closeLimitExceeded;
                    return false;
                }
                else
                {
                    allClosed = false;
                }
            }
        }

        return allClosed;
    }

    private static bool HasOpenGenericInHierarchy(INamedTypeSymbol type)
    {
        for (var level = type; level is not null; level = level.ContainingType)
        {
            if (IsOpenGeneric(level))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDerivedAtLeastAsVisibleAs(INamedTypeSymbol derived, INamedTypeSymbol baseType)
    {
        var derivedAcc = derived.DeclaredAccessibility;
        if (derivedAcc == Accessibility.Public)
        {
            return true;
        }

        for (
            var baseSymbol = (ISymbol?)baseType;
            baseSymbol is not null && baseSymbol.Kind != SymbolKind.Namespace;
            baseSymbol = baseSymbol.ContainingSymbol
        )
        {
            var baseAcc = baseSymbol.DeclaredAccessibility;
            switch (derivedAcc)
            {
                case Accessibility.Internal:
                    if (
                        baseAcc is Accessibility.Private or Accessibility.Internal or Accessibility.ProtectedAndInternal
                        && HasInternalAccess(baseSymbol.ContainingAssembly, derived.ContainingAssembly)
                    )
                    {
                        return true;
                    }

                    break;

                case Accessibility.ProtectedAndInternal:
                    if (
                        baseAcc is Accessibility.Private or Accessibility.Internal or Accessibility.ProtectedAndInternal
                        && HasInternalAccess(baseSymbol.ContainingAssembly, derived.ContainingAssembly)
                        && IsProtectedConditionMet(derived, baseSymbol, baseAcc)
                    )
                    {
                        return true;
                    }

                    break;

                case Accessibility.Protected:
                    if (IsProtectedConditionMet(derived, baseSymbol, baseAcc))
                    {
                        return true;
                    }

                    break;

                case Accessibility.ProtectedOrInternal:
                    if (derived.ContainingType is { } derivedParent)
                    {
                        if (baseAcc == Accessibility.Private)
                        {
                            if (
                                HasInternalAccess(baseSymbol.ContainingAssembly, derived.ContainingAssembly)
                                || AnyContainingTypeInheritsFrom(baseSymbol, derivedParent)
                            )
                            {
                                return true;
                            }
                        }
                        else if (baseAcc == Accessibility.Internal)
                        {
                            if (HasInternalAccess(baseSymbol.ContainingAssembly, derived.ContainingAssembly))
                            {
                                return true;
                            }
                        }
                        else if (baseAcc == Accessibility.Protected)
                        {
                            if (baseSymbol.ContainingType is { } bp && InheritsFromOrEquals(bp, derivedParent))
                            {
                                return true;
                            }
                        }
                        else if (baseAcc == Accessibility.ProtectedAndInternal)
                        {
                            if (
                                HasInternalAccess(baseSymbol.ContainingAssembly, derived.ContainingAssembly)
                                || (baseSymbol.ContainingType is { } bp2 && InheritsFromOrEquals(bp2, derivedParent))
                            )
                            {
                                return true;
                            }
                        }
                        else if (baseAcc == Accessibility.ProtectedOrInternal)
                        {
                            if (
                                HasInternalAccess(baseSymbol.ContainingAssembly, derived.ContainingAssembly)
                                && baseSymbol.ContainingType is { } bp3
                                && InheritsFromOrEquals(bp3, derivedParent)
                            )
                            {
                                return true;
                            }
                        }
                    }

                    break;

                case Accessibility.Private:
                    if (baseAcc == Accessibility.Private && derived.ContainingType is { } dp)
                    {
                        var dpDef = dp.OriginalDefinition;
                        for (var parent = baseSymbol.ContainingType; parent is not null; parent = parent.ContainingType)
                        {
                            if (SymbolEqualityComparer.Default.Equals(parent.OriginalDefinition, dpDef))
                            {
                                return true;
                            }
                        }
                    }

                    break;
            }
        }

        return false;
    }

    private static bool IsProtectedConditionMet(INamedTypeSymbol derived, ISymbol baseSymbol, Accessibility baseAcc)
    {
        if (derived.ContainingType is not { } derivedParent)
        {
            return false;
        }

        if (baseAcc == Accessibility.Private)
        {
            return AnyContainingTypeInheritsFrom(baseSymbol, derivedParent);
        }

        if (baseAcc is Accessibility.Protected or Accessibility.ProtectedAndInternal)
        {
            return baseSymbol.ContainingType is { } bp && InheritsFromOrEquals(bp, derivedParent);
        }

        return false;
    }

    private static bool AnyContainingTypeInheritsFrom(ISymbol symbol, INamedTypeSymbol superType)
    {
        for (var parent = symbol.ContainingType; parent is not null; parent = parent.ContainingType)
        {
            if (InheritsFromOrEquals(parent, superType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool InheritsFromOrEquals(INamedTypeSymbol subType, INamedTypeSymbol superType)
    {
        var superDef = superType.OriginalDefinition;
        for (var current = subType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, superDef))
            {
                return true;
            }
        }

        if (superDef.TypeKind == TypeKind.Interface)
        {
            foreach (var iface in subType.AllInterfaces)
            {
                if (SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, superDef))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasInternalAccess(IAssemblySymbol? fromAssembly, IAssemblySymbol? toAssembly) =>
        fromAssembly is not null
        && toAssembly is not null
        && (SymbolEqualityComparer.Default.Equals(fromAssembly, toAssembly) || toAssembly.GivesAccessTo(fromAssembly));

    private static bool IsConstructibleDerivedTypeArgument(ITypeSymbol arg) =>
        arg.SpecialType != SpecialType.System_Void
        && arg is not IPointerTypeSymbol and not IFunctionPointerTypeSymbol and not ITypeParameterSymbol
        && (
            arg is not IErrorTypeSymbol error
            || TryResolveUnanimousAmbiguousCandidate(error, out _)
            || (error.IsTupleType && !error.TupleElements.IsEmpty)
        );

    private static bool TryCloseDerivedType(
        Compilation compilation,
        INamedTypeSymbol derivedType,
        INamedTypeSymbol baseType,
        out INamedTypeSymbol? closedDerivedType,
        out DiscoveryLimitKind limitExceeded
    )
    {
        closedDerivedType = null;
        limitExceeded = DiscoveryLimitKind.None;
        var def = derivedType.OriginalDefinition;
        var targetDef = baseType.OriginalDefinition;

        var matchingPatterns = new List<INamedTypeSymbol>();
        for (var current = def; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, targetDef))
            {
                matchingPatterns.Add(current);
            }
        }

        if (targetDef.TypeKind == TypeKind.Interface)
        {
            foreach (var iface in def.AllInterfaces)
            {
                if (SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, targetDef))
                {
                    matchingPatterns.Add(iface);
                }
            }
        }

        var successfulBindings = (Dictionary<ITypeParameterSymbol, ITypeSymbol>?)null;
        foreach (var pattern in matchingPatterns)
        {
            var bindings = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
            var visited = 0;
            var argsMatched = true;
            for (var i = 0; i < pattern.TypeArguments.Length; i++)
            {
                if (
                    !TryUnifyType(
                        pattern.TypeArguments[i],
                        baseType.TypeArguments[i],
                        bindings,
                        ref visited,
                        out var argLimitExceeded
                    )
                )
                {
                    if (argLimitExceeded)
                    {
                        limitExceeded = DiscoveryLimitKind.ConstructedTypeDepthOrNodes;
                        return false;
                    }

                    argsMatched = false;
                    break;
                }
            }

            if (!argsMatched)
            {
                continue;
            }

            var allHierarchyParamsBoundByArgs = AllHierarchyTypeParametersBound(def, bindings);
            var containingLimitExceeded = false;
            var containingMatched =
                pattern.ContainingType is null
                || TryUnifyType(
                    pattern.ContainingType,
                    baseType.ContainingType,
                    bindings,
                    ref visited,
                    out containingLimitExceeded
                );
            if (containingLimitExceeded)
            {
                limitExceeded = DiscoveryLimitKind.ConstructedTypeDepthOrNodes;
                return false;
            }

            if (
                !allHierarchyParamsBoundByArgs
                || !SymbolEqualityComparer.Default.Equals(pattern.ConstructedFrom, targetDef)
            )
            {
                continue;
            }

            if (!containingMatched)
            {
                return false;
            }

            if (successfulBindings is not null)
            {
                return false;
            }

            successfulBindings = bindings;
        }

        if (successfulBindings is null)
        {
            return false;
        }

        var levels = new Stack<INamedTypeSymbol>();
        for (var level = def; level is not null; level = level.ContainingType)
        {
            levels.Push(level);
        }

        var hierarchyParams = new List<ITypeParameterSymbol>();
        foreach (var levelDef in levels)
        {
            foreach (var typeParameter in levelDef.TypeParameters)
            {
                if (!successfulBindings.TryGetValue(typeParameter, out var arg))
                {
                    return false;
                }

                if (!IsConstructibleDerivedTypeArgument(arg))
                {
                    return false;
                }

                hierarchyParams.Add(typeParameter);
            }
        }

        if (
            !TryValidateGenericConstraints(
                compilation,
                hierarchyParams,
                successfulBindings,
                out var constraintLimitExceeded
            )
        )
        {
            limitExceeded = constraintLimitExceeded;
            return false;
        }

        var constructed = (INamedTypeSymbol?)null;
        while (levels.Count > 0)
        {
            var levelDef = levels.Pop();
            var levelSymbol = constructed is null
                ? levelDef
                : constructed
                    .GetTypeMembers(levelDef.Name, levelDef.Arity)
                    .FirstOrDefault(t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, levelDef))
                    ?? levelDef;
            if (!levelSymbol.IsGenericType || levelDef.TypeParameters.IsEmpty)
            {
                constructed = levelSymbol;
                continue;
            }

            var args = new ITypeSymbol[levelDef.TypeParameters.Length];
            for (var i = 0; i < levelDef.TypeParameters.Length; i++)
            {
                args[i] = successfulBindings[levelDef.TypeParameters[i]];
            }

            constructed = levelSymbol.Construct(args);
        }

        closedDerivedType = constructed;
        return constructed is not null;
    }

    private static bool AllHierarchyTypeParametersBound(
        INamedTypeSymbol def,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> bindings
    )
    {
        for (var level = def; level is not null; level = level.ContainingType)
        {
            foreach (var typeParameter in level.TypeParameters)
            {
                if (!bindings.ContainsKey(typeParameter))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsForeignCoreLibAssembly(IAssemblySymbol? assembly) =>
        assembly?.GetTypeByMetadataName("System.Object") is { SpecialType: SpecialType.None };

    private static bool IsMissingCoreLibKindBase(IErrorTypeSymbol errorBase) =>
        errorBase.CandidateSymbols.IsEmpty
        && errorBase.ContainingType is null
        && errorBase.Arity == 0
        && errorBase.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
        && errorBase.MetadataName is "ValueType" or "Enum" or "MulticastDelegate";

    private static bool UsesForeignCoreLib(
        Compilation compilation,
        ITypeSymbol type,
        HashSet<ITypeSymbol> seen,
        HashSet<INamedTypeSymbol> activeDefinitions,
        ref int visited,
        out DiscoveryLimitKind limitExceeded
    )
    {
        limitExceeded = DiscoveryLimitKind.None;
        if (!seen.Add(type))
        {
            return false;
        }

        if (++visited > MAX_CONSTRUCTED_TYPE_NODES)
        {
            limitExceeded = DiscoveryLimitKind.ConstructedTypeDepthOrNodes;
            return true;
        }

        if (type is IArrayTypeSymbol array)
        {
            return UsesForeignCoreLib(
                compilation,
                array.ElementType,
                seen,
                activeDefinitions,
                ref visited,
                out limitExceeded
            );
        }

        if (type is not INamedTypeSymbol named)
        {
            return false;
        }

        if (IsForeignCoreLibAssembly(named.ContainingAssembly))
        {
            return true;
        }

        if (
            named.ContainingType is not null
            && UsesForeignCoreLib(
                compilation,
                named.ContainingType,
                seen,
                activeDefinitions,
                ref visited,
                out limitExceeded
            )
        )
        {
            return true;
        }

        foreach (var typeArg in named.TypeArguments)
        {
            if (UsesForeignCoreLib(compilation, typeArg, seen, activeDefinitions, ref visited, out limitExceeded))
            {
                return true;
            }
        }

        var walkedDefinition = activeDefinitions.Add(named.OriginalDefinition);
        try
        {
            if (walkedDefinition)
            {
                var declaring = named;
                for (var current = named.BaseType; current is not null; current = current.BaseType)
                {
                    if (
                        (
                            current is IErrorTypeSymbol errorBase
                            && IsMissingCoreLibKindBase(errorBase)
                            && declaring.OriginalDefinition.DeclaringSyntaxReferences.IsEmpty
                        ) || IsForeignCoreLibAssembly(current.ContainingAssembly)
                    )
                    {
                        return true;
                    }

                    if (
                        current.ContainingType is not null
                        && UsesForeignCoreLib(
                            compilation,
                            current.ContainingType,
                            seen,
                            activeDefinitions,
                            ref visited,
                            out limitExceeded
                        )
                    )
                    {
                        return true;
                    }

                    foreach (var baseArg in current.TypeArguments)
                    {
                        if (
                            UsesForeignCoreLib(
                                compilation,
                                baseArg,
                                seen,
                                activeDefinitions,
                                ref visited,
                                out limitExceeded
                            )
                        )
                        {
                            return true;
                        }
                    }

                    declaring = current;
                }

                var isCompilationCoreLib =
                    compilation.ObjectType.TypeKind != TypeKind.Error
                    && SymbolEqualityComparer.Default.Equals(
                        named.ContainingAssembly,
                        compilation.ObjectType.ContainingAssembly
                    );
                if (!isCompilationCoreLib)
                {
                    foreach (var iface in named.AllInterfaces)
                    {
                        if (
                            UsesForeignCoreLib(
                                compilation,
                                iface,
                                seen,
                                activeDefinitions,
                                ref visited,
                                out limitExceeded
                            )
                        )
                        {
                            return true;
                        }
                    }
                }
            }
        }
        finally
        {
            if (walkedDefinition)
            {
                activeDefinitions.Remove(named.OriginalDefinition);
            }
        }

        return false;
    }

    private static bool TryValidateGenericConstraints(
        Compilation compilation,
        List<ITypeParameterSymbol> parameters,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> bindings,
        out DiscoveryLimitKind limitExceeded
    )
    {
        limitExceeded = DiscoveryLimitKind.None;
        var visited = 0;
        var foreignCoreLibSeen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var foreignCoreLibActiveDefs = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var foreignCoreLibVisited = 0;
        foreach (var param in parameters)
        {
            var boundArg = bindings[param];
            var hasConstraint =
                param.HasReferenceTypeConstraint
                || param.HasValueTypeConstraint
                || param.HasUnmanagedTypeConstraint
                || param.HasConstructorConstraint
                || !param.ConstraintTypes.IsEmpty;

            if (!hasConstraint)
            {
                if (boundArg is not IErrorTypeSymbol)
                {
                    if (boundArg.IsRefLikeType && !param.AllowsRefLikeType)
                    {
                        return false;
                    }

                    continue;
                }

                if (boundArg is IErrorTypeSymbol { IsTupleType: true, TupleElements.IsEmpty: false })
                {
                    continue;
                }
            }

            // Ambiguous framework types are error symbols that report themselves as reference types,
            // so validate every unanimous candidate recursively before reading symbol flags.
            if (
                !TrySubstituteAndExpandType(
                    compilation,
                    boundArg,
                    bindings: null,
                    depth: 0,
                    ref visited,
                    out var argCandidates,
                    out var argLimitExceeded
                ) || argCandidates.IsEmpty
            )
            {
                limitExceeded = argLimitExceeded;
                return false;
            }

            foreach (var arg in argCandidates)
            {
                if (
                    UsesForeignCoreLib(
                        compilation,
                        arg,
                        foreignCoreLibSeen,
                        foreignCoreLibActiveDefs,
                        ref foreignCoreLibVisited,
                        out var argForeignLimitExceeded
                    )
                )
                {
                    limitExceeded = argForeignLimitExceeded;
                    return false;
                }

                if (arg.IsRefLikeType && !param.AllowsRefLikeType)
                {
                    return false;
                }

                if (param.HasReferenceTypeConstraint && !arg.IsReferenceType)
                {
                    return false;
                }

                if (
                    (param.HasValueTypeConstraint || param.HasUnmanagedTypeConstraint)
                    && (
                        !arg.IsValueType
                        || arg is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T }
                    )
                )
                {
                    return false;
                }

                if (param.HasUnmanagedTypeConstraint && !arg.IsUnmanagedType)
                {
                    return false;
                }

                if (param.HasConstructorConstraint && !SatisfiesNewConstraint(arg))
                {
                    return false;
                }
            }

            foreach (var constraintType in param.ConstraintTypes)
            {
                if (
                    !TrySubstituteAndExpandType(
                        compilation,
                        constraintType,
                        bindings,
                        depth: 0,
                        ref visited,
                        out var constraintCandidates,
                        out var subLimitExceeded
                    )
                )
                {
                    limitExceeded = subLimitExceeded;
                    return false;
                }

                if (constraintCandidates.IsEmpty)
                {
                    return false;
                }

                foreach (var constraintCandidate in constraintCandidates)
                {
                    if (
                        UsesForeignCoreLib(
                            compilation,
                            constraintCandidate,
                            foreignCoreLibSeen,
                            foreignCoreLibActiveDefs,
                            ref foreignCoreLibVisited,
                            out var constraintForeignLimitExceeded
                        )
                    )
                    {
                        limitExceeded = constraintForeignLimitExceeded;
                        return false;
                    }
                }

                if (!SatisfiesTypeConstraint(compilation, argCandidates, constraintCandidates))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool SatisfiesNewConstraint(ITypeSymbol arg)
    {
        if (arg is not INamedTypeSymbol named)
        {
            return false;
        }

        var hasRequiredMembers = HasRequiredMembers(named);
        if (named.IsValueType)
        {
            if (!hasRequiredMembers)
            {
                return true;
            }

            foreach (var ctor in named.InstanceConstructors)
            {
                if (
                    ctor.Parameters.IsEmpty
                    && ctor.DeclaredAccessibility == Accessibility.Public
                    && HasSetsRequiredMembersAttribute(ctor)
                )
                {
                    return true;
                }
            }

            return false;
        }

        if (named is not { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false })
        {
            return false;
        }

        foreach (var ctor in named.InstanceConstructors)
        {
            if (
                ctor.Parameters.IsEmpty
                && ctor.DeclaredAccessibility == Accessibility.Public
                && (!hasRequiredMembers || HasSetsRequiredMembersAttribute(ctor))
            )
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasRequiredMembers(INamedTypeSymbol type)
    {
        for (
            var current = type;
            current is not null
                && current.SpecialType != SpecialType.System_Object
                && current.SpecialType != SpecialType.System_ValueType;
            current = current.BaseType
        )
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasSetsRequiredMembersAttribute(IMethodSymbol ctor)
    {
        foreach (var attr in ctor.GetAttributes())
        {
            var attrClass = attr.AttributeClass;
            var matches = attrClass is not null and not IErrorTypeSymbol
                ? string.Equals(
                    GetFullMetadataName(attrClass),
                    WellKnownTypeNames.SETS_REQUIRED_MEMBERS,
                    StringComparison.Ordinal
                )
                : IsUnresolvedOrAmbiguousAttribute(
                    attr,
                    WellKnownTypeNames.SETS_REQUIRED_MEMBERS,
                    "System.Diagnostics.CodeAnalysis",
                    "SetsRequiredMembers",
                    "SetsRequiredMembersAttribute"
                );
            if (matches)
            {
                return true;
            }
        }

        return false;
    }

    private static bool SatisfiesTypeConstraint(
        Compilation compilation,
        ImmutableArray<ITypeSymbol> argCandidates,
        ImmutableArray<ITypeSymbol> constraintCandidates
    )
    {
        if (compilation is not CSharpCompilation csharpCompilation || argCandidates.IsEmpty)
        {
            return false;
        }

        foreach (var argCandidate in argCandidates)
        {
            var matched = false;
            foreach (var constraintCandidate in constraintCandidates)
            {
                if (ConvertsToConstraint(csharpCompilation, argCandidate, constraintCandidate))
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    private static bool ConvertsToConstraint(CSharpCompilation compilation, ITypeSymbol arg, ITypeSymbol constraintType)
    {
        var conversion = compilation.ClassifyConversion(arg, constraintType);
        if (conversion.IsIdentity || (conversion.IsImplicit && conversion.IsReference))
        {
            return true;
        }

        if (arg.IsValueType)
        {
            var boxingSource = arg
                is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableArg
                ? nullableArg.OriginalDefinition
                : arg;
            var boxingConversion = ReferenceEquals(boxingSource, arg)
                ? conversion
                : compilation.ClassifyConversion(boxingSource, constraintType);
            if (boxingConversion.IsImplicit && boxingConversion.IsBoxing)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TrySubstituteAndExpandType(
        Compilation compilation,
        ITypeSymbol type,
        Dictionary<ITypeParameterSymbol, ITypeSymbol>? bindings,
        int depth,
        ref int visited,
        out ImmutableArray<ITypeSymbol> results,
        out DiscoveryLimitKind limitExceeded
    )
    {
        results = [];
        limitExceeded = DiscoveryLimitKind.None;
        if (depth > MAX_CONSTRUCTED_TYPE_DEPTH || ++visited > MAX_CONSTRUCTED_TYPE_NODES)
        {
            limitExceeded = DiscoveryLimitKind.ConstructedTypeDepthOrNodes;
            return false;
        }

        if (type is ITypeParameterSymbol param)
        {
            if (
                bindings is null
                || !bindings.TryGetValue(param, out var bound)
                || !IsConstructibleDerivedTypeArgument(bound)
            )
            {
                return false;
            }

            // Substitute at the same depth so expanding a type parameter adds no extra nesting level.
            return TrySubstituteAndExpandType(
                compilation,
                bound,
                bindings: null,
                depth,
                ref visited,
                out results,
                out limitExceeded
            );
        }

        if (type is IErrorTypeSymbol error)
        {
            if (!TryResolveUnanimousAmbiguousCandidate(error, out _))
            {
                return false;
            }

            var candidates = error.CandidateSymbols.OfType<INamedTypeSymbol>().ToList();
            if (candidates.Count == 0)
            {
                return false;
            }

            if (candidates.Count > MAX_AMBIGUOUS_EXPANSIONS)
            {
                limitExceeded = DiscoveryLimitKind.AmbiguousExpansions;
                return false;
            }

            if (error.TypeArguments.IsEmpty)
            {
                results = [.. candidates];
                return true;
            }

            var expandedErrorArgs = new ImmutableArray<ITypeSymbol>[error.TypeArguments.Length];
            for (var i = 0; i < error.TypeArguments.Length; i++)
            {
                if (
                    !TrySubstituteAndExpandType(
                        compilation,
                        error.TypeArguments[i],
                        bindings,
                        depth + 1,
                        ref visited,
                        out var subArgs,
                        out limitExceeded
                    )
                )
                {
                    return false;
                }

                if (subArgs.IsEmpty || !subArgs.All(IsConstructibleDerivedTypeArgument))
                {
                    return false;
                }

                expandedErrorArgs[i] = subArgs;
            }

            if (!TryBuildArgumentCombinations(expandedErrorArgs, out var errorArgCombos, out limitExceeded))
            {
                return false;
            }

            var totalCount = (long)candidates.Count * errorArgCombos.Count;
            if (totalCount > MAX_AMBIGUOUS_EXPANSIONS)
            {
                limitExceeded = DiscoveryLimitKind.AmbiguousExpansions;
                return false;
            }

            var builder = ImmutableArray.CreateBuilder<ITypeSymbol>((int)totalCount);
            foreach (var candidate in candidates)
            {
                foreach (var combo in errorArgCombos)
                {
                    builder.Add(ConstructCandidate(candidate, combo));
                }
            }

            results = builder.MoveToImmutable();
            return true;
        }

        if (type is IArrayTypeSymbol array)
        {
            if (
                !TrySubstituteAndExpandType(
                    compilation,
                    array.ElementType,
                    bindings,
                    depth + 1,
                    ref visited,
                    out var expandedElements,
                    out limitExceeded
                )
            )
            {
                return false;
            }

            if (expandedElements.IsEmpty)
            {
                return false;
            }

            var builder = ImmutableArray.CreateBuilder<ITypeSymbol>(expandedElements.Length);
            foreach (var element in expandedElements)
            {
                if (element.IsRefLikeType)
                {
                    return false;
                }

                builder.Add(
                    SymbolEqualityComparer.Default.Equals(element, array.ElementType)
                        ? array
                        : compilation.CreateArrayTypeSymbol(element, array.Rank)
                );
            }

            results = builder.MoveToImmutable();
            return true;
        }

        if (type is INamedTypeSymbol { IsGenericType: true } named)
        {
            var containing = named.ContainingType;
            var containingCandidates = ImmutableArray<INamedTypeSymbol>.Empty;
            var containingChanged = false;
            if (containing is { IsGenericType: true })
            {
                if (
                    !TrySubstituteAndExpandType(
                        compilation,
                        containing,
                        bindings,
                        depth + 1,
                        ref visited,
                        out var subContainings,
                        out limitExceeded
                    )
                )
                {
                    return false;
                }

                if (subContainings.IsEmpty)
                {
                    return false;
                }

                var containingBuilder = ImmutableArray.CreateBuilder<INamedTypeSymbol>(subContainings.Length);
                foreach (var subContaining in subContainings)
                {
                    if (subContaining is not INamedTypeSymbol namedContaining)
                    {
                        return false;
                    }

                    containingBuilder.Add(namedContaining);
                    containingChanged |= !SymbolEqualityComparer.Default.Equals(namedContaining, containing);
                }

                containingCandidates = containingBuilder.MoveToImmutable();
            }

            var args = named.TypeArguments;
            var expandedArgs = new ImmutableArray<ITypeSymbol>[args.Length];
            var argsChanged = false;
            for (var i = 0; i < args.Length; i++)
            {
                if (
                    !TrySubstituteAndExpandType(
                        compilation,
                        args[i],
                        bindings,
                        depth + 1,
                        ref visited,
                        out var subArgs,
                        out limitExceeded
                    )
                )
                {
                    return false;
                }

                if (subArgs.IsEmpty || !subArgs.All(IsConstructibleDerivedTypeArgument))
                {
                    return false;
                }

                expandedArgs[i] = subArgs;
                argsChanged |= subArgs.Length != 1 || !SymbolEqualityComparer.Default.Equals(subArgs[0], args[i]);
            }

            if (!argsChanged && !containingChanged)
            {
                results = [named];
                return true;
            }

            if (!TryBuildArgumentCombinations(expandedArgs, out var argCombos, out limitExceeded))
            {
                return false;
            }

            if (containingCandidates.IsEmpty)
            {
                var builder = ImmutableArray.CreateBuilder<ITypeSymbol>(argCombos.Count);
                foreach (var combo in argCombos)
                {
                    builder.Add(
                        combo.Length == 0 ? named.OriginalDefinition : named.OriginalDefinition.Construct([.. combo])
                    );
                }

                results = builder.MoveToImmutable();
                return true;
            }

            var totalCount = (long)containingCandidates.Length * argCombos.Count;
            if (totalCount > MAX_AMBIGUOUS_EXPANSIONS)
            {
                limitExceeded = DiscoveryLimitKind.AmbiguousExpansions;
                return false;
            }

            var nestedBuilder = ImmutableArray.CreateBuilder<ITypeSymbol>((int)totalCount);
            foreach (var subContaining in containingCandidates)
            {
                foreach (var combo in argCombos)
                {
                    var nestedDef = subContaining
                        .GetTypeMembers(named.Name, combo.Length)
                        .FirstOrDefault(t =>
                            SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, named.OriginalDefinition)
                        );
                    if (nestedDef is null)
                    {
                        return false;
                    }

                    nestedBuilder.Add(combo.Length == 0 ? nestedDef : nestedDef.Construct([.. combo]));
                }
            }

            results = nestedBuilder.MoveToImmutable();
            return true;
        }

        results = [type];
        return true;
    }

    private static bool TryBuildArgumentCombinations(
        ImmutableArray<ITypeSymbol>[] expandedArgs,
        out List<ImmutableArray<ITypeSymbol>> combinations,
        out DiscoveryLimitKind limitExceeded
    )
    {
        combinations = [];
        limitExceeded = DiscoveryLimitKind.None;
        var totalCount = 1L;
        foreach (var choices in expandedArgs)
        {
            totalCount *= choices.Length;
            if (totalCount > MAX_AMBIGUOUS_EXPANSIONS)
            {
                limitExceeded = DiscoveryLimitKind.AmbiguousExpansions;
                return false;
            }
        }

        combinations.Capacity = (int)totalCount;
        combinations.Add([]);
        foreach (var choices in expandedArgs)
        {
            var next = new List<ImmutableArray<ITypeSymbol>>(combinations.Count * choices.Length);
            foreach (var prefix in combinations)
            {
                foreach (var choice in choices)
                {
                    next.Add(prefix.Add(choice));
                }
            }

            combinations = next;
        }

        return true;
    }

    private static bool TryUnifyType(
        ITypeSymbol pattern,
        ITypeSymbol concrete,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> bindings,
        ref int visited,
        out bool limitExceeded
    )
    {
        limitExceeded = false;
        var stack = new Stack<(ITypeSymbol Pattern, ITypeSymbol Concrete)>();
        stack.Push((StripNrt(pattern), StripNrt(concrete)));

        while (stack.Count > 0)
        {
            if (++visited > MAX_CONSTRUCTED_TYPE_NODES)
            {
                limitExceeded = true;
                return false;
            }

            var (p, c) = stack.Pop();
            if (p is ITypeParameterSymbol tp)
            {
                if (bindings.TryGetValue(tp, out var existing))
                {
                    if (!AreTypesEqualIgnoringTupleNames(existing, c, ref visited, out var eqLimitExceeded))
                    {
                        limitExceeded = eqLimitExceeded;
                        return false;
                    }
                }
                else
                {
                    bindings[tp] = c;
                }

                continue;
            }

            if (p is IArrayTypeSymbol pArr && c is IArrayTypeSymbol cArr && pArr.Rank == cArr.Rank)
            {
                stack.Push((StripNrt(pArr.ElementType), StripNrt(cArr.ElementType)));
                continue;
            }

            if (p is IPointerTypeSymbol pPtr && c is IPointerTypeSymbol cPtr)
            {
                stack.Push((StripNrt(pPtr.PointedAtType), StripNrt(cPtr.PointedAtType)));
                continue;
            }

            if (p is INamedTypeSymbol pNamed && c is INamedTypeSymbol cNamed)
            {
                pNamed = pNamed.TupleUnderlyingType ?? pNamed;
                cNamed = cNamed.TupleUnderlyingType ?? cNamed;
                if (SymbolEqualityComparer.Default.Equals(pNamed.OriginalDefinition, cNamed.OriginalDefinition))
                {
                    for (var i = 0; i < pNamed.TypeArguments.Length; i++)
                    {
                        stack.Push((StripNrt(pNamed.TypeArguments[i]), StripNrt(cNamed.TypeArguments[i])));
                    }

                    if (pNamed.ContainingType is not null)
                    {
                        stack.Push((pNamed.ContainingType, cNamed.ContainingType));
                    }

                    continue;
                }
            }

            if (!AreTypesEqualIgnoringTupleNames(p, c, ref visited, out var fallbackLimitExceeded))
            {
                limitExceeded = fallbackLimitExceeded;
                return false;
            }
        }

        return true;
    }

    private static bool AreTypesEqualIgnoringTupleNames(
        ITypeSymbol left,
        ITypeSymbol right,
        ref int visited,
        out bool limitExceeded
    )
    {
        limitExceeded = false;
        var stack = new Stack<(ITypeSymbol Left, ITypeSymbol Right)>();
        stack.Push((StripNrt(left), StripNrt(right)));

        while (stack.Count > 0)
        {
            if (++visited > MAX_CONSTRUCTED_TYPE_NODES)
            {
                limitExceeded = true;
                return false;
            }

            var (rawLeft, rawRight) = stack.Pop();
            var l = StripNrt(rawLeft);
            var r = StripNrt(rawRight);
            if (SymbolEqualityComparer.Default.Equals(l, r))
            {
                continue;
            }

            if (l is IArrayTypeSymbol lArr && r is IArrayTypeSymbol rArr && lArr.Rank == rArr.Rank)
            {
                stack.Push((lArr.ElementType, rArr.ElementType));
                continue;
            }

            if (l is IPointerTypeSymbol lPtr && r is IPointerTypeSymbol rPtr)
            {
                stack.Push((lPtr.PointedAtType, rPtr.PointedAtType));
                continue;
            }

            if (l is INamedTypeSymbol lNamed && r is INamedTypeSymbol rNamed)
            {
                if (
                    lNamed.IsTupleType
                    && rNamed.IsTupleType
                    && lNamed.TupleUnderlyingType is null
                    && rNamed.TupleUnderlyingType is null
                    && !lNamed.TupleElements.IsEmpty
                    && lNamed.TupleElements.Length == rNamed.TupleElements.Length
                )
                {
                    for (var i = 0; i < lNamed.TupleElements.Length; i++)
                    {
                        stack.Push((lNamed.TupleElements[i].Type, rNamed.TupleElements[i].Type));
                    }

                    continue;
                }

                lNamed = lNamed.TupleUnderlyingType ?? lNamed;
                rNamed = rNamed.TupleUnderlyingType ?? rNamed;
                if (SymbolEqualityComparer.Default.Equals(lNamed.OriginalDefinition, rNamed.OriginalDefinition))
                {
                    for (var i = 0; i < lNamed.TypeArguments.Length; i++)
                    {
                        stack.Push((lNamed.TypeArguments[i], rNamed.TypeArguments[i]));
                    }

                    if (lNamed.ContainingType is not null)
                    {
                        stack.Push((lNamed.ContainingType, rNamed.ContainingType));
                    }

                    continue;
                }
            }

            return false;
        }

        return true;
    }

    private static void EnqueueDeserializationConstructorParameters(
        INamedTypeSymbol named,
        INamedTypeSymbol? jsonConstructorAttr,
        Action<ITypeSymbol?> enqueue
    )
    {
        if (named.IsAbstract)
        {
            return;
        }

        var ctorWithAttribute = (IMethodSymbol?)null;
        var multipleAttributedCtors = false;
        var publicParameterlessCtor = (IMethodSymbol?)null;
        var lonePublicCtor = (IMethodSymbol?)null;
        var publicCtorCount = 0;

        foreach (var ctor in named.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared || ctor.IsStatic)
            {
                continue;
            }

            if (HasJsonConstructorAttribute(ctor, jsonConstructorAttr))
            {
                if (ctorWithAttribute is not null)
                {
                    multipleAttributedCtors = true;
                }
                else
                {
                    ctorWithAttribute = ctor;
                }
            }

            if (ctor.DeclaredAccessibility == Accessibility.Public)
            {
                publicCtorCount++;
                lonePublicCtor = publicCtorCount == 1 ? ctor : null;

                if (ctor.Parameters.Length == 0)
                {
                    publicParameterlessCtor = ctor;
                }
            }
        }

        if (multipleAttributedCtors)
        {
            return;
        }

        if (named.IsValueType && !IsKeyValuePairDefinition(named.OriginalDefinition) && ctorWithAttribute is null)
        {
            return;
        }

        var selectedCtor = ctorWithAttribute ?? publicParameterlessCtor ?? lonePublicCtor;
        if (selectedCtor is null)
        {
            return;
        }

        foreach (var parameter in selectedCtor.Parameters)
        {
            enqueue(parameter.Type);
        }
    }

    private static bool HasJsonConstructorAttribute(IMethodSymbol ctor, INamedTypeSymbol? jsonConstructorAttr)
    {
        foreach (var attribute in ctor.GetAttributes())
        {
            var attrClass = attribute.AttributeClass;
            if (attrClass is not null and not IErrorTypeSymbol)
            {
                if (
                    (
                        jsonConstructorAttr is not null
                        && SymbolEqualityComparer.Default.Equals(attrClass, jsonConstructorAttr)
                    )
                    || string.Equals(
                        GetFullMetadataName(attrClass),
                        WellKnownTypeNames.JSON_CONSTRUCTOR,
                        StringComparison.Ordinal
                    )
                )
                {
                    return true;
                }

                continue;
            }

            if (
                IsUnresolvedOrAmbiguousAttribute(
                    attribute,
                    WellKnownTypeNames.JSON_CONSTRUCTOR,
                    "System.Text.Json.Serialization",
                    "JsonConstructor",
                    "JsonConstructorAttribute"
                )
            )
            {
                return true;
            }
        }

        return false;
    }

    private static void EnqueueKnownGenericTypeArgs(INamedTypeSymbol type, Action<ITypeSymbol?> enqueue)
    {
        var def = type.OriginalDefinition;
        if (
            type.TypeArguments.Length == 1
            && (
                def.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                || IsKnownCollectionDefinition(def)
                || IsAsyncEnumerableDefinition(def)
                || IsMemoryDefinition(def)
            )
        )
        {
            enqueue(type.TypeArguments[0]);
        }
        else if (type.TypeArguments.Length == 2 && IsKnownDictionaryDefinition(def))
        {
            enqueue(type.TypeArguments[0]);
            enqueue(type.TypeArguments[1]);
        }
    }

    private static string GetFullMetadataName(INamedTypeSymbol type)
    {
        var parts = new Stack<string>();
        for (var current = type; current is not null; current = current.ContainingType)
        {
            parts.Push(current.MetadataName);
        }

        var ns = type.ContainingNamespace;
        if (ns is { IsGlobalNamespace: false })
        {
            var nsParts = new Stack<string>();
            for (var curNs = ns; curNs is { IsGlobalNamespace: false }; curNs = curNs.ContainingNamespace)
            {
                nsParts.Push(curNs.Name);
            }

            var sb = new StringBuilder();
            while (nsParts.Count > 0)
            {
                sb.Append(nsParts.Pop()).Append('.');
            }

            var first = true;
            while (parts.Count > 0)
            {
                if (!first)
                {
                    sb.Append('+');
                }

                first = false;
                sb.Append(parts.Pop());
            }

            return sb.ToString();
        }

        return string.Join("+", parts);
    }

    private static bool IsUnresolvedOrAmbiguousAttribute(
        AttributeData attribute,
        string fullMetadataName,
        string expectedNamespace,
        string shortName,
        string fullName
    )
    {
        var attrClass = attribute.AttributeClass;
        if (attrClass is IErrorTypeSymbol errorAttr && !errorAttr.CandidateSymbols.IsEmpty)
        {
            foreach (var candidate in errorAttr.CandidateSymbols)
            {
                if (
                    candidate is INamedTypeSymbol namedCandidate
                    && string.Equals(GetFullMetadataName(namedCandidate), fullMetadataName, StringComparison.Ordinal)
                )
                {
                    return true;
                }
            }

            return false;
        }

        if (attribute.ApplicationSyntaxReference?.GetSyntax() is not AttributeSyntax nameSyntax)
        {
            return false;
        }

        return IsUnqualifiedOrNamespaceAttributeSyntaxName(nameSyntax.Name, expectedNamespace, shortName, fullName);
    }

    private static bool IsUnqualifiedOrNamespaceAttributeSyntaxName(
        NameSyntax name,
        string expectedNamespace,
        string shortName,
        string fullName
    )
    {
        if (name is IdentifierNameSyntax id)
        {
            return id.Identifier.ValueText == shortName || id.Identifier.ValueText == fullName;
        }

        var segments = new Stack<string>();
        var current = name;
        while (current is not null)
        {
            switch (current)
            {
                case QualifiedNameSyntax q:
                    segments.Push(q.Right.Identifier.ValueText);
                    current = q.Left;
                    break;
                case AliasQualifiedNameSyntax alias:
                    segments.Push(alias.Name.Identifier.ValueText);
                    current = alias.Alias.Identifier.ValueText == "global" ? null : alias.Alias;
                    break;
                case IdentifierNameSyntax leaf:
                    segments.Push(leaf.Identifier.ValueText);
                    current = null;
                    break;
                default:
                    return false;
            }
        }

        var arr = segments.ToArray();
        var last = arr[^1];
        if (last != shortName && last != fullName)
        {
            return false;
        }

        if (arr.Length == 1)
        {
            return true;
        }

        var ns = string.Join(".", arr, 0, arr.Length - 1);
        return string.Equals(ns, expectedNamespace, StringComparison.Ordinal);
    }

    private static bool IsAlwaysConditionExpression(ExpressionSyntax expr)
    {
        while (expr is ParenthesizedExpressionSyntax paren)
        {
            expr = paren.Expression;
        }

        if (expr is CastExpressionSyntax cast)
        {
            var inner = cast.Expression;
            while (inner is ParenthesizedExpressionSyntax parenInner)
            {
                inner = parenInner.Expression;
            }

            return inner is LiteralExpressionSyntax { Token.Value: int castInt } && castInt == 1;
        }

        if (expr is MemberAccessExpressionSyntax memberAccess)
        {
            return memberAccess.Name.Identifier.ValueText == "Always"
                && memberAccess.Expression
                    is IdentifierNameSyntax { Identifier.ValueText: "JsonIgnoreCondition" }
                        or MemberAccessExpressionSyntax { Name.Identifier.ValueText: "JsonIgnoreCondition" };
        }

        return false;
    }

    private static bool IsUnconditionalJsonIgnoreSyntax(AttributeData attribute)
    {
        if (attribute.ApplicationSyntaxReference?.GetSyntax() is not AttributeSyntax syntax)
        {
            return false;
        }

        var args = syntax.ArgumentList?.Arguments;
        if (args is null || args.Value.Count == 0)
        {
            return true;
        }

        var hasCondition = false;
        var isAlways = false;
        foreach (var arg in args.Value)
        {
            if (arg.NameEquals is null)
            {
                return false;
            }

            if (string.Equals(arg.NameEquals.Name.Identifier.ValueText, "Condition", StringComparison.Ordinal))
            {
                hasCondition = true;
                isAlways = IsAlwaysConditionExpression(arg.Expression);
            }
        }

        return !hasCondition || isAlways;
    }

    private static bool HasUnconditionalJsonIgnore(ISymbol member, INamedTypeSymbol? jsonIgnoreAttr)
    {
        foreach (var attribute in member.GetAttributes())
        {
            var attrClass = attribute.AttributeClass;
            if (attrClass is not null and not IErrorTypeSymbol)
            {
                var isStjJsonIgnore =
                    (jsonIgnoreAttr is not null && SymbolEqualityComparer.Default.Equals(attrClass, jsonIgnoreAttr))
                    || string.Equals(
                        GetFullMetadataName(attrClass),
                        WellKnownTypeNames.JSON_IGNORE,
                        StringComparison.Ordinal
                    );
                if (!isStjJsonIgnore)
                {
                    continue;
                }

                if (attribute.AttributeConstructor is null)
                {
                    if (IsUnconditionalJsonIgnoreSyntax(attribute))
                    {
                        return true;
                    }

                    continue;
                }

                if (attribute.ConstructorArguments.Length > 0)
                {
                    continue;
                }

                var hasCondition = false;
                var isAlways = false;
                foreach (var namedArg in attribute.NamedArguments)
                {
                    if (!string.Equals(namedArg.Key, "Condition", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    hasCondition = true;
                    isAlways =
                        namedArg.Value.Kind != TypedConstantKind.Error
                        && namedArg.Value.Value is int conditionValue
                        && conditionValue == 1;
                    break;
                }

                if (!hasCondition || isAlways)
                {
                    return true;
                }

                continue;
            }

            if (
                !IsUnresolvedOrAmbiguousAttribute(
                    attribute,
                    WellKnownTypeNames.JSON_IGNORE,
                    "System.Text.Json.Serialization",
                    "JsonIgnore",
                    "JsonIgnoreAttribute"
                )
            )
            {
                continue;
            }

            if (IsUnconditionalJsonIgnoreSyntax(attribute))
            {
                return true;
            }
        }

        return false;
    }

    private static void EnqueueSelectedMemberTypes(
        INamedTypeSymbol type,
        INamedTypeSymbol? dataMemberAttr,
        INamedTypeSymbol? ignoreDataMemberAttr,
        INamedTypeSymbol? jsonIgnoreAttr,
        INamedTypeSymbol? jsonIncludeAttr,
        Action<ITypeSymbol?> enqueue,
        bool forSafetyWalk = false,
        HashSet<IPropertySymbol>? ignoredProperties = null
    )
    {
        var members = type.GetMembers()
            .Where(m => m is IPropertySymbol or IFieldSymbol)
            .Where(m => !m.IsStatic)
            .ToList();

        var hasDataMembers = members.Any(m =>
            HasNamedAttribute(m, dataMemberAttr, "DataMemberAttribute", "DataMember")
        );

        foreach (var member in members)
        {
            if (member is IPropertySymbol { IsIndexer: true })
            {
                continue;
            }

            if (forSafetyWalk)
            {
                if (
                    member is IPropertySymbol propCheck
                    && ignoredProperties is not null
                    && ignoredProperties.Contains(propCheck)
                )
                {
                    continue;
                }

                if (HasUnconditionalJsonIgnore(member, jsonIgnoreAttr))
                {
                    if (member is IPropertySymbol ignoredProp && ignoredProperties is not null)
                    {
                        for (
                            var overridden = ignoredProp.OverriddenProperty;
                            overridden is not null;
                            overridden = overridden.OverriddenProperty
                        )
                        {
                            if (SymbolEqualityComparer.Default.Equals(overridden.Type, ignoredProp.Type))
                            {
                                ignoredProperties.Add(overridden);
                            }
                        }
                    }

                    continue;
                }

                var isPublicProperty =
                    member is IPropertySymbol { DeclaredAccessibility: Accessibility.Public } prop
                    && (
                        prop.GetMethod is { DeclaredAccessibility: Accessibility.Public }
                        || prop.SetMethod is { DeclaredAccessibility: Accessibility.Public }
                    );
                var isPublicField = member is IFieldSymbol { DeclaredAccessibility: Accessibility.Public };
                var isJsonInclude =
                    (
                        (
                            member is IPropertySymbol includedProp
                            && (includedProp.GetMethod is not null || includedProp.SetMethod is not null)
                        )
                        || member is IFieldSymbol
                    ) && HasNamedAttribute(member, jsonIncludeAttr, "JsonIncludeAttribute", "JsonInclude");
                var isDataMember =
                    hasDataMembers && HasNamedAttribute(member, dataMemberAttr, "DataMemberAttribute", "DataMember");
                if (!isPublicProperty && !isPublicField && !isJsonInclude && !isDataMember)
                {
                    continue;
                }
            }
            else
            {
                if (
                    HasNamedAttribute(member, ignoreDataMemberAttr, "IgnoreDataMemberAttribute", "IgnoreDataMember")
                    || HasNamedAttribute(member, jsonIgnoreAttr, "JsonIgnoreAttribute", "JsonIgnore")
                )
                {
                    continue;
                }

                var isPublicReadableProperty =
                    member is IPropertySymbol { DeclaredAccessibility: Accessibility.Public, GetMethod: not null };

                if (hasDataMembers)
                {
                    if (!HasNamedAttribute(member, dataMemberAttr, "DataMemberAttribute", "DataMember"))
                    {
                        continue;
                    }
                }
                else if (!isPublicReadableProperty)
                {
                    continue;
                }
            }

            var memberType = member switch
            {
                IPropertySymbol p => p.Type,
                IFieldSymbol f => f.Type,
                _ => null,
            };

            enqueue(memberType);
        }
    }

    private static bool IsNonJsonFrameworkType(ITypeSymbol type)
    {
        if (type is IErrorTypeSymbol error)
        {
            if (TryResolveUnanimousAmbiguousCandidate(error, out _))
            {
                foreach (var symbol in error.CandidateSymbols)
                {
                    if (symbol is INamedTypeSymbol candidate && IsNonJsonFrameworkType(candidate))
                    {
                        return true;
                    }
                }

                return false;
            }

            return IsNonJsonFrameworkType(error, requireNamespace: false);
        }

        if (IsNonJsonFrameworkType(type, requireNamespace: true))
        {
            return true;
        }

        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (IsNonJsonFrameworkType(current, requireNamespace: true))
            {
                return true;
            }
        }

        if (type is INamedTypeSymbol named)
        {
            foreach (var iface in named.AllInterfaces)
            {
                if (IsNonJsonFrameworkType(iface, requireNamespace: true))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsNonJsonFrameworkType(ITypeSymbol type, bool requireNamespace) =>
        IsNonJsonFrameworkTypeName(type.Name, type.ContainingNamespace?.ToDisplayString(), requireNamespace);

    private static bool IsNonJsonFrameworkTypeName(string name) =>
        IsNonJsonFrameworkTypeName(name, ns: null, requireNamespace: false);

    private static bool IsNonJsonFrameworkTypeName(string name, string? ns, bool requireNamespace)
    {
        var expected = name switch
        {
            "IFormFile"
            or "IFormFileCollection"
            or "FormFile"
            or "FormFileCollection"
            or "HttpContext"
            or "HttpRequest"
            or "HttpResponse" => "Microsoft.AspNetCore.Http",
            "Stream" => "System.IO",
            "PipeReader" or "PipeWriter" => "System.IO.Pipelines",
            _ => null,
        };
        if (expected is null)
        {
            return false;
        }

        if (!requireNamespace || string.IsNullOrEmpty(ns))
        {
            return true;
        }

        return ns == expected || ns.StartsWith(expected + ".", StringComparison.Ordinal);
    }

    private static void WalkMembers(
        INamedTypeSymbol type,
        INamedTypeSymbol? dataContractAttr,
        INamedTypeSymbol? dataMemberAttr,
        INamedTypeSymbol? ignoreDataMemberAttr,
        INamedTypeSymbol? jsonIgnoreAttr,
        Action<ITypeSymbol?> enqueue
    )
    {
        if (type.IsTupleType && !type.TupleElements.IsEmpty)
        {
            foreach (var element in type.TupleElements)
            {
                enqueue(element.Type);
            }

            return;
        }

        if (IsStjCollectionType(type))
        {
            EnqueueCollectionAndDictionaryTypeArguments(type, enqueue);
            return;
        }

        EnqueueSelectedMemberTypes(
            type,
            dataMemberAttr,
            ignoreDataMemberAttr,
            jsonIgnoreAttr,
            jsonIncludeAttr: null,
            enqueue
        );

        if (
            type.BaseType is { SpecialType: not SpecialType.System_Object } baseType
            && HasNamedAttribute(baseType, dataContractAttr, "DataContractAttribute", "DataContract")
        )
        {
            enqueue(baseType);
        }
        else if (
            type.BaseType is { SpecialType: not SpecialType.System_Object } baseType2
            && HasNamedAttribute(
                baseType2.OriginalDefinition,
                dataContractAttr,
                "DataContractAttribute",
                "DataContract"
            )
        )
        {
            // Closed construction of a DataContract open generic base.
            enqueue(baseType2);
        }
    }

    private static bool IsSupportedCollection(INamedTypeSymbol named, out ITypeSymbol element)
    {
        element = null!;
        if (named is IErrorTypeSymbol)
        {
            return false;
        }

        if (!named.IsGenericType || named.TypeArguments.Length != 1)
        {
            // IEnumerable without T is not useful
            if (
                named.AllInterfaces.Any(i =>
                    i.OriginalDefinition.SpecialType == SpecialType.System_Collections_IEnumerable
                )
                && named.TypeArguments.Length == 1
            )
            {
                element = named.TypeArguments[0];
                return true;
            }

            return false;
        }

        if (IsKnownCollectionDefinition(named.OriginalDefinition))
        {
            element = named.TypeArguments[0];
            return true;
        }

        // Also treat types that implement IEnumerable<T>
        foreach (var iface in named.AllInterfaces)
        {
            if (
                iface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                && iface.TypeArguments.Length == 1
            )
            {
                element = iface.TypeArguments[0];
                return true;
            }
        }

        return false;
    }

    private static bool IsSupportedDictionary(INamedTypeSymbol named, out ITypeSymbol key, out ITypeSymbol value)
    {
        key = null!;
        value = null!;
        if (named is IErrorTypeSymbol)
        {
            return false;
        }

        if (!named.IsGenericType || named.TypeArguments.Length != 2)
        {
            return false;
        }

        if (IsKnownDictionaryDefinition(named.OriginalDefinition))
        {
            key = named.TypeArguments[0];
            value = named.TypeArguments[1];
            return true;
        }

        foreach (var iface in named.AllInterfaces)
        {
            if (iface.TypeArguments.Length == 2 && IsKnownDictionaryDefinition(iface.OriginalDefinition))
            {
                key = iface.TypeArguments[0];
                value = iface.TypeArguments[1];
                return true;
            }
        }

        return false;
    }

    private static ITypeSymbol StripNrt(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.None);

    private static ITypeSymbol UnwrapNullable(ITypeSymbol type)
    {
        if (
            type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n
            && n.TypeArguments.Length == 1
        )
        {
            return n.TypeArguments[0];
        }

        // Nullable reference annotations don't change the underlying type symbol.
        return type.WithNullableAnnotation(NullableAnnotation.None);
    }

    private static bool HasAttribute(ISymbol symbol, INamedTypeSymbol attributeType) =>
        symbol.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attributeType));

    private static bool HasNamedAttribute(ISymbol symbol, INamedTypeSymbol? attributeType, params string[] names)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (IsNamedAttribute(attribute, attributeType, names))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNamedAttribute(
        AttributeData attribute,
        INamedTypeSymbol? attributeType,
        params string[] names
    )
    {
        if (attributeType is not null && SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType))
        {
            return true;
        }

        var simpleName = attribute.AttributeClass?.Name;
        if (simpleName is not null && names.Contains(simpleName, StringComparer.Ordinal))
        {
            return true;
        }

        var display = attribute.AttributeClass?.ToDisplayString();
        return display is not null && names.Any(n => display.EndsWith(n, StringComparison.Ordinal));
    }

    private static bool IsPartialType(INamedTypeSymbol type)
    {
        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            if (
                reference.GetSyntax() is TypeDeclarationSyntax syntax
                && syntax.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword))
            )
            {
                return true;
            }
        }

        return false;
    }

    private static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol? baseType)
    {
        if (baseType is null)
        {
            return false;
        }

        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<INamedTypeSymbol> GetAllNamedTypes(INamespaceSymbol ns)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            foreach (var item in GetTypeAndNested(type))
            {
                yield return item;
            }
        }

        foreach (var child in ns.GetNamespaceMembers())
        {
            foreach (var type in GetAllNamedTypes(child))
            {
                yield return type;
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> GetTypeAndNested(INamedTypeSymbol type)
    {
        yield return type;
        foreach (var nested in type.GetTypeMembers())
        {
            foreach (var item in GetTypeAndNested(nested))
            {
                yield return item;
            }
        }
    }
}
