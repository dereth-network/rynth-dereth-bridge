# Third-party notices

This package's own code is under the MIT license in `LICENSE`. It carries the following material of others: in
`rynth-dereth-bridge.exe` (the launcher) and in `sidecar.zip` (the sidecar, a self-contained .NET program). The license texts
not reproduced here are in the `licenses` folder.

## RynthCore

- **What:** RynthCore's headless host (`RynthCore.Headless`, `RynthCore.Geometry`, `RynthCore.PluginSdk`) with this
  project's changes. Also the source files of RynthCore's engine that the panels (`RynthCore.Faces`) are compiled from.
- **Source:** https://github.com/tombohar/RynthCore, release @RYNTH@, with the patches in this plugin's own repository.
- **License:** MIT, reproduced below.

```
MIT License

Copyright (c) 2026 Tom Bohar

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

RynthCore's own third-party notices apply to what of it is carried here:

- **Phosphor Icons** (`Phosphor.ttf`, embedded in `RynthCore.Faces.dll`): MIT, Copyright (c) 2020-2021 Phosphor Icons.
  The license is in `licenses/Phosphor.LICENSE`.
- **Barlow Semi Condensed** (SemiBold and Bold, embedded in `RynthCore.Faces.dll`): SIL Open Font License 1.1, Copyright
  2017 The Barlow Project Authors (https://github.com/jpt/barlow). Bundled unmodified; the license is in
  `licenses/Barlow.LICENSE`.
- **Chorizite DatReaderWriter**, the format reference for RynthCore's dat readers: MIT, Copyright 2024 ACClientLib. The
  code is RynthCore's own; the notice is kept as RynthCore keeps it.

## ImGui.NET, cimgui and Dear ImGui

- **What:** `ImGui.NET.dll`, and `cimgui.dll`, its native build of cimgui and Dear ImGui (ImGui.NET 1.91.6.1, from
  NuGet).
- **Sources:**
  - https://github.com/ImGuiNET/ImGui.NET
  - https://github.com/cimgui/cimgui
  - https://github.com/ocornut/imgui
- **Licenses:** each MIT:
  - Copyright (c) 2017 Eric Mellino and ImGui.NET contributors;
  - Copyright (c) 2015 Stephan Dilly;
  - Copyright (c) 2014-2024 Omar Cornut.

  The MIT text is as above, with each holder's name.

## .NET

- **What:** the .NET runtime and libraries (Microsoft.NETCore.App @DOTNET@, win-x86) and the program host, carried
  whole in the self-contained sidecar.
- **Source:** https://github.com/dotnet/runtime
- **License:** MIT, Copyright (c) .NET Foundation and Contributors. The license is `licenses/dotnet-LICENSE.TXT`; the
  runtime's own third-party notices are `licenses/dotnet-THIRD-PARTY-NOTICES.TXT`.

## The Rust standard library

- **What:** the standard library, compiled into `rynth-dereth-bridge.exe`.
- **Source:** https://github.com/rust-lang/rust
- **License:** MIT or Apache-2.0, at your choice; Copyright (c) The Rust Project Contributors. The MIT text is as above,
  with that holder's name.

The launcher also carries Microsoft's C runtime, linked statically, which Microsoft's Visual Studio license permits to
be redistributed so.
