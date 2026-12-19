# Third-Party Notices

Torpedo Loader ships the following third-party open-source component. All required copyright notices and license texts are included below and distributed alongside release binaries.

## Lib.Harmony (`2.4.3`)
- Website: https://github.com/pardeike/Harmony
- License: MIT License
- Copyright (c) 2017 Andreas Pardeike
- Verbatim license file: [`lib/net10.0/0Harmony.LICENSE.txt`](lib/net10.0/0Harmony.LICENSE.txt) (embedded inside `TorpedoLoader-Installer.exe` and copied to `ModLoader\0Harmony.LICENSE.txt` on install).

### Libraries merged inside `0Harmony.dll`
The official `Lib.Harmony` NuGet package is a dependency-merged single assembly that embeds the following MIT-licensed libraries:

- **MonoMod** (`MonoMod.Backports`, `MonoMod.Cil`, `MonoMod.Core`, `MonoMod.ILHelpers`, `MonoMod.Iced`, `MonoMod.Logs`, `MonoMod.ModInterop`, `MonoMod.SourceGen`, `MonoMod.Utils`)
  - Website: https://github.com/MonoMod/MonoMod
  - License: MIT License
  - Copyright (c) 2015 - 2020 0x0ade
- **Mono.Cecil**
  - Website: https://github.com/jbevain/cecil
  - License: MIT License
  - Copyright (c) 2008 - 2015 Jb Evain
  - Copyright (c) 2008 - 2011 Novell, Inc.
- **Iced** (`Iced.Intel`)
  - Website: https://github.com/icedland/iced
  - License: MIT License
  - Copyright (C) 2018-present iced project and contributors

---

## Standard MIT License Text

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
