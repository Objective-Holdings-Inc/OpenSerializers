# Third-party notices

Material in this repository that another owner licenses. It keeps its own license and is not licensed under
`LICENSE.md`. The Roslyn section is also packed in the `OpenSerializers.Json` package (`src/OpenSerializers.Json/THIRD-
PARTY-NOTICES.md`).

## Roslyn (Microsoft.CodeAnalysis)

- Files in the package: `tasks/net10.0/Microsoft.CodeAnalysis.dll` and `tasks/net10.0/Microsoft.CodeAnalysis.CSharp.dll`
- Packages: `Microsoft.CodeAnalysis.Common` and `Microsoft.CodeAnalysis.CSharp`, version `5.9.0`
- Source: <https://github.com/dotnet/roslyn>
- Owner: Microsoft Corporation (package metadata of both packages)
- License: MIT (declared in the metadata of both packages as the SPDX expression `MIT`). The text below is the one in
  `ThirdPartyNotices.rtf` of the `Microsoft.CodeAnalysis.Common` 5.9.0 package, section ".NET Compiler Platform".

```text
The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Agent process skills (vendored)

- Paths: `.agents/skills/<name>/` for each of the following, and the symlink `.claude/skills` that points to the same
  folder: `ask-matt`, `code-review`, `codebase-design`, `diagnosing-bugs`, `domain-modeling`, `grill-me`,
  `grill-with-docs`, `grilling`, `handoff`, `implement`, `improve-codebase-architecture`, `prototype`, `research`,
  `setup-matt-pocock-skills`, `tdd`, `teach`, `to-questionnaire`, `to-spec`, `to-tickets`, `triage`, `wait-what`,
  `wayfinder`, `wizard`, `writing-for-agents`
- Source: <https://github.com/mattpocock/skills> at commit `abeeaf95660ba9e8b7c753eb38f441ca707a8823`
  (`skills-lock.json` records the source and commit of each)
- The files are byte-identical to the upstream files at that commit.
- Copyright: Copyright (c) 2026 Matt Pocock
- License: MIT. These files are not licensed under `LICENSE.md`, carry no file header of the Objective Holdings license,
  and are not part of any package. The upstream license text follows.

```text
MIT License

Copyright (c) 2026 Matt Pocock

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
