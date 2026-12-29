#!/usr/bin/env bash
# Copyright (c) 2026 Objective Holdings Inc.
# SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
# Source-available, not open source. Use is subject to LICENSE.md in the repository root.
# Self-check of Scripts/BannedPackages.cs. It builds throwaway git repositories under a temporary folder, one per
# case, runs the gate in each and checks its exit code and its file:line output: every banned id is a hit (exit 1),
# a clean repository passes (exit 0) and a folder that is not a git repository is a usage error (exit 2).
# Usage: Scripts/banned-packages-selftest.sh     exit 0 when every case holds.
set -u
script="$(cd "$(dirname "$0")" && pwd)/BannedPackages.cs"
root=$(mktemp -d) || exit 2
trap 'rm -rf "$root"' EXIT
failures=0

# new_repo <name>: an empty git repository holding a copy of the gate. Project files of a case go in their own
# folders: `dotnet <file>.cs` refuses to run in a folder that holds two project files.
new_repo() {
  local dir="$root/$1"
  mkdir -p "$dir/Scripts"
  cp "$script" "$dir/Scripts/BannedPackages.cs"
  git -C "$dir" init -q
  echo "$dir"
}

# expect <name> <dir> <exit> <output-grep>
expect() {
  local name=$1 dir=$2 want=$3 match=$4
  local out got
  out=$(cd "$dir" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
  got=$?
  if [ "$got" != "$want" ] || ! grep -qF -- "$match" <<<"$out"; then
    echo "FAIL $name: exit $got (want $want), output: $out"
    failures=$((failures + 1))
  else
    echo "ok   $name"
  fi
}

d=$(new_repo fluentassertions)
printf '<Project>\n  <ItemGroup>\n    <PackageReference\n      Version="8.0.0"\n      Include="FluentAssertions" />\n  </ItemGroup>\n</Project>\n' > "$d/A.csproj"
expect "FluentAssertions, element over lines" "$d" 1 "A.csproj:5: banned package FluentAssertions"

d=$(new_repo jsonschema)
printf '<Project><ItemGroup><PackageReference Include="JsonSchema.Net" Version="9.0.0" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "JsonSchema.Net" "$d" 1 "A.csproj:1: banned package JsonSchema.Net"

d=$(new_repo jsonpointer)
printf '<Project><ItemGroup><PackageVersion Include="jsonpointer.net" Version="6.0.0" /></ItemGroup></Project>\n' > "$d/Directory.Packages.props"
expect "JsonPointer.Net, lower case, PackageVersion" "$d" 1 "Directory.Packages.props:1: banned package jsonpointer.net"

d=$(new_repo jsonmore)
printf '{\n  "dependencies": {\n    "net11.0": {\n      "Json.More.Net": { "type": "Transitive" }\n    }\n  }\n}\n' > "$d/packages.lock.json"
expect "Json.More.Net, a lock file key" "$d" 1 "packages.lock.json:4: banned package Json.More.Net"

d=$(new_repo prefix)
printf "<Project><ItemGroup><PackageReference Include='xunit;JsonSchema.Net.Generation' /></ItemGroup></Project>\n" > "$d/A.csproj"
expect "an id that starts with a banned id, in a ; list" "$d" 1 "banned package JsonSchema.Net.Generation"

d=$(new_repo directive)
printf '#:package JsonPointer.Net@6.0.0\nConsole.WriteLine(1);\n' > "$d/app.cs"
expect "a #:package directive" "$d" 1 "app.cs:1: banned package JsonPointer.Net"

d=$(new_repo gt-in-attribute)
printf '<Project>\n  <ItemGroup>\n    <PackageReference Condition="$(A) > 1" Include="FluentAssertions" Version="8.0.0" />\n  </ItemGroup>\n</Project>\n' > "$d/A.csproj"
expect "a > inside an attribute before Include" "$d" 1 "A.csproj:3: banned package FluentAssertions"

d=$(new_repo proj)
printf '<Project><ItemGroup><PackageReference Include="JsonSchema.Net" Version="9.0.0" /></ItemGroup></Project>\n' > "$d/Build.proj"
expect "a .proj file" "$d" 1 "Build.proj:1: banned package JsonSchema.Net"

d=$(new_repo packagedownload)
printf '<Project><ItemGroup><PackageDownload Include="Json.More.Net" Version="[3.0.0]" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "a PackageDownload item" "$d" 1 "A.csproj:1: banned package Json.More.Net"

d=$(new_repo lowercase)
printf '<Project><ItemGroup><packagereference include="FluentAssertions" version="8.0.0" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "lower-case element and attribute names" "$d" 1 "A.csproj:1: banned package FluentAssertions"

d=$(new_repo namespace)
printf '<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><ItemGroup><PackageReference Include="FluentAssertions" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "a project with the MSBuild xmlns" "$d" 1 "A.csproj:1: banned package FluentAssertions"

d=$(new_repo malformed)
printf '<Project><ItemGroup><PackageReference Include="FluentAssertions"></ItemGroup></Project>\n' > "$d/A.csproj"
expect "a project file that cannot be read as XML" "$d" 2 "A.csproj: could not be read as XML"

d=$(new_repo entity)
printf '<Project><ItemGroup><PackageReference Include="&#70;luentAssertions" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "an id written with a character reference" "$d" 1 "A.csproj:1: banned package FluentAssertions"

d=$(new_repo update)
printf '<Project><ItemGroup><GlobalPackageReference Update="JsonPointer.Net" /></ItemGroup></Project>\n' > "$d/Directory.Packages.props"
expect "an Update attribute on a GlobalPackageReference" "$d" 1 "Directory.Packages.props:1: banned package JsonPointer.Net"

d=$(new_repo comment)
printf '<Project>\n  <!-- <PackageReference Include="FluentAssertions" /> -->\n</Project>\n' > "$d/A.csproj"
expect "a reference inside an XML comment is no reference" "$d" 0 "banned-packages: ok"

d=$(new_repo nuspec)
printf '<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">\n  <metadata>\n    <id>Sample</id>\n    <dependencies>\n      <group targetFramework="net10.0">\n        <dependency id="FluentAssertions" version="8.0.0" />\n      </group>\n    </dependencies>\n  </metadata>\n</package>\n' > "$d/Package.nuspec"
expect "a .nuspec dependency with nuspec xmlns" "$d" 1 "Package.nuspec:6: banned package FluentAssertions"

d=$(new_repo nuspec-case)
printf '<package><metadata><dependencies><Dependency ID="JsonSchema.Net.Generation" Version="5.0.0" /></dependencies></metadata></package>\n' > "$d/Package.nuspec"
expect "a .nuspec dependency with mixed case and prefix match" "$d" 1 "Package.nuspec:1: banned package JsonSchema.Net.Generation"

d=$(new_repo nuspec-malformed)
printf '<package><metadata><dependencies><dependency id="FluentAssertions"></dependencies></metadata></package>\n' > "$d/Package.nuspec"
expect "a .nuspec file that cannot be read as XML" "$d" 2 "Package.nuspec: could not be read as XML"

d=$(new_repo packages-config)
printf '<?xml version="1.0" encoding="utf-8"?>\n<packages>\n  <package id="JsonPointer.Net" version="6.0.0" targetFramework="net48" />\n</packages>\n' > "$d/packages.config"
expect "a packages.config entry" "$d" 1 "packages.config:3: banned package JsonPointer.Net"

d=$(new_repo packages-config-case)
printf '<Packages><Package Id="json.more.net" Version="2.0.0" /></Packages>\n' > "$d/Packages.Config"
expect "a Packages.Config entry with mixed case" "$d" 1 "Packages.Config:1: banned package json.more.net"

d=$(new_repo packages-config-malformed)
printf '<packages><package id="FluentAssertions"></packages>\n' > "$d/packages.config"
expect "a packages.config file that cannot be read as XML" "$d" 2 "packages.config: could not be read as XML"

d=$(new_repo projitems)
printf '<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">\n  <ItemGroup>\n    <PackageReference\n      Include="FluentAssertions"\n      Version="8.0.0" />\n  </ItemGroup>\n</Project>\n' > "$d/Shared.projitems"
expect "a .projitems file with MSBuild xmlns" "$d" 1 "Shared.projitems:4: banned package FluentAssertions"

d=$(new_repo projitems-malformed)
printf '<Project><ItemGroup><PackageReference Include="FluentAssertions"></ItemGroup></Project>\n' > "$d/Shared.projitems"
expect "a .projitems file that cannot be read as XML" "$d" 2 "Shared.projitems: could not be read as XML"

d=$(new_repo xml-packaging-clean)
printf '<package><metadata><id>Sample</id><dependencies><!-- <dependency id="FluentAssertions" /> --><dependency id="TUnit" version="1.0.0" /></dependencies></metadata></package>\n' > "$d/Package.nuspec"
printf '<packages><!-- <package id="JsonSchema.Net" /> --><package id="TUnit" version="1.0.0" /></packages>\n' > "$d/packages.config"
printf '<Project><ItemGroup><!-- <PackageReference Include="JsonPointer.Net" /> --><PackageReference Include="TUnit" Version="1.0.0" /></ItemGroup></Project>\n' > "$d/Shared.projitems"
expect "clean .nuspec, packages.config and .projitems" "$d" 0 "banned-packages: ok"

d=$(new_repo dtd-nuspec)
printf '<!DOCTYPE package [<!ENTITY x "FluentAssertions">]><package><metadata><dependencies><dependency id="&x;" /></dependencies></metadata></package>\n' > "$d/Package.nuspec"
expect "DTD rejected in .nuspec" "$d" 2 "Package.nuspec: could not be read as XML"

d=$(new_repo dtd-csproj)
printf '<!DOCTYPE Project [<!ENTITY x "FluentAssertions">]><Project><ItemGroup><PackageReference Include="&x;" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "DTD rejected in .csproj" "$d" 2 "A.csproj: could not be read as XML"

d=$(new_repo packages-sample-config)
printf '<packages>\n  <package id="FluentAssertions" version="8.0.0" />\n</packages>\n' > "$d/packages.Sample.config"
expect "packages.Sample.config entry" "$d" 1 "packages.Sample.config:2: banned package FluentAssertions"

d=$(new_repo packages-sample-lock)
printf '{\n  "dependencies": {\n    "net11.0": {\n      "JsonSchema.Net": { "type": "Direct" }\n    }\n  }\n}\n' > "$d/packages.Sample.lock.json"
expect "packages.Sample.lock.json entry" "$d" 1 "packages.Sample.lock.json:4: banned package JsonSchema.Net"

d=$(new_repo nuspec-upper)
printf '<package><metadata><dependencies><dependency id="FluentAssertions" version="8.0.0" /></dependencies></metadata></package>\n' > "$d/Package.NUSPEC"
expect "uppercase .NUSPEC extension" "$d" 1 "Package.NUSPEC:1: banned package FluentAssertions"

d=$(new_repo projitems-upper)
printf '<Project><ItemGroup><PackageReference Include="JsonPointer.Net" Version="6.0.0" /></ItemGroup></Project>\n' > "$d/Shared.PROJITEMS"
expect "uppercase .PROJITEMS extension" "$d" 1 "Shared.PROJITEMS:1: banned package JsonPointer.Net"

d=$(new_repo nuspec-prefixed)
printf '<n:package xmlns:n="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><n:metadata><n:dependencies><n:dependency id="Json.More.Net" version="2.0.0" /></n:dependencies></n:metadata></n:package>\n' > "$d/Package.nuspec"
expect "prefixed <n:dependency> in .nuspec" "$d" 1 "Package.nuspec:1: banned package Json.More.Net"

d=$(new_repo packages-config-xmlns)
printf '<packages xmlns="urn:packages"><package id="FluentAssertions" version="8.0.0" /></packages>\n' > "$d/packages.config"
expect "packages.config with xmlns" "$d" 1 "packages.config:1: banned package FluentAssertions"

d=$(new_repo empty-xml)
: > "$d/Empty.csproj"
expect "empty XML file rejected" "$d" 2 "Empty.csproj: could not be read as XML"

d=$(new_repo escaping-symlink)
outside="$root/outside-secret-target.csproj"
printf '<Project><ItemGroup><PackageReference Include="TUnit" /></ItemGroup></Project>\n' > "$outside"
ln -s "$outside" "$d/Escape.csproj"
out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "Escape.csproj: tracked symlink is not allowed" <<<"$out" && ! grep -qF -- "outside-secret-target" <<<"$out"; then
  echo "ok   escaping symlink rejected without echoing target"
else
  echo "FAIL escaping symlink rejected without echoing target: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo dangling-symlink)
ln -s "$root/does-not-exist-target.csproj" "$d/Dangling.csproj"
out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "Dangling.csproj: tracked symlink is not allowed" <<<"$out" && ! grep -qF -- "does-not-exist-target" <<<"$out"; then
  echo "ok   dangling symlink rejected without echoing target"
else
  echo "FAIL dangling symlink rejected without echoing target: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo depth-limit)
if ! python3 -c 'print("<Project>" + "<a>"*135 + "</a>"*135 + "</Project>")' > "$d/Deep.csproj"; then
  echo "FAIL XML depth limit exceeded: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "XML depth limit exceeded" "$d" 2 "Deep.csproj: XML depth exceeds limit of 128"
fi

d=$(new_repo size-limit)
if ! python3 -c 'import sys; sys.stdout.write("<Project>" + (" " * 10485760) + "</Project>")' > "$d/Huge.csproj"; then
  echo "FAIL file size limit exceeded: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "file size limit exceeded" "$d" 2 "Huge.csproj: file exceeds"
fi

d=$(new_repo msbuild-hex-escape)
printf '<Project><ItemGroup><PackageReference Include="%%46luentAssertions" Version="8.0.0" /><PackageReference Include="%%(Identity)" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "MSBuild hex escape %46luentAssertions decoded" "$d" 1 "A.csproj:1: banned package FluentAssertions"

d=$(new_repo lock-unicode-escape)
printf '{\n  "dependencies": {\n    "net11.0": {\n      "\\u0046luentAssertions": { "type": "Direct" }\n    }\n  }\n}\n' > "$d/packages.lock.json"
expect "JSON unicode escape in packages.lock.json" "$d" 1 "packages.lock.json:4: banned package FluentAssertions"

d=$(new_repo lock-malformed)
printf '{ "dependencies": [ }\n' > "$d/packages.lock.json"
expect "malformed packages.lock.json rejected" "$d" 2 "packages.lock.json: could not be read as JSON"

d=$(new_repo import-literal)
mkdir -p "$d/sub"
printf '<Project><Import Project="sub\\extra.xml" /></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup>\n    <PackageReference Include="FluentAssertions" Version="8.0.0" />\n  </ItemGroup>\n</Project>\n' > "$d/sub/extra.xml"
expect "literal <Import> to unscanned extension followed" "$d" 1 "sub/extra.xml:3: banned package FluentAssertions"

d=$(new_repo import-escape)
printf '<Project><Import Project="../outside.xml" /></Project>\n' > "$d/A.csproj"
expect "<Import> escaping repo root rejected" "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-gitdir)
printf '<Project><Import Project=".git/config" /></Project>\n' > "$d/A.csproj"
expect "<Import> into .git rejected" "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-wildcard-unscanned)
printf '<Project><Import Project="extra/*.xml" /></Project>\n' > "$d/A.csproj"
expect "<Import> wildcard targeting unscanned extension rejected" "$d" 2 "A.csproj:1: wildcard referenced path is not allowed"

d=$(new_repo import-cycle)
printf '<Project><Import Project="b.xml" /></Project>\n' > "$d/a.csproj"
printf '<Project><Import Project="a.csproj" /></Project>\n' > "$d/b.xml"
expect "cyclic <Import> terminates cleanly" "$d" 0 "banned-packages: ok"

d=$(new_repo nuspecfile-literal)
mkdir -p "$d/pack"
printf '<Project><PropertyGroup><NuspecFile>pack\\custom.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
printf '<package><metadata><dependencies>\n  <dependency id="JsonSchema.Net" version="9.0.0" />\n</dependencies></metadata></package>\n' > "$d/pack/custom.xml"
expect "literal <NuspecFile> followed" "$d" 1 "pack/custom.xml:2: banned package JsonSchema.Net"

d=$(new_repo project-sdk)
printf '<Project Sdk="FluentAssertions.Sdk/1.0.0" />\n' > "$d/A.csproj"
expect "<Project Sdk>" "$d" 1 "A.csproj:1: banned package FluentAssertions.Sdk"

d=$(new_repo sdk-element)
printf '<Project>\n  <Sdk Name="JsonSchema.Net.Sdk" Version="1.0.0" />\n</Project>\n' > "$d/A.csproj"
expect "<Sdk Name>" "$d" 1 "A.csproj:2: banned package JsonSchema.Net.Sdk"

d=$(new_repo import-sdk)
printf '<Project>\n  <Import Project="Sdk.props" Sdk="JsonPointer.Net.Sdk/2.0.0" />\n</Project>\n' > "$d/A.csproj"
expect "<Import Sdk>" "$d" 1 "A.csproj:2: banned package JsonPointer.Net.Sdk"

d=$(new_repo dotnet-cli-tool-ref)
mkdir -p "$d/sub"
printf '<Project><ItemGroup><DotNetCliToolReference Include="Json.More.Net" Version="2.0.0" /></ItemGroup></Project>\n' > "$d/sub/A.csproj"
expect "<DotNetCliToolReference>" "$d" 1 "sub/A.csproj:1: banned package Json.More.Net"

d=$(new_repo directive-sdk)
printf '#:sdk FluentAssertions.Sdk@1.0.0\nConsole.WriteLine(1);\n' > "$d/app.cs"
expect "a #:sdk directive" "$d" 1 "app.cs:1: banned package FluentAssertions.Sdk"

d=$(new_repo global-json-sdk)
printf '{\n  "msbuild-sdks": {\n    "JsonSchema.Net.Sdk": "1.0.0"\n  }\n}\n' > "$d/global.json"
expect "global.json msbuild-sdks entry" "$d" 1 "global.json:3: banned package JsonSchema.Net.Sdk"

d=$(new_repo dotnet-tools-json)
mkdir -p "$d/.config"
printf '{\n  "version": 1,\n  "isRoot": true,\n  "tools": {\n    "fluentassertions.cli": { "version": "1.0.0", "commands": ["fa"] }\n  }\n}\n' > "$d/.config/dotnet-tools.json"
expect ".config/dotnet-tools.json tools entry" "$d" 1 ".config/dotnet-tools.json:5: banned package fluentassertions.cli"

d=$(new_repo extra-proj-ext)
printf '<Project><ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup></Project>\n' > "$d/Native.vcxproj"
expect "additional project extension .vcxproj" "$d" 1 "Native.vcxproj:1: banned package FluentAssertions"

d=$(new_repo both-hits-and-unreadable)
mkdir -p "$d/a" "$d/b"
printf '<Project><ItemGroup><PackageReference Include="FluentAssertions" /></ItemGroup></Project>\n' > "$d/a/Hit.props"
printf '<Project><Broken></Project>\n' > "$d/b/Bad.props"
expect "both hits and unreadable reported" "$d" 2 "1 hit(s), 1 file(s) not read"

d=$(new_repo replaced-by-symlink)
outside="$root/outside-replaced-target.csproj"
printf '<Project><ItemGroup><PackageReference Include="TUnit" /></ItemGroup></Project>\n' > "$outside"
printf '<Project><ItemGroup><PackageReference Include="TUnit" /></ItemGroup></Project>\n' > "$d/Tracked.csproj"
(cd "$d" && git add -A)
rm "$d/Tracked.csproj"
ln -s "$outside" "$d/Tracked.csproj"
out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "Tracked.csproj: symlink is not allowed" <<<"$out" && ! grep -qF -- "outside-replaced-target" <<<"$out"; then
  echo "ok   on-disk symlink replacing tracked regular file rejected"
else
  echo "FAIL on-disk symlink replacing tracked regular file rejected: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo symlink-dir-component)
mkdir -p "$root/outside-dir"
printf '<Project><ItemGroup><PackageReference Include="TUnit" /></ItemGroup></Project>\n' > "$root/outside-dir/A.csproj"
ln -s "$root/outside-dir" "$d/dirlink"
printf '<Project><Import Project="dirlink/A.csproj" /></Project>\n' > "$d/Root.csproj"
expect "symlinked directory component rejected" "$d" 2 "Root.csproj:1: referenced path is a symlink"

d=$(new_repo tracked-dir-symlink-nosymlinks)
mkdir -p "$d/dirlink"
printf '<Project><ItemGroup><PackageReference Include="TUnit" /></ItemGroup></Project>\n' > "$d/dirlink/evil.xml"
printf '<Project><Import Project="dirlink/evil.xml" /></Project>\n' > "$d/Root.csproj"
(
  cd "$d" \
  && git add Root.csproj Scripts/BannedPackages.cs \
  && blob=$(printf '../outside-dir' | git hash-object -w --stdin) \
  && git update-index --add --cacheinfo "120000,$blob,dirlink"
)
out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "Root.csproj:1: referenced path is a symlink" <<<"$out"; then
  echo "ok   tracked 120000 directory symlink rejected with plain working-tree dir"
else
  echo "FAIL tracked 120000 directory symlink rejected with plain working-tree dir: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo import-symlink-target)
printf '<Project><ItemGroup><PackageReference Include="TUnit" /></ItemGroup></Project>\n' > "$d/real.xml"
ln -s "real.xml" "$d/link.xml"
printf '<Project><Import Project="link.xml" /></Project>\n' > "$d/A.csproj"
expect "followed <Import> targeting a symlink rejected" "$d" 2 "A.csproj:1: referenced path is a symlink"

d=$(new_repo empty-wildcard-packages-names)
printf '<packages><package id="FluentAssertions" version="8.0.0" /></packages>\n' > "$d/packages..config"
printf '{"dependencies":{"net11.0":{"FluentAssertions":{"type":"Direct"}}}}\n' > "$d/packages..lock.json"
expect "packages..config and packages..lock.json are not matched" "$d" 0 "banned-packages: ok"

d=$(new_repo lock-json-comments)
printf '{\n  // comment\n  "dependencies": {}\n}\n' > "$d/packages.lock.json"
expect "JSON comments rejected in packages.lock.json" "$d" 2 "packages.lock.json: could not be read as JSON"

d=$(new_repo lock-json-trailing-comma)
printf '{\n  "dependencies": {},\n}\n' > "$d/packages.lock.json"
expect "JSON trailing comma rejected in packages.lock.json" "$d" 2 "packages.lock.json: could not be read as JSON"

d=$(new_repo lock-json-depth)
if ! python3 -c 'print("{\"a\":"*70 + "1" + "}"*70)' > "$d/packages.lock.json"; then
  echo "FAIL JSON depth > 64 rejected in packages.lock.json: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "JSON depth > 64 rejected in packages.lock.json" "$d" 2 "packages.lock.json: could not be read as JSON"
fi

d=$(new_repo xmlns-include-skip)
printf '<Project><ItemGroup><PackageReference xmlns:Include="FluentAssertions" Include="TUnit" Version="1.0.0" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "xmlns:Include declaration skipped" "$d" 0 "banned-packages: ok"

d=$(new_repo import-wildcard-post-dotdot)
printf '<Project><Import Project="*/../../outside/*.props" /></Project>\n' > "$d/A.csproj"
expect "post-wildcard .. rejected in <Import>" "$d" 2 "A.csproj:1: wildcard referenced path is not allowed"

d=$(new_repo import-wildcard-post-git)
printf '<Project><Import Project="*/.git/*.props" /></Project>\n' > "$d/A.csproj"
expect "post-wildcard .git rejected in <Import>" "$d" 2 "A.csproj:1: wildcard referenced path is not allowed"

d=$(new_repo import-wildcard-dir-glob)
printf '<Project><Import Project=".*/*.props" /></Project>\n' > "$d/A.csproj"
expect "directory wildcard .*/*.props rejected in <Import>" "$d" 2 "A.csproj:1: wildcard referenced path is not allowed"

d=$(new_repo import-wildcard-filename-rejected)
mkdir -p "$d/props"
printf '<Project><ItemGroup><PackageReference Include="TUnit" Version="1.0.0" /></ItemGroup></Project>\n' > "$d/props/Clean.props"
printf '<Project><Import Project="props/*.props" /></Project>\n' > "$d/A.csproj"
expect "filename-level wildcard rejected fail-closed" "$d" 2 "A.csproj:1: wildcard referenced path is not allowed"

d=$(new_repo import-nul-escape)
printf '<Project><Import Project="foo%%00.xml" /></Project>\n' > "$d/A.csproj"
expect "%00 NUL escape in <Import> rejected" "$d" 2 "A.csproj:1: referenced path is invalid"

d=$(new_repo import-git-upper)
printf '<Project><Import Project=".GIT/config" /></Project>\n' > "$d/A.csproj"
expect ".GIT/config case-insensitively rejected" "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-nuspecfile-project-dir)
mkdir -p "$d/app" "$d/shared"
printf '<Project><Import Project="../shared/pack.props" /></Project>\n' > "$d/app/App.csproj"
printf '<Project><PropertyGroup><NuspecFile>custom.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/shared/pack.props"
printf '<package><metadata><dependencies>\n  <dependency id="FluentAssertions" version="8.0.0" />\n</dependencies></metadata></package>\n' > "$d/app/custom.xml"
expect "<Import> -> <NuspecFile> resolved against project dir" "$d" 1 "app/custom.xml:2: banned package FluentAssertions"

d=$(new_repo sdk-import-rooted)
printf '<Project><Import Project="/etc/passwd" Sdk="Microsoft.NET.Sdk" /></Project>\n' > "$d/A.csproj"
expect "rooted Project with Sdk rejected" "$d" 2 "A.csproj:1: SDK import project path must not be rooted or contain '..'"

d=$(new_repo sdk-import-dotdot)
printf '<Project><Import Project="../escape.props" Sdk="Microsoft.NET.Sdk" /></Project>\n' > "$d/A.csproj"
expect ".. Project with Sdk rejected" "$d" 2 "A.csproj:1: SDK import project path must not be rooted or contain '..'"

d=$(new_repo msbuild-latin1-escape)
printf '<Project><Import Project="caf%%E9.xml" /></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup>\n    <PackageReference Include="FluentAssertions" Version="8.0.0" />\n  </ItemGroup>\n</Project>\n' > "$d/café.xml"
expect "MSBuild Latin-1 %E9 escape resolved" "$d" 1 "café.xml:3: banned package FluentAssertions"

d=$(new_repo directive-utf8-bom)
printf '\357\273\277#:package FluentAssertions@8.0.0\nConsole.WriteLine(1);\n' > "$d/app.cs"
expect "UTF-8 BOM #:package on line 1 detected" "$d" 1 "app.cs:1: banned package FluentAssertions"

d=$(new_repo fanin-import-cache)
mkdir -p "$d/a" "$d/b" "$d/shared"
printf '<Project><Import Project="../shared/common.props" /></Project>\n' > "$d/a/A.csproj"
printf '<Project><Import Project="../shared/common.props" /></Project>\n' > "$d/b/B.csproj"
printf '<Project>\n  <Import Project="../../outside.xml" />\n  <PropertyGroup><NuspecFile>pkg.xml</NuspecFile></PropertyGroup>\n</Project>\n' > "$d/shared/common.props"
printf '<package><metadata><dependencies>\n  <dependency id="FluentAssertions" version="8.0.0" />\n</dependencies></metadata></package>\n' > "$d/a/pkg.xml"
printf '<package><metadata><dependencies>\n  <dependency id="JsonSchema.Net" version="9.0.0" />\n</dependencies></metadata></package>\n' > "$d/b/pkg.xml"
out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] \
  && grep -qF -- "shared/common.props:2: referenced path escapes repository root or targets .git" <<<"$out" \
  && grep -qF -- "a/pkg.xml:2: banned package FluentAssertions" <<<"$out" \
  && grep -qF -- "b/pkg.xml:2: banned package JsonSchema.Net" <<<"$out" \
  && grep -qF -- "banned-packages: 2 hit(s), 1 file(s) not read" <<<"$out"; then
  echo "ok   fan-in <Import> resolves per-project <NuspecFile> without duplicating unreadable errors"
