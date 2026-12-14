// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Runtime.Serialization;
using System.Text.Json.Serialization;
using OpenSerializers.Json;

namespace OpenSerializers.Json.Benchmarks;

[DataContract]
public sealed class BenchItem
{
    [DataMember]
    public required int Id { get; init; }

    [DataMember]
    public required string Name { get; init; }

    [DataMember]
    public required decimal Price { get; init; }
}

[DataContract]
public sealed class BenchOrder
{
    [DataMember]
    public required Guid Id { get; init; }

    [DataMember]
    public required string Customer { get; init; }

    [DataMember]
    public required List<BenchItem> Items { get; init; }

    [DataMember]
    public required DateTimeOffset CreatedAt { get; init; }
}

[OpenJsonSerializerContext]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
public partial class MinimalBenchContext : JsonSerializerContext;

[JsonSerializable(typeof(BenchOrder))]
[JsonSerializable(typeof(BenchOrder[]))]
[JsonSerializable(typeof(List<BenchOrder>))]
[JsonSerializable(typeof(BenchItem))]
[JsonSerializable(typeof(BenchItem[]))]
[JsonSerializable(typeof(List<BenchItem>))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
public partial class ManualBenchContext : JsonSerializerContext;
