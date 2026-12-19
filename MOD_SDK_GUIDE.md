# Torpedo Loader — C# Mod SDK & Authoring Guide

Complete reference for creating, compiling, deploying, and debugging C# code mods for **Torpedia** using **Torpedo Loader (`v1`)** and **`Torpedia.ModSdk`**.

---

## 1. How C# Code Mods Integrate with Torpedia

**Torpedo Loader** (`TorpediaModLoader.dll`) piggybacks directly on Torpedia's built-in `ModSystem` (`mod.toml` + `ModManifest.toml` + in-game **Mods** UI):

- **Single unified mod folder**: A mod in `%USERPROFILE%\Documents\My Games\Torpedia\Mods\<mod_id>\` can contain:
  - Only XML `<Defs>` & assets (pure data mod),
  - Only C# assemblies under `Assemblies\*.dll` (`assets = []` in `mod.toml`), or
  - **Both** XML `<Defs>` and C# `Assemblies\*.dll` together.
- **Load order & enabled state respected**: Only mods marked `enabled = true` in `ModManifest.toml` (and passing Torpedia's `mod.toml` / relation / XML checks) have their `Assemblies\*.dll` loaded, in the **exact load order** configured in the in-game **Mods** menu.
- **Vanilla safe**: If a player launches vanilla `Torpedia.exe` without the mod loader, Torpedia simply ignores the `Assemblies\` folder.

### Standard Code Mod Folder Layout
```text
%USERPROFILE%\Documents\My Games\Torpedia\Mods\my_cool_mod\
├── mod.toml
├── preview.png                  # (optional)
├── Data\                        # (optional XML <Defs>, textures, audio, shaders)
└── Assemblies\
    └── MyCoolMod.dll            # Compiled C# mod assembly
```

---

## 2. Quick Start: Scaffold & Build a New C# Mod

### Step 1: Ensure Reference Assemblies & Loader Are Built
```powershell
python tools/extract_bundle.py --exe "Torpedia\Torpedia.exe" --out "extracted"
.\tools\build_and_deploy.ps1 -GameDir ".\Torpedia"
```

### Step 2: Scaffold a Mod Project
```powershell
python tools/new_mod.py --id my_cool_mod --name "My Cool Mod" --author "YourName"
```
This generates `mods/my_cool_mod/`:
- `mod.toml` — pre-validated Torpedia manifest (`id`, `name`, `version`, `required_game_version`).
- `MyCoolMod.csproj` — minimal project importing `sdk\Torpedia.ModSdk.props` and `sdk\Torpedia.ModSdk.targets`.
- `MyCoolModMod.cs` — entrypoint inheriting `TorpediaMod`.

### Step 3: Build, Stage & Deploy
- **Build & stage** into `dist\my_cool_mod\`:
  ```powershell
  dotnet build "mods\my_cool_mod" -c Release
  ```
- **Build & deploy directly** into `%USERPROFILE%\Documents\My Games\Torpedia\Mods\my_cool_mod\`:
  ```powershell
  dotnet build "mods\my_cool_mod" -c Release -p:DeployMod=true
  ```
  *(You can override the destination folder via `-p:TorpediaModsDir="C:\Path\To\Mods"`.)*

### Step 4: Enable in Torpedia
Launch `TorpediaModded.exe`, open **Mods** on the Main Menu, enable **My Cool Mod**, and click **Restart** (or set `enabled = true` in `%USERPROFILE%\Documents\My Games\Torpedia\ModManifest.toml` while the game is closed).

---

## 3. SDK API Reference (`namespace Torpedia.ModLoader`)

### `TorpediaMod` (Recommended Base Class)
```csharp
using HarmonyLib;
using Torpedia.ModLoader;

namespace MyCoolMod;

public sealed class MyCoolModEntry : TorpediaMod
{
    // Optional: set to false if you prefer calling Harmony.Patch(...) manually instead of Harmony.PatchAll()
    protected override bool AutoApplyHarmonyPatches => true;

    protected override void OnLoad()
    {
        // Runs on the MAIN THREAD right after mod.toml manifests & XML Defs are parsed,
        // BEFORE DefRegistrars, UI panels, and GameManager systems initialize.
        // All [HarmonyPatch] classes in this assembly have already been applied automatically!
        Log.Info($"Loaded {Mod.Name} v{Mod.Version} from {Mod.DirectoryPath}");

        // Register custom \ console commands:
        Context.RegisterConsoleCommand(
            commandName: "mycmd",
            description: "Run my custom zero-arg command",
            callback: () => Log.Info("mycmd executed!"));

        Context.RegisterConsoleCommand(
            commandName: "myecho",
            description: "Echo text back to the console",
            callback: text => Log.Info($"Echo: {text}"),
            argsHelp: "<text>");
    }