else
  echo "FAIL fan-in <Import> resolves per-project <NuspecFile> without duplicating unreadable errors: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo nuspecfile-comment-ws)
printf '<Project><PropertyGroup><NuspecFile>a<!-- --> <!-- -->b.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
printf '<package><metadata><dependencies>\n  <dependency id="FluentAssertions" version="8.0.0" />\n</dependencies></metadata></package>\n' > "$d/a b.xml"
expect "<NuspecFile> whitespace between comments preserved" "$d" 1 "a b.xml:2: banned package FluentAssertions"

d=$(new_repo nuspecfile-cdata-ws)
printf '<Project><PropertyGroup><NuspecFile><![CDATA[a]]> <![CDATA[b.xml]]></NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
printf '<package><metadata><dependencies>\n  <dependency id="JsonSchema.Net" version="9.0.0" />\n</dependencies></metadata></package>\n' > "$d/a b.xml"
expect "<NuspecFile> whitespace between CDATA sections preserved" "$d" 1 "a b.xml:2: banned package JsonSchema.Net"

d=$(new_repo import-dirlink-dotdot-wildcard)
mkdir -p "$root/outside-dir-r3"
ln -s "$root/outside-dir-r3" "$d/dirlink"
printf '<Project><Import Project="dirlink/../*.props" /></Project>\n' > "$d/A.csproj"
expect "dirlink/../*.props rejected fail-closed" "$d" 2 "A.csproj:1: wildcard referenced path is not allowed"

