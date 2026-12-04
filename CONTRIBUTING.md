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
6. Behaviour shared with the OpenTransport repositories (the strict wire codec) is agreed there
   first. This package is the STJ root emitter only.
7. Reviews are done by maintainers and their review agents; there is no automated review bot.
   A change merges after local gates are green and the review ledger approves it.
8. Licence: MIT. By contributing you agree your contribution is MIT-licensed.
