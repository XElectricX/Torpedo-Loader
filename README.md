# Torpedo Loader (`v1`)

An unofficial mod loader and C# Mod SDK for **Torpedia**.

---

## Installing (Players — Windows)

1. Download **`TorpedoLoader-Installer.exe`** from **Releases** and run it.
2. Confirm your Torpedia game folder (or click **Browse...**).
3. Choose a launch mode:
   - **Standalone (Recommended):** Adds `TorpediaModded.exe` and leaves the original `Torpedia.exe` untouched.
   - **Ahwoo Integration:** Makes the **Play** button in Ahwoo launch Torpedia with mods automatically (safely backs up `Torpedia.exe` and recovers after game updates).
4. Click **Install**. Run a newer installer to update, or click **Uninstall** to return to vanilla (your saves and mods are never touched).

> **Note:** `TorpedoLoader-Installer.exe` and `TorpediaModded.exe` are native Windows programs, so they only run on Windows (or via Wine/Proton). The mod loader itself (`TorpediaModLoader.dll` + `0Harmony.dll`) is cross-platform `.NET` and works on Linux and macOS using the manual steps below.

### Installing (Linux & macOS)

1. Download the manual loader archive from **Releases** (or copy `TorpediaModLoader.dll`, `0Harmony.dll`, and `0Harmony.LICENSE.txt` from a build) into a `ModLoader` folder inside your Torpedia game directory:
   ```text
   <TorpediaGameDir>/ModLoader/
   ├── TorpediaModLoader.dll
   ├── 0Harmony.dll
   └── 0Harmony.LICENSE.txt
   ```
2. Launch Torpedia using **either** method:
   - **Option A — Torpedia Modding Terminal (Recommended):** Click **Launch Torpedia** in Torpedia Modding Terminal. It automatically detects `ModLoader/TorpediaModLoader.dll` and sets the required launch variables for you.
   - **Option B — Terminal / Launch Script:**
     ```bash
     DOTNET_ReadyToRun=0 DOTNET_STARTUP_HOOKS="/path/to/Torpedia/ModLoader/TorpediaModLoader.dll" ./Torpedia
     ```

**Why is it set up like this?**
- `DOTNET_STARTUP_HOOKS` tells .NET to load `TorpediaModLoader.dll` right before Torpedia starts, without modifying any game files on disk.
- `DOTNET_ReadyToRun=0` tells .NET to compile game methods into writable memory so Harmony can attach mod patches at runtime.
- On Windows, `TorpediaModded.exe` simply sets those two environment variables automatically; on Linux/macOS, **Torpedia Modding Terminal** or your launch command does the exact same thing.

---

## Developer Documentation

- **[MOD_SDK_GUIDE.md](MOD_SDK_GUIDE.md)** — Full C# mod authoring guide (lifecycle hooks, Harmony patching, console commands, cross-mod dependencies, debugging).
- **[TORPEDIA_MODDING_GUIDE.md](TORPEDIA_MODDING_GUIDE.md)** — Reference for Torpedia's built-in XML/TOML mod system.

### Companion Projects
- **Easy Orders** (separate repo) — Example QoL C# mod built with `Torpedia.ModSdk`.
- **Torpedia Modding Terminal** (separate repo) — Cross-platform Avalonia 11 mod manager.

### Architecture Overview
1. **Zero-Touch CoreCLR Bootstrapping (`DOTNET_STARTUP_HOOKS` + `DOTNET_ReadyToRun=0`)**:
   - `TorpediaModLoader.dll` runs `StartupHook.Initialize()` before `Program.<Main>$()`, ignoring non-game child processes.
   - `DOTNET_ReadyToRun=0` forces CoreCLR to JIT Torpedia's single-file ReadyToRun methods into writable pages for **Harmony `2.4.3` (`net10.0`)** detouring.
