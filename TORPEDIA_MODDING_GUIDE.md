# Torpedia Modding Reference & Handoff Guide

> **Purpose**: Self-contained technical reference for creating, installing, and debugging mods for **Torpedia** (analyzed from `Torpedia.exe` / embedded `Torpedia.dll` and `Content/Core`, Core version `0.1.6021`). Designed to be handed directly into a fresh mod-development workspace without prior conversation context.

---

## 1. Architecture & Capabilities Summary

- **Engine / Runtime**: Built on RocketWerkz's **BRUTAL** framework (`.NET 10.0` single-file bundle inside `Torpedia.exe`, using `Tomlet` for TOML, `System.Xml.Serialization.XmlSerializer` for XML defs, `Brutal.Vulkan` + `shaderc_shared.dll` for rendering/shaders, `Brutal.Texture` for `.png`/`.ktx2`, `Brutal.Miniaudio` for `.ogg`/`.wav`, and `Brutal.Box2D` for physics).
- **Data-Driven Only (No Built-in Code Mods)**: Torpedia's built-in `ModSystem` has **no** C# assembly loader (`AssemblyLoadContext`), Harmony/BepInEx hook, or Lua/JS scripting engine. Mods consist of:
  1. A `mod.toml` manifest.
  2. XML `<Defs>` files declared in `mod.toml`'s `assets` array.
  3. Loose asset files referenced by those XML defs (`.png`/`.ktx2` textures, `.ogg`/`.wav` audio, `.vert`/`.frag`/`.comp` GLSL shaders, etc.).
- **Loose Textures Supported (No Atlas Rebuilding Needed)**: Although `Core` textures are pre-packed into `Content/Atlas/atlas.xml` (`page0.ktx2`–`page6.ktx2`), `TextureDef` checks whether a texture's resolved path is in the atlas; any custom mod texture not in the atlas is automatically decoded from disk as a loose `.png`/`.ktx2` file and registered directly with `TextureSystem`.

---

## 2. File System Paths & Installation (Windows)

All paths below come directly from `Torpedia.Defines+Paths` and `Torpedia.App.GameBoot`:

| Purpose | Exact Path |
| :--- | :--- |
| **Game Install Root** | `<GameDir>\` (here `C:\Program Files\Ahwoo\Games\Torpedia\`) |
| **Base Game (`core`) Mod** | `<GameDir>\Content\Core\` (contains `mod.toml`, `Data\`, `Shaders\`) |
| **User Local Data Root** | `%USERPROFILE%\Documents\My Games\Torpedia\` |
| **User Mods Directory** | `%USERPROFILE%\Documents\My Games\Torpedia\Mods\` |
| **Mod Load-Order Manifest** | `%USERPROFILE%\Documents\My Games\Torpedia\ModManifest.toml` |
| **Logs & Crash Dumps** | `%USERPROFILE%\Documents\My Games\Torpedia\Logs\` and `CrashDumps\` |
| **User Grid Base Drafts** | `%USERPROFILE%\Documents\My Games\Torpedia\BaseGen\` |

### How Mods Are Discovered & Enabled
1. On startup, `ContentLibrary.Scan` scans `<GameDir>\Content\Core` (as `core`) and every direct subdirectory of `%USERPROFILE%\Documents\My Games\Torpedia\Mods\`.
2. Any subfolder in `Mods\` **without** a `mod.toml` is silently ignored (e.g., editor export folders like `Mods\CaveBluePrints`, `Mods\SavedTerrain`, `Mods\Medals`, `Mods\LootTables`).
3. `ContentLibrary.ReconcileModManifest` syncs `ModManifest.toml` with discovered valid mods:
   - `core` is always forced to index `0` with `enabled = true`.
   - Newly discovered valid user mods are automatically added to `ModManifest.toml` with **`enabled = false`**.
   - Deleted/invalid mod IDs are dropped from `ModManifest.toml`.
4. **Enabling & Reordering**: Enable mods and drag load order in the main menu **Mods** screen (`Mods` UI opens **only from the main menu**), or edit `ModManifest.toml` directly while the game is closed.
   - **Load order rule**: `core` always loads first; later mods in `ModManifest.toml` override/patch earlier ones.

### `ModManifest.toml` Format
```toml
[[mods]]
id = "core"
enabled = true

