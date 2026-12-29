// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Collections.Immutable;

namespace OpenSerializers.Json.Discovery;

/// <summary>
/// Result of walking a compilation for OpenJson contexts and DataContract roots.
/// </summary>
public sealed class DiscoveryResult
{
    /// <summary>
    /// Creates a result from discovered contexts and compilation-level diagnostics.
    /// </summary>
    /// <param name="contexts">One entry per <c>[OpenJsonSerializerContext]</c> type, or one synthetic context for explicit-root collection.</param>
    /// <param name="diagnostics">Compilation-level diagnostics (not per-context).</param>
    public DiscoveryResult(ImmutableArray<DiscoveredContext> contexts, ImmutableArray<DiscoveryDiagnostic> diagnostics)
    {
        Contexts = contexts;
        Diagnostics = diagnostics;
    }

    /// <summary>One entry per <c>[OpenJsonSerializerContext]</c> type found, or one synthetic context for explicit-root collection.</summary>
    public ImmutableArray<DiscoveredContext> Contexts { get; }

    /// <summary>Compilation-level diagnostics (missing attribute, empty graph, OSJ0004, OSJ0009, OSJ0010).</summary>
    public ImmutableArray<DiscoveryDiagnostic> Diagnostics { get; }
}
