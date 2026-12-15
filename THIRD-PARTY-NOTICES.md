# Third-party notices

This repository's own code is under the MIT license in `LICENSE`. It holds, or builds from, these of
others'. A built package's notices are `bridge/package/THIRD-PARTY-NOTICES.md`, which goes into it.

## RynthCore and RynthSuite

- **What:** the patches in `bridge/patches` are changes to RynthCore's source, and carry the lines of
  it they change. `bridge/faces/carried.txt` and `boundary.txt` list RynthCore's files, types and
  members by name. Everything else of RynthCore and RynthSuite is fetched at build time into
  `third_party/`, which is never committed: the headless host the sidecar builds on, the engine files
  the panels are compiled from, and three RynthSort files the tests' stand-in compiles.
- **Source:** https://github.com/tombohar/RynthCore and https://github.com/tombohar/RynthSuite, at the
  releases `pins` names.
- **License:** MIT. RynthCore: Copyright (c) 2026 Tom Bohar. RynthSuite: Copyright (c) 2025 tombohar.
  The text is the MIT license in `LICENSE`, with those holders' names.

## RynthLink

- **What:** `rynthlink/vendor/RynthLink/RynthLinkClient.cs`, RynthLink's C# link client, unchanged but for
  its line endings (`rynthlink/vendor/RynthLink/SOURCE` says from where, at which commit).
- **Source:** https://github.com/tombohar/RynthLink
- **License:** MIT, Copyright (c) 2026 Tom Bohar, in `rynthlink/vendor/RynthLink/LICENSE`.

## Packages fetched at build time

From NuGet: ImGui.NET (MIT) for the sidecar and the panels; Roslyn (Microsoft.CodeAnalysis.CSharp,
MIT) and Tomlyn (BSD-2-Clause) for the panels' generator; xunit (Apache-2.0) and the .NET test SDK
(MIT) for the tests. Only ImGui.NET goes into a package; none is kept here.
