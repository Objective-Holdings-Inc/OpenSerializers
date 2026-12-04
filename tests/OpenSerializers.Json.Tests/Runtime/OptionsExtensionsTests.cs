using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FluentAssertions;
using OpenSerializers.Json;

namespace OpenSerializers.Json.Tests.Runtime;

public sealed class OptionsExtensionsTests
{
    [Fact]
    public void AddOpenJsonContext_requires_Default_property()
    {
        var options = new JsonSerializerOptions();
        var act = () => options.AddOpenJsonContext<BrokenContext>();
        act.Should().Throw<InvalidOperationException>();
    }

    private sealed class BrokenContext : JsonSerializerContext
    {
        public BrokenContext() : base(null) { }
        protected override JsonSerializerOptions? GeneratedSerializerOptions => null;
        public override JsonTypeInfo? GetTypeInfo(Type type) => null;
    }
}
