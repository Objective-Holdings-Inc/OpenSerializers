# Contributing to OpenSerializers

1. Read `AGENTS.md` (the binding contract), `CONTEXT.md` (vocabulary) and `DESIGN-LOCK.md`
   (decisions that change only with the owner's say-so).
2. Build and test: `dotnet tool restore`, `dotnet csharpier check .`, `dotnet build`, `dotnet test`.
3. Public API changes update `PublicAPI.Unshipped.txt` in the same change. `OSJ` ids are
   MSBuild/task diagnostics, not Roslyn analyzer releases.
4. Set `git config user.email noreply@objective.holdings` in your clone before the first commit;
   no personal address appears in a commit or a file.
5. Product, tenant and personal names never appear in files or commit messages: set
   `OS_BANNED_TERMS` to the maintainers' pattern and run `dotnet Scripts/BannedTerms.cs`.
   No commercial or community-licensed test dependencies (FluentAssertions is one):
   `dotnet Scripts/BannedPackages.cs` refuses a banned package id, or an id that starts with one
   (needs no pattern; CI always runs it). It reads each tracked `*.csproj`, `*.fsproj`,
   `*.vbproj`, `*.props`, `*.targets` and `packages.lock.json` as a whole, and the `#:package`
   lines of tracked `*.cs`, so a reference split over several lines, an `Include="a;b"` list,
   either quote style and a lock key are all found. Also banned (owner decision of 2026-12-06,
   spec issue OpenTransport-archive#87): `JsonSchema.Net`, `JsonPointer.Net` and `Json.More.Net`.
   `Scripts/banned-packages-selftest.sh` checks the gate itself in throwaway git repositories: each
   banned id and form prints `file:line: banned package <id>` and exits 1; a clean repository exits
   0; outside a git repository it exits 2.
6. Behaviour shared with the OpenTransport repositories (the strict wire codec) is agreed there
   first. This package is the STJ root emitter only.
7. Reviews are done by maintainers and their review agents; there is no automated review bot.
   A change merges after local gates are green and the review ledger approves it; findings are
   fixed in the change (`AGENTS.md`, "Findings are fixed, not deferred").
8. Licence: MIT. By contributing you agree your contribution is MIT-licensed.
