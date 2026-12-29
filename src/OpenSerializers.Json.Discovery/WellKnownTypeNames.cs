// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenSerializers.Json.Discovery;

internal static class WellKnownTypeNames
{
    public const string DATA_CONTRACT = "System.Runtime.Serialization.DataContractAttribute";
    public const string DATA_MEMBER = "System.Runtime.Serialization.DataMemberAttribute";
    public const string IGNORE_DATA_MEMBER = "System.Runtime.Serialization.IgnoreDataMemberAttribute";
    public const string ENUM_MEMBER = "System.Runtime.Serialization.EnumMemberAttribute";
    public const string JSON_IGNORE = "System.Text.Json.Serialization.JsonIgnoreAttribute";
    public const string JSON_INCLUDE = "System.Text.Json.Serialization.JsonIncludeAttribute";
    public const string JSON_DERIVED_TYPE = "System.Text.Json.Serialization.JsonDerivedTypeAttribute";
    public const string JSON_CONSTRUCTOR = "System.Text.Json.Serialization.JsonConstructorAttribute";
    public const string JSON_POLYMORPHIC = "System.Text.Json.Serialization.JsonPolymorphicAttribute";
    public const string JSON_SOURCE_GENERATION_OPTIONS =
        "System.Text.Json.Serialization.JsonSourceGenerationOptionsAttribute";
    public const string JSON_SERIALIZER_CONTEXT = "System.Text.Json.Serialization.JsonSerializerContext";
    public const string OPEN_JSON_SERIALIZER_CONTEXT = "OpenSerializers.Json.OpenJsonSerializerContextAttribute";
    public const string UNION_ATTRIBUTE = "System.Runtime.CompilerServices.UnionAttribute";
    public const string SETS_REQUIRED_MEMBERS = "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute";
}
