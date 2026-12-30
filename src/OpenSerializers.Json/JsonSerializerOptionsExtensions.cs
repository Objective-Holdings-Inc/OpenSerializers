// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenSerializers.Json;

/// <summary>
/// Helpers for wiring generated <see cref="JsonSerializerContext"/> instances into options.
/// </summary>
public static class JsonSerializerOptionsExtensions
{
    /// <summary>
    /// Inserts <typeparamref name="TContext"/>'s source-generated singleton context into the
    /// <see cref="JsonSerializerOptions.TypeInfoResolverChain"/> without reflection.
    /// </summary>
    /// <remarks>
    /// Generated <c>[OpenJsonSerializerContext]</c> partials implement
    /// <see cref="IOpenJsonSerializerContext"/> so this method is Native AOT and trim clean.
    /// </remarks>
    public static JsonSerializerOptions AddOpenJsonContext<TContext>(
        this JsonSerializerOptions options,
        bool insertAtFront = true
    )
        where TContext : JsonSerializerContext, IOpenJsonSerializerContext
    {
        ArgumentNullException.ThrowIfNull(options);

        var context = TContext.DefaultContext;
        if (insertAtFront)
        {
            options.TypeInfoResolverChain.Insert(0, context);
        }
        else
        {
            options.TypeInfoResolverChain.Add(context);
        }

        return options;
    }
}