    public override void OnGameLoaded()
    {
        // Runs on the MAIN THREAD at the end of GameBoot.Load() once all Defs, UI panels,
        // prefabs, terminal commands, and GameManager systems are ready.
        Log.Info("GameBoot complete!");
    }
}
```

### Writing Harmony Patches
Any class decorated with `[HarmonyPatch]` in your mod's assembly is automatically patched under your mod's isolated Harmony ID (`torpedia.mod.<mod_id>`):
```csharp
using HarmonyLib;

namespace MyCoolMod;

[HarmonyPatch(typeof(Torpedia.Commands.GameCommands), "Version")]
internal static class VersionPatch
{
    // Works on public, internal, and private methods in Torpedia.dll!
    private static void Postfix()
    {
        // Custom logic after 'version' runs
    }
}
```

### `ModContext` Properties & Helpers
| Member | Type | Description |
| :--- | :--- | :--- |
| `Context.Mod` | `ModMetadata` | `Id`, `Name`, `Version`, `Author`, `Description`, `DirectoryPath`, `AssembliesPath`, and `GetPath(relativePath)`. |
| `Context.Log` | `ModLogger` | `Info(...)`, `Warning(...)`, `Debug(...)`, `Error(...)` — writes to both `ModLoader\ModLoader.log` and Torpedia's native `Brutal.Logging` (`Logs\*.log`, `stdout`, and in-game `\` console). |
| `Context.Harmony` | `HarmonyLib.Harmony` | Scoped Harmony instance (`"torpedia.mod." + Mod.Id`). |
| `Context.ModAssembly` | `Assembly` | The assembly containing your `ITorpediaMod` entrypoint. |
| `Context.RegisterConsoleCommand(...)` | `void` | Registers a zero-arg (`Action`) or raw-string-arg (`Action<string>`) command in Torpedia's `\` console and `help` list. |

---

## 4. Cross-Mod C# Dependencies & Helper Libraries

- **Third-party managed or native DLLs**: Place helper `.dll` files in your mod's `Assemblies\` folder (or native DLLs in `Native\` or `Assemblies\`). `CodeModDiscovery` inspects PE headers to skip native binaries safely when scanning for `ITorpediaMod` entrypoints while registering both folders with CoreCLR's managed & unmanaged DLL resolvers.
- **Referencing another C# mod**:
  1. Declare `requires = ["other_mod_id >= 0.1.0"]` in your `mod.toml` (so Torpedia enforces that `other_mod_id` is enabled and loaded earlier in `ModManifest.toml`).
  2. Reference `OtherMod.dll` in your `.csproj` with `Private="false"` so you do **not** ship a duplicate copy of `OtherMod.dll`:
     ```xml
     <ItemGroup>
       <Reference Include="..\..\dist\other_mod_id\Assemblies\OtherMod.dll" Private="false" />
     </ItemGroup>
     ```
  3. At runtime, `StartupHook` resolves `OtherMod` directly from the active `other_mod_id\Assemblies\` directory.

---

## 5. Error Isolation & In-Game Debugging Commands

If a C# mod throws an unhandled exception while loading its assembly, applying `[HarmonyPatch]` attributes, or running `OnLoad()` / `OnGameLoaded()`:
1. The loader catches and logs the full exception stack trace to `<GameDir>\ModLoader\ModLoader.log` and Torpedia's game log.
2. Any Harmony patches already applied by that mod are **automatically rolled back** (`Harmony.UnpatchAll("torpedia.mod.<id>")`), and any console commands registered by that mod are unregistered.
3. A `ModFailure` entry is added to `GameBoot.ModLoad.Failures`, surfacing the error directly in Torpedia's native **"Mods Failed to Load"** popup on the Main Menu and in the **Mods** screen tooltip without crashing the game.

### Useful In-Game `\` Console Commands
- `codemods` — lists all loaded C# code mods (version, assembly count, entrypoint count, active Harmony patch count) and any failed code mods.
- `modinfo <mod_id>` — prints vanilla mod info followed by C# code-loader status, loaded assembly names, entrypoint types, and Harmony patch count.
- `version` — prints the game version plus **Torpedo Loader** version and loaded/failed code-mod counts.
- `openlogs` — opens `%USERPROFILE%\Documents\My Games\Torpedia\Logs\`.
