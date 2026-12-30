// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using OpenSerializers.Json;

namespace OpenSerializers.Json.Tests.Runtime;

public sealed class OptionsExtensionsTests
{
    [Test]
    public async Task AddOpenJsonContext_inserts_at_front_by_default_without_reflection()
    {
        var options = new JsonSerializerOptions();
        options.TypeInfoResolverChain.Add(new OtherContext());

        var returned = options.AddOpenJsonContext<TestContext>();

        await Assert.That(ReferenceEquals(returned, options)).IsTrue();
        await Assert.That(options.TypeInfoResolverChain.Count).IsEqualTo(2);
        await Assert.That(ReferenceEquals(options.TypeInfoResolverChain[0], TestContext.Default)).IsTrue();
    }

    [Test]
    public async Task AddOpenJsonContext_appends_when_insertAtFront_is_false()
    {
        var options = new JsonSerializerOptions();
        options.TypeInfoResolverChain.Add(new OtherContext());

        var returned = options.AddOpenJsonContext<TestContext>(insertAtFront: false);

        await Assert.That(ReferenceEquals(returned, options)).IsTrue();
        await Assert.That(options.TypeInfoResolverChain.Count).IsEqualTo(2);
        await Assert.That(ReferenceEquals(options.TypeInfoResolverChain[1], TestContext.Default)).IsTrue();
    }

    [Test]
    public async Task AddOpenJsonContext_throws_when_options_is_null()
    {
        JsonSerializerOptions options = null!;
        var act = () => options.AddOpenJsonContext<TestContext>();
        await Assert.That(act).Throws<ArgumentNullException>();
    }

    private sealed class TestContext : JsonSerializerContext, IOpenJsonSerializerContext
    {
        public static TestContext Default { get; } = new();

        static JsonSerializerContext IOpenJsonSerializerContext.DefaultContext => Default;

        public TestContext()
            : base(null) { }

        protected override JsonSerializerOptions? GeneratedSerializerOptions => null;

        public override JsonTypeInfo? GetTypeInfo(Type type) => null;
    }

    private sealed class OtherContext : JsonSerializerContext
    {
        public OtherContext()
            : base(null) { }

        protected override JsonSerializerOptions? GeneratedSerializerOptions => null;

        public override JsonTypeInfo? GetTypeInfo(Type type) => null;
    }
}
