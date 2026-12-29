// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenSerializers.Json;

/// <summary>
/// Helpers for wiring generated <see cref="JsonSerializerContext"/> instances into options.
/// </summary>
public static class JsonSerializerOptionsExtensions
{
    /// <summary>
    /// Inserts <typeparamref name="TContext"/>.Default into the TypeInfoResolverChain.
    /// </summary>
    /// <remarks>
    /// Reads the STJ-generated <c>Default</c> property by reflection. That is AOT-unfriendly.
    /// A Native AOT consumer that already holds a context instance should insert it on
    /// <see cref="JsonSerializerOptions.TypeInfoResolverChain"/> directly.
    /// </remarks>
    [RequiresUnreferencedCode(
        "Reads TContext.Default via reflection. Insert a JsonSerializerContext instance you already hold when publishing Native AOT."
    )]
    [RequiresDynamicCode(
        "Reads TContext.Default via reflection. Insert a JsonSerializerContext instance you already hold when publishing Native AOT."
    )]
    public static JsonSerializerOptions AddOpenJsonContext<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TContext
    >(this JsonSerializerOptions options, bool insertAtFront = true)
        where TContext : JsonSerializerContext
    {
        ArgumentNullException.ThrowIfNull(options);

        var context = GetDefaultContext<TContext>();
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

    [RequiresUnreferencedCode("Reads TContext.Default via reflection.")]
    [RequiresDynamicCode("Reads TContext.Default via reflection.")]
    private static TContext GetDefaultContext<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TContext
    >()
        where TContext : JsonSerializerContext
    {
        var property = typeof(TContext).GetProperty(
            "Default",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static
        );

        if (property?.GetValue(null) is TContext context)
        {
            return context;
        }

        throw new InvalidOperationException(
            $"Type '{typeof(TContext).FullName}' does not expose a public static Default property of type {typeof(TContext).Name}."
        );
    }
}