d=$(new_repo import-dirlink-dotdot-missing)
mkdir -p "$root/outside-dir-r3"
ln -s "$root/outside-dir-r3" "$d/dirlink"
printf '<Project><Import Project="dirlink/../missing.xml" /></Project>\n' > "$d/A.csproj"
expect "dirlink/../missing.xml rejected before lexical .. collapse" "$d" 2 "A.csproj:1: referenced path is a symlink"

d=$(new_repo import-untracked-dangling-symlink)
printf '<Project><Import Project="dangling.xml" /></Project>\n' > "$d/A.csproj"
(cd "$d" && git add A.csproj Scripts/BannedPackages.cs)
ln -s "$root/secret-untracked-dangling.xml" "$d/dangling.xml"
out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] \
  && grep -qF -- "A.csproj:1: referenced path is a symlink" <<<"$out" \
  && ! grep -qF -- "secret-untracked-dangling" <<<"$out"; then
  echo "ok   untracked dangling symlink <Import> rejected without echoing target"
else
  echo "FAIL untracked dangling symlink <Import> rejected without echoing target: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo import-dirlink-wildcard)
mkdir -p "$root/outside-dir-r3"
ln -s "$root/outside-dir-r3" "$d/dirlink"
printf '<Project><Import Project="dirlink/*.props" /></Project>\n' > "$d/A.csproj"
expect "dirlink/*.props rejected" "$d" 2 "A.csproj:1: wildcard referenced path is not allowed"

d=$(new_repo import-git-wildcard)
printf '<Project><Import Project=".git/*.props" /></Project>\n' > "$d/A.csproj"
expect ".git/*.props rejected" "$d" 2 "A.csproj:1: wildcard referenced path is not allowed"

d=$(new_repo import-dotdot-wildcard)
printf '<Project><Import Project="../*.props" /></Project>\n' > "$d/A.csproj"
expect "../*.props rejected" "$d" 2 "A.csproj:1: wildcard referenced path is not allowed"

d=$(new_repo nuspecfile-wildcard)
printf '<Project><PropertyGroup><NuspecFile>*.nuspec</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
expect "<NuspecFile>*.nuspec</NuspecFile> rejected" "$d" 2 "A.csproj:1: wildcard referenced path is not allowed"

d=$(new_repo root-import-nuspecfile-escape)
mkdir -p "$d/shared"
printf '<Project><Import Project="shared/pack.props" /></Project>\n' > "$d/Root.csproj"
printf '<Project><PropertyGroup><NuspecFile>../outside.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/shared/pack.props"
expect "root project importing shared/pack.props with escaping <NuspecFile>" "$d" 2 "shared/pack.props:1: referenced path escapes repository root or targets .git"

d=$(new_repo followed-checks-limit)
if ! python3 -c '
import os, sys
root = sys.argv[1]
with open(os.path.join(root, "shared.props"), "w") as f:
    f.write("<Project><PropertyGroup>\n")
    for i in range(2600):
        f.write(f"<NuspecFile>m/f{i}.xml</NuspecFile>\n")
    f.write("</PropertyGroup></Project>\n")
for i in range(200):
    sub = os.path.join(root, f"p{i:03d}")
    os.makedirs(sub, exist_ok=True)
    with open(os.path.join(sub, "P.csproj"), "w") as f:
        f.write("<Project><Import Project=\"../shared.props\" /></Project>\n")
' "$d"; then
  echo "FAIL MAX_FOLLOWED_CHECKS limit exceeded: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "MAX_FOLLOWED_CHECKS limit exceeded" "$d" 2 "banned-packages: exceeded followed-reference check limit of 500000"
fi

d=$(new_repo fanin-dup-import-and-hit-dedupe)
mkdir -p "$d/a" "$d/b" "$d/shared"
printf '<Project>\n  <Import Project="../shared/common.props" />\n  <Import Project="../shared/common.props" />\n</Project>\n' > "$d/a/A.csproj"
printf '<Project>\n  <Import Project="../shared/common.props" />\n  <Import Project="../shared/common.props" />\n</Project>\n' > "$d/b/B.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/shared/common.props"
out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 1 ] \
  && grep -qF -- "shared/common.props:2: banned package FluentAssertions" <<<"$out" \
  && grep -qF -- "banned-packages: 1 hit(s)" <<<"$out"; then
  echo "ok   duplicate <Import> fan-in deduplicates hits from shared props"