[[mods]]
id = "my_first_mod"
enabled = true
```

---

## 3. Creating a Mod: Folder Layout & `mod.toml`

### Minimal Mod Folder Structure
```text
%USERPROFILE%\Documents\My Games\Torpedia\Mods\my_first_mod\
├── mod.toml
├── preview.png                  (optional, .png or .ktx2, max 4096x4096)
└── Data\
    ├── Items\
    │   └── MyItems.xml
    └── Textures\
        └── MyItem.png
```
*(Folder name does not strictly have to match `id`, though matching `id` is standard practice; duplicate `id`s across two folders will cause the conflicting mod to be rejected.)*

### `mod.toml` Schema & Validation Rules
Parsed by `Tomlet` into `Torpedia.ModSystem.Mod` and validated by `ModValidation`:

```toml
# REQUIRED FIELDS
id = "my_first_mod"          # 3-64 chars of [a-z0-9._-], MUST start with a letter. "core" is reserved.
name = "My First Mod"        # Non-empty display name.
version = "0.1.0"            # Must be MAJOR.MINOR.PATCH (e.g., "1.0.0").

# OPTIONAL METADATA
author = "YourName"
description = "Adds custom items and tweaks."
version_message = "Initial release"    # Shown to players when a save's mod versions changed.
preview = "preview.png"                # Relative path inside this mod's folder (.png or .ktx2, <= 4096x4096).

# OPTIONAL VERSION & MOD RELATIONS
required_game_version = ">= 0.1.6021"  # Allowed forms: ">= X.Y.Z", "< X.Y.Z", or ">= X.Y.Z < X.Y.Z"
requires = []                          # e.g. ["some_library >= 1.0.0"]
optional = []                          # e.g. ["other_mod"]
incompatible = []                      # e.g. ["conflicting_mod < 2.0.0"]

# CONTENT XML FILES (relative to this mod's folder)
assets = [
    "Data/Items/MyItems.xml",
]
```

#### Key `mod.toml` Rules & Gotchas
- **Never put `"core"` in `requires` / `optional` / `incompatible`**: `ModValidation` rejects naming `"core"` in relations (`"use required_game_version for the game version"`).
- **Relation syntax** (`ModRelation.TryParse`): Each entry in `requires`, `optional`, or `incompatible` must be one of:
  - `"mod_id"`
  - `"mod_id >= X.Y.Z"`
  - `"mod_id < X.Y.Z"`
  - `"mod_id >= X.Y.Z < X.Y.Z"`
- **No duplicates / self-references**: A mod ID cannot appear more than once across `requires`, `optional`, and `incompatible`, and a mod cannot name itself.
- **Load order enforcement**:
  - Every `requires` mod must be installed, enabled, satisfy the version range, **and appear earlier** in `ModManifest.toml`.
  - Every `optional` mod that *is* enabled must appear earlier in `ModManifest.toml` and satisfy the version range.
- **Preview image constraints** (`ModPreviews`): Must resolve inside the mod's own folder (no `..` escape / rooted paths), extension `.png` or `.ktx2`, dimensions `1..4096` × `1..4096`, non-array, single layer/mip.

---

## 4. XML `<Defs>` System & Strict Schema Rules

### Root & File Format
Every file listed in `assets` must be well-formed XML with root `<Defs>`:
```xml
<?xml version="1.0" encoding="utf-8"?>
<Defs xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
    <!-- Top-level Def rows go here -->
</Defs>
```

### Strict Deserialization (`DefXml`)
- Each direct child of `<Defs>` is matched by tag name against `DefTypes.All` (276 registered tags; see Section 8).
- Every top-level Def row **must** have an `Id="..."` attribute.
- Uniqueness key is `DefKey(Tag, Id)` — so `<Texture Id="Foo" .../>` and `<Resource Id="Foo" .../>` have distinct keys, whereas two `<Resource Id="Foo" .../>` rows collide unless a later mod uses `Modify="..."`.
- **CRITICAL — Strict Unknown Member Check**: `DefXml.Deserialize` hooks `XmlSerializer` unknown-element and unknown-attribute events and throws a **`DefLoadException`** if *any* XML tag or attribute is unrecognized (`"<Tag Id=\"...\"> carries an unknown ..."`).
  - Always check the corresponding Core XML file under `<GameDir>\Content\Core\Data\` before writing new defs or patches so every element/attribute name and casing matches the C# model exactly.
- **Cross-References (`DataRef<T>`)**: References such as `<TextureRef Id="..." />`, `<ThingRef Id="..." />`, `<StackSizeRef Id="..." />`, `<LootTableRef Id="..." />`, `<SoundFileRef Id="..." />`, `<ProjectileRef Id="..." />` are resolved in a post-build pass (`DataRefResolver.ResolveAll`) after all mods' defs are instantiated. Forward references across files are valid.

---

## 5. Inheritance & Patching Existing Content

`DefInheritance` and `ModifyRules` provide a structured XML inheritance and patching system.

### A. Inheriting from Templates (`Abstract="true"` & `Parent="..."`)
You can define reusable templates (or inherit from Core's `*.Base` defs, e.g., `Winch.Base` in `Data/Devices/Devices.xml`):
```xml
<Winch Id="MyMod.TurboWinch" Parent="Winch.Base">
    <DisplayName Value="Turbo Winch" />
    <RetractSpeed Value="6" />
