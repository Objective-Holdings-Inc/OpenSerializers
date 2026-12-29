// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using OpenSerializers.Json.Discovery;
using OpenSerializers.Json.Tests.Infrastructure;
using VerifyTUnit;

namespace OpenSerializers.Json.Tests.Discovery;

public sealed class EmitterSnapshotTests
{
    [Test]
    public Task KitchenSink_emit_snapshot()
    {
        const string SOURCE = """
            using System;
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Json.Serialization;
            using OpenSerializers.Json;

            namespace Sample;

            public enum Color { Red, Green }

            [DataContract]
            public sealed class Leaf
            {
                [DataMember] public required int Value { get; init; }
            }

            [DataContract]
            public sealed class Root
            {
                [DataMember] public required Leaf Leaf { get; init; }
                [DataMember] public required List<Leaf> Leaves { get; init; }
                [DataMember] public required Color Color { get; init; }
                [DataMember] public required Guid Id { get; init; }
            }

            [OpenJsonSerializerContext]
            public partial class AppJsonContext : JsonSerializerContext;
            """;

        var compilation = CompilationHelper.Create(SOURCE);
        var result = JsonSerializableRootCollector.Collect(compilation);
        var emit = OpenJsonContextSourceEmitter.Emit(result.Contexts[0]);
        return Verifier.Verify(emit);
    }
}
