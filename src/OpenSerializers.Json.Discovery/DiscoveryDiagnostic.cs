// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenSerializers.Json.Discovery;

/// <summary>
/// Severity of a discovery diagnostic reported by the collector or MSBuild task.
/// </summary>
public enum DiscoveryDiagnosticSeverity
{
    /// <summary>Informational (OSJ0001 when no context is present).</summary>
    Info,

    /// <summary>Warning (skipped open generics, empty graphs).</summary>
    Warning,

    /// <summary>Error (invalid context OSJ0003, explicit open generic OSJ0004, or unusable/over-limit root OSJ0010).</summary>
    Error,
}

/// <summary>
/// A diagnostic produced while walking a compilation for JSON roots.
/// </summary>
public sealed class DiscoveryDiagnostic
{
    /// <summary>
    /// Creates a diagnostic with an OSJ id, severity, and message.
    /// </summary>
    /// <param name="id">Diagnostic id (OSJ0001–OSJ0010).</param>
    /// <param name="severity">Info, warning, or error.</param>
    /// <param name="message">Human-readable text.</param>
    /// <param name="path">Optional source path.</param>
    /// <param name="line">Optional 1-based line.</param>
    public DiscoveryDiagnostic(
        string id,
        DiscoveryDiagnosticSeverity severity,
        string message,
        string? path = null,
        int? line = null
    )
    {
        Id = id;
        Severity = severity;
        Message = message;
        Path = path;
        Line = line;
    }

    /// <summary>Diagnostic id (OSJ0001–OSJ0010).</summary>
    public string Id { get; }

    /// <summary>Info, warning, or error.</summary>
    public DiscoveryDiagnosticSeverity Severity { get; }

    /// <summary>Human-readable text.</summary>
    public string Message { get; }

    /// <summary>Optional source path when the diagnostic is tied to a file.</summary>
    public string? Path { get; }

    /// <summary>Optional 1-based line when the diagnostic is tied to a file.</summary>
    public int? Line { get; }

    /// <inheritdoc />
    public override string ToString() => $"{Id}: {Message}";
}