</Winch>
```
- `Abstract="true"` prevents the template itself from being instantiated into the `DefDatabase`.
- `Parent="..."` resolves within the **same XML tag** (`DefKey(Tag, ParentId)`).
- Attributes on the child overwrite parent attributes. Child elements with the same tag name replace the parent's group of that tag name unless child-level `Modify` verbs are used.

### B. Modifying Existing Defs (`Modify` Attribute)
Row-level `Modify` verbs target an existing `(Tag, Id)` defined by an **earlier** mod (e.g., `core`). You **cannot** `Modify` a row defined by the *same* mod, and `Modify` cannot change a Def's XML tag.

| Row-level `Modify` Verb | Behavior |
| :--- | :--- |
| `Patch` | Merges attributes and child elements onto the existing Def. Errors if target does not exist. |
| `PatchIfExists` | Same as `Patch`, but silently skips (logged) if the target Def does not exist. |
| `Replace` | Completely replaces the existing Def's XML with this element. Errors if missing. |
| `ReplaceIfExists` | Same as `Replace`, but silently skips if missing. |
| `Remove` | Removes the existing Def. **Must have NO other attributes or child elements** besides `Id` and `Modify`. |
| `RemoveIfExists` | Same as `Remove`, but silently skips if missing. |

*(Note: `Modify="Add"` is **forbidden** at the top-level Def row—a normal row without `Modify` is already an add.)*

### C. Modifying Child Elements Inside `Patch` or `Parent`
Inside a `Modify="Patch"` row or a `Parent="..."` row, child elements can either:
1. **Replace the whole same-tag group** (omit `Modify` on all children of that tag name), **OR**
2. **Use child-level `Modify` verbs** (`Add`, `Patch`, `PatchIfExists`, `Replace`, `ReplaceIfExists`, `Remove`, `RemoveIfExists`).

**Critical Child-Verb Rules:**
1. **No mixing**: Under a single parent element, you **cannot mix** sibling elements of the same tag name where some have `Modify="..."` and some do not (`"mixes items with and without Modify"`).
2. **Text elements require `Replace`**: You cannot use `Modify="Patch"` on an element that carries inner text (like `<PrefabSummary>New text</PrefabSummary>`); use `Modify="Replace"` instead (`"carries text; use Modify=\"Replace\" to change an element's text"`).
3. **Disambiguating multiple same-name children**:
   - If the child elements have `Id="..."`, matching uses `Id="..."`.
   - Otherwise, if >1 child shares the tag name, specify 0-based index with `At="0"`, `At="1"`, etc. (`"use At to pick one"`).
   - `At` is forbidden on `Modify="Add"` (`"At has no meaning on Add"`).
4. **Child `Remove` must be payload-free**: Only `Id`, `At`, and `Modify` are allowed on a child with `Modify="Remove"` / `RemoveIfExists`.

#### Patching Example
```xml
<Defs>
    <!-- Patch an existing Resource from Core -->
    <Resource Id="Uranium" Modify="Patch" Price="60">
        <PrefabSummary Modify="Replace">Refined-grade uranium ore (modded price).</PrefabSummary>
        <DisplayName Value="Enriched Uranium Ore" />
    </Resource>

    <!-- Patch a list child by index (e.g. second ResourceRequirement) -->
    <Propulsion Id="SmallPropeller" Modify="Patch">
        <ResourceRequirement At="0" Modify="Replace" Quantity="3">
            <ThingRef Id="IronSheets" />
        </ResourceRequirement>
    </Propulsion>
