// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Text.Json.Serialization;

namespace OpenSerializers.Json;

/// <summary>
/// Implemented by generated <c>[OpenJsonSerializerContext]</c> partials so
/// <see cref="JsonSerializerOptionsExtensions.AddOpenJsonContext{TContext}"/> reads
/// <c>TContext.Default</c> statically without reflection.
/// </summary>
public interface IOpenJsonSerializerContext
{
    /// <summary>Gets the source-generated singleton context instance.</summary>
    public static abstract JsonSerializerContext DefaultContext { get; }
}
