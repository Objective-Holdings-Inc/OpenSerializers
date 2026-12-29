#!/usr/bin/env dotnet
// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
// Fails when a tracked project file, package lock or file-based app names a banned package: a
// commercial or community-licensed dependency that must never be referenced. No secret or private
// pattern is involved, so CI runs it on every change. A project file is parsed as XML, so a reference
// split over several lines, a ">" inside an attribute value, an Include list ("a;b"), either quote style and any
// letter case of the element and attribute names are all found. A file that cannot be read as XML is an error. An id
// that an MSBuild property or item list builds ("Fluent$(X)") is not evaluated and is not found.
//   dotnet Scripts/BannedPackages.cs     exit 0 clean, 1 hit, 2 usage (git could not list the files, or a project
//                                        file cannot be read as XML)
// Fails when a tracked MSBuild file, nuspec, packages.config, package lock, global.json, dotnet-tools.json or
// file-based app names a banned package: a commercial or community-licensed dependency that must never be
// referenced. No secret or private pattern is involved, so CI runs it on every change.
//
// MSBuild files (.csproj, .fsproj, .vbproj, .proj, .props, .targets, .projitems, .shproj, .msbuildproj, .user,
// .vcxitems, .vcxproj, .pubxml, .sqlproj), .nuspec files and packages.config / packages.*.config files are
// streamed as XML (DTDs prohibited, bounded size/characters/entities/depth), so references split over lines,
// ">" inside attribute values, ";" lists, character references, MSBuild %XX hex escapes, either quote style,
// XML namespaces and any letter case are all found. Literal ";"-separated <Import Project="..." /> and
// <ProjectReference Include/Update="..." /> lists plus <NuspecFile> targets inside the repository are followed
// (with cycle detection, symlink rejection and repo-root/.git containment); explicit <Import> edges propagate
// the importing project directory for <ProjectReference> and <NuspecFile> resolution (implicit
// Directory.Build.props / Directory.Build.targets inheritance is not synthesized), while each followed
// <ProjectReference> target resolves its own references relative to its own directory. packages.lock.json / packages.*.lock.json,
// global.json ("msbuild-sdks") and dotnet-tools.json ("tools") are parsed with System.Text.Json. Tracked or
// on-disk symlinks, escaping/git-dir references, wildcard references, DTDs, malformed XML/JSON and limit
// violations fail closed (exit 2).
//
// Static evaluation boundary: ids built dynamically from MSBuild properties/items ("Fluent$(X)"), dynamic
// <Import> / <ProjectReference> / <NuspecFile> paths containing "$(...)" / "@(...)" / "%(...)", .nuspec
// "$token$" placeholders, custom <NuGetLockFilePath> locations, #:project and #:property directives in .cs
// file-based apps, literal <MSBuild Projects="..."> targets, and .sln / .slnx files are outside the static
// scan boundary and are not evaluated.
//   dotnet Scripts/BannedPackages.cs     exit 0 clean, 1 hit, 2 usage or unreadable/rejected file
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

const long MAX_FILE_BYTES = 10 * 1024 * 1024;
const long MAX_GIT_OUTPUT_BYTES = 64 * 1024 * 1024;
const long MAX_XML_CHARACTERS = 10_000_000;
const long MAX_ENTITY_CHARACTERS = 1_024;
const int MAX_XML_DEPTH = 128;
const int MAX_JSON_DEPTH = 64;
const int MAX_VISITS = 100_000;
const int MAX_FOLLOWED_CHECKS = 500_000;
const int MAX_REFERENCE_PATH_LENGTH = 4_096;
const string XMLNS_NAMESPACE = "http://www.w3.org/2000/xmlns/";

// A package id that equals or starts with one of these is banned (so FluentAssertions.Json is too).
// FluentAssertions: commercial or community licence. JsonSchema.Net, JsonPointer.Net, Json.More.Net: owner
// decision of 2026-12-06 (spec issue OpenTransport-archive#87), no repository uses them. Extend here.
string[] bannedPackages = ["FluentAssertions", "JsonSchema.Net", "JsonPointer.Net", "Json.More.Net"];

string[] projectExtensions =
[
    ".csproj",
    ".fsproj",
    ".vbproj",
    ".proj",
    ".props",
    ".targets",
    ".projitems",
    ".shproj",
    ".msbuildproj",
    ".user",
    ".vcxitems",
    ".vcxproj",
    ".pubxml",
    ".sqlproj",
];

// MSBuild package items. Element and attribute names are matched case-insensitively.
string[] packageItems =
[
    "PackageReference",
    "PackageVersion",
    "GlobalPackageReference",
    "PackageDownload",
    "DotNetCliToolReference",
];

// Attributes that carry package ids on MSBuild items, the value possibly a ';' list.
string[] idAttributes = ["Include", "Update"];

// MSBuild elements that can carry an Sdk="..." attribute.
string[] sdkElements = ["Project", "Import"];

// Element and attribute names for NuGet .nuspec (<dependency id="..." />) and packages.config (<package id="..." />).
string[] nuspecItems = ["dependency"];
string[] packagesConfigItems = ["package"];
string[] packageIdAttributes = ["id"];

var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

var gitPath = ResolveGitPath();
if (gitPath is null)
{
    Console.Error.WriteLine("git could not be found on PATH.");
    return 2;
}

