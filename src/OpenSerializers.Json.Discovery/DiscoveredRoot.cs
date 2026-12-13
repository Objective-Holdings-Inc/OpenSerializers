// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenSerializers.Json.Discovery;

/// <summary>
/// A single [JsonSerializable] root to emit, optionally with an explicit TypeInfoPropertyName
/// to avoid STJ SYSLIB1031 short-name collisions (e.g. List&lt;T&gt; vs types named List*Dto).
/// </summary>
public sealed class DiscoveredRoot : IComparable<DiscoveredRoot>, IEquatable<DiscoveredRoot>
{
    /// <summary>
    /// Creates a root from a fully qualified typeof display string.
    /// </summary>
    /// <param name="typeDisplayName">Fully qualified typeof(...) display string (global::...).</param>
    /// <param name="typeInfoPropertyName">
    /// Optional STJ TypeInfoPropertyName. Null means let STJ choose the default short name.
    /// </param>
    public DiscoveredRoot(string typeDisplayName, string? typeInfoPropertyName = null)
    {
        ArgumentNullException.ThrowIfNull(typeDisplayName);
        TypeDisplayName = typeDisplayName;
        TypeInfoPropertyName = typeInfoPropertyName;
    }

    /// <summary>Fully qualified typeof(...) display string (global::...).</summary>
    public string TypeDisplayName { get; }

    /// <summary>
    /// Optional STJ TypeInfoPropertyName. Null means let STJ choose the default short name.
    /// </summary>
    public string? TypeInfoPropertyName { get; }

    /// <inheritdoc />
    public int CompareTo(DiscoveredRoot? other)
    {
        if (other is null)
        {
            return 1;
        }

        var byType = string.CompareOrdinal(TypeDisplayName, other.TypeDisplayName);
        if (byType != 0)
        {
            return byType;
        }

        return string.CompareOrdinal(TypeInfoPropertyName, other.TypeInfoPropertyName);
    }

    /// <inheritdoc />
    public bool Equals(DiscoveredRoot? other) =>
        other is not null
        && string.Equals(TypeDisplayName, other.TypeDisplayName, StringComparison.Ordinal)
        && string.Equals(TypeInfoPropertyName, other.TypeInfoPropertyName, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is DiscoveredRoot other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(TypeDisplayName, TypeInfoPropertyName);

    /// <inheritdoc />
    public override string ToString() =>
        TypeInfoPropertyName is null ? TypeDisplayName : $"{TypeDisplayName} => {TypeInfoPropertyName}";

    /// <summary>Equality by type display name and TypeInfoPropertyName.</summary>
    public static bool operator ==(DiscoveredRoot? left, DiscoveredRoot? right) => Equals(left, right);

    /// <summary>Inequality by type display name and TypeInfoPropertyName.</summary>
    public static bool operator !=(DiscoveredRoot? left, DiscoveredRoot? right) => !Equals(left, right);

    /// <summary>Ordinal comparison of type display name, then TypeInfoPropertyName.</summary>
    public static bool operator <(DiscoveredRoot? left, DiscoveredRoot? right) =>
        Comparer<DiscoveredRoot>.Default.Compare(left, right) < 0;

    /// <summary>Ordinal comparison of type display name, then TypeInfoPropertyName.</summary>
    public static bool operator >(DiscoveredRoot? left, DiscoveredRoot? right) =>
        Comparer<DiscoveredRoot>.Default.Compare(left, right) > 0;

    /// <summary>Ordinal comparison of type display name, then TypeInfoPropertyName.</summary>
    public static bool operator <=(DiscoveredRoot? left, DiscoveredRoot? right) =>
        Comparer<DiscoveredRoot>.Default.Compare(left, right) <= 0;

    /// <summary>Ordinal comparison of type display name, then TypeInfoPropertyName.</summary>
    public static bool operator >=(DiscoveredRoot? left, DiscoveredRoot? right) =>
        Comparer<DiscoveredRoot>.Default.Compare(left, right) >= 0;
}