else
  echo "FAIL duplicate <Import> fan-in deduplicates hits from shared props: exit $got (want 1), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo transitive-two-hop-cache)
mkdir -p "$d/a" "$d/b" "$d/shared"
printf '<Project><Import Project="../shared/mid.props" /></Project>\n' > "$d/a/A.csproj"
printf '<Project><Import Project="../shared/mid.props" /></Project>\n' > "$d/b/B.csproj"
printf '<Project><Import Project="leaf.props" /></Project>\n' > "$d/shared/mid.props"
printf '<Project><PropertyGroup><NuspecFile>pkg.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/shared/leaf.props"
printf '<package><metadata><dependencies>\n  <dependency id="FluentAssertions" version="8.0.0" />\n</dependencies></metadata></package>\n' > "$d/a/pkg.xml"
printf '<package><metadata><dependencies>\n  <dependency id="JsonSchema.Net" version="9.0.0" />\n</dependencies></metadata></package>\n' > "$d/b/pkg.xml"
out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 1 ] \
  && grep -qF -- "a/pkg.xml:2: banned package FluentAssertions" <<<"$out" \
  && grep -qF -- "b/pkg.xml:2: banned package JsonSchema.Net" <<<"$out" \
  && grep -qF -- "banned-packages: 2 hit(s)" <<<"$out"; then
  echo "ok   2-hop transitive cached ProjectImports resolves per-project <NuspecFile>"
else
  echo "FAIL 2-hop transitive cached ProjectImports resolves per-project <NuspecFile>: exit $got (want 1), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo oversized-ref-path)
if ! python3 -c 'import sys; sys.stdout.write("<Project><Import Project=\"" + ("a" * 4100) + ".xml\" /></Project>\n")' > "$d/A.csproj"; then
  echo "FAIL oversized reference path rejected: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "oversized reference path rejected" "$d" 2 "A.csproj:1: referenced path exceeds 4096 character limit"
fi

d=$(new_repo nuspecfile-without-ws)
printf '<Project><PropertyGroup><NuspecFile>a<!-- --> <!-- -->b.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
printf '<package><metadata><dependencies>\n  <dependency id="FluentAssertions" version="8.0.0" />\n</dependencies></metadata></package>\n' > "$d/ab.xml"
expect "<NuspecFile> without-whitespace variant resolved" "$d" 1 "ab.xml:2: banned package FluentAssertions"

d=$(new_repo import-git-dotdot-missing)
printf '<Project><Import Project=".git/../missing.xml" /></Project>\n' > "$d/A.csproj"
expect ".git/../missing.xml rejected before .. collapse" "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-prefixed-attr-no-shadow)
printf '<Project xmlns:p="urn:x"><Import Project="evil.xml" p:Project="clean.xml" p:Sdk="Microsoft.NET.Sdk" /></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/evil.xml"
expect "prefixed p:Project and p:Sdk do not shadow <Import Project>" "$d" 1 "evil.xml:2: banned package FluentAssertions"

d=$(new_repo import-leading-space-escape)
printf '<Project><Import Project="%%20evil.xml" /></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/ evil.xml"
expect "<Import Project=\"%20evil.xml\" /> preserves leading space" "$d" 1 " evil.xml:2: banned package FluentAssertions"

d=$(new_repo import-trailing-space-escape)
printf '<Project><Import Project="evil.xml%%20" /></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="JsonSchema.Net" Version="9.0.0" /></ItemGroup>\n</Project>\n' > "$d/evil.xml "
expect "<Import Project=\"evil.xml%20\" /> preserves trailing space" "$d" 1 "evil.xml :2: banned package JsonSchema.Net"

d=$(new_repo import-trailing-nbsp-escape)
printf '<Project><Import Project="evil.xml%%A0" /></Project>\n' > "$d/A.csproj"
if ! python3 -c '
import os, sys
with open(os.path.join(sys.argv[1], "evil.xml\u00a0"), "w", encoding="utf-8") as f:
    f.write("<Project>\n  <ItemGroup><PackageReference Include=\"JsonPointer.Net\" Version=\"6.0.0\" /></ItemGroup>\n</Project>\n")
' "$d"; then
  echo "FAIL <Import Project=\"evil.xml%A0\" /> preserves trailing NBSP: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "<Import Project=\"evil.xml%A0\" /> preserves trailing NBSP" "$d" 1 ":2: banned package JsonPointer.Net"
fi

d=$(new_repo nuspecfile-leading-space-escape)
printf '<Project><PropertyGroup><NuspecFile>%%20evil.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
printf '<package><metadata><dependencies>\n  <dependency id="FluentAssertions" version="8.0.0" />\n</dependencies></metadata></package>\n' > "$d/ evil.xml"
expect "<NuspecFile>%20evil.xml</NuspecFile> preserves leading space" "$d" 1 " evil.xml:2: banned package FluentAssertions"

d=$(new_repo import-leading-space-symlink-dir)
mkdir -p "$root/outside-dir-r5"
ln -s "$root/outside-dir-r5" "$d/ link"
printf '<Project><Import Project="%%20link/evil.xml" /></Project>\n' > "$d/A.csproj"
expect "<Import Project=\"%20link/evil.xml\" /> rejects symlink dir with leading space" "$d" 2 "A.csproj:1: referenced path is a symlink"

d=$(new_repo import-padded-escape)
printf '<Project><Import Project="  ../outside.xml  " /></Project>\n' > "$d/A.csproj"
expect "padded escaping <Import> rejected" "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-padded-rooted)
printf '<Project><Import Project="  /etc/passwd  " /></Project>\n' > "$d/A.csproj"
expect "padded rooted <Import> rejected" "$d" 2 "A.csproj:1: referenced path escapes repository root"

d=$(new_repo import-drive-relative-segment)
printf '<Project><Import Project="foo/D:secret.xml/../clean.xml" /></Project>\n' > "$d/A.csproj"
expect "drive-relative intermediate segment rejected in <Import>" "$d" 2 "A.csproj:1: referenced path escapes repository root"

d=$(new_repo sdk-import-drive-relative-segment)
printf '<Project><Import Sdk="SomeSdk" Project="foo/D:secret.xml" /></Project>\n' > "$d/A.csproj"
expect "drive-relative intermediate segment rejected in SDK <Import>" "$d" 2 "A.csproj:1: SDK import project path must not be rooted or contain '..'"

d=$(new_repo tracked-drive-intermediate)
mkdir -p "$d/sub"
printf '<Project><ItemGroup><PackageReference Include="TUnit" Version="1.0.0" /></ItemGroup></Project>\n' > "$d/sub/D:foo.csproj"
expect "tracked sub/D:foo.csproj rejected as unsafe path" "$d" 2 "sub/D:foo.csproj: path escapes repository root or targets .git"

d=$(new_repo tracked-drive-root)
printf '<Project><ItemGroup><PackageReference Include="TUnit" Version="1.0.0" /></ItemGroup></Project>\n' > "$d/C:foo.csproj"
expect "tracked C:foo.csproj rejected as unsafe path" "$d" 2 "C:foo.csproj: path escapes repository root or targets .git"

d=$(new_repo tracked-drive-symlink-nonscannable)
(
  cd "$d" \
  && git add Scripts/BannedPackages.cs \
  && blob=$(printf '../outside' | git hash-object -w --stdin) \
  && git update-index --add --cacheinfo "120000,$blob,C:link"
)
out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "C:link: path escapes repository root or targets .git" <<<"$out"; then
  echo "ok   tracked non-scannable symlink C:link rejected as unsafe path"
else
  echo "FAIL tracked non-scannable symlink C:link rejected as unsafe path: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo nuspecfile-literal-leading-space)
printf '<Project><PropertyGroup><NuspecFile> evil.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
printf '<package><metadata><dependencies>\n  <dependency id="FluentAssertions" version="8.0.0" />\n</dependencies></metadata></package>\n' > "$d/ evil.xml"
expect "<NuspecFile> evil.xml</NuspecFile> preserves leading space" "$d" 1 " evil.xml:2: banned package FluentAssertions"

d=$(new_repo nuspecfile-entity-leading-space)
printf '<Project><PropertyGroup><NuspecFile>&#x20;evil.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
printf '<package><metadata><dependencies>\n  <dependency id="JsonSchema.Net" version="9.0.0" />\n</dependencies></metadata></package>\n' > "$d/ evil.xml"
expect "<NuspecFile>&#x20;evil.xml</NuspecFile> preserves entity leading space" "$d" 1 " evil.xml:2: banned package JsonSchema.Net"

d=$(new_repo nuspecfile-entity-trailing-nbsp)
printf '<Project><PropertyGroup><NuspecFile>evil.xml&#xA0;</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
if ! python3 -c '
import os, sys
with open(os.path.join(sys.argv[1], "evil.xml\u00a0"), "w", encoding="utf-8") as f:
    f.write("<package><metadata><dependencies>\n  <dependency id=\"JsonPointer.Net\" version=\"6.0.0\" />\n</dependencies></metadata></package>\n")
' "$d"; then
  echo "FAIL <NuspecFile>evil.xml&#xA0;</NuspecFile> preserves trailing NBSP: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "<NuspecFile>evil.xml&#xA0;</NuspecFile> preserves trailing NBSP" "$d" 1 ":2: banned package JsonPointer.Net"
fi

d=$(new_repo nuspecfile-literal-leading-space-symlink)
mkdir -p "$root/outside-dir-r6"
ln -s "$root/outside-dir-r6" "$d/ link"
printf '<Project><PropertyGroup><NuspecFile> link/evil.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
expect "<NuspecFile> link/evil.xml</NuspecFile> rejects symlink dir with leading space" "$d" 2 "A.csproj:1: referenced path is a symlink"

d=$(new_repo package-id-padded-hex-space)
printf '<Project><ItemGroup><PackageReference Include="%%20FluentAssertions%%20" Version="8.0.0" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "<PackageReference Include=\"%20FluentAssertions%20\" /> trimmed after unescape" "$d" 1 "A.csproj:1: banned package FluentAssertions"

d=$(new_repo import-space-only-filename)
printf '<Project><Import Project="%%20" /></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="Json.More.Net" Version="2.0.0" /></ItemGroup>\n</Project>\n' > "$d/ "
expect "<Import Project=\"%20\" /> follows file literally named single space" "$d" 1 " :2: banned package Json.More.Net"

d=$(new_repo nuspecfile-nested-child)
printf '<Project><PropertyGroup><NuspecFile><a></a></NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
expect "<NuspecFile> nested child element rejected" "$d" 2 "A.csproj: could not be read as XML"

d=$(new_repo nuspecfile-nested-nuspecfile)
printf '<Project><PropertyGroup><NuspecFile><NuspecFile>clean.xml</NuspecFile>evil.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
expect "<NuspecFile> nested <NuspecFile> rejected" "$d" 2 "A.csproj: could not be read as XML"

d=$(new_repo import-ads-file)
printf '<Project><Import Project="link.xml::$DATA" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="link.xml::$DATA" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root"

d=$(new_repo import-ads-dir)
printf '<Project><Import Project="dirlink::$INDEX_ALLOCATION/clean.xml" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="dirlink::$INDEX_ALLOCATION/clean.xml" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root"