string repoRoot;
List<(string RelativePath, bool IsGitSymlink)> trackedEntries;
try
{
    var (topCode, topOut) = RunGit(gitPath, "rev-parse --show-toplevel", workingDirectory: null);
    if (topCode != 0 || string.IsNullOrWhiteSpace(topOut) || topOut.Contains('\0', StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"git rev-parse failed with exit code {topCode}; run this inside a git repository.");
        return 2;
    }

    var trimmedTop =
        OperatingSystem.IsWindows() && topOut.EndsWith("\r\n", StringComparison.Ordinal) ? topOut[..^2]
        : topOut.EndsWith('\n') ? topOut[..^1]
        : topOut;
    repoRoot = Path.GetFullPath(trimmedTop);

    var (listCode, listOut) = RunGit(gitPath, "ls-files -s -z", workingDirectory: repoRoot);
    if (listCode != 0)
    {
        Console.Error.WriteLine($"git ls-files failed with exit code {listCode}; run this inside a git repository.");
        return 2;
    }

    var trackedMap = new Dictionary<string, bool>(pathComparer);
    trackedEntries = [];
    foreach (var entry in listOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
    {
        var tabIndex = entry.IndexOf('\t');
        var spaceIndex = entry.IndexOf(' ');
        if (tabIndex <= 0 || spaceIndex <= 0 || spaceIndex >= tabIndex || tabIndex == entry.Length - 1)
        {
            Console.Error.WriteLine("git ls-files produced an unexpected index entry.");
            return 2;
        }

        var mode = entry[..spaceIndex];
        var relativePath = entry[(tabIndex + 1)..];
        var isSymlink = string.Equals(mode, "120000", StringComparison.Ordinal);
        if (trackedMap.TryGetValue(relativePath, out var existing))
        {
            trackedMap[relativePath] = existing || isSymlink;
        }
        else
        {
            trackedMap[relativePath] = isSymlink;
        }
    }

    foreach (var (relativePath, isSymlink) in trackedMap)
    {
        trackedEntries.Add((relativePath, isSymlink));
    }
}
catch (Win32Exception exception)
{
    Console.Error.WriteLine($"git could not be started ({exception.GetType().Name}).");
    return 2;
}
catch (DecoderFallbackException)
{
    Console.Error.WriteLine("git output contained invalid UTF-8 bytes.");
    return 2;
}
catch (LimitExceededException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}
catch (IOException exception)
{
    Console.Error.WriteLine($"git output could not be read ({exception.GetType().Name}).");
    return 2;
}

var repoRootWithSep = repoRoot.EndsWith(Path.DirectorySeparatorChar)
    ? repoRoot
    : repoRoot + Path.DirectorySeparatorChar;

var symlinkPathComparer =
    OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
var trackedSymlinkFullPaths = new HashSet<string>(symlinkPathComparer);
var queue = new Queue<(string FullPath, string DisplayPath, string ProjectDir, ScanKind Kind, bool IsGitSymlink)>();
var visited = new HashSet<string>(pathComparer);
var scanCache = new Dictionary<string, CachedScan?>(pathComparer);
var hits = 0;
var unreadable = 0;
var followedChecks = 0;
var limitHit = false;

foreach (var (relativePath, isGitSymlink) in trackedEntries)
{
    if (!isGitSymlink)
    {
        continue;
    }

    if (HasUnsafeTrackedPath(relativePath))
    {
        continue;
    }

    var fullPath = Path.GetFullPath(Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
    trackedSymlinkFullPaths.Add(fullPath);
}

foreach (var (relativePath, isGitSymlink) in trackedEntries)
{
    if (HasUnsafeTrackedPath(relativePath))
    {
        Console.WriteLine($"{relativePath}: path escapes repository root or targets .git");
        unreadable++;
        continue;
    }

    var kind = ClassifyPath(relativePath);
    if (kind == ScanKind.None)
    {
        continue;
    }

    var fullPath = Path.GetFullPath(Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
    var projectDir = Path.GetDirectoryName(fullPath) ?? repoRoot;
    if (!TryEnqueue(fullPath, relativePath, projectDir, kind, isGitSymlink))
    {
        limitHit = true;
        break;
    }
}

while (!limitHit && queue.Count > 0)
{
    var (fullPath, displayPath, projectDir, kind, isGitSymlink) = queue.Dequeue();
    var hitKey = $"{(int)kind}\0{fullPath}";
    if (scanCache.TryGetValue(hitKey, out var cached))
    {
        if (cached is null)
        {
            continue;
        }

        foreach (var (impFull, impDisplay) in cached.ProjectImports)
        {
            if (!TryConsumeFollowedCheck() || !TryEnqueue(impFull, impDisplay, projectDir, ScanKind.Project, false))
            {
                limitHit = true;
                break;
            }
        }

        if (limitHit)
        {
            break;
        }

        foreach (var (refLine, rawPath) in cached.ProjectRefs)
        {
            if (
                !TryEvaluateFollowedReference(
                    fullPath,
                    displayPath,
                    projectDir,
                    refLine,
                    rawPath,
                    ReferenceKind.ProjectReference,
                    out var resolvedProjectRef,
                    out _
                )
            )
            {
                limitHit = true;
                break;
            }

            if (resolvedProjectRef is { } target)
            {
                var refProjectDir = Path.GetDirectoryName(target.FullPath) ?? repoRoot;
                if (!TryEnqueue(target.FullPath, target.DisplayPath, refProjectDir, ScanKind.Project, false))
                {
                    limitHit = true;
                    break;
                }
            }
        }

        if (limitHit)
        {
            break;
        }

        foreach (var (refLine, rawPath) in cached.NuspecRefs)
        {
            if (
                !TryEvaluateFollowedReference(
                    fullPath,
                    displayPath,
                    projectDir,
                    refLine,
                    rawPath,
                    ReferenceKind.NuspecFile,
                    out var resolvedNuspec,
                    out _
                )
            )
            {
                limitHit = true;
                break;
            }

            if (resolvedNuspec is { } target)
            {
                var nuspecDir = Path.GetDirectoryName(target.FullPath) ?? repoRoot;
                if (!TryEnqueue(target.FullPath, target.DisplayPath, nuspecDir, ScanKind.Nuspec, false))
                {
                    limitHit = true;
                    break;
                }
            }
        }

        continue;
    }

    scanCache[hitKey] = null;

    if (!IsUnderRepoRoot(fullPath) || IsInsideGitDir(fullPath))
    {
        Console.WriteLine($"{displayPath}: path escapes repository root or targets .git");
        unreadable++;
        continue;
    }

    if (isGitSymlink || trackedSymlinkFullPaths.Contains(fullPath))
    {
        Console.WriteLine($"{displayPath}: tracked symlink is not allowed");
        unreadable++;
        continue;
    }

    IReadOnlyList<(int Line, string Id)> found;
    var followedReferences = new List<(int Line, string RawPath, ReferenceKind Kind)>();
    try
    {
        var relativeToRoot = Path.GetRelativePath(repoRoot, fullPath);
        var segments = relativeToRoot.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries
        );
        var walkResult = WalkFollowedSegments(repoRoot, segments, out _);
        if (walkResult == PathWalkResult.Symlink)
        {
            Console.WriteLine($"{displayPath}: symlink is not allowed");
            unreadable++;
            continue;
        }

        if (walkResult == PathWalkResult.EscapeOrGit)
        {
            Console.WriteLine($"{displayPath}: path escapes repository root or targets .git");
            unreadable++;
            continue;
        }

        if (walkResult == PathWalkResult.LimitExceeded)
        {
            limitHit = true;
            break;
        }

        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            continue;
        }

        if (info.Length > MAX_FILE_BYTES)
        {
            Console.WriteLine($"{displayPath}: file exceeds {MAX_FILE_BYTES} byte limit");
            unreadable++;
            continue;
        }

        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        found = kind switch
        {
            ScanKind.Project or ScanKind.Nuspec or ScanKind.PackagesConfig => ScanXml(stream, kind, followedReferences),
            ScanKind.PackagesLock or ScanKind.GlobalJson or ScanKind.DotnetTools => ScanJson(
                ReadBoundedBytes(stream, MAX_FILE_BYTES),
                kind
            ),
            ScanKind.FileApp => ScanFileApp(stream),
            _ => [],
        };
    }
    catch (XmlException exception)
    {
        Console.WriteLine(
            $"{displayPath}: could not be read as XML (line {exception.LineNumber}, position {exception.LinePosition})"
        );
        unreadable++;
        continue;
    }
    catch (JsonException exception)
    {
        var location = exception.LineNumber is long line ? $" (line {line + 1})" : string.Empty;
        Console.WriteLine($"{displayPath}: could not be read as JSON{location}");
        unreadable++;
        continue;
    }
    catch (LimitExceededException exception)
    {
        Console.WriteLine($"{displayPath}: {exception.Message}");
        unreadable++;
        continue;
    }
    catch (IOException exception)
    {
        Console.WriteLine($"{displayPath}: could not be read ({exception.GetType().Name})");
        unreadable++;
        continue;
    }
    catch (UnauthorizedAccessException exception)
    {
        Console.WriteLine($"{displayPath}: could not be read ({exception.GetType().Name})");
        unreadable++;
        continue;
    }

    foreach (var (line, id) in found.Where(entry => IsBanned(entry.Id)))
    {
        Console.WriteLine($"{displayPath}:{line}: banned package {id}");
        hits++;
    }

    var entryCache = new CachedScan();
    scanCache[hitKey] = entryCache;
    var seenProjectImports = new HashSet<string>(pathComparer);
    var seenProjectRefs = new HashSet<string>(StringComparer.Ordinal);
    var seenNuspecRefs = new HashSet<string>(StringComparer.Ordinal);

    foreach (var (refLine, rawPath, refKind) in followedReferences)
    {
        switch (refKind)
        {
            case ReferenceKind.ProjectImport:
            case ReferenceKind.SdkImport:
                if (
                    !TryEvaluateFollowedReference(
                        fullPath,
                        displayPath,
                        projectDir,
                        refLine,
                        rawPath,
                        refKind,
                        out var resolvedProject,
                        out _
                    )
                )
                {
                    limitHit = true;
                    break;
                }

                if (resolvedProject is { } importTarget)
                {
                    if (seenProjectImports.Add(importTarget.FullPath))
                    {
                        entryCache.ProjectImports.Add(importTarget);
                    }

                    if (
                        !TryEnqueue(
                            importTarget.FullPath,
                            importTarget.DisplayPath,
                            projectDir,
                            ScanKind.Project,
                            false
                        )
                    )
                    {
                        limitHit = true;
                        break;
                    }
                }

                break;

            case ReferenceKind.ProjectReference:
                if (
                    !TryEvaluateFollowedReference(
                        fullPath,
                        displayPath,
                        projectDir,
                        refLine,
                        rawPath,
                        ReferenceKind.ProjectReference,
                        out var resolvedProjectRef,
                        out var retainProjectRef
                    )
                )
                {
                    limitHit = true;
                    break;
                }

                if (retainProjectRef && seenProjectRefs.Add(rawPath))
                {
                    entryCache.ProjectRefs.Add((refLine, rawPath));
                }

                if (resolvedProjectRef is { } projectRefTarget)
                {
                    var refProjectDir = Path.GetDirectoryName(projectRefTarget.FullPath) ?? repoRoot;
                    if (
                        !TryEnqueue(
                            projectRefTarget.FullPath,
                            projectRefTarget.DisplayPath,
                            refProjectDir,
                            ScanKind.Project,
                            false
                        )
                    )
                    {
                        limitHit = true;
                        break;
                    }
                }

                break;

            case ReferenceKind.NuspecFile:
                if (
                    !TryEvaluateFollowedReference(
                        fullPath,
                        displayPath,
                        projectDir,
                        refLine,
                        rawPath,
                        ReferenceKind.NuspecFile,
                        out var resolvedNuspec,
                        out var retainNuspec
                    )
                )
                {
                    limitHit = true;
                    break;
                }

                if (retainNuspec && seenNuspecRefs.Add(rawPath))
                {
                    entryCache.NuspecRefs.Add((refLine, rawPath));
                }

                if (resolvedNuspec is { } nuspecTarget)
                {
                    var nuspecDir = Path.GetDirectoryName(nuspecTarget.FullPath) ?? repoRoot;
                    if (!TryEnqueue(nuspecTarget.FullPath, nuspecTarget.DisplayPath, nuspecDir, ScanKind.Nuspec, false))
                    {
                        limitHit = true;
                        break;
                    }
                }

                break;
        }

        if (limitHit)
        {
            break;
        }
    }
}

if (unreadable > 0)
{
    var summary =
        hits > 0
            ? $"banned-packages: {hits} hit(s), {unreadable} file(s) not read"
            : $"banned-packages: {unreadable} file(s) not read";
    Console.WriteLine(summary);
    return 2;
}

Console.WriteLine(hits == 0 ? "banned-packages: ok" : $"banned-packages: {hits} hit(s)");
return hits == 0 ? 0 : 1;

string? ResolveGitPath()
{
    var pathEnv = Environment.GetEnvironmentVariable("PATH");
    if (string.IsNullOrEmpty(pathEnv))
    {
        return null;
    }

    var gitName = OperatingSystem.IsWindows() ? "git.exe" : "git";
    foreach (var rawEntry in pathEnv.Split(Path.PathSeparator))
    {
        var entry = rawEntry;
        if (OperatingSystem.IsWindows() && entry.Length >= 2 && entry[0] == '"' && entry[^1] == '"')
        {
            entry = entry[1..^1];
        }

        if (
            string.IsNullOrEmpty(entry)
            || entry.Contains('\0', StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(entry)
        )
        {
            continue;
        }

        try
        {
            var candidate = Path.Combine(entry, gitName);
            if (!File.Exists(candidate))
            {
                continue;
            }

            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(candidate);
                if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
                {
                    continue;
                }
            }

            return candidate;
        }
        catch (ArgumentException)
        {
            continue;
        }
        catch (IOException)
        {
            continue;
        }
        catch (UnauthorizedAccessException)
        {
            continue;
        }
        catch (NotSupportedException)
        {
            continue;
        }
    }

    return null;
}

(int ExitCode, string Output) RunGit(string gitExecutable, string arguments, string? workingDirectory)
{
    var startInfo = new ProcessStartInfo(gitExecutable, arguments) { RedirectStandardOutput = true };
    if (!string.IsNullOrEmpty(workingDirectory))
    {
        startInfo.WorkingDirectory = workingDirectory;
    }

    using var process = Process.Start(startInfo)!;
    byte[] rawBytes;
    try
    {
        rawBytes = ReadBoundedBytes(process.StandardOutput.BaseStream, MAX_GIT_OUTPUT_BYTES, "git output");
    }
    catch
    {
        process.StandardOutput.Close();
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException) when (process.HasExited) { }
        catch (Win32Exception) when (process.HasExited) { }
        catch (InvalidOperationException exception)
        {
            Console.Error.WriteLine($"git cleanup kill failed ({exception.GetType().Name}).");
        }
        catch (Win32Exception exception)
        {
            Console.Error.WriteLine($"git cleanup kill failed ({exception.GetType().Name}).");
        }
        catch (AggregateException exception)
        {
            Console.Error.WriteLine($"git cleanup kill failed ({exception.GetType().Name}).");
        }

        if (!process.WaitForExit(TimeSpan.FromSeconds(5)))
        {
            Console.Error.WriteLine("git process did not exit within 5 seconds after termination.");
        }

        throw;
    }

    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        return (process.ExitCode, string.Empty);
    }

    var output = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(
        rawBytes
    );
    return (process.ExitCode, output);
}

