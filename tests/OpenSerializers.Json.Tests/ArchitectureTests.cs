using FluentAssertions;
using OpenSerializers.Json;
using OpenSerializers.Json.Discovery;

namespace OpenSerializers.Json.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void NoReferenceToAnyProductProject()
    {
        foreach (
            var assembly in new[]
            {
                typeof(OpenJsonSerializerContextAttribute).Assembly,
                typeof(JsonSerializableRootCollector).Assembly,
            }
        )
        {
            assembly.GetName().Name.Should().StartWith("OpenSerializers.");
            var names = assembly
                .GetReferencedAssemblies()
                .Select(a => a.Name ?? string.Empty)
                .ToArray();
            names
                .Should()
                .OnlyContain(
                    n =>
                        n.StartsWith("System", StringComparison.Ordinal)
                        || n.StartsWith("Microsoft", StringComparison.Ordinal)
                        || n.StartsWith("netstandard", StringComparison.Ordinal)
                        || n.StartsWith("mscorlib", StringComparison.Ordinal)
                        || n.StartsWith("OpenSerializers", StringComparison.Ordinal),
                    because: string.Join(", ", names)
                );
        }
    }

    [Fact]
    public void JsonPackageDoesNotReferenceOpenTransportSerialization()
    {
        var names = typeof(OpenJsonSerializerContextAttribute)
            .Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();
        names.Should().NotContain("OpenTransport.Serialization");
        names.Should().NotContain(n => n.StartsWith("OpenTransport", StringComparison.Ordinal));
    }
}