d=$(new_repo import-ads-git)
printf '<Project><Import Project=".git::$INDEX_ALLOCATION/config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project=".git::$INDEX_ALLOCATION/config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root"

d=$(new_repo import-git-trailing-dot)
printf '<Project><Import Project=".git./../missing.xml" /></Project>\n' > "$d/A.csproj"
expect "<Import Project=\".git./../missing.xml\" /> rejected" "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-git-trailing-space)
printf '<Project><Import Project=".git /../missing.xml" /></Project>\n' > "$d/A.csproj"
expect "<Import Project=\".git /../missing.xml\" /> rejected" "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-case-variant-project)
printf '<Project><Import Project="evil.xml" project="clean.xml" /></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/evil.xml"
expect "lowercase project attr does not shadow Project on <Import>" "$d" 1 "evil.xml:2: banned package FluentAssertions"

d=$(new_repo import-lowercase-sdk-attr)
printf '<Project><Import Project="evil.xml" sdk="Microsoft.NET.Sdk" /></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/evil.xml"
expect "lowercase sdk attr does not suppress <Import Project>" "$d" 1 "evil.xml:2: banned package FluentAssertions"

d=$(new_repo import-literal-space-filename)
printf '<Project><Import Project=" " /></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/ "
expect "<Import Project=\" \" /> follows file literally named single space" "$d" 1 " :2: banned package FluentAssertions"

d=$(new_repo import-entity-space-filename)
printf '<Project><Import Project="&#x20;" /></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="JsonSchema.Net" Version="9.0.0" /></ItemGroup>\n</Project>\n' > "$d/ "
expect "<Import Project=\"&#x20;\" /> follows file literally named single space" "$d" 1 " :2: banned package JsonSchema.Net"

d=$(new_repo import-entity-nbsp-filename)
printf '<Project><Import Project="&#xA0;" /></Project>\n' > "$d/A.csproj"
if ! python3 -c '
import os, sys
with open(os.path.join(sys.argv[1], "\u00a0"), "w", encoding="utf-8") as f:
    f.write("<Project>\n  <ItemGroup><PackageReference Include=\"JsonPointer.Net\" Version=\"6.0.0\" /></ItemGroup>\n</Project>\n")
' "$d"; then
  echo "FAIL <Import Project=\"&#xA0;\" /> follows NBSP filename: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "<Import Project=\"&#xA0;\" /> follows NBSP filename" "$d" 1 ":2: banned package JsonPointer.Net"
fi

d=$(new_repo nuspecfile-entity-nbsp-filename)
printf '<Project><PropertyGroup><NuspecFile>&#xA0;</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
if ! python3 -c '
import os, sys
with open(os.path.join(sys.argv[1], "\u00a0"), "w", encoding="utf-8") as f:
    f.write("<package><metadata><dependencies>\n  <dependency id=\"Json.More.Net\" version=\"2.0.0\" />\n</dependencies></metadata></package>\n")
' "$d"; then
  echo "FAIL <NuspecFile>&#xA0;</NuspecFile> follows NBSP filename: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "<NuspecFile>&#xA0;</NuspecFile> follows NBSP filename" "$d" 1 ":2: banned package Json.More.Net"
fi

d=$(new_repo fileapp-bare-cr-directive)
printf '// ok\r#:package FluentAssertions@8.0.0\n' > "$d/app.cs"
expect "file-based app #:package after bare CR detected" "$d" 1 "app.cs:2: banned package FluentAssertions"

d=$(new_repo fileapp-unicode-linebreak-directive)
if ! python3 -c '
import os, sys
with open(os.path.join(sys.argv[1], "app.cs"), "w", encoding="utf-8") as f:
    f.write("// ok\u2028#:sdk FluentAssertions.Sdk@1.0.0\n")
' "$d"; then
  echo "FAIL file-based app #:sdk after U+2028 detected: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "file-based app #:sdk after U+2028 detected" "$d" 1 "app.cs:2: banned package FluentAssertions.Sdk"
fi

d=$(new_repo fileapp-unicode-whitespace-directive)
if ! python3 -c '
import os, sys
with open(os.path.join(sys.argv[1], "app.cs"), "w", encoding="utf-8") as f:
    f.write("\u00a0#:package\u00a0FluentAssertions@8.0.0\n")
' "$d"; then
  echo "FAIL file-based app #:package with U+00A0 whitespace detected: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "file-based app #:package with U+00A0 whitespace detected" "$d" 1 "app.cs:1: banned package FluentAssertions"
fi

d=$(new_repo fileapp-vt-ff-whitespace-directive)
printf '\v#:package\fJsonSchema.Net@9.0.0\n' > "$d/app.cs"
expect "file-based app #:package with VT/FF whitespace detected" "$d" 1 "app.cs:1: banned package JsonSchema.Net"

d=$(new_repo import-ntfs-git-shortname-1)
printf '<Project><Import Project="GIT~1/config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="GIT~1/config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-ntfs-git-shortname-2)
printf '<Project><Import Project="GI7EBA~1/config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="GI7EBA~1/config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo nuspecfile-literal-space-filename)
printf '<Project><PropertyGroup><NuspecFile> </NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
printf '<package><metadata><dependencies>\n  <dependency id="FluentAssertions" version="8.0.0" />\n</dependencies></metadata></package>\n' > "$d/ "
expect '<NuspecFile> </NuspecFile> follows file literally named single space' "$d" 1 " :2: banned package FluentAssertions"

d=$(new_repo import-ads-percent-encoded)
printf '<Project><Import Project="link.xml%%3A%%3A$DATA" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="link.xml%3A%3A$DATA" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root"

d=$(new_repo import-nested-git)
printf '<Project><Import Project="sub/.git/config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="sub/.git/config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-nested-git-shortname)
printf '<Project><Import Project="sub/GIT~1/config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="sub/GIT~1/config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-nested-git-trailing-dot)
printf '<Project><Import Project="sub/.git./config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="sub/.git./config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo fileapp-double-bom-directive)
printf '\xef\xbb\xbf\xef\xbb\xbf#:package FluentAssertions@8.0.0\n' > "$d/app.cs"
expect "file-based app #:package after double UTF-8 BOM detected" "$d" 1 "app.cs:1: banned package FluentAssertions"

d=$(new_repo fileapp-midfile-bom-directive)
if ! python3 -c '
import os, sys
with open(os.path.join(sys.argv[1], "app.cs"), "w", encoding="utf-8") as f:
    f.write("// ok\n\ufeff#:package JsonSchema.Net@9.0.0\n")
' "$d"; then
  echo "FAIL file-based app #:package after mid-file U+FEFF detected: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "file-based app #:package after mid-file U+FEFF detected" "$d" 1 "app.cs:2: banned package JsonSchema.Net"
fi

d=$(new_repo fileapp-sub-char-directive)
printf '// ok\n\x1a#:package JsonPointer.Net@6.0.0\n' > "$d/app.cs"
expect "file-based app #:package after U+001A detected" "$d" 1 "app.cs:2: banned package JsonPointer.Net"

d=$(new_repo fileapp-bom-separator-directive)
if ! python3 -c '
import os, sys
with open(os.path.join(sys.argv[1], "app.cs"), "w", encoding="utf-8") as f:
    f.write("#:package\ufeffFluentAssertions@8.0.0\n")
' "$d"; then
  echo "FAIL file-based app #:package with U+FEFF separator detected: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "file-based app #:package with U+FEFF separator detected" "$d" 1 "app.cs:1: banned package FluentAssertions"
fi

d=$(new_repo tracked-git-shortname)
(
  cd "$d" \
  && git add Scripts/BannedPackages.cs \
  && blob=$(printf '<Project></Project>\n' | git hash-object -w --stdin) \
  && git -c core.protectNTFS=false update-index --add --cacheinfo "100644,$blob,GIT~1/A.csproj"
)
out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "GIT~1/A.csproj: path escapes repository root or targets .git" <<<"$out"; then
  echo "ok   tracked GIT~1/A.csproj rejected via HasUnsafeTrackedPath"
else
  echo "FAIL tracked GIT~1/A.csproj rejected via HasUnsafeTrackedPath: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo tracked-nested-git-shortname)
(
  cd "$d" \
  && git add Scripts/BannedPackages.cs \
  && blob=$(printf '<Project></Project>\n' | git hash-object -w --stdin) \
  && git -c core.protectNTFS=false update-index --add --cacheinfo "100644,$blob,sub/GIT~1/A.csproj"
)
out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "sub/GIT~1/A.csproj: path escapes repository root or targets .git" <<<"$out"; then
  echo "ok   tracked sub/GIT~1/A.csproj rejected via HasUnsafeTrackedPath"
else
  echo "FAIL tracked sub/GIT~1/A.csproj rejected via HasUnsafeTrackedPath: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo fileapp-nel-linebreak-directive)
if ! python3 -c '
import os, sys
with open(os.path.join(sys.argv[1], "app.cs"), "w", encoding="utf-8") as f:
    f.write("// ok\u0085#:package FluentAssertions@8.0.0\n")
' "$d"; then
  echo "FAIL file-based app #:package after U+0085 detected on line 2: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "file-based app #:package after U+0085 detected on line 2" "$d" 1 "app.cs:2: banned package FluentAssertions"
fi

d=$(new_repo fileapp-ps-linebreak-directive)
if ! python3 -c '
import os, sys
with open(os.path.join(sys.argv[1], "app.cs"), "w", encoding="utf-8") as f:
    f.write("// ok\u2029#:package JsonSchema.Net@9.0.0\n")
' "$d"; then
  echo "FAIL file-based app #:package after U+2029 detected on line 2: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "file-based app #:package after U+2029 detected on line 2" "$d" 1 "app.cs:2: banned package JsonSchema.Net"
fi

d=$(new_repo fileapp-crlf-linebreak-directive)
printf '// ok\r\n#:package JsonPointer.Net@6.0.0\r\n' > "$d/app.cs"
expect "file-based app #:package after CRLF detected on line 2" "$d" 1 "app.cs:2: banned package JsonPointer.Net"

d=$(new_repo import-git-shortname-trailing-dot)
printf '<Project><Import Project="GIT~1./config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="GIT~1./config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo clean-git-shortname-csproj)
printf '<Project><ItemGroup><PackageReference Include="TUnit" Version="1" /></ItemGroup></Project>\n' > "$d/GIT~1.csproj"
expect "root GIT~1.csproj is allowed" "$d" 0 "banned-packages: ok"

d=$(new_repo clean-git-nonhex-dir)
mkdir -p "$d/GI7EBG~1"
printf '<Project><Import Project="GI7EBG~1/ok.xml" /></Project>\n' > "$d/A.csproj"
printf '<Project></Project>\n' > "$d/GI7EBG~1/ok.xml"
expect "GI7EBG~1/ok.xml is allowed" "$d" 0 "banned-packages: ok"

d=$(new_repo clean-git-tilde-nodigits-dir)
mkdir -p "$d/GIT~"
printf '<Project><Import Project="GIT~/ok.xml" /></Project>\n' > "$d/A.csproj"
printf '<Project></Project>\n' > "$d/GIT~/ok.xml"
expect "GIT~/ok.xml is allowed" "$d" 0 "banned-packages: ok"

