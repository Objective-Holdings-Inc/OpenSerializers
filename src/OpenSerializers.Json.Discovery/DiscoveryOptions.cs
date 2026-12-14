// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenSerializers.Json.Discovery;

/// <summary>
/// How open-generic DataContract skip diagnostics (OSJ0004) are reported.
/// </summary>
public enum OpenGenericWarningMode
{
    /// <summary>One summary warning with the skip count (default).</summary>
    Summary = 0,

    /// <summary>One warning per skipped open generic type.</summary>
    All = 1,

    /// <summary>Do not emit OSJ0004.</summary>
    None = 2,
}

/// <summary>
/// Options controlling which collection roots are emitted for discovered types.
/// </summary>
public sealed class DiscoveryOptions
{
    /// <summary>When true, emits T[] roots for array members. Default true.</summary>
    public bool IncludeArrays { get; init; } = true;

    /// <summary>When true, emits List&lt;T&gt; roots for List members. Default true.</summary>
    public bool IncludeList { get; init; } = true;

    /// <summary>When true, also registers closed collection interface types found on members. Default true.</summary>
    public bool IncludeDeclaredCollectionInterfaces { get; init; } = true;

    /// <summary>When true, registers dictionary types found on members. Default true.</summary>
    public bool IncludeDictionaries { get; init; } = true;

    /// <summary>
    /// Controls OSJ0004 noise for skipped open generic DataContract types. Default: Summary.
    /// </summary>
    public OpenGenericWarningMode OpenGenericWarningMode { get; init; } = OpenGenericWarningMode.Summary;
}
