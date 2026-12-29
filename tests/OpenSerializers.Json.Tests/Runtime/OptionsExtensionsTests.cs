// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using OpenSerializers.Json;

namespace OpenSerializers.Json.Tests.Runtime;

public sealed class OptionsExtensionsTests
{
    [Test]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026",
        Justification = "Test asserts the reflection helper throws when Default is missing."
    )]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050",
        Justification = "Test asserts the reflection helper throws when Default is missing."
    )]
    public async Task AddOpenJsonContext_requires_Default_property()
    {
        var options = new JsonSerializerOptions();
        var act = () => options.AddOpenJsonContext<BrokenContext>();
        await Assert.That(act).Throws<InvalidOperationException>();
    }

    private sealed class BrokenContext : JsonSerializerContext
    {
        public BrokenContext()
            : base(null) { }

        protected override JsonSerializerOptions? GeneratedSerializerOptions => null;

        public override JsonTypeInfo? GetTypeInfo(Type type) => null;
    }
}
