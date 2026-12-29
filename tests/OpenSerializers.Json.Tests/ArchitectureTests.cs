// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using OpenSerializers.Json;
using OpenSerializers.Json.Discovery;

namespace OpenSerializers.Json.Tests;

public sealed class ArchitectureTests
{
    [Test]
    public async Task NoReferenceToAnyProductProject()
    {
        foreach (
            var assembly in new[]
            {
                typeof(OpenJsonSerializerContextAttribute).Assembly,
                typeof(JsonSerializableRootCollector).Assembly,
            }
        )
        {
            await Assert.That(assembly.GetName().Name).StartsWith("OpenSerializers.");
            var names = assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
            await Assert
                .That(names)
                .All(n =>
                    n.StartsWith("System", StringComparison.Ordinal)
                    || n.StartsWith("Microsoft", StringComparison.Ordinal)
                    || n.StartsWith("netstandard", StringComparison.Ordinal)
                    || n.StartsWith("mscorlib", StringComparison.Ordinal)
                    || n.StartsWith("OpenSerializers", StringComparison.Ordinal)
                )
                .Because(string.Join(", ", names));
        }
    }

    [Test]
    public async Task JsonPackageDoesNotReferenceOpenTransportSerialization()
    {
        var names = typeof(OpenJsonSerializerContextAttribute)
            .Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();
        await Assert.That(names).DoesNotContain("OpenTransport.Serialization");
        await Assert.That(names).DoesNotContain(n => n.StartsWith("OpenTransport", StringComparison.Ordinal));
    }
}