ScanKind ClassifyPath(string path)
{
    var normalized = path.Replace('\\', '/');
    var fileName = Path.GetFileName(normalized).TrimEnd(' ', '.');
    var extension = Path.GetExtension(fileName);
    if (projectExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
    {
        return ScanKind.Project;
    }

    if (string.Equals(extension, ".nuspec", StringComparison.OrdinalIgnoreCase))
    {
        return ScanKind.Nuspec;
    }

    if (IsPackagesConfig(fileName))
    {
        return ScanKind.PackagesConfig;
    }

    if (IsPackagesLock(fileName))
    {
        return ScanKind.PackagesLock;
    }

    if (string.Equals(fileName, "global.json", StringComparison.OrdinalIgnoreCase))
    {
        return ScanKind.GlobalJson;
    }

    if (string.Equals(fileName, "dotnet-tools.json", StringComparison.OrdinalIgnoreCase))
    {
        return ScanKind.DotnetTools;
    }

    if (string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase))
    {
        return ScanKind.FileApp;
    }

    return ScanKind.None;
}

bool IsPackagesConfig(string fileName) =>
    string.Equals(fileName, "packages.config", StringComparison.OrdinalIgnoreCase)
    || (
        fileName.StartsWith("packages.", StringComparison.OrdinalIgnoreCase)
        && fileName.EndsWith(".config", StringComparison.OrdinalIgnoreCase)
        && fileName.Length > "packages..config".Length
    );