</Defs>
```

---

## 6. Assets: Textures, Audio, Shaders, Recipes

### `FileDef` Path Resolution (`__PathMod`)
`Texture`, `SoundFile`, `MusicFile`, and `Shader` all inherit from `FileDef`.
- `Path="..."` is resolved relative to the **mod directory that defined/last changed the `Path` attribute** (`__PathMod`).
- Therefore, if your mod `Patch`es a Core `<Texture>` without touching `Path`, Core's image file is still used; if you override `Path="Data/MyOverride.png"`, it loads from your mod's folder.

### Textures & Sprites
```xml
<Texture Id="MyMod_Widget_Dif" Path="Data/Textures/Widget.png" />
```
- Supports `.png` and `.ktx2` (`Brutal.TextureApi.TextureLoader`).
- Optional `PixelsPerUnit` attribute on `<Texture>` (default `100`), or on `<Sprite>` (e.g., `PixelsPerUnit="1024"`, `SizeX="1"`, `SizeY="1"`, `Layer="Items"`, `Order="0"`, sub-rect `X`, `Y`, `W`, `H`, `PivotX`, `PivotY`).
- Sprites reference textures via `<TextureRef Id="MyMod_Widget_Dif" />`.

### Audio
See `Content/Core/Data/Audio/*.xml` for full examples (`Buses.xml`, `DeviceSounds.xml`, `Music.xml`, etc.):
```xml
<SoundFile Id="MyMod_Beep_ogg" Path="Data/Audio/Beep.ogg" />
<Sound Id="MyMod_Beep">
    <ChannelRef Id="DevicesChannel" />
    <SpatialRef Id="DeviceSpatial" />
    <SoundGroupRef Id="DeviceSoundGroup" />
    <Volume Value="0.5" />
    <SoundFileRef Id="MyMod_Beep_ogg" />
</Sound>
```

### Shaders
See `Content/Core/Data/Rendering/Shaders.xml` and `Content/Core/Shaders/`:
- `<Shader Id="MyShader_frag" Path="Shaders/MyShader.frag" />`
- Stage inferred from extension (`.vert`, `.frag`, `.comp`, etc.); compiled via `shaderc_shared.dll` with optional `<Defines><Define>KEY=VAL</Define></Defines>`.

### Crafting Recipes (on Items/Resources/Ammunition/Equipment)
Crafting recipes are embedded directly inside craftable item/resource defs via `<Crafting>` (matched by `Process` and `Tier` to a `<ManufacturingDevice>` such as `CraftingBench`, `AdvancedCraftingBench`, `Fabricator`, `AlchemyTable`, `Cooker`):
```xml
<Crafting TimeSec="20" ItemsMade="5" Process="Alchemy">
    <Resource Quantity="5"><ThingRef Id="SpearRounds" /></Resource>
    <Resource Quantity="1"><ThingRef Id="Poison" /></Resource>
</Crafting>
```

---

## 7. Validation, Error Handling, & Debugging Workflow

### Built-In Failsafe & Cross-Mod Validators
- After XML deserialization and `DataRefResolver.ResolveAll`, **26 validators** (`GameBootRegistrars.Validators`) validate cross-def integrity (e.g., `Sounds`, `SoundGroups`, `HullMaterials`, `FoodQualities`, `Regions`, `PointsOfInterest`, `GridBases`, `LootTables`, `CraftingRecipes`, `MissionText`, `SpeciesNeeds`, etc.).
- If any enabled mod fails during scan, relations check, XML load, or validation, `ModBoot.LoadContentFailSafe`:
  1. Logs the error details (blame-attributed to the offending mod).
  2. Retries booting with the failing mod(s) disabled **for that session only** (`ModManifest.toml` is preserved).
  3. Displays the **"Mods Failed to Load"** popup (`ModLoadFailedPopup`).

### Useful Launch Flags (`DevFlags`) & In-Game Console Commands
- **CLI Launch Flags** (`Torpedia.exe ...`):
  - `--debug` — enables debug tools/views
  - `--nosplash` — skips splash screen for faster iteration
  - `--windowed` / `--displaymode=Windowed|Borderless|Fullscreen`
  - `--mute` / `--nofocus`
  - `--vkvalidation` — Vulkan validation layers (useful if testing custom shaders)
- **In-Game Terminal Commands**:
  - `modinfo <modId>` — prints loaded mod name, directory location, and metadata to log
  - `screen mods open` — opens Mods UI (main menu only)
  - `openlogs` — opens `%USERPROFILE%\Documents\My Games\Torpedia\Logs\`
  - `version` — prints current game version

---

## 8. Reference: Core `Data/` Structure & All 276 Def Tags

### `Content\Core\Data\` Subdirectories (Model Examples)
Inspect these folders in `C:\Program Files\Ahwoo\Games\Torpedia\Content\Core\Data\` whenever you need exact XML schemas for a Def type:
- `Agents/` (Crew conditions, skills, traits, schedules, needs, thoughts, guest/hostile/resident kinds)
- `Audio/` (`Buses.xml`, `DeviceSounds.xml`, `EffectSounds.xml`, `Music.xml`, etc.)
- `Backgrounds/`, `Beams/`, `Biomes/`, `Seaweed/`, `Weather/`, `Fire/`
- `BaseGen/`, `CaveBluePrints/`, `GridBases/`, `World/`, `HexWorld/`, `PointsOfInterest.xml`
- `Characters/` (Bodies, clothing, hair, expressions, animations)
- `Clock/`, `Codex/`, `Creatures/`, `Minables/`, `Loottables/`, `Medals/`
- `Devices/`, `Doors/`, `Hull/`, `Structures/`, `Walls/`, `Networks/`, `Power/`
- `Icons/`, `Lights/`, `Particles/`, `Pathfinding/`, `Physics/`, `Rendering/`
- `Items/`, `Resources/`, `Projectiles/`, `Missions/`, `Scenarios/`, `Tutorials/`, `Settings/`

### Complete List of 276 Valid XML `<Def>` Tags (`DefTypes.All`)

- **Core Assets & Rendering**: `Texture`, `Shader`, `ColourLook`, `Colour`, `ParticleEffect`, `FireType`, `SeaweedConfig`, `BackgroundSettings`, `BackgroundLayersSettings`, `LightingSettings`, `TonemapSettings`, `ColourGradeSettings`, `AoSettings`, `FogSettings`, `SunSettings`, `MoonSettings`, `StarSettings`, `AuroraSettings`, `NightBloomSettings`, `SunShadowSettings`, `OceanWaterSettings`, `CausticsSettings`, `TerrainLookSettings`, `VesselWaterSettings`, `GlobeLookSettings`, `SelectionOutlineSettings`, `SpriteSamplingSettings`, `RenderProfile`, `WorldProfile`, `UiProfile`
- **Audio**: `ChannelGroup`, `SoundGroup`, `SoundPriority`, `SpatialSoundData`, `SoundFile`, `MusicFile`, `Sound`, `MultiSound`, `CompoundSound`, `MusicPlaylist`, `Listener`, `AudioSettings`
- **Items, Resources & Projectiles**: `Item`, `Resource`, `Ingredient`, `Food`, `FoodQuality`, `StackSize`, `Ammunition`, `Torpedo`, `Explosive`, `NavelMine`, `MedKit`, `Vitamins`, `Bandage`, `RepairKit`, `Flare`, `PortableChest`, `Equipment`, `Weapon`, `DivingEquipment`, `Barrel`, `Pile`, `MessageBottle`, `CoinStrongbox`, `ResearchBeacon`, `Pod`, `Raft`, `Ballast`, `Mineable`, `CannonProjectile`, `NeedleProjectile`, `TorpedoProjectile`
- **Vessel Hull, Devices & Structures**: `Hull`, `HullCorner`, `HullMaterial`, `Wall`, `Door`, `Hatch`, `Airlock`, `DockingPort`, `Ladder`, `HullLadder`, `Railing`, `Pillar`, `Pole`, `AttachPoint`, `Iceberg`, `Propulsion`, `SolidFuelEngine`, `DieselEngine`, `Reactor`, `ManualGenerator`, `Battery`, `BallastTank`, `FlotationTank`, `DivingPlane`, `Sail`, `ManualHelm`, `Helm`, `Light`, `TorchLantern`, `Beam`, `EscapePod`, `WaterRemovalDevice`, `WaterPump`, `RaftLauncher`, `BallastLauncher`, `Winch`, `ChainSegment`, `WinchClamp`, `Anchor`, `CargoBasket`, `Chest`, `StowPoint`, `Refrigerator`, `TrashCan`, `Bed`, `ManufacturingDevice`, `Stove`, `BarrelCrackingBench`, `FishingStation`, `ExtinguisherStation`, `FireExtinguisher`, `FirstAidStation`, `OxygenStation`, `ChargingStation`, `TetherStation`, `VesselTerminal`, `Radar`, `Sonar`, `TorpedoRack`, `TorpedoTube`, `DefenceTurret`, `Sprinkler`, `SprinklerPipe`, `Pipe`, `Cable`, `NetworkedThing`, `Checkpoint`, `MiniSubHanger`, `MiniSub`, `Buoy`
- **Characters, Crew & Creatures**: `Human`, `Species`, `Head`, `Body`, `Tail`, `Fin`, `HairStyle`, `Underwear`, `Wearable`, `WetSlot`, `DrySlot`, `GenericSlot`, `AnimationClip`, `CharacterAnimation`, `AnimSignal`, `Condition`, `Need`, `Emotion`, `EmotionSource`, `Expression`, `FaceReaction`, `Thought`, `ThoughtTag`, `Trait`, `Skill`, `SkillRank`, `WorkType`, `WorkSettings`, `CrewSchedule`, `GuestKind`, `HostileKind`, `ResidentKind`, `Cuffs`, `Person`, `Bark`, `SpeechSkin`, `Creature`, `Shark`, `Squid`, `Kraken`, `Whale`, `Dolphin`, `Jellyfish`, `Lobster`, `Crab`, `ReefSquid`, `CreatureVesselSense`
- **World, Vessels, Missions & Progression**: `WorldSettings`, `WorldGenerationData`, `TileGenerationData`, `TileProfile`, `Region`, `HexSphereColors`, `HexSphereSpriteData`, `DepthZone`, `SeafloorPattern`, `TerrainFeature`, `PointOfInterest`, `Vessel`, `Port`, `PortStructure`, `Base`, `Wreck`, `Scenery`, `Cave`, `BaseStyle`, `BaseRoomKit`, `BaseBlueprint`, `BaseDepthBand`, `LootTable`, `MissionDef`, `ScenarioData`, `Tutorial`, `WeatherState`, `ClockCurve`, `LocationNamePools`, `LocationNameBlocklist`, `CodexCategory`, `CodexField`, `CodexPhrase`, `CodexCompareGroup`, `CodexCompareLeaveOut`, `CodexLeaveOut`
- **UI & Gameplay Settings**: `UiStyleSettings`, `HudStyleSettings`, `TutorialSettings`, `ButtonColours`, `TextColours`, `TileColours`, `GlyphColours`, `InputColours`, `HeadingColours`, `PanelColours`, `RowColours`, `TableColours`, `TabColours`, `BarColours`, `TooltipColours`, `SlotColours`, `MenuColours`, `ChipColours`, `ChoiceColours`, `CounterColours`, `DataColours`, `ClothSettings`, `BubbleSettings`, `WaterInteractionSettings`, `WorkFeelSettings`, `EatFeelSettings`, `WeatherSettings`, `OceanCurrentSettings`, `OceanClimateSettings`, `HexWorldGenSettings`, `FoodSettings`, `FoodFreshness`, `RestSettings`, `AirSettings`, `MoodSettings`, `LogisticsSettings`, `TradeSettings`, `RescueSettings`, `DiscordPresenceSettings`, `MissionSettings`, `WreckSettings`, `MenuPortSettings`, `GameSpeedSettings`, `CrewConditionSettings`, `CrewExpressionSettings`, `TaskLogSettings`, `SpeechSettings`, `RigidbodySettings`, `PathfindingCosts`, `PathSolving`

---

## 9. Quick-Start Checklist for a New Mod Environment

1. Create `<ModProjectDir>` (or directly `%USERPROFILE%\Documents\My Games\Torpedia\Mods\<your_mod_id>\`).
2. Add `mod.toml` with unique lowercase `id` (`[a-z0-9._-]`, 3–64 chars, starts with letter), `name`, `version = "0.1.0"`, optional `required_game_version = ">= 0.1.6021"`, and `assets = [...]`.
3. Create `<Defs>` XML file(s) using exact tag/attribute names verified against `C:\Program Files\Ahwoo\Games\Torpedia\Content\Core\Data\`.
4. Place any custom `.png`/`.ktx2` textures, `.ogg`/`.wav` audio, or GLSL shaders inside your mod folder and reference them with relative `Path="..."` attributes.
5. Deploy/symlink/copy the mod folder into `%USERPROFILE%\Documents\My Games\Torpedia\Mods\<your_mod_id>\`.
6. Launch Torpedia (`Torpedia.exe --nosplash --debug`), open **Mods** from the main menu, enable your mod, and restart to load it (or set `enabled = true` in `%USERPROFILE%\Documents\My Games\Torpedia\ModManifest.toml` before launching).
7. Verify with `modinfo <your_mod_id>` in the in-game console and check `%USERPROFILE%\Documents\My Games\Torpedia\Logs\` if any errors occur.
