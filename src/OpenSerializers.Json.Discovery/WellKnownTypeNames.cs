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
    public const string JSON_SERIALIZER_CONTEXT = "System.Text.Json.Serialization.JsonSerializerContext";
    public const string OPEN_JSON_SERIALIZER_CONTEXT = "OpenSerializers.Json.OpenJsonSerializerContextAttribute";
}