2. **Native `ModSystem` Integration**:
   - Reads active mods directly from `GameBoot.Content.Mods`, respecting `ModManifest.toml` enabled flags, load order, and version constraints.
   - Discovers and loads `Assemblies/*.dll` in load order and resolves managed and native cross-mod dependencies (`.dll`, `.so`, `.dylib`).
3. **Public Mod SDK (`Torpedia.ModLoader`)**:
   - Subclass `TorpediaMod` (or implement `ITorpediaMod`) for automatic `[HarmonyPatch]` discovery, `OnLoad()` / `OnGameLoaded()`, scoped `ModLogger`, `ModMetadata`, and `Context.RegisterConsoleCommand(...)`.
4. **Per-Mod Error Isolation**:
   - Catches unhandled exceptions per mod, rolls back that mod's Harmony patches (`Harmony.UnpatchAll`), unregisters its console commands, and reports a native `ModFailure` in Torpedia's built-in **Mods Failed to Load** popup.
5. **Single-File Win32 Installer (`TorpedoLoader-Installer.exe`)**:
   - Pure native Win32 C executable embedding `TorpediaModded.exe`, `TorpediaModLoader.dll`, `0Harmony.dll`, and `0Harmony.LICENSE.txt` as `RCDATA` (~2.6 MB, zero external dependencies).

### Building from Source
1. Extract Torpedia's bundled assemblies from your local game copy:
   ```powershell
   python tools/extract_bundle.py --exe "C:\path\to\Torpedia\Torpedia.exe" --out "extracted"
   ```
2. Build `TorpediaModLoader.dll`, `TorpediaModded.exe`, and `dist\TorpedoLoader-Installer.exe` (Windows + Visual Studio 2022 C++ Build Tools + .NET 8 SDK + .NET 10 runtime):
   ```powershell
   .\tools\build_and_deploy.ps1
   # Or also deploy to a game folder:
   .\tools\build_and_deploy.ps1 -GameDir "C:\path\to\Torpedia"
   ```
3. Scaffold & build a new C# mod:
   ```powershell
   python tools/new_mod.py --id my_first_code_mod --name "My First Code Mod" --author "YourName"
   dotnet build "mods\my_first_code_mod" -c Release -p:DeployMod=true
   ```
4. Automated verification:
   ```powershell
   python tools/test_installer.py
   python tools/test_launch.py --game-dir "C:\path\to\Torpedia" --use-launcher --timeout 30
   python tools/test_stage2.py --game-dir "C:\path\to\Torpedia"
   ```

### In-Game Console Commands (`\`)
- `codemods` — lists loaded and failed C# code mods with assembly, entrypoint, and Harmony patch counts.
- `modinfo <mod_id>` — prints mod details including code-loader status.
- `version` — prints game version alongside **Torpedo Loader** version and active code-mod summary.

### Repository Layout
```text
Torpedo-Loader/
├── sdk/
│   ├── Torpedia.ModSdk.props        # MSBuild properties & cross-OS .NET 10 runtime discovery
│   └── Torpedia.ModSdk.targets      # Engine references, staging & -p:DeployMod=true target
├── lib/net10.0/                     # Lib.Harmony 2.4.3 assembly, XML docs & MIT license
├── src/
│   ├── TorpediaModLoader/           # CoreCLR StartupHook, discovery, console bridge & Mod SDK
│   ├── TorpediaLauncher/            # Native Win32 launcher (TorpediaModded.c)
│   └── TorpedoLoaderInstaller/      # Single-file Win32 GUI installer (TorpedoLoader-Installer.exe)
├── examples/hello_code_mod/         # Working example mod ([HarmonyPatch] + console command)
├── tools/                           # extract_bundle.py, new_mod.py, build_and_deploy.ps1, tests, IlInspector
├── MOD_SDK_GUIDE.md
├── TORPEDIA_MODDING_GUIDE.md
├── THIRD_PARTY_NOTICES.md
└── LICENSE                          # PolyForm Noncommercial License 1.0.0
```

---

## License

Licensed under the [PolyForm Noncommercial License 1.0.0](LICENSE).
Third-party component notices are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