d=$(new_repo tracked-invalid-utf8)
if ! python3 -c '
import subprocess, sys
d = sys.argv[1]
subprocess.run(["git", "-C", d, "add", "Scripts/BannedPackages.cs"], check=True)
blob = subprocess.check_output(["git", "-C", d, "hash-object", "-w", "--stdin"], input=b"<Project></Project>\n").strip()
subprocess.run(["git", "-C", d, "update-index", "--add", "--cacheinfo", b"100644," + blob + b",A\xff.csproj"], check=True)
' "$d"; then
  echo "FAIL tracked invalid UTF-8 filename rejected: python3 fixture generation failed"
  failures=$((failures + 1))
else
  out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
  got=$?
  if [ "$got" = 2 ] && grep -qF -- "git output contained invalid UTF-8 bytes." <<<"$out"; then
    echo "ok   tracked invalid UTF-8 filename rejected"
  else
    echo "FAIL tracked invalid UTF-8 filename rejected: exit $got (want 2), output: $out"
    failures=$((failures + 1))
  fi
fi

d=$(new_repo git-rev-parse-invalid-utf8)
shim_dir="$root/shim-git-revparse-utf8"
mkdir -p "$shim_dir"
cat > "$shim_dir/git" <<'EOF'
#!/usr/bin/env bash
if [ "${1:-}" = "rev-parse" ]; then
  printf '/tmp/repo-\xff\n'
  exit 0
fi
exit 1
EOF
chmod +x "$shim_dir/git"
out=$(cd "$d" && PATH="$shim_dir:$PATH" dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "git output contained invalid UTF-8 bytes." <<<"$out"; then
  echo "ok   invalid UTF-8 in git rev-parse output rejected"
else
  echo "FAIL invalid UTF-8 in git rev-parse output rejected: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo git-output-limit-exceeded)
shim_dir="$root/shim-git-limit"
mkdir -p "$shim_dir"
real_git=$(command -v git)
pid_file="$root/git-limit-child.pid"
marker="os-selftest-git-limit-$$"
rm -f "$pid_file"
cat > "$shim_dir/git" <<'EOF'
#!/usr/bin/env bash
if [ "${1:-}" = "ls-files" ]; then
  python3 -c '
import os, signal, sys, time
signal.signal(signal.SIGTERM, signal.SIG_IGN)
with open(sys.argv[1], "w", encoding="utf-8") as f:
    f.write(str(os.getpid()))
    f.flush()
chunk = b"A" * 65536
remaining = 67108865
try:
    while remaining > 0:
        n = min(remaining, len(chunk))
        sys.stdout.buffer.write(chunk[:n])
        remaining -= n
    sys.stdout.buffer.flush()
except BrokenPipeError:
    pass
time.sleep(300)
' "$PID_FILE" "$MARKER" &
  wait "$!"
  exit 0
fi
exec "$REAL_GIT" "$@"
EOF
chmod +x "$shim_dir/git"
out=$(cd "$d" && REAL_GIT="$real_git" PID_FILE="$pid_file" MARKER="$marker" PATH="$shim_dir:$PATH" timeout 60s dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
child_pid=""
if [ -f "$pid_file" ]; then
  child_pid=$(cat "$pid_file")
fi
child_alive=0
if [[ "$child_pid" =~ ^[0-9]+$ ]] && kill -0 "$child_pid" 2>/dev/null; then
  child_state=""
  if [ -r "/proc/$child_pid/stat" ]; then
    child_state=$(awk '{ sub(/^.*\)[[:space:]]*/, ""); print $1 }' "/proc/$child_pid/stat" 2>/dev/null || true)
  else
    child_state=$(ps -o stat= -p "$child_pid" 2>/dev/null | awk '{ print substr($1, 1, 1) }' || true)
  fi
  if [ -n "$child_state" ] && [ "$child_state" != "Z" ] && [ "$child_state" != "X" ]; then
    marker_matched=0
    if [ -r "/proc/$child_pid/cmdline" ]; then
      if tr '\0' '\n' < "/proc/$child_pid/cmdline" 2>/dev/null | grep -qFx -- "$marker"; then
        marker_matched=1
      fi
    elif ps -ww -o args= -p "$child_pid" 2>/dev/null | awk -v m="$marker" '{ for (i = 1; i <= NF; i++) if ($i == m) f = 1 } END { exit !f }'; then
      marker_matched=1
    fi
    if [ "$marker_matched" = 1 ]; then
      child_alive=1
      kill -9 "$child_pid" 2>/dev/null || true
    fi
  fi
fi
if [ "$got" = 2 ] && grep -qF -- "git output exceeds 67108864 byte limit" <<<"$out" && [[ "$child_pid" =~ ^[0-9]+$ ]] && [ "$child_alive" = 0 ]; then
  echo "ok   oversized git ls-files output rejected and child process tree terminated"
else
  echo "FAIL oversized git ls-files output rejected and child process tree terminated: exit $got (want 2), child_pid=$child_pid, child_alive=$child_alive, output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo git-failing-invalid-utf8)
shim_dir="$root/shim-git-fail-utf8"
mkdir -p "$shim_dir"
real_git=$(command -v git)
cat > "$shim_dir/git" <<'EOF'
#!/usr/bin/env bash
if [ "${1:-}" = "ls-files" ]; then
  printf '\xff'
  exit 1
fi
exec "$REAL_GIT" "$@"
EOF
chmod +x "$shim_dir/git"
out=$(cd "$d" && REAL_GIT="$real_git" PATH="$shim_dir:$PATH" dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "git ls-files failed with exit code 1" <<<"$out" && ! grep -qF -- "invalid UTF-8" <<<"$out"; then
  echo "ok   failing git ls-files reports exit code before UTF-8 decode"
else
  echo "FAIL failing git ls-files reports exit code before UTF-8 decode: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo tracked-backslash-git-shortname)
if ! python3 -c '
import subprocess, sys
d = sys.argv[1]
subprocess.run(["git", "-C", d, "add", "Scripts/BannedPackages.cs"], check=True)
blob = subprocess.check_output(["git", "-C", d, "hash-object", "-w", "--stdin"], input=b"<Project></Project>\n").strip()
subprocess.run(["git", "-C", d, "-c", "core.protectNTFS=false", "update-index", "--add", "--cacheinfo", b"100644," + blob + b",GIT~1\\A.csproj"], check=True)
' "$d"; then
  echo "FAIL tracked GIT~1\\A.csproj rejected via HasUnsafeTrackedPath: python3 fixture generation failed"
  failures=$((failures + 1))
else
  out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
  got=$?
  if [ "$got" = 2 ] && grep -qF -- 'GIT~1\A.csproj: path escapes repository root or targets .git' <<<"$out"; then
    echo 'ok   tracked GIT~1\A.csproj rejected via HasUnsafeTrackedPath'
  else
    echo "FAIL tracked GIT~1\\A.csproj rejected via HasUnsafeTrackedPath: exit $got (want 2), output: $out"
    failures=$((failures + 1))
  fi
fi

d=$(new_repo tracked-backslash-git-dotdot)
if ! python3 -c '
import subprocess, sys
d = sys.argv[1]
subprocess.run(["git", "-C", d, "add", "Scripts/BannedPackages.cs"], check=True)
blob = subprocess.check_output(["git", "-C", d, "hash-object", "-w", "--stdin"], input=b"<Project></Project>\n").strip()
subprocess.run(["git", "-C", d, "-c", "core.protectNTFS=false", "update-index", "--add", "--cacheinfo", b"100644," + blob + b",.git\\..\\A.csproj"], check=True)
' "$d"; then
  echo "FAIL tracked .git\\..\\A.csproj rejected via HasUnsafeTrackedPath: python3 fixture generation failed"
  failures=$((failures + 1))
else
  out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
  got=$?
  if [ "$got" = 2 ] && grep -qF -- '.git\..\A.csproj: path escapes repository root or targets .git' <<<"$out"; then
    echo 'ok   tracked .git\..\A.csproj rejected via HasUnsafeTrackedPath'
  else
    echo "FAIL tracked .git\\..\\A.csproj rejected via HasUnsafeTrackedPath: exit $got (want 2), output: $out"
    failures=$((failures + 1))
  fi
fi

d=$(new_repo tracked-nonscannable-git-symlink)
(
  cd "$d" \
  && git add Scripts/BannedPackages.cs \
  && blob=$(printf '../outside' | git hash-object -w --stdin) \
  && git -c core.protectNTFS=false update-index --add --cacheinfo "120000,$blob,GIT~1/link"
)
out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
diag_count=$(grep -cF -- "GIT~1/link:" <<<"$out" || true)
if [ "$got" = 2 ] && grep -qF -- "GIT~1/link: path escapes repository root or targets .git" <<<"$out" && [ "$diag_count" = 1 ]; then
  echo "ok   tracked non-scannable symlink GIT~1/link rejected"
else
  echo "FAIL tracked non-scannable symlink GIT~1/link rejected: exit $got (want 2), diag_count=$diag_count, output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo projectref-hidden-xml)
printf '<Project><ItemGroup><ProjectReference Include="hidden.xml" /></ItemGroup></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/hidden.xml"
expect '<ProjectReference Include="hidden.xml" /> followed' "$d" 1 "hidden.xml:2: banned package FluentAssertions"

d=$(new_repo projectref-semicolon-list)
printf '<Project><ItemGroup><ProjectReference Include="a.xml;b.xml" /></ItemGroup></Project>\n' > "$d/A.csproj"
printf '<Project></Project>\n' > "$d/a.xml"
printf '<Project>\n  <ItemGroup><PackageReference Include="JsonSchema.Net" Version="9.0.0" /></ItemGroup>\n</Project>\n' > "$d/b.xml"
expect '<ProjectReference Include="a.xml;b.xml" /> follows semicolon list' "$d" 1 "b.xml:2: banned package JsonSchema.Net"

d=$(new_repo projectref-escape)
printf '<Project><ItemGroup><ProjectReference Include="../outside.xml" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect '<ProjectReference Include="../outside.xml" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo projectref-wildcard)
printf '<Project><ItemGroup><ProjectReference Include="sub/*.xml" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect '<ProjectReference Include="sub/*.xml" /> rejected' "$d" 2 "A.csproj:1: wildcard referenced path is not allowed"

d=$(new_repo projectref-in-imported-props-and-own-dir)
mkdir -p "$d/shared" "$d/appA/sub" "$d/appB/sub"
printf '<Project><Import Project="../shared/common.props" /></Project>\n' > "$d/appA/A.csproj"
printf '<Project><Import Project="../shared/common.props" /></Project>\n' > "$d/appB/B.csproj"
printf '<Project><ItemGroup><ProjectReference Include="sub/dep.xml" /></ItemGroup></Project>\n' > "$d/shared/common.props"
printf '<Project><PropertyGroup><NuspecFile>own.spec.xml</NuspecFile></PropertyGroup></Project>\n' > "$d/appA/sub/dep.xml"
printf '<package><metadata><dependencies>\n  <dependency id="JsonPointer.Net" version="6.0.0" />\n</dependencies></metadata></package>\n' > "$d/appA/sub/own.spec.xml"
printf '<Project>\n  <ItemGroup><PackageReference Include="Json.More.Net" Version="2.0.0" /></ItemGroup>\n</Project>\n' > "$d/appB/sub/dep.xml"
out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 1 ] \
  && grep -qF -- "appA/sub/own.spec.xml:2: banned package JsonPointer.Net" <<<"$out" \
  && grep -qF -- "appB/sub/dep.xml:2: banned package Json.More.Net" <<<"$out" \
  && grep -qFx -- "banned-packages: 2 hit(s)" <<<"$out"; then
  echo "ok   <ProjectReference> in imported props resolves via projectDir and gives target its own dir"
else
  echo "FAIL <ProjectReference> in imported props resolves via projectDir and gives target its own dir: exit $got (want 1), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo import-hfs-zwnj-git)
printf '<Project><Import Project="sub/.g&#x200C;it/config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="sub/.g&#x200C;it/config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-hfs-bom-git)
printf '<Project><Import Project=".&#xFEFF;git/config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project=".&#xFEFF;git/config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo fileapp-post-id-bom-exact)
if ! python3 -c '
import os, sys
with open(os.path.join(sys.argv[1], "app.cs"), "w", encoding="utf-8") as f:
    f.write("#:package FluentAssertions\ufeff@8.0.0\n")
' "$d"; then
  echo "FAIL file-based app #:package post-id U+FEFF terminated cleanly: python3 fixture generation failed"
  failures=$((failures + 1))
else
  out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
  got=$?
  if [ "$got" = 1 ] && grep -qFx -- "app.cs:1: banned package FluentAssertions" <<<"$out"; then
    echo "ok   file-based app #:package post-id U+FEFF terminated cleanly"
  else
    echo "FAIL file-based app #:package post-id U+FEFF terminated cleanly: exit $got (want 1), output: $out"
    failures=$((failures + 1))
  fi
fi

d=$(new_repo fileapp-post-id-sub-exact)
printf '#:package FluentAssertions\x1a@8.0.0\n' > "$d/app.cs"
out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 1 ] && grep -qFx -- "app.cs:1: banned package FluentAssertions" <<<"$out"; then
  echo "ok   file-based app #:package post-id U+001A terminated cleanly"
