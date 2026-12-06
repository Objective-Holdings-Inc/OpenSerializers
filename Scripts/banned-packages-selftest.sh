#!/usr/bin/env bash
# Self-check of Scripts/BannedPackages.cs. It builds throwaway git repositories under a temporary folder, one per
# case, runs the gate in each and checks its exit code and its file:line output: every banned id is a hit (exit 1),
# a clean repository passes (exit 0) and a folder that is not a git repository is a usage error (exit 2).
# Usage: Scripts/banned-packages-selftest.sh     exit 0 when every case holds.
set -u
script="$(cd "$(dirname "$0")" && pwd)/BannedPackages.cs"
root=$(mktemp -d)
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
  if [ "$got" != "$want" ] || ! grep -q -- "$match" <<<"$out"; then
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

d=$(new_repo clean)
printf '<Project><ItemGroup><PackageReference Include="TUnit" Version="1" /></ItemGroup></Project>\n' > "$d/A.csproj"
expect "a clean repository" "$d" 0 "banned-packages: ok"

d="$root/notgit"
mkdir -p "$d/Scripts" && cp "$script" "$d/Scripts/BannedPackages.cs"
out=$(cd "$d" && GIT_CEILING_DIRECTORIES="$root" dotnet Scripts/BannedPackages.cs 2>&1)
got=$?
if [ "$got" = 2 ] && grep -q "git ls-files failed" <<<"$out"; then echo "ok   outside a git repository"; else echo "FAIL outside a git repository: exit $got, output: $out"; failures=$((failures + 1)); fi

echo "selftest: $failures failure(s)"
[ "$failures" = 0 ]
