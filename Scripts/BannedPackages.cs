#!/usr/bin/env dotnet
// Fails when a tracked project file, package lock or file-based app names a banned package: a
// commercial or community-licensed dependency that must never be referenced. No secret or private
// pattern is involved, so CI runs it on every change. Each file is read as a whole, so a reference
// split over several lines, an Include list ("a;b") and either quote style are all found.
//   dotnet Scripts/BannedPackages.cs     exit 0 clean, 1 hit, 2 usage (git could not list the files)
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

// A package id that equals or starts with one of these is banned (so FluentAssertions.Json is too).
// FluentAssertions: commercial or community licence. JsonSchema.Net, JsonPointer.Net, Json.More.Net: owner
// decision of 2026-12-06 (spec issue OpenTransport-archive#87), no repository uses them. Extend here.
string[] bannedPackages = ["FluentAssertions", "JsonSchema.Net", "JsonPointer.Net", "Json.More.Net"];

string[] projectExtensions = [".csproj", ".fsproj", ".vbproj", ".props", ".targets"];

string[] names;
try
{
    using var list = Process.Start(new ProcessStartInfo("git", "ls-files -z") { RedirectStandardOutput = true })!;
    names = list.StandardOutput.ReadToEnd().Split('\0', StringSplitOptions.RemoveEmptyEntries);
    list.WaitForExit();
    if (list.ExitCode != 0)
    {
        Console.Error.WriteLine(
            $"git ls-files failed with exit code {list.ExitCode}; run this inside a git repository."
        );
        return 2;
    }
}
catch (Win32Exception exception)
{
    Console.Error.WriteLine($"git could not be started: {exception.Message}");
    return 2;
}

var hits = 0;
foreach (var name in names)
{
    var extension = Path.GetExtension(name);
    var isProject = projectExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    var isLock = string.Equals(Path.GetFileName(name), "packages.lock.json", StringComparison.OrdinalIgnoreCase);
    var isApp = string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase);
    if ((!isProject && !isLock && !isApp) || !File.Exists(name))
    {
        continue;
    }

    var text = File.ReadAllText(name);
    var found =
        isProject ? ProjectIds(text)
        : isLock ? Ids(Patterns.LockKey(), text, 0)
        : Ids(Patterns.Directive(), text, 0);
    foreach (var (index, id) in found.Where(entry => IsBanned(entry.Id)))
    {
        Console.WriteLine($"{name}:{LineOf(text, index)}: banned package {id}");
        hits++;
    }
}

Console.WriteLine(hits == 0 ? "banned-packages: ok" : $"banned-packages: {hits} hit(s)");
return hits == 0 ? 0 : 1;

bool IsBanned(string id) => bannedPackages.Any(banned => id.StartsWith(banned, StringComparison.OrdinalIgnoreCase));

int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

IEnumerable<(int Index, string Id)> Ids(Regex regex, string text, int offset)
{
    foreach (Match match in regex.Matches(text))
    {
        var value = match.Groups["value"];
        foreach (
            var id in value.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        )
        {
            yield return (offset + value.Index, id);
        }
    }
}

IEnumerable<(int Index, string Id)> ProjectIds(string text)
{
    foreach (Match item in Patterns.PackageItem().Matches(text))
    {
        foreach (var found in Ids(Patterns.IdAttribute(), item.Value, item.Index))
        {
            yield return found;
        }
    }
}

internal static partial class Patterns
{
    // A package item: <PackageReference ...>, <PackageVersion ...>, <GlobalPackageReference ...>, <PackageDownload ...>.
    [GeneratedRegex("""<(?:PackageReference|PackageVersion|GlobalPackageReference|PackageDownload)\b[^>]*>""")]
    public static partial Regex PackageItem();

    // Its id attribute, either quote style, the value possibly a ';' list.
    [GeneratedRegex("""\b(?:Include|Update)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)')""")]
    public static partial Regex IdAttribute();

    // Any quoted key in a packages.lock.json: the id of a direct, transitive or dependency entry.
    [GeneratedRegex(
        """
            "(?<value>[^"\\]+)"\s*:
            """
    )]
    public static partial Regex LockKey();

    // #:package Id@version in a file-based app.
    [GeneratedRegex("""^[ \t]*#:package[ \t]+(?<value>[^@\s]+)""", RegexOptions.Multiline)]
    public static partial Regex Directive();
}