else
  echo "FAIL file-based app #:package post-id U+001A terminated cleanly: exit $got (want 1), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo fileapp-sub-separator-directive)
printf '#:package\x1aFluentAssertions@8.0.0\n' > "$d/app.cs"
out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 1 ] && grep -qFx -- "app.cs:1: banned package FluentAssertions" <<<"$out"; then
  echo "ok   file-based app #:package with U+001A separator detected"
else
  echo "FAIL file-based app #:package with U+001A separator detected: exit $got (want 1), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo import-nested-git-dotdot)
printf '<Project><Import Project="sub/.git/../missing.xml" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="sub/.git/../missing.xml" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-nested-git-final-segment)
printf '<Project><Import Project="sub/.git" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="sub/.git" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo nuspecfile-nested-git)
printf '<Project><PropertyGroup><NuspecFile>sub/.git/config</NuspecFile></PropertyGroup></Project>\n' > "$d/A.csproj"
expect '<NuspecFile>sub/.git/config</NuspecFile> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-nested-git-hex-shortname)
printf '<Project><Import Project="sub/GI7EBA~1/config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="sub/GI7EBA~1/config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-git-hex-shortname-trailing-dot)
printf '<Project><Import Project="GI7EBA~1./config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="GI7EBA~1./config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-git-shortname-trailing-space)
printf '<Project><Import Project="GIT~1 /config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="GIT~1 /config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo clean-git-hex-tilde-nodigits-dir)
mkdir -p "$d/GI7EBA~"
printf '<Project><Import Project="GI7EBA~/ok.xml" /></Project>\n' > "$d/A.csproj"
printf '<Project></Project>\n' > "$d/GI7EBA~/ok.xml"
expect "GI7EBA~/ok.xml is allowed" "$d" 0 "banned-packages: ok"

