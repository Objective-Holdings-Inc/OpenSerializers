// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenSerializers.Json.Package.Tests;

/// <summary>
/// A folder for one test run under the repository's git-ignored <c>artifacts</c> folder, deleted on dispose.
/// </summary>
internal sealed class RunFolder : IDisposable
{
    private readonly Action<string> _deleteTree;
    private readonly TextWriter _log;

    /// <param name="repoRoot">Repository root; the folder is created below its <c>artifacts</c> folder.</param>
    /// <param name="deleteTree">Deletes the folder and its content. Defaults to <see cref="Directory.Delete(string, bool)"/>.</param>
    /// <param name="log">Receives the message for a failed delete. Defaults to <see cref="Console.Error"/>.</param>
    public RunFolder(string repoRoot, Action<string>? deleteTree = null, TextWriter? log = null)
    {
        _log = log ?? Console.Error;
        _deleteTree = deleteTree ?? (path => Directory.Delete(path, recursive: true));
        Path = System.IO.Path.Combine(repoRoot, "artifacts", "package-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    /// <summary>
    /// Deletes the folder. An <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> (a file still in
    /// use, a permission problem) is logged and leaves the folder behind; every other exception escapes.
    /// </summary>
    public void Dispose()
    {
        if (!Directory.Exists(Path))
        {
            return;
        }

        try
        {
            _deleteTree(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.WriteLine($"Could not delete the run folder '{Path}': {ex.GetType().Name}: {ex.Message}");
        }
    }
}