bool IsPackagesLock(string fileName) =>
    string.Equals(fileName, "packages.lock.json", StringComparison.OrdinalIgnoreCase)
    || (
        fileName.StartsWith("packages.", StringComparison.OrdinalIgnoreCase)
        && fileName.EndsWith(".lock.json", StringComparison.OrdinalIgnoreCase)
        && fileName.Length > "packages..lock.json".Length
    );

bool IsUnderRepoRoot(string fullPath) => fullPath.StartsWith(repoRootWithSep, pathComparison);

bool IsInsideGitDir(string fullPath)
{
    var relative = Path.GetRelativePath(repoRoot, fullPath);
    var segments = relative.Split(
        [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
        StringSplitOptions.RemoveEmptyEntries
    );
    return segments.Any(IsGitSegment);
}

bool IsGitSegment(string segment)
{
    var trimmed = segment.TrimEnd(' ', '.');
    if (string.Equals(trimmed, ".git", StringComparison.OrdinalIgnoreCase) || IsHfsDotGit(trimmed))
    {
        return true;
    }

    // NTFS 8.3 short-name aliases for ".git": GIT~<digits> or GI<4 hex digits>~<digits>.
    if (trimmed.StartsWith("git~", StringComparison.OrdinalIgnoreCase))
    {
        return trimmed.Length > 4 && trimmed.AsSpan(4).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    if (
        trimmed.Length > 7
        && trimmed.StartsWith("gi", StringComparison.OrdinalIgnoreCase)
        && trimmed[6] == '~'
        && IsFourHexDigits(trimmed.AsSpan(2, 4))
    )
    {
        return trimmed.AsSpan(7).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    return false;
}

bool IsHfsDotGit(string segment)
{
    var span = segment.AsSpan();
    if (span.IndexOfAnyInRange('\u200C', '\uFEFF') < 0)
    {
        return false;
    }

    var target = ".git".AsSpan();
    var matched = 0;
    foreach (var c in span)
    {
        if (IsHfsIgnorable(c))
        {
            continue;
        }

        if (matched >= target.Length || char.ToLowerInvariant(c) != target[matched])
        {
            return false;
        }

        matched++;
    }

    return matched == target.Length;
}

bool IsHfsIgnorable(char c) =>
    c is (>= '\u200C' and <= '\u200F') or (>= '\u202A' and <= '\u202E') or (>= '\u206A' and <= '\u206F') or '\uFEFF';

bool IsFourHexDigits(ReadOnlySpan<char> span) =>
    span.Length == 4
    && TryParseHexDigit(span[0], out _)
    && TryParseHexDigit(span[1], out _)
    && TryParseHexDigit(span[2], out _)
    && TryParseHexDigit(span[3], out _);

bool TryEnqueue(string fullPath, string displayPath, string projectDir, ScanKind kind, bool isGitSymlink)
{
    var visitKey = $"{(int)kind}\0{projectDir}\0{fullPath}";
    if (!visited.Add(visitKey))
    {
        return true;
    }

    if (visited.Count > MAX_VISITS)
    {
        Console.WriteLine($"banned-packages: exceeded visit limit of {MAX_VISITS}");
        unreadable++;
        return false;
    }

    queue.Enqueue((fullPath, displayPath, projectDir, kind, isGitSymlink));
    return true;
}

bool TryConsumeFollowedCheck()
{
    followedChecks++;
    if (followedChecks > MAX_FOLLOWED_CHECKS)
    {
        Console.WriteLine($"banned-packages: exceeded followed-reference check limit of {MAX_FOLLOWED_CHECKS}");
        unreadable++;
        return false;
    }

    return true;
}

bool IsSymlinkEntry(string fullPath, bool isFile)
{
    if (
        trackedSymlinkFullPaths.Contains(fullPath)
        || (OperatingSystem.IsWindows() && trackedSymlinkFullPaths.Contains(Path.GetFullPath(fullPath)))
    )
    {
        return true;
    }

    var entry = isFile ? (FileSystemInfo)new FileInfo(fullPath) : new DirectoryInfo(fullPath);
    var attrs = entry.Attributes;
    if (attrs != (FileAttributes)(-1) && (attrs & FileAttributes.ReparsePoint) != 0)
    {
        return true;
    }

    return entry.LinkTarget is not null;
}

bool HasUnsafeTrackedPath(string relativePath)
{
    var normalized = relativePath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
    if (HasRootOrColon(normalized))
    {
        return true;
    }

    var segments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
    return segments.Any(segment =>
        HasRootOrColon(segment) || string.Equals(segment, "..", StringComparison.Ordinal) || IsGitSegment(segment)
    );
}

bool HasRootOrColon(string path) => Path.IsPathRooted(path) || path.Contains(':', StringComparison.Ordinal);

bool IsBlankFollowedPath(string value) =>
    value.Length == 0 || (OperatingSystem.IsWindows() && value.All(static c => c is ' ' or '\t' or '\r' or '\n'));

bool HasDynamicMsBuildExpression(string value) =>
    value.Contains("$(", StringComparison.Ordinal)
    || value.Contains("@(", StringComparison.Ordinal)
    || value.Contains("%(", StringComparison.Ordinal);

bool TryEvaluateFollowedReference(
    string sourceFullPath,
    string sourceDisplayPath,
    string projectDir,
    int line,
    string rawPath,
    ReferenceKind referenceKind,
    out (string FullPath, string DisplayPath)? resolved,
    out bool retainable
)
{
    resolved = null;
    retainable = false;
    if (!TryConsumeFollowedCheck())
    {
        return false;
    }

    try
    {
        resolved = ResolveFollowedReference(
            sourceFullPath,
            sourceDisplayPath,
            projectDir,
            line,
            rawPath,
            referenceKind,
            out retainable,
            out var limitExceeded
        );
        if (limitExceeded)
        {
            return false;
        }
    }
    catch (ArgumentException exception)
    {
        Console.WriteLine(
            $"{sourceDisplayPath}:{line}: referenced path could not be read ({exception.GetType().Name})"
        );
        unreadable++;
    }
    catch (NotSupportedException exception)
    {
        Console.WriteLine(
            $"{sourceDisplayPath}:{line}: referenced path could not be read ({exception.GetType().Name})"
        );
        unreadable++;
    }
    catch (IOException exception)
    {
        Console.WriteLine(
            $"{sourceDisplayPath}:{line}: referenced path could not be read ({exception.GetType().Name})"
        );
        unreadable++;
    }
    catch (UnauthorizedAccessException exception)
    {
        Console.WriteLine(
            $"{sourceDisplayPath}:{line}: referenced path could not be read ({exception.GetType().Name})"
        );
        unreadable++;
    }

    return true;
}

PathWalkResult WalkFollowedSegments(string baseDir, string[] walkSegments, out string resolvedPath)
{
    resolvedPath = string.Empty;
    var pathStack = new List<string> { repoRoot };
    if (!string.Equals(baseDir, repoRoot, pathComparison))
    {
        if (!IsUnderRepoRoot(baseDir) || IsInsideGitDir(baseDir))
        {
            return PathWalkResult.EscapeOrGit;
        }

        var baseRel = Path.GetRelativePath(repoRoot, baseDir);
        foreach (
            var seg in baseRel.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries
            )
        )
        {
            if (!TryConsumeFollowedCheck())
            {
                return PathWalkResult.LimitExceeded;
            }

            if (HasRootOrColon(seg))
            {
                return PathWalkResult.EscapeOrGit;
            }

            var current = Path.Combine(pathStack[^1], seg);
            if (IsSymlinkEntry(current, isFile: false))
            {
                return PathWalkResult.Symlink;
            }

            pathStack.Add(current);
        }
    }

    for (var i = 0; i < walkSegments.Length; i++)
    {
        if (!TryConsumeFollowedCheck())
        {
            return PathWalkResult.LimitExceeded;
        }

        var segment = walkSegments[i];
        if (string.Equals(segment, ".", StringComparison.Ordinal))
        {
            continue;
        }

        if (string.Equals(segment, "..", StringComparison.Ordinal))
        {
            if (pathStack.Count == 1)
            {
                return PathWalkResult.EscapeOrGit;
            }

            pathStack.RemoveAt(pathStack.Count - 1);
            continue;
        }

        if (IsGitSegment(segment))
        {
            return PathWalkResult.EscapeOrGit;
        }

        if (HasRootOrColon(segment))
        {
            return PathWalkResult.EscapeOrGit;
        }

        var current = Path.Combine(pathStack[^1], segment);
        var isFile = i == walkSegments.Length - 1;
        if (IsSymlinkEntry(current, isFile))
        {
            return PathWalkResult.Symlink;
        }

        pathStack.Add(current);
    }

    resolvedPath = pathStack[^1];
    return PathWalkResult.Ok;
}

(string FullPath, string DisplayPath)? ResolveFollowedReference(
    string sourceFullPath,
    string sourceDisplayPath,
    string projectDir,
    int line,
    string rawPath,
    ReferenceKind referenceKind,
    out bool retainable,
    out bool limitExceeded
)
{
    retainable = false;
    limitExceeded = false;
    if (IsBlankFollowedPath(rawPath) || HasDynamicMsBuildExpression(rawPath))
    {
        return null;
    }

    if (rawPath.Length > MAX_REFERENCE_PATH_LENGTH * 3)
    {
        Console.WriteLine(
            $"{sourceDisplayPath}:{line}: referenced path exceeds {MAX_REFERENCE_PATH_LENGTH} character limit"
        );
        unreadable++;
        return null;
    }

    var unescaped = UnescapeMsBuild(rawPath);
    if (unescaped.Length == 0)
    {
        return null;
    }

    if (unescaped.Length > MAX_REFERENCE_PATH_LENGTH)
    {
        Console.WriteLine(
            $"{sourceDisplayPath}:{line}: referenced path exceeds {MAX_REFERENCE_PATH_LENGTH} character limit"
        );
        unreadable++;
        return null;
    }

    if (unescaped.Contains('\0', StringComparison.Ordinal))
    {
        Console.WriteLine($"{sourceDisplayPath}:{line}: referenced path is invalid");
        unreadable++;
        return null;
    }

    if (unescaped.IndexOfAny(['*', '?']) >= 0)
    {
        Console.WriteLine($"{sourceDisplayPath}:{line}: wildcard referenced path is not allowed");
        unreadable++;
        return null;
    }

    var normalized = unescaped.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
    if (referenceKind == ReferenceKind.SdkImport)
    {
        var sdkSegments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (
            HasRootOrColon(normalized)
            || sdkSegments.Any(segment =>
                string.Equals(segment, "..", StringComparison.Ordinal) || HasRootOrColon(segment)
            )
        )
        {
            Console.WriteLine(
                $"{sourceDisplayPath}:{line}: SDK import project path must not be rooted or contain '..'"
            );
            unreadable++;
        }

        return null;
    }

    if (HasRootOrColon(normalized))
    {
        Console.WriteLine($"{sourceDisplayPath}:{line}: referenced path escapes repository root");
        unreadable++;
        return null;
    }

    retainable = true;

    var baseDir = referenceKind is ReferenceKind.NuspecFile or ReferenceKind.ProjectReference
        ? projectDir
        : (Path.GetDirectoryName(sourceFullPath) ?? repoRoot);
    var literalSegments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
    var literalWalk = WalkFollowedSegments(baseDir, literalSegments, out var targetFull);
    if (literalWalk == PathWalkResult.LimitExceeded)
    {
        limitExceeded = true;
        return null;
    }

    if (literalWalk == PathWalkResult.Symlink)
    {
        Console.WriteLine($"{sourceDisplayPath}:{line}: referenced path is a symlink");
        unreadable++;
        return null;
    }

    if (literalWalk != PathWalkResult.Ok)
    {
        Console.WriteLine($"{sourceDisplayPath}:{line}: referenced path escapes repository root or targets .git");
        unreadable++;
        return null;
    }

    var canonicalFull = OperatingSystem.IsWindows() ? Path.GetFullPath(targetFull) : targetFull;
    if (
        !IsUnderRepoRoot(canonicalFull)
        || string.Equals(canonicalFull, repoRootWithSep, pathComparison)
        || IsInsideGitDir(canonicalFull)
    )
    {
        Console.WriteLine($"{sourceDisplayPath}:{line}: referenced path escapes repository root or targets .git");
        unreadable++;
        return null;
    }

    if (!File.Exists(canonicalFull))
    {
        return null;
    }

    var targetDisplay = Path.GetRelativePath(repoRoot, canonicalFull).Replace('\\', '/');
    return (canonicalFull, targetDisplay);
}

byte[] ReadBoundedBytes(Stream stream, long maxBytes, string limitSubject = "file")
{
    using var memory = new MemoryStream();
    var buffer = new byte[16 * 1024];
    var total = 0L;
    while (true)
    {
        var read = stream.Read(buffer, 0, buffer.Length);
        if (read == 0)
        {
            return memory.ToArray();
        }

        total += read;
        if (total > maxBytes)
        {
            throw new LimitExceededException($"{limitSubject} exceeds {maxBytes} byte limit");
        }

        memory.Write(buffer, 0, read);
    }
}

IReadOnlyList<(int Line, string Id)> ScanXml(
    Stream stream,
    ScanKind kind,
    List<(int Line, string RawPath, ReferenceKind Kind)> followedReferences
)
{
    var results = new List<(int Line, string Id)>();
    var settings = new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MAX_XML_CHARACTERS,
        MaxCharactersFromEntities = MAX_ENTITY_CHARACTERS,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    using var bounded = new BoundedReadStream(stream, MAX_FILE_BYTES);
    using var reader = XmlReader.Create(bounded, settings);
    var lineInfo = (IXmlLineInfo)reader;
    var sawElement = false;
    var nuspecFileDepth = -1;
    var nuspecFileLine = 0;
    var nuspecFileNoWs = new StringBuilder();
    var nuspecFileWithWs = new StringBuilder();

    while (reader.Read())
    {
        if (reader.Depth > MAX_XML_DEPTH)
        {
            throw new LimitExceededException($"XML depth exceeds limit of {MAX_XML_DEPTH}");
        }

        switch (reader.NodeType)
        {
            case XmlNodeType.Element:
                sawElement = true;
                var elementName = reader.LocalName;
                var elementDepth = reader.Depth;
                var elementLine = lineInfo.LineNumber;
                if (nuspecFileDepth >= 0 && reader.Depth > nuspecFileDepth)
                {
                    throw new XmlException(
                        "<NuspecFile> must not contain child elements.",
                        innerException: null,
                        elementLine,
                        lineInfo.LinePosition
                    );
                }

                var isEmptyElement = reader.IsEmptyElement;
                var hasSdkAttr = false;
                var importProjectAttrs = new List<(int Line, string Value)>();

                if (reader.MoveToFirstAttribute())
                {
                    do
                    {
                        if (string.Equals(reader.NamespaceURI, XMLNS_NAMESPACE, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        var attrName = reader.LocalName;
                        var attrValue = reader.Value;
                        var attrLine = lineInfo.LineNumber;

                        if (kind == ScanKind.Project)
                        {
                            if (IsNamed(elementName, packageItems) && IsNamed(attrName, idAttributes))
                            {
                                foreach (var raw in SplitIds(attrValue))
                                {
                                    var decoded = UnescapeMsBuild(raw).Trim();
                                    if (!string.IsNullOrEmpty(decoded))
                                    {
                                        results.Add((attrLine, decoded));
                                    }
                                }
                            }
                            else if (
                                IsNamed(elementName, sdkElements)
                                && string.Equals(attrName, "Sdk", StringComparison.OrdinalIgnoreCase)
                                && (
                                    !string.Equals(elementName, "Import", StringComparison.OrdinalIgnoreCase)
                                    || string.IsNullOrEmpty(reader.NamespaceURI)
                                )
                            )
                            {
                                hasSdkAttr |=
                                    string.Equals(attrName, "Sdk", StringComparison.Ordinal)
                                    && !string.IsNullOrWhiteSpace(attrValue);
                                foreach (var raw in SplitIds(attrValue))
                                {
                                    var sdkId = StripSdkVersion(UnescapeMsBuild(raw));
                                    if (!string.IsNullOrEmpty(sdkId))
                                    {
                                        results.Add((attrLine, sdkId));
                                    }
                                }
                            }
                            else if (
                                string.Equals(elementName, "Sdk", StringComparison.OrdinalIgnoreCase)
                                && string.Equals(attrName, "Name", StringComparison.OrdinalIgnoreCase)
                            )
                            {
                                foreach (var raw in SplitIds(attrValue))
                                {
                                    var sdkId = StripSdkVersion(UnescapeMsBuild(raw));
                                    if (!string.IsNullOrEmpty(sdkId))
                                    {
                                        results.Add((attrLine, sdkId));
                                    }
                                }
                            }
                            else if (
                                string.Equals(elementName, "Import", StringComparison.OrdinalIgnoreCase)
                                && string.Equals(attrName, "Project", StringComparison.OrdinalIgnoreCase)
                                && string.IsNullOrEmpty(reader.NamespaceURI)
                            )
                            {
                                importProjectAttrs.Add((attrLine, attrValue));
                            }
                            else if (
                                string.Equals(elementName, "ProjectReference", StringComparison.OrdinalIgnoreCase)
                                && IsNamed(attrName, idAttributes)
                                && string.IsNullOrEmpty(reader.NamespaceURI)
                            )
                            {
                                foreach (var rawToken in attrValue.Split(';'))
                                {
                                    if (!IsBlankFollowedPath(rawToken))
                                    {
                                        followedReferences.Add((attrLine, rawToken, ReferenceKind.ProjectReference));
                                    }

                                    var trimmedToken = rawToken.Trim();
                                    if (
                                        !string.IsNullOrEmpty(trimmedToken)
                                        && !string.Equals(trimmedToken, rawToken, StringComparison.Ordinal)
                                    )
                                    {
                                        followedReferences.Add(
                                            (attrLine, trimmedToken, ReferenceKind.ProjectReference)
                                        );
                                    }
                                }
                            }
                        }
                        else if (kind == ScanKind.Nuspec)
                        {
                            if (IsNamed(elementName, nuspecItems) && IsNamed(attrName, packageIdAttributes))
                            {
                                foreach (var id in SplitIds(attrValue))
                                {
                                    results.Add((attrLine, id));
                                }
                            }
                        }
                        else if (kind == ScanKind.PackagesConfig)
                        {
                            if (IsNamed(elementName, packagesConfigItems) && IsNamed(attrName, packageIdAttributes))
                            {
                                foreach (var id in SplitIds(attrValue))
                                {
                                    results.Add((attrLine, id));
                                }
                            }
                        }
                    } while (reader.MoveToNextAttribute());

                    reader.MoveToElement();
                }

                var importRefKind = hasSdkAttr ? ReferenceKind.SdkImport : ReferenceKind.ProjectImport;
                foreach (var (impLine, impValue) in importProjectAttrs)
                {
                    foreach (var rawToken in impValue.Split(';'))
                    {
                        if (!IsBlankFollowedPath(rawToken))
                        {
                            followedReferences.Add((impLine, rawToken, importRefKind));
                        }

                        var trimmedToken = rawToken.Trim();
                        if (
                            !string.IsNullOrEmpty(trimmedToken)
                            && !string.Equals(trimmedToken, rawToken, StringComparison.Ordinal)
                        )
                        {
                            followedReferences.Add((impLine, trimmedToken, importRefKind));
                        }
                    }
                }

                if (
                    kind == ScanKind.Project
                    && !isEmptyElement
                    && string.Equals(elementName, "NuspecFile", StringComparison.OrdinalIgnoreCase)
                )
                {
                    nuspecFileDepth = elementDepth;
                    nuspecFileLine = elementLine;
                    nuspecFileNoWs.Clear();
                    nuspecFileWithWs.Clear();
                }

                break;

            case XmlNodeType.Text:
            case XmlNodeType.CDATA:
            case XmlNodeType.SignificantWhitespace:
                if (nuspecFileDepth >= 0 && reader.Depth == nuspecFileDepth + 1)
                {
                    nuspecFileNoWs.Append(reader.Value);
                    nuspecFileWithWs.Append(reader.Value);
                }

                break;

            case XmlNodeType.Whitespace:
                if (nuspecFileDepth >= 0 && reader.Depth == nuspecFileDepth + 1)
                {
                    nuspecFileWithWs.Append(reader.Value);
                }

                break;

            case XmlNodeType.EndElement:
                if (nuspecFileDepth >= 0 && reader.Depth == nuspecFileDepth)
                {
                    var rawWithWs = nuspecFileWithWs.ToString();
                    var rawNoWs = nuspecFileNoWs.ToString();
                    string[] candidates = [rawWithWs, rawWithWs.Trim(), rawNoWs, rawNoWs.Trim()];
                    var emitted = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var candidate in candidates)
                    {
                        if (!IsBlankFollowedPath(candidate) && emitted.Add(candidate))
                        {
                            followedReferences.Add((nuspecFileLine, candidate, ReferenceKind.NuspecFile));
                        }
                    }

                    nuspecFileDepth = -1;
                    nuspecFileNoWs.Clear();
                    nuspecFileWithWs.Clear();
                }

                break;
        }
    }

    if (!sawElement)
    {
        throw new XmlException("Empty XML document.", innerException: null, lineNumber: 1, linePosition: 1);
    }

    return results;
}

IReadOnlyList<(int Line, string Id)> ScanJson(byte[] bytes, ScanKind kind)
{
    var utf8 = bytes.AsMemory();
    if (utf8.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
    {
        utf8 = utf8[3..];
    }

    var docOptions = new JsonDocumentOptions
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = MAX_JSON_DEPTH,
    };
    using var document = JsonDocument.Parse(utf8, docOptions);

    var readerOptions = new JsonReaderOptions
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = MAX_JSON_DEPTH,
    };
    var propertyLines = ReadJsonPropertyLines(utf8.Span, readerOptions);
    var results = new List<(int Line, string Id)>();

    if (kind == ScanKind.PackagesLock)
    {
        CollectAllJsonPropertyNames(document.RootElement, propertyLines, results);
    }
    else if (kind == ScanKind.GlobalJson)
    {
        CollectScopedJsonPropertyNames(document.RootElement, "msbuild-sdks", propertyLines, results);
    }
    else if (kind == ScanKind.DotnetTools)
    {
        CollectScopedJsonPropertyNames(document.RootElement, "tools", propertyLines, results);
    }

    return results;
}

Queue<int> ReadJsonPropertyLines(ReadOnlySpan<byte> utf8, JsonReaderOptions options)
{
    var lines = new Queue<int>();
    var reader = new Utf8JsonReader(utf8, options);
    var lastOffset = 0;
    var line = 1;
    while (reader.Read())
    {
        if (reader.TokenType == JsonTokenType.PropertyName)
        {
            var offset = (int)reader.TokenStartIndex;
            line += utf8[lastOffset..offset].Count((byte)'\n');
            lastOffset = offset;
            lines.Enqueue(line);
        }
    }

    return lines;
}

void CollectAllJsonPropertyNames(JsonElement element, Queue<int> propertyLines, List<(int Line, string Id)> results)
{
    if (element.ValueKind == JsonValueKind.Object)
    {
        foreach (var property in element.EnumerateObject())
        {
            var line = propertyLines.Count > 0 ? propertyLines.Dequeue() : 1;
            results.Add((line, property.Name));
            CollectAllJsonPropertyNames(property.Value, propertyLines, results);
        }
    }
    else if (element.ValueKind == JsonValueKind.Array)
    {
        foreach (var item in element.EnumerateArray())
        {
            CollectAllJsonPropertyNames(item, propertyLines, results);
        }
    }
}

void CollectScopedJsonPropertyNames(
    JsonElement root,
    string sectionName,
    Queue<int> propertyLines,
    List<(int Line, string Id)> results
)
{
    if (root.ValueKind != JsonValueKind.Object)
    {
        return;
    }

    foreach (var property in root.EnumerateObject())
    {
        _ = propertyLines.Count > 0 ? propertyLines.Dequeue() : 1;
        if (
            string.Equals(property.Name, sectionName, StringComparison.OrdinalIgnoreCase)
            && property.Value.ValueKind == JsonValueKind.Object
        )
        {
            foreach (var entry in property.Value.EnumerateObject())
            {
                var line = propertyLines.Count > 0 ? propertyLines.Dequeue() : 1;
                results.Add((line, entry.Name));
                SkipJsonPropertyLines(entry.Value, propertyLines);
            }
        }
        else
        {
            SkipJsonPropertyLines(property.Value, propertyLines);
        }
    }
}

void SkipJsonPropertyLines(JsonElement element, Queue<int> propertyLines)
{
    if (element.ValueKind == JsonValueKind.Object)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (propertyLines.Count > 0)
            {
                _ = propertyLines.Dequeue();
            }

            SkipJsonPropertyLines(property.Value, propertyLines);
        }
    }
    else if (element.ValueKind == JsonValueKind.Array)
    {
        foreach (var item in element.EnumerateArray())
        {
            SkipJsonPropertyLines(item, propertyLines);
        }
    }
}