d=$(new_repo git-missing-redacts-path)
real_dotnet=$(command -v dotnet)
out=$(cd "$d" && PATH="" "$real_dotnet" Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qFx -- "git could not be found on PATH." <<<"$out" && ! grep -qF -- "$d" <<<"$out"; then
  echo "ok   missing git redacts machine path"
else
  echo "FAIL missing git redacts machine path: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo git-rev-parse-nul)
shim_dir="$root/shim-git-revparse-nul"
mkdir -p "$shim_dir"
cat > "$shim_dir/git" <<'EOF'
#!/usr/bin/env bash
if [ "${1:-}" = "rev-parse" ]; then
  printf '/fake/repo\0extra\n'
  exit 0
fi
exit 1
EOF
chmod +x "$shim_dir/git"
out=$(cd "$d" && PATH="$shim_dir:$PATH" dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "git rev-parse failed with exit code 0" <<<"$out"; then
  echo "ok   NUL byte in git rev-parse output rejected cleanly"
else
  echo "FAIL NUL byte in git rev-parse output rejected cleanly: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo git-ls-files-empty-path)
shim_dir="$root/shim-git-lsfiles-empty-path"
mkdir -p "$shim_dir"
real_git=$(command -v git)
cat > "$shim_dir/git" <<'EOF'
#!/usr/bin/env bash
if [ "${1:-}" = "ls-files" ]; then
  printf '100644 0000000000000000000000000000000000000000 0\t\0'
  exit 0
fi
exec "$REAL_GIT" "$@"
EOF
chmod +x "$shim_dir/git"
out=$(cd "$d" && REAL_GIT="$real_git" PATH="$shim_dir:$PATH" dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "git ls-files produced an unexpected index entry." <<<"$out"; then
  echo "ok   empty path in git ls-files output rejected cleanly"
else
  echo "FAIL empty path in git ls-files output rejected cleanly: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo "trailing-space ")
printf '<Project><ItemGroup><PackageReference Include="TUnit" Version="1" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "repo directory ending in space passes" "$d" 0 "banned-packages: ok"

if [[ "$(uname -s)" != MINGW* && "$(uname -s)" != CYGWIN* && "$(uname -s)" != MSYS* ]]; then
  d=$(new_repo trailing-cr-runner)
  cr_repo="${root}/"$'trailing-cr\r'
  mkdir -p "$cr_repo"
  git -C "$cr_repo" init -q
  printf '<Project><ItemGroup><PackageReference Include="TUnit" Version="1" /></ItemGroup></Project>\n' > "$cr_repo/A.csproj"
  git -C "$cr_repo" add -A
  shim_dir="$root/shim-git-trailing-cr"
  mkdir -p "$shim_dir"
  real_git=$(command -v git)
  cat > "$shim_dir/git" <<'EOF'
#!/usr/bin/env bash
if [ "${1:-}" = "rev-parse" ]; then
  printf '%s\n' "$CR_REPO"
  exit 0
fi
exec "$REAL_GIT" "$@"
EOF
  chmod +x "$shim_dir/git"
  out=$(cd "$d" && CR_REPO="$cr_repo" REAL_GIT="$real_git" PATH="$shim_dir:$PATH" dotnet Scripts/BannedPackages.cs 2>&1)
  got=$?
  if [ "$got" = 0 ] && grep -qF -- "banned-packages: ok" <<<"$out"; then
    echo "ok   repo directory ending in CR passes on POSIX"
  else
    echo "FAIL repo directory ending in CR passes on POSIX: exit $got (want 0), output: $out"
    failures=$((failures + 1))
  fi
fi

d=$(new_repo projectref-update-attr)
printf '<Project><ItemGroup><ProjectReference Update="hidden.xml" /></ItemGroup></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/hidden.xml"
expect '<ProjectReference Update="hidden.xml" /> followed' "$d" 1 "hidden.xml:2: banned package FluentAssertions"

d=$(new_repo projectref-symlink)
printf '<Project><ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup></Project>\n' > "$root/outside-projref.xml"
ln -s "$root/outside-projref.xml" "$d/link.xml"
printf '<Project><ItemGroup><ProjectReference Include="link.xml" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect '<ProjectReference Include="link.xml" /> rejects symlink' "$d" 2 "A.csproj:1: referenced path is a symlink"

d=$(new_repo projectref-git-dir)
printf '<Project><ItemGroup><ProjectReference Include="sub/.git/config" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect '<ProjectReference Include="sub/.git/config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo projectref-nul-escape)
printf '<Project><ItemGroup><ProjectReference Include="a%%00b.xml" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect '<ProjectReference Include="a%00b.xml" /> rejected' "$d" 2 "A.csproj:1: referenced path is invalid"

d=$(new_repo projectref-cycle)
printf '<Project><ItemGroup><ProjectReference Include="b.xml" /></ItemGroup></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="JsonPointer.Net" Version="6.0.0" /><ProjectReference Include="A.csproj" /></ItemGroup>\n</Project>\n' > "$d/b.xml"
expect 'cyclic <ProjectReference> terminates and reports hit' "$d" 1 "b.xml:2: banned package JsonPointer.Net"

d=$(new_repo projectref-escaped-semicolon)
printf '<Project><ItemGroup><ProjectReference Include="a%%3Bb.xml" /></ItemGroup></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="JsonSchema.Net" Version="9.0.0" /></ItemGroup>\n</Project>\n' > "$d/a;b.xml"
expect '<ProjectReference Include="a%3Bb.xml" /> follows literal semicolon filename' "$d" 1 "a;b.xml:2: banned package JsonSchema.Net"

d=$(new_repo projectref-whitespace-padded)
printf '<Project><ItemGroup><ProjectReference Include="  a.xml ; b.xml  " /></ItemGroup></Project>\n' > "$d/A.csproj"
printf '<Project></Project>\n' > "$d/a.xml"
printf '<Project>\n  <ItemGroup><PackageReference Include="Json.More.Net" Version="2.0.0" /></ItemGroup>\n</Project>\n' > "$d/b.xml"
expect '<ProjectReference Include="  a.xml ; b.xml  " /> follows padded tokens' "$d" 1 "b.xml:2: banned package Json.More.Net"

d=$(new_repo projectref-mixed-dynamic-literal)
printf '<Project><ItemGroup><ProjectReference Include="$(Other);hidden.xml" /></ItemGroup></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/hidden.xml"
expect '<ProjectReference Include="$(Other);hidden.xml" /> follows literal token' "$d" 1 "hidden.xml:2: banned package FluentAssertions"

d=$(new_repo projectref-fanin-first-escapes)
mkdir -p "$d/shared" "$d/sub"
printf '<Project><Import Project="shared/common.props" /></Project>\n' > "$d/A.csproj"
printf '<Project><Import Project="../shared/common.props" /></Project>\n' > "$d/sub/B.csproj"
printf '<Project><ItemGroup><ProjectReference Include="../dep.xml" /></ItemGroup></Project>\n' > "$d/shared/common.props"
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/dep.xml"
out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] \
  && grep -qF -- "shared/common.props:1: referenced path escapes repository root or targets .git" <<<"$out" \
  && grep -qF -- "dep.xml:2: banned package FluentAssertions" <<<"$out" \
  && grep -qFx -- "banned-packages: 1 hit(s), 1 file(s) not read" <<<"$out"; then
  echo "ok   <ProjectReference> fan-in replay scans valid second importer after first escapes"
else
  echo "FAIL <ProjectReference> fan-in replay scans valid second importer after first escapes: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo tracked-dotdot-escape-shim)
shim_dir="$root/shim-git-dotdot"
mkdir -p "$shim_dir"
real_git=$(command -v git)
cat > "$shim_dir/git" <<'EOF'
#!/usr/bin/env bash
if [ "${1:-}" = "ls-files" ]; then
  printf '100644 0000000000000000000000000000000000000000 0\t../outside.csproj\0'
  exit 0
fi
exec "$REAL_GIT" "$@"
EOF
chmod +x "$shim_dir/git"
out=$(cd "$d" && REAL_GIT="$real_git" PATH="$shim_dir:$PATH" dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "../outside.csproj: path escapes repository root or targets .git" <<<"$out"; then
  echo "ok   tracked ../outside.csproj rejected via HasUnsafeTrackedPath"
else
  echo "FAIL tracked ../outside.csproj rejected via HasUnsafeTrackedPath: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo tracked-rooted-path-shim)
shim_dir="$root/shim-git-rooted"
mkdir -p "$shim_dir"
real_git=$(command -v git)
cat > "$shim_dir/git" <<'EOF'
#!/usr/bin/env bash
if [ "${1:-}" = "ls-files" ]; then
  printf '100644 0000000000000000000000000000000000000000 0\t/outside.csproj\0'
  exit 0
fi
exec "$REAL_GIT" "$@"
EOF
chmod +x "$shim_dir/git"
out=$(cd "$d" && REAL_GIT="$real_git" PATH="$shim_dir:$PATH" dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "/outside.csproj: path escapes repository root or targets .git" <<<"$out"; then
  echo "ok   tracked /outside.csproj rejected via HasUnsafeTrackedPath"
else
  echo "FAIL tracked /outside.csproj rejected via HasUnsafeTrackedPath: exit $got (want 2), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo tracked-scannable-git-symlink-single-diag)
(
  cd "$d" \
  && git add Scripts/BannedPackages.cs \
  && blob=$(printf '../outside.csproj' | git hash-object -w --stdin) \
  && git -c core.protectNTFS=false update-index --add --cacheinfo "120000,$blob,GIT~1/A.csproj"
)
out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
diag_count=$(grep -cF -- "GIT~1/A.csproj:" <<<"$out" || true)
if [ "$got" = 2 ] && grep -qF -- "GIT~1/A.csproj: path escapes repository root or targets .git" <<<"$out" && [ "$diag_count" = 1 ]; then
  echo "ok   tracked scannable symlink GIT~1/A.csproj emits single diagnostic"
else
  echo "FAIL tracked scannable symlink GIT~1/A.csproj emits single diagnostic: exit $got (want 2), diag_count=$diag_count, output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo import-hfs-bidi-git)
printf '<Project><Import Project="sub/.g&#x202E;it/config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="sub/.g&#x202E;it/config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo import-hfs-deprecated-format-git)
printf '<Project><Import Project="sub/.g&#x206A;it/config" /></Project>\n' > "$d/A.csproj"
expect '<Import Project="sub/.g&#x206A;it/config" /> rejected' "$d" 2 "A.csproj:1: referenced path escapes repository root or targets .git"

d=$(new_repo tracked-hfs-git-alias)
if ! python3 -c '
import subprocess, sys
d = sys.argv[1]
subprocess.run(["git", "-C", d, "add", "Scripts/BannedPackages.cs"], check=True)
blob = subprocess.check_output(["git", "-C", d, "hash-object", "-w", "--stdin"], input=b"<Project></Project>\n").strip()
path = ".g\u200cit/A.csproj".encode("utf-8")
subprocess.run(["git", "-C", d, "-c", "core.protectHFS=false", "update-index", "--add", "--cacheinfo", b"100644," + blob + b"," + path], check=True)
' "$d"; then
  echo "FAIL tracked HFS+ .git alias rejected: python3 fixture generation failed"
  failures=$((failures + 1))
else
  out=$(cd "$d" && dotnet Scripts/BannedPackages.cs 2>&1)
  got=$?
  if [ "$got" = 2 ] && grep -qF -- "path escapes repository root or targets .git" <<<"$out"; then
    echo "ok   tracked HFS+ .git alias rejected"
  else
    echo "FAIL tracked HFS+ .git alias rejected: exit $got (want 2), output: $out"
    failures=$((failures + 1))
  fi
fi

d=$(new_repo clean-hfs-non-ignorable-boundary)
if ! python3 -c '
import os, sys
d = sys.argv[1]
for sub in (".g\u200bit", ".g\u200cits"):
    p = os.path.join(d, "sub", sub)
    os.makedirs(p, exist_ok=True)
    with open(os.path.join(p, "ok.xml"), "w", encoding="utf-8") as f:
        f.write("<Project></Project>\n")
with open(os.path.join(d, "A.csproj"), "w", encoding="utf-8") as f:
    f.write("<Project><Import Project=\"sub/.g&#x200B;it/ok.xml\" /><Import Project=\"sub/.g&#x200C;its/ok.xml\" /></Project>\n")
' "$d"; then
  echo "FAIL non-ignorable HFS+ boundary names allowed: python3 fixture generation failed"
  failures=$((failures + 1))
else
  expect "non-ignorable HFS+ boundary names allowed" "$d" 0 "banned-packages: ok"
fi

d=$(new_repo import-semicolon-list)
printf '<Project><Import Project="a.props;hidden.xml" /></Project>\n' > "$d/A.csproj"
printf '<Project></Project>\n' > "$d/a.props"
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/hidden.xml"
expect '<Import Project="a.props;hidden.xml" /> follows semicolon list' "$d" 1 "hidden.xml:2: banned package FluentAssertions"

d=$(new_repo import-escaped-semicolon)
printf '<Project><Import Project="a%%3Bb.xml" /></Project>\n' > "$d/A.csproj"
printf '<Project>\n  <ItemGroup><PackageReference Include="JsonSchema.Net" Version="9.0.0" /></ItemGroup>\n</Project>\n' > "$d/a;b.xml"
expect '<Import Project="a%3Bb.xml" /> follows literal semicolon filename' "$d" 1 "a;b.xml:2: banned package JsonSchema.Net"

d=$(new_repo sdk-import-semicolon-escape)
printf '<Project><Import Sdk="SomeSdk" Project="ok.props;../evil.props" /></Project>\n' > "$d/A.csproj"
expect '<Import Sdk="SomeSdk" Project="ok.props;../evil.props" /> rejects escaping token' "$d" 2 "A.csproj:1: SDK import project path must not be rooted or contain '..'"

d=$(new_repo fileapp-spaces-after-hashcolon)
printf '#:   package FluentAssertions@8.0.0\n' > "$d/app.cs"
expect "file-based app #:   package detected" "$d" 1 "app.cs:1: banned package FluentAssertions"

d=$(new_repo fileapp-tab-after-hashcolon-sdk)
printf '#:\tsdk FluentAssertions.Sdk@1.0.0\n' > "$d/app.cs"
expect "file-based app #:<tab>sdk detected" "$d" 1 "app.cs:1: banned package FluentAssertions.Sdk"

d=$(new_repo fileapp-quoted-package-directive)
printf '#: package "FluentAssertions"@8.0.0\n' > "$d/app.cs"
out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 1 ] && grep -qFx -- "app.cs:1: banned package FluentAssertions" <<<"$out"; then
  echo 'ok   file-based app #: package "FluentAssertions"@8.0.0 detected'
else
  echo "FAIL file-based app #: package \"FluentAssertions\"@8.0.0 detected: exit $got (want 1), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo git-cwd-stub-ignored)
marker_file="$root/cwd-git-executed.marker"
rm -f "$marker_file"
cat > "$d/git" <<'EOF'
#!/usr/bin/env bash
touch "$MARKER_FILE"
exit 1
EOF
chmod +x "$d/git"
printf '<Project><ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup></Project>\n' > "$d/A.csproj"
git -C "$d" add -A
out=$(cd "$d" && MARKER_FILE="$marker_file" PATH=".:$PATH" dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 1 ] && grep -qF -- "A.csproj:1: banned package FluentAssertions" <<<"$out" && [ ! -e "$marker_file" ]; then
  echo "ok   tracked ./git stub at repo root is never executed"
else
  echo "FAIL tracked ./git stub at repo root is never executed: exit $got (want 1), marker_exists=$([ -e "$marker_file" ] && echo 1 || echo 0), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo fileapp-hex-escaped-package)
printf '#:package %%46luentAssertions@8.0.0\n' > "$d/app.cs"
expect "file-based app #:package %46luentAssertions decoded" "$d" 1 "app.cs:1: banned package FluentAssertions"

d=$(new_repo fileapp-hex-escaped-sdk)
printf '#:sdk %%46luentAssertions.Sdk@1.0.0\n' > "$d/app.cs"
expect "file-based app #:sdk %46luentAssertions.Sdk decoded" "$d" 1 "app.cs:1: banned package FluentAssertions.Sdk"

d=$(new_repo fileapp-quoted-leading-space-package)
printf '#:package " FluentAssertions"@8.0.0\n' > "$d/app.cs"
out=$(cd "$d" && git add -A && dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 1 ] && grep -qFx -- "app.cs:1: banned package FluentAssertions" <<<"$out"; then
  echo 'ok   file-based app #:package " FluentAssertions"@8.0.0 detected'
else
  echo "FAIL file-based app #:package \" FluentAssertions\"@8.0.0 detected: exit $got (want 1), output: $out"
  failures=$((failures + 1))
fi

d=$(new_repo tracked-backslash-packages-config)
printf '<packages>\n  <package id="FluentAssertions" version="8.0.0" />\n</packages>\n' > "$d/sub\\packages.config"
expect 'tracked sub\packages.config classified and scanned' "$d" 1 'sub\packages.config:2: banned package FluentAssertions'

d=$(new_repo tracked-drive-packages-config)
printf '<packages><package id="TUnit" version="1.0.0" /></packages>\n' > "$d/C:packages.config"
expect "tracked C:packages.config rejected as unsafe path" "$d" 2 "C:packages.config: path escapes repository root or targets .git"

d=$(new_repo tracked-ads-csproj)
printf '<Project><ItemGroup><PackageReference Include="TUnit" Version="1.0.0" /></ItemGroup></Project>\n' > "$d/A.csproj::\$DATA"
expect 'tracked A.csproj::$DATA rejected as unsafe path' "$d" 2 'A.csproj::$DATA: path escapes repository root or targets .git'

d=$(new_repo tracked-trailing-dot-props)
printf '<Project>\n  <ItemGroup><PackageReference Include="FluentAssertions" Version="8.0.0" /></ItemGroup>\n</Project>\n' > "$d/Directory.Build.props."
expect "tracked Directory.Build.props. classified and scanned" "$d" 1 "Directory.Build.props.:2: banned package FluentAssertions"

d=$(new_repo tracked-trailing-space-packages-config)
printf '<packages>\n  <package id="JsonSchema.Net" version="9.0.0" />\n</packages>\n' > "$d/packages.config "
expect "tracked 'packages.config ' classified and scanned" "$d" 1 "packages.config :2: banned package JsonSchema.Net"

d=$(new_repo clean)
printf '<Project><ItemGroup><PackageReference Include="TUnit" Version="1" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "a clean repository" "$d" 0 "banned-packages: ok"

d="$root/notgit"
mkdir -p "$d/Scripts" && cp "$script" "$d/Scripts/BannedPackages.cs"
out=$(cd "$d" && GIT_CEILING_DIRECTORIES="$root" dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -qF -- "run this inside a git repository" <<<"$out"; then echo "ok   outside a git repository"; else echo "FAIL outside a git repository: exit $got, output: $out"; failures=$((failures + 1)); fi

echo "selftest: $failures failure(s)"
[ "$failures" = 0 ]
