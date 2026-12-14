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
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

// A package id that equals or starts with one of these is banned (so FluentAssertions.Json is too).
// FluentAssertions: commercial or community licence. JsonSchema.Net, JsonPointer.Net, Json.More.Net: owner
// decision of 2026-12-06 (spec issue OpenTransport-archive#87), no repository uses them. Extend here.
string[] bannedPackages = ["FluentAssertions", "JsonSchema.Net", "JsonPointer.Net", "Json.More.Net"];

string[] projectExtensions = [".csproj", ".fsproj", ".vbproj", ".proj", ".props", ".targets"];

// A package item: <PackageReference>, <PackageVersion>, <GlobalPackageReference>, <PackageDownload>. MSBuild item
// types are case-insensitive, and the attribute names are read the same way here so that no letter case evades the gate.
string[] packageItems = ["PackageReference", "PackageVersion", "GlobalPackageReference", "PackageDownload"];

// The attributes that carry the id, the value possibly a ';' list.
string[] idAttributes = ["Include", "Update"];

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
var unreadable = 0;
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
    IReadOnlyList<(int Line, string Id)> found;
    try
    {
        found =
        [
            .. isProject ? ProjectIds(text)
            : isLock ? Ids(Patterns.LockKey(), text)
            : Ids(Patterns.Directive(), text),
        ];
    }
    catch (XmlException exception)
    {
        Console.WriteLine($"{name}: could not be read as XML: {exception.Message}");
        unreadable++;
        continue;
    }

    foreach (var (line, id) in found.Where(entry => IsBanned(entry.Id)))
    {
        Console.WriteLine($"{name}:{line}: banned package {id}");
        hits++;
    }
}

if (unreadable > 0)
{
    Console.WriteLine($"banned-packages: {unreadable} project file(s) not read");
    return 2;
}

Console.WriteLine(hits == 0 ? "banned-packages: ok" : $"banned-packages: {hits} hit(s)");
return hits == 0 ? 0 : 1;

bool IsBanned(string id) => bannedPackages.Any(banned => id.StartsWith(banned, StringComparison.OrdinalIgnoreCase));

int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

IEnumerable<(int Line, string Id)> Ids(Regex regex, string text)
{
    foreach (Match match in regex.Matches(text))
    {
        var value = match.Groups["value"];
        foreach (var id in SplitIds(value.Value))
        {
            yield return (LineOf(text, value.Index), id);
        }
    }
}

IEnumerable<(int Line, string Id)> ProjectIds(string text)
{
    // A DTD is never part of a project file, and XmlReader does not resolve one here.
    var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
    using var reader = XmlReader.Create(new StringReader(text), settings);
    var document = XDocument.Load(reader, LoadOptions.SetLineInfo);
    foreach (var item in document.Descendants().Where(e => IsNamed(e.Name.LocalName, packageItems)))
    {
        foreach (var attribute in item.Attributes().Where(a => IsNamed(a.Name.LocalName, idAttributes)))
        {
            foreach (var id in SplitIds(attribute.Value))
            {
                yield return (((IXmlLineInfo)attribute).LineNumber, id);
            }
        }
    }
}

bool IsNamed(string name, string[] names) => names.Contains(name, StringComparer.OrdinalIgnoreCase);

IEnumerable<string> SplitIds(string value) =>
    value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

internal static partial class Patterns
{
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