IReadOnlyList<(int Line, string Id)> ScanFileApp(Stream stream)
{
    using var bounded = new BoundedReadStream(stream, MAX_FILE_BYTES);
    using var reader = new StreamReader(bounded, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
    var text = reader
        .ReadToEnd()
        .Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace('\r', '\n')
        .Replace('\u0085', '\n')
        .Replace('\u2028', '\n')
        .Replace('\u2029', '\n');
    return [.. Ids(Patterns.Directive(), text)];
}

bool IsBanned(string id) => bannedPackages.Any(banned => id.StartsWith(banned, StringComparison.OrdinalIgnoreCase));

IEnumerable<(int Line, string Id)> Ids(Regex regex, string text)
{
    var lastOffset = 0;
    var line = 1;
    foreach (Match match in regex.Matches(text))
    {
        var value = match.Groups["value"];
        line += text.AsSpan(lastOffset, value.Index - lastOffset).Count('\n');
        lastOffset = value.Index;
        foreach (var id in SplitIds(value.Value))
        {
            var decoded = UnescapeMsBuild(id).Trim();
            if (!string.IsNullOrEmpty(decoded))
            {
                yield return (line, decoded);
            }
        }
    }
}

bool IsNamed(string name, string[] names) => names.Contains(name, StringComparer.OrdinalIgnoreCase);

IEnumerable<string> SplitIds(string value) =>
    value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

string StripSdkVersion(string value)
{
    var slash = value.IndexOf('/');
    return (slash >= 0 ? value[..slash] : value).Trim();
}

string UnescapeMsBuild(string value)
{
    if (!value.Contains('%', StringComparison.Ordinal))
    {
        return value;
    }

    var builder = new StringBuilder(value.Length);
    var index = 0;
    while (index < value.Length)
    {
        if (
            value[index] == '%'
            && index + 2 < value.Length
            && TryParseHexDigit(value[index + 1], out var hi)
            && TryParseHexDigit(value[index + 2], out var lo)
        )
        {
            builder.Append((char)((hi << 4) | lo));
            index += 3;
            continue;
        }

        builder.Append(value[index]);
        index++;
    }

    return builder.ToString();
}

bool TryParseHexDigit(char c, out int value)
{
    if (c is >= '0' and <= '9')
    {
        value = c - '0';
        return true;
    }

    if (c is >= 'a' and <= 'f')
    {
        value = c - 'a' + 10;
        return true;
    }

    if (c is >= 'A' and <= 'F')
    {
        value = c - 'A' + 10;
        return true;
    }

    value = 0;
    return false;
}

internal enum ScanKind
{
    None,
    Project,
    Nuspec,
    PackagesConfig,
    PackagesLock,
    GlobalJson,
    DotnetTools,
    FileApp,
}

internal enum ReferenceKind
{
    ProjectImport,
    SdkImport,
    ProjectReference,
    NuspecFile,
}

internal enum PathWalkResult
{
    Ok,
    EscapeOrGit,
    Symlink,
    LimitExceeded,
}

internal sealed class CachedScan
{
    public List<(string FullPath, string DisplayPath)> ProjectImports { get; } = [];
    public List<(int Line, string RawPath)> ProjectRefs { get; } = [];
    public List<(int Line, string RawPath)> NuspecRefs { get; } = [];
}

internal sealed class LimitExceededException(string message) : InvalidOperationException(message);

internal sealed class BoundedReadStream(Stream inner, long maxBytes) : Stream
{
    private readonly Stream _inner = inner;
    private readonly long _maxBytes = maxBytes;
    private long _totalRead;

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = _inner.Read(buffer, offset, count);
        _totalRead += read;
        if (_totalRead > _maxBytes)
        {
            throw new LimitExceededException($"file exceeds {_maxBytes} byte limit");
        }

        return read;
    }

    public override int Read(Span<byte> buffer)
    {
        var read = _inner.Read(buffer);
        _totalRead += read;
        if (_totalRead > _maxBytes)
        {
            throw new LimitExceededException($"file exceeds {_maxBytes} byte limit");
        }

        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal static partial class Patterns
{
    // #:package Id@version or #:sdk Id@version in a file-based app.
    [GeneratedRegex(
        """^[\p{Zs}\t\v\f\uFEFF\u001A]*#:[\p{Zs}\t\v\f\uFEFF\u001A]*(?:package|sdk)[\p{Zs}\t\v\f\uFEFF\u001A]+(?:"[\p{Zs}\t\v\f\uFEFF\u001A]*)?(?<value>[^@/\s"\uFEFF\u001A]+)""",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    public static partial Regex Directive();
}
